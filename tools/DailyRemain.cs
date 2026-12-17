using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 一键日常「今天还剩」：最后列出今天还没做 / 还能打的内容（只读查询，不领奖、不扫荡、不进战斗）。
public sealed partial class GearAssistant
{
    static List<JObject> dailyRemain;
    static DateTime dailyRemainAt = DateTime.MinValue;

    // 各玩法静态查询入口与字段参考自 DailySettlementUI、DailyShortcutLoopScrollItem、ὨὨὬὣὮὨὦὠὩὪὦ 与 ὯὧὢὯὭὨὤὦὪὫὯ。
    IEnumerator DailyRemain(DailyTask t)
    {
        dailyRemain = new List<JObject>();
        dailyRemainAt = DateTime.UtcNow;

        // 先刷新还没在本轮日常里拉过、或游戏启动后未实时更新的只读信息。
        // 玩法挑战状态始终刷新一次（DailyShortcutLobby / DailyChallengeInfoRequest，DailySettlementUI.cs:495-560, ὯὧὢὯὭὨὤὦὪὫὯ.cs:112）。
        yield return DailySend(t, "查玩法挑战状态", delegate { ὯὧὢὯὭὨὤὦὪὫὯ.ὮὯὯὦὡὣὠὥὧὬὨ(null); }, true);
        if (dailyStopAsked) yield break;

        if (!RemainTaskFinished("trap")
            && RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ.Fishing)
            && ὬὥὥὫὢὣὮὢὡὨὭ.ὣὨὨὮὦὥὪὥὮὢὯ(Define_ContentOpenType.ContentUnlockFishingTrap, 1)
            && ὣὭὪὬὨὩὬὬὨὬὤ.ὣὬὪὬὫὭὯὣὭὭὮ <= 0)
        {
            yield return DailySend(t, "查渔笼状态", delegate { ὣὭὪὬὨὩὬὬὨὬὤ.ὬὢὬὣὬὯὤὩὫὭὠ(false, null); }, true);
            if (dailyStopAsked) yield break;
        }

        if (!RemainTaskFinished("followers"))
        {
            yield return DailySend(t, "查恶魔城每日状态", delegate { ὢὠὡὬὢὤὧὣὡὫὠ.ὡὬὫὥὮὫὦὤὠὦὣ(false, null); }, true);
            if (dailyStopAsked) yield break;
            yield return DailySend(t, "查末日之书状态", delegate { ὯὬὠὥὯὥὣὩὪὫὦ.ὨὮὢὬὩὣὨὭὦὠὠ(null, false); }, true);
            if (dailyStopAsked) yield break;
        }

        if (!RemainTaskFinished("statue"))
        {
            yield return DailySend(t, "查雕像状态", delegate { ὣὣὥὭὨὡὦὡὬὩὡ.ὬὤὤὭὣὩὯὧὪὦὫ(false, null); }, true);
            if (dailyStopAsked) yield break;
        }

        if (!RemainTaskFinished("mission"))
        {
            yield return DailySend(t, "查任务进度", delegate { ὥὣὠὬὭὪὮὬὠὪὪ.ὬὥὤὣὡὧὪὦὣὠὨ(true, null, false); }, true);
            if (dailyStopAsked) yield break;
        }

        var items = new List<JObject>();

        // 1. 每日结算里今天还没领完 / 没用完的项目（kind = "settle"）
        try
        {
            RemainCollectSettle(items);
        }
        catch (Exception error)
        {
            DailyLog("今天还剩：每日结算 查询出错：" + error.Message);
        }

        // 2. 内容捷径里今天还有免费票 / 未通关卡的玩法（kind = "content"）
        var coveredCurrencies = new HashSet<ὪὧὥὭὪὪὠὥὡὯὪ>();
        try
        {
            RemainCollectContent(items, coveredCurrencies);
        }
        catch (Exception error)
        {
            DailyLog("今天还剩：内容捷径 查询出错：" + error.Message);
        }

        // 3. 每日 / 每周任务未完成进度（kind = "mission"）
        try
        {
            RemainCollectMission(items);
        }
        catch (Exception error)
        {
            DailyLog("今天还剩：每日·每周任务 查询出错：" + error.Message);
        }

        // 4. 免费票和免费行动力余额（kind = "ticket"）
        try
        {
            RemainCollectTickets(items, coveredCurrencies);
        }
        catch (Exception error)
        {
            DailyLog("今天还剩：免费票和行动力 查询出错：" + error.Message);
        }

        dailyRemain = items;
        dailyRemainAt = DateTime.UtcNow;
        dailyBattleInfo = DailyBattleInfo() ?? dailyBattleInfo;   // 只在一键日常里读设计表（见 DailyBattle.cs）

        if (items.Count == 0)
        {
            t.Done = 0;
            t.Result = "今天的都做完了";
            DailyLog("今天还剩：今天的都做完了");
            yield break;
        }

        var summaryParts = new List<string>();
        foreach (var item in items)
        {
            string name = item["name"] == null ? "" : item["name"].ToString();
            string detail = item["detail"] == null ? "" : item["detail"].ToString();
            string line = string.IsNullOrEmpty(detail) ? name : name + "（" + detail + "）";
            summaryParts.Add(line);
            DailyLog("今天还剩 [" + item["kind"] + "] " + line);
        }

        t.Done = items.Count;
        t.State = "done";
        t.Result = "还剩 " + items.Count + " 项：" + SettleShort(string.Join("、", summaryParts.ToArray()), 100);
    }

    bool RemainTaskFinished(string id)
    {
        if (dailyTasks == null) return false;
        foreach (var task in dailyTasks)
            if (task.Id == id) return task.State == "done" || task.State == "none";
        return false;
    }

    static void RemainAdd(List<JObject> items, string kind, string name, string detail)
    {
        items.Add(J("kind", kind, "name", name, "detail", detail ?? ""));
    }

    // 每日结算解锁条件（与 DailySettlementUI.ὬὢὠὡὬὨὠὣὯὣὥ 一致，DailySettlementUI.cs:988-1028；
    // 静态条件检查函数见 ὨὨὬὣὮὨὦὠὩὪὦ.cs:40-400）。
    static bool RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ rowType)
    {
        if (!ὨὨὬὣὮὨὦὠὩὪὦ.ὤὡὪὨὥὬὭὫὬὮὣ(rowType)) return false;
        var rt = ὣὡὡὪὤὪὪὦὮὭὪ.ὠὭὣὫὡὣὫὨὬὩὧ((int)rowType);
        if (rt != null && rt.ContentOpenTicketId != 0 && ὬὥὥὫὢὣὮὢὡὨὭ.ὪὪὡὦὥὯὡὢὫὡὢ(rt.ContentOpenTicketId) == null)
            return false;
        return true;
    }

    void RemainCollectSettle(List<JObject> items)
    {
        // 狩猎：检查冒险航线 / 哥布林 / 史莱姆 / 圣石洞穴 4 个条目是否还有可扫荡且免费体力足够的项目
        // （DailySettlementHuntItem.cs:98-154，ὣὡὡὪὤὪὪὦὮὭὪ.cs:152-195）。
        var huntRows = new ὪὦὥὫὠὬὭὩὠὢὨ[]
        {
            ὪὦὥὫὠὬὭὩὠὢὨ.HuntGround,
            ὪὦὥὫὠὬὭὩὠὢὨ.Goblin,
            ὪὦὥὫὠὬὭὩὠὢὨ.Slime,
            ὪὦὥὫὠὬὭὩὠὢὨ.Element
        };
        bool anyHuntAble = false;
        foreach (var row in huntRows)
        {
            if (!RemainIsRoutineUnlocked(row)) continue;
            int packId;
            int level;
            HuntDispatchTable h = ὣὡὡὪὤὪὪὦὮὭὪ.ὫὨὮὭὡὦὪὭὤὯὯ(row, out packId, out level);
            if (h == null || h.ApPerTime <= 0) continue;
            if (ὥὠὩὤὪὧὣὦὡὧὣ.ὤὧὪὫὦὯὪὪὣὤὠ(h.GroupId, h.Id) != ὠὠὩὣὪὪὫὦὫὯὧ.ABLE) continue;
            var apType = ὪὧὥὭὪὪὠὥὡὯὪ.FreeHuntingAP;
            if (h.TypeGroupId >= 3)
            {
                SkyWayFieldTable sky = ὮὮὯὫὬὩὭὧὫὥὩ.ὨὠὨὫὤὥὧὥὭὦὮ(h.TypeGroupId, h.TypeId);
                if (sky != null && sky.ApType == 2) apType = ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP;
            }
            if (ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(apType, false) >= h.ApPerTime)
            {
                anyHuntAble = true;
                break;
            }
        }
        if (anyHuntAble)
        {
            long rice = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.FreeHuntingAP, false);
            long torch = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP, false);
            RemainAdd(items, "settle", "狩猎", "还剩米饭 " + rice + " / 火把 " + torch);
        }

        // 餐馆营业额（CafeteriaSettlementButton.cs:18-21，GameScheduleManager.cs:2378-2383）
        if (RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ.Cafeteria)
            && ὬὥὥὫὢὣὮὢὡὨὭ.ὣὨὨὮὦὥὪὥὮὢὯ(Define_ContentOpenType.ContentUnlockDating, 1)
            && ὡὣὫὯὩὪὧὠὥὦὪ.ὨὥὫὥὢὣὦὦὫὣὮ != null)
        {
            DateTime start = ὭὩὪὮὧὢὡὫὯὩὬ.ὢὥὤὤὣὥὭὫὬὫὣ.UnixTimeStampToDateTime(ὡὣὫὯὩὪὧὠὥὦὪ.ὨὥὫὥὢὣὦὦὫὣὮ.RewardReceiptTime);
            DateTime end = start.AddMinutes(ὥὯὪὯὯὢὠὦὪὮὠ.ὩὪὩὯὦὢὡὣὩὦὮ.MaxRewardTime);
            DateTime now = ὭὩὪὮὧὢὡὫὯὩὬ.ὢὥὤὤὣὥὭὫὬὫὣ.Now();
            TimeSpan elapsed = (now < end ? now : end) - start;
            bool canSettle = (double)ὥὯὪὯὯὢὠὦὪὮὠ.ὩὪὩὯὦὢὡὣὩὦὮ.MinRewardTime <= elapsed.TotalMinutes;
            bool hasNote = ὡὣὫὯὩὪὧὠὥὦὪ.ὣὥὧὯὬὪὭὡὦὩὨ();
            if (canSettle || hasNote)
                RemainAdd(items, "settle", "餐馆营业额", canSettle && hasNote ? "营业额与常客笔记都可领" : canSettle ? "营业额可领" : "常客笔记可领");
        }

        // 格鲁菲餐厅常客（DailySettlementUI.cs:997-999，ὨὨὬὣὮὨὦὠὩὪὦ.cs:66-146）
        List<ὮὡὫὤὬὫὡὮὨὪὦ.ὥὭὧὬὩὧὨὯὠὧὦ> custRewards;
        if (RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ.Customer) && ὨὨὬὣὮὨὦὠὩὪὦ.ὭὫὮὤὥὮὩὧὡὡὣ(out custRewards))
            RemainAdd(items, "settle", "格鲁菲餐厅常客", "还有 " + custRewards.Count + " 项奖励可领");

        // 渔笼收获（FishingTrapSettlementButton.cs:15-49，GameScheduleManager.cs:2403-2408）
        if (RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ.Fishing)
            && ὬὥὥὫὢὣὮὢὡὨὭ.ὣὨὨὮὦὥὪὥὮὢὯ(Define_ContentOpenType.ContentUnlockFishingTrap, 1)
            && ὣὭὪὬὨὩὬὬὨὬὤ.ὣὬὪὬὫὭὯὣὭὭὮ > 0
            && ὣὭὪὬὨὩὬὬὨὬὤ.ὢὤὥὠὭὩὮὥὭὠὭ != null)
        {
            int freq = ὮὬὮὪὣὯὩὫὨὯὢ.ὧὩὯὠὬὩὩὭὡὡὨ(ὣὭὪὬὨὩὬὬὨὬὤ.ὢὤὥὠὭὩὮὥὭὠὭ.BoatLevel);
            DateTime start = ὭὩὪὮὧὢὡὫὯὩὬ.ὢὥὤὤὣὥὭὫὬὫὣ.UnixTimeStampToDateTime(ὣὭὪὬὨὩὬὬὨὬὤ.ὣὬὪὬὫὭὯὣὭὭὮ);
            DateTime end = start.AddSeconds(ὮὬὮὪὣὯὩὫὨὯὢ.ὤὨὩὠὨὧὯὠὣὪὠ.FishTrapMaxTime);
            DateTime now = ὭὩὪὮὧὢὡὫὯὩὬ.ὢὥὤὤὣὥὭὫὬὫὣ.Now();
            TimeSpan elapsed = (now < end ? now : end) - start;
            if (freq > 0 && freq < int.MaxValue && (double)freq <= elapsed.TotalSeconds)
                RemainAdd(items, "settle", "渔笼收获", "渔笼有捕获物可收");
        }

        // 助手工作情况（DailySettlementUI.cs:1001-1003，ὨὨὬὣὮὨὦὠὩὪὦ.cs:133-146）
        if (RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ.LifeHelper) && ὨὨὬὣὮὨὦὠὩὪὦ.ὥὪὥὮὣὬὡὠὠὪὩ())
            RemainAdd(items, "settle", "助手工作情况", "生活助手工作结果可领");

        // 服装招募 & 装备招募（每日免费次数，DailySettlementUI.cs:1005-1013, 1298-1419）
        var allScheds = new List<ὭὣὨὠὮὦὭὮὢὥὠ>();
        ὨὣὬὡὬὣὤὢὯὥὯ.ὠὡὠὮὬὨὧὠὢὫὩ(ref allScheds);
        if (allScheds.Count == 0)
        {
            DailyLog("今天还剩：抽卡日程列表为空，跳过服装招募与装备招募");
        }
        else
        {
            var costumeScheds = new List<ὭὣὨὠὮὦὭὮὢὥὠ>();
            var equipScheds = new List<ὭὣὨὠὮὦὭὮὢὥὠ>();
            foreach (var sched in allScheds)
            {
                int gid = sched.ὫὠὯὠὮὠὪὥὯὧὮ();
                if (!ὨὣὬὡὬὣὤὢὯὥὯ.ὤὢὨὡὬὬὠὦὮὧὦ(gid)) continue;
                GachaGroupTable grp = ὫὣὡὢὬὧὣὥὯὠὠ.ὮὠὣὬὫὢὪὨὯὧὬ(gid);
                if (grp == null) continue;
                if (grp.GachaType == (int)Define_GachaType.GtCostume) costumeScheds.Add(sched);
                else if (grp.GachaType == (int)Define_GachaType.GtEquip) equipScheds.Add(sched);
            }

            RemainCheckGacha(items, ὪὦὥὫὠὬὭὩὠὢὨ.Costume, Define_GachaType.GtCostume, "服装招募", costumeScheds);
            RemainCheckGacha(items, ὪὦὥὫὠὬὭὩὠὢὨ.Equipment, Define_GachaType.GtEquip, "装备招募", equipScheds);
        }

        // 派遣·恶魔城·末日之书·雕像（DailySettlementUI.cs:1015-1017）
        if (RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ.Content))
        {
            var ableParts = new List<string>();
            if (ὨὨὬὣὮὨὦὠὩὪὦ.ὦὯὢὢὠὣὮὦὥὥὮ() == ὨὨὬὣὮὨὦὠὩὪὦ.ὢὯὢὦὤὬὨὠὣὬὧ.Able) ableParts.Add("派遣");
            if (ὨὨὬὣὮὨὦὠὩὪὦ.ὩὪὩὡὬὡὣὥὭὤὭ() == ὨὨὬὣὮὨὦὠὩὪὦ.ὢὯὢὦὤὬὨὠὣὬὧ.Able) ableParts.Add("恶魔城");
            if (ὨὨὬὣὮὨὦὠὩὪὦ.ὨὬὨὮὮὥὩὪὢὬὬ() == ὨὨὬὣὮὨὦὠὩὪὦ.ὢὯὢὦὤὬὨὠὣὬὧ.Able) ableParts.Add("末日之书");
            if (ὨὨὬὣὮὨὦὠὩὪὦ.ὢὪὣὤὮὩὧὯὫὠὩ() == ὨὨὬὣὮὨὦὠὩὪὦ.ὢὯὢὦὤὬὨὠὣὬὧ.Able) ableParts.Add("雕像");
            if (ableParts.Count > 0)
                RemainAdd(items, "settle", "派遣·恶魔城·末日之书·雕像", "可领：" + string.Join("、", ableParts.ToArray()));
        }

        // 每日结算中的「每日·每周任务」红点（DailySettlementUI.cs:1018-1020）
        if (RemainIsRoutineUnlocked(ὪὦὥὫὠὬὭὩὠὢὨ.Mission)
            && ὨὨὬὣὮὨὦὠὩὪὦ.ὥὥὧὠὡὠὤὢὠὨὩ() == ὨὨὬὣὮὨὦὠὩὪὦ.ὢὯὢὦὤὬὨὠὣὬὧ.Able)
        {
            RemainAdd(items, "settle", "每日·每周任务", "有已完成未领取的任务或进度奖励");
        }
    }

    static void RemainCheckGacha(List<JObject> items, ὪὦὥὫὠὬὭὩὠὢὨ rowType, Define_GachaType gachaType, string name, List<ὭὣὨὠὮὦὭὮὢὥὠ> scheds)
    {
        if (!RemainIsRoutineUnlocked(rowType) || !ὨὣὬὡὬὣὤὢὯὥὯ.ὪὧὫὪὭὣὬὣὧὥὢ) return;
        List<ὮὡὫὤὬὫὡὮὨὪὦ.ὥὭὧὬὩὧὨὯὠὧὦ> gachaRewards;
        if (!ὨὨὬὣὮὨὦὠὩὪὦ.ὮὦὣὩὢὤὪὩὢὣὣ(gachaType, scheds, out gachaRewards)) return;

        // 参照 DailySettlementUI.ὨὫὠὭὥὫὯὦὧὫὠ（DailySettlementUI.cs:1387-1410）统计剩余免费次数
        int freeCount = 0;
        foreach (var sched in scheds)
        {
            int gid = sched.ὫὠὯὠὮὠὪὥὯὧὮ();
            if (!ὨὣὬὡὬὣὤὢὯὥὯ.ὣὠὣὣὪὠὥὦὪὪὯ(gid)) continue;
            GachaGroupTable grp = ὫὣὡὢὬὧὣὥὯὠὠ.ὮὠὣὬὫὢὪὨὯὧὬ(gid);
            if (grp == null || grp.OneTimeGachaId <= 0) continue;
            GachaTable gt = ὫὣὡὢὬὧὣὥὯὠὠ.ὭὦὣὣὢὤὯὥὢὪὭ(grp.OneTimeGachaId);
            GachaScheduleDBInfo db = ὨὣὬὡὬὣὤὢὯὥὯ.ὩὠὪὩὯὭὩὤὮὭὮ(grp.Id);
            if (gt == null || db == null) continue;
            int used = ὨὣὬὡὬὣὤὢὯὥὯ.ὠὬὮὦὮὤὢὡὥὩὤ(grp.Id, true, Define_GachaBuyType.GbFree);
            int cap = db.IsGachaFreeCountBonus ? (gt.FreeCountDay + ὯὦὥὭὠὣὠὩὯὭὧ.ὪὤὠὭὦὪὮὢὭὯὠ) : gt.FreeCountDay;
            int rem = cap - used;
            if (rem > 0) freeCount += rem;
        }
        string detail = freeCount > 0 ? "还有 " + freeCount + " 次免费招募" : "有免费招募可用";
        RemainAdd(items, "settle", name, detail);
    }

    // 复制自 DailySettlementUI.ὬὪὨὮὩὩὬὭὣὡὩ（DailySettlementUI.cs:2007-2022）：判断内容捷径所属卡包或内容是否锁住。
    static bool RemainIsShortcutPackLocked(ὭὮὡὨὭὡὯὭὨὫὯ contentType, int packId)
    {
        switch (contentType)
        {
            case ὭὮὡὨὭὡὯὭὨὫὯ.Pvp:
            case ὭὮὡὨὭὡὯὭὨὫὯ.Colosseum:
            case ὭὮὡὨὭὡὯὭὨὫὯ.RogueLike:
                return !ὣὡὡὪὤὪὪὦὮὭὪ.ὠὧὣὭὤὤὪὣὫὨὬ(packId);
            case ὭὮὡὨὭὡὯὭὨὫὯ.GuildRaid:
                return !ὨὨὬὣὮὨὦὠὩὪὦ.ὨὭὤὤὣὤὨὥὤὬὭ(contentType);
            default:
                return false;
        }
    }

    // 复制自 DailySettlementUI.ὦὪὭὥὨὯὤὥὮὦὯ（DailySettlementUI.cs:2283-2292）：赛季状态排序权重。
    static int RemainScheduleSortWeight(Define_ScheduleStateType state)
    {
        switch (state)
        {
            case Define_ScheduleStateType.ScheduleSeason: return 0;
            case Define_ScheduleStateType.ScheduleCalculate: return 1;
            case Define_ScheduleStateType.ScheduleOffSeason: return 2;
            default: return 3;
        }
    }

    sealed class RemainShortcutEntry
    {
        public DailyChallengeTable Table;
        public ὭὮὡὨὭὡὯὭὨὫὯ ContentType;
        public bool Unlocked;
        public bool PackLocked;
        public Define_ScheduleStateType State;
    }

    void RemainCollectContent(List<JObject> items, HashSet<ὪὧὥὭὪὪὠὥὡὯὪ> coveredCurrencies)
    {
        List<DailyChallengeTable> rows = ὣὡὡὪὤὪὪὦὮὭὪ.ὫὣὪὫὣὭὩὬὣὨὧ();
        if (rows == null || rows.Count == 0) return;

        // 按 DailySettlementUI.ὧὭὬὭὧὤὭὫὠὩὫ（DailySettlementUI.cs:1907-1938）构建并排序列表
        var entries = new List<RemainShortcutEntry>();
        foreach (var row in rows)
        {
            if (row == null) continue;
            var contentType = (ὭὮὡὨὭὡὯὭὨὫὯ)row.ContentType;
            bool unlocked = row.ContentOpenTicketId == 0 || ὬὥὥὫὢὣὮὢὡὨὭ.ὪὪὡὦὥὯὡὢὫὡὢ(row.ContentOpenTicketId) != null;
            entries.Add(new RemainShortcutEntry
            {
                Table = row,
                ContentType = contentType,
                Unlocked = unlocked,
                PackLocked = RemainIsShortcutPackLocked(contentType, row.PackId),
                State = ὨὨὬὣὮὨὦὠὩὪὦ.ὧὮὡὥὮὪὦὦὣὠὥ(contentType)
            });
        }

        entries.Sort(delegate(RemainShortcutEntry x, RemainShortcutEntry y)
        {
            int c = y.Unlocked.CompareTo(x.Unlocked);
            if (c != 0) return c;
            c = x.PackLocked.CompareTo(y.PackLocked);
            if (c != 0) return c;
            c = RemainScheduleSortWeight(x.State).CompareTo(RemainScheduleSortWeight(y.State));
            return c != 0 ? c : x.Table.Id.CompareTo(y.Table.Id);
        });

        foreach (var e in entries)
        {
            if (!e.Unlocked) continue;
            if (e.ContentType != ὭὮὡὨὭὡὯὭὨὫὯ.TarosBingo && e.PackLocked) continue;

            string title = ὦὠὢὥὥὣὪὫὡὡὮ.ὥὣὢὫὠὫὭὬὩὥὭ(e.Table.ContentTitleLocalTextId);
            if (string.IsNullOrEmpty(title)) title = e.ContentType.ToString();

            switch (e.ContentType)
            {
                case ὭὮὡὨὭὡὯὭὨὫὯ.Pvp:
                    if (e.State == Define_ScheduleStateType.ScheduleSeason)
                    {
                        long free = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.FreePVPTicket, false);
                        if (free > 0)
                        {
                            RemainAdd(items, "content", title, "免费票 " + free);
                            coveredCurrencies.Add(ὪὧὥὭὪὪὠὥὡὯὪ.FreePVPTicket);
                        }
                    }
                    break;

                case ὭὮὡὨὭὡὯὭὨὫὯ.Colosseum:
                    if (e.State == Define_ScheduleStateType.ScheduleSeason)
                    {
                        long free = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.ColosseumTicketFree, false);
                        if (free > 0)
                        {
                            RemainAdd(items, "content", title, "免费票 " + free);
                            coveredCurrencies.Add(ὪὧὥὭὪὪὠὥὡὯὪ.ColosseumTicketFree);
                        }
                    }
                    break;

                case ὭὮὡὨὭὡὯὭὨὫὯ.RogueLike:
                    if (e.State == Define_ScheduleStateType.ScheduleSeason)
                    {
                        long free = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.RoguelikeTicketFree, false);
                        int cost = ὪὦὢὭὦὤὥὣὪὧὬ.ὩὪὩὯὦὢὡὣὩὦὮ.RoguelikeApCount > 0 ? ὪὦὢὭὦὤὥὣὪὧὬ.ὩὪὩὯὦὢὡὣὩὦὮ.RoguelikeApCount : 1;
                        if (free >= cost)
                            RemainAdd(items, "content", title, "免费票 " + free);
                    }
                    break;

                case ὭὮὡὨὭὡὯὭὨὫὯ.TarosBingo:
                    {
                        EventScheduleDBInfo sched = ὦὥὢὣὣὭὦὮὪὦὢ.ὩὨὫὨὧὫὣὨὡὨὫ();
                        TacticsBingoDailyChallengeInfo bingo = ὯὧὢὯὭὨὤὦὪὫὯ.ὤὪὤὣὬὩὮὠὮὮὦ;
                        if (sched != null && sched.IsActive && bingo != null)
                        {
                            List<TacticsBingoTable> stages = ὦὥὢὣὣὭὦὮὪὦὢ.ὦὪὯὩὦὧὥὥὭὡὢ(bingo.GroupId);
                            if (stages != null && bingo.ClearStage.Count < stages.Count)
                            {
                                int easy = 0;
                                int normal = 0;
                                int hard = 0;
                                foreach (var st in stages)
                                {
                                    if (st == null || bingo.ClearStage.Contains(st.Id)) continue;
                                    if (st.Difficulty == 0) easy++;
                                    else if (st.Difficulty == 1) normal++;
                                    else hard++;
                                }
                                var diffParts = new List<string>();
                                if (easy > 0) diffParts.Add("简单 x" + easy);
                                if (normal > 0) diffParts.Add("普通 x" + normal);
                                if (hard > 0) diffParts.Add("困难 x" + hard);
                                if (diffParts.Count > 0)
                                    RemainAdd(items, "content", title, "剩 " + string.Join(" / ", diffParts.ToArray()));
                            }
                        }
                    }
                    break;

                case ὭὮὡὨὭὡὯὭὨὫὯ.InventoryBattle:
                    if (e.State == Define_ScheduleStateType.ScheduleSeason)
                    {
                        IbDailyChallengeInfo ib = ὯὧὢὯὭὨὤὦὪὫὯ.ὭὣὭὮὢὡὨὩὣὣὧ;
                        if (ib != null && ib.SeasonDungeonId != null && ib.SeasonDungeonId.Count > 0)
                        {
                            int uncleared = 0;
                            foreach (int did in ib.SeasonDungeonId)
                            {
                                if (ib.ClearedDungeonId == null || !ib.ClearedDungeonId.Contains(did))
                                    uncleared++;
                            }
                            if (uncleared > 0)
                            {
                                bool inProgress = ib.DungeonId != 0 && (ib.ClearedDungeonId == null || !ib.ClearedDungeonId.Contains(ib.DungeonId));
                                RemainAdd(items, "content", title, "剩 " + uncleared + " 关" + (inProgress ? "（进行中）" : ""));
                            }
                        }
                    }
                    break;

                case ὭὮὡὨὭὡὯὭὨὫὯ.MonsterHunt:
                case ὭὮὡὨὭὡὯὭὨὫὯ.GuildRaid:
                    // DailyShortcutLoopScrollItem 仅展示魔兽/公会会战的当前分数、排名与通关等级，
                    // DailyChallengeInfoResponse 中没有「今日是否已打 / 还剩几次」字段，因此这里不伪造剩余次数。
                    break;
            }
        }
    }

    static void RemainCollectMission(List<JObject> items)
    {
        // DailySettlementMissionItem.cs:160-168, ὨὨὬὣὮὨὦὠὩὪὦ.cs:277-319
        var info = ὨὨὬὣὮὨὦὠὩὪὦ.ὧὦὭὬὨὤὧὦὢὣὭ();
        if (info.ὯὡὤὬὭὠὥὨὤὦὠ.ὬὫὫὨὧὫὬὭὢὭὪ > 0
            && info.ὯὡὤὬὭὠὥὨὤὦὠ.ὥὫὮὦὤὮὯὡὤὡὡ < info.ὯὡὤὬὭὠὥὨὤὦὠ.ὬὫὫὨὧὫὬὭὢὭὪ)
        {
            RemainAdd(items, "mission", "每日任务", "完成 " + info.ὯὡὤὬὭὠὥὨὤὦὠ.ὥὫὮὦὤὮὯὡὤὡὡ + " / " + info.ὯὡὤὬὭὠὥὨὤὦὠ.ὬὫὫὨὧὫὬὭὢὭὪ);
        }

        if (info.ὡὦὡὫὫὭὣὡὧὣὭ.ὬὫὫὨὧὫὬὭὢὭὪ > 0
            && info.ὡὦὡὫὫὭὣὡὧὣὭ.ὥὫὮὦὤὮὯὡὤὡὡ < info.ὡὦὡὫὫὭὣὡὧὣὭ.ὬὫὫὨὧὫὬὭὢὭὪ)
        {
            RemainAdd(items, "mission", "每周任务", "完成 " + info.ὡὦὡὫὫὭὣὡὧὣὭ.ὥὫὮὦὤὮὯὡὤὡὡ + " / " + info.ὡὦὡὫὫὭὣὡὧὣὭ.ὬὫὫὨὧὫὬὭὢὭὪ);
        }
    }

    static void RemainCollectTickets(List<JObject> items, HashSet<ὪὧὥὭὪὪὠὥὡὯὪ> coveredCurrencies)
    {
        var specs = new KeyValuePair<ὪὧὥὭὪὪὠὥὡὯὪ, string>[]
        {
            new KeyValuePair<ὪὧὥὭὪὪὠὥὡὯὪ, string>(ὪὧὥὭὪὪὠὥὡὯὪ.FreePVPTicket, "镜中之战免费票"),
            new KeyValuePair<ὪὧὥὭὪὪὠὥὡὯὪ, string>(ὪὧὥὭὪὪὠὥὡὯὪ.ColosseumTicketFree, "黄金竞技场免费票"),
            new KeyValuePair<ὪὧὥὭὪὪὠὥὡὯὪ, string>(ὪὧὥὭὪὪὠὥὡὯὪ.FreeHuntingAP, "米饭"),
            new KeyValuePair<ὪὧὥὭὪὪὠὥὡὯὪ, string>(ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP, "火把"),
            new KeyValuePair<ὪὧὥὭὪὪὠὥὡὯὪ, string>(ὪὧὥὭὪὪὠὥὡὯὪ.FreeEventAP, "活动 AP")
        };

        foreach (var spec in specs)
        {
            if (coveredCurrencies.Contains(spec.Key)) continue;
            long val = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(spec.Key, false);
            if (val > 0)
                RemainAdd(items, "ticket", spec.Value, val.ToString());
        }
    }
}
