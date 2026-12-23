using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using gamfs;
using InventoryBattle;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 魂之盘自动打 · 游戏这一侧（助手 0.1.6）。流程和停手规则在 SoulAutoCore.cs，这里只管「看游戏现在什么样」和「调用游戏自己的函数」。
// - 默认关：每次开游戏都是关的，玩家在 F10「日常」页或终端「魂之盘」页点开始才动，随时能停；一直打到当前赛季的大关全部通关，局数上限是保险。
// - 0.1.11 起还能指定大关、从头重打：已通关的大关在大厅里是「重新挑战」，和「挑战」是同一个进场函数，只在玩家选了这两种时才进。还没解锁的进不去，也不绕。
// - 终端的按钮写 captures/account/soul-run.json（开始 / 停止，nonce 区分，超过 60 秒的不认），这里每秒看一次。
// - 点开始时不在魂之盘也行：在能走动的普通地图、主菜单或每日结算面板上，走游戏自己「内容捷径」的同一个函数过去；别的界面一律不动，说明原因。
// - 买卖、强化、摆放、锁定、刷新、开战、放弃都走游戏自己的请求函数；战斗由游戏真实打完，胜负由游戏自己结算上报，这里不碰结果。
// - 决策不在插件里算：局面写进 captures/account/soul-auto-ask.json，格鲁菲终端（tools/app/SoulDecide.cs）调决策程序算好，写回 soul-auto-answer.json。
//   决策程序随发布包带在 runtime/soul 里，它要的数据表由 SoulTables.cs 从游戏里导出；终端里没有决策程序时，这张卡片不出现。
// - 玩家手动打到一半的局不接手也不放弃，先停下让玩家选。自动打开的局记在 soul-auto.json，中途手动动过就不再算自动打的。
// - 日志 soul-auto.log；对局记录照旧由 SoulWager.cs 写进 soul-wager.jsonl。
// 混淆名对应客户端 A7041E00…。未实机验证。
public sealed partial class GearAssistant
{
    SoulAutoCore soulAuto;
    SoulGame soulGame;
    string soulAutoHook = "";                 // 空 = 用到的游戏函数都找到了
    string soulHome, soulDecider, soulOwnDecider;   // 魂之盘的数据文件夹、发布包带的决策程序、自己编译的决策程序（有就优先用，数据表也是它自己的）
    bool soulFound, soulDeciderFound, soulOwn;
    float nextSoulDecider;
    string soulRunPath, soulRunNonce = "";    // 终端按钮的指令
    DateTime soulRunStamp;
    float nextSoulRun, nextSoulBlock;
    string soulBlockSeen = "";

    // 请求在路上的数量、成功回应过的次数、被拒绝的请求：由发送钩子（DailyRunner.cs OnNetSend）和回应钩子（SoulWager.cs OnSoulNet）记
    static readonly Dictionary<string, int> soulPending = new Dictionary<string, int>();
    static float soulSentAt;
    static readonly Dictionary<string, int> soulReplies = new Dictionary<string, int>();
    static string soulRejected = "";
    static JObject soulEnd;

    static void SoulAutoSent(string kind)
    {
        if (!kind.StartsWith("Ib", StringComparison.Ordinal)) return;
        int n;
        soulPending.TryGetValue(kind, out n);
        soulPending[kind] = n + 1;
        soulSentAt = Time.realtimeSinceStartup;
    }

    static void SoulAutoSaw(string kind, object request, int error, byte[] data)
    {
        int n;
        soulPending.TryGetValue(kind, out n);
        soulPending[kind] = Math.Max(0, n - 1);
        if (error > 0) { soulRejected = kind + " 错误 " + error; return; }
        if (kind == "IbStageEndRequest" && data != null)
        {
            var r = IbStageEndResponse.Parser.ParseFrom(data);
            soulEnd = J("win", ((IbStageEndRequest)request).BattleResult == 1, "life", r.Life, "next", r.NextStageId, "cleared", r.IsDungeonCleared == 1, "first", r.IsFirstClear == 1, "coin", r.CurrentCoin);
        }
        soulReplies.TryGetValue(kind, out n);
        soulReplies[kind] = n + 1;
    }

    void InitSoulAuto(string folder)
    {
        soulHome = Path.GetFullPath(Path.Combine(folder, "..", "soulwager"));
        soulDecider = Path.GetFullPath(Path.Combine(folder, "..", "..", "runtime", "soul", "soul-decide.exe"));
        soulOwnDecider = Path.Combine(soulHome, "fast", "out", "fast.exe");
        soulRunPath = Path.Combine(folder, "soul-run.json");
        JObject saved = null;
        string file = Path.Combine(folder, "soul-auto.json");
        try { if (File.Exists(file)) saved = SoulAutoParse(File.ReadAllText(file)); }
        catch (Exception error) { log.LogWarning("魂之盘自动打：soul-auto.json 读不了，按空的算：" + error.Message); }
        soulGame = new SoulGame(this, folder);
        soulAuto = new SoulAutoCore(soulGame, saved);
        try { SoulGame.Check(); }
        catch (Exception error) { soulAutoHook = "魂之盘自动打不可用（游戏更新后要重新核对）：" + error.Message; log.LogWarning(soulAutoHook); }
    }

    // 时间戳保持原样的字符串，不让 Newtonsoft 转成日期
    static JObject SoulAutoParse(string text)
    {
        using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None }) return JObject.Load(reader);
    }

    bool SoulAutoRunning { get { return soulAuto != null && soulAuto.Running; } }

    bool SoulAutoOffered()
    {
        if (soulAuto == null) return false;
        if (Time.realtimeSinceStartup >= nextSoulDecider)
        {
            nextSoulDecider = Time.realtimeSinceStartup + 10f;
            soulOwn = File.Exists(soulOwnDecider);
            soulDeciderFound = soulOwn || File.Exists(soulDecider);
            soulFound = soulDeciderFound || Directory.Exists(Path.GetDirectoryName(soulDecider)) || Directory.Exists(Path.Combine(soulHome, "fast"));
        }
        return soulFound || soulAuto.Running;
    }

    void TickSoulAuto()
    {
        if (soulAuto == null) return;
        try { PollSoulRun(); } catch (Exception error) { soulAuto.Refuse("终端的指令读取失败：" + error.Message); }
        soulAuto.Tick();
    }

    // 终端按钮：{ kind: "soul-run", action: start / continue / giveup / cancel / stop / limit, limit, nonce, at }
    // start 还可以带 goal（pick = 只打 group 这个大关；redo = 从头重打，restart 为真就不接上次的进度）；不带 = 打还没通关的大关
    void PollSoulRun()
    {
        if (Time.realtimeSinceStartup < nextSoulRun) return;
        nextSoulRun = Time.realtimeSinceStartup + 1f;
        if (!File.Exists(soulRunPath)) return;
        var stamp = File.GetLastWriteTimeUtc(soulRunPath);
        if (stamp == soulRunStamp) return;
        var data = SoulAutoParse(File.ReadAllText(soulRunPath));
        soulRunStamp = stamp;
        string nonce = (string)data["nonce"] ?? "", action = (string)data["action"] ?? "";
        if ((string)data["kind"] != "soul-run" || nonce == "" || nonce == soulRunNonce) return;
        soulRunNonce = nonce;
        DateTime at;
        if (!DateTime.TryParse((string)data["at"], out at) || Math.Abs((DateTime.UtcNow - at.ToUniversalTime()).TotalSeconds) > 60) return;   // 上次开游戏留下的
        nextBeat = 0f;
        if (action == "stop") { soulAuto.Stop("终端点了停止"); return; }
        if (action == "cancel") { soulAuto.Cancel(); return; }
        if (!SoulAutoOffered()) return;
        if (!soulAuto.Running && data["limit"] != null) soulAuto.Limit = (int)data["limit"];
        string goal = (string)data["goal"] ?? "";
        if (goal != "" && goal != SoulAutoCore.Pick && goal != SoulAutoCore.Redo) { soulAuto.Refuse("终端发来的目标「" + goal + "」这个版本的助手不认识，先更新助手"); return; }
        if (action == "start") StartSoulAuto("", goal, (int?)data["group"] ?? 0, (bool?)data["restart"] ?? false);
        if (action == "continue" || action == "giveup") StartSoulAuto(action);
    }

    // 现在不能开始的原因；空 = 可以
    // 界面和心跳显示用：半秒查一次，不每帧查界面和数据表；真正开始时用下面现查的
    // 画界面时只在排版那一遍换：排版和绘制之间换了，多出或少了一行会报「Getting control …」（12-23 实机）
    string SoulAutoBlockSeen()
    {
        if (Time.realtimeSinceStartup >= nextSoulBlock && (Event.current == null || Event.current.type == EventType.Layout))
        {
            nextSoulBlock = Time.realtimeSinceStartup + 0.5f;
            soulBlockSeen = SoulAutoBlock();
        }
        return soulBlockSeen;
    }

    string SoulAutoBlock()
    {
        if (soulAutoHook != "") return soulAutoHook;
        if (!soulDeciderFound) return "格鲁菲终端里缺魂之盘的决策程序（可能被杀毒软件删了）：重新下载终端，覆盖原来的文件夹";
        if (soulHook != "") return "记录器没有完全挂上，看不到服务器的回应：" + soulHook;
        if (dailyRunning) return "一键日常正在跑";
        if (BgAny()) return "后台自动战斗还在打";
        string block = DailyBlock();
        if (block != "") return block;
        if (!soulOwn && !soulTablesReady) return soulTableError != "" ? "魂之盘的数据表没导出来（30 秒后自动再试）：" + soulTableError : LoggedIn() ? "正在从游戏里读魂之盘的数据表，等几秒" : "还没登录";
        try { return soulAuto.Block(); }
        catch (Exception error) { return "读不到游戏现在的界面：" + error.Message; }
    }

    void StartSoulAuto(string how, string goal = "", int group = 0, bool restart = false)
    {
        string block = SoulAutoBlock();
        if (soulAuto.Running) return;
        if (block == "") block = soulAuto.GoalBlock(goal, group);
        if (block != "") { soulAuto.Refuse(block); return; }
        soulPending.Clear();
        soulRejected = "";
        soulEnd = null;
        soulGame.Reset();
        soulAuto.Start(how, goal, group, restart);
        nextBeat = 0f;
    }

    JObject SoulAutoBeat()
    {
        if (!SoulAutoOffered()) return null;
        var beat = soulAuto.Beat();
        beat["hook"] = soulAutoHook;
        beat["block"] = soulAuto.Running ? "" : SoulAutoBlockSeen();
        beat["nonce"] = soulRunNonce;
        beat["tables"] = soulTablesReady ? "好了" : soulTableError != "" ? soulTableError : "还没读";
        return beat;
    }

    sealed class SoulGame : SoulAutoGame
    {
        readonly GearAssistant self;
        readonly string askPath, answerPath, dataPath, logPath;
        string answerId = "";
        JObject answer;
        float nextAnswer;

        public SoulGame(GearAssistant self, string folder)
        {
            this.self = self;
            askPath = Path.Combine(folder, "soul-auto-ask.json");
            answerPath = Path.Combine(folder, "soul-auto-answer.json");
            dataPath = Path.Combine(folder, "soul-auto.json");
            logPath = Path.Combine(folder, "soul-auto.log");
        }

        public void Reset()
        {
            answer = null; answerId = "";
            try { File.Delete(askPath); File.Delete(answerPath); } catch { }
        }

        // ---------- 游戏里没有公开的几个函数和字段：按名字找，启动时先核对一遍 ----------
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        const string LobbyEnter = "ὤὢὡὮὡὨὦὪὮὬὬ", LobbyReload = "ὤὡὥὠὮὧὮὠὧὤὯ", StageFight = "ὢὥὯὡὩὢὦὬὩὣὮ";
        const string ShopClear = "ὥὥὬὣὡὪὡὤὩὠὣ", ShopFill = "ὤὧὩὨὤὤὮὨὤὫὣ", LevelChanged = "ὯὦὪὨὪὬὤὢὥὬὢ";

        static MethodInfo Method(Type type, string name, int count) { return type.GetMethods(Own).Single(m => m.Name == name && m.GetParameters().Length == count); }
        static FieldInfo Field(Type type, string name)
        {
            var field = type.GetField(name, Own);
            if (field == null) throw new MissingFieldException(type.Name, name);
            return field;
        }

        static void Run(object target, string name, params object[] args)
        {
            try { Method(target.GetType(), name, args.Length).Invoke(target, args); }
            catch (TargetInvocationException error) { throw error.InnerException ?? error; }
        }

        public static void Check()
        {
            Method(typeof(InventoryBattleLobbyUI), LobbyEnter, 0);
            Method(typeof(InventoryBattleLobbyUI), LobbyReload, 0);
            Method(typeof(InventoryBattleStageUI), StageFight, 0);
            Method(typeof(InventoryBattleShopUI), ShopClear, 0);
            Method(typeof(InventoryBattleShopUI), ShopFill, 0);
            Method(typeof(InventoryBattleManager), LevelChanged, 2);
            Field(typeof(InventoryBattleLobbyUI), "_dungeonInfoFields");
            foreach (string button in new[] { "_objNextStageButton", "_objRetryButton", "_objExitButton" }) Field(typeof(InventoryBattleResultUI), button);
        }

        // ---------- 看 ----------
        static InventoryBattleManager Manager { get { return InventoryBattleManager.ὯὥὣὭὮὡὯὠὨὭὦ; } }

        static T Open<T>() where T : UIBase
        {
            var ui = ὫὨὨὣὠὥὢὠὪὮὣ.ὦὭὪὪὢὨὠὩὢὬὥ<T>();
            return ui != null && ui.ὬὪὭὠὫὡὩὭὨὤὢ ? ui : null;
        }

        static T Need<T>() where T : UIBase
        {
            var ui = Open<T>();
            if (ui == null) throw new SoulHalt("要用的界面没有打开（" + typeof(T).Name + "），停手", 2);
            return ui;
        }

        public override float Now { get { return Time.realtimeSinceStartup; } }
        public override bool Paused { get { return Time.timeScale <= 0f; } }

        public override string Where()
        {
            var packs = Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (packs == null || packs.ὫὫὨὯὪὭὧὩὠὪὠ) return "";   // 正在切换地图
            if (packs.ὣὨὦὠὪὪὧὣὯὮὥ == null || packs.ὣὨὦὠὪὪὧὣὯὮὥ.PackType != (int)Define_PackType.PackIb) return Outside;
            var manager = Manager;
            if (manager == null || !manager.ὧὯὣὨὡὪὬὪὬὫὨ) return "";
            if (Open<InventoryBattleResumePopupUI>() != null) return Broken;
            if (Open<InventoryBattleResultUI>() != null) return Result;
            var area = manager.ὦὧὭὯὬὡὤὤὦὯὧ;
            if (area == InventoryBattleManager.ὪὪὫὣὢὡὡὣὪὪὤ.Battle) return Battle;
            if (area == InventoryBattleManager.ὪὪὫὣὢὡὡὣὪὪὤ.PrepareBattle && Open<InventoryBattleStageUI>() != null) return Shop;
            if (area == InventoryBattleManager.ὪὪὫὣὢὡὡὣὪὪὤ.Lobby && Open<InventoryBattleLobbyUI>() != null) return Lobby;
            return "";
        }

        public override bool Busy()
        {
            // 20 秒还没回应的不再等：该等回应的那一步自己会超时停手，不相干的请求（例如大厅的任务信息）不拖住流程
            if (Now - soulSentAt < 20f) foreach (var pair in soulPending) if (pair.Value > 0) return true;
            var drag = IBDragManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            return drag != null && drag.ὪὮὡὠὡὫὮὦὦὠὤ;
        }

        public override int SeasonNow() { return SeasonId; }
        static int SeasonId { get { return ὥὠὧὣὧὬὮὢὨὢὭ.ὭὢὤὪὥὣὯὩὤὪὩ.CurrentSeason(9); } }
        public override bool OffSeason() { return ὥὠὧὣὧὬὮὢὨὢὭ.ὭὢὤὪὥὣὯὩὤὪὩ.SeasonState(9) != Define_ScheduleStateType.ScheduleSeason; }

        // ---------- 从别处去魂之盘 ----------
        // 游戏自己提供「内容捷径」的地方才过去：能走动的普通地图、主菜单、每日结算面板，而且上面没有别的界面。其余（战斗、抽卡、剧情、弹窗、钓鱼……）一律不动
        public override string TravelBlock()
        {
            if (Bpm() != null) return BlockBattle;
            var packs = Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (packs == null || packs.ὫὫὨὯὪὭὧὩὠὪὠ || Open<LoadingUI>() != null) return "正在切换地图";
            if (packs.ὣὨὦὠὪὪὧὣὯὮὥ != null && packs.IsHiddenPack()) return "在活动的特殊地图里，先回到普通地图";
            var play = ὥὠὧὣὧὬὮὢὨὢὭ.ὦὣὮὡὪὪὫὨὯὩὫ;
            if (play != null && (play.ὯὠὫὪὩὯὥὧὩὤὤ || play.ὣὠὡὫὤὤὥὧὥὤὦ)) return "正在放剧情";
            if (ConfirmPopup() != null) return "游戏里有提示窗，先看一眼关掉";
            var top = ὫὨὨὣὠὥὢὠὪὮὣ.ὢὢὡὪὯὨὢὦὭὫὯ;
            if (top == null) return "游戏界面还没准备好";
            if (!(top is GameFieldDefaultUI || top is MenuUI || top is DailySettlementUI)) return "游戏里开着别的界面（" + top.GetType().Name + "），先关掉，回到能走动的地图或主菜单";
            var row = Content();
            if (row == null) return "游戏的内容捷径里没有魂之盘";
            if (row.ContentOpenTicketId != 0 && ὪὮὣὫὮὮὣὩὥὯὠ.ὤὠὠὨὨὪὦὭὤὭὡ(row.ContentOpenTicketId) == null || !TradePackMovable(row.PackId)) return "这个账号还没开放魂之盘";
            return "";
        }

        // 在别处看能不能过去；已经在魂之盘里，就要停在大厅、商店这类认得出的界面
        public override string StartBlock()
        {
            string where = Where();
            if (where == Outside) return TravelBlock();
            if (where == Battle) return "正在打一场战斗，打完再开始";
            if (where == Broken) return "上一场战斗没打完，游戏在问要不要继续：先在弹窗里选好";
            if (where != "") return "";
            var top = ὫὨὨὣὠὥὢὠὪὮὣ.ὢὢὡὪὯὨὢὦὭὫὯ;
            return "正在切换地图，或者魂之盘里开着别的界面" + (top == null ? "" : "（" + top.GetType().Name + "）") + "：等一下，或者先关掉它";
        }

        static DailyChallengeTable Content() { return (ὠὭὡὢὭὣὣὬὦὣὠ.ὯὩὭὣὠὤὯὪὯὢὨ() ?? new List<DailyChallengeTable>()).FirstOrDefault(row => row != null && row.ContentType == (int)ὦὩὤὭὯὭὭὨὦὫὭ.InventoryBattle); }

        public override void Travel() { Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ.EnterPack(ὤὪὬὫὩὤὬὮὦὧὠ.ὧὥὯὨὯὫὯὠὥὣὤ(Content().PackId)); }

        public override string Trouble()
        {
            if (!self.gameReady) return NetWhy() + "，停手";
            if (soulRejected != "") return "服务器拒绝了请求（" + soulRejected + "），停手，不重发";
            var popup = ConfirmPopup();   // 按类型找（DailyCraft.cs）；12-22 前按类名找，从没找到过
            return popup != null ? "游戏弹出了提示窗（" + TradePopupText(popup) + "），停手：请看一眼写了什么" : "";
        }

        public override int Replies(string kind) { int n; soulReplies.TryGetValue(kind, out n); return n; }
        public override JObject LastEnd() { if (soulEnd == null) throw new SoulHalt("没看到服务器的结算", 2); return soulEnd; }
        public override float RefreshGap { get { return ὩὨὨὦὨὯὧὫὠὬὠ.ὯὢὯὩὪὭὬὣὧὥὡ.ShopRefreshTime / 100f; } }

        public override JObject Read()
        {
            var play = SoulPlay(ὢὩὯὩὤὧὤὨὮὯὤ.ὪὠὧὡὨὡὦὫὩὣὢ);
            if (play != null && Where() == Shop) play["coin"] = Manager.GetCurrentGold();   // 卖出和强化后游戏只改了这一份
            return J("play", play, "shop", SoulShop(ὢὩὯὩὤὧὤὨὮὯὤ.ὣὨὥὧὬὩὫὩὪὬὨ), "items", SoulItems(ὢὩὯὩὤὧὤὨὮὯὤ.ὣὪὨὪὧὤὮὯὤὢὯ), "deck", SoulDeck(ὢὩὯὩὤὧὤὨὮὯὤ.ὡὨὩὢὥὮὡὪὣὨὧ));
        }

        // 和大厅「挑战」按钮的规则一样：前一组通关了才开下一组；已经通关的跳过
        public override int NextGroup(out string why)
        {
            why = "";
            var cleared = ὢὩὯὩὤὧὤὨὮὯὤ.ὢὨὥὯὩὦὦὡὪὢὪ;
            var season = ὩὨὨὦὨὯὧὫὠὬὠ.ὫὧὯὩὨὠὠὯὮὯὯ(SeasonId);
            if (season == null || season.DungeonId.Count == 0) { why = "读不到当前赛季的关卡组"; return 0; }
            foreach (int id in season.DungeonId)
            {
                if (cleared.Contains(id)) continue;
                if (cleared.Count == 0 && id == season.DungeonId[0] || cleared.Contains(id - 1)) return id;
                why = "第 " + ((id - 1) % 5 + 1) + " 大关还没解锁";
                return 0;
            }
            why = "当前赛季的 " + season.DungeonId.Count + " 个大关全部通关";
            return 0;
        }

        public override JObject CostumeLevels(out string why)
        {
            try { return ReadCostumeLevels(out why); }
            catch (Exception error) { why = error.Message; return null; }
        }

        // 和游戏算强化上限时查的是同一份服装数据。接口要求给了就给全，有一条不对就整份不给
        static JObject ReadCostumeLevels(out string why)
        {
            var costumes = ὦὧὬὥὬὢὯὣὦὭὥ.ὫὭὯὪὧὭὠὭὪὤὩ;
            why = "游戏里的服装列表是空的";
            if (costumes == null || costumes.Count == 0) return null;
            var own = new JObject();
            foreach (var costume in costumes.Values)
            {
                why = "服装数据不完整";
                if (costume == null || costume.Id <= 0 || costume.Level < 0) return null;
                string id = costume.Id.ToString();
                own[id] = Math.Max(costume.Level, own[id] == null ? 0 : (int)own[id]);
            }
            why = "";
            return own;
        }

        public override JObject Season()
        {
            var cleared = ὢὩὯὩὤὧὤὨὮὯὤ.ὢὨὥὯὩὦὦὡὪὢὪ;
            var season = ὩὨὨὦὨὯὧὫὠὬὠ.ὫὧὯὩὨὠὠὯὮὯὯ(SeasonId);
            var groups = new JArray();
            // 第三个数：大厅里这个大关的按钮能不能点（重新挑战、挑战、继续都算）
            if (season != null) foreach (int id in season.DungeonId) groups.Add(new JArray(id, cleared.Contains(id) ? 1 : 0, cleared.Contains(id) || cleared.Count == 0 && id == season.DungeonId[0] || cleared.Contains(id - 1) ? 1 : 0));
            return J("id", SeasonId, "at", SoulNow(), "groups", groups);
        }

        // ---------- 做 ----------
        // 已通关的大关，游戏会先弹一个「重新挑战从第 1 关开始」的确认窗，点「是」之后走的也是 LobbyEnter。玩家在我们这边点了指定大关或从头重打，就当已经确认过
        public override void Enter(int group, bool again)
        {
            var lobby = Need<InventoryBattleLobbyUI>();
            lobby.SelectDungeonInfo(group, true);
            var fields = (InventoryBattleLobbyUI.DungeonInfoFields)Field(typeof(InventoryBattleLobbyUI), "_dungeonInfoFields").GetValue(lobby);
            var button = fields.EnterButtonState;
            if (button != InventoryBattleLobbyUI.DungeonInfoFields.ὨὦὣὥὧὧὦὦὤὤὪ.Challenge && !(again && button == InventoryBattleLobbyUI.DungeonInfoFields.ὨὦὣὥὧὧὦὦὤὤὪ.Rechallenge)) throw new SoulHalt("第 " + ((group - 1) % 5 + 1) + " 大关现在不能挑战（" + button + "）", 1);
            Run(lobby, LobbyEnter);
        }

        public override void Resume() { Run(Need<InventoryBattleLobbyUI>(), LobbyEnter); }
        public override void ToLobby() { Need<InventoryBattleStageUI>(); Manager.ReturnToLobbyPublic(); }

        public override void GiveUp()
        {
            var lobby = Need<InventoryBattleLobbyUI>();
            ὢὩὯὩὤὧὤὨὮὯὤ.ὨὡὢὢὥὭὬὢὭὢὢ(() => Run(lobby, LobbyReload));
        }

        public override void SaveDeck(JArray deck)
        {
            var list = new List<IbDeckDBInfo>();
            foreach (var row in deck) list.Add(new IbDeckDBInfo { InvenIndex = (int)row[0], Position = (int)row[1], RotationCount = (int)row[2] });
            ὢὩὯὩὤὧὤὨὮὯὤ.ὯὩὫὯὮὬὬὫὩὭὤ(list, null);
        }

        static IbShopItemDBInfo Goods(int slot)
        {
            var row = ὢὩὯὩὤὧὤὨὮὯὤ.ὣὨὥὧὬὩὫὩὪὬὨ.FirstOrDefault(x => x.Slot == slot);
            if (row == null) throw new SoulHalt("商店里没有第 " + (slot + 1) + " 格", 2);
            return row;
        }

        static IbItemDBInfo Item(long inven)
        {
            var row = ὢὩὯὩὤὧὤὨὮὯὤ.ὣὪὨὪὧὤὮὯὤὢὯ.FirstOrDefault(x => x.InvenIndex == inven);
            if (row == null) throw new SoulHalt("背包里没有 #" + inven, 2);
            return row;
        }

        static void Coin(int coin) { ὢὩὯὩὤὧὤὨὮὯὤ.ὪὠὧὡὨὡὦὫὩὣὢ.Coin = coin; Manager.SetGold(coin); }

        public override void Buy(int slot)
        {
            var row = Goods(slot);
            var stage = Need<InventoryBattleStageUI>();
            ὢὩὯὩὤὧὤὨὮὯὤ.ὦὧὡὧὥὪὯὪὪὦὢ(slot, reply =>
            {
                row.IsSoldOut = true;
                Coin(reply.CurrentCoin);
                stage.PlayBuyAnimation(row.Price, reply.CurrentCoin);
            });
        }

        public override void Sell(long inven) { ὢὩὯὩὤὧὤὨὮὯὤ.ὥὯὣὧὡὤὧὧὡὪὠ(Item(inven).InvenIndex); }

        public override void Upgrade(long inven)
        {
            var stage = Need<InventoryBattleStageUI>();
            ὢὩὯὩὤὧὤὨὮὯὤ.ὯὦὬὡὣὫὪὥὫὨὭ(Item(inven), 1, (item, coin, price, level) =>
            {
                Run(Manager, LevelChanged, item, level);
                Coin(coin);
                stage.PlayBuyAnimation(price, coin);
            });
        }

        public override void Lock(int slot, bool on)
        {
            var row = Goods(slot);
            if (row.IsReserved != on) Need<InventoryBattleStageUI>().ὪὩὤὭὢὤὬὯὡὫὠ.ToggleReserveShopItem(row);
        }

        public override void Refresh() { Need<InventoryBattleStageUI>().ὪὩὤὭὢὤὬὯὡὫὠ.RefreshShop(); }

        public override void StartBattle()
        {
            var stage = Need<InventoryBattleStageUI>();
            if (!Manager.ὣὧὡὮὯὩὤὢὭὯὮ) throw new SoulHalt("阵上一个角色都没有，不开战", 2);
            Run(stage, StageFight);
        }

        public override void LeaveResult(string how)
        {
            var ui = Need<InventoryBattleResultUI>();
            Func<string, GameObject> button = name => Field(typeof(InventoryBattleResultUI), name).GetValue(ui) as GameObject;
            GameObject next = button("_objNextStageButton"), retry = button("_objRetryButton"), exit = button("_objExitButton");
            var pick = how == "next" ? next : how == "retry" ? retry : how == "exit" ? exit : next != null && next.activeSelf ? next : retry != null && retry.activeSelf ? retry : exit;
            if (pick == null || !pick.activeSelf) throw new SoulHalt("结算界面上没有要点的按钮，停手", 2);
            ui.OnClickUI(pick);
        }

        // 买卖和摆放是直接发的请求，画面要自己跟上：和进商店时一样，按最新的数据重摆一遍阵容、背包和商店
        public override void Redraw()
        {
            var stage = Open<InventoryBattleStageUI>();
            if (stage == null) return;
            ὢὩὯὩὤὧὤὨὮὯὤ.ὪὠὧὡὨὡὦὫὩὣὢ.Coin = Manager.GetCurrentGold();
            Manager.LoadDeckForStage();
            Run(stage.ὪὩὤὭὢὤὬὯὡὫὠ, ShopClear);
            Run(stage.ὪὩὤὭὢὤὬὯὡὫὠ, ShopFill);
            stage.ὪὩὤὭὢὤὬὯὡὫὠ.SetRefreshButton(ὢὩὯὩὤὧὤὨὮὯὤ.ὦὫὠὥὡὮὫὪὮὭὣ());
            stage.RefreshDeckStamina();
            Manager.RefreshAllItemUIPositions();
        }

        // ---------- 决策：和终端用两个文件一问一答 ----------
        public override string Ask(JObject question)
        {
            answerId = Guid.NewGuid().ToString("N");
            answer = null;
            nextAnswer = 0f;
            WriteAtomic(askPath, J("id", answerId, "at", SoulNow(), "question", question).ToString(Formatting.None));
            return answerId;
        }

        public override JObject Answer(string id)
        {
            if (Now < nextAnswer) return answer;
            nextAnswer = Now + 0.2f;
            try
            {
                if (!File.Exists(answerPath)) return answer;
                var read = SoulAutoParse(File.ReadAllText(answerPath));
                if ((string)read["id"] == id) answer = read;
            }
            catch { }   // 终端正在写：下次再读
            return answer;
        }

        public override void Log(string text)
        {
            self.log.LogInfo("魂之盘自动打：" + text);
            try { File.AppendAllText(logPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + text + Environment.NewLine, new UTF8Encoding(false)); } catch { }
        }

        public override void Save(JObject data)
        {
            try { WriteAtomic(dataPath, data.ToString(Formatting.None)); }
            catch (Exception error) { self.log.LogWarning("魂之盘自动打：soul-auto.json 写不进去：" + error.Message); }
        }
    }

    // ---------- F10「日常」页的卡片 ----------
    int soulPick;                             // 卡片上选中的大关；0 = 还没选

    void DrawSoulAutoCard()
    {
        if (!SoulAutoOffered()) return;
        var core = soulAuto;
        Card(core.Running ? sFocus : core.Level >= 2 ? sAlert : sCard, "魂之盘自动打", () =>
        {
            Heading("魂之盘自动打");
            string block = core.Running ? "" : SoulAutoBlockSeen();
            GUI.enabled = core.Running ? !core.Stopping : block == "";
            if (core.Running)
            {
                if (GUILayout.Button(core.Stopping ? "正在停止…（战斗会由游戏打完）" : "停止")) core.Stop("玩家点了停止");
            }
            else if (core.Choice)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(core.Choices[0], PrimaryButton())) StartSoulAuto("continue");
                if (GUILayout.Button(core.Choices[1], DangerButton())) StartSoulAuto("giveup");
                GUI.enabled = true;
                if (GUILayout.Button("先不打", GUILayout.Width(70f))) core.Cancel();
                GUILayout.EndHorizontal();
            }
            else
            {
                if (GUILayout.Button("开始自动打（只打还没通关的大关）", PrimaryButton())) StartSoulAuto("");
                DrawSoulGoals(core, block);
            }
            GUI.enabled = !core.Running;
            GUILayout.BeginHorizontal();
            GUILayout.Label("保险：最多打 " + core.Limit + " 局", Colored(Color.white, false), GUILayout.Width(170f));
            if (GUILayout.Button("−", GUILayout.Width(36f))) core.Limit -= core.Limit > 10 ? 10 : 1;
            if (GUILayout.Button("＋", GUILayout.Width(36f))) core.Limit += core.Limit >= 10 ? 10 : 1;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            if (block != "") GUILayout.Label("现在不能开始：" + block, Colored(CWarn, false));
            if (core.Status != "") GUILayout.Label(core.Status + (core.Running && core.Step != "" ? "\n" + core.Step : ""), Colored(core.Running ? CGood : core.Level >= 2 ? CBad : core.Level == 1 ? CWarn : Color.white, true));
            if (core.Running && core.GoalText() != "") GUILayout.Label(core.GoalText(), Colored(Color.white, false));
            GUILayout.Label("点开始后自己去魂之盘大厅，按顺序打当前赛季还没通关的大关，命用完或追不上就放弃这一局重开，打到全部通关为止；到局数上限或出任何问题就停。「指定大关」和「从头重打」会再打已经通关的大关。你手动打到一半的局不会动，会先问你。只花这一局里发的魂之盘金币，不动账号里的货币和体力。要在能走动的普通地图、主菜单或魂之盘里点，格鲁菲终端要开着（由它算每一手，终端「魂之盘」页也能开始和停止）。战斗由游戏真实打完，快慢用游戏自己的倍速调。打的时候别手动点，点了就会停手。日志：captures/account/soul-auto.log。", Colored(CMuted, false));
        });
    }

    // 指定大关、从头重打：能不能点、为什么，都听流程的（终端页面用的是同一份）
    void DrawSoulGoals(SoulAutoCore core, string block)
    {
        GUI.enabled = true;
        var rows = core.SeasonGroups;
        string redo = core.GoalBlock(SoulAutoCore.Redo, 0);
        if (rows.Count == 0 || redo != "")
        {
            GUILayout.Label("指定大关、从头重打：" + redo, Colored(CWarn, false));
            return;
        }
        if (!rows.Any(row => row[0] == soulPick)) soulPick = rows[0][0];
        GUILayout.BeginHorizontal();
        GUILayout.Label("指定大关", Colored(Color.white, false), GUILayout.Width(64f));
        for (int i = 0; i < rows.Count; i++)
        {
            GUI.enabled = core.GoalBlock(SoulAutoCore.Pick, rows[i][0]) == "";
            if (GUILayout.Button((i + 1) + (rows[i][1] != 0 ? " ✓" : ""), rows[i][0] == soulPick ? PrimaryButton() : GUI.skin.button, GUILayout.Width(44f))) soulPick = rows[i][0];
        }
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
        GUI.enabled = true;
        string locked = rows.Select(row => core.GoalBlock(SoulAutoCore.Pick, row[0])).FirstOrDefault(why => why != "");
        if (locked != null) GUILayout.Label(locked, Colored(CMuted, false));
        GUI.enabled = block == "" && core.GoalBlock(SoulAutoCore.Pick, soulPick) == "";
        int number = rows.FindIndex(row => row[0] == soulPick) + 1;
        if (GUILayout.Button("只打第 " + number + " 大关（通关一次就停）")) StartSoulAuto("", SoulAutoCore.Pick, soulPick);
        GUI.enabled = block == "";
        if (core.TripOpen)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("接着从头重打")) StartSoulAuto("", SoulAutoCore.Redo);
            if (GUILayout.Button("重新从第 1 大关开始")) StartSoulAuto("", SoulAutoCore.Redo, 0, true);
            GUILayout.EndHorizontal();
        }
        else if (GUILayout.Button("从头重打（每个大关再通关一次）")) StartSoulAuto("", SoulAutoCore.Redo);
        GUI.enabled = true;
        if (core.Trip != null) GUILayout.Label("从头重打：" + core.TripText(), Colored(Color.white, false));
        GUILayout.Label(SoulAutoCore.GoalNote, Colored(CMuted, false));
    }
}
