using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 好感（Friendship）：判断每件好感服装现在能不能涨好感、卡在哪一步（助手 0.5.4）。
// 全部用游戏自己的判断函数（静态类 ὮὫὨὧὪὩὯὧὨὤὨ，客户端 B709BFE5…），机制见 docs/planner/friendship.md：
// - 好感按「好感服装」算（FriendshipCostumeTable，一件服装一行，键 = 好感服装编号），等级 / 经验在 FriendshipDBInfo（登录时 FriendshipInfoRequest 载入）。
// - 当前等级上限 ὮὯὬὢὪὦὢὦὬὭὣ(编号, out 原因)：没拥有服装 → 1（原因 1）；角色没觉醒（CharAwakeDBInfo.IsAwake）→ FriendshipMaxLevel1（原因 2）；
//   服装潜能节点没全开（CostumeNodeTable 条数 ≠ 已解锁 PotentialId 条数）→ FriendshipMaxLevel2（原因 3）；都满足 → FriendshipMaxLevel3（原因 0）。
//   等级 ≥ 上限就涨不了（ὡὣὫὪὣὯὫὡὪὪὯ），咨询 / 送礼的经验都进不去。
// - 咨询：每件服装每天 1 次（ὩὦὬὡὥὥὯὦὬὧὨ，按每日重置时间看 LastCounselingDate），全体共用咨询次数 FriendshipApFree + FriendshipApStack；
//   快速咨询要这件服装已做过 QuickCounselingUnlockCount 段普通咨询（ὥὭὥὯὩὨὫὭὯὭὢ）。可快速咨询 = ὮὠὫὤὣὬὯὨὮὡὨ（同时排除上面全部情况）。
// 结果写 captures/account/friendship.json，终端「日常」页「好感」卡片显示。全部未实机验证。
public sealed partial class GearAssistant
{
    sealed class FriendRow
    {
        public int Id, CostumeId, UniqueCharId, Level, Exp, Need, Cap, Sessions;
        public string Char = "", Costume = "", Block = "";
        public bool Owned, Awake, PotentialFull, TodayLeft, QuickUnlocked, CanQuick;
        public int Remaining { get { return Need > 0 ? Math.Max(0, Need - Exp) : int.MaxValue; } }
        public string Label { get { return (Char != "" ? Char + "·" : "") + Costume; } }
    }

    string friendshipPath;
    float nextFriendshipScan;
    bool friendshipDirty;
    string friendshipError = "";
    string friendshipSummary = "";

    static string SafeLabel(int textId)
    {
        try { return SettleItemLabel(ὦὠὢὥὥὣὪὫὡὡὮ.ὬὯὯὥὠὬὠὠὢὠὬ(textId)) ?? ""; } catch { return ""; }
    }

    // 只读：逐件好感服装调游戏的判断函数。每件都先自己判空（游戏的 DataNotFound 断言会弹错误窗）
    static List<FriendRow> ScanFriendship()
    {
        var rows = new List<FriendRow>();
        var ids = ὥὩὩὯὨὥὫὮὧὩὨ.ὬὢὠὣὯὫὯὡὨὫὡ() ?? new List<int>();
        foreach (int id in ids)
        {
            var friendTable = ὥὩὩὯὨὥὫὮὧὩὨ.ὨὥὯὮὤὡὠὬὨὠὢ(id);
            if (friendTable == null) continue;
            var costumeTable = ὠὥὪὩὭὪὩὧὧὨὬ.ὣὮὬὪὨὮὣὧὢὪὢ(friendTable.CostumeId);
            if (costumeTable == null) continue;
            var row = new FriendRow { Id = id, CostumeId = friendTable.CostumeId, UniqueCharId = costumeTable.UseUniqueCharId, Costume = SafeLabel(costumeTable.CostumeNameTextId) };
            var charTable = ὫὡὩὤὭὠὦὯὦὤὠ.ὬὯὯὫὭὦὢὦὠὦὥ(costumeTable.UseUniqueCharId);
            if (charTable != null) row.Char = SafeLabel(charTable.CharNameTextId);
            row.Owned = ὮὫὨὧὪὩὯὧὨὤὨ.ὩὨὢὪὮὮὤὩὦὦὨ(id, false);
            if (!row.Owned) { row.Block = "unowned"; rows.Add(row); continue; }
            var info = ὮὫὨὧὪὩὯὧὨὤὨ.ὨὯὫὩὠὬὪὥὫὮὨ(id);
            row.Level = info == null ? 1 : info.Level;   // 与游戏一样：拥有但还没有好感记录的按 Lv1、0 经验
            row.Exp = info == null ? 0 : info.Exp;
            int reason;
            row.Cap = ὮὫὨὧὪὩὯὧὨὤὨ.ὮὯὬὢὪὦὢὦὬὭὣ(id, out reason, true);
            row.Awake = ὮὫὨὧὪὩὯὧὨὤὨ.ὧὪὩὠὯὧὩὥὥὬὭ(id);
            row.PotentialFull = ὮὫὨὧὪὩὯὧὨὤὨ.ὧὣὯὥὨὦὬὦὬὠὪ(id);
            var levelTable = ὥὩὩὯὨὥὫὮὧὩὨ.ὮὬὣὦὤὧὠὭὭὧὧ(id, row.Level);
            row.Need = levelTable == null ? 0 : levelTable.RequiredExpNextLevel;
            row.TodayLeft = ὮὫὨὧὪὩὯὧὨὤὨ.ὩὦὬὡὥὥὯὦὬὧὨ(id) > 0;
            row.Sessions = ὮὫὨὧὪὩὯὧὨὤὨ.ὡὫὩὮὤὮὪὯὠὨὬ(id);
            row.QuickUnlocked = ὮὫὨὧὪὩὯὧὨὤὨ.ὥὭὥὯὩὨὫὭὯὭὢ(id);
            row.CanQuick = ὮὫὨὧὪὩὯὧὨὤὨ.ὮὠὫὤὣὬὯὨὮὡὨ(id);
            if (row.Level < row.Cap) row.Block = "grow";
            else row.Block = reason == 2 ? "awake" : reason == 3 ? "potential" : reason == 1 ? "unowned" : "max";
            rows.Add(row);
        }
        return rows;
    }

    static long FriendshipAp()
    {
        try { return ὮὫὨὧὪὩὯὧὨὤὨ.ὬὬὬὤὥὢὢὪὮὡὤ(); } catch { return -1; }
    }

    // 登录、服装列表到了之后等 20 秒（好感数据随登录批量包到；停在标题画面不算，0.1.9），之后每 10 分钟、一键日常每轮结束后（friendshipDirty）、
    // F10 手动刷新时重算并写 friendship.json；战斗中、一键日常在跑时不算
    float friendshipReadyAt;
    void FriendshipNotReady() { friendshipReadyAt = 0f; }
    static bool CostumesReady()
    {
        try { var costumes = ὡὨὧὩὫὡὣὮὪὡὭ.ὯὧὭὫὦὢὨὠὭὮὪ; return costumes != null && costumes.Count > 0; }
        catch { return false; }
    }

    void TickFriendship()
    {
        if (friendshipPath == null) return;
        // 登录、服装列表都到了才开始计时：列表还空着就算，会写出一份全是「没拥有」的 friendship.json
        if (!LoggedIn() || !CostumesReady()) { FriendshipNotReady(); return; }
        if (inBattle || dailyRunning) return;
        if (friendshipReadyAt <= 0f) { friendshipReadyAt = Time.realtimeSinceStartup; friendshipDirty = true; return; }
        if (Time.realtimeSinceStartup - friendshipReadyAt < 20f) return;
        if (!friendshipDirty && Time.realtimeSinceStartup < nextFriendshipScan) return;
        friendshipDirty = false;
        nextFriendshipScan = Time.realtimeSinceStartup + 600f;
        WriteFriendship();
    }

    void WriteFriendship()
    {
        try
        {
            var rows = ScanFriendship();
            var def = ὥὡὢὩὬὧὭὧὢὫὠ.ὤὨὩὠὨὧὯὠὣὪὠ;
            var items = new JArray();
            foreach (var row in rows)
                items.Add(J("id", row.Id, "costumeId", row.CostumeId, "uniqueCharId", row.UniqueCharId, "char", row.Char, "costume", row.Costume,
                    "owned", row.Owned, "level", row.Level, "exp", row.Exp, "need", row.Need, "cap", row.Cap, "block", row.Block,
                    "awake", row.Awake, "potentialFull", row.PotentialFull, "todayLeft", row.TodayLeft, "sessions", row.Sessions,
                    "quickUnlocked", row.QuickUnlocked, "canQuick", row.CanQuick));
            var data = J("kind", "friendship", "version", 1, "at", DateTime.UtcNow.ToString("o"), "assistant", AssistantVersion,
                "ap", FriendshipAp(),
                "maxAp", def == null ? 0 : def.MaxCounselingAP, "perCostume", def == null ? 0 : def.MaxCounselingAPByCostume,
                "quickUnlock", def == null ? 0 : def.QuickCounselingUnlockCount,
                "caps", def == null ? new JArray() : new JArray(def.FriendshipMaxLevel1, def.FriendshipMaxLevel2, def.FriendshipMaxLevel3),
                "items", items);
            WriteAtomic(friendshipPath, data.ToString());
            int grow = rows.Count(r => r.Block == "grow"), awake = rows.Count(r => r.Block == "awake"), potential = rows.Count(r => r.Block == "potential"), max = rows.Count(r => r.Block == "max");
            friendshipSummary = "能涨 " + grow + " · 卡觉醒 " + awake + " · 卡潜能 " + potential + " · 满级 " + max + " · 没拥有 " + rows.Count(r => r.Block == "unowned");
            friendshipError = "";
        }
        catch (Exception error)
        {
            if (friendshipError == "") log.LogWarning("好感统计失败：" + error);
            friendshipError = "好感统计失败：" + error.Message;
        }
    }

    // 快速咨询（默认关，auto-daily.md §6 R3）：只挑「还能涨好感、今天没咨询过、已解锁快速咨询」的服装，离升级最近的先做；
    // 调玩家在好感界面点「快速咨询」时游戏调的同一个函数 ὬὭὮὩὭὬὣὣὥὯὫ(编号, 已做过的随机一段, 回调)（FriendshipManageUI.cs:1880-1898）。
    // 结果写角色名、服装名、等级变化和经验。
    // 终端写进 daily-plan.json options.counselList 的好感服装编号（FriendshipCostumeTable 的键，与 friendship.json 的 id 相同），保持顺序、去重
    List<int> CounselList()
    {
        var list = new List<int>();
        try
        {
            var array = dailyOptions["counselList"] as JArray;
            if (array == null) return list;
            foreach (var token in array)
            {
                int id;
                try { id = (int)token; } catch { continue; }
                if (id > 0 && !list.Contains(id)) list.Add(id);
            }
        }
        catch { }
        return list;
    }

    IEnumerator DailyCounsel(DailyTask t)
    {
        List<FriendRow> rows;
        try { rows = ScanFriendship(); }
        catch (Exception error) { t.State = "fail"; t.Result = "读好感数据出错：" + error.Message; yield break; }
        var picks = rows.Where(r => r.Block == "grow" && r.CanQuick).OrderBy(r => r.Remaining).ThenByDescending(r => r.Level).ToList();
        int grow = rows.Count(r => r.Block == "grow");
        // R3 第三档（助手 0.6.0）：终端「好感」卡片选「按名单」时（counselMode = 1），只咨询名单里的（counselList = 好感服装编号），按名单顺序；
        // 名单里满级 / 卡上限 / 今天咨询过的照样跳过。名单是空的就什么都不做（不退回自动）
        bool byList = DailyOption("counselMode", 0) == 1;
        if (byList)
        {
            var order = CounselList();
            var byId = picks.ToDictionary(r => r.Id);
            picks = order.Where(id => byId.ContainsKey(id)).Select(id => byId[id]).ToList();
            DailyLog(t.Name + "：按名单咨询——名单 " + order.Count + " 件，其中今天能快速咨询又能涨的 " + picks.Count + " 件");
            if (order.Count == 0) { t.Result = "选了「按名单」但名单是空的：在终端「日常」页「好感」卡片里勾选要咨询的服装"; yield break; }
        }
        DailyLog(t.Name + "：能涨好感的 " + grow + " 件，其中今天能快速咨询的 " + picks.Count + " 件（今天已咨询 " + rows.Count(r => r.Block == "grow" && !r.TodayLeft)
            + "、快速咨询没解锁 " + rows.Count(r => r.Block == "grow" && r.TodayLeft && !r.QuickUnlocked) + "）；咨询次数还剩 " + FriendshipAp());
        if (picks.Count == 0)
        {
            t.Result = FriendshipAp() <= 0 ? "今天的咨询次数用完了"
                : byList ? "名单里没有今天能快速咨询又能涨好感的服装（都咨询过、卡上限或没解锁快速咨询）"
                : "没有能快速咨询又能涨好感的服装（" + grow + " 件能涨的今天都咨询过或没解锁快速咨询）";
            yield break;
        }
        var random = new System.Random();
        var done = new List<string>();
        foreach (var pick in picks)
        {
            if (dailyStopAsked || done.Count >= 30) break;
            if (!ὮὫὨὧὪὩὯὧὨὤὨ.ὮὠὫὤὣὬὯὨὮὡὨ(pick.Id)) continue;   // 次数刚用完等，游戏自己的判断为准
            var sessions = ὮὫὨὧὪὩὯὧὨὤὨ.ὡὧὥὥὠὧὣὯὮὦὭ(pick.Id);
            if (sessions == null || sessions.Count == 0) continue;
            int id = pick.Id, session = sessions[random.Next(sessions.Count)], gained = -1;
            int beforeLevel = pick.Level;
            Action<List<ὢὣὠὣὪὦὯὬὯὬὨ>, bool, int> callback = (rewards, correct, exp) => { gained = exp; };
            yield return DailySend(t, "快速咨询 " + pick.Label, () => ὮὫὨὧὪὩὯὧὨὤὨ.ὬὭὮὩὭὬὣὣὥὯὫ(id, session, callback));
            if (!DailyOk()) { if (dailySent) break; continue; }
            var info = ὮὫὨὧὪὩὯὧὨὤὨ.ὨὯὫὩὠὬὪὥὫὮὨ(id);
            int afterLevel = info == null ? beforeLevel : info.Level;
            string text = pick.Label + (afterLevel > beforeLevel ? " Lv" + beforeLevel + "→" + afterLevel : " Lv" + afterLevel) + (gained >= 0 ? " +" + gained : "");
            done.Add(text);
            t.Done = done.Count;
            t.Result = "咨询了 " + done.Count + " 次：" + string.Join("、", done.ToArray());
        }
        friendshipDirty = true;
        if (done.Count == 0 && t.Result == "") t.Result = "没咨询成（看 daily.log）";
    }
}
