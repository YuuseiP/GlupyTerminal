using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BDNetwork;
using HarmonyLib;
using InventoryBattle;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 魂之盘记录（助手 0.1.4）：只旁观，把玩家自己打的魂之盘（游戏内部名 InventoryBattle）逐条追加写进 captures/account/soul-wager.jsonl，
// 终端「魂之盘」页（ui/view-soul.js、bd2-soul.js）读它显示对局。混淆名对应客户端 AF311232…。
// - 只读：不发任何请求、不改结算、不自动点击。三处 Harmony postfix 都在游戏自己的代码跑完之后只看一眼，全部 try/catch：
//   ① NetworkManager 判断回应错误码那一步（和 GearVerify.cs 同一个方法）：拿到请求对象和解好的回应数据；
//   ② InventoryBattleSystem.PrepareBattle：开战时的关卡和随机种子；
//   ③ InventoryBattleSystem.Tick：数步数（每步 0.01 秒），每 100 步记一次双方血量，打完那一步记下结果。
// - 文件一行一条 JSON，只追加不重写；写不进去（终端正在读）先留在内存里，下一秒再写。
// - 每条都有 at（UTC 时间）、e（种类）；d / s = 第几组 / 第几关（由前面的回应推出来）：
//   open    这次开游戏的第一条：v 格式版本、assistant 助手版本、client 客户端 SHA-256 前 8 位
//   main    赛季与进度：regular 赛季、cleared 已通关的组、reset、play
//   enter   进副本：play、items、deck            giveup  放弃
//   items   重读背包                              deck    重读阵容
//   save    保存的阵容（和上一次一样就不写）
//   shop    打开商店 / refresh 刷新（cost、coin、count 本关已刷次数）：shop
//   reserve 锁定（slot、on）  buy 购买（slot、item、cost、coin）  sell 卖出（inven、price、coin）  upgrade 强化（inven、count、item、cost、coin）
//   start   开战：服务器给的 seed、mode、双方 blue / red = { deck, items }
//   fight   客户端打完：win、ticks 步数、time 秒、blue / red = [剩余血量, 上限]、rng 随机数用了几次、hp 每秒一次的 [我方, 敌方]
//   end     服务器结算：result 上报的结果（1 胜 / 2 败）、life 剩余命数、next 下一关、gain、coin、cleared、first
//   error   服务器拒绝：kind 请求名、code 错误码
// - 数组格式：items = [背包编号, 类型（0 地块 / 1 角色 / 2 装备）, 物品 id, 强化]；deck = [背包编号, 格子 0～48, 旋转 0～3]；
//   shop = [格位, 类型, 物品 id, 价格, 原价, 打折, 锁定, 售出]；play = { d, s, life, coin, season, reload, entered }。
// 未实机验证。
public sealed partial class GearAssistant
{
    const int SoulFormat = 1;

    sealed class SoulFight
    {
        public InventoryBattleSystem System;
        public int Group, Stage, Seed, Ticks;
        public bool Done;
        public readonly JArray Hp = new JArray();
    }

    string soulPath;
    static string soulHook = "";            // 空 = 三处都挂上了
    static string soulError = "";
    static int soulErrors, soulFights, soulWins, soulSession;
    static bool soulOpened;
    static int soulDungeon, soulStage;
    static string soulLastSave, soulLastMain;
    static string soulLast = "";
    static SoulFight soulFight;
    static readonly List<string> soulQueue = new List<string>();
    float nextSoulFlush;

    void InitSoulWager(string folder)
    {
        soulPath = Path.Combine(folder, "soul-wager.jsonl");
        try
        {
            if (File.Exists(soulPath))
                foreach (string line in File.ReadLines(soulPath))
                    if (line.IndexOf("\"e\":\"fight\"", StringComparison.Ordinal) >= 0) { soulFights++; if (line.IndexOf("\"win\":true", StringComparison.Ordinal) >= 0) soulWins++; }
        }
        catch (Exception error) { log.LogWarning("魂之盘记录：旧文件读不了（照样往后追加）：" + error.Message); }
        var problems = new List<string>();
        var harmony = new Harmony("local.browndust.soulwager");
        try
        {
            var check = typeof(NetworkManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(m => m.Name == NetCheck && m.GetParameters().Length == 4 && m.GetParameters()[2].ParameterType == typeof(ResponseData) && m.GetParameters()[3].ParameterType == typeof(byte[]));
            harmony.Patch(check, null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnSoulNet", Any)));
        }
        catch (Exception error) { problems.Add("商店、阵容和结算记不到：" + error.Message); }
        try
        {
            var prepare = typeof(InventoryBattleSystem).GetMethod("PrepareBattle", BindingFlags.Instance | BindingFlags.Public);
            var tick = typeof(InventoryBattleSystem).GetMethod("Tick", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
            if (prepare == null || prepare.GetParameters().Length != 4 || tick == null) throw new MissingMethodException("InventoryBattleSystem", "PrepareBattle / Tick");
            harmony.Patch(prepare, null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnSoulPrepare", Any)));
            harmony.Patch(tick, null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnSoulTick", Any)));
        }
        catch (Exception error) { problems.Add("战斗时长和剩余血量记不到：" + error.Message); }
        soulHook = string.Join("；", problems.ToArray());
        if (soulHook != "") log.LogWarning("魂之盘记录：" + soulHook);
    }

    // ---------- 旁观网络回应 ----------
    static void OnSoulNet(bool __result, ὫὬὯὣὣὪὧὥὪὡὣ __1, ResponseData __2, byte[] __3)
    {
        try
        {
            if (!__result || __1 == null || __2 == null) return;
            var message = __1.ὪὦὫὧὢὥὢὡὡὪὥ;
            if (message == null) return;
            string kind = message.GetType().Name;
            if (!kind.StartsWith("Ib", StringComparison.Ordinal)) return;
            try { SoulAutoSaw(kind, message, __2.errorType, __3); } catch (Exception error) { SoulFail(error); }   // 自动打（SoulAuto.cs）靠它知道请求有没有回应
            if (__2.errorType > 0) { SoulAdd("error", "kind", kind, "code", __2.errorType); return; }
            if (__3 == null) return;
            SoulResponse(kind, message, __3);
        }
        catch (Exception error) { SoulFail(error); }
    }

    static void SoulResponse(string kind, object request, byte[] data)
    {
        switch (kind)
        {
            case "IbMainInfoRequest":
            {
                var r = IbMainInfoResponse.Parser.ParseFrom(data);
                // 2.42.10 将大厅进度分为 PVE 和 PVP，原字段 1 仍为 PVE。
                var play = r.PvePlayInfo;
                SoulPlace(play);
                var body = J("regular", r.RegularSeason, "reset", r.IsSeasonReset, "cleared", new JArray(r.ClearedDungeonId.Cast<object>().ToArray()), "play", SoulPlay(play));
                string text = body.ToString(Formatting.None);
                if (text == soulLastMain) return;      // 每次回大厅都会要一遍，没变就不重复写
                soulLastMain = text;
                SoulAdd("main", body);
                return;
            }
            case "IbDungeonEnterRequest":
            {
                var r = IbDungeonEnterResponse.Parser.ParseFrom(data);
                soulLastSave = null;
                SoulPlace(r.PlayInfo);
                SoulAdd("enter", "play", SoulPlay(r.PlayInfo), "items", SoulItems(r.ItemInfo), "deck", SoulDeck(r.DeckInfo));
                return;
            }
            case "IbDungeonGiveUpRequest":
                SoulAdd("giveup");
                soulDungeon = soulStage = 0;
                return;
            case "IbItemInfoRequest":
                SoulAdd("items", "items", SoulItems(IbItemInfoResponse.Parser.ParseFrom(data).ItemInfo));
                return;
            case "IbDeckInfoRequest":
                SoulAdd("deck", "deck", SoulDeck(IbDeckInfoResponse.Parser.ParseFrom(data).DeckInfo));
                return;
            case "IbDeckSaveRequest":
            {
                var deck = SoulDeck(((IbDeckSaveRequest)request).DeckInfo);
                string text = deck.ToString(Formatting.None);
                if (text == soulLastSave) return;
                soulLastSave = text;
                SoulAdd("save", "deck", deck);
                return;
            }
            case "IbShopInfoRequest":
                SoulAdd("shop", "shop", SoulShop(IbShopInfoResponse.Parser.ParseFrom(data).ShopItemInfo));
                return;
            case "IbShopRefreshRequest":
            {
                var r = IbShopRefreshResponse.Parser.ParseFrom(data);
                SoulAdd("refresh", "cost", r.DecreaseCoin, "coin", r.CurrentCoin, "count", r.RefreshCount, "shop", SoulShop(r.ShopItemInfo));
                return;
            }
            case "IbShopItemReserveRequest":
            {
                var q = (IbShopItemReserveRequest)request;
                SoulAdd("reserve", "slot", q.Slot, "on", q.IsReserved);
                return;
            }
            case "IbShopBuyRequest":
            {
                var r = IbShopBuyResponse.Parser.ParseFrom(data);
                SoulAdd("buy", "slot", ((IbShopBuyRequest)request).Slot, "item", SoulItem(r.ItemInfo), "cost", r.DecreaseCoin, "coin", r.CurrentCoin);
                return;
            }
            case "IbItemSellRequest":
            {
                var r = IbItemSellResponse.Parser.ParseFrom(data);
                SoulAdd("sell", "inven", ((IbItemSellRequest)request).InvenIndex, "price", r.SellPrice, "coin", r.CurrentCoin);
                return;
            }
            case "IbItemUpgradeRequest":
            {
                var q = (IbItemUpgradeRequest)request;
                var r = IbItemUpgradeResponse.Parser.ParseFrom(data);
                SoulAdd("upgrade", "inven", q.InvenIndex, "count", q.UpgradeCount, "item", SoulItem(r.ItemInfo), "cost", r.TotalUpgradePrice, "coin", r.CurrentCoin);
                return;
            }
            case "IbStageStartRequest":
            {
                // 战斗数据是回应里的一段 base64，里面才是双方阵容和种子
                var p = IbProcessDBInfo.Parser.ParseFrom(Convert.FromBase64String(IbStageStartResponse.Parser.ParseFrom(data).ProcessInfo));
                soulDungeon = p.DungeonId;
                soulStage = p.StageId;
                SoulAdd("start", "seed", p.RandomSeed, "mode", p.BattleMode,
                    "blue", J("deck", SoulDeck(p.BlueDeckInfo), "items", SoulItems(p.BlueItemInfo)),
                    "red", J("deck", SoulDeck(p.RedDeckInfo), "items", SoulItems(p.RedItemInfo)));
                return;
            }
            case "IbStageEndRequest":
            {
                var r = IbStageEndResponse.Parser.ParseFrom(data);
                SoulAdd("end", "result", ((IbStageEndRequest)request).BattleResult, "life", r.Life, "next", r.NextStageId, "gain", r.GainCoin, "coin", r.CurrentCoin, "cleared", r.IsDungeonCleared == 1, "first", r.IsFirstClear == 1);
                if (r.IsDungeonCleared == 1 || r.Life <= 0) soulDungeon = soulStage = 0;
                else if (r.NextStageId > 0) soulStage = r.NextStageId;
                soulLastSave = null;
                return;
            }
        }
    }

    static void SoulPlace(IbPlayDBInfo play)
    {
        soulDungeon = play == null ? 0 : play.DungeonId;
        soulStage = play == null ? 0 : play.StageId;
    }

    static JObject SoulPlay(IbPlayDBInfo p)
    {
        return p == null ? null : J("d", p.DungeonId, "s", p.StageId, "life", p.Life, "coin", p.Coin, "season", p.Season, "reload", p.ShopReloadCount, "entered", p.IsStageEnter);
    }

    static JArray SoulItem(IbItemDBInfo x) { return x == null ? new JArray() : new JArray(x.InvenIndex, x.Type, x.Id, x.Level); }
    static JArray SoulItems(IEnumerable<IbItemDBInfo> list) { var a = new JArray(); foreach (var x in list) a.Add(SoulItem(x)); return a; }
    static JArray SoulDeck(IEnumerable<IbDeckDBInfo> list) { var a = new JArray(); foreach (var x in list) a.Add(new JArray(x.InvenIndex, x.Position, x.RotationCount)); return a; }

    static JArray SoulShop(IEnumerable<IbShopItemDBInfo> list)
    {
        var a = new JArray();
        foreach (var x in list) a.Add(new JArray(x.Slot, x.Type, x.Id, x.Price, x.OriginalPrice, x.IsDiscount ? 1 : 0, x.IsReserved ? 1 : 0, x.IsSoldOut ? 1 : 0));
        return a;
    }

    // ---------- 旁观战斗 ----------
    static void OnSoulPrepare(InventoryBattleSystem __instance, IBStageTable __0, int __3)
    {
        try { soulFight = (object)__instance == null || __0 == null ? null : new SoulFight { System = __instance, Group = __0.GroupId, Stage = __0.Id, Seed = __3 }; }
        catch (Exception error) { soulFight = null; SoulFail(error); }
    }

    // 每秒至少 100 次：平时只加一个数，每 100 步读一次血量
    static void OnSoulTick(InventoryBattleSystem __instance)
    {
        var fight = soulFight;
        if (fight == null || fight.Done || !ReferenceEquals(fight.System, __instance)) return;
        try
        {
            fight.Ticks++;
            bool over = !__instance.ὪὭὥὩὡὥὮὥὣὧὭ;
            if (!over && fight.Ticks % 100 != 0) return;
            var blue = __instance.ὣὭὫὬὡὢὣὬὨὤὡ;
            var red = __instance.ὯὡὭὡὩὧὫὦὦὠὧ;
            fight.Hp.Add(new JArray(blue.ὭὫὤὬὮὮὢὥὠὠὧ, red.ὭὫὤὬὮὮὢὥὠὠὧ));
            if (!over) return;
            fight.Done = true;
            bool win = red.ὭὫὤὬὮὮὢὥὠὠὧ <= 0;      // 同归于尽也算我方赢
            soulFights++;
            soulSession++;
            if (win) soulWins++;
            soulLast = "第 " + fight.Group + " 组第 " + fight.Stage + " 关" + (win ? "胜" : "败") + "（" + (fight.Ticks / 100f).ToString("0.0") + " 秒，我方剩 " + Math.Max(0, blue.ὭὫὤὬὮὮὢὥὠὠὧ) + "，敌方剩 " + Math.Max(0, red.ὭὫὤὬὮὮὢὥὠὠὧ) + "）";
            SoulAdd("fight", "group", fight.Group, "stage", fight.Stage, "seed", fight.Seed, "win", win, "ticks", fight.Ticks, "time", __instance.ὢὮὯὨὠὩὠὫὬὦὩ,
                "blue", new JArray(blue.ὭὫὤὬὮὮὢὥὠὠὧ, blue.ὮὬὭὩὩὢὤὣὣὧὪ), "red", new JArray(red.ὭὫὤὬὮὮὢὥὠὠὧ, red.ὮὬὭὩὩὢὤὣὣὧὪ), "rng", blue.ὨὡὢὮὭὡὨὫὮὥὯ.ὡὥὦὬὦὯὤὯὩὫὯ, "hp", fight.Hp);
        }
        catch (Exception error) { fight.Done = true; SoulFail(error); }
    }

    // ---------- 写文件 ----------
    static void SoulAdd(string kind, params object[] pairs) { SoulAdd(kind, J(pairs)); }

    static void SoulAdd(string kind, JObject body)
    {
        var self = instance;
        if ((object)self == null || self.soulPath == null) return;   // 按引用比：不走 Unity 重载的 ==
        if (!soulOpened)
        {
            soulOpened = true;
            SoulLine(J("at", SoulNow(), "e", "open", "v", SoulFormat, "assistant", AssistantVersion, "client", ClientLock.Sha256.Substring(0, 8)));
        }
        var row = J("at", SoulNow(), "e", kind);
        if (soulDungeon > 0) { row["d"] = soulDungeon; row["s"] = soulStage; }
        foreach (var pair in body) row[pair.Key] = pair.Value;
        SoulLine(row);
        self.FlushSoul();
    }

    static string SoulNow() { return DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"); }

    static void SoulLine(JObject row) { lock (soulQueue) soulQueue.Add(row.ToString(Formatting.None)); }

    void FlushSoul()
    {
        lock (soulQueue)
        {
            if (soulQueue.Count == 0) return;
            try
            {
                var text = new StringBuilder();
                foreach (string line in soulQueue) text.Append(line).Append('\n');
                File.AppendAllText(soulPath, text.ToString(), new UTF8Encoding(false));
                soulQueue.Clear();
                soulError = "";
            }
            catch (Exception error)
            {
                soulError = "写不进 soul-wager.jsonl（先留着，马上再试）：" + error.Message;
                if (soulQueue.Count > 5000) soulQueue.RemoveRange(0, soulQueue.Count - 5000);
            }
        }
    }

    void TickSoul()
    {
        if (soulQueue.Count == 0 || Time.realtimeSinceStartup < nextSoulFlush) return;
        nextSoulFlush = Time.realtimeSinceStartup + 1f;
        FlushSoul();
    }

    static void SoulFail(Exception error)
    {
        soulErrors++;
        soulError = "记录出错（不影响游戏）：" + error.Message;
        if (soulErrors <= 5 && (object)instance != null && instance.log != null) instance.log.LogWarning("魂之盘记录：" + error);
    }

    JObject SoulBeat()
    {
        return J("hook", soulHook, "error", soulError, "errors", soulErrors, "fights", soulFights, "wins", soulWins, "session", soulSession, "last", soulLast);
    }

    void DrawSoulCard()
    {
        Card(sCard, "魂之盘记录", () =>
        {
            Heading("魂之盘记录（只记不动）");
            if (soulHook != "") GUILayout.Label(soulHook, Colored(CBad, false));
            if (soulError != "") GUILayout.Label(soulError, Colored(CBad, false));
            GUILayout.Label(soulFights == 0 ? "还没有记录：照常打魂之盘，每一场会自动记下来" : "已记录 " + soulFights + " 场，胜 " + soulWins + " 场" + (soulSession > 0 ? "；这次开游戏 " + soulSession + " 场" : "") + (soulLast == "" ? "" : "\n上一场：" + soulLast), Colored(Color.white, false));
            GUILayout.Label("商店、买卖、阵容和胜负写进 captures/account/soul-wager.jsonl，在格鲁菲终端「魂之盘」页查看。不发请求、不改结算、不替玩家点击。", Colored(CMuted, false));
        });
    }
}
