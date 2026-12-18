using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 一键日常：活动兑换（箱子）与活动商店免费商品。
// 混淆名对应客户端 A7041E00（tools/snapshot.ps1 锁定的版本），游戏更新后要重新核对。
// 安全线：
//   · 只调用游戏自己的函数（和玩家在界面上点按钮时游戏调用的同一个），不自造网络包。
//   · 活动商店绝不花钻石 / 付费货币 / 真钱：只拿标价 0（免费）且还有剩余购买次数的商品；
//     PriceType==1（真钱）以及任何钻石类价格永远排除，宁可漏拿不要误买。判断依据见 IsFreeShopPrice。
//   · 活动兑换花的是活动代币（玩活动得来的），可以花；次数 = 持有 ÷ 单次消耗，与游戏界面「最大」按钮同一算法；
//     兑完本页再翻下一页；只兑开放中的活动；要花钻石或付费道具的兑换跳过。判断依据见 ReadExchangeBoxes。
//     活动商店也收同一种代币时，先给商店里没买满的限购商品留够代币，只兑超出的部分（EventShopReserve）；
//     兑换最后一天（剩不到 24 小时）且商店不比它晚结束时不再留（ExchangeLastDay，助手 0.6.4）。
//   · 0.6.4 起排在活动任务后面（任务给的代币领到手再兑），活动收尾（DailyEvents.cs）邮件之后再兑一次。
//   · 重复执行只看游戏里的状态（每页剩余次数、持有代币、商品已购次数），不靠本地记录。
public sealed partial class GearAssistant
{
    // ================= 活动兑换（箱子） =================
    // 游戏界面：活动 → 兑换（EventExchangeUI）。做法与界面一致：
    //   · 开放中的兑换活动 = ὩὧὤὣὢὧὪὩὧὥὨ.ὣὪὩὥὪὮὮὩὢὩὨ(Define_EventType.EventExchange)（按活动时间筛过）
    //   · 本页兑换项 = ὤὫὮὭὮὩὥὩὣὭὡ.ὬὯὡὣὤὠὫὭὧὡὫ(活动编号, 页)，页 = EventExchangeDBInfo.Page（超过 EndPageId 按 EndPageId）
    //   · 本页剩余 = Σ EventCoinExchangeTable.SetCount − Σ 已兑 EventExchangeRewardDBInfo.Count（EventExchangeUI 543–587）
    //   · 一次兑几次 = min(本页剩余, SecondButtonCount, 持有 ÷ ItemCount)（EventExchangeUI 678–723「最大」按钮）
    //   · 兑换 = ὩὧὤὣὢὧὪὩὧὥὨ.ὢὧὡὢὡὯὥὮὧὮὠ（EventExchangeUI 1011 确认弹窗点「确定」后调用的同一个）
    //   · 本页兑空且 IsRepeatableReward > 0 → ὩὧὤὣὢὧὪὩὧὥὨ.ὦὪὮὪὦὨὯὭὠὢὨ 翻下一页（EventExchangeUI 1113–1125）

    // 兑换花费（EventCoinExchangeGroupTable.ItemType，取值是物品类型 ὬὢὩὮὠὫὨὨὦὦὥ）黑名单：碰到就整个兑换跳过。
    //   0 Free（花费类型异常）、1 Cash（真钱）、2 Jewelry（付费钻）、3 FreeJewelry（免费钻）、20 Mileage（充值里程）、
    //   24 PayPVPTicket（付费竞技场券）、31 StackEventAP（可购买的活动 AP）、38 RoguelikeTicketPaid（付费救赎之塔券）、
    //   53 ColosseumTicketPaid（付费斗技场券）、64 LocalMileage（地区里程）
    static readonly int[] EventExchangeBannedCost = { 0, 1, 2, 3, 20, 24, 31, 38, 53, 64 };

    // 游戏单个兑换请求最多兑 10 次（ὩὧὤὣὢὧὪὩὧὥὨ 静态字段 ὣὣὤὨὥὡὨὪὤὪὣ = 10）；超过 10 次游戏会在回应里自己接着发，
    // 一键日常没法逐个等回应，所以这里每次最多 10 次、自己循环。
    const int EventExchangePerRequest = 10;

    sealed class ExchangeBox
    {
        public int ScheduleId, EventId;            // 活动日程编号（EventScheduleDBInfo.Id）、活动编号（= 兑换组编号）
        public int CostType, CostId, CostEach;     // 单次消耗：ItemType / ItemId / ItemCount
        public int StepCap;                        // 一次请求最多兑几次
        public bool Repeatable;                    // IsRepeatableReward > 0：本页兑空能翻下一页
        public int EndPageId;
        public string CostName;
    }

    sealed class ExchangeScan
    {
        public List<ExchangeBox> Boxes = new List<ExchangeBox>();
        public List<string> Skipped = new List<string>();
        public string Error;
    }

    sealed class ExchangePage
    {
        public int Page, ItemPage, Items, Total, Used, Remain;
        public long Have;
        public string Error;
    }

    static string EventItemName(int type, int id)
    {
        string name = "";
        try { name = SettleItemLabel(AccountSnapshot.ItemName(type, id)); } catch { }
        return name != "" ? name : "道具 " + type + "-" + id;
    }

    // 跳过原因里的活动称呼：「活动 25（名字，到 12-31 07:59）」；名字、日期都查不到时只写「活动 25」。
    // 名字依次取 EventTable.EventNameTextId → 兑换组表 EventNameLocalTextId → 横幅文字。幸运抽奖这几个活动 EventNameTextId 是 0、
    // 横幅都叫「皮肤幸运抽抽乐」分不出是哪个，兑换组表里的才是完整的活动名。日期是服务器活动日程的结束时间，按本机时区显示（同终端「活动一览」）。
    static string ExchangeEventLabel(int eventId, EventTable row, EventCoinExchangeGroupTable group, EventScheduleDBInfo schedule)
    {
        string name = "";
        try
        {
            if (row != null) name = EventText(row.EventNameTextId, false);
            if (name == "" && group != null) name = EventText(group.EventNameLocalTextId, true);
            if (name == "" && row != null) name = EventText(row.BannerFontLocalTextId, true);
        }
        catch { name = ""; }
        string ends = "";
        try
        {
            if (schedule != null && schedule.EndDate > 0)
                ends = "到 " + new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(schedule.EndDate).ToLocalTime().ToString("MM-dd HH:mm");
        }
        catch { ends = ""; }
        string inner = name != "" && ends != "" ? name + "，" + ends : name + ends;
        return "活动 " + eventId + (inner != "" ? "（" + inner + "）" : "");
    }

    // 读出现在能自动兑换的活动兑换；跳过的写进 Skipped（理由），出错写 Error
    static ExchangeScan ReadExchangeBoxes()
    {
        var scan = new ExchangeScan();
        List<EventScheduleDBInfo> schedules = null;
        try { schedules = ὩὧὤὣὢὧὪὩὧὥὨ.ὣὪὩὥὪὮὮὩὢὩὨ(Define_EventType.EventExchange); }
        catch (Exception error) { scan.Error = error.Message; return scan; }
        if (schedules == null) return scan;
        var seen = new HashSet<int>();
        foreach (var schedule in schedules)
        {
            int eventId = 0;
            try
            {
                if (schedule == null || !seen.Add(schedule.Id)) continue;
                eventId = schedule.EventId;
                if (!ὩὧὤὣὢὧὪὩὧὥὨ.ὬὦὦὫὩὪὥὢὯὦὩ(schedule)) continue;   // 不在开放时间内
                // EventTable.EventSubType：0 = 普通代币兑换（只做这种）；1 / 2 = 幸运抽奖（代币来自付费礼包）；3 = 钻石兑换；其他未知一律不碰
                EventTable eventTable = ὣὤὣὥὢὥὥὡὫὧὬ.ὯὢὥὧὪὧὤὯὯὣὭ(Define_EventType.EventExchange, eventId);
                if (eventTable == null) { scan.Skipped.Add("活动 " + eventId + " 查不到活动表"); continue; }
                EventCoinExchangeGroupTable group = null;
                try { group = ὤὫὮὭὮὩὥὩὣὭὡ.ὦὮὥὭὯὮὦὠὦὮὪ(eventId); } catch { }
                string label = ExchangeEventLabel(eventId, eventTable, group, schedule);
                if (eventTable.EventSubType != 0)
                {
                    string kind = eventTable.IsExchangeTypeLuckyDraw() ? "幸运抽奖" : eventTable.IsDiaExchange() ? "钻石兑换" : "未知类型 " + eventTable.EventSubType;
                    scan.Skipped.Add(label + " 是" + kind + "，不自动兑");
                    continue;
                }
                if (group == null) { scan.Skipped.Add(label + " 查不到兑换表"); continue; }
                string costName = EventItemName(group.ItemType, group.ItemId);
                if (Array.IndexOf(EventExchangeBannedCost, group.ItemType) >= 0)
                {
                    scan.Skipped.Add(label + " 兑换要花「" + costName + "」（付费 / 钻石类，物品类型 " + group.ItemType + "），不兑");
                    continue;
                }
                if (group.ItemCount <= 0) { scan.Skipped.Add(label + " 单次消耗是 " + group.ItemCount + "，表数据异常，不兑"); continue; }
                int cap = group.SecondButtonCount > 0 ? group.SecondButtonCount : group.FirstButtonCount > 0 ? group.FirstButtonCount : 1;
                scan.Boxes.Add(new ExchangeBox
                {
                    ScheduleId = schedule.Id,
                    EventId = eventId,
                    CostType = group.ItemType,
                    CostId = group.ItemId,
                    CostEach = group.ItemCount,
                    StepCap = Math.Min(cap, EventExchangePerRequest),
                    Repeatable = group.IsRepeatableReward > 0,
                    EndPageId = group.EndPageId,
                    CostName = costName
                });
            }
            catch (Exception error) { scan.Skipped.Add("活动 " + eventId + " 读取出错：" + error.Message); }
        }
        return scan;
    }

    // 按游戏里现在的数据算本页进度和持有代币（与 EventExchangeUI 的显示同一算法）
    static ExchangePage ReadExchangePage(ExchangeBox box)
    {
        var page = new ExchangePage();
        try
        {
            EventExchangeDBInfo info = ὩὧὤὣὢὧὪὩὧὥὨ.ὯὡὫὡὣὡὦὦὨὨὡ(box.ScheduleId, box.EventId);
            page.Page = info != null ? info.Page : 1;
            page.ItemPage = page.Page > box.EndPageId ? box.EndPageId : page.Page;
            List<int> ids = ὤὫὮὭὮὩὥὩὣὭὡ.ὬὯὡὣὤὠὫὭὧὡὫ(box.EventId, page.ItemPage);
            if (ids != null)
            {
                foreach (int id in ids)
                {
                    EventCoinExchangeTable row = ὤὫὮὭὮὩὥὩὣὭὡ.ὯὨὪὦὥὦὨὥὤὣὢ(box.EventId, id);
                    if (row == null) continue;
                    EventExchangeRewardDBInfo got = ὩὧὤὣὢὧὪὩὧὥὨ.ὫὤὫὤὦὡὢὫὫὤὭ(box.ScheduleId, box.EventId, id);
                    page.Items++;
                    page.Total += row.SetCount;
                    page.Used += got != null ? got.Count : 0;
                }
            }
            page.Remain = page.Total - page.Used;
            page.Have = ὪὮὣὫὮὮὣὩὥὯὠ.ὥὪὪὣὫὪὫὯὢὢὫ((ὬὢὩὮὠὫὨὨὦὦὥ)box.CostType, box.CostId);
        }
        catch (Exception error) { page.Error = error.Message; }
        return page;
    }

    // 活动商店也收这种代币时，兑换前先给商店留够：留量 = Σ（活动商店里用同一种代币买、限购、还没买满的商品 单价 × 剩余次数）。
    // 兑换只花超出留量的部分（箱子是代币的兜底去处，商店限购商品优先）；不限购的商品不留。
    // 只看游戏缓存的商品列表（登录时 / 买东西后游戏自己更新），不额外发请求。
    sealed class ShopReserve { public long Coins; public int Items; public string First = ""; }

    // 开放中的活动商店各自的商品组编号（EventShopTable.ProductGroupId）。
    // 客户端 2.41.12 删掉了「按商品组反查活动商店」的函数，改成先按商店编号（= 活动编号）取 EventShopTable 再比商品组，这里照做。
    static HashSet<int> EventShopGroups()
    {
        var groups = new HashSet<int>();
        var schedules = ὩὧὤὣὢὧὪὩὧὥὨ.ὣὪὩὥὪὮὮὩὢὩὨ(Define_EventType.EventShop);
        if (schedules == null) return groups;
        foreach (var schedule in schedules)
        {
            if (schedule == null || !ὩὧὤὣὢὧὪὩὧὥὨ.ὬὦὦὫὩὪὥὢὯὦὩ(schedule)) continue;   // 不在开放时间内
            EventShopTable shop = ὫὢὢὡὧὡὦὢὮὨὧ.ὧὨὬὣὪὯὢὯὢὬὧ(schedule.EventId);
            if (shop != null) groups.Add(shop.ProductGroupId);
        }
        return groups;
    }

    static ShopReserve EventShopReserve(ExchangeBox box)
    {
        var reserve = new ShopReserve();
        try
        {
            HashSet<int> shopGroups = EventShopGroups();
            if (shopGroups.Count == 0) return reserve;
            var all = new List<CashProductDBInfo>(ὡὥὤὭὥὨὣὪὫὬὪ.ὥὩὤὧὦὣὥὭὣὦὡ);
            foreach (var product in all)
            {
                try
                {
                    if (product == null) continue;
                    if (!shopGroups.Contains(product.GroupId)) continue;   // 不是活动商店的商品
                    CashProductTable row = ὭὮὬὦὬὧὮὢὤὥὨ.ὢὫὨὯὦὬὫὯὣὠὢ(product.GroupId, product.Id, product.SaleGroup);
                    if (row == null || row.PriceType != box.CostType || row.PriceId != box.CostId || row.PriceCount <= 0) continue;
                    if (row.PurchaseLimitCount <= 0) continue;
                    if (!ὡὥὤὭὥὨὣὪὫὬὪ.ὧὡὤὥὦὮὬὯὦὫὡ(row, product) || !ShopStepShown(product, row)) continue;
                    PurchaseCountDBInfo bought = ὡὥὤὭὥὨὣὪὫὬὪ.ὬὫὠὮὮὡὯὬὯὠὣ(product.GroupId, product.Id, product.SaleGroup);
                    int left = row.PurchaseLimitCount - (bought != null ? bought.Count : 0);
                    if (left <= 0) continue;
                    reserve.Coins += (long)row.PriceCount * left;
                    reserve.Items++;
                    if (reserve.First == "") reserve.First = "商品 " + product.GroupId + "-" + product.Id + "（单价 " + row.PriceCount + "，还能买 " + left + " 次）";
                }
                catch { }
            }
        }
        catch { }
        return reserve;
    }

    // 兑换跑一遍的结果（活动兑换一项和活动收尾 DailyEvents.cs 共用）
    sealed class ExchangeRun
    {
        public int Total, Pages;
        public List<ὣὦὭὠὥὯὨὧὬὦὯ> Rewards = new List<ὣὦὭὠὥὯὨὧὬὦὯ>();
        public List<string> Endings = new List<string>();     // 每个兑换停下的原因（没兑到东西时拼进结果）
        public List<string> Skipped = new List<string>();
        public bool Failed;
        public bool AllSettled = true;     // 每个兑换都是「换完了 / 代币不够 / 已停止」这种正常结束
        public bool AllExhausted = true;   // 每个兑换都已经全部兑完（只有这样才算「今天已做过」；代币不够不算）
        public bool Quiet;                 // 活动收尾那次：跳过的兑换不再写日志
        public string Error;
    }

    // 这一轮一键日常里已经刷新过兑换进度（收尾那次不再等 10 秒）
    DateTime exchangeRefreshedRun = DateTime.MinValue;

    // 兑换活动离结束还有几小时；查不到返回很大的数
    static double ExchangeHoursLeft(ExchangeBox box)
    {
        try
        {
            EventScheduleDBInfo schedule = ὩὧὤὣὢὧὪὩὧὥὨ.ὯὥὪὣὨὦὩὩὠὩὠ(box.ScheduleId);
            if (schedule == null) return double.MaxValue;
            return (ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.UnixTimeStampToDateTime(schedule.EndDate) - ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.Now()).TotalHours;
        }
        catch { return double.MaxValue; }
    }

    // 兑换活动最后一天（剩不到 EventLastDayHours）且活动商店不比它晚结束：留着的代币之后也没处花了，不再给商店留。
    // 商店开得更久（代币还能去商店花）就照样留。
    static bool ExchangeLastDay(ExchangeBox box, out string why)
    {
        why = "";
        try
        {
            double hours = ExchangeHoursLeft(box);
            if (hours > EventLastDayHours) return false;
            EventScheduleDBInfo schedule = ὩὧὤὣὢὧὪὩὧὥὨ.ὯὥὪὣὨὦὩὩὠὩὠ(box.ScheduleId);
            if (schedule == null) return false;
            long shopEnd = 0;
            if (ὫὤὯὨὨὦὯὧὬὩὤ.ὧὠὩὤὩὣὣὣὡὭὧ(ὪὢὭὠὠὫὪὦὠὠὨ.EventShop))
            {
                EventScheduleDBInfo shop = ὩὧὤὣὢὧὪὩὧὥὨ.ὯὥὪὣὨὦὩὩὠὩὠ(ὫὤὯὨὨὦὯὧὬὩὤ.ὯὨὦὭὢὫὠὩὩὡὫ(ὪὢὭὠὠὫὪὦὠὠὨ.EventShop));
                if (shop != null) shopEnd = shop.EndDate;
            }
            if (shopEnd > schedule.EndDate) return false;
            why = "兑换" + HoursLeftText(hours) + "，活动商店也不比它晚结束";
            return true;
        }
        catch { return false; }
    }

    IEnumerator DailyEventExchange(DailyTask t)
    {
        if (!DailyFlag("eventExchange", true)) { t.Result = "终端设置里关了「活动兑换」（eventExchange），这次不兑"; yield break; }
        var run = new ExchangeRun();
        yield return RunEventExchange(t, run);
        if (run.Error != null) { t.State = "fail"; t.Result = run.Error; yield break; }
        string skippedNote = run.Skipped.Count > 0 ? "（另跳过 " + run.Skipped.Count + " 个：" + string.Join("；", run.Skipped.ToArray()) + "）" : "";
        if (run.Total > 0)
        {
            string text = SettleShort(SettleRewardText(run.Rewards), 160);
            string result = "兑换了 " + run.Total + " 次" + (run.Pages > 0 ? "（翻了 " + run.Pages + " 页）" : "") + (text != "" ? "：" + text : "");
            if (run.Failed) { t.State = "fail"; result += "；之后停下：" + string.Join("；", run.Endings.ToArray()); }
            t.Done = run.Total;
            t.Result = result + skippedNote;
            yield break;
        }
        if (run.Failed) { t.State = "fail"; t.Result = string.Join("；", run.Endings.ToArray()) + skippedNote; yield break; }
        if (run.Endings.Count == 0)
        {
            if (t.Result == "") t.Result = dailyStopAsked ? "已停止" : run.Skipped.Count > 0 ? "现在没有能自动兑换的活动兑换（" + string.Join("；", run.Skipped.ToArray()) + "）" : "现在没有开放的活动兑换";
            yield break;
        }
        // 只有全部兑完才记「今天已做过」；代币不够是「没有可做的」（0.6.3 前也记成已做过，看着像兑过了）
        if (run.AllSettled && run.AllExhausted && !dailyStopAsked) t.State = "already";
        t.Result = string.Join("；", run.Endings.ToArray()) + skippedNote;
    }

    // 需要兑换（0.6.11）：原「活动小游戏」「活动兑换（箱子）」合成一项。先玩（选项 eventSpendGames 打开才玩，默认关），再兑；两段结果拼在一起
    IEnumerator DailyEventSpend(DailyTask t)
    {
        var parts = new List<string>();
        int done = 0;
        bool failed = false, already = false;
        if (DailyFlag("eventSpendGames", true) && !dailyStopAsked)
        {
            yield return DailyEventMiniGames(t);
            done += t.Done;
            if (t.State == "fail") failed = true;
            if (t.State == "already") already = true;
            if (t.Result != "") parts.Add("小游戏：" + t.Result);
            t.State = ""; t.Result = ""; t.Done = 0;
        }
        if (!dailyStopAsked)
        {
            yield return DailyEventExchange(t);
            done += t.Done;
            if (t.State == "fail") failed = true;
            if (t.State == "already") already = true;
            if (t.Result != "") parts.Add(parts.Count > 0 ? "兑换：" + t.Result : t.Result);
        }
        t.Done = done;
        t.Result = string.Join("；", parts.ToArray());
        if (failed) t.State = "fail";
        else if (done > 0) t.State = "done";
        else t.State = already ? "already" : "";
    }

    // 把开放中的兑换逐个兑到代币不够或兑完；快结束的先兑
    IEnumerator RunEventExchange(DailyTask t, ExchangeRun run)
    {
        var scan = ReadExchangeBoxes();
        run.Skipped.AddRange(scan.Skipped);
        if (scan.Error != null) { run.Error = "读取活动兑换出错：" + scan.Error; yield break; }
        if (!run.Quiet) foreach (string line in scan.Skipped) DailyLog(t.Name + "：跳过——" + line);
        if (scan.Boxes.Count == 0) yield break;
        var boxes = scan.Boxes.OrderBy(b => ExchangeHoursLeft(b)).ToList();

        // 先让游戏刷新一次兑换进度（游戏登录时、钻石兑换界面打开时调用的同一个函数）；这个请求游戏不挂字节回调，
        // DailySend 只等 1.5 秒，所以另外等游戏自己的完成回调（最多 10 秒）。刷新失败就按游戏里现有的数据继续，服务器会再校验。
        // 同一轮一键日常只刷新一次（12-06 实机这一步等满 10 秒也没回调，收尾再兑时不重复等）。
        string callError = null;
        if (exchangeRefreshedRun != dailyStartedAt)
        {
            exchangeRefreshedRun = dailyStartedAt;
            bool infoBack = false, infoOk = false;
            string keep = t.Result;
            yield return DailySend(t, "刷新活动兑换进度", () =>
            {
                try
                {
                    ὩὧὤὣὢὧὪὩὧὥὨ.ὦὭὨὧὨὣὯὠὥὤὭ(delegate(bool ok)
                    {
                        try { infoOk = ok; } catch { }
                        infoBack = true;
                    });
                }
                catch (Exception error) { callError = error.Message; }
            }, true);
            float waitFrom = Time.realtimeSinceStartup;
            while (dailySent && !infoBack && Time.realtimeSinceStartup - waitFrom < 10f) yield return null;
            if (callError != null || !infoBack || !infoOk)
                DailyLog(t.Name + "：刷新兑换进度没成功（" + (callError ?? (infoBack ? "服务器拒绝" : "没等到回应")) + "），按游戏里现有的数据继续");
            t.Result = keep;   // 刷新请求被拒（soft）写的结果不算数
        }

        // 终端选项 exchangeAll（0.6.3，默认关）：代币全部换完——不给活动商店留代币，翻页 / 请求上限放宽到 200 页 / 1000 个
        bool exchangeAll = DailyFlag("exchangeAll", true);
        int maxRequests = exchangeAll ? 1000 : 80, maxPages = exchangeAll ? 200 : 20;
        var rewards = run.Rewards;
        var endings = run.Endings;
        bool failed = false;
        foreach (var box in boxes)
        {
            if (dailyStopAsked || failed) break;
            string label = "活动 " + box.EventId + "（" + box.CostName + "）";
            string lastDayWhy = "";
            bool lastDay = !exchangeAll && ExchangeLastDay(box, out lastDayWhy);
            var reserve = exchangeAll || lastDay ? new ShopReserve() : EventShopReserve(box);
            if (exchangeAll) DailyLog(t.Name + "：" + label + " 选项「代币全部换完」：不给活动商店留代币");
            if (lastDay && EventShopReserve(box).Coins > 0) DailyLog(t.Name + "：" + label + " 活动最后一天（" + lastDayWhy + "）：不再给活动商店留代币，全部兑掉");
            if (reserve.Coins > 0)
                DailyLog(t.Name + "：" + label + " 给活动商店留 " + reserve.Coins + " 代币（" + reserve.Items + " 件限购商品没买满，如" + reserve.First + "）");
            int boxCount = 0, boxPages = 0, guard = 0;
            string end = "";
            bool normalEnd = false, exhausted = false;
            while (true)
            {
                if (dailyStopAsked) { end = "已停止"; normalEnd = true; break; }
                if (++guard > maxRequests) { end = "一次最多 " + maxRequests + " 个请求，先停下"; normalEnd = true; break; }
                var page = ReadExchangePage(box);
                if (page.Error != null) { end = "读取进度出错：" + page.Error; break; }
                if (page.Items == 0) { end = "第 " + page.Page + " 页没有兑换项"; break; }
                // 能兑几次 = 可花的代币 ÷ 单次消耗；可花的 = 持有 − 给活动商店留的（商店不收这种代币时留量是 0，就是「持有 ÷ 单次消耗」）
                long spendable = Math.Max(0L, page.Have - reserve.Coins);
                long canPay = spendable / box.CostEach;
                string poorText = reserve.Coins > 0
                    ? "代币要留给活动商店（持有 " + page.Have + "，商店限购商品还要 " + reserve.Coins + "，一次兑换要 " + box.CostEach + "；如" + reserve.First + "）"
                    : "代币不够（持有 " + page.Have + "，一次要 " + box.CostEach + "）";
                if (page.Remain <= 0)
                {
                    if (!box.Repeatable) { end = "已经全部兑完"; normalEnd = true; exhausted = true; break; }
                    if (canPay <= 0) { end = "第 " + page.Page + " 页已兑完，" + poorText; normalEnd = true; break; }
                    if (boxPages >= maxPages) { end = "一次最多翻 " + maxPages + " 页，先停下"; normalEnd = true; break; }
                    // 本页兑空：翻下一页（与界面兑空后自动翻页调用的同一个函数）
                    int nsid = box.ScheduleId, neid = box.EventId;
                    bool nextBack = false, nextOk = false;
                    callError = null;
                    yield return DailySend(t, label + " 第 " + page.Page + " 页兑完，翻到下一页", () =>
                    {
                        try
                        {
                            ὩὧὤὣὢὧὪὩὧὥὨ.ὦὪὮὪὦὨὯὭὠὢὨ(nsid, neid, delegate(bool ok)
                            {
                                try { nextOk = ok; } catch { }
                                nextBack = true;
                            });
                        }
                        catch (Exception error) { callError = error.Message; }
                    });
                    if (callError != null) { end = "翻页出错：" + callError; failed = true; break; }
                    if (!dailySent) { end = "翻页时游戏没发请求"; break; }
                    if (!DailyOk()) { end = "翻页失败（" + (dailyReply == null ? "服务器没回应" : "服务器拒绝，错误 " + dailyReply.Error) + "）"; failed = true; break; }
                    var turned = ReadExchangePage(box);
                    if (turned.Error != null || turned.Page <= page.Page) { end = "翻页后页数没变（" + (nextBack ? (nextOk ? "游戏回调成功" : "游戏回调失败") : "没等到游戏回调") + "），先停下"; break; }
                    boxPages++;
                    DailyLog(t.Name + "：" + label + " 翻到第 " + turned.Page + " 页");
                    continue;
                }
                if (canPay <= 0) { end = poorText; normalEnd = true; break; }
                int count = (int)Math.Min((long)Math.Min(page.Remain, box.StepCap), canPay);
                int sid = box.ScheduleId, eid = box.EventId, n = count;
                bool back = false, backOk = false;
                List<ὣὦὭὠὥὯὨὧὬὦὯ> got = null;
                callError = null;
                yield return DailySend(t, label + " 第 " + page.Page + " 页兑换 " + n + " 次（花 " + (long)n * box.CostEach + "，本页剩 " + page.Remain + "）", () =>
                {
                    try
                    {
                        ὩὧὤὣὢὧὪὩὧὥὨ.ὢὧὡὢὡὯὥὮὧὮὠ(sid, n, eid, delegate(bool ok, List<ὣὦὭὠὥὯὨὧὬὦὯ> list)
                        {
                            try
                            {
                                backOk = ok;
                                if (list != null) got = new List<ὣὦὭὠὥὯὨὧὬὦὯ>(list);   // 游戏会在下一次兑换时清空这份清单，先复制
                            }
                            catch { }
                            back = true;
                        });
                    }
                    catch (Exception error) { callError = error.Message; }
                });
                if (callError != null) { end = "兑换出错：" + callError; failed = true; break; }
                if (!dailySent) { end = "兑换时游戏没发请求"; break; }
                if (!DailyOk()) { end = "兑换失败（" + (dailyReply == null ? "服务器没回应" : "服务器拒绝，错误 " + dailyReply.Error) + "）"; failed = true; break; }
                boxCount += n;
                if (got != null) rewards.AddRange(got);
                if (!back || !backOk) DailyLog(t.Name + "：" + label + " 兑换成功但没拿到游戏的奖励清单");
                // 防死循环：兑完进度必须往前走
                var after = ReadExchangePage(box);
                if (after.Error == null && after.Page == page.Page && after.Remain >= page.Remain) { end = "兑换后本页剩余次数没变，先停下"; break; }
            }
            run.Total += boxCount;
            run.Pages += boxPages;
            if (!normalEnd) run.AllSettled = false;
            if (!exhausted) run.AllExhausted = false;
            endings.Add(label + "：" + (boxCount > 0 ? "兑了 " + boxCount + " 次，" : "") + end);
            DailyLog(t.Name + "：" + label + " 兑了 " + boxCount + " 次" + (boxPages > 0 ? "，翻了 " + boxPages + " 页" : "") + "，" + end);
        }
        run.Failed = failed;
    }

    // ================= 活动商店免费商品 =================
    // 游戏界面：活动 → 兑换 → 商店页（EventCoinExchangeShopUI / EventCoinExchangeShopChargeScrollItem）。做法与界面一致：
    //   · 当期活动商店 = ὫὤὯὨὨὦὯὧὬὩὤ.ὬὢὨὥὦὪὨὫὫὣὮ / ὯὨὦὭὢὫὠὩὩὡὫ(ὪὢὭὠὠὫὪὦὠὠὨ.EventShop)（EventCoinExchangeUI.OpenCurrentSeason）
    //   · 商品 = ὡὥὤὭὥὨὣὪὫὬὪ.ὥὩὤὧὦὣὥὭὣὦὡ 里 EventShopTable.Id == 当期商店编号、在售卖时间内、阶梯商品按界面规则显示的
    //   · 购买 = ὡὥὤὭὥὨὣὪὫὬὪ.ὭὩὬὮὡὠὦὭὤὯὢ（EventCoinExchangeShopChargeScrollItem 1046 购买弹窗点「购买」后调用的同一个）
    // 往期商店（OpenPreviousSeason）不碰。

    // 价格类型（CashProductTable.PriceType，取值是物品类型 ὬὢὩὮὠὫὨὨὦὦὥ）黑名单：
    //   1 Cash（真钱）、2 Jewelry（付费钻）、3 FreeJewelry（免费钻）、20 Mileage、24 PayPVPTicket、38 RoguelikeTicketPaid、
    //   53 ColosseumTicketPaid、64 LocalMileage
    static readonly int[] EventShopBannedPrice = { 1, 2, 3, 20, 24, 38, 53, 64 };

    // 免费的判断依据（CashProductTable 字段）：
    //   · PriceType 不在黑名单里（PriceType==1 真钱、2 / 3 钻石永远排除）
    //   · 并且 PriceCount <= 0（标价数量为 0）。PriceType 是 0（Free）但 PriceCount > 0 这种说不清的也不拿。
    // 宁可漏拿不要误买：两个条件同时满足才算免费。
    static bool IsFreeShopPrice(CashProductTable row)
    {
        if (row == null) return false;
        if (row.PriceType == 1) return false;
        if (Array.IndexOf(EventShopBannedPrice, row.PriceType) >= 0) return false;
        return row.PriceCount <= 0;
    }

    // 阶梯商品（SaleGroup > 0）的显示规则，照抄 EventCoinExchangeShopUI 183–253：
    // 没买过的显示；没买满（或不限购类型）时，上一阶不存在或已买满才显示；买满的只在是最后一阶时显示（显示「已售罄」，不能买）
    static bool ShopStepShown(CashProductDBInfo product, CashProductTable row)
    {
        if (row.SaleGroup <= 0) return true;
        PurchaseCountDBInfo bought = ὡὥὤὭὥὨὣὪὫὬὪ.ὬὫὠὮὮὡὯὬὯὠὣ(product.GroupId, product.Id, product.SaleGroup);
        if (bought == null) return true;
        if (bought.Count < row.PurchaseLimitCount || row.PurchaseLimitType == 0)
        {
            List<CashProductTable> steps = ὭὮὬὦὬὧὮὢὤὥὨ.ὤὨὢὨὠὮὧὯὬὦὤ(product.GroupId, product.SaleGroup);
            CashProductTable previous = null;
            if (steps != null)
                foreach (var step in steps)
                    if (step != null && step.Id == row.Id - 1) { previous = step; break; }
            if (previous == null) return true;
            PurchaseCountDBInfo previousBought = ὡὥὤὭὥὨὣὪὫὬὪ.ὬὫὠὮὮὡὯὬὯὠὣ(previous.GroupId, previous.Id, previous.SaleGroup);
            return previousBought != null && previousBought.Count >= previous.PurchaseLimitCount;
        }
        return false;
    }

    sealed class FreePick { public int GroupId, Id, SaleGroup, Left; }

    sealed class FreeShopScan
    {
        public List<FreePick> Picks = new List<FreePick>();
        public int Free, SoldOut, Unlimited, Odd;
        public string Error;
    }

    static FreeShopScan ScanFreeShop(int shopEventId)
    {
        var scan = new FreeShopScan();
        List<CashProductDBInfo> all;
        EventShopTable shop;
        try { shop = ὫὢὢὡὧὡὦὢὮὨὧ.ὧὨὬὣὪὯὢὯὢὬὧ(shopEventId); }
        catch (Exception error) { scan.Error = error.Message; return scan; }
        if (shop == null) return scan;   // 界面（EventCoinExchangeShopUI）查不到商店行时也不列商品
        try { all = new List<CashProductDBInfo>(ὡὥὤὭὥὨὣὪὫὬὪ.ὥὩὤὧὦὣὥὭὣὦὡ); }
        catch (Exception error) { scan.Error = error.Message; return scan; }
        foreach (var product in all)
        {
            try
            {
                if (product == null) continue;
                if (product.GroupId != shop.ProductGroupId) continue;   // 不是这个活动商店的商品
                CashProductTable row = ὭὮὬὦὬὧὮὢὤὥὨ.ὢὫὨὯὦὬὫὯὣὠὢ(product.GroupId, product.Id, product.SaleGroup);
                if (row == null) continue;
                if (!ὡὥὤὭὥὨὣὪὫὬὪ.ὧὡὤὥὦὮὬὯὦὫὡ(row, product)) continue;   // 不在售卖时间内
                if (!ShopStepShown(product, row)) continue;
                if (!IsFreeShopPrice(row))
                {
                    if (row.PriceType == 0) scan.Odd++;   // 类型写着免费但标价不是 0：不拿
                    continue;
                }
                scan.Free++;
                if (row.PurchaseLimitCount <= 0) { scan.Unlimited++; continue; }   // 不限购的免费商品：不知道该拿几次，不拿
                PurchaseCountDBInfo bought = ὡὥὤὭὥὨὣὪὫὬὪ.ὬὫὠὮὮὡὯὬὯὠὣ(product.GroupId, product.Id, product.SaleGroup);
                int left = row.PurchaseLimitCount - (bought != null ? bought.Count : 0);
                if (left <= 0) { scan.SoldOut++; continue; }
                scan.Picks.Add(new FreePick { GroupId = product.GroupId, Id = product.Id, SaleGroup = product.SaleGroup, Left = left });
            }
            catch { }
        }
        return scan;
    }

    // 下单前用游戏里最新的数据再核一次：还是免费、还在售卖、还有剩余次数。返回剩余次数，不能买返回 0
    static int FreePickLeft(FreePick pick)
    {
        try
        {
            CashProductDBInfo product = null;
            foreach (var item in ὡὥὤὭὥὨὣὪὫὬὪ.ὥὩὤὧὦὣὥὭὣὦὡ)
                if (item != null && item.GroupId == pick.GroupId && item.Id == pick.Id && item.SaleGroup == pick.SaleGroup) { product = item; break; }
            if (product == null) return 0;
            CashProductTable row = ὭὮὬὦὬὧὮὢὤὥὨ.ὢὫὨὯὦὬὫὯὣὠὢ(pick.GroupId, pick.Id, pick.SaleGroup);
            if (!IsFreeShopPrice(row) || row.PurchaseLimitCount <= 0) return 0;
            if (!ὡὥὤὭὥὨὣὪὫὬὪ.ὧὡὤὥὦὮὬὯὦὫὡ(row, product)) return 0;
            PurchaseCountDBInfo bought = ὡὥὤὭὥὨὣὪὫὬὪ.ὬὫὠὮὮὡὯὬὯὠὣ(pick.GroupId, pick.Id, pick.SaleGroup);
            return Math.Max(0, row.PurchaseLimitCount - (bought != null ? bought.Count : 0));
        }
        catch { return 0; }
    }

    static string ShopBuyRewardText(byte[] data)
    {
        try
        {
            if (data == null) return "";
            CashShopBuyResponse response = CashShopBuyResponse.Parser.ParseFrom(data);
            return response == null ? "" : StatueRewardText(response.RewardInfoBundle);
        }
        catch { return ""; }
    }

    IEnumerator DailyEventShopFree(DailyTask t)
    {
        int shopEventId = 0, scheduleUid = 0;
        bool open = false;
        string readError = null;
        try
        {
            if (ὫὤὯὨὨὦὯὧὬὩὤ.ὧὠὩὤὩὣὣὣὡὭὧ(ὪὢὭὠὠὫὪὦὠὠὨ.EventShop))
            {
                shopEventId = ὫὤὯὨὨὦὯὧὬὩὤ.ὬὢὨὥὦὪὨὫὫὣὮ(ὪὢὭὠὠὫὪὦὠὠὨ.EventShop);
                scheduleUid = ὫὤὯὨὨὦὯὧὬὩὤ.ὯὨὦὭὢὫὠὩὩὡὫ(ὪὢὭὠὠὫὪὦὠὠὨ.EventShop);
                // 活动日程在开放时间内（与界面 CheckEventContentState 一样看日程的起止时间）
                open = shopEventId > 0 && scheduleUid > 0 && ὩὧὤὣὢὧὪὩὧὥὨ.ὬὦὦὫὩὪὥὢὯὦὩ(scheduleUid);
            }
        }
        catch (Exception error) { readError = error.Message; }
        if (readError != null) { t.State = "fail"; t.Result = "读取活动商店出错：" + readError; yield break; }
        if (!open) { t.Result = "现在没有开放的活动商店"; yield break; }

        // 先刷新商店数据（拿到服务器最新的已购次数，每日 / 每周限购会重置）
        string callError = null;
        yield return DailySend(t, "刷新商店", () =>
        {
            try { ὡὥὤὭὥὨὣὪὫὬὪ.ὥὭὤὤὠὦὦὠὤὯὡ(null, false); }
            catch (Exception error) { callError = error.Message; }
        }, true);
        if (callError != null || !DailyOk())
        {
            t.State = "fail";
            t.Result = "刷新商店没成功（" + (callError ?? (dailyReply == null ? "服务器没回应" : "服务器拒绝，错误 " + dailyReply.Error)) + "），没买";
            yield break;
        }

        var scan = ScanFreeShop(shopEventId);
        if (scan.Error != null) { t.State = "fail"; t.Result = "读取活动商店商品出错：" + scan.Error; yield break; }
        if (scan.Unlimited > 0) DailyLog(t.Name + "：有 " + scan.Unlimited + " 件不限购的免费商品，不自动拿");
        if (scan.Odd > 0) DailyLog(t.Name + "：有 " + scan.Odd + " 件价格类型写着免费但标价不是 0 的商品，不拿");
        if (scan.Picks.Count == 0)
        {
            if (scan.SoldOut > 0) { t.State = "already"; t.Result = "活动商店的免费商品已经领完（" + scan.SoldOut + " 件，按游戏里的已购次数）"; }
            else if (scan.Unlimited > 0) t.Result = "活动商店只有不限购的免费商品（" + scan.Unlimited + " 件），不自动拿";
            else t.Result = "活动商店里没有免费商品";
            yield break;
        }

        var texts = new List<string>();
        int bought = 0, requests = 0;
        bool failed = false;
        foreach (var pick in scan.Picks)
        {
            if (dailyStopAsked || failed) break;
            int times = Math.Min(pick.Left, 10);
            for (int i = 0; i < times; i++)
            {
                if (dailyStopAsked || ++requests > 30) break;
                if (FreePickLeft(pick) <= 0) { DailyLog(t.Name + "：商品 " + pick.GroupId + "-" + pick.Id + " 下单前复核：不再免费或已买满，不买"); break; }   // 下单前再核一次
                int g = pick.GroupId, id = pick.Id, sg = pick.SaleGroup, uid = scheduleUid;
                callError = null;
                yield return DailySend(t, "活动商店领免费商品 " + g + "-" + id, () =>
                {
                    try { ὡὥὤὭὥὨὣὪὫὬὪ.ὭὩὬὮὡὠὦὭὤὯὢ(g, id, sg, 1, uid); }
                    catch (Exception error) { callError = error.Message; }
                });
                if (callError != null) { t.State = "fail"; t.Result = "下单出错：" + callError; failed = true; break; }
                if (!dailySent) { DailyLog(t.Name + "：商品 " + g + "-" + id + " 游戏没发请求，跳过"); break; }
                if (!DailyOk()) { failed = true; break; }   // DailySend 已记 fail 和原因
                bought++;
                string reward = ShopBuyRewardText(dailyReply.Data);
                texts.Add(reward != "" ? reward : "商品 " + g + "-" + id);
            }
        }
        if (bought > 0)
        {
            string result = "领了 " + bought + " 件免费商品：" + SettleShort(string.Join("、", texts.ToArray()), 160);
            t.Done = bought;
            t.Result = failed ? result + "；之后停下：" + t.Result : result;
        }
        else if (!failed && t.Result == "")
            t.Result = dailyStopAsked ? "已停止" : "有 " + scan.Picks.Count + " 件免费商品，但下单前复核没通过或游戏没发购买请求（看 daily.log）";
    }
}
