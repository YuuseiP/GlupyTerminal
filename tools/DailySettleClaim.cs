using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using gamfs;

// 一键日常「格鲁菲餐厅常客」「每日免费招募」：与游戏每日结算（DailySettlementUI）对应各行相同。
// 混淆名对应客户端 A7041E00…（tools/snapshot.ps1 锁定的版本）。
public sealed partial class GearAssistant
{
    // 格鲁菲餐厅 · 常客互动奖励（DailySettlementUI.OnClickItem Customer 分支：DailySettlementUI.cs:1602-1624）
    IEnumerator DailyCustomer(DailyTask t)
    {
        // 解锁检查：ὩὯὪὧὥὩὪὨὭὢὫ.ὦὮὡὣὦὠὧὡὥὩὬ(Customer) 查包 3007 是否已购买（ὩὯὪὧὥὩὪὨὭὢὫ.cs:68-71 / ὠὭὡὢὭὣὣὬὦὣὠ.cs:202-214），
        // 再加上 ContentUnlockDating（CafeteriaSettlementButton.cs:11 / DailyTasks.cs:483）
        if (!ὩὯὪὧὥὩὪὨὭὢὫ.ὦὮὡὣὦὠὧὡὥὩὬ(ὠὯὣὧὧὪὤὩὭὣὭ.Customer) || !ὪὮὣὫὮὮὣὩὥὯὠ.ὬὫὨὡὢὠὡὥὢὩὥ(Define_ContentOpenType.ContentUnlockDating, 1))
        {
            t.Result = "餐厅常客还没解锁";
            yield break;
        }

        // 先向服务器刷新餐厅信息（CafeteriaInfoRequest，ὧὪὩὢὯὧὯὢὣὨὥ.cs:566-634），防止跨日重置或未进餐厅时缓存过期
        yield return DailySend(t, "刷新餐厅信息", () => ὧὪὩὢὯὧὯὢὣὨὥ.ὠὡὭὩὭὭὦὠὬὤὥ(false, null));
        if (!DailyOk()) yield break;

        if (ὧὪὩὢὯὧὯὢὣὨὥ.ὥὣὫὡὬὬὫὡὤὩὢ == null)
        {
            t.Result = "餐厅常客还没解锁";
            yield break;
        }

        // 统计常规常客（排除 DailyConnectionCostumeId 每日有缘之客）和未领数，便于日志核对
        int totalRegular = 0, unrewardedRegular = 0;
        if (ὧὪὩὢὯὧὯὢὣὨὥ.ὤὡὥὣὪὭὮὨὤὪὭ != null)
        {
            foreach (var kv in ὧὪὩὢὯὧὯὢὣὨὥ.ὤὡὥὣὪὭὮὨὤὪὭ)
            {
                if (kv.Key == ὧὪὩὢὯὧὯὢὣὨὥ.ὥὣὫὡὬὬὫὡὤὩὢ.DailyConnectionCostumeId) continue;
                totalRegular++;
                if (!kv.Value) unrewardedRegular++;
            }
        }

        List<ὤὣὬὥὬὠὩὦὮὨὫ.ὯὯὯὭὫὭὡὤὬὦὭ> tips;
        bool canClaim = ὩὯὪὧὥὩὪὨὭὢὫ.ὣὥὥὬὠὥὦὢὣὩὮ(out tips);
        DailyLog(t.Name + "：领之前——" + (canClaim ? "可领常客 " + unrewardedRegular + "/" + totalRegular + " 位" : "没有可领的常客互动奖励（常规常客 " + totalRegular + " 位）"));
        if (!canClaim)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：常客今天没有可领的互动奖励";
            yield break;
        }

        List<ὣὦὭὠὥὯὨὧὬὦὯ> claimedRewards = null;
        int rewardedCount = -1;
        // 与 DailySettlementUI.OnClickItem(Customer) 完全相同的调用与参数：showLoading = false（DailySettlementUI.cs:1603-1623）
        yield return DailySend(t, "领常客互动奖励", () => ὧὪὩὢὯὧὯὢὣὨὥ.ὤὤὪὭὢὤὯὧὯὭὤ(delegate(IList<int> list)
        {
            try
            {
                rewardedCount = list != null ? list.Count : 0;
                // 若玩家当前正处于餐厅场景中，按 DailySettlementUI.cs:1605-1611 更新场景内常客 AI 状态（不弹界面弹窗）
                if (list != null && Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ != null && Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ.IsCafeteriaPack() && CafeteriaManager.ὯὥὣὭὮὡὯὠὨὭὦ != null)
                {
                    foreach (int costumeId in list)
                    {
                        CafeteriaManager.ὯὥὣὭὮὡὯὠὨὭὦ.UpdateAfterInteraction(costumeId, true, false, false);
                    }
                }
                if (ὧὪὩὢὯὧὯὢὣὨὥ.ὯὡὬὥὪὨὩὣὭὦὥ != null)
                {
                    claimedRewards = new List<ὣὦὭὠὥὯὨὧὬὦὯ>(ὧὪὩὢὯὧὯὢὣὨὥ.ὯὡὬὥὪὨὩὣὭὦὥ);
                }
            }
            catch (Exception error)
            {
                log.LogWarning("常客领奖回调异常：" + error.Message);
            }
        }, false));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发领奖请求"; yield break; }
        if (!DailyOk()) yield break;

        string rewardText = SettleRewardText(claimedRewards ?? ὧὪὩὢὯὧὯὢὣὨὥ.ὯὡὬὥὪὨὩὣὭὦὥ);
        DailyLog(t.Name + "：领奖回应——常客 " + Math.Max(0, rewardedCount) + " 位，" + (rewardText != "" ? rewardText : "回应里没有奖励清单"));

        List<ὤὣὬὥὬὠὩὦὮὨὫ.ὯὯὯὭὫὭὡὤὬὦὭ> tipsAfter;
        bool stillCan = ὩὯὪὧὥὩὪὨὭὢὫ.ὣὥὥὬὠὥὦὢὣὩὮ(out tipsAfter);
        DailyLog(t.Name + "：领之后——" + (stillCan ? "仍显示有可领的常客奖励，待核对" : "常客互动奖励已全部领完"));

        string resultMsg = rewardText != "" ? "领了：" + SettleShort(rewardText, 100) : "领了（回应里没有奖励清单）";
        if (stillCan) resultMsg += "；领完仍显示可领，待核对";
        Got(t, resultMsg);
    }

    // 照搬 DailySettlementUI.ὤὨὮὬὦὠὥὡὪὢὩ()（DailySettlementUI.cs:1298-1317）：
    // 用游戏静态数据构建按招募类型分组的可用招募日程字典
    static Dictionary<Define_GachaType, List<ὪὡὮὭὭὧὨὠὨὤὫ>> BuildAvailableGachaSchedules()
    {
        var map = new Dictionary<Define_GachaType, List<ὪὡὮὭὭὧὨὠὨὤὫ>>();
        var schedules = new List<ὪὡὮὭὭὧὨὠὨὤὫ>();
        ὧὫὭὯὦὪὠὡὨὨὢ.ὪὠὢὠὬὫὬὪὤὨὤ(ref schedules);
        foreach (var item in schedules)
        {
            int gachaGroupId = item.ὪὪὡὩὡὮὫὠὬὭὯ();
            if (!ὧὫὭὯὦὪὠὡὨὨὢ.ὡὬὩὥὤὮὣὧὥὫὨ(gachaGroupId)) continue;
            var group = ὡὢὫὦὡὢὠὪὩὢὦ.ὧὡὮὤὥὭὪὤὩὪὬ(gachaGroupId);
            if (group == null) continue;
            var gachaType = (Define_GachaType)group.GachaType;
            List<ὪὡὮὭὭὧὨὠὨὤὫ> list;
            if (!map.TryGetValue(gachaType, out list))
            {
                list = new List<ὪὡὮὭὭὧὨὠὨὤὫ>();
                map.Add(gachaType, list);
            }
            list.Add(item);
        }
        return map;
    }

    // 照搬 DailySettlementUI.ὦὦὣὯὨὫὮὯὢὪὥ()（DailySettlementUI.cs:1381-1414）：
    // 按每日免费次数算法计算某一招募类型各日程剩余免费次数，并按次数展开日程与招募表编号列表
    static void CollectFreeGachaDraws(
        Dictionary<Define_GachaType, List<ὪὡὮὭὭὧὨὠὨὤὫ>> byType,
        Define_GachaType gachaType,
        out List<ὪὡὮὭὭὧὨὠὨὤὫ> schedules,
        out List<int> gachaIds,
        out List<string> scheduleLogs)
    {
        schedules = new List<ὪὡὮὭὭὧὨὠὨὤὫ>();
        gachaIds = new List<int>();
        scheduleLogs = new List<string>();
        List<ὪὡὮὭὭὧὨὠὨὤὫ> available;
        if (byType == null || !byType.TryGetValue(gachaType, out available) || available == null || available.Count == 0) return;

        // 登记条件与 DailySettlementUI.ὫὢὥὪὡὩὨὪὧὯὮ（DailySettlementUI.cs:1003-1014）一致
        List<ὤὣὬὥὬὠὩὦὮὨὫ.ὯὯὯὭὫὭὡὤὬὦὭ> tips;
        if (!ὧὫὭὯὦὪὠὡὨὨὢ.ὬὠὨὨὣὤὨὤὦὩὨ || !ὩὯὪὧὥὩὪὨὭὢὫ.ὩὥὠὠὠὢὬὩὠὨὦ(gachaType, available, out tips)) return;

        foreach (var item in available)
        {
            int gachaGroupId = item.ὪὪὡὩὡὮὫὠὬὭὯ();
            if (!ὧὫὭὯὦὪὠὡὨὨὢ.ὧὩὭὩὡὭὡὤὬὡὬ(gachaGroupId)) continue;
            var group = ὡὢὫὦὡὢὠὪὩὢὦ.ὧὡὮὤὥὭὪὤὩὪὬ(gachaGroupId);
            if (group == null || group.OneTimeGachaId <= 0) continue;
            var table = ὡὢὫὦὡὢὠὪὩὢὦ.ὦὬὫὠὯὯὠὥὣὡὯ(group.OneTimeGachaId);
            if (table == null) continue;
            var scheduleDb = ὧὫὭὯὦὪὠὡὨὨὢ.ὬὨὯὧὫὪὯὤὤὪὣ(group.Id);
            if (scheduleDb == null) continue;

            int used = ὧὫὭὯὦὪὠὡὨὨὢ.ὤὩὤὨὧὥὠὥὦὬὡ(group.Id, true, Define_GachaBuyType.GbFree);
            int limit = scheduleDb.IsGachaFreeCountBonus ? (table.FreeCountDay + ὭὣὫὢὬὡὪὫὤὫὤ.ὭὠὦὨὩὮὯὦὩὠὠ) : table.FreeCountDay;
            int remain = Math.Max(0, limit - used);
            if (remain <= 0) continue;

            scheduleLogs.Add((gachaType == Define_GachaType.GtCostume ? "服装" : "装备") + "#" + group.Id + "(GachaId=" + table.Id + ")剩" + remain + "次");
            for (int i = 0; i < remain; i++)
            {
                schedules.Add(item);
                gachaIds.Add(table.Id);
            }
        }
    }

    // 每日免费招募（服装 / 装备）：与 DailySettlementUI 一键进行合并免费招募（DailySettlementUI.cs:1094-1097、1770-1809、254-289）相同
    IEnumerator DailyFreeGacha(DailyTask t)
    {
        if (!ὪὮὣὫὮὮὣὩὥὯὠ.ὬὫὨὡὢὠὡὥὢὩὥ(Define_ContentOpenType.ContentUnlockGacha, 1))
        {
            t.Result = "招募功能还没解锁";
            yield break;
        }

        // 与 MenuUI.SetPromotionBanner / DailySettlementManagementItem 一致（MenuUI.cs:2761 / DailySettlementManagementItem.cs:272）：
        // 招募日程未加载或跨日重置标志 ὠὣὬὬὬὬὣὧὪὩὧ 为真时，先调游戏刷新函数 ὧὫὭὯὦὪὠὡὨὨὢ.ὯὡὢὬὢὠὬὦὥὫὪ()
        if (ὧὫὭὯὦὪὠὡὨὨὢ.ὫὥὤὪὭὮὭὫὠὯὪ == null || ὧὫὭὯὦὪὠὡὨὨὢ.ὫὥὤὪὭὮὭὫὠὯὪ.Count <= 0 || ὧὫὭὯὦὪὠὡὨὨὢ.ὠὣὬὬὬὬὣὧὪὩὧ)
        {
            yield return DailySend(t, "刷新招募日程信息", () => ὧὫὭὯὦὪὠὡὨὨὢ.ὯὡὢὬὢὠὬὦὥὫὪ(null));
            if (!DailyOk()) yield break;
        }

        if (ὧὫὭὯὦὪὠὡὨὨὢ.ὫὥὤὪὭὮὭὫὠὯὪ == null || ὧὫὭὯὦὪὠὡὨὨὢ.ὫὥὤὪὭὮὭὫὠὯὪ.Count <= 0)
        {
            t.Result = "招募日程数据没加载";
            yield break;
        }
        if (!ὧὫὭὯὦὪὠὡὨὨὢ.ὬὠὨὨὣὤὨὤὦὩὨ)
        {
            t.Result = "招募还没完成新手首抽";
            yield break;
        }

        var byType = BuildAvailableGachaSchedules();
        List<ὪὡὮὭὭὧὨὠὨὤὫ> costumeSchedules, equipSchedules;
        List<int> costumeIds, equipIds;
        List<string> costumeLogs, equipLogs;
        CollectFreeGachaDraws(byType, Define_GachaType.GtCostume, out costumeSchedules, out costumeIds, out costumeLogs);
        CollectFreeGachaDraws(byType, Define_GachaType.GtEquip, out equipSchedules, out equipIds, out equipLogs);

        var allSchedules = new List<ὪὡὮὭὭὧὨὠὨὤὫ>();
        var allGachaIds = new List<int>();
        var allLogs = new List<string>();
        allSchedules.AddRange(costumeSchedules);
        allGachaIds.AddRange(costumeIds);
        allLogs.AddRange(costumeLogs);
        allSchedules.AddRange(equipSchedules);
        allGachaIds.AddRange(equipIds);
        allLogs.AddRange(equipLogs);

        if (allGachaIds.Count == 0)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：今天的免费招募次数已用完";
            yield break;
        }

        DailyLog(t.Name + "：领之前——共 " + allGachaIds.Count + " 次免费招募：" + string.Join("、", allLogs.ToArray()));

        List<ὣὦὭὠὥὯὨὧὬὦὯ> mergedRewards = null;
        // 安全线：只允许 Define_GachaBuyType.GbFree，且列表非空才发；绝不调用其他抽卡 / 购买函数
        yield return DailySend(t, "免费招募 " + allGachaIds.Count + " 次", () => ὧὫὭὯὦὪὠὡὨὨὢ.ὣὥὦὭὥὫὣὧὯὬὠ(allSchedules, allGachaIds, Define_GachaBuyType.GbFree, delegate(List<ὣὦὭὠὥὯὨὧὬὦὯ> list, List<ItemAutoExchangeInfo> exchangeList)
        {
            try
            {
                // 照搬 DailySettlementUI.cs:261-286 自动兑换替换写法
                var resultList = new List<ὣὦὭὠὥὯὨὧὬὦὯ>();
                if (exchangeList != null && exchangeList.Count > 0)
                {
                    var exchangedOriginIds = new HashSet<int>();
                    for (int i = 0; i < exchangeList.Count; i++)
                    {
                        var info = exchangeList[i];
                        if (info == null) continue;
                        resultList.Add(new ὣὦὭὠὥὯὨὧὬὦὯ(info.ExchangeItemId, info.ExchangeItemType, info.ExchangeItemCount, info.OriginalItemId));
                        exchangedOriginIds.Add(info.OriginalItemId);
                    }
                    if (list != null)
                    {
                        foreach (var item in list)
                        {
                            if (item != null && !exchangedOriginIds.Contains(item.ὮὯὣὨὬὮὣὨὮὭὩ))
                            {
                                resultList.Add(item);
                            }
                        }
                    }
                }
                else if (list != null)
                {
                    resultList.AddRange(list);
                }
                mergedRewards = resultList;
            }
            catch (Exception error)
            {
                log.LogWarning("免费招募回调异常：" + error.Message);
            }
        }, false));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发招募请求"; yield break; }
        if (!DailyOk()) yield break;
        // 抽到了装备：让采集器马上出一份快照，终端按新快照重算分解清单，后面「每日分解」就能把今天抽到的没用装备一起分掉（0.6.9，12-06 实机新抽的都没分）
        if (equipIds.Count > 0) AccountSnapshot.RefreshAsked = true;

        // 与 DailySettlementUI.ὮὭὦὨὪὨὮὤὢὢὪ（DailySettlementUI.cs:1561-1566）及 MenuUI（MenuUI.cs:4043）相同的非弹窗客户端缓存清理：
        // 清掉招募临时展示缓存、复位跑马灯暂停标志、刷新招募红点
        try
        {
            ὧὫὭὯὦὪὠὡὨὨὢ.ὢὧὭὮὥὢὬὪὪὠὬ();
            NoticeUI noticeUI = ὫὨὨὣὠὥὢὠὪὮὣ.ὦὭὪὪὢὨὠὩὢὬὥ<NoticeUI>();
            if ((object)noticeUI != null)
            {
                noticeUI.ὬὥὯὮὢὢὤὩὧὠὨ = false;
            }
            ὧὫὭὯὦὪὠὡὨὨὢ.ὮὧὩὢὩὥὤὧὣὬὯ();
        }
        catch { }

        string rewardText = SettleRewardText(mergedRewards);
        DailyLog(t.Name + "：领奖回应——" + (rewardText != "" ? rewardText : "回应里没有奖励清单"));

        var afterByType = BuildAvailableGachaSchedules();
        List<ὪὡὮὭὭὧὨὠὨὤὫ> afterCostumeSchedules, afterEquipSchedules;
        List<int> afterCostumeIds, afterEquipIds;
        List<string> afterCostumeLogs, afterEquipLogs;
        CollectFreeGachaDraws(afterByType, Define_GachaType.GtCostume, out afterCostumeSchedules, out afterCostumeIds, out afterCostumeLogs);
        CollectFreeGachaDraws(afterByType, Define_GachaType.GtEquip, out afterEquipSchedules, out afterEquipIds, out afterEquipLogs);
        int remainAfter = afterCostumeIds.Count + afterEquipIds.Count;
        var afterLogs = new List<string>();
        afterLogs.AddRange(afterCostumeLogs);
        afterLogs.AddRange(afterEquipLogs);
        DailyLog(t.Name + "：领之后——" + (remainAfter > 0 ? "仍显示有 " + remainAfter + " 次免费招募（" + string.Join("、", afterLogs.ToArray()) + "），待核对" : "今天免费招募次数已用完"));

        string resultMsg = "免费招募 " + allGachaIds.Count + " 次：" + (rewardText != "" ? SettleShort(rewardText, 120) : "回应里没有道具");
        if (remainAfter > 0) resultMsg += "；领完仍显示有免费次数，待核对";
        Got(t, resultMsg);
        string lucky = FreeGachaLucky(mergedRewards);
        if (lucky != "")
        {
            t.Alert = lucky;
            DailyLog(t.Name + "：★ " + lucky);
        }
    }

    // 免费招募抽到的好东西：5★ 服装（出彩）、UR 装备（装备品级 4，同 GachaLog 的分档）
    string FreeGachaLucky(List<ὣὦὭὠὥὯὨὧὬὦὯ> rewards)
    {
        if (rewards == null) return "";
        var parts = new List<string>();
        try
        {
            foreach (var reward in rewards)
            {
                if (reward == null) continue;
                int type = reward.ὡὭὬὫὦὨὭὥὣὬὥ, id = reward.ὮὯὣὨὬὮὣὨὮὭὩ;
                if (type != 10 && type != 11) continue;
                var info = GachaItemInfo(type, id);
                JToken grade = info["grade"], egrade = info["egrade"];
                string who = (string)info["char"] ?? "";
                string name = (string)info["name"] ?? "";
                string label = (who != "" ? who + "「" + name + "」" : name);
                if (type == 11 && grade != null && (int)grade >= 5) parts.Add("出彩！5★服装 " + label);
                else if (type == 10 && egrade != null && (int)egrade >= 4) parts.Add("UR 装备 " + label + (grade != null ? "（" + (int)grade + "★角色专属）" : ""));
            }
        }
        catch (Exception error) { log.LogWarning("免费招募稀有判断异常：" + error.Message); }
        return string.Join("；", parts.ToArray());
    }
}
