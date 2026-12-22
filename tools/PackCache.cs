using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using UnityEngine;

// 卡带设计数据缓存（助手 0.1.31）：每张卡带的吸收物件、能偷的 NPC、每张图的宝箱组 / 一次性物件组 / 调查点及总数，
// 都来自那张卡带的设计库（pack{编号}，补丁目录里的加密 SQLite），只随游戏数据版本变，和账号进度无关。
// 扫一次就存进 captures/account/pack-cache/pack{编号}.json，带数据版本标识（库文件名 = 「pack编号_v版本」的哈希、大小、修改时间、游戏版本号）；
// 之后直接用缓存，不再打开卡带库。只在版本标识变了、缓存超过 7 天、或者这张卡带第一次解锁（没缓存）时重扫。
// 账号没拥有的卡带（未解锁）不扫、不打开、不进去。账号进度（已开多少、调查过没有、天赋次数）不进缓存，每次实时读（不用开库）。
static class PackCache
{
    const int Schema = 3;   // 3（12-22）：每张图加 ways（传送点编号）； 2（助手 0.1.37）：加 shops（店 → 商人 NPC）、吸收物品的 exp（按掉落概率算的期望数量）
    const double MaxAgeDays = 7;
    internal static string Dir;                       // captures/account/pack-cache（TradeData.Poll / 助手启动时设）
    static readonly Dictionary<int, JObject> memory = new Dictionary<int, JObject>();
    static readonly Dictionary<int, string> lastWhy = new Dictionary<int, string>();
    internal static int Hits, Scans, Changes;         // 这次进游戏：命中缓存几张、打开库扫了几张；Changes 每次内容变 +1（trade-data 跟着重写）

    // 全部卡带编号（PackTable，游戏卡带列表）：扫描对象 = 其中已解锁的（不只跑图目标里的：有些卡带的图要扫过才知道，12-19 实机停在 33 张）
    internal static List<int> AllPacks()
    {
        var ids = new List<int>();
        try { foreach (var p in ὤὪὬὫὩὤὬὮὦὧὠ.ὫὫὭὥὧὢὧὫὩὭὫ) if (p != null && p.Id > 0 && !ids.Contains(p.Id)) ids.Add(p.Id); } catch { }
        ids.Sort();
        return ids;
    }

    // 内存里已有的缓存（跑图目标用扫出来的图补全）
    internal static List<JObject> Cached() { return memory.Values.ToList(); }

    // 扫过、三张表都没东西（纯剧情 / 活动卡带）：记成无材料，照样缓存，不再算待扫描
    internal static bool Empty(JObject e) { return e != null && (bool?)e["empty"] == true; }

    // 账号能进的卡带：当前卡带，或账号已拥有（ὪὮὣὫὮὮὣὩὥὯὠ.ὫὡὬὥὮὪὤὮὮὡὪ = 已拥有卡带字典，不查「能不能买」，不会断言）
    internal static bool Unlocked(int pack)
    {
        if (pack <= 0) return false;
        try
        {
            var pm = gamfs.Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (pm != null && pm.ὬὣὧὪὥὡὨὮὣὫὬ == pack) return true;
            return ὪὮὣὫὮὮὣὩὥὯὠ.ὫὡὬὥὮὪὤὮὮὡὪ(pack);
        }
        catch { return false; }
    }

    static string Version(int pack)
    {
        string file = TradeData.PackFile(pack);
        var info = new FileInfo(file);
        return Schema + "|" + Application.version + "|" + Path.GetFileName(file) + "|" + (info.Exists ? info.Length + "|" + info.LastWriteTimeUtc.Ticks : "missing");
    }

    static string FileOf(int pack) { return Dir == null ? null : Path.Combine(Dir, "pack" + pack + ".json"); }

    static bool Fresh(JObject e, string version)
    {
        if (e == null || (string)e["version"] != version) return false;
        DateTime at;
        return DateTime.TryParse((string)e["at"], null, System.Globalization.DateTimeStyles.RoundtripKind, out at) && (DateTime.UtcNow - at).TotalDays < MaxAgeDays;
    }

    // 只看缓存（内存 / 文件），不打开库。why：""=有，"未解锁" / "等待扫描" / 原因
    internal static JObject Peek(int pack, out string why)
    {
        why = "";
        if (!Unlocked(pack)) { why = "未解锁"; return null; }
        JObject e;
        string version;
        try { version = Version(pack); } catch (Exception error) { why = "算不出数据版本：" + error.Message; return null; }
        if (memory.TryGetValue(pack, out e) && Fresh(e, version)) return e;
        string path = FileOf(pack);
        if (path != null && File.Exists(path))
        {
            try
            {
                e = JObject.Parse(File.ReadAllText(path));
                if (Fresh(e, version)) { memory[pack] = e; Hits++; Changes++; return e; }
            }
            catch { }
        }
        string last;
        why = lastWhy.TryGetValue(pack, out last) && last != "" ? last : "等待扫描";
        return null;
    }

    // 缓存没有或过期就打开这张卡带的库扫一次（TradeData.WithPack：先确认文件在、同一帧读完关上）
    internal static JObject Get(int pack, IEnumerable<int> maps, out string why)
    {
        var e = Peek(pack, out why);
        if (e != null || why == "未解锁") return e;
        if (why.StartsWith("算不出")) return null;
        string failed;
        if (lastWhy.TryGetValue(pack, out failed) && failed != "") return null;   // 这次进游戏扫失败过的不再反复开库（冷审中 3）
        string version = Version(pack);
        JObject scanned = null;
        string fail = TradeData.WithPack(pack, () => { scanned = Scan(pack, maps); });
        if (fail != "" || scanned == null) { why = fail == "" ? "扫描没结果" : fail; lastWhy[pack] = why; return null; }
        scanned["pack"] = pack;
        scanned["empty"] = ((JArray)scanned["absorb"]).Count == 0 && ((JArray)scanned["steal"]).Count == 0 && ((JObject)scanned["maps"]).Count == 0;
        scanned["version"] = version;
        scanned["at"] = DateTime.UtcNow.ToString("o");
        memory[pack] = scanned;
        lastWhy[pack] = "";
        Scans++; Changes++;
        try
        {
            string path = FileOf(pack);
            if (path != null) { Directory.CreateDirectory(Dir); File.WriteAllText(path + ".tmp", scanned.ToString(Newtonsoft.Json.Formatting.None)); AccountSnapshot.ReplaceFile(path + ".tmp", path); }
        }
        catch { }
        why = "";
        return scanned;
    }

    // 开这家店的商人（NPC 编号），没有 / 还没扫到返回 0。不调游戏的查商人函数：它对别的卡带会直接读没打开的库、查不到就弹错误窗
    internal static int ShopNpc(int pack, int shop)
    {
        JObject e;
        if (!memory.TryGetValue(pack, out e)) { string why; e = Peek(pack, out why); }
        var list = e == null ? null : e["shops"] as JArray;
        if (list != null) foreach (JArray x in list) if ((int)x[0] == shop) return (int)x[1];
        return 0;
    }

    // 表在不在：用游戏会抛异常的查询重载（不会的那个重载 prepare 失败直接弹错误窗，ὢὯὦὦὩὩὦὠὩὡὭ.cs:33-37）。库必须已开着
    static bool HasTable(ὩὠὪὧὦὤὣὯὩὨὠ db, int pack, string table)
    {
        try
        {
            var conn = ὪὯὥὤὭὧὭὢὦὭὥ.ὮὡὡὭὪὮὥὨὪὢὪ(db, pack);
            if (conn == null) return false;
            string err;
            using (var q = new ὢὯὦὦὩὩὦὠὩὡὭ(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='" + table + "'", out err))
                return q.ὪὥὥὭὥὢὮὠὣὡὠ() && q.ὫὢὤὨὤὭὯὩὬὢὥ(0) > 0;
        }
        catch { return false; }
    }

    // ---------- 扫描（库开着时调）：用到的表先探测，缺表的部分跳过（游戏的查询遇到缺表会弹窗） ----------
    static JObject Scan(int packId, IEnumerable<int> extraMaps)
    {
        bool hasObj = HasTable(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, packId, "FieldRewardObjectTable") && HasTable(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, packId, "FieldRewardObjectGroupTable");
        bool hasNpc = HasTable(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, packId, "FieldNpcTable");
        bool hasResearch = HasTable(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, packId, "FieldResearchObjectTable")
            && TradeData.DbLoaded("FieldObjectSceneData") && HasTable(ὩὠὪὧὦὤὣὯὩὨὠ.DB_FILED_OBJECT_SCENE, 0, "FieldObjectSceneData" + packId);
        var groupsCommon = TradeData.Table<RewardGroupTable>("RewardGroupTable", r => r.Id);
        var mapsCommon = TradeData.Table<MapTable>("MapTable", r => r.Id);
        var stealGroups = new HashSet<int>(TradeData.Rows<TalentSkillTable>("TalentSkillTable").Where(r => r.ClassType == 1).Select(r => r.GroupId));
        var absorb = new JArray();
        var steal = new JArray();
        var mapIds = new HashSet<int>(extraMaps ?? new int[0]);

        // 吸收：FieldRewardObjectTable → FieldRewardObjectGroupTable（普通 1 / 隐藏 3）→ RewardGroupTable 里的食物 / 材料
        var objs = hasObj ? ὪὯὥὤὭὧὭὢὦὭὥ.ὤὬὬὦὫὮὠὤὦὥὬ<Proto.Design.pack1.FieldRewardObjectTable>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, "FieldRewardObjectTable", packId) : null;
        var groups = hasObj ? ὪὯὥὤὭὧὭὢὦὭὥ.ὤὬὬὦὫὮὠὤὦὥὬ<Proto.Design.pack1.FieldRewardObjectGroupTable>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, "FieldRewardObjectGroupTable", packId) : null;
        if (objs != null && groups != null)
        {
            var groupById = new Dictionary<int, Proto.Design.pack1.FieldRewardObjectGroupTable>();
            foreach (var g in groups) if (g != null && !groupById.ContainsKey(g.Id)) groupById[g.Id] = g;
            foreach (var byMap in objs.Where(o => o != null).GroupBy(o => o.MapId).OrderBy(x => x.Key))
            {
                mapIds.Add(byMap.Key);
                int normal = 0, hidden = 0;
                var gains = new Dictionary<long, JObject>();
                foreach (var o in byMap)
                {
                    Proto.Design.pack1.FieldRewardObjectGroupTable g;
                    if (!groupById.TryGetValue(o.FieldObjectGroupId, out g) || (g.Type != 1 && g.Type != 3)) continue;
                    if (g.Type == 1) normal++; else hidden++;
                    RewardGroupTable rg;
                    if (!groupsCommon.TryGetValue(g.RewardGroupId, out rg)) continue;
                    // 一个宝箱按 Ratio 随机出一种（DropCount 次），不是全给：期望 = 数量 × 概率
                    double ratioSum = 0;
                    for (int i = 0; i < rg.Ratio.Count; i++) ratioSum += Math.Max(0, rg.Ratio[i]);
                    for (int i = 0; i < rg.ItemId.Count; i++)
                    {
                        int type = i < rg.ItemType.Count ? rg.ItemType[i] : 0;
                        if (type != 5 && type != 8) continue;
                        double chance = ratioSum > 0 ? (i < rg.Ratio.Count ? Math.Max(0, rg.Ratio[i]) : 0) / ratioSum * Math.Max(1, rg.DropCount) : 1;
                        long k = (long)type << 32 | (uint)rg.ItemId[i];
                        JObject it;
                        if (!gains.TryGetValue(k, out it)) gains[k] = it = new JObject { { "type", type }, { "id", rg.ItemId[i] }, { "name", TradeData.ItemName(type, rg.ItemId[i]) }, { "boxes", 0 }, { "count", 0 }, { "exp", 0.0 } };
                        it["boxes"] = (int)it["boxes"] + 1;
                        it["exp"] = Math.Round((double)it["exp"] + chance * (i < rg.ItemCount.Count ? rg.ItemCount[i] : 0), 2);
                        it["count"] = Math.Max((int)it["count"], i < rg.ItemCount.Count ? rg.ItemCount[i] : 0);
                    }
                }
                if (normal + hidden == 0) continue;
                MapTable map;
                mapsCommon.TryGetValue(byMap.Key, out map);
                absorb.Add(new JObject { { "packId", packId }, { "mapId", byMap.Key }, { "map", map == null ? "" : TradeData.Text(map.MapNameTextId) }, { "normal", normal }, { "hidden", hidden }, { "items", new JArray(gains.Values.ToArray()) } });
            }
        }

        // 偷窃：FieldNpcTable 里带偷窃天赋组的 NPC（groups = 它自己的偷窃天赋组，跑商偷窃步骤用）
        var npcs = hasNpc ? ὪὯὥὤὭὧὭὢὦὭὥ.ὤὬὬὦὫὮὠὤὦὥὬ<Proto.Design.pack1.FieldNpcTable>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, "FieldNpcTable", packId) : null;
        // 商店：交互类型 3（Shop）的 NPC，[店编号, NPC 编号]；同一家店有几个商人时取第一个（同游戏查商人的函数）
        var shops = new JArray();
        if (npcs != null)
        {
            var seenShops = new HashSet<int>();
            foreach (var n in npcs)
            {
                if (n == null) continue;
                for (int i = 0; i < n.InteractionList.Count && i < n.InteractionValue.Count; i++)
                    if (n.InteractionList[i] == 3 && n.InteractionValue[i] > 0 && seenShops.Add(n.InteractionValue[i])) shops.Add(new JArray(n.InteractionValue[i], n.Id));
            }
            var thieves = npcs.Where(n => n != null && n.TalentSkillGroupList.Any(stealGroups.Contains)).GroupBy(n => n.Id).Select(g => g.First()).ToList();
            if (thieves.Count > 0)
                steal.Add(new JObject { { "packId", packId }, { "npcs", new JArray(thieves.Select(n => (object)new JObject {
                    { "id", n.Id }, { "name", TradeData.Text(n.NpcNameTextId) }, { "mapId", n.MapId },
                    { "groups", new JArray(n.TalentSkillGroupList.Where(stealGroups.Contains).Distinct().Select(x => (object)x).ToArray()) } }).ToArray()) } });
        }

        // 每张图的结构（MapUI.GetRegenRewardInfos / GetOnceRewardInfos 同一组函数，按卡带号取）：
        //   chests = 每周宝箱组 [组, 类型, 总数]（类型 1 / 3）；once = 一次性物件组 [组, 总数]（ResetByOneTime 且类型 != 5）；
        //   research = 有奖励的调查点 [编号, 1 = 特殊]
        var mapsOut = new JObject();
        // 调查表整张读进来自己查（游戏按编号取的 ὭὡὥὧὬὮὤὫὠὠὨ.ὯὫὭὩὩὠὯὣὨὧὤ 查不到会断言弹窗）
        var researchById = new Dictionary<int, Proto.Design.pack1.FieldResearchObjectTable>();
        if (hasResearch)
        {
            var rows = ὪὯὥὤὭὧὭὢὦὭὥ.ὤὬὬὦὫὮὠὤὦὥὬ<Proto.Design.pack1.FieldResearchObjectTable>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, "FieldResearchObjectTable", packId);
            if (rows != null) foreach (var r in rows) if (r != null && !researchById.ContainsKey(r.Id)) researchById[r.Id] = r;
        }
        var ways = new Dictionary<int, List<int>>();
        if (HasTable(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, packId, "FieldWaypointTable"))
        {
            var rows = ὪὯὥὤὭὧὭὢὦὭὥ.ὤὬὬὦὫὮὠὤὦὥὬ<Proto.Design.pack1.FieldWaypointTable>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_PACK, "FieldWaypointTable", packId);
            if (rows != null) foreach (var w in rows)
                {
                    if (w == null) continue;
                    List<int> ids;
                    if (!ways.TryGetValue(w.MapId, out ids)) ways[w.MapId] = ids = new List<int>();
                    if (!ids.Contains(w.Id)) ids.Add(w.Id);
                }
        }
        foreach (int mapId in mapIds.OrderBy(x => x))
        {
            MapTable mt;
            if (!mapsCommon.TryGetValue(mapId, out mt) || mt == null) continue;
            var chests = new JArray();
            var once = new JArray();
            var research = new JArray();
            if (hasObj) foreach (var g in ὢὬὭὦὢὢὯὤὧὢὮ.ὧὤὢὦὩὣὣὦὨὦὭ(packId, mapId))
            {
                if (g == null) continue;
                int total = ὢὬὭὦὢὢὯὤὧὢὮ.ὭὩὪὣὫὥὯὥὥὩὦ(g.ὮὯὣὨὬὮὣὨὮὭὩ, packId);
                if (g.ὧὦὠὮὥὫὢὭὫὭὫ == 1 || g.ὧὦὠὮὥὫὢὭὫὭὫ == 3) chests.Add(new JArray(g.ὮὯὣὨὬὮὣὨὮὭὩ, g.ὧὦὠὮὥὫὢὭὫὭὫ, total));
                if (g.ὣὨὠὯὡὧὨὠὦὫὢ == ὤὦὯὡὫὧὧὥὨὨὦ.ResetByOneTime && g.ὧὦὠὮὥὫὢὭὫὭὫ != 5) once.Add(new JArray(g.ὮὯὣὨὬὮὣὨὮὭὩ, total));
            }
            if (hasResearch && !string.IsNullOrEmpty(mt.MapScenePath))
                foreach (var so in ὠὯὦὠὬὠὪὣὢὧὨ.ὩὫὩὯὯὮὫὫὨὦὤ(packId, mt.MapScenePath))
                {
                    if (so == null || so.ὬὣὠὪὫὤὯὦὧὭὧ != ὧὩὮὩὩὬὢὬὫὣὢ.ResearchObject) continue;
                    Proto.Design.pack1.FieldResearchObjectTable r;
                    if (!researchById.TryGetValue(so.ὫὪὧὥὨὣὩὯὯὮὠ, out r)) continue;
                    if (r.RewardType == 0 && r.CollectionId == 0) continue;   // 同 MapUI.GetOnceRewardInfos
                    var kind = (ὨὬὮὧὩὬὤὢὠὪὢ)r.Type;
                    if (kind != ὨὬὮὧὩὬὤὢὠὪὢ.Normal && kind != ὨὬὮὧὩὬὤὢὠὪὢ.Special) continue;
                    research.Add(new JArray(r.Id, kind == ὨὬὮὧὩὬὤὢὠὪὢ.Special ? 1 : 0));
                }
            if (chests.Count + once.Count + research.Count == 0) continue;
            mapsOut[mapId.ToString()] = new JObject { { "chests", chests }, { "once", once }, { "research", research }, { "ways", new JArray(ways.ContainsKey(mapId) ? ways[mapId].ToArray() : new int[0]) } };
        }
        return new JObject { { "schema", Schema }, { "absorb", absorb }, { "steal", steal }, { "shops", shops }, { "maps", mapsOut } };
    }

    // ---------- 账号进度（不开库，实时读） ----------
    // 返回 [宝箱已开, 宝箱总数, 一次性已拿, 一次性总数, 传送点已激活, 传送点总数]；这张图没结构返回 null。
    // 已开 / 已拿只在当前卡带可读（readOpen）：别的卡带的这份数据要游戏发 FieldObjectPreviewRequest 才有（世界地图预览），助手不发请求，
    // 读到的是空表、恒为 0（冷审高 1）。readOpen = false 时已开 / 已拿返回 -1，由调用方沿用上次在那张卡带里读到的
    internal static int[] Progress(JObject entry, int pack, int map, bool readOpen)
    {
        var maps = entry == null ? null : entry["maps"] as JObject;
        var m = maps == null ? null : maps[map.ToString()] as JObject;
        if (m == null) return null;
        int co = 0, ct = 0, oo = 0, ot = 0;
        foreach (JArray c in m["chests"]) { if (readOpen) { var got = ὪὥὯὫὧὤὫὨὯὫὮ.ὥὮὬὮὧὠὡὧὦὩὬ(pack, (int)c[0]); co += got == null ? 0 : got.Count; } ct += (int)c[2]; }
        foreach (JArray o in m["once"]) { if (readOpen) { var got = ὪὥὯὫὧὤὫὨὯὫὮ.ὥὮὬὮὧὠὡὧὦὩὬ(pack, (int)o[0]); oo += got == null ? 0 : got.Count; } ot += (int)o[1]; }
        foreach (JArray r in m["research"]) { if (readOpen && ὪὮὣὫὮὮὣὩὥὯὠ.ὢὮὥὩὥὬὫὥὥὪὨ(pack, (int)r[0])) oo++; ot++; }
        int wo = 0, wt = 0;
        foreach (var w in (m["ways"] as JArray) ?? new JArray()) { wt++; if (readOpen && ὪὮὣὫὮὮὣὩὥὯὠ.ὨὬὪὩὨὬὫὦὨὣὢ((int)w)) wo++; }
        return readOpen ? new[] { co, ct, oo, ot, wo, wt } : new[] { -1, ct, -1, ot, -1, wt };
    }

    internal static JObject Stats(IEnumerable<int> packs)
    {
        int unlocked = 0, locked = 0, cached = 0, empty = 0;
        var pending = new List<string>();
        foreach (int p in packs.Distinct().OrderBy(x => x))
        {
            if (!Unlocked(p)) { locked++; continue; }
            unlocked++;
            JObject e;
            if (memory.TryGetValue(p, out e)) { cached++; if (Empty(e)) empty++; }
            else { string w; pending.Add(p + "（" + (lastWhy.TryGetValue(p, out w) && w != "" ? w : "等待扫描") + "）"); }
        }
        return new JObject { { "unlocked", unlocked }, { "locked", locked }, { "ready", cached }, { "empty", empty }, { "hits", Hits }, { "scans", Scans }, { "pending", new JArray(pending.ToArray()) } };
    }
}
