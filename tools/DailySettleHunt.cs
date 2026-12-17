using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Proto.Design.common;
using Proto.Net;

// 一键日常「狩猎」：与游戏每日结算界面狩猎四行（狩猎场 / 哥布林遗迹 / 史莱姆王国 / 圣石洞穴）对齐，
// 按「加成优先」规则耗尽当日免费米饭（FreeHuntingAP）与免费火把（FreeTorchLightAP）。
public sealed partial class GearAssistant
{
    sealed class HuntRowPlan
    {
        public ὪὦὥὫὠὬὭὩὠὢὨ RowType;
        public string RowName;
        public bool Visible;
        public HuntDispatchTable Table;
        public SkyWayFieldTable Sky;
        public ὪὧὥὭὪὪὠὥὡὯὪ Currency;
        public string CurrencyName;
        public int ApPerTime;
        public ὠὠὩὣὪὪὫὦὫὯὧ Status;
        public bool Able;
        public bool Bonus;          // 有加成 = 今日加成 或 难度加成，二者有一个就算（用户 12-03 定：谁有加成给谁刷，都有就平分）
        public bool DayBonus;       // 今日加成角标（按星期轮换，DailySettlementHuntItem 的「Image - Bonus」）
        public int LevelBonus;      // 难度加成：1 = 困难（LevelBonus1），2 = 极难（LevelBonus2，界面「+100%」）
        public bool Eligible;
        public string LocationText;
        public string DiffText;
        public string StageLabel;
        public int AssignedCount;
    }

    static readonly ὪὦὥὫὠὬὭὩὠὢὨ[] HuntRowOrder = new ὪὦὥὫὠὬὭὩὠὢὨ[]
    {
        ὪὦὥὫὠὬὭὩὠὢὨ.HuntGround,
        ὪὦὥὫὠὬὭὩὠὢὨ.Goblin,
        ὪὦὥὫὠὬὭὩὠὢὨ.Slime,
        ὪὦὥὫὠὬὭὩὠὢὨ.Element
    };

    static string HuntRowChineseName(ὪὦὥὫὠὬὭὩὠὢὨ rowType)
    {
        switch (rowType)
        {
        case ὪὦὥὫὠὬὭὩὠὢὨ.HuntGround:
            return "狩猎场";
        case ὪὦὥὫὠὬὭὩὠὢὨ.Goblin:
            return "哥布林遗迹";
        case ὪὦὥὫὠὬὭὩὠὢὨ.Slime:
            return "史莱姆王国";
        case ὪὦὥὫὠὬὭὩὠὢὨ.Element:
            return "圣石洞穴";
        default:
            return rowType.ToString();
        }
    }

    static bool IsHuntingGroundInfoLoaded()
    {
        try
        {
            // ὥὠὩὤὪὧὣὦὡὧὣ.ὠὧὢὦὡὧὪὬὡὮὫ 为私有静态标志（ὥὠὩὤὪὧὣὦὡὧὣ.cs:323, 636），表示狩猎场列表是否已拉取
            FieldInfo fi = typeof(ὥὠὩὤὪὧὣὦὡὧὣ).GetField(
                "ὠὧὢὦὡὧὪὬὡὮὫ",
                BindingFlags.NonPublic | BindingFlags.Static);
            if (fi == null) return false;
            object val = fi.GetValue(null);
            return val is bool && (bool)val;
        }
        catch
        {
            return false;
        }
    }

    static List<HuntRowPlan> BuildHuntRowPlans()
    {
        List<HuntRowPlan> plans = new List<HuntRowPlan>(HuntRowOrder.Length);
        for (int i = 0; i < HuntRowOrder.Length; i++)
        {
            ὪὦὥὫὠὬὭὩὠὢὨ rowType = HuntRowOrder[i];
            HuntRowPlan p = new HuntRowPlan();
            p.RowType = rowType;
            p.RowName = HuntRowChineseName(rowType);

            // 与 DailySettlementUI.ὮὮὦὠὪὨὮὪὩὦὫ（DailySettlementUI.cs:1182-1198）一致的显示/解锁判定
            DailyRoutineTable routine = ὣὡὡὪὤὪὪὦὮὭὪ.ὠὭὣὫὡὣὫὨὬὩὧ((int)rowType);
            p.Visible = routine != null
                && ὨὨὬὣὮὨὦὠὩὪὦ.ὤὡὪὨὥὬὭὫὬὮὣ(rowType)
                && (routine.ContentOpenTicketId == 0 || ὬὥὥὫὢὣὮὢὡὨὭ.ὪὪὡὦὥὯὡὢὫὡὢ(routine.ContentOpenTicketId) != null);

            // 默认地点：DailySettlementHuntItem.ὠὣὭὭὯὯὣὨὮὮὤ（DailySettlementHuntItem.cs:98）
            int packId;
            int difficulty;
            p.Table = ὣὡὡὪὤὪὪὦὮὭὪ.ὫὨὮὭὡὦὪὭὤὯὯ(rowType, out packId, out difficulty);
            // 两种加成标记都照 DailySettlementHuntItem：今日加成 _goBonus（:72）；难度加成 _goGetBouns1/2 = 难度 1 / 2（:126-127）
            p.DayBonus = ὣὡὡὪὤὪὪὦὮὭὪ.ὨὢὪὢὤὡὡὡὫὦὭ(rowType);
            p.LevelBonus = (difficulty == 1 || difficulty == 2) ? difficulty : 0;
            p.Bonus = p.DayBonus || p.LevelBonus > 0;

            if (p.Table != null)
            {
                p.ApPerTime = p.Table.ApPerTime;
                p.Currency = ὪὧὥὭὪὪὠὥὡὯὪ.FreeHuntingAP;
                if (p.Table.TypeGroupId >= 3)
                {
                    p.Sky = ὮὮὯὫὬὩὭὧὫὥὩ.ὨὠὨὫὤὥὧὥὭὦὮ(p.Table.TypeGroupId, p.Table.TypeId);
                    if (p.Sky != null && p.Sky.ApType == 2)
                    {
                        p.Currency = ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP;
                    }
                }
                p.CurrencyName = (p.Currency == ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP) ? "火把" : "米饭";

                p.Status = ὥὠὩὤὪὧὣὦὡὧὣ.ὤὧὪὫὦὯὪὪὣὤὠ(p.Table.GroupId, p.Table.Id);
                p.Able = (p.Status == ὠὠὩὣὪὪὫὦὫὯὧ.ABLE);

                // 地点与难度显示文本：DailySettlementHuntItem.cs:104-119
                string loc = ὦὠὢὥὥὣὪὫὡὡὮ.ὬὯὯὥὠὬὠὠὢὠὬ(p.Table.DispatchNameTextId);
                if (string.IsNullOrEmpty(loc))
                {
                    loc = "#" + p.Table.Id;
                }
                PackTable packTable = ὧὡὬὦὥὯὢὬὧὮὠ.ὧὢὠὡὩὯὥὤὣὭὭ(packId);
                if (packTable != null && ὧὡὬὦὥὯὢὬὧὮὠ.ὫὦὪὫὤὢὯὪὩὮὯ(packTable.PackType))
                {
                    loc = p.Table.PackId + "." + loc;
                }
                p.LocationText = loc;
                p.DiffText = ὮὮὯὫὬὩὭὧὫὥὩ.ὦὦὪὬὦὩὯὣὥὬὠ(difficulty) ?? "";
                p.StageLabel = string.IsNullOrEmpty(p.DiffText)
                    ? (p.RowName + "·" + p.LocationText)
                    : (p.RowName + "·" + p.LocationText + "·" + p.DiffText);

                p.Eligible = p.Visible && p.ApPerTime > 0 && p.Able;
            }
            else
            {
                p.Currency = ὪὧὥὭὪὪὠὥὡὯὪ.FreeHuntingAP;
                p.CurrencyName = "米饭";
                p.LocationText = "无默认地点";
                p.DiffText = "";
                p.StageLabel = p.RowName;
                p.Eligible = false;
            }

            plans.Add(p);
        }
        return plans;
    }

    static List<HuntRowPlan> SelectPriorityRows(List<HuntRowPlan> candidates, bool preferHuntGroundIfNoBonus)
    {
        List<HuntRowPlan> bonusRows = new List<HuntRowPlan>();
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Bonus) bonusRows.Add(candidates[i]);
        }
        if (bonusRows.Count > 0) return bonusRows;

        List<HuntRowPlan> fallback = new List<HuntRowPlan>();
        if (candidates.Count == 0) return fallback;

        if (preferHuntGroundIfNoBonus)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].RowType == ὪὦὥὫὠὬὭὩὠὢὨ.HuntGround)
                {
                    fallback.Add(candidates[i]);
                    return fallback;
                }
            }
        }
        fallback.Add(candidates[0]);
        return fallback;
    }

    static void AllocateCurrencyGroup(List<HuntRowPlan> priorityRows, long balance)
    {
        if (priorityRows == null || priorityRows.Count == 0 || balance <= 0) return;

        long remain = balance;
        while (true)
        {
            bool anyAllocated = false;
            for (int i = 0; i < priorityRows.Count; i++)
            {
                HuntRowPlan row = priorityRows[i];
                if (row.ApPerTime > 0 && remain >= row.ApPerTime)
                {
                    row.AssignedCount++;
                    remain -= row.ApPerTime;
                    anyAllocated = true;
                }
            }
            if (!anyAllocated) break;
        }
    }

    static string HuntBonusText(HuntRowPlan p)
    {
        if (!p.Bonus) return "否";
        string s = p.DayBonus ? "今日" : "";
        if (p.LevelBonus == 2) s += (s == "" ? "" : "+") + "极难";
        else if (p.LevelBonus == 1) s += (s == "" ? "" : "+") + "困难";
        return s;
    }

    static string FormatHuntPlanSummary(List<HuntRowPlan> plans)
    {
        List<string> parts = new List<string>(plans.Count);
        for (int i = 0; i < plans.Count; i++)
        {
            HuntRowPlan p = plans[i];
            if (p.Table == null)
            {
                parts.Add(string.Format(
                    "{0}({1}, 无默认表, 加成={2}, 分=0)",
                    p.RowName,
                    p.Visible ? "显" : "藏",
                    HuntBonusText(p)));
            }
            else
            {
                string place = string.IsNullOrEmpty(p.DiffText)
                    ? p.LocationText
                    : (p.LocationText + "·" + p.DiffText);
                parts.Add(string.Format(
                    "{0}({1}, {2}, {3}, Ap={4}, 加成={5}, 能派={6}/{7}, 分={8})",
                    p.RowName,
                    p.Visible ? "显" : "藏",
                    place,
                    p.CurrencyName,
                    p.ApPerTime,
                    HuntBonusText(p),
                    p.Able ? "是" : "否",
                    p.Status,
                    p.AssignedCount));
            }
        }
        return string.Join("；", parts.ToArray());
    }

    static void MergeHuntRewards(List<ὢὣὠὣὪὦὯὬὯὬὨ> dst, List<ὢὣὠὣὪὦὯὬὯὬὨ> src)
    {
        if (src == null || src.Count == 0) return;
        for (int i = 0; i < src.Count; i++)
        {
            ὢὣὠὣὪὦὯὬὯὬὨ item = src[i];
            if (item == null) continue;
            bool merged = false;
            for (int j = 0; j < dst.Count; j++)
            {
                if (dst[j].ὩὧὣὡὬὡὫὢὤὮὠ == item.ὩὧὣὡὬὡὫὢὤὮὠ && dst[j].ὢὩὠὡὭὢὠὤὣὭὯ == item.ὢὩὠὡὭὢὠὤὣὭὯ)
                {
                    dst[j].ὥὫὮὦὤὮὯὡὤὡὡ += item.ὥὫὮὦὤὮὯὡὤὡὡ;
                    merged = true;
                    break;
                }
            }
            if (!merged)
            {
                ὢὣὠὣὪὦὯὬὯὬὨ copy = new ὢὣὠὣὪὦὯὬὯὬὨ(
                    item.ὢὩὠὡὭὢὠὤὣὭὯ,
                    item.ὩὧὣὡὬὡὫὢὤὮὠ,
                    item.ὥὫὮὦὤὮὯὡὤὡὡ);
                dst.Add(copy);
            }
        }
    }

    void RecordHuntRowOutcome(DailyTask t, HuntRowPlan row, int runs, int cost, List<ὢὣὠὣὪὦὯὬὯὬὨ> rewards)
    {
        if (runs <= 0) return;
        string fullRewards = SettleRewardText(rewards);
        string displayFull = string.IsNullOrEmpty(fullRewards) ? "无" : fullRewards;
        string displayShort = string.IsNullOrEmpty(fullRewards) ? "无" : SettleShort(fullRewards, 80);
        Got(t, string.Format(
            "{0} ×{1}（{2} −{3}）：{4}",
            row.StageLabel,
            runs,
            row.CurrencyName,
            cost,
            displayShort));
        DailyLog(string.Format(
            "[狩猎] {0} ×{1}（{2} −{3}）完整奖励：{4}",
            row.StageLabel,
            runs,
            row.CurrencyName,
            cost,
            displayFull));
    }

    IEnumerator DailySettleHunt(DailyTask t)
    {
        // 防御性缓存预热：若尚未加载天空之路信息/日程或狩猎场信息，先按游戏相同接口拉取，避免默认值/加成判断失真
        if (!ὩὫὢὠὨὫὯὩὣὢὧ.ὩὫὡὥὭὮὧὩὠὧὯ)
        {
            if (ὬὥὥὫὢὣὮὢὡὨὭ.ὣὨὨὮὦὥὪὥὮὢὯ(Define_ContentOpenType.ContentUnlockPack, 3004))
            {
                PackTable skyPack = ὧὡὬὦὥὯὢὬὧὮὠ.ὧὢὠὡὩὯὥὤὣὭὭ(Define_PackType.PackSkyWay);
                if (skyPack != null)
                {
                    yield return DailySend(t, "加载冒险航线进度", delegate
                    {
                        ὩὫὢὠὨὫὯὩὣὢὧ.ὬὫὯὤὭὣὫὫὠὪὠ(skyPack.Id, true);
                    }, false);
                    if (!DailyOk()) yield break;
                }
            }
        }
        if (ὩὫὢὠὨὫὯὩὣὢὧ.ὧὮὣὤὩὩὤὤὭὣὨ == null || ὩὫὢὠὨὫὯὩὣὢὧ.ὧὮὣὤὩὩὤὤὭὣὨ.Count == 0)
        {
            yield return DailySend(t, "加载冒险航线日程", delegate
            {
                ὩὫὢὠὨὫὯὩὣὢὧ.ὠὨὠὨὠὣὢὫὮὣὢ(false, null);
            }, false);
            if (!DailyOk()) yield break;
        }
        if (!IsHuntingGroundInfoLoaded())
        {
            List<int> packIds = ὬὥὥὫὢὣὮὢὡὨὭ.ὤὧὭὥὩὭὩὩὦὧὤ();
            if (packIds != null && packIds.Count > 0)
            {
                yield return DailySend(t, "加载狩猎场进度", delegate
                {
                    ὥὠὩὤὪὧὣὦὡὧὣ.ὮὠὫὣὡὪὦὡὨὧὪ(packIds, null);
                }, false);
                if (!DailyOk()) yield break;
            }
        }

        // 只读取免费米饭（FreeHuntingAP）与免费火把（FreeTorchLightAP）；经核实 ὬὥὥὫὢὣὮὢὡὨὭ.cs:9308-9323 对这两种只返回免费余额，isSumPaid=false 与之一致
        long riceBefore = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.FreeHuntingAP, false);
        long torchBefore = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP, false);

        List<HuntRowPlan> plans = BuildHuntRowPlans();

        bool anyVisibleWithTable = false;
        List<HuntRowPlan> riceCandidates = new List<HuntRowPlan>();
        List<HuntRowPlan> torchCandidates = new List<HuntRowPlan>();
        for (int i = 0; i < plans.Count; i++)
        {
            HuntRowPlan p = plans[i];
            if (p.Visible && p.Table != null && p.ApPerTime > 0)
            {
                anyVisibleWithTable = true;
            }
            if (!p.Eligible) continue;
            if (p.Currency == ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP)
                torchCandidates.Add(p);
            else
                riceCandidates.Add(p);
        }

        List<HuntRowPlan> ricePriority = SelectPriorityRows(riceCandidates, true);
        List<HuntRowPlan> torchPriority = SelectPriorityRows(torchCandidates, false);
        AllocateCurrencyGroup(ricePriority, riceBefore);
        AllocateCurrencyGroup(torchPriority, torchBefore);

        DailyLog(string.Format(
            "[狩猎] 计划：米饭={0}，火把={1} | {2}",
            riceBefore,
            torchBefore,
            FormatHuntPlanSummary(plans)));

        if (!anyVisibleWithTable)
        {
            t.Result = "狩猎还没解锁";
            yield break;
        }

        int totalAssigned = 0;
        for (int i = 0; i < plans.Count; i++)
        {
            totalAssigned += plans[i].AssignedCount;
        }

        if (riceCandidates.Count == 0 && torchCandidates.Count == 0)
        {
            t.Result = "狩猎还没解锁";
            yield break;
        }

        if (totalAssigned == 0)
        {
            t.Result = string.Format("米饭 / 火把不够打一次（米饭 {0}，火把 {1}）", riceBefore, torchBefore);
            yield break;
        }

        // 游戏 ὢὯὮὣὩὠὯὣὨὨὦ 对超过 ὥὠὩὤὪὧὣὦὡὧὣ.ὦὭὢὨὬὬὭὢὪὧὧ（20）次的操作会在回调里递归分包；
        // 为配合 DailySend 单包等待与失败即停，按每批 <= batchMax 分批调用游戏原函数 ὢὯὮὣὩὠὯὣὨὨὦ(GroupId, Id, true)
        int batchMax = ὥὠὩὤὪὧὣὦὡὧὣ.ὦὭὢὨὬὬὭὢὪὧὧ;
        if (batchMax <= 0) batchMax = 20;

        bool executedAny = false;
        for (int i = 0; i < plans.Count; i++)
        {
            HuntRowPlan row = plans[i];
            if (row.AssignedCount <= 0) continue;

            if (dailyStopAsked)
            {
                t.Result = string.IsNullOrEmpty(t.Result) ? "用户中止" : (t.Result + "；用户中止");
                break;
            }

            // 步骤 1：写「上次选择」偏好（DailySettlementUI.cs:1706 -> 1519-1532，纯 PlayerPrefs / 静态字段，不碰 UI）
            GameCall("DailySettlementUI", "ὦὧὪὬὨὯὡὧὬὯὭ", row.Table.TypeGroupId, row.Table.PackId);

            // 天空之路行记录最后通关/扫荡偏好（DailySettlementUI.cs:1710-1715 -> WorldMapUI.cs:527-531，纯 PlayerPrefs，不碰 UI）
            if (row.Sky != null)
            {
                WorldMapUI.SavePlayCrystalDungeon(row.Sky.GroupId, row.Sky.Difficulty);
            }

            int remainRuns = row.AssignedCount;
            int actualRuns = 0;
            int actualCost = 0;
            List<ὢὣὠὣὪὦὯὬὯὬὨ> rowRewards = new List<ὢὣὠὣὪὦὯὬὯὬὨ>();
            bool rowFailed = false;
            bool stoppedMidRow = false;

            while (remainRuns > 0)
            {
                if (dailyStopAsked)
                {
                    stoppedMidRow = true;
                    break;
                }

                int batch = remainRuns > batchMax ? batchMax : remainRuns;
                string sendDesc = string.Format("狩猎 {0} ×{1}", row.StageLabel, batch);
                string prevResult = t.Result;

                // 步骤 2：设置派遣次数并清空游戏奖励暂存列表，再发 HuntDispatchRequest（isDailySettlement: true 不弹结算窗）
                yield return DailySend(t, sendDesc, delegate
                {
                    ὥὠὩὤὪὧὣὦὡὧὣ.ὣὨὥὠὥὨὦὮὢὡὬ(batch);
                    ὥὠὩὤὪὧὣὦὡὧὣ.ὢὯὮὣὩὠὯὣὨὨὦ(row.Table.GroupId, row.Table.Id, true);
                }, false);

                if (!dailySent || !DailyOk())
                {
                    if (!dailySent && t.State == "run")
                    {
                        t.State = "fail";
                        t.Result = sendDesc + " 未发出请求";
                    }
                    string failMsg = t.Result;
                    t.Result = string.IsNullOrEmpty(prevResult) ? "" : prevResult;
                    RecordHuntRowOutcome(t, row, actualRuns, actualCost, rowRewards);
                    t.State = "fail";
                    t.Result = string.IsNullOrEmpty(t.Result) ? failMsg : (t.Result + "；" + failMsg);
                    rowFailed = true;
                    break;
                }

                int batchCost = batch * row.Table.ApPerTime;
                // 步骤 3：HuntDispatchResponse 与 Notify 均不更新 FreeHuntingAp / FreeTorchLightAp（已在 NetworkManager.cs:1545-1609 与 ὬὥὥὫὢὣὮὢὡὨὭ.cs:9684-9898 核实），
                // 按 DailySettlementUI.cs:1722 在回应成功后本地扣除一次以保持客户端缓存与服务器一致（跳过 _menuCurrencyManageUI 动画）
                ὬὥὥὫὢὣὮὢὡὨὭ.ὬὭὡὮὩὪὤὠὦὠὩ(row.Currency, batchCost);

                // 步骤 4：累加游戏存入 ὥὠὩὤὪὧὣὦὡὧὣ.ὭὭὨὮὯὦὣὡὠὦὯ（ὥὠὩὤὪὧὣὦὡὧὣ.cs:333, 591）的本批奖励
                MergeHuntRewards(rowRewards, ὥὠὩὤὪὧὣὦὡὧὣ.ὭὭὨὮὯὦὣὡὠὦὯ);

                actualRuns += batch;
                actualCost += batchCost;
                remainRuns -= batch;
                executedAny = true;
            }

            if (rowFailed)
            {
                if (executedAny && IsHuntingGroundInfoLoaded())
                {
                    // 按 MenuUI.cs:4289 / ὣὡὮὭὠὪὮὩὯὦὣ.cs:2027-2074 刷新狩猎红点静态标志（已加载信息时零发包、不碰 UI）
                    ὣὡὮὭὠὪὮὩὯὦὣ.ὬὯὯὣὤὫὦὢὭὡὨ(null);
                }
                yield break;
            }

            RecordHuntRowOutcome(t, row, actualRuns, actualCost, rowRewards);

            if (stoppedMidRow)
            {
                t.Result = string.IsNullOrEmpty(t.Result) ? "用户中止" : (t.Result + "；用户中止");
                break;
            }
        }

        if (executedAny && IsHuntingGroundInfoLoaded())
        {
            // 按 MenuUI.cs:4289 / ὣὡὮὭὠὪὮὩὯὦὣ.cs:2027-2074 刷新狩猎红点静态标志（已加载信息时零发包、不碰 UI）
            ὣὡὮὭὠὪὮὩὯὦὣ.ὬὯὯὣὤὫὦὢὭὡὨ(null);
        }

        long riceAfter = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.FreeHuntingAP, false);
        long torchAfter = ὬὥὥὫὢὣὮὢὡὨὭ.ὢὮὠὫὢὦὡὮὦὮὧ(ὪὧὥὭὪὪὠὥὡὯὪ.FreeTorchLightAP, false);
        DailyLog(string.Format("[狩猎] 结束余额：米饭={0}，火把={1}", riceAfter, torchAfter));
    }
}
