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

// 跑图（助手 0.1.29 起，trade-daily-plan.md §4、§4.1、§4.2；共享笔记 map-objects.md、map-talents.md）。全部未实机验证。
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
// 打断：等待都走 TradeWait（战斗 / 剧情先等完，确认窗不按、整轮停）；导航失败码 9504 / 5300053 / 9510 / 1500198 记日志、跳到下一个物件 / 下一张图。
public sealed partial class GearAssistant
{
    const int TalentOverwhelm = 3, TalentSummon = 20;
    static readonly int[] MapNavFailCodes = { 9504, 5300053, 9510, 1500198 };

    sealed class MapTarget
    {
        public int Pack, Map;
        public string PackName = "", Name = "";
        public HashSet<int> Items = new HashSet<int>();
        public bool Gap;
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
        return Math.Max(0, (int)e["chestTotal"] - (int)e["chestOpen"]) + Math.Max(0, (int)e["monTotal"] - (int)e["monDone"]) + Math.Max(0, (int)e["onceTotal"] - (int)e["onceDone"]);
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
            }
        }
        mapTargetsCache = list;
        mapTargetsAt = Time.realtimeSinceStartup;
        return list;
    }

    static bool MapPackOpen(int pack)
    {
        return TradePackMovable(pack);
    }

    // 跑的顺序（终端 bd2-trade.js mapOrder 同一套）：① 出料理缺口素材的图在前；② 本周剩得多的在前（没读到过的当剩很多，先去看）；
    // ③ 按卡带归拢（卡带的先后 = 它最靠前那张图的先后），少来回切卡带；本周已经拿完的不跑
    List<MapTarget> MapOrder(List<MapTarget> targets)
    {
        var rank = new Dictionary<MapTarget, int>();
        var sorted = targets.Select(t => new { t, left = MapLeft(t.Pack, t.Map) })
            .Where(x => x.left != 0)
            .OrderByDescending(x => x.t.Gap).ThenByDescending(x => x.left < 0 ? int.MaxValue : x.left).ThenBy(x => x.t.Pack).ThenBy(x => x.t.Map).Select(x => x.t).ToList();
        for (int i = 0; i < sorted.Count; i++) rank[sorted[i]] = i;
        var packFirst = new Dictionary<int, int>();
        foreach (var t in sorted) if (!packFirst.ContainsKey(t.Pack)) packFirst[t.Pack] = rank[t];
        return sorted.OrderBy(t => packFirst[t.Pack]).ThenBy(t => rank[t]).ToList();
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
        var e = new JObject { { "chestOpen", 0 }, { "chestTotal", 0 }, { "monDone", 0 }, { "monTotal", 0 }, { "onceDone", 0 }, { "onceTotal", 0 }, { "at", DateTime.UtcNow.ToString("o") } };
        try
        {
            var p = PackCache.Progress(entry, pack, map, current);
            if (p != null)
            {
                e["chestTotal"] = p[1]; e["onceTotal"] = p[3];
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
        var order = MapOrder(targets.Where(t => MapPackOpen(t.Pack)).ToList());
        var maps = new JArray();
        foreach (var t in targets.OrderBy(x => x.Pack).ThenBy(x => x.Map))
        {
            var e = MapEntry(t.Pack, t.Map);
            int idx = order.IndexOf(t);
            maps.Add(new JObject { { "pack", t.Pack }, { "packName", t.PackName }, { "map", t.Map }, { "name", t.Name }, { "gap", t.Gap }, { "open", MapPackOpen(t.Pack) },
                { "order", idx }, { "progress", e == null ? null : e.DeepClone() }, { "left", MapLeft(t.Pack, t.Map) } });
        }
        mapStatus = new JObject { { "week", MapWeek() }, { "maps", maps }, { "packCounts", MapPackCounts() },
            { "packCache", PackCache.Stats(PackCache.AllPacks()) },
            { "talents", new JObject { { "summon", MapTalentJson(TalentSummon) }, { "overwhelm", MapTalentJson(TalentOverwhelm) }, { "absorb", MapTalentJson(TalentAbsorb) } } },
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
        var order = MapOrder(open);
        int maxMaps = (int)Math.Max(0, TradeNum("map.max", 0));
        TradeSay("跑图：有材料的图 " + targets.Count + " 张，开放的 " + open.Count + " 张，本周还要跑 " + order.Count + " 张" + (order.Count(t => t.Gap) > 0 ? "（其中 " + order.Count(t => t.Gap) + " 张出料理缺口素材，先跑）" : ""));
        if (order.Count == 0) yield break;
        int doneMaps = 0, index = 0;
        foreach (var packGroup in order.GroupBy(t => t.Pack).ToList())
        {
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            var packBox = new TradeBox();
            yield return TradeRunStack(TradeEnterPack(packGroup.Key), packBox);
            if (packBox.Why != "")
            {
                if (packBox.Value != 1) throw new TradeFail(packBox.Why, (int)packBox.Value);
                TradeSay(TradePackName(packGroup.Key) + " 跳过：" + packBox.Why);
                foreach (var t in packGroup) mapTomorrow.Add(t.PackName + " · " + t.Name + "（进不去卡带）");
                index += packGroup.Count();
                continue;
            }
            MapRefreshPack(packGroup.Key);
            foreach (var t in packGroup)
            {
                index++;
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                if (maxMaps > 0 && doneMaps >= maxMaps) { mapTomorrow.Add(t.PackName + " · " + t.Name + "（这轮跑满 " + maxMaps + " 张）"); continue; }
                if (!MapCanProgress()) { mapTomorrow.Add(t.PackName + " · " + t.Name + "（今天吸收 / 召集 / 压制次数用完）"); continue; }
                if (MapLeft(t.Pack, t.Map) == 0) { TradeSay(t.Name + "：本周已经拿完，跳过"); continue; }
                var box = new TradeBox();
                yield return TradeRunStack(MapRunOne(t, index, order.Count), box);
                if (box.Why != "")
                {
                    if (box.Value == 0) throw new TradeFail("玩家点了停止", 0);
                    if (box.Value >= 2) throw new TradeFail(box.Why, (int)box.Value);
                    TradeSay(t.Name + " 跳过：" + box.Why);
                    mapTomorrow.Add(t.PackName + " · " + t.Name + "（" + box.Why + "）");
                }
                else doneMaps++;
                if (TradePackNow() == t.Pack) { MapRefreshPack(t.Pack); }
                try { MapPreview(); } catch { }   // 跑的时候也刷新终端 / F10 的进度（冷审低）
                yield return TradeCloseAll();
            }
        }
        tradeTotals["maps"] = TradeTotal("maps") + doneMaps;
        if (mapTomorrow.Count > 0) TradeSay("明天继续：" + string.Join("；", mapTomorrow.Take(20).ToArray()) + (mapTomorrow.Count > 20 ? " 等 " + mapTomorrow.Count + " 张" : ""));
    }

    // 还有没有能推进的：召集 / 压制 / 吸收还有次数，或者「走过去开」开着（走过去不花次数）
    bool MapCanProgress()
    {
        if (TradeNum("map.walk", 1) != 0) return true;
        foreach (int type in new[] { TalentSummon, TalentOverwhelm, TalentAbsorb }) if (!MapOut(type)) return true;
        return false;
    }

    bool MapOut(int type)
    {
        bool v;
        if (mapTalentOut.TryGetValue(type, out v)) return v;
        TradeTalent.Entry e;
        if (tradeTalents != null && tradeTalents.TryGetValue(type, out e))
        {
            if (e.Best == null) return mapTalentOut[type] = true;
            if (e.DailyLimit > 0 && e.UsedToday >= e.DailyLimit) return mapTalentOut[type] = true;
        }
        return false;
    }

    IEnumerator MapRunOne(MapTarget t, int index, int count)
    {
        TradeSay("—— 第 " + index + " / " + count + " 张：" + t.PackName + " · " + t.Name + (t.Gap ? "（出料理缺口素材）" : "") + " ——");
        yield return MapGo(t);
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
            try { string s = ὢὦὢὥὣὭὤὩὯὬὨ.ὤὢὮὨὠὧὦὣὡὠὬ(code); if (!String.IsNullOrEmpty(s) && text.Contains(s)) return code + "（" + s + "）"; } catch { }
        }
        return "";
    }

    static void MapClearNav()
    {
        try { var nav = gamfs.Singleton<QuestNavigationManager>.ὯὥὣὭὮὡὯὠὨὭὦ; if (nav != null && nav.ὥὥὤὫὤὤὪὮὮὫὤ) nav.ClearQuestNav(); } catch { }
    }

    // 玩家移动控制器直接走到坐标（同玩家点地移动）。arrive = 到了算几米；gate = 走进门（切了图就算完）
    sealed class MapWalk { public bool Failed, Started, Arrived; public string Why = ""; }

    IEnumerator MapWalkTo(Vector3 target, float arrive, string what, bool gate, MapWalk walk)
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
        try
        {
            MapClearNav();
            if (field.ὦὩὤὪὩὢὢὮὩὧὠ == MoveController.ὨὧὥὬὥὯὬὮὬὮὦ.CharController) mover.ChangeMoveType(MoveController.ὨὧὥὬὥὯὬὮὬὮὦ.Navigation);
            player.SetMoveStart();
            var agent = mover.ὠὣὮὤὮὠὯὮὣὯὥ;
            Vector3 dest = target;
            UnityEngine.AI.NavMeshHit hit;
            if (agent != null && UnityEngine.AI.NavMesh.SamplePosition(dest, out hit, agent.height * 2f, agent.areaMask)) dest = hit.position;
            if (!mover.SetMoveNav(dest, () => { arrived = true; }, true)) { walk.Failed = true; walk.Why = "游戏算不出这条路"; }   // 第三个参数 true：路径不完整时返回 false
        }
        catch (Exception error) { walk.Failed = true; walk.Why = "下移动出错：" + error.Message; }
        if (walk.Failed) { MapStopWalk(); yield break; }
        walk.Started = true;
        float still = 0f;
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
                // 原地不动 4 秒（被挡住、导航结束但没到）也算走完，交给调用方判断
                if (Vector3.Distance(pl.transform.position, last) < 0.05f) still += Time.unscaledDeltaTime; else { still = 0f; last = pl.transform.position; }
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

    // 进门条件里会弹提示 / 对话框的先排除（GateSpotData.cs:329-379 IsPossibleJoinGate）：路障（Type 1）、要收藏才能进的、通往狩猎场（MapType 1）的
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
            return to != null && to.MapType != 1;
        }
        catch { return false; }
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
            HashSet<int> gates;
            try { gates = ὨὫὣὯὣὯὪὫὦὨὫ.ὤὨὩὧὪὯὩὭὥὭὧ(t.Map); }   // 游戏自己的「通往那张图的门」（导航跨图同一个函数）
            catch (Exception error) { throw new TradeFail("找去 " + t.Name + " 的门出错：" + error.Message, 1); }
            var player = TradePlayer();
            var doors = new List<GateSpotData>();
            if (gates != null && player != null)
                foreach (var g in GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ.ὮὧὫὪὨὫὣὤὦὯὨ)
                    if (g != null && g.gameObject.activeInHierarchy && gates.Contains(g.ὫὪὧὥὨὣὩὯὯὮὠ) && MapGateUsable(g.ὫὪὧὥὨὣὩὯὯὮὠ)) doors.Add(g);
            if (doors.Count == 0) throw new TradeFail("在 " + here + " 号图找不到能进的、通往 " + t.Name + " 的门（不在同一张卡带、门没加载，或门要收藏 / 是路障）", 1);
            var pos0 = player.transform.position;
            string lastWhy = "";
            foreach (var door in doors.OrderBy(g => Vector3.Distance(pos0, g.ὤὫὣὭὠὡὯὣὦὯὡ)).Take(3))
            {
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                TradeSay("走向门 " + door.ὫὪὧὥὨὣὩὯὯὮὠ + "（" + here + " 号图 → " + t.Name + "）");
                var walk = new MapWalk();
                yield return MapWalkTo(door.ὤὫὣὭὠὡὯὣὦὯὡ, 0.5f, "门", true, walk);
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
    IEnumerator MapUseTalent(int type, string label)
    {
        if (MapOut(type)) yield break;
        if (type == TalentAbsorb)
        {
            var got = new TradeBox();
            yield return TradeAbsorbHere(got);
            yield return TradeCloseAll();
            if (got.Ok) { tradeTotals["absorb"] = TradeTotal("absorb") + got.Count; TradeSay("吸收：" + got.Why); }
            else { TradeSay("吸收没做：" + got.Why); if (got.Why.Contains("用完")) mapTalentOut[type] = true; }
            yield break;
        }
        yield return TradeOpenSelfMenu();
        TalentSkillTable skill;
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
            TradeSay(label + "：今天第 " + now + (limit > 0 ? " / " + limit : "") + " 次");
            if (limit > 0 && now >= limit) mapTalentOut[type] = true;
            // 召集 / 压制有动画和服务器回包（奖励弹窗），等它们结束
            yield return new WaitForSecondsRealtime(3f);
            yield return TradeWait("等" + label + "结束", 30f, () => !TradeTalentBusy() && CraftUi<ItemGetPopupUI>(true) == null || CraftUi<ItemGetPopupUI>(true) != null, 1);
            yield return new WaitForSecondsRealtime(1f);
            CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        }
        else TradeSay(label + "没用上（游戏提示：" + (CraftNoticeText() == "" ? "无" : CraftNoticeText()) + "）");
        yield return TradeCloseAll();
    }

    static bool TradeTalentBusy()
    {
        try { var m = TalentSkillManager.ὯὥὣὭὮὡὯὠὨὭὦ; return m != null && m.IsHavedTargetObjectIds(); } catch { return false; }
    }

    // ---------- 走过去开吸收收不到的 ----------
    sealed class MapThing { public FieldObjectBase Obj; public string What; public Func<bool> Done; }

    List<MapThing> MapThings(int pack, HashSet<FieldObjectBase> skipped)
    {
        var list = new List<MapThing>();
        var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
        if (field == null) return list;
        bool boxes = TradeNum("map.walk", 1) != 0 && MapOut(TalentAbsorb);
        var types = new List<FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ>
        {
            // 可破坏物（CrashObject）游戏里只能冲刺撞开（IsTypeInteractionDirect），直接互动等于绕过条件，不碰；隐藏宝箱平时是隐藏的，走过去也开不了
            FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.UniqueBox, FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.FootBoard, FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.LostCoin
        };
        if (boxes) types.Add(FieldRewardObjectController.ὬὮὢὮὢὫὧὯὪὤὢ.NormalBox);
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
                    default: what = "宝箱"; break;
                }
                list.Add(new MapThing { Obj = c, What = what, Done = () => ctl == null || !ctl.ὠὫὨὤὩὫὨὭὦὧὤ });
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
                    if (r == null || skipped.Contains(r) || !r.gameObject.activeInHierarchy) continue;
                    var table = TradeField(r, "ὨὪὬὡὯὩὯὩὪὦὣ") as ὭὯὣὤὠὩὢὤὬὠὥ;
                    if (table == null || table.ὧὦὠὮὥὫὢὭὫὭὫ != ὨὬὮὧὩὬὤὢὠὪὢ.Normal) continue;
                    if (MapInt(r, "ὬὭὤὪὮὥὬὣὧὤὬ") > 0) continue;   // 和任务挂钩的调查点：互动会推进任务 / 剧情（FieldResearchObjectController.cs:131），不碰
                    if (table.ὮὠὣὨὭὯὨὮὪὡὭ <= 0 && table.ὭὩὬὬὭὣὥὡὭὡὥ <= 0) continue;   // 游戏只在这两种奖励有值时发领取（FieldResearchObjectController.cs:163）
                    int rid = MapInt(table, "ὮὯὣὨὬὮὣὨὮὭὩ");
                    if (rid <= 0 || ὪὮὣὫὮὮὣὩὥὯὠ.ὢὮὥὩὥὬὫὥὥὪὨ(pack, rid)) continue;
                    int p = pack;
                    list.Add(new MapThing { Obj = r, What = "调查点", Done = () => ὪὮὣὫὮὮὣὩὥὯὠ.ὢὮὥὩὥὬὫὥὥὪὨ(p, rid) });
                }
        }
        catch (TradeFail) { throw; }
        catch (Exception error) { TradeSay("读调查点出错：" + error.Message); }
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

    IEnumerator MapCollect(MapTarget t)
    {
        var skipped = new HashSet<FieldObjectBase>();
        int got = 0, failedCount = 0;
        for (int round = 0; round < 80; round++)
        {
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            if (MapNow() != t.Map) { TradeSay("不在 " + t.Name + " 了（被传走或进了门），重新过去"); yield return MapGo(t); }
            var player = TradePlayer();
            if (player == null) yield break;
            var things = MapThings(t.Pack, skipped);
            if (things.Count == 0) break;
            var pos = player.transform.position;
            var next = things.OrderBy(x => Vector3.Distance(pos, x.Obj.ὤὫὣὭὠὡὯὣὦὯὡ)).First();
            var box = new TradeBox();
            skipped.Add(next.Obj);   // 每个物件这一轮只试一次，不论成败（冷审 H2：不重复发领取）
            yield return TradeRunStack(MapTakeOne(next), box);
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
        }
        if (got > 0) { tradeTotals["picked"] = TradeTotal("picked") + got; TradeSay(t.Name + "：走过去开了 " + got + " 个"); }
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
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeGuard("开" + thing.What);
        try { obj.InteractionFieldObject(); }   // = 玩家按交互键（游戏自己的互动处理）
        catch (Exception error) { throw new TradeFail("开" + thing.What + "出错：" + error.Message, 1); }
        // 有读条的（CastingSec）要等读条；等「可领」变成不可领（服务器回包）或游戏提示
        Func<bool> opened = () => { try { return thing.Done(); } catch { return false; } };
        yield return TradeWait("等" + thing.What + "打开", 25f, () => opened() || CraftNoticeText() != "", 1);
        yield return new WaitForSecondsRealtime(1.5f);
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        MapCloseTalk();
        if (!opened()) throw new TradeFail("开了没反应（游戏提示：" + (CraftNoticeText() == "" ? "无" : CraftNoticeText()) + "）", 1);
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
