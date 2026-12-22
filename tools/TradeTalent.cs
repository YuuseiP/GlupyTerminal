using System;
using System.Collections.Generic;
using System.Linq;
using Proto.Design.common;
using Proto.Net;

// 天赋体检（助手 0.1.23 起，trade-daily-plan.md §3.4）：只读。跑商 / 跑图用到的每种天赋：
// 哪些角色带、有没有、能不能用（快捷菜单只列有这个角色且 Hp > 0 的，QuickMenuUI.cs:728-735）、等级和档位、经验、
// 是否经验已满等手动升级（CharTalentUI.cs:243：满级前 TalentExp ≥ 当前级 TalentGrowthTable.NeedExp 时「升级」按钮才亮）、
// 这一级的实际效果（天赋表 ValueList / CatalystValue / GetExp）、今天用了几次（服务器下发 UseCount）。
// 角色天赋：CharTable.TalentId → TalentTable（ClassType、MaxLevel、TalentSkillGroupId）→ TalentSkillTable(组, 等级)；
// 等级、经验在 CharDBInfo.TalentLevel / TalentExp（经验是累计值，进度 = TalentExp − 前几级 NeedExp 之和，CharTalentUI.cs:271-290）。
// 熟练度满了的由 TradeRunner.TradeTalentUpgrades 自动升级（12-22 起）。
static class TradeTalent
{
    // 跑商 / 跑图要用的（天赋类型，键，说明）；其余天赋也列，relevant = false
    internal static readonly int[] Relevant = { 16, 1, 4, 20, 3, 7, 2, 15, 6 };
    static readonly Dictionary<int, string> Keys = new Dictionary<int, string>
    {
        { 1, "steal" }, { 2, "dash" }, { 3, "overwhelm" }, { 4, "absorb" }, { 5, "hearing" }, { 6, "research" }, { 7, "cooking" }, { 8, "alchemy" },
        { 9, "equipmentMaking" }, { 10, "stateRecovery" }, { 11, "spellControl" }, { 12, "trapResearch" }, { 13, "moveSpeedUp" }, { 14, "immortal" },
        { 15, "waypoint" }, { 16, "discount" }, { 17, "stealth" }, { 18, "dispatch" }, { 19, "charmByNpc" }, { 20, "summon" },
    };
    internal static readonly Dictionary<int, string> Purpose = new Dictionary<int, string>
    {
        { 16, "跑商：砍价（折扣对整个商店界面生效）" }, { 1, "跑商：偷窃" }, { 4, "跑商 / 跑图：吸收宝箱" }, { 20, "跑图：召集" },
        { 3, "跑图：压制" }, { 7, "跑商：料理" }, { 2, "跑图：疾跑" }, { 15, "跑图：传送点" }, { 6, "跑图：调查" },
    };

    internal sealed class Holder
    {
        public int CharId, Level, MaxLevel, Exp, LevelExp, NeedExp, TalentId, Hp;
        public long InvenIndex;
        public bool Owned, Usable, ExpFull, MatsOk;
        public string Name = "", LevelName = "";
        public TalentSkillTable Skill;
        public List<object> Mats = new List<object>();
    }

    internal sealed class Entry
    {
        public int ClassType;
        public string Key = "", SkillName = "";
        public List<Holder> Holders = new List<Holder>();
        public Holder Best;   // 能用的里面等级最高的（同级天赋 Id 大的优先，同 DailyCraft.CraftChar）
        // 有每天次数的天赋（压制 / 吸收 / 召集）：次数按角色（天赋组）各算各的，这里是能用的角色合计；UsedToday 每次现读
        public List<TalentSkillTable> Counted = new List<TalentSkillTable>();
        public int DailyLimit { get { return Counted.Sum(x => LimitOf(x)); } }
        public int UsedToday { get { return Counted.Count == 0 ? -1 : Counted.Sum(x => LimitOf(x) - LeftOf(x)); } }
        public int Left { get { return Counted.Sum(x => LeftOf(x)); } }
    }

    static bool HasLimit(TalentSkillTable row) { return row != null && (row.ClassType == 3 || row.ClassType == 4 || row.ClassType == 20) && row.ValueList.Count > 0 && row.ValueList[0] > 0; }
    static int LimitOf(TalentSkillTable row) { return HasLimit(row) ? (int)row.ValueList[0] : 0; }

    // 这个角色的这种天赋今天还能用几次；没有每天次数限制的返回 -1
    internal static int LeftOf(TalentSkillTable row)
    {
        if (!HasLimit(row)) return -1;
        int used = 0;
        try { used = ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(row.GroupId); } catch { }
        return Math.Max(0, LimitOf(row) - used);
    }

    internal static string LevelName(int level)
    {
        try { string t = AccountSnapshot.Label(26900 + level); if (!String.IsNullOrEmpty(t)) return t; } catch { }
        switch (level) { case 1: return "Novice"; case 2: return "Expert"; case 3: return "Master"; case 4: return "Maestro"; case 5: return "God"; }
        return "Lv" + level;
    }

    static string GameText(int id) { try { return id > 0 ? (ὢὦὢὥὣὭὤὩὯὬὨ.ὣὪὡὢὥὭὨὥὪὭὩ(id) ?? "") : ""; } catch { return ""; } }
    static string Text(int id) { try { return id > 0 ? AccountSnapshot.Label(id) : ""; } catch { return ""; } }

    // 全部天赋类型的体检
    internal static Dictionary<int, Entry> Check()
    {
        var result = new Dictionary<int, Entry>();
        var owned = new Dictionary<int, CharDBInfo>();
        try
        {
            var list = ὪὮὣὫὮὮὣὩὥὯὠ.ὣὥὫὤὦὡὨὢὮὩὧ;
            if (list != null) foreach (var c in list) if (c != null && !owned.ContainsKey(c.Id)) owned[c.Id] = c;
        }
        catch { }
        Dictionary<int, CharTable> chars;
        try { chars = TradeData.Table<CharTable>("CharTable", r => r.Id); } catch { chars = new Dictionary<int, CharTable>(); }
        // 表里读不到时至少列自己有的角色
        foreach (var id in owned.Keys) if (!chars.ContainsKey(id)) try { var t = ὠὤὫὠὪὢὭὢὯὫὬ.ὦὬὣὢὤὥὯὣὬὦὪ(id); if (t != null) chars[id] = t; } catch { }
        foreach (var table in chars.Values)
        {
            try
            {
                if (table == null || table.TalentId == 0) continue;
                var talent = ὭὦὯὡὫὭὩὨὡὧὨ.ὣὢὫὤὬὡὡὨὠὪὮ(table.TalentId);
                if (talent == null) continue;
                Entry e;
                if (!result.TryGetValue(talent.ClassType, out e))
                {
                    string key;
                    result[talent.ClassType] = e = new Entry { ClassType = talent.ClassType, Key = Keys.TryGetValue(talent.ClassType, out key) ? key : "type" + talent.ClassType };
                }
                CharDBInfo db;
                owned.TryGetValue(table.Id, out db);
                var h = new Holder { CharId = table.Id, TalentId = talent.Id, MaxLevel = talent.MaxLevel, Owned = db != null, Name = Text(table.CharNameTextId) };
                if (h.Name == "") h.Name = "角色 " + table.Id;
                int level = db != null ? Math.Max(1, db.TalentLevel) : 1;
                h.Level = db != null ? db.TalentLevel : 0;
                h.LevelName = db != null ? LevelName(db.TalentLevel) : "";
                h.Skill = ὭὦὯὡὫὭὩὨὡὧὨ.ὥὣὧὫὬὣὠὡὥὫὪ(talent.TalentSkillGroupId, level);
                if (e.SkillName == "") e.SkillName = GameText(talent.TalentNameTextId);   // 游戏显示天赋名用 TalentTable.TalentNameTextId（CharTalentUI.cs:194）
                if (e.SkillName == "" && h.Skill != null && h.Skill.TalentSkillNameLocalTextId.Count > 0) e.SkillName = GameText(h.Skill.TalentSkillNameLocalTextId[0]);
                if (db != null)
                {
                    h.InvenIndex = db.InvenIndex;
                    h.Hp = (int)db.Hp;
                    h.Usable = db.Hp > 0;
                    h.Exp = db.TalentExp;
                    try
                    {
                        var growth = ὭὦὯὡὫὭὩὨὡὧὨ.ὯὨὢὮὯὨὨὦὫὬὣ(talent.Id, db.TalentLevel);
                        var all = ὭὦὯὡὫὭὩὨὡὧὨ.ὧὯὡὩὥὨὪὤὮὪὦ(talent.Id);
                        int before = 0;
                        if (all != null) foreach (var g in all) if (g != null && db.TalentLevel > g.Id) before += g.NeedExp;
                        h.LevelExp = db.TalentLevel > 1 ? db.TalentExp - before : db.TalentExp;
                        if (growth != null)
                        {
                            h.NeedExp = growth.NeedExp;
                            h.ExpFull = db.TalentLevel < talent.MaxLevel && h.LevelExp >= growth.NeedExp;   // TalentExp 是累计值，要减掉前几级的（QuickMenuTalentSkillLoopScrollItem.cs「升级」按钮同一算法；12-22 实机改对）
                            h.MatsOk = true;
                            for (int i = 0; i < growth.GrowthItemType.Count; i++)
                            {
                                long have = 0;
                                try { have = ὪὮὣὫὮὮὣὩὥὯὠ.ὥὪὪὣὫὪὫὯὢὢὫ((ὬὢὩὮὠὫὨὨὦὦὥ)growth.GrowthItemType[i], growth.GrowthItemId[i]); } catch { }
                                if (have < growth.GrowthItemCount[i]) h.MatsOk = false;
                                h.Mats.Add(new { name = TradeDataName(growth.GrowthItemType[i], growth.GrowthItemId[i]), have, need = growth.GrowthItemCount[i] });
                            }
                        }
                    }
                    catch { }
                }
                e.Holders.Add(h);
                if (h.Usable && h.Skill != null && (e.Best == null || h.Level > e.Best.Level || (h.Level == e.Best.Level && h.TalentId > e.Best.TalentId))) e.Best = h;
            }
            catch { }
        }
        foreach (var e in result.Values)
        {
            e.Counted = e.Holders.Where(h => h.Usable && HasLimit(h.Skill)).Select(h => h.Skill).GroupBy(x => x.GroupId).Select(x => x.First()).ToList();
            e.Holders = e.Holders.OrderByDescending(h => h.Usable).ThenByDescending(h => h.Owned).ThenByDescending(h => h.Level).ThenBy(h => h.CharId).ToList();
        }
        return result;
    }

    static string TradeDataName(int type, int id)
    {
        try { string n = AccountSnapshot.ItemName(type, id); if (!String.IsNullOrEmpty(n)) return n; } catch { }
        return type == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold ? "金币" : "#" + type + ":" + id;
    }

    // 这一级的实际效果（读代码确认的才解释，其余给原始 ValueList）
    internal static string Effect(int classType, TalentSkillTable row, int level)
    {
        if (row == null) return "";
        var v = row.ValueList;
        Func<int, string> at = i => i < v.Count ? Math.Round(v[i], 2).ToString() : "?";
        switch (classType)
        {
            case 16: return "砍价折扣 " + at(1) + "%（TalentSkillManager.cs:583）";
            case 3: case 4: case 20: return "每天 " + at(0) + " 次";
            case 1: return row.ResetType == 2 ? "同一 NPC 每 7 天一次" : row.ResetType == 0 ? "冷却 " + at(1) + " 秒" : "每天一次";
            case 7: return "能做配方等级 ≤ " + level + " 的料理（CookingSelectUI.cs:230）";
        }
        return "";
    }

    // 写进 trade-data.json 的 talents
    internal static List<object> Export(Dictionary<int, Entry> all)
    {
        var output = new List<object>();
        foreach (var e in all.Values.OrderBy(x => Array.IndexOf(Relevant, x.ClassType) < 0 ? 99 : Array.IndexOf(Relevant, x.ClassType)).ThenBy(x => x.ClassType))
        {
            string purpose;
            Purpose.TryGetValue(e.ClassType, out purpose);
            output.Add(new
            {
                classType = e.ClassType, key = e.Key, name = e.SkillName, relevant = Array.IndexOf(Relevant, e.ClassType) >= 0, purpose = purpose ?? "",
                usable = e.Best != null, best = e.Best == null ? 0 : e.Best.CharId,
                usedToday = e.UsedToday, dailyLimit = e.DailyLimit,
                holders = e.Holders.Select(h => (object)new
                {
                    charId = h.CharId, name = h.Name, owned = h.Owned, usable = h.Usable, hp = h.Hp, talentId = h.TalentId,
                    level = h.Level, levelName = h.LevelName, maxLevel = h.MaxLevel, exp = h.Exp, levelExp = h.LevelExp, needExp = h.NeedExp,
                    expFull = h.ExpFull, matsOk = h.MatsOk, mats = h.Mats,
                    effect = Effect(e.ClassType, h.Skill, h.Level), catalyst = h.Skill == null ? 0 : h.Skill.CatalystValue, getExp = h.Skill == null ? 0 : h.Skill.GetExp,
                    resetType = h.Skill == null ? 0 : h.Skill.ResetType, values = h.Skill == null ? new float[0] : h.Skill.ValueList.ToArray(),
                }).ToArray(),
                // 各级的效果（终端「最该先练哪个」按它比）
                levels = LevelRows(e),
            });
        }
        return output;
    }

    static object[] LevelRows(Entry e)
    {
        var any = e.Holders.FirstOrDefault(h => h.Owned) ?? e.Holders.FirstOrDefault();
        if (any == null) return new object[0];
        try
        {
            var talent = ὭὦὯὡὫὭὩὨὡὧὨ.ὣὢὫὤὬὡὡὨὠὪὮ(any.TalentId);
            var rows = new List<object>();
            for (int level = 1; level <= talent.MaxLevel; level++)
            {
                var row = ὭὦὯὡὫὭὩὨὡὧὨ.ὥὣὧὫὬὣὠὡὥὫὪ(talent.TalentSkillGroupId, level);
                if (row == null) continue;
                rows.Add(new { level, levelName = LevelName(level), effect = Effect(e.ClassType, row, level), catalyst = row.CatalystValue, getExp = row.GetExp, values = row.ValueList.ToArray() });
            }
            return rows.ToArray();
        }
        catch { return new object[0]; }
    }

    // 变化签名（trade-data.json 跟着天赋等级 / 经验 / Hp 重写）
    internal static int Signature()
    {
        int hash = 23;
        try
        {
            var list = ὪὮὣὫὮὮὣὩὥὯὠ.ὣὥὫὤὦὡὨὢὮὩὧ;
            if (list != null)
                unchecked { foreach (var c in list) if (c != null) hash = hash * 31 + c.Id * 7 + c.TalentLevel * 131 + c.TalentExp + (c.Hp > 0 ? 1 : 0); }
        }
        catch { }
        return hash;
    }
}
