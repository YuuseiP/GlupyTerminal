using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 跑图（助手 0.1.29 起，trade-daily-plan.md §4、§4.1、§4.2；共享笔记 map-objects.md、map-talents.md）。
// 范围：公共库 MapRewardTable 里能出食物 / 材料的图（全部卡带都能读，不用进卡带）。
// 进度：卡带自己的库只在进过那张卡带后才开着，所以按图的细数（每周宝箱组「已开 / 总数」、野外奖励怪「已清 / 总数」、一次性物件「已拿 / 总数」）
//   只在当前卡带里读，用游戏地图界面自己的统计函数 MapUI.GetRegenRewardInfos / GetOnceRewardInfos（MapRewardInfoPopupUI 同一份），
//   读到的写进 captures/account/map-progress.json（按周重置时间分周，过了周重置作废）；按卡带的计数读 PackRewardObjectCountInfo（Count / MaxCount）。
// 自动：按图挨个走。每张图：召集（天赋 20）→ 压制（3）→ 吸收（4）→ 走过去开吸收收不到的（独特宝箱、踏板、可破坏物、遗失硬币、有奖励的调查点；
//   吸收用完且「走过去开宝箱」开着时普通宝箱也走过去开）。
// 走路（12-20 冷审 H1 后改）：只调玩家移动控制器的 SetMoveNav（玩家点地移动 FieldCharacterController.cs:497、自动狩猎走向物件 FieldAutoHunting.cs:376
//   用的同一个函数），不进任务导航（QuestNavigationManager）的状态：坐标版 StartFieldObjectNav 会按「门」查 MapUiObjectTable、查不到就弹游戏错误窗，
//   战斗后 ResumeNav 还会把物件编号当门编号续走。去别的图：游戏自己的深度搜索 ὨὫὣὯὣὯὪὫὦὨὫ.ὤὨὩὧὪὯὩὭὥὭὧ(目标图) 给出当前图里通往目标图的门，
//   走进那扇门（和玩家自己走过去一样）切图，一跳一跳直到目标图。到了物件旁调物件自己的 InteractionFieldObject()（= 玩家按交互键）。
//   不发请求、不碰钻石和抽卡；天赋神药随便用（主人 12-18）。可破坏物（要冲刺撞开）、和任务挂钩的调查点、小游戏物件不碰。
// 打断：等待都走 TradeWait（战斗 / 剧情先等完，确认窗由 TradePopupTick 按掉）；导航失败码 9504 / 5300053 / 9510 / 1500198 记日志、跳到下一个物件 / 下一张图。
public sealed partial class GearAssistant
{
    const int TalentOverwhelm = 3, TalentSummon = 20, TalentResearch = 6;
    static readonly int[] MapNavFailCodes = { 9504, 5300053, 9510, 1500198 };

    sealed class MapTarget
    {
        public int Pack, Map;
        public string PackName = "", Name = "";
        public HashSet<int> Items = new HashSet<int>();
        public bool Gap;
        public double Value;   // 全部没开时吸收一次值多少金币：宝箱里食物 / 材料的期望数量 × 出售日价
    }

    string mapProgressPath;
    JObject mapProgress;          // { kind, week, maps: { "pack:map": { chestOpen, chestTotal, monDone, monTotal, onceDone, onceTotal, left, at, note } } }
    JObject mapStatus = new JObject();
    List<MapTarget> mapTargetsCache;
    float mapTargetsAt = -999f;
    readonly List<string> mapTomorrow = new List<string>();
    readonly Dictionary<int, bool> mapTalentOut = new Dictionary<int, bool>();

    static string MapKey(int pack, int map) { return pack + ":" + map; }

    static string MapWeek()
    {
        // 没登录 / 没进大厅不问：游戏算重置时间要读配置表，表没开会弹错误窗
        if (!TradeData.GameReady() || !LoggedIn()) return "";
        try
        {
            var t = ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.GetWeeklyResetTime();
            return t.Year < 2020 ? "" : t.ToString("yyyy-MM-dd HH:mm");   // 没登录时服务器时间是 0，算出 1970 年：当作没读到
        }
        catch { return ""; }
    }

    JObject MapProgress()
    {
        if (mapProgressPath == null) mapProgressPath = Path.Combine(Path.GetDirectoryName(tradePlanPath), "map-progress.json");
        string week = MapWeek();
        if (mapProgress == null)
        {
            try { if (File.Exists(mapProgressPath)) mapProgress = JObject.Parse(File.ReadAllText(mapProgressPath)); } catch { mapProgress = null; }
        }
        if (mapProgress == null || (string)mapProgress["kind"] != "map-progress" || (week != "" && (string)mapProgress["week"] != week))
            mapProgress = new JObject { { "kind", "map-progress" }, { "week", week }, { "maps", new JObject() } };
        return mapProgress;
    }

    void MapSaveProgress()
    {
        try { MapProgress(); WriteAtomic(mapProgressPath, mapProgress.ToString(Newtonsoft.Json.Formatting.Indented)); } catch { }
    }

    JObject MapEntry(int pack, int map) { return MapProgress()["maps"][MapKey(pack, map)] as JObject; }

    // 这张图本周还剩多少（读不到 = -1）：每周宝箱没开的 + 野外奖励怪没清的 + 一次性物件没拿的
    int MapLeft(int pack, int map)
    {
        var e = MapEntry(pack, map);
        if (e == null || (bool?)e["openKnown"] == false) return -1;   // 没在那张卡带里读过已开多少：当作不知道（排序时当剩很多）
        return Math.Max(0, (int)e["chestTotal"] - (int)e["chestOpen"]) + Math.Max(0, (int)e["monTotal"] - (int)e["monDone"]) + Math.Max(0, (int)e["onceTotal"] - (int)e["onceDone"])
            + Math.Max(0, ((int?)e["wayTotal"] ?? 0) - ((int?)e["wayDone"] ?? 0));
    }

    // ---------- 有材料的图（公共库，全部卡带） ----------
    List<MapTarget> MapTargets()
    {
        if (mapTargetsCache != null && Time.realtimeSinceStartup - mapTargetsAt < 60f && mapTargetsChanges == PackCache.Changes) return mapTargetsCache;
        mapTargetsChanges = PackCache.Changes;
        var list = new List<MapTarget>();
        var maps = TradeData.Table<MapTable>("MapTable", r => r.Id);
        var boxes = TradeData.Table<RandomBoxTable>("RandomBoxTable", r => r.Id);
        var groups = TradeData.Table<RewardGroupTable>("RewardGroupTable", r => r.Id);
        var byKey = new Dictionary<string, MapTarget>();
        foreach (var row in TradeData.Rows<MapRewardTable>("MapRewardTable"))
        {
            var items = new List<int>();
            if (row.RewardType == 9)
            {
                RandomBoxTable box; RewardGroupTable group;
                if (boxes.TryGetValue(row.RewardId, out box) && groups.TryGetValue(box.RewardGroupId, out group))
                    for (int i = 0; i < group.ItemId.Count; i++)
                    {
                        int type = i < group.ItemType.Count ? group.ItemType[i] : 0;
                        if (type == 5 || type == 8) items.Add(group.ItemId[i]);
                    }
            }
            else if (row.RewardType == 5 || row.RewardType == 8) items.Add(row.RewardId);
            if (items.Count == 0 || row.PackId <= 0 || row.MapId <= 0) continue;
            string key = MapKey(row.PackId, row.MapId);
            MapTarget t;
            if (!byKey.TryGetValue(key, out t))
            {
                MapTable m;
                maps.TryGetValue(row.MapId, out m);
                byKey[key] = t = new MapTarget { Pack = row.PackId, Map = row.MapId, PackName = TradePackName(row.PackId), Name = m == null ? "地图 " + row.MapId : TradeData.Text(m.MapNameTextId) };
                if (String.IsNullOrEmpty(t.Name)) t.Name = "地图 " + row.MapId;
                list.Add(t);
            }
            foreach (int id in items) t.Items.Add(id);
        }
        var priceOf = new Dictionary<long, double>();
        foreach (var r in TradeData.Rows<SellItemTable>("SellItemTable"))
            if (r.PremiumPriceType == 1 && r.ElementType != 10) { long k = (long)r.ElementType << 32 | (uint)r.ElementId; if (!priceOf.ContainsKey(k)) priceOf[k] = TradeSellHigh(r); }
        // 卡带设计缓存里扫出来的图（吸收宝箱能出食物 / 材料的）补进来：地图奖励表里没列、要扫卡带库才知道的图
        foreach (var e in PackCache.Cached())
        {
            int pack = (int?)e["pack"] ?? 0;
            if (pack <= 0 || PackCache.Empty(e)) continue;
            foreach (var a in (JArray)e["absorb"])
            {
                int mapId = (int?)a["mapId"] ?? 0;
                var ids = ((JArray)a["items"] ?? new JArray()).Select(x => (int?)x["id"] ?? 0).Where(x => x > 0).ToList();
                if (mapId <= 0 || ids.Count == 0) continue;
                string key = MapKey(pack, mapId);
                MapTarget t;
                if (!byKey.TryGetValue(key, out t))
                {
                    MapTable m;
                    maps.TryGetValue(mapId, out m);
                    byKey[key] = t = new MapTarget { Pack = pack, Map = mapId, PackName = TradePackName(pack), Name = m == null ? "地图 " + mapId : TradeData.Text(m.MapNameTextId) };
                    if (String.IsNullOrEmpty(t.Name)) t.Name = (string)a["map"] ?? "地图 " + mapId;
                    list.Add(t);
                }
                foreach (int id in ids) t.Items.Add(id);
                t.Value = 0;
                foreach (var x in (JArray)a["items"])
                {
                    double each;
                    if (priceOf.TryGetValue((long)((int?)x["type"] ?? 0) << 32 | (uint)((int?)x["id"] ?? 0), out each)) t.Value += ((double?)x["exp"] ?? 0) * each;
                }
            }
        }
        mapTargetsCache = list;
        mapTargetsAt = Time.realtimeSinceStartup;
        return list;
    }

    // 能跑图的卡带：开放了，剧情也打完了（没打完的门没开、走动会触发剧情）
    static bool MapPackOpen(int pack)
    {
        return TradePackMovable(pack) && TradePackStory(pack) == 0;
    }

    // 这张图现在去值多少：全部宝箱的价值 × 本周还没开的比例（没读到过的当全没开），出料理缺口素材的 ×1.5
    long MapScore(MapTarget t)
    {
        double part = 1;
        var e = MapEntry(t.Pack, t.Map);
        if (e != null && (bool?)e["openKnown"] != false && (int)e["chestTotal"] > 0) part = Math.Max(0, (int)e["chestTotal"] - (int)e["chestOpen"]) / (double)(int)e["chestTotal"];
        return (long)Math.Round(t.Value * part * (t.Gap ? 1.5 : 1));
    }

    // 今天还能吸收几次（没体检过 / 没有吸收角色 = 0）
    int MapAbsorbLeft() { return MapUsesLeft(TalentAbsorb); }

    // 这种天赋今天还能用几次：只算账号里有、能用的角色各自剩的次数，再按天赋神药（扣掉保留的）够用几次封顶。没有角色 = 0
    int MapUsesLeft(int type)
    {
        if (type == TalentAbsorb && MapNoAbsorb()) return 0;
        TradeTalent.Entry e;
        if (tradeTalents == null || !tradeTalents.TryGetValue(type, out e)) return 0;
        long money = TradeCrystal();
        bool known = money >= 0;
        money = Math.Max(0, money - Math.Max(0, TradeNum("crystalFloor", 0)));
        int total = 0;
        foreach (var row in e.Counted.OrderBy(x => x.CatalystValue))
        {
            long n = Math.Max(0, TradeTalent.LeftOf(row));
            if (known && row.CatalystValue > 0) { n = Math.Min(n, money / row.CatalystValue); money -= n * row.CatalystValue; }
            total += (int)n;
        }
        return total;
    }

    // ---------- 今天跑几张：按这个账号的吸收次数算（主人 12-22：缺五星角色的号次数少，要动态调整） ----------
    // 有宝箱的图 left 张：今天吸收 absorb 张；future 张留给周重置前后面 days 天的吸收（每天 daily 次）；
    // 还排不下的只能走过去开，平摊到今天和后面每天，今天走 walk 张；later = 今天不跑的。终端 bd2-trade.js mapQuota 同一套，改一边要改另一边
    sealed class MapQuota { public int Left, Absorb, Future, Walk, Later, Daily, Days; }
    static MapQuota MapQuotaOf(int left, int uses, int daily, int days, bool walkOn)
    {
        var q = new MapQuota { Left = left, Daily = Math.Max(0, daily), Days = Math.Max(0, days) };
        q.Absorb = Math.Min(left, Math.Max(0, uses));
        int rest = left - q.Absorb;
        q.Future = (int)Math.Min(rest, (long)q.Days * q.Daily);
        q.Walk = walkOn ? (rest - q.Future + q.Days) / (q.Days + 1) : 0;
        q.Later = rest - q.Walk;
        return q;
    }

    // 周重置前，今天之后还有几整天；读不到 = 0（当最后一天，全部今天跑）
    int MapDaysAfter()
    {
        try { return Math.Max(0, (int)Math.Floor((ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.GetWeeklyResetTime() - TradeServerNow()).TotalDays)); }
        catch { return 0; }
    }

    // 试走（trade-plan.json map.dry = 1，页面上没有）：只走到图里，不召集 / 压制 / 吸收 / 拾取，不耗本周的宝箱。测找路和躲怪用（主人 12-22：宝箱测一张少一张）
    bool MapDry() { return TradeNum("map.dry", 0) != 0; }

    MapQuota MapToday(int left)
    {
        if (MapDry()) return new MapQuota { Left = left, Walk = left };
        bool talents = TradeNum("map.talents", 1) != 0, spread = TradeNum("map.spread", 1) != 0;
        TradeTalent.Entry e;
        int daily = talents && tradeTalents != null && tradeTalents.TryGetValue(TalentAbsorb, out e) ? e.DailyLimit : 0;
        return MapQuotaOf(left, talents ? MapAbsorbLeft() : 0, daily, spread ? MapDaysAfter() : 0, TradeNum("map.walk", 1) != 0 && TradeNum("map.collect", 1) != 0);
    }
    MapQuota mapQuota;                                        // 最近一次排的
    readonly HashSet<MapTarget> mapLater = new HashSet<MapTarget>();   // 今天不跑的
    readonly HashSet<int> mapTodo = new HashSet<int>();       // 今天要跑、还没跑到的图（召集 / 压制先留给它们）

    // 跑的顺序（终端 bd2-trade.js mapOrder 同一套，改一边要改另一边）：本周拿完的不跑；按价值从高到低，
    // 再按料理缺口、本周剩得多的（没读到过的当剩很多）。吸收每天只有几次，所以最前面 = 最值钱的几张（张数 = 今天剩的吸收次数），
    // 后面是其余的；两段里面各自按卡带归拢（卡带的先后 = 它最靠前那张图的先后），少来回切卡带
    List<MapTarget> MapOrder(List<MapTarget> targets, bool plan = false)
    {
        var sorted = targets.Select(t => new { t, left = MapLeft(t.Pack, t.Map), score = MapScore(t) })
            .Where(x => x.left != 0)
            .OrderByDescending(x => x.score).ThenByDescending(x => x.t.Gap).ThenByDescending(x => x.left < 0 ? int.MaxValue : x.left).ThenBy(x => x.t.Pack).ThenBy(x => x.t.Map).ToList();
        int valued = sorted.Count(x => x.score > 0);
        if (plan)
        {
            // 最值钱的先吸收，接着的留给后面几天吸收，再往后排不下的今天走过去开一部分；没宝箱的图（怪、一次性、传送点）今天顺路跑
            var q = mapQuota = MapToday(valued);
            var list = sorted.Select(x => x.t).ToList();
            var today = list.Skip(q.Absorb + q.Future).Take(q.Walk).Concat(list.Skip(valued)).ToList();
            var later = list.Skip(q.Absorb).Take(q.Future).Concat(list.Take(valued).Skip(q.Absorb + q.Future + q.Walk)).ToList();
            mapLater.Clear();
            foreach (var t in later) mapLater.Add(t);
            return MapByPack(list.Take(q.Absorb).ToList()).Concat(MapByPack(today)).Concat(MapByPack(later)).ToList();
        }
        int top = Math.Min(MapAbsorbLeft(), valued);
        return MapByPack(sorted.Take(top).Select(x => x.t).ToList()).Concat(MapByPack(sorted.Skip(top).Select(x => x.t).ToList())).ToList();
    }

    static List<MapTarget> MapByPack(List<MapTarget> list)
    {
        var first = new Dictionary<int, int>();
        for (int i = 0; i < list.Count; i++) if (!first.ContainsKey(list[i].Pack)) first[list[i].Pack] = i;
        return list.OrderBy(t => first[t.Pack]).ToList();   // OrderBy 是稳定的：卡带里面保持原顺序
    }

    void MapMarkGaps(List<MapTarget> targets)
    {
        try
        {
            var sellRows = TradeData.Table<SellItemTable>("SellItemTable", r => r.Id).Values.Where(r => r.PremiumPriceType == 1 && r.ElementType != 10).ToList();
            TradeCookAlloc(sellRows);
        }
        catch { }
        foreach (var t in targets) t.Gap = t.Items.Overlaps(tradeCookGapIds);
    }

    // ---------- 按图读进度 ----------
    // 图的结构（宝箱组 / 一次性物件组 / 调查点和总数）来自卡带设计缓存 PackCache（扫一次固化，0.1.31）；已开多少是账号数据，每次实时读，不开库。
    // 未解锁的卡带不读。返回 "" = 读了，否则是原因
    string MapRefreshPack(int pack)
    {
        if (pack <= 0) return "卡带编号不对";
        string why;
        var entry = PackCache.Peek(pack, out why);
        if (entry == null) return why;
        bool current = TradePackNow() == pack;
        foreach (var t in MapTargets().Where(x => x.Pack == pack)) MapRefreshMap(pack, t.Map, current, entry);
        MapSaveProgress();
        return "";
    }

    float mapPackNext;

    // 已解锁、还没缓存（或缓存过期 / 版本变了）的卡带：大厅里每秒扫一张（一次打开太多库会卡一下）
    void MapPackTick()
    {
        float now = Time.realtimeSinceStartup;
        if (now < mapPackNext || tradeRunning || !TradeCanRead() || !TradeFieldIdle()) return;
        mapPackNext = now + 1f;
        if (mapPackAllDone) return;
        var targets = MapTargets();
        var all = PackCache.AllPacks();   // 全部已解锁卡带都扫（不只跑图目标里的）；未解锁的 Peek 返回「未解锁」，不碰
        foreach (int p in all)
        {
            string why;
            if (PackCache.Peek(p, out why) != null || why == "未解锁" || mapPackTried.Contains(p)) continue;
            mapPackTried.Add(p);   // 这次进游戏每张只试一次扫描（文件没下载等失败的不反复开）
            int pack = p;
            try { PackCache.Get(pack, targets.Where(t => t.Pack == pack).Select(t => t.Map), out why); } catch (Exception error) { log.LogWarning("卡带 " + pack + " 扫描出错：" + error.Message); }
            if (why == "") MapRefreshPack(pack);
            return;
        }
        // 一轮走完：全部已解锁卡带不是有缓存就是试过了
        mapPackAllDone = true;
        var stats = PackCache.Stats(all);
        log.LogInfo("卡带设计缓存：本次扫描 " + PackCache.Scans + " 张，命中缓存 " + PackCache.Hits + " 张，无材料 " + (int)stats["empty"] + " 张"
            + "（已解锁 " + (int)stats["unlocked"] + "、未解锁 " + (int)stats["locked"] + (((JArray)stats["pending"]).Count > 0 ? "、没扫到 " + string.Join("、", ((JArray)stats["pending"]).Select(x => (string)x).ToArray()) : "") + "）");
    }
    readonly HashSet<int> mapPackTried = new HashSet<int>();
    bool mapPackAllDone;
    int mapTargetsChanges = -1;

    void MapRefreshMap(int pack, int map, bool current, JObject entry)
    {
        var old = MapEntry(pack, map);
        var e = new JObject { { "chestOpen", 0 }, { "chestTotal", 0 }, { "monDone", 0 }, { "monTotal", 0 }, { "onceDone", 0 }, { "onceTotal", 0 }, { "wayDone", 0 }, { "wayTotal", 0 }, { "at", DateTime.UtcNow.ToString("o") } };
        try
        {
            var p = PackCache.Progress(entry, pack, map, current);
            if (p != null)
            {
                e["chestTotal"] = p[1]; e["onceTotal"] = p[3];
                // 只有传送点、没有东西拿的图（狩猎场、城镇角落）不专门为传送点去
                if (p[1] + p[3] > 0 && TradeNum("map.way", 1) != 0) { e["wayTotal"] = p[5]; e["wayDone"] = current ? p[4] : old == null ? 0 : (int?)old["wayDone"] ?? 0; }
                if (current) { e["chestOpen"] = p[0]; e["onceDone"] = p[2]; e["openKnown"] = true; }
                else if (old != null && (bool?)old["openKnown"] != false && old["chestOpen"] != null)
                {
                    // 别的卡带：已开 / 已拿沿用上次在那张卡带里读到的（不发请求读不到）
                    e["chestOpen"] = old["chestOpen"]; e["onceDone"] = old["onceDone"]; e["openKnown"] = true; e["openAt"] = old["openAt"] ?? old["at"];
                }
                else e["openKnown"] = false;
                if (current) e["openAt"] = e["at"];
            }
        }
        catch (Exception error) { e["note"] = "宝箱 / 一次性物件没读到：" + error.Message; }
        if (current)
        {
            try
            {
                List<object> regen; int left;
                MapUI.GetRegenRewardInfos(map, out regen, out left);
                foreach (var o in regen)
                {
                    var mon = o as ὩὩὯὥὧὫὭὭὯὣὤ;
                    if (mon != null) { e["monDone"] = mon.ὫὤὨὯὧὧὥὭὭὣὢ; e["monTotal"] = mon.ὡὦὮὧὨὥὢὠὦὪὤ; }
                }
            }
            catch (Exception error) { e["note"] = ((string)e["note"] ?? "") + " 野外奖励怪没读到：" + error.Message; }
        }
        else if (old != null)
        {
            // 野外奖励怪只有在那张卡带里才读得到：沿用上次在那里读到的
            e["monDone"] = old["monDone"]; e["monTotal"] = old["monTotal"];
        }
        ((JObject)MapProgress()["maps"])[MapKey(pack, map)] = e;
    }

    // 按卡带的计数（PackRewardObjectCountInfo：调查 / 一次性 / 宝箱 / 遗失硬币的 Count / MaxCount），游戏没请求过就是空
    static JArray MapPackCounts()
    {
        var arr = new JArray();
        try
        {
            var f = typeof(ὪὮὣὫὮὮὣὩὥὯὠ).GetField("ὠὢὮὧὫὭὭὡὭὬὬ", BindingFlags.NonPublic | BindingFlags.Static);
            var list = f == null ? null : f.GetValue(null) as List<PackRewardObjectCountInfo>;
            if (list != null) foreach (var x in list) if (x != null) arr.Add(new JObject { { "pack", x.PackId }, { "type", x.Type.ToString() }, { "count", x.Count }, { "max", x.MaxCount } });
        }
        catch { }
        return arr;
    }

    JObject MapTalentJson(int type)
    {
        TradeTalent.Entry e;
        var o = new JObject { { "used", -1 }, { "limit", 0 }, { "ok", false } };
        if (tradeTalents != null && tradeTalents.TryGetValue(type, out e))
        {
            o["used"] = e.UsedToday;
            o["limit"] = e.DailyLimit;
            o["ok"] = e.Best != null;
            o["who"] = e.Best == null ? "" : e.Best.Name;
        }
        return o;
    }

    // 预览（30 秒一次，和出售预览一起）：进度、天赋次数、今天的顺序，写进 trade-status.json 的 map
    void MapPreview()
    {
        if (!TradeCanRead()) return;   // 标题 / 断线 / 加载中不读，保留上一次的结果
        if (MapWeek() == "") return;
        if (!tradeRunning)
        {
            try { tradeTalents = TradeTalent.Check(); } catch { }
            // 所有已解锁、有缓存的卡带都实时算一遍进度（不开库，便宜）
            foreach (int pack in MapTargets().Select(t => t.Pack).Distinct()) { try { MapRefreshPack(pack); } catch { } }
        }
        var targets = MapTargets();
        MapMarkGaps(targets);
        var order = MapOrder(targets.Where(t => MapPackOpen(t.Pack)).ToList(), true);
        var maps = new JArray();
        foreach (var t in targets.OrderBy(x => x.Pack).ThenBy(x => x.Map))
        {
            var e = MapEntry(t.Pack, t.Map);
            int idx = order.IndexOf(t);
            maps.Add(new JObject { { "pack", t.Pack }, { "packName", t.PackName }, { "map", t.Map }, { "name", t.Name }, { "gap", t.Gap }, { "open", MapPackOpen(t.Pack) }, { "story", TradePackStory(t.Pack) },
                { "order", idx }, { "later", mapLater.Contains(t) }, { "value", MapScore(t) }, { "progress", e == null ? null : e.DeepClone() }, { "left", MapLeft(t.Pack, t.Map) } });
        }
        mapStatus = new JObject { { "week", MapWeek() }, { "maps", maps }, { "packCounts", MapPackCounts() },
            { "packCache", PackCache.Stats(PackCache.AllPacks()) },
            { "talents", new JObject { { "summon", MapTalentJson(TalentSummon) }, { "overwhelm", MapTalentJson(TalentOverwhelm) }, { "absorb", MapTalentJson(TalentAbsorb) } } },
            { "quota", new JObject { { "left", mapQuota.Left }, { "absorb", mapQuota.Absorb }, { "walk", mapQuota.Walk }, { "future", mapQuota.Future }, { "later", mapQuota.Later }, { "daily", mapQuota.Daily }, { "days", mapQuota.Days } } },
            { "tomorrow", new JArray(mapTomorrow.ToArray()) } };
    }

    // ================= 自动跑图（跑商的一步，id = "map"） =================
    IEnumerator MapRunStep()
    {
        if (!TradeEnabled) { TradeBlocked("跑图"); yield break; }
        mapTomorrow.Clear();
        mapTalentOut.Clear();
        var targets = MapTargets();
        MapMarkGaps(targets);
        var chosen = TradeInts("map.packs");
        var open = targets.Where(t => MapPackOpen(t.Pack) && (chosen.Count == 0 || chosen.Contains(t.Pack))).ToList();
#if !RELEASE
        if (testMap > 0) open = open.Where(t => t.Map == testMap).ToList();
#endif
        var order = MapOrder(open, true);
        var quota = mapQuota;
        var later = new HashSet<MapTarget>(mapLater);   // 跑的途中刷新进度会重排，这一轮按开头定的
        var toAbsorb = new HashSet<MapTarget>(order.Take(quota.Absorb));
        mapTodo.Clear();
        foreach (var t in order) if (!later.Contains(t)) mapTodo.Add(t.Map);
        int maxMaps = (int)Math.Max(0, TradeNum("map.max", 0));
        var unread = targets.Where(t => TradePackMovable(t.Pack) && TradePackStory(t.Pack) != 0).GroupBy(t => t.PackName).Select(g => g.Key).ToList();
        if (unread.Count > 0) TradeSay("剧情没打完、不跑的卡带 " + unread.Count + " 张：" + string.Join("、", unread.ToArray()));
        TradeSay("跑图：有材料的图 " + targets.Count + " 张，能跑的 " + open.Count + " 张，本周还要跑 " + order.Count + " 张" + (order.Count(t => t.Gap) > 0 ? "（其中 " + order.Count(t => t.Gap) + " 张出料理缺口素材，先跑）" : ""));
        if (order.Count == 0) { tradeStepNote = "本周能跑的图都跑完了"; yield break; }
        TradeSay("今天的安排：吸收 " + quota.Absorb + " 张" + (quota.Walk > 0 ? "、走过去开 " + quota.Walk + " 张" : "") + (quota.Later > 0 ? "，留到后面 " + quota.Later + " 张（离周重置还有 " + quota.Days + " 天，每天能吸收 " + quota.Daily + " 次）" : "")
            + "；压制还能用 " + MapUsesLeft(TalentOverwhelm) + " 次、召集 " + MapUsesLeft(TalentSummon) + " 次");
        int doneMaps = 0, index = 0, failedRow = 0;
        // 顺序里同一张卡带可能出现两段（值钱的几张在前、其余在后），按连着的一段一段跑
        var runs = new List<List<MapTarget>>();
        foreach (var t in order) { if (runs.Count == 0 || runs[runs.Count - 1][0].Pack != t.Pack) runs.Add(new List<MapTarget>()); runs[runs.Count - 1].Add(t); }
        foreach (var packGroup in runs)
        {
            int packId = packGroup[0].Pack;
            if (maxMaps > 0 && doneMaps >= maxMaps) { foreach (var t in packGroup) mapTomorrow.Add(t.PackName + " · " + t.Name + "（这轮跑满 " + maxMaps + " 张）"); continue; }
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            if (packGroup.All(t => MapDefer(t, later))) { foreach (var t in packGroup) mapTomorrow.Add(t.PackName + " · " + t.Name + "（排在后面几天）"); index += packGroup.Count; continue; }
            var packBox = new TradeBox();
            yield return TradeRunStack(TradeEnterPack(packId), packBox);
            if (packBox.Why != "")
            {
                if (packBox.Value != 1) throw new TradeFail(packBox.Why, (int)packBox.Value);
                TradeSay(TradePackName(packId) + " 跳过：" + packBox.Why);
                if (++failedRow >= 5) throw new TradeFail("连续 5 次都没跑成，跑图停下（最后一次：" + packBox.Why + "）", 1);
                foreach (var t in packGroup) mapTomorrow.Add(t.PackName + " · " + t.Name + "（进不去卡带）");
                index += packGroup.Count;
                continue;
            }
            MapRefreshPack(packId);
            foreach (var t in packGroup)
            {
                index++;
                mapTodo.Remove(t.Map);
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                TradeNewDay();
                if (maxMaps > 0 && doneMaps >= maxMaps) { mapTomorrow.Add(t.PackName + " · " + t.Name + "（这轮跑满 " + maxMaps + " 张）"); continue; }
                if (MapDefer(t, later)) { mapTomorrow.Add(t.PackName + " · " + t.Name + "（排在后面几天）"); continue; }
                if (toAbsorb.Contains(t) && quota.Days > 0 && quota.Daily > 0 && MapOut(TalentAbsorb)) { mapTomorrow.Add(t.PackName + " · " + t.Name + "（今天吸收用完，后面几天再吸）"); continue; }
                if (!MapCanProgress()) { mapTomorrow.Add(t.PackName + " · " + t.Name + "（今天吸收 / 召集 / 压制次数用完）"); continue; }
                if (MapLeft(t.Pack, t.Map) == 0 && !MapDry()) { TradeSay(t.Name + "：本周已经拿完，跳过"); continue; }
                var box = new TradeBox();
                var was = MapActKeys.Select(k => TradeTotal(k)).ToArray();
                yield return TradeRunStack(MapRunOne(t, index, order.Count), box);
                TradeBook("map", MapAct(t, was, box.Why));   // 停止 / 出错的也先记下已经拿到的
                if (box.Why != "")
                {
                    if (box.Value == 0) throw new TradeFail("玩家点了停止", 0);
                    if (box.Value >= 2) throw new TradeFail(box.Why, (int)box.Value);
                    TradeSay(t.Name + " 跳过：" + box.Why);
                    mapTomorrow.Add(t.PackName + " · " + t.Name + "（" + box.Why + "）");
                    if (++failedRow >= 5) throw new TradeFail("连续 5 张图都没跑成，跑图停下（最后一张：" + box.Why + "）", 1);
                }
                else { doneMaps++; failedRow = 0; tradeTotals["maps"] = doneMaps; }
                if (TradePackNow() == t.Pack) { MapRefreshPack(t.Pack); }
                try { MapPreview(); } catch { }   // 跑的时候也刷新终端 / F10 的进度（冷审低）
                yield return TradeCloseAll();
            }
        }
        if (doneMaps == 0 && failedRow == 0) tradeStepNote = "今天该跑的都跑完了" + (mapTomorrow.Count > 0 ? "，剩下 " + mapTomorrow.Count + " 张排在后面几天" : "");
        if (mapTomorrow.Count > 0) TradeSay("明天继续：" + string.Join("；", mapTomorrow.Take(20).ToArray()) + (mapTomorrow.Count > 20 ? " 等 " + mapTomorrow.Count + " 张" : ""));
    }

    // 排在后面几天的图今天不跑；今天的都跑完了吸收还有剩（跑的途中升了星、有的图没跑成），就接着吸收下一张
    bool MapDefer(MapTarget t, HashSet<MapTarget> later)
    {
        return later.Contains(t) && (MapScore(t) <= 0 || TradeNum("map.talents", 1) == 0 || MapOut(TalentAbsorb) || MapAbsorbLeft() == 0);
    }

    // 召集 / 压制能不能用在路过的图上：这张图本来就在今天的名单里，或者留够名单里每张一次之后还有富余
    bool MapSpare(int type, int map) { return !MapOut(type) && (mapTodo.Contains(map) || MapUsesLeft(type) > mapTodo.Count); }

    // 还有没有能推进的：召集 / 压制 / 吸收还有次数，或者「走过去开」开着（走过去不花次数）
    bool MapCanProgress()
    {
        if (TradeNum("map.walk", 1) != 0) return true;
        foreach (int type in new[] { TalentSummon, TalentOverwhelm, TalentAbsorb }) if (!MapOut(type)) return true;
        return false;
    }

    // 录演示用（trade-plan.json map.noAbsorb = 1，页面上没有）：当吸收用完，宝箱全部走过去开。发布版没有这个开关
    bool MapNoAbsorb()
    {
#if !RELEASE
        return TradeNum("map.noAbsorb", 0) != 0;
#else
        return false;
#endif
    }

    bool MapOut(int type)
    {
        if (type == TalentAbsorb && MapNoAbsorb()) return true;
        bool v;
        if (mapTalentOut.TryGetValue(type, out v)) return v;
        TradeTalent.Entry e;
        if (tradeTalents != null && tradeTalents.TryGetValue(type, out e))
        {
            if (e.Best == null) return mapTalentOut[type] = true;
            if (e.DailyLimit > 0 && e.Left == 0) return mapTalentOut[type] = true;
        }
        return false;
    }

    // 这张图做了什么（记进当天的账本）；什么都没做就不留动作
    static readonly string[] MapActKeys = { "absorb", "summon", "overwhelm", "picked" };

    JObject MapAct(MapTarget t, long[] was, string why)
    {
        var act = TradeAct("map", t.Name);
        act["pack"] = t.PackName;
        bool any = false;
        for (int i = 0; i < MapActKeys.Length; i++)
        {
            long n = TradeTotal(MapActKeys[i]) - was[i];
            if (n > 0) { act[MapActKeys[i]] = n; any = true; }
        }
        if (why != "") act["why"] = why;
        return any ? act : null;
    }

    // 这张图本周开了几个宝箱（试走前后各记一次，看得出途中有没有被别的动作顺手开掉）
    string MapChestText(MapTarget t)
    {
        var e = MapEntry(t.Pack, t.Map);
        if (e == null || (bool?)e["openKnown"] == false) return "没读到";
        return "已开 " + (int)e["chestOpen"] + " / " + (int)e["chestTotal"];
    }

    IEnumerator MapRunOne(MapTarget t, int index, int count)
    {
        TradeSay("—— 第 " + index + " / " + count + " 张：" + t.PackName + " · " + t.Name + (t.Gap ? "（出料理缺口素材）" : "") + " ——");
        string chestWas = MapDry() ? MapChestText(t) : "";
        yield return MapGo(t);
        if (MapDry())
        {
            MapRefreshPack(t.Pack);
            string chestNow = MapChestText(t);
            TradeSay("试走到了 " + t.Name + "，什么都没拿。本周宝箱：走之前" + chestWas + "，走之后" + chestNow);
            yield break;
        }
        if (TradeNum("map.talents", 1) != 0)
        {
            yield return MapUseTalent(TalentSummon, "召集");
            yield return MapUseTalent(TalentOverwhelm, "压制");
            yield return MapUseTalent(TalentAbsorb, "吸收");
        }
        if (TradeNum("map.collect", 1) != 0) yield return MapCollect(t);
    }

    // ---------- 去目标图：按目标图里的门下游戏自己的自动移动，游戏找通往它的第一扇门；到了就清导航 ----------
    static int MapNow()
    {
        try { var f = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ; return f == null || f.ὮὮὧὧὩὤὯὥὢὦὤ == null ? 0 : f.ὮὮὧὧὩὤὯὥὢὦὤ.Id; } catch { return 0; }
    }

    static string MapNavFail()
    {
        string text = CraftNoticeText();
        if (text == "") return "";
        foreach (int code in MapNavFailCodes)
        {
            try { string s = ὢὦὢὥὣὭὤὩὯὬὨ.ὤὢὮὨὠὧὦὣὡὠὬ(code); if (MapTextMatch(text, s)) return code + "（" + s + "）"; } catch { }
        }
        return "";
    }

    // 游戏文字里可能有 {0} 这样的占位：按占位拆开，每一段都在提示里才算
    static bool MapTextMatch(string text, string pattern)
    {
        if (String.IsNullOrEmpty(pattern)) return false;
        var parts = System.Text.RegularExpressions.Regex.Split(pattern, "\\{\\d+[^}]*\\}").Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        return parts.Sum(x => x.Length) >= 2 && parts.All(text.Contains);
    }

    static void MapClearNav()
    {
        try { var nav = gamfs.Singleton<QuestNavigationManager>.ὯὥὣὭὮὡὯὠὨὭὦ; if (nav != null && nav.ὥὥὤὫὤὤὪὮὮὫὤ) nav.ClearQuestNav(); } catch { }
    }

    // 玩家移动控制器直接走到坐标（同玩家点地移动）。arrive = 到了算几米；gate = 走进门（切了图就算完）
    sealed class MapWalk { public bool Failed, Started, Arrived, Fought, Slow, Evicted; public string Why = ""; }

    // ---------- 加速跑（飞奔天赋，类型 13）：路远时先开再走，路上到时间了还剩很远就停下续一次 ----------
    const float MapSpeedFar = 35f;   // 剩下的路超过这么多米才值得开（开一次要停两三秒）
    bool mapSpeedOut;                // 这一轮用不了（没有角色、天赋神药不够、连着没生效）
    int mapSpeedMiss;

    static bool MapSpeeding()
    {
        try
        {
            ὪὥὪὡὭὩὬὩὥὪὡ d;
            var m = TalentSkillManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            return m != null && m.TryGetTalentSkillDurationData(ὢὮὭὠὮὨὥὨὯὩὪ.MoveSpeedUp, out d) && d != null && d.ὬὬὮὠὫὢὠὧὦὭὫ && d.ὪὪὥὢὢὯὨὨὠὤὬ > 1f;
        }
        catch { return false; }
    }

    bool MapSpeedWanted(Vector3 target)
    {
        if (mapSpeedOut || TradeNum("map.speed", 1) == 0) return false;
        var pl = TradePlayer();
        return pl != null && Vector3.Distance(pl.transform.position, target) > MapSpeedFar && !MapSpeeding();
    }

    static bool MapSpeedReady(TalentSkillTable row)
    {
        try { long cool = ὮὪὯὧὬὠὠὣὠὧὠ.ὯὠὨὡὯὧὯὪὭὩὦ(row.GroupId); return cool <= 0 || ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.UnixTimeStampToDateTime(cool) <= TradeServerNow(); } catch { return true; }
    }

    // 开加速跑只是为了省时间：没开成就照常走，停止 / 整轮停的照样往上报
    // ---------- 隐身（类型 17）：守卫看见人会把人赶回去（神圣审判 14，12-22 实机），追人的怪会拉进战斗；隐身时它们发现不了（AIController.cs:1271 / :1319）----------
    const int TalentStealth = 17;
    bool mapHideOut;
    int mapHideMiss;
    int mapHideMap;   // 在这张图被赶回来过：之后每段路都先隐身

    static bool MapHiding()
    {
        try
        {
            ὪὥὪὡὭὩὬὩὥὪὡ d;
            var m = TalentSkillManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            return m != null && m.TryGetTalentSkillDurationData(ὢὮὭὠὮὨὥὨὯὩὪ.Stealth, out d) && d != null && d.ὪὪὥὢὢὯὨὨὠὤὬ > 0f;
        }
        catch { return false; }
    }

    // 压制过后还剩怪或守卫、离要走的直线 15 米以内：先隐身
    bool MapHideWanted(Vector3 target)
    {
        if (mapHideOut || TradeNum("map.hide", 1) == 0 || TradeNum("map.talents", 1) == 0 || MapHiding()) return false;
        var pl = TradePlayer();
        if (pl == null) return false;
        Vector3 a = pl.transform.position, ab = target - a;
        if (ab.magnitude < 6f) return false;
        if (mapHideMap == MapNow()) return true;
        try
        {
            foreach (var m in GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ.ὪὠὢὯὮὪὪὬὫὧὣ)
            {
                if (m == null || !m.gameObject.activeInHierarchy || m.ὭὩὧὨὩὫὪὫὡὭὡ == null || m.ὭὩὧὨὩὫὪὫὡὭὡ.ὧὦὠὮὥὫὢὭὫὭὫ == 2) continue;   // 2 = 奖励怪，不会打人
                var p = m.transform.position;
                var near = a + ab * Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude);
                if (Vector3.Distance(p, near) < 15f) return true;
            }
        }
        catch { }
        return false;
    }

    void MapBuffOut(int type) { if (type == TalentStealth) mapHideOut = true; else mapSpeedOut = true; }
    bool MapBuffMissed(int type)
    {
        int n = type == TalentStealth ? ++mapHideMiss : ++mapSpeedMiss;
        if (n >= 3) MapBuffOut(type);
        return n >= 3;
    }

    // 开一次加速跑 / 隐身：开不成不影响走路，连着 3 次不成这一轮就不用了
    IEnumerator MapBuffTry(int type)
    {
        string label = type == TalentStealth ? "隐身" : "加速跑";
        var box = new TradeBox();
        yield return TradeRunStack(MapBuffUp(type, label), box);
        if (box.Why == "") yield break;
        if (box.Value != 1) throw new TradeFail(box.Why, (int)box.Value);
        bool stop = MapBuffMissed(type);
        TradeSay(label + "没开成：" + box.Why + (stop ? "，这一轮不用了" : ""));
        yield return TradeCloseAll();
    }

    IEnumerator MapBuffUp(int type, string label)
    {
        bool hide = type == TalentStealth;
        Func<bool> on = () => hide ? MapHiding() : MapSpeeding();
        yield return TradeOpenSelfMenu();
        TalentSkillTable skill;
        yield return TradeShowTalent(type, MapSpeedReady);
        var item = TradeTalentItem(type, out skill, MapSpeedReady);
        long crystal = TradeCrystal();
        string why = item == null ? "天赋菜单里没有（没有会" + label + "的角色）" : crystal >= 0 && crystal - skill.CatalystValue < tradeCrystalFloor ? "天赋神药不够" : "";
        if (why != "") { MapBuffOut(type); TradeSay(label + "没用：" + why); yield return TradeCloseAll(); yield break; }
        if (!MapSpeedReady(skill)) { yield return TradeCloseAll(); yield break; }   // 都在冷却：这段先照常走
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeClickTalent(item, label);
        yield return TradeWait("等" + label + "生效", 10f, () => on() || CraftNoticeText() != "", 1);
        string total = hide ? "hide" : "speed";
        if (on()) { if (hide) mapHideMiss = 0; else mapSpeedMiss = 0; tradeTotals[total] = TradeTotal(total) + 1; }
        else if (MapBuffMissed(type)) TradeSay(label + "连着 3 次没生效（游戏提示：" + (CraftNoticeText() == "" ? "无" : CraftNoticeText()) + "），这一轮不用了");
        yield return TradeCloseAll();
        yield return TradeWait("开完" + label + "等能走动", 20f, () => TradeFieldIdle(), 1);
    }

    // 走过去；路上被怪拦下打了一场就等打完接着走（最多 4 场），加速跑到时间了就续上接着走（最多 12 次）
    // 走到了却没切图：过门靠碰到门的触发范围（PlayerController.OnTriggerEnter），导航终点可能停在范围外，
    // 或进范围时正好被别的动作挡掉。退回去几步，再对准触发范围的中心走，最多两次（12-22 实机：沙漠之花门 2）
    IEnumerator MapGateAgain(GateSpotData door, Vector3 back, MapWalk walk)
    {
        int here = MapNow();
        for (int i = 0; i < 2 && MapNow() == here && !TradeSwitching(); i++)
        {
            var player = TradePlayer();
            if (player == null) yield break;
            var pos = player.transform.position;
            var box = door.ὮὤὡὢὫὮὭὤὡὫὥ;
            var center = box != null ? box.bounds.center : door.ὤὫὣὭὠὡὯὣὦὯὡ;
            TradeSay("到门 " + door.ὫὪὧὥὨὣὩὯὯὮὠ + " 没切图（离门 " + Vector3.Distance(pos, center).ToString("0.0") + "，触发范围 " + (box == null ? "没有" : box.enabled + " " + box.bounds.size.ToString("0.0"))
                + (CraftNoticeText() == "" ? "" : "，游戏提示：" + CraftNoticeText()) + "），退几步再走一次");
            yield return TradeWait("等能走动", 20f, () => TradeFieldIdle(), 1);
            var away = pos + Vector3.ClampMagnitude(back - pos, 4f);
            if (Vector3.Distance(away, pos) > 1f) yield return MapWalkTo(away, 0.7f, "门边", false, walk);
            if (MapNow() != here || TradeSwitching()) yield break;
            center.y = pos.y;
            yield return MapWalkTo(center, 0.3f, "门", true, walk);
            if (walk.Failed && MapNow() == here && !TradeSwitching()) yield return MapWalkTo(door.ὤὫὣὭὠὡὯὣὦὯὡ, 0.3f, "门", true, walk);
        }
    }

    IEnumerator MapWalkTo(Vector3 target, float arrive, string what, bool gate, MapWalk walk)
    {
        int from = MapNow();
        for (int i = 0, slow = 0; i < 4; i++)
        {
            if (MapSpeedWanted(target) && slow < 12) yield return MapBuffTry(TalentSpeed);
            if (MapHideWanted(target)) yield return MapBuffTry(TalentStealth);
            walk.Evicted = walk.Failed = walk.Started = walk.Arrived = walk.Fought = walk.Slow = false;
            walk.Why = "";
            yield return MapWalkOnce(target, arrive, what, gate, walk);
            if (walk.Slow && MapNow() == from && !TradeSwitching()) { slow++; i--; if (slow >= 12) mapSpeedOut = mapHideOut = true; continue; }
            if (walk.Evicted && MapNow() == from && !TradeSwitching())
            {
                mapHideMap = from;
                bool can = !mapHideOut && TradeNum("map.hide", 1) != 0 && TradeNum("map.talents", 1) != 0;
                if (!can || i >= 3) { walk.Failed = true; walk.Why = "被这张图的守卫发现、赶回来了" + (can ? "" : "，又用不了隐身"); yield break; }
                TradeSay("走去" + what + "被守卫发现、赶回来了，隐身再走一次");
                yield return TradeWait("等能走动", 30f, () => TradeFieldIdle(), 1);
                continue;
            }
            if (!walk.Fought || walk.Arrived || MapNow() != from || TradeSwitching()) yield break;
            var pl = TradePlayer();
            if (!gate && pl != null && Vector3.Distance(pl.transform.position, target) <= arrive) yield break;
            TradeSay("走去" + what + "的路上打了一场，接着走");
            yield return TradeWait("打完等能走动", 60f, () => TradeFieldIdle(), 1);
        }
    }

    IEnumerator MapWalkOnce(Vector3 target, float arrive, string what, bool gate, MapWalk walk)
    {
        var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
        var player = TradePlayer();
        if (field == null || player == null) { walk.Failed = true; walk.Why = "找不到玩家角色"; yield break; }
        var mover = player.ὦὨὩὦὦὣὣὠὦὥὫ;
        if (!mover.CanNavReach(target)) { walk.Failed = true; walk.Why = "导航网格到不了"; yield break; }
        TradeGuard("走去" + what);
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        int startMap = MapNow();
        bool arrived = false;   // SetMoveNav 的回调是「到了」（MoveController.cs:491-498 走到终点先 StopMove 再回调），不是失败
        int again = 0;
        Action go = () =>
        {
            MapClearNav();
            if (field.ὦὩὤὪὩὢὢὮὩὧὠ == MoveController.ὨὧὥὬὥὯὬὮὬὮὦ.CharController) mover.ChangeMoveType(MoveController.ὨὧὥὬὥὯὬὮὬὮὦ.Navigation);
            player.SetMoveStart();
            var agent = mover.ὠὣὮὤὮὠὯὮὣὯὥ;
            Vector3 dest = target;
            UnityEngine.AI.NavMeshHit hit;
            if (agent != null && UnityEngine.AI.NavMesh.SamplePosition(dest, out hit, agent.height * 2f, agent.areaMask)) dest = hit.position;
            if (!mover.SetMoveNav(dest, () => { arrived = true; }, true)) { walk.Failed = true; walk.Why = "游戏算不出这条路"; }   // 第三个参数 true：路径不完整时返回 false
        };
        try { go(); }
        catch (Exception error) { walk.Failed = true; walk.Why = "下移动出错：" + error.Message; }
        if (walk.Failed) { MapStopWalk(); yield break; }
        walk.Started = true;
        float still = 0f;
        bool spedUp = MapSpeeding();   // 这一段是加速着出发的：到时间了还剩很远就停下来续
        bool hid = MapHiding();
        Vector3 last = player.transform.position;
        bool keep = false;
        try
        {
            yield return TradeWait("走去" + what, 120f, () =>
            {
                if (gate && (MapNow() != startMap || TradeSwitching())) return true;
                var pl = TradePlayer();
                if (pl == null) return false;
                if (!gate && Vector3.Distance(pl.transform.position, target) <= arrive) return true;
                if (arrived || MapNavFail() != "") return true;
                if (inBattle) { walk.Fought = true; still = 0f; last = pl.transform.position; return false; }
                // 没切图、没战斗，人却一下子跳开老远 = 被守卫发现、赶回来了
                if (Vector3.Distance(pl.transform.position, last) > 8f && Bpm() == null && MapNow() == startMap && !TradeSwitching()) { walk.Evicted = true; return true; }
                if ((spedUp && MapSpeedWanted(target) || hid && MapHideWanted(target)) && TradeFieldIdle()) { walk.Slow = true; return true; }
                // 原地不动 4 秒（被挡住、导航结束但没到）也算走完，交给调用方判断
                if (Vector3.Distance(pl.transform.position, last) < 0.05f) still += Math.Min(0.25f, Time.unscaledDeltaTime); else { still = 0f; last = pl.transform.position; }
                // 过门后游戏会再清一次移动指令，角色站着不动（12-22 实机，十次里三四次）：1 秒没动、离得还远就重新下一次
                if (still > 1f && again < 3 && TradeFieldIdle() && Vector3.Distance(pl.transform.position, target) > Math.Max(2f, arrive * 2))
                {
                    again++;
                    still = 0f;
                    try { go(); } catch { }
                    return walk.Failed;
                }
                return still > 4f && TradeFieldIdle();
            }, 1);
            if (gate && MapNow() == startMap && !TradeSwitching())
            {
                // 走到门口（到达回调可能比进门的物理触发早一帧）：再等 2.5 秒看切不切图
                float wait = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - wait < 2.5f && MapNow() == startMap && !TradeSwitching()) yield return null;
            }
            walk.Arrived = arrived;
            if (MapNavFail() != "") { walk.Failed = true; walk.Why = "导航失败：" + MapNavFail(); }
            keep = gate && (MapNow() != startMap || TradeSwitching());   // 正在切图：别 StopMove，免得把游戏设的 DontMove 改回去
        }
        finally
        {
            if (!keep) MapStopWalk();   // 停止 / 确认窗 / 超时抛出时也停住角色（复审中 1）
        }
    }

    // 进门条件里会弹提示 / 对话框的先排除（GateSpotData.cs:329-379 IsPossibleJoinGate）：路障（Type 1）、要收藏才能进的、通往狩猎场的
    // 从 from 到 target 最少还要过几扇能用的门；不经过 avoid（现在这张图）。到不了 = 99
    static int MapHops(int from, int target, int avoid)
    {
        try
        {
            var dist = new Dictionary<int, int> { { from, 0 } };
            var queue = new Queue<int>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                int at = queue.Dequeue();
                if (at == target) return dist[at];
                var map = ὨὫὣὯὣὯὪὫὦὨὫ.ὥὠὯὭὫὩὣὡὪὧὧ(at);
                if (map == null) continue;
                foreach (int id in map.GateId)
                {
                    if (!MapGateUsable(id)) continue;
                    int to = ὨὫὣὯὣὯὪὫὦὨὫ.ὤὥὧὬὨὬὤὨὡὣὥ(ὨὫὣὯὣὯὪὫὦὨὫ.ὡὭὫὡὪὡὦὮὡὧὠ(id));
                    if (to == avoid || dist.ContainsKey(to)) continue;
                    dist[to] = dist[at] + 1;
                    queue.Enqueue(to);
                }
            }
        }
        catch { }
        return 99;
    }

    static bool MapGateUsable(int gateId)
    {
        try
        {
            var dto = ὨὫὣὯὣὯὪὫὦὨὫ.ὡὭὫὡὪὡὦὮὡὧὠ(gateId);
            if (dto == null || dto.ὧὦὠὮὥὫὢὭὫὭὫ == 1) return false;
            if (dto.ὪὥὮὣὫὨὯὥὢὠὩ > 0)
            {
                var have = ὪὮὣὫὮὮὣὩὥὯὠ.ὥὪὡὩὮὫὪὬὡὧὮ();
                if (have == null || !have.ContainsKey(dto.ὪὥὮὣὫὨὯὥὢὠὩ)) return false;
            }
            var to = ὨὫὣὯὣὯὪὫὦὨὫ.ὥὠὯὭὫὩὣὡὪὧὧ(ὨὫὣὯὣὯὪὫὦὨὫ.ὤὥὧὬὨὬὤὨὡὣὥ(dto));
            if (to == null) return false;
            if (to.MapType != 1) return true;
            // MapType 1 = 有怪的野外图（试炼之路这些宝箱最多的图都是），不等于狩猎场：只有卡带库 HuntingGroundTable 里的才花行动力（归一键日常「狩猎」），不进
            if (ὭὣὩὮὦὡὬὩὥὮὠ.ὢὬὮὬὠὣὮὢὥὡὦ(to.Id)) return false;
            return !MapBagFull();
        }
        catch { return false; }
    }

    // 背包 / 装备栏超格时，从没怪的图进有怪的图游戏会弹提示窗、不让进（GateSpotData.cs:339-347）
    static bool MapBagFull()
    {
        var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
        return field.ὮὮὧὧὩὤὯὥὢὦὤ.MapType == 0 && (ὪὮὣὫὮὮὣὩὥὯὠ.ὪὨὩὢὪὧὬὧὤὫὪ || ὬὪὤὧὪὩὣὪὨὬὮ.ὢὮὡὮὩὮὫὦὩὦὠ);
    }

    // 找不到门时写进日志：地图表里这张图有哪些门、通往哪、哪些在场景里、为什么不能走
    static string MapGateNote(HashSet<int> wanted)
    {
        try
        {
            var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            var scene = field.ὮὧὫὪὨὫὣὤὦὯὨ.Where(g => g != null).ToDictionary(g => g.ὫὪὧὥὨὣὩὯὯὮὠ, g => g.gameObject.activeInHierarchy);
            var parts = new List<string>();
            foreach (int id in field.ὮὮὧὧὩὤὯὥὢὦὤ.GateId.Union(scene.Keys))
            {
                var dto = ὨὫὣὯὣὯὪὫὦὨὫ.ὡὭὫὡὪὡὦὮὡὧὠ(id);
                if (dto == null) { parts.Add(id + " 没有表"); continue; }
                int to = ὨὫὣὯὣὯὪὫὦὨὫ.ὤὥὧὬὨὬὤὨὡὣὥ(dto);
                var map = ὨὫὣὯὣὯὪὫὦὨὫ.ὥὠὯὭὫὩὣὡὪὧὧ(to);
                bool active;
                parts.Add(id + "→" + to + (map == null ? "?" : TradeData.Text(map.MapNameTextId)) + "[类型" + dto.ὧὦὠὮὥὫὢὭὫὭὫ + (dto.ὪὥὮὣὫὨὯὥὢὠὩ > 0 ? " 要收藏" + dto.ὪὥὮὣὫὨὯὥὢὠὩ : "") + (map != null && map.MapType == 1 ? ὭὣὩὮὦὡὬὩὥὮὠ.ὢὬὮὬὠὣὮὢὥὡὦ(to) ? " 狩猎场" : " 有怪" : "")
                    + (ὨὫὣὯὣὯὪὫὦὨὫ.ὧὦὤὬὬὭὮὧὬὡὪ(id) ? "" : " 任务" + dto.ὯὤὦὧὧὧὦὧὠὡὨ + "没完成") + (scene.TryGetValue(id, out active) ? active ? "" : " 没激活" : " 不在场景") + (wanted != null && wanted.Contains(id) ? " 要走" : "") + "]");
            }
            return parts.Count == 0 ? "没有门" : string.Join("，", parts.ToArray());
        }
        catch (Exception error) { return "读不出来：" + error.Message; }
    }

    static void MapStopWalk()
    {
        try
        {
            var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            var player = TradePlayer();
            if (field == null || player == null) return;
            var mover = player.ὦὨὩὦὦὣὣὠὦὥὫ;
            mover.ClearMove();
            mover.StopMove();
            mover.ChangeMoveType(MoveController.ὨὧὥὬὥὯὬὮὬὮὦ.CharController);   // 同游戏导航结束时的恢复（QuestNavigationManager.cs:805-807）
        }
        catch { }
    }

    IEnumerator MapGo(MapTarget t)
    {
        if (MapNow() == t.Map) yield break;
        yield return TradeCloseAll();
        int hops = 0;
        var seen = new Dictionary<int, int>();
        while (MapNow() != t.Map)
        {
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            if (hops >= 8) throw new TradeFail("跳了 8 扇门还没到 " + t.Name + "（现在在 " + MapNow() + " 号图）", 1);
            yield return TradeWait("等能走动（去 " + t.Name + "）", 120f, () => TradeFieldIdle(), 1);
            if (MapNow() == t.Map) break;
            int here = MapNow();
            int n; seen.TryGetValue(here, out n); seen[here] = n + 1;
            if (n >= 2) throw new TradeFail("去 " + t.Name + " 在 " + here + " 号图来回绕，停下", 1);
            yield return MapClearRoad(here);
            HashSet<int> gates;
            try { gates = ὨὫὣὯὣὯὪὫὦὨὫ.ὤὨὩὧὪὯὩὭὥὭὧ(t.Map); }   // 游戏自己的「通往那张图的门」（导航跨图同一个函数）
            catch (Exception error) { throw new TradeFail("找去 " + t.Name + " 的门出错：" + error.Message, 1); }
            var player = TradePlayer();
            var doors = new List<GateSpotData>();
            if (gates != null && player != null)
                foreach (var g in GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ.ὮὧὫὪὨὫὣὤὦὯὨ)
                    if (g != null && g.gameObject.activeInHierarchy && gates.Contains(g.ὫὪὧὥὨὣὩὯὯὮὠ) && MapGateUsable(g.ὫὪὧὥὨὣὩὯὯὮὠ)) doors.Add(g);
            if (doors.Count == 0 && MapBagFull()) throw new TradeFail("背包或装备栏超格了，游戏不让进有怪的图：先清一清再跑", 1);
            if (doors.Count == 0) TradeSay("门的情况：" + MapGateNote(gates));
            if (doors.Count == 0) throw new TradeFail("在 " + here + " 号图找不到能进的、通往 " + t.Name + " 的门（不在同一张卡带、门没加载，或门要收藏 / 是路障）", 1);
            var pos0 = player.transform.position;
            string lastWhy = "";
            // 先走过门次数最少的（游戏的名单把绕远的路也算进来，只挑最近的门会在两张图之间打转，12-22 实机：埃兰城），一样的再挑近的
            foreach (var door in doors.OrderBy(g => MapHops(g.ὥὨὥὪὧὣὨὠὠὡὧ, t.Map, here)).ThenBy(g => Vector3.Distance(pos0, g.ὤὫὣὭὠὡὯὣὦὯὡ)).Take(3))
            {
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                TradeSay("走向门 " + door.ὫὪὧὥὨὣὩὯὯὮὠ + "（" + here + " 号图 → " + t.Name + "）");
                var walk = new MapWalk();
                yield return MapWalkTo(door.ὤὫὣὭὠὡὯὣὦὯὡ, 0.5f, "门", true, walk);
                if (MapNow() == here && !TradeSwitching() && !walk.Failed) yield return MapGateAgain(door, pos0, walk);
                if (MapNow() != here || TradeSwitching()) { lastWhy = ""; break; }
                lastWhy = walk.Failed ? "走向门 " + door.ὫὪὧὥὨὣὩὯὯὮὠ + " 失败：" + walk.Why : "走到门 " + door.ὫὪὧὥὨὣὩὯὯὮὠ + " 没切图";
                TradeSay(lastWhy + "，试下一扇");
                MapCloseTalk();
                yield return TradeWait("等能走动", 20f, () => TradeFieldIdle(), 1);
            }
            if (lastWhy != "") throw new TradeFail(lastWhy, 1);
            hops++;
            yield return TradeWait("过门后等加载", 90f, () => TradeFieldIdle(), 1);
            yield return new WaitForSecondsRealtime(1f);
        }
        MapStopWalk();
        yield return TradeWait("进 " + t.Name + " 后等能走动", 60f, () => TradeFieldIdle(), 1);
        yield return new WaitForSecondsRealtime(1f);
    }

    // ---------- 召集 / 压制 / 吸收：自己的天赋菜单里点那个天赋（游戏自己查次数和目标） ----------
    // 场上还能制伏的怪。压制一次清掉整张图（TalentSkillManager.cs:2430，和距离无关）
    static int MapFoes(out int all)
    {
        int n = 0;
        all = 0;
        try
        {
            var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (field == null || field.ὪὠὢὯὮὪὪὬὫὧὣ == null) return 0;
            foreach (var m in field.ὪὠὢὯὮὪὪὬὫὧὣ) if (m != null && m.gameObject.activeInHierarchy) { all++; if (m.IsCanOverwhelm()) n++; }
        }
        catch { }
        return n;
    }

    // 路过的图：有怪就先召集 + 压制再走，不然走到门口的路上会被拦下来打（主人 12-22）
    IEnumerator MapClearRoad(int here)
    {
        if (TradeNum("map.talents", 1) == 0 || MapDry()) yield break;
        int all, foes = MapFoes(out all);
        if (all == 0) yield break;
        TradeSay(here + " 号图路上有 " + all + " 只怪，能压制的 " + foes + " 只" + (foes == 0 ? "，撞上了就自动打" : MapOut(TalentOverwhelm) ? "，但今天压制用完了，撞上了就自动打" : !MapSpare(TalentOverwhelm, here) ? "，压制只剩 " + MapUsesLeft(TalentOverwhelm) + " 次，留给今天要跑的 " + mapTodo.Count + " 张，撞上了就自动打" : "，先压制再走"));
        if (foes == 0 || !MapSpare(TalentOverwhelm, here)) yield break;
        if (mapTodo.Contains(here)) yield return MapUseTalent(TalentSummon, "召集");   // 召集是领怪的奖励，不是今天要跑的图不用
        yield return MapUseTalent(TalentOverwhelm, "压制");
    }

    IEnumerator MapUseTalent(int type, string label)
    {
        if (MapOut(type)) yield break;
        if (type == TalentAbsorb)
        {
            var got = new TradeBox();
            yield return TradeAbsorbHere(got);
            yield return TradeCloseAll();
            if (got.Ok) { tradeTotals["absorb"] = TradeTotal("absorb") + got.Count; TradeSay("吸收：" + got.Why); }
            else { TradeSay("吸收没做：" + got.Why); if (got.Stop) mapTalentOut[type] = true; }
            yield break;
        }
        yield return TradeOpenSelfMenu();
        TalentSkillTable skill;
        yield return TradeShowTalent(type);
        var item = TradeTalentItem(type, out skill);
        if (item == null) { mapTalentOut[type] = true; TradeSay(label + "：天赋菜单里没有（队里没有" + label + "角色）"); yield return TradeCloseAll(); yield break; }
        int used = ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(skill.GroupId);
        int limit = skill.ValueList.Count > 0 ? (int)skill.ValueList[0] : 0;
        if (limit > 0 && used >= limit) { mapTalentOut[type] = true; TradeSay("今天" + label + "次数用完了（" + used + " / " + limit + "）"); yield return TradeCloseAll(); yield break; }
        long crystal = TradeCrystal();
        if (crystal >= 0 && crystal - skill.CatalystValue < tradeCrystalFloor) { mapTalentOut[type] = true; TradeSay(label + "：天赋神药 " + crystal + "，要 " + skill.CatalystValue + "，低于保留下限 " + tradeCrystalFloor); yield return TradeCloseAll(); yield break; }
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeClickTalent(item, label);
        yield return TradeWait("等" + label, 30f, () => ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(skill.GroupId) > used || CraftNoticeText() != "", 1);
        int now = ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(skill.GroupId);
        if (now > used)
        {
            tradeTotals[type == TalentSummon ? "summon" : "overwhelm"] = TradeTotal(type == TalentSummon ? "summon" : "overwhelm") + (now - used);
            TradeSay(label + "：" + TradeTalentUsed(type, now, limit));
            // 召集 / 压制有动画和服务器回包（奖励弹窗），等它们结束
            yield return new WaitForSecondsRealtime(3f);
            float shown = -1f;
            yield return TradeWait("等" + label + "结束", 40f, () =>
            {
                if (!TradeTalentBusy()) return true;
                if (CraftUi<ItemGetPopupUI>(true) == null) { shown = -1f; return false; }
                if (shown < 0f) shown = Time.realtimeSinceStartup;
                return Time.realtimeSinceStartup - shown > 5f;   // 奖励窗开了 5 秒还没结束：先关窗
            }, 1);
            yield return new WaitForSecondsRealtime(1f);
            CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        }
        else TradeSay(label + "没用上（游戏提示：" + (CraftNoticeText() == "" ? "无" : CraftNoticeText()) + "）");
        yield return TradeCloseAll();
    }

    // 「今天第 3 / 21 次」：会这种天赋的角色合计；没体检到就用这个角色自己的
    string TradeTalentUsed(int type, int now, int limit)
    {
        TradeTalent.Entry e;
        if (tradeTalents != null && tradeTalents.TryGetValue(type, out e) && e.DailyLimit > 0) { now = e.UsedToday; limit = e.DailyLimit; }
        return "今天第 " + now + (limit > 0 ? " / " + limit : "") + " 次";
    }

    // 探查：让整张图的隐藏宝箱显形、让「特殊」场景物品能互动（范围 = 天赋表第一个值，比图还大；持续 = 第二个值，秒）。隐藏宝箱平时是藏着的，吸收收不到、走过去也开不了
    // （FieldRewardObjectController.SetPlayingProcessByTalentskill：探查期间且在范围内才显示）；特殊场景物品看得见，但只有探查期间能互动
    // （FieldResearchObjectController.InteractionFieldObject）。没有要探查的就不用，用不了也不算失败
    static List<FieldRewardObjectController> MapHidden(bool shown)
    {
        var list = new List<FieldRewardObjectController>();
        try
        {
            var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (field == null) return list;
            foreach (var c in field.GetFieldRewardObjects(new List<FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ> { FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.HiddenBox }))
                if (c != null && c.ὠὫὨὤὩὫὨὭὦὧὤ && c.gameObject.activeInHierarchy == shown) list.Add(c);
        }
        catch { }
        return list;
    }

    static bool MapResearching()
    {
        try { var m = TalentSkillManager.ὯὥὣὭὮὡὯὠὨὭὦ; return m != null && m.IsTalentSkillReseaching(ὢὮὭὠὮὨὥὨὯὩὪ.FieldRewardResearch); } catch { return false; }
    }

    // 有奖励、还没拿、和任务无关的场景物品（调查点）。special = 只有探查期间能互动的那种。返回奖励登记编号，不能拿的返回 0
    static int MapResearchId(FieldResearchObjectController r, int pack, bool special)
    {
        if (r == null || !r.gameObject.activeInHierarchy) return 0;
        var table = TradeField(r, "ὨὪὬὡὯὩὯὩὪὦὣ") as ὭὯὣὤὠὩὢὤὬὠὥ;
        if (table == null || table.ὧὦὠὮὥὫὢὭὫὭὫ != (special ? ὨὬὮὧὩὬὤὢὠὪὢ.Special : ὨὬὮὧὩὬὤὢὠὪὢ.Normal)) return 0;
        if (MapInt(r, "ὬὭὤὪὮὥὬὣὧὤὬ") > 0) return 0;   // 和任务挂钩的：互动会推进任务 / 剧情（FieldResearchObjectController.cs:131），不碰
        if (table.ὮὠὣὨὭὯὨὮὪὡὭ <= 0 && table.ὭὩὬὬὭὣὥὡὭὡὥ <= 0) return 0;   // 游戏只在这两种奖励有值时发领取（FieldResearchObjectController.cs:163）
        int rid = MapInt(table, "ὮὯὣὨὬὮὣὨὮὭὩ");
        return rid <= 0 || ὪὮὣὫὮὮὣὩὥὯὠ.ὢὮὥὩὥὬὫὥὥὪὨ(pack, rid) ? 0 : rid;
    }

    // 这张图上要探查才拿得到的特殊场景物品
    static List<FieldObjectBase> MapSpecials(int pack)
    {
        var list = new List<FieldObjectBase>();
        try
        {
            var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (field != null && field.ὣὧὯὮὯὠὭὠὨὪὬ != null) foreach (var r in field.ὣὧὯὮὯὠὭὠὨὪὬ) if (MapResearchId(r, pack, true) > 0) list.Add(r);
        }
        catch { }
        return list;
    }

    bool mapRevealOut;   // 这一轮探查用不了（没有角色、天赋神药不够）：别每张图都试

    // items = 场景物品也算（走过去捡之前）；false = 只看隐藏宝箱（吸收之前）
    IEnumerator MapReveal(bool items)
    {
        int hidden = MapHidden(false).Count, special = items && !MapResearching() ? MapSpecials(TradePackNow()).Count : 0;
        if (hidden + special == 0 || mapRevealOut) yield break;
        yield return TradeOpenSelfMenu();
        TalentSkillTable skill;
        yield return TradeShowTalent(TalentResearch);
        var item = TradeTalentItem(TalentResearch, out skill);
        long crystal = TradeCrystal();
        string why = item == null ? "天赋菜单里没有探查" : crystal >= 0 && crystal - skill.CatalystValue < tradeCrystalFloor ? "天赋神药不够" : "";
        if (why != "") { mapRevealOut = true; TradeSay("探查没用：" + why + "，隐藏宝箱和要探查的场景物品拿不到"); yield return TradeCloseAll(); yield break; }
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeClickTalent(item, "探查");
        yield return TradeWait("等探查生效", 15f, () => MapResearching() || CraftNoticeText() != "", 1);
        yield return TradeWait("等探查动画", 20f, () => { try { var m = TalentSkillManager.ὯὥὣὭὮὡὯὠὨὭὦ; return m == null || !m.IsPlayingTalentAnim(); } catch { return true; } }, 1);
        yield return new WaitForSecondsRealtime(0.5f);
        TradeSay(!MapResearching() ? "探查没用上（游戏提示：" + (CraftNoticeText() == "" ? "无" : CraftNoticeText()) + "）"
            : "探查：" + (hidden > 0 ? MapHidden(true).Count + " / " + hidden + " 个隐藏宝箱显形" : "") + (hidden > 0 && special > 0 ? "，" : "") + (special > 0 ? special + " 个场景物品能捡了" : ""));
        yield return TradeCloseAll();
    }

    static bool TradeTalentBusy()
    {
        try { var m = TalentSkillManager.ὯὥὣὭὮὡὯὠὨὭὦ; return m != null && m.IsHavedTargetObjectIds(); } catch { return false; }
    }

    // ---------- 走过去开吸收收不到的 ----------
    // Reveal = 只有探查期间能互动（特殊场景物品、隐藏宝箱）
    sealed class MapThing { public FieldObjectBase Obj; public string What; public bool Reveal; public Func<bool> Done; }

    List<MapThing> MapThings(int pack, HashSet<FieldObjectBase> skipped)
    {
        var list = new List<MapThing>();
        var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
        if (field == null) return list;
        bool boxes = TradeNum("map.walk", 1) != 0 && MapOut(TalentAbsorb);
        var types = new List<FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ>
        {
            // 可破坏物（CrashObject）游戏里只能冲刺撞开（IsTypeInteractionDirect），直接互动等于绕过条件，不碰；隐藏宝箱只有探查显形的时候才在列表里
            FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.UniqueBox, FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.FootBoard, FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.LostCoin
        };
        if (boxes) { types.Add(FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.NormalBox); types.Add(FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.HiddenBox); }
        try
        {
            foreach (var c in field.GetFieldRewardObjects(types))
            {
                // 「可领」用游戏公开的 ὠὫὨὤὩὫὨὭὦὧὤ（数据库里的可领状态；冷审 H2：ὠὥὥὢὥὢὡὣὩὩὡ 只是「正在互动」，回包后复位，踏板拿过后还会重新激活）
                if (c == null || skipped.Contains(c) || !c.gameObject.activeInHierarchy || c.ὮὮὧὮὨὪὮὤὧὫὯ || !c.ὠὫὨὤὩὫὨὭὦὧὤ) continue;
                var ctl = c;
                string what;
                switch ((FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ)c.ὬὫὮὧὢὪὤὥὬὨὨ.ὧὦὠὮὥὫὢὭὫὭὫ)
                {
                    case FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.UniqueBox: what = "独特宝箱"; break;
                    case FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.FootBoard: what = "踏板"; break;
                    case FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.LostCoin: what = "遗失硬币"; break;
                    case FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.HiddenBox: what = "隐藏宝箱"; break;
                    default: what = "宝箱"; break;
                }
                list.Add(new MapThing { Obj = c, What = what, Reveal = what == "隐藏宝箱", Done = () => ctl == null || !ctl.ὠὫὨὤὩὫὨὭὦὧὤ });
            }
        }
        catch (TradeFail) { throw; }
        catch (Exception error) { TradeSay("读场景宝箱出错：" + error.Message); }
        try
        {
            var researches = field.ὣὧὯὮὯὠὭὠὨὪὬ;
            if (researches != null)
                foreach (var r in researches)
                {
                    if (r == null || skipped.Contains(r)) continue;
                    int rid = MapResearchId(r, pack, false), p = pack;
                    bool special = rid == 0 && MapResearching() && (rid = MapResearchId(r, pack, true)) > 0;
                    if (rid == 0) continue;
                    int id = rid;
                    list.Add(new MapThing { Obj = r, What = "场景物品", Reveal = special, Done = () => ὪὮὣὫὮὮὣὩὥὯὠ.ὢὮὥὩὥὬὫὥὥὪὨ(p, id) });
                }
        }
        catch (TradeFail) { throw; }
        catch (Exception error) { TradeSay("读场景物品出错：" + error.Message); }
        // 没激活的传送点：互动一次就激活（WayPointController：没激活 → 登记，已激活 → 打开传送界面，所以只对没激活的互动）
        if (TradeNum("map.way", 1) != 0)
            try
            {
                foreach (var w in field.ὣὨὦὧὠὦὠὥὬὯὥ)
                {
                    if (w == null || skipped.Contains(w) || !w.gameObject.activeInHierarchy || MapInt(w, "ὬὭὤὪὮὥὬὣὧὤὬ") > 0) continue;
                    int id = w.ὫὪὧὥὨὣὩὯὯὮὠ;
                    if (id <= 0 || ὪὮὣὫὮὮὣὩὥὯὠ.ὨὬὪὩὨὬὫὦὨὣὢ(id)) continue;
                    list.Add(new MapThing { Obj = w, What = "传送点", Done = () => ὪὮὣὫὮὮὣὩὥὯὠ.ὨὬὪὩὨὬὫὦὨὣὢ(id) });
                }
            }
            catch (Exception error) { TradeSay("读传送点出错：" + error.Message); }
        return list;
    }

    static int MapInt(object target, string name)
    {
        if (target == null) return 0;
        for (var t = target.GetType(); t != null; t = t.BaseType)
        {
            var f = t.GetField(name, TradeInst | BindingFlags.DeclaredOnly);
            if (f != null) { try { return Convert.ToInt32(f.GetValue(target)); } catch { return 0; } }
            var p = t.GetProperty(name, TradeInst | BindingFlags.DeclaredOnly);
            if (p != null) { try { return Convert.ToInt32(p.GetValue(target, null)); } catch { return 0; } }
        }
        return 0;
    }

    const string MapHiddenAgain = "走到时又藏起来了";

    IEnumerator MapCollect(MapTarget t)
    {
        var skipped = new HashSet<FieldObjectBase>();
        int got = 0, failedCount = 0, reveals = 0;
        var kinds = new Dictionary<string, int>();
        bool boxes = TradeNum("map.walk", 1) != 0 && TradeNum("map.talents", 1) != 0 && MapOut(TalentAbsorb);
        for (int round = 0; round < 80; round++)
        {
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            if (MapNow() != t.Map) { TradeSay("不在 " + t.Name + " 了（被传走或进了门），重新过去"); yield return MapGo(t); }
            var player = TradePlayer();
            if (player == null) yield break;
            var things = MapThings(t.Pack, skipped);
            if (things.Count == 0)
            {
                // 不用探查的都拿完了，还有要探查的（场景物品；吸收用完时还有隐藏宝箱）：探查一次再捡。探查有时限，没走完的下一次再探
                bool need = MapSpecials(t.Pack).Any(c => !skipped.Contains(c)) || boxes && MapHidden(false).Any(c => !skipped.Contains(c));
                if (!need || reveals >= 6 || mapRevealOut || TradeNum("map.talents", 1) == 0) break;
                reveals++;
                yield return MapReveal(true);
                if (MapThings(t.Pack, skipped).Count == 0) break;
                continue;
            }
            var pos = player.transform.position;
            // 探查期间先捡只有探查时拿得到的，再按远近
            var next = things.OrderByDescending(x => x.Reveal).ThenBy(x => Vector3.Distance(pos, x.Obj.ὤὫὣὭὠὡὯὣὦὯὡ)).First();
            var box = new TradeBox();
            skipped.Add(next.Obj);   // 每个物件这一轮只试一次，不论成败（冷审 H2：不重复发领取）
            yield return TradeRunStack(MapTakeOne(next), box);
            if (box.Why == MapHiddenAgain) { skipped.Remove(next.Obj); MapStopWalk(); continue; }   // 还没互动，探查时限到了又藏起来：再探查一次后重走
            if (box.Why != "")
            {
                if (box.Value == 0) throw new TradeFail("玩家点了停止", 0);
                if (box.Value >= 2) throw new TradeFail(box.Why, (int)box.Value);
                TradeSay(next.What + " 跳过：" + box.Why);
                failedCount++;
                MapStopWalk();
                continue;
            }
            got++;
            int kind; kinds.TryGetValue(next.What, out kind); kinds[next.What] = kind + 1;
        }
        if (got > 0) { tradeTotals["picked"] = TradeTotal("picked") + got; TradeSay(t.Name + "：走过去拿了 " + got + " 个（" + string.Join("、", kinds.Select(k => k.Key + " " + k.Value).ToArray()) + "）"); }
        if (failedCount > 0) TradeSay(t.Name + "：" + failedCount + " 个没开成（到不了或没反应）");
    }

    IEnumerator MapTakeOne(MapThing thing)
    {
        var obj = thing.Obj;
        Vector3 target = obj.ὤὫὣὭὠὡὯὣὦὯὡ;
        var player = TradePlayer();
        if (player == null) throw new TradeFail("找不到玩家角色", 1);
        if (Vector3.Distance(player.transform.position, target) > 2.5f)
        {
            yield return TradeWait("等能走动", 60f, () => TradeFieldIdle(), 1);
            var walk = new MapWalk();
            yield return MapWalkTo(target, 2.2f, thing.What, false, walk);
            player = TradePlayer();
            if (player == null || Vector3.Distance(player.transform.position, target) > 3f)
                throw new TradeFail(walk.Failed ? walk.Why : "没走到（差 " + (player == null ? "?" : Vector3.Distance(player.transform.position, target).ToString("0.0")) + " 米）", 1);
        }
        yield return TradeWait("到了等能互动", 20f, () => TradeFieldIdle(), 1);
        bool before;
        try { before = thing.Done(); } catch { before = false; }
        if (before) yield break;
        if (!obj.gameObject.activeInHierarchy || thing.Reveal && !MapResearching()) throw new TradeFail(MapHiddenAgain, 1);
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeGuard("开" + thing.What);
#if !RELEASE
        TestSee("take");
#endif
        try { obj.InteractionFieldObject(); }   // = 玩家按交互键（游戏自己的互动处理）
        catch (Exception error) { throw new TradeFail("开" + thing.What + "出错：" + error.Message, 1); }
        // 有读条的（CastingSec）要等读条；等「可领」变成不可领（服务器回包）或游戏提示
        Func<bool> opened = () => { try { return thing.Done(); } catch { return false; } };
        // 25 秒没打开（不算战斗、剧情）就算没反应；但游戏还在等服务器时多半是断线了，再等它自己重试完：成了接着跑，不成会弹断线窗、当场停
        float waited = 0f;
        Func<bool> late = () => { if (!inBattle && !TradeStory()) waited += Math.Min(0.5f, Time.unscaledDeltaTime); return waited > 25f && !NetPending(); };
        yield return TradeWait("等" + thing.What + "打开", 60f, () => opened() || CraftNoticeText() != "" || late(), 1);
        yield return new WaitForSecondsRealtime(1.5f);
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        MapCloseTalk();
        if (!opened()) throw new TradeFail((waited > 25f ? "25 秒没打开" : "开了没反应") + "（游戏提示：" + (CraftNoticeText() == "" ? "无" : CraftNoticeText()) + "）", 1);
    }

    // 调查点的对话框：等它自己关，关不掉就用 UI 自己的关闭（不碰确认窗）
    void MapCloseTalk()
    {
        try
        {
            if (TradeFieldIdle() || TradeConfirmUp()) return;
            var top = ὫὨὨὣὠὥὢὠὪὮὣ.ὢὢὡὪὯὨὢὦὭὫὯ;
            if (top != null && top.GetType().Name.IndexOf("Talk", StringComparison.OrdinalIgnoreCase) >= 0) CraftCloseUi(top);
        }
        catch { }
    }

    // ---------- F10 卡片 ----------
    void DrawMapCard()
    {
        if (!TradeEnabled) return;
        Card(sCard, "跑图", () =>
        {
            Heading("跑图（有材料的图每周跑一遍）");
            GUI.enabled = !tradeRunning;
            bool on = TradeOn("map");
            bool onNew = GUILayout.Toggle(on, " 自动跑图：接在一键跑商后面跑（终端跑商页「跑图」同一个开关）");
            if (onNew != on && !tradeRunning) TradeSetPlan("map.on", onNew, "mapAt", "自动跑图");
            if (GUILayout.Button("只跑图（不做跑商其他步骤）")) StartTrade(new HashSet<string> { "map" }, "F10 跑图");
            GUI.enabled = true;
            var talents = mapStatus["talents"] as JObject;
            if (talents != null)
            {
                Func<string, string, string> left = (k, label) =>
                {
                    var t = talents[k] as JObject;
                    if (t == null || !(bool)t["ok"]) return label + " 没有能用的角色";
                    int used = (int)t["used"], limit = (int)t["limit"];
                    return label + " 剩 " + (limit > 0 && used >= 0 ? (limit - used) + " / " + limit : "?");
                };
                GUILayout.Label("今天：" + left("summon", "召集") + "；" + left("overwhelm", "压制") + "；" + left("absorb", "吸收"), Colored(Color.white, false));
            }
            var maps = mapStatus["maps"] as JArray;
            if (maps != null)
            {
                int total = maps.Count, known = maps.Count(m => (int)m["left"] >= 0), done = maps.Count(m => (int)m["left"] == 0);
                GUILayout.Label("有材料的图 " + total + " 张：本周读到进度 " + known + " 张，已拿完 " + done + " 张（进过卡带才读得到按图的进度）", Colored(CMuted, false));
                foreach (var m in maps.Where(x => (int)x["order"] >= 0).OrderBy(x => (int)x["order"]).Take(8))
                    GUILayout.Label("· " + m["packName"] + " · " + m["name"] + ((bool)m["gap"] ? "（料理缺口）" : "") + "：" + ((int)m["left"] < 0 ? "没读到" : "本周剩 " + m["left"]), Colored(CMuted, false));
            }
            if (mapTomorrow.Count > 0) GUILayout.Label("明天继续 " + mapTomorrow.Count + " 张", Colored(CWarn, false));
        });
    }
}
