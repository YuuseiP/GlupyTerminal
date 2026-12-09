using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Proto.Net;
using Proto.Design.common;
using UnityEngine;

// 一键日常里的装备两项（助手 0.5.2，用户 12-03 定）：通行证每天要「精炼装备」「分解装备」，所以放进日常。
// 1. 每日精炼 dailyrefine：有用清单里还没精炼到目标的（目标 ≤ 18，专武优先）精炼到目标；都到位了就挑一件专武
//    连续精炼「目标 24、次数 1」只点 1 次凑通行证次数（精炼不会掉分）。规则见 PickDailyRefine。同一天做过就跳过。
// 2. 每日分解 dailymelt：把 gear-ops.json 的分解清单（规划器判定没用的，已排除保护名单）先强化到分解档位再分解，
//    与 F10「养成」页「确认分解」完全同一套核对（游戏锁、穿戴中、本地锁、保护名单、末日之书穿戴、配装计划）。
//    没读到末日之书数据时先发一次游戏进入末日之书区域时的载入请求，还是没有就不分解。
//    0.6.9：背包里有清单还没判过的新装备（刚才每日免费招募抽到的）时，先催采集器出快照、等终端重新同步清单（最多 90 秒）再分，见 WaitMeltSync。
//    这一项由玩家按「一键清日常」/ F7 发起，视为玩家确认（用户 12-03 要求把分解放进日常）。
// 两项都借用 GearOps.cs 的执行状态机（PumpOps 每帧推进），这里只负责挑件、发起、等它做完；不做整份回读（见 OpsFinish）。
public sealed partial class GearAssistant
{
    const int DailyRefineScore = 18;   // 用户定：精炼目标上限 18 分（只点 1 次凑次数时用目标 24，见 PickDailyRefine）
    bool dailyGearBusy;                // 一键日常发起的装备处理在跑：DailyBlock 不把它当成「别的一键操作」

    static bool SameDay(string iso)
    {
        DateTime at;
        return !string.IsNullOrEmpty(iso) && DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.RoundtripKind, out at) && at.ToLocalTime().Date == DateTime.Now.Date;
    }

    // 专武 = 角色专属武器（装备表 PrivateUniqueCharId > 0 且部位是武器 SlotType 0），与 bd2-gearai.js isExclusive 同一判断
    static bool IsExclusiveWeapon(EquipmentTable table) { return table != null && table.PrivateUniqueCharId > 0 && table.SlotType == 0; }

    // 挑今天精炼哪一件；null = 没有合适的（why 写原因）。用户定（12-03）：
    // ① 养成页「有用」清单里还没精炼到目标的（目标 ≤ 18），专武优先、已满级优先，精炼到目标；
    // ② 都到位了：挑任意一件专武（已满级、分数 < 24，分低的先挑）连续精炼「目标 24、次数 1」= 只点 1 次凑通行证次数。
    //    精炼不会掉分（用户确认），所以对 18 分以上的也安全；目标必须高于当前分（等于当前分时服务器回
    //    RPE_REQUEST_MISSING_PARAM 并断线，12-03 19:19），所以已满 24 分的不挑；
    // ③ 没有专武可点：同样点 1 次，挑别的满级装备（不在分解清单 / 保留不投入里，分数 < 24）。
    OpsWork PickDailyRefine(out string why)
    {
        why = "";
        var gear = new Dictionary<long, EquipDBInfo>();
        foreach (var entry in AllGear()) gear[entry.InvenIndex] = entry;
        OpsWork best = null;
        int bestRank = int.MaxValue;
        foreach (var token in OpsList("useful"))
        {
            EquipDBInfo item;
            if (!gear.TryGetValue(Inst(token["inst"]), out item)) continue;
            var table = TableOf(item);
            if (table == null || table.IsMonsterHunt != 0) continue;
            int refineTo = Math.Min((int?)token["refineTo"] ?? 0, DailyRefineScore); // 设置里的精炼上限调高了也只到 18
            if (refineTo <= 0 || RefineScore(item) >= refineTo) continue;
            int max = table.MaxLevel > 0 ? table.MaxLevel : 9;
            int rank = (IsExclusiveWeapon(table) ? 0 : 2) + (item.BaseInfo.Level >= max ? 0 : 1);
            if (rank >= bestRank) continue;
            bestRank = rank;
            best = new OpsWork
            {
                Inst = item.InvenIndex, Name = NameOf(item),
                UpgradeTo = Math.Min((int?)token["upgradeTo"] ?? max, max), RefineTo = refineTo,
                RefineClicks = (int?)token["refineClicks"] ?? 0,
            };
        }
        if (best != null) return best;
        var skip = new HashSet<long>(PlanWorks(2).Select(w => w.Inst));
        foreach (var token in OpsList("hold")) { long id = Inst(token["inst"]); if (id > 0) skip.Add(id); }
        EquipDBInfo pick = null;
        int pickRank = int.MaxValue;
        foreach (var item in gear.Values.OrderBy(g => g.InvenIndex))
        {
            var table = TableOf(item);
            if (table == null || table.IsMonsterHunt != 0) continue;
            if (item.BaseInfo.Level < (table.MaxLevel > 0 ? table.MaxLevel : 9)) continue;
            int score = RefineScore(item);
            if (score >= 24) continue;
            bool exclusive = IsExclusiveWeapon(table);
            if (!exclusive && skip.Contains(item.InvenIndex)) continue;
            int rank = (exclusive ? 0 : 100) + score;
            if (rank < pickRank) { pick = item; pickRank = rank; }
        }
        if (pick == null) { why = "没有可精炼的：有用清单都到位，也没有分数低于 24 的满级装备"; return null; }
        return new OpsWork { Inst = pick.InvenIndex, Name = NameOf(pick), UpgradeTo = 0, RefineTo = 24, RefineClicks = 0, MaxClicks = 1 };
    }

    IEnumerator DailyRefine(DailyTask t)
    {
        if (SameDay(t.LastAt)) { t.State = "already"; t.Result = "已做过，自动跳过：今天已精炼过（" + t.LastResult + "）"; yield break; }
        if (opsPlan == null) { t.Result = "还没有一键升级计划：先在终端「养成」页点「同步给 F10 助手」"; yield break; }
        if (opsHook != "") { t.State = "fail"; t.Result = opsHook; yield break; }
        string why;
        var work = PickDailyRefine(out why);
        if (work == null) { t.Result = why; yield break; }
        int before = 0;
        var item0 = FindEquip(work.Inst);
        if (item0 != null) before = RefineScore(item0);
        var table0 = item0 == null ? null : TableOf(item0);
        string kind = IsExclusiveWeapon(table0) ? "专武" : "装备";
        DailyLog(t.Name + "：挑了" + kind + "「" + work.Name + "」" + (work.MaxClicks > 0
            ? "（" + before + " 分，连续精炼 目标 24、次数 1 = 只点 1 次）"
            : "（" + before + " 分 → 目标 " + work.RefineTo + " 分）"));
        yield return DailyGearRun(t, 1, new List<OpsWork> { work }, "一键日常「每日精炼」");
        var item = FindEquip(work.Inst);
        int after = item == null ? -1 : RefineScore(item);
        if (opsRefined > 0)
        {
            t.Done = 1;
            t.Result = work.MaxClicks > 0
                ? kind + "「" + work.Name + "」精炼 1 次：" + before + " → " + after + " 分"
                : kind + "「" + work.Name + "」精炼 " + before + " → " + after + " 分（目标 " + work.RefineTo + "）";
        }
        else if (t.State == "run")
        {
            t.State = "fail";
            t.Result = "「" + work.Name + "」没精炼成：" + dailyGearFinish;
        }
    }

    // 每日分解等终端按新快照重新同步分解清单最多几秒：采集器约 10 秒出快照 + 终端 3 秒一轮询、重算几秒，正常半分钟内
    const float MeltSyncWait = 90f;

    // 背包里分解计划还没判过的装备：计划对它那份快照里的每件装备都有归属（protect / useful / hold / dismantle，bd2-gearops.js toJson），
    // 没提到的就是计划之后才到的（刚才每日免费招募抽到的、锻造 / 邮件新到的）。游戏锁、穿戴中、本地锁的反正不会分，不算
    List<EquipDBInfo> UnplannedGear()
    {
        var known = new HashSet<long>();
        foreach (var token in OpsList("protect")) known.Add(Inst(token));
        foreach (var key in new[] { "useful", "hold", "dismantle" })
            foreach (var token in OpsList(key)) known.Add(Inst(token["inst"]));
        return AllGear().Where(item => !known.Contains(item.InvenIndex) && item.LockFlag <= 0 && item.KeepFlag != 1 && item.UseChar <= 0
            && !lockedGear.ContainsKey(item.InvenIndex)).ToList();
    }

    static string GearNames(List<EquipDBInfo> list)
    {
        return string.Join("、", list.Take(6).Select(item => NameOf(item)).ToArray()) + (list.Count > 6 ? " 等" : "");
    }

    // 助手 0.6.9（12-06 实机：免费招募抽到 9 件，3 秒后「每日分解」读到的还是抽卡前同步的清单，一件没分）：
    // 有清单没判过的新装备就催采集器马上出快照，等终端按新快照自动重新同步（ui/app.js autoSyncGearOps），最多 MeltSyncWait 秒。
    // 没等到不分这几件（分解不可逆，有没有用只由终端规划器判定），note[0] 写进结果
    IEnumerator WaitMeltSync(DailyTask t, string[] note)
    {
        var fresh = UnplannedGear();
        if (fresh.Count == 0) yield break;
        DailyLog(t.Name + "：背包里有 " + fresh.Count + " 件装备分解清单还没判过（" + GearNames(fresh) + "，多半是刚才免费招募抽到的）：让采集器马上出快照，等终端重新同步清单，最多 " + (int)MeltSyncWait + " 秒");
        float start = Time.realtimeSinceStartup, nextAsk = 0f;
        while (true)
        {
            float waited = Time.realtimeSinceStartup - start;
            if (waited >= nextAsk) { AccountSnapshot.RefreshAsked = true; nextAsk = waited + 10f; }
            PollOps();
            fresh = UnplannedGear();
            if (fresh.Count == 0) { t.Live = ""; DailyLog(t.Name + "：终端已按新快照重新同步分解清单（等了 " + (int)waited + " 秒）"); yield break; }
            if (dailyStopAsked || waited >= MeltSyncWait) break;
            t.Live = "等终端按新快照重新同步分解清单：已等 " + (int)waited + " 秒（最多 " + (int)MeltSyncWait + " 秒）";
            yield return new WaitForSecondsRealtime(1f);
        }
        t.Live = "";
        note[0] = "新到的 " + fresh.Count + " 件（" + GearNames(fresh) + "）" + (dailyStopAsked ? "没等到终端重新同步就停了" : "等了 " + (int)MeltSyncWait + " 秒终端没重新同步清单（终端没开，或开着的终端窗口要按 F5 刷新）") + "，这次没分：终端开着时再「执行」这一项";
        DailyLog(t.Name + "：" + note[0]);
    }

    IEnumerator DailyMelt(DailyTask t)
    {
        if (opsPlan == null) { t.Result = "还没有一键升级计划：先在终端「养成」页点「同步给 F10 助手」"; yield break; }
        if (opsHook != "") { t.State = "fail"; t.Result = opsHook; yield break; }
        var note = new[] { "" };
        yield return WaitMeltSync(t, note);
        string tail = note[0] == "" ? "" : "；" + note[0];
        if (dailyStopAsked) { t.Result = "已停止" + tail; yield break; }
        var works = PlanWorks(2);
        if (works.Count == 0) { t.Result = "分解清单是空的（规划器判定背包里没有可分解的）" + tail; yield break; }
        var have = GearByIndex();
        works = works.Where(w => have.ContainsKey(w.Inst)).ToList();
        if (works.Count == 0) { t.Result = "分解清单里的装备都已不在背包（上次已分解）：终端开着时，账号快照一更新就自动重新同步（约 1 分钟），之后再跑一次这一项" + tail; yield break; }
        if (DoomWorn() == null)
        {
            // 末日之书穿着哪些装备要先知道，免得分掉：发一次游戏进入末日之书区域时的载入请求（TotalWarDeckInfoRequest）
            var type = AccountSnapshot.Client.GetType(DoomMgr, true);
            var reload = type.GetMethods(Any).Single(m => m.Name == DoomReload && m.GetParameters().Length == 2);
            Action noop = () => { };
            yield return DailySend(t, "载入末日之书装备", () => reload.Invoke(null, new object[] { noop, false }), true);
            yield return new WaitForSecondsRealtime(0.5f);
            if (DoomWorn() == null) { t.State = "fail"; t.Result = NoDoomText; yield break; }
        }
        DailyLog(t.Name + "：分解清单 " + works.Count + " 件（先强化到分解档位）");
        yield return DailyGearRun(t, 2, works, "一键日常「每日分解」");
        if (opsBroken > 0) { t.Done = opsBroken; t.Result = "分解 " + opsBroken + " 件" + (opsSkipped > 0 ? "、跳过 " + opsSkipped + " 件" : "") + "；" + opsStatus + tail; }
        else if (t.State == "run") t.Result = "一件都没分解：" + dailyGearFinish + tail;
    }

    // 借 GearOps 的状态机执行，等它做完（最多 10 分钟）
    IEnumerator DailyGearRun(DailyTask t, int mode, List<OpsWork> works, string who)
    {
        if (opsMode != 0) { t.State = "fail"; t.Result = "一键升级 / 精炼 / 分解正在执行，这项没做"; yield break; }
        dailyGearBusy = true;
        StartOpsWith(mode, works, who);
        float start = Time.realtimeSinceStartup;
        while (opsMode != 0)
        {
            if (dailyStopAsked) OpsFinish("一键日常被停止，装备处理已停");
            else if (Time.realtimeSinceStartup - start > 600f) OpsFinish("一键日常里的装备处理 10 分钟没做完，已停止");
            else yield return null;
        }
        dailyGearFinish = opsStatus;   // 日常发起的不回读（GearOps.OpsFinish），结果以各请求的服务器回应为准
        dailyGearBusy = false;
        if (dailyGearFinish.StartsWith("服务器拒绝") || dailyGearFinish.StartsWith("出错")) { t.State = "fail"; t.Result = dailyGearFinish; dailyRejects++; }
    }
    string dailyGearFinish = "";
}
