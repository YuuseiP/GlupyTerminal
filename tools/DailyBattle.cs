using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 一键日常「自动打」：镜中之战（PVP）、黄金竞技场（Colosseum）。
// 用户要求（R7）：镜中之战和冒险航线不打就完不成通行证和每日任务，要自动打。
// 冒险航线（天空之路：哥布林遗迹 / 史莱姆王国 / 圣石洞穴）由已实现的「狩猎」项按每日结算扫荡（tools/DailySettleHunt.cs）；
// 0.6.0–0.6.2 另有一项「冒险航线任务检查」（skywayauto，写「游戏没有自动战斗、助手不代打」），和「狩猎」说法冲突，0.6.3 删掉。
//
// 反编译（客户端 A7041E00…，混淆名见下）查明的做法：
// - 镜中之战 / 黄金竞技场都用游戏自带的「后台自动战斗」（BackgroundBattleManager = ὤὢὣὤὧὪὩὨὫὯὧ）：
//   游戏的自动战斗设置弹窗打开「后台」开关后点确定，调的就是
//   ὤὢὣὤὧὪὩὨὫὯὧ.ὧὭὥὩὡὭὡὩὣὢὥ(模式, 场数, 加成, 成功回调)（ὤὢὣὤὧὪὩὨὫὯὧ.cs:302；
//   PVP 弹窗 BattleAutoSettingPopupUI.cs:268 传加速倍率（见下），竞技场弹窗 ColosseumBattleAutoSettingPopupUI.cs:170 传 0）。
//   它发 BackgroundBattleRunRequest（ὪὮὣὫὮὮὣὩὥὯὠ.cs:11378），服务器在后台打，客户端每隔设计表 BackGroundBattleTime 秒
//   自己发 BackgroundBattleStatusRequest 拿进度（ὤὢὣὤὧὪὩὨὫὯὧ.cs:579/601，回应里的扣票 DecreaseItemInfo 在 ὪὮὣὫὮὮὣὩὥὯὠ.cs:11399 记到本地）。
//   不进战斗场景、不出结算窗口；打完游戏自己刷新 PVP / 竞技场用户信息（ὤὢὣὤὧὪὩὨὫὯὧ.cs:655），大厅横幅留着「n/N」战报供玩家点开看。
//   这里只调用这同一个游戏函数（不切场景、不开弹窗），每秒读它的状态（ὮὣὦὩὢὪὮὮὭὮὩ，:464），要停时调游戏自己的取消（ὤὪὭὩὯὧὦὫὮὢὪ，:358）。
// - 镜中之战每场消耗（游戏弹窗的「加速」，BattleAutoSettingPopupUI.cs:267 / 350）：第三个参数是倍率 1..设计表 ApBoostMaxCount，
//   每场扣「倍率 × PvpUseCoinCount」张票（弹窗把选的倍率存在 PlayerPrefs「PVPBoostCount」，ὭὮὬὤὬὣὫὢὯὭὦ.ὡὨὬὡὥὣὭὧὮὯὧ）；
//   0.6.3 前这里写死 1。竞技场弹窗没有加速，固定传 0（ColosseumBattleAutoSettingPopupUI.cs:170）。
// - 场数：终端选项按模式分开（0.6.3 起；旧键 autoBattleMode 两边共用，没设新键时照旧读它）：
//   镜中之战 pvpMode / pvpCount / pvpBoost，黄金竞技场 colosseumMode / colosseumCount；
//   mode 0 = 只打够今天每日 / 每周任务要的场数（默认），1 = 免费票全部打完，2 = 自定义场数（count，仍不超过免费票够打的场数）。
// - 只用免费票：场数 ≤ 免费票 ÷（每场张数 × 倍率）（与弹窗「只用免费」相同的算法，QuickBattleUI.cs:188、BattleAutoSettingPopupUI.cs:363）；
//   开打前记下付费票数，一旦变少（服务器先扣了付费票）立刻取消。绝不买票、不刷新对手、不碰钻石。
// - 零头（0.0.1 之后）：按选项倍率打完一批，场数还没到、剩的免费票不够这个倍率一场但够 1 倍一场，就降到刚好够的倍率再开一批打一场；
//   开下一批前本地票数必须正好少了「打的场数 × 每场张数」，对不上就不开（免得照着没同步的票数开打、服务器扣付费票）。
// - 领奖后补打（0.0.1 之后，隐藏项 battlewrap，DailyBattleWrap）：自动打排在领任务奖励前面，之后任务 / 通行证 / 邮件还会发免费票
//   （12-09 实机：20 倍 × 2 场打完 40 → 0，领完奖励又冒出 10 张一直剩着）。「免费票全部打完」时邮件后面再补打一轮。
//   免费票只在每日重置时补满（客户端 ὫὢὠὬὢὦὮὩὧὤὮ 的补充时间是 GetRemainDayResetMiliseconds），白天多出来的只能是奖励发的。
// - 输赢不管（0.6.5 起，用户 12-06：PVP 输了很正常）：0.6.0–0.6.4「输一场就停」已删。
// - 兜底（用户 12-06 定）：一轮最多镜中之战 40 场、黄金竞技场 100 场（BattleMaxPvp / BattleMaxColosseum，场数先按它封顶，
//   游戏报的总场数或已打场数超过也立刻取消）；开打后每秒核对付费票、付费 / 免费钻石不能少，免费票扣的不能超过「场数 × 每场张数」，
//   付费票连续 10 秒读不到就当监控失效取消；取消没生效每 10 秒重发、60 秒后放弃等待并标失败。
//   动了付费资源时结果标失败并写醒目提醒（DailyTask.Alert），终端和 F10 都会粉紫色单独显示。
// 未实机验证：后台战斗从大厅直接开服务器认不认、算不算每日 / 通行证任务，要看第一次实跑的 daily.log。
// 并行（0.0.5 之后，主人 12-11：PVP 打的时候要能继续做别的）：第 1–6 步（赛季、编队、任务、倍率、票数）仍在一键日常里做；
//   之后建一个 BgJob，第 7–10 步（开打、盯进度、零头再开一批、汇总、刷新任务）交给单独的协程 BgJobDriver。
//   服务器接受第一批后，这一项在列表里变成 bg（后台进行中），一键日常接着做下一项；
//   领任务 / 成就 / 通行证奖励、活动收尾、补打、今天还剩（DailyRunner.BattleAfterIds）开始前等它打完（只在整轮里等）。
//   一轮做完时还在打的，一轮先结束（玩家可以单项执行别的），打完由协程自己写结果和 daily-done.json。
//   两个协程共用一套请求记录，所以发请求走网络通道锁（DailyRunner.NetLock）；取消不排队：锁被一键日常占着时直接调游戏的取消、不等回应。
//   镜中之战和竞技场可以同时开（客户端的后台战斗状态按模式分开存，ὤὢὣὤὧὪὩὨὫὯὧ.cs:301–315）；服务器若拒绝同时打两种，
//   第一批被拒的那个等另一种打完、免费票没变再开一次。服务器认不认同时打两种未实机验证。
public sealed partial class GearAssistant
{
    // 读到的后台战斗状态（游戏结构 ὤὢὣὤὧὪὩὨὫὯὧ.ὫὥὩὬὦὣὥὧὩὭὬ 的拷贝）
    sealed class BgBattleSnap
    {
        public bool Exists, Error, Stopped, Cancelling, HasStatus, Unconfirmed;
        public string Process = "", State = "";
        public int Total, Completed, Win, Lose, StartVp, UpdatedVp;
    }

    // 一轮后台战斗（一个模式）：第 1–6 步在一键日常里算好放进来，第 7–10 步由 BgJobDriver 协程在 Work 上做，打完抄回 Shown
    sealed class BgJob
    {
        public Define_BattleModeType Mode;
        public DailyTask Shown;           // 列表里那一行（补打时是 DailyBattleWrap 的临时项）
        public DailyTask Work;            // 协程私有的副本：发请求、写结果都在它上面，打完再抄到 Shown（免得半路的失败状态闪到列表上）
        public bool TopUp;                // 领奖后补打（DailyBattleWrap 调的，不转后台、不看任务）
        public bool Started;              // 第一批有了着落：服务器接受了，或要等另一种打完再开
        public bool Detached;             // 已转到后台：一键日常不等它，接着做下一项
        public bool Finished;
        public string RunId = "";        // 开打时那一轮一键日常的编号：打完后回报表里更新那一项
        public bool StopAsked;            // 玩家 / 终端要取消这一轮（F7、顶部「中断」、它那一行的「中断」）
        public string StopWhy = "";
        public string ModeName = "", ModeText = "", BriefText = "";
        public int AutoMode, Cap, Target, Count, BatchBoost, Boost, PerBattle;
        public long Free, Paid, Jewel, FreeJewel;
        public bool Unlimited;
        public ὬὢὩὮὠὫὨὨὦὦὥ FreeType, PaidType;
        public List<MissionRow> Counted = new List<MissionRow>();

        // 「黄金竞技场 37/100 场，预计 22:05 打完」
        public string Brief() { return ModeName + " " + (BriefText != "" ? BriefText : "准备开打"); }
    }

    readonly List<BgJob> bgJobs = new List<BgJob>();

    bool BgAny() { return bgJobs.Count > 0; }

    // 这一行是不是正在后台打（已转到后台的那一轮）
    BgJob BgJobShown(DailyTask task)
    {
        foreach (var job in bgJobs) if (job.Shown == task && job.Detached) return job;
        return null;
    }

    string BgBriefAll()
    {
        return bgJobs.Count == 0 ? "" : string.Join("；", bgJobs.Select(job => job.Brief()).ToArray());
    }

    void BgStop(BgJob job, string why)
    {
        if (job.StopAsked) return;
        job.StopAsked = true;
        job.StopWhy = why;
        DailyLog(job.Work.Name + "：" + why + "，取消剩下的后台战斗");
    }

    void BgStopAll(string why)
    {
        foreach (var job in bgJobs.ToList()) BgStop(job, why);
    }

    // daily-status.json 的 background：还在打的每一轮
    JArray BgStatusJson()
    {
        var list = new JArray();
        foreach (var job in bgJobs)
            list.Add(J("id", job.Shown.Id, "name", job.Shown.Name, "brief", job.Brief(), "live", job.Work.Live == "" ? null : job.Work.Live,
                "detached", job.Detached, "stopping", job.StopAsked));
        return list;
    }

    IEnumerator DailyPvpAuto(DailyTask t)
    {
        return DailyBackgroundBattle(t, Define_BattleModeType.Pvp, false);
    }

    IEnumerator DailyColosseumAuto(DailyTask t)
    {
        return DailyBackgroundBattle(t, Define_BattleModeType.Colosseum, false);
    }

    // 一批后台战斗（调一次游戏的「开始」、等它打完）的经过。一轮自动打可能开好几批，见 BgJobRun
    sealed class BgBatch
    {
        public int Count, Boost, PerRun, CapLeft;
        public long FreeBefore;
        public bool Accepted, Stalled, PaidUsed, CancelFailed, LostTrack, CancelGaveUp;
        public bool Sent;                 // 游戏发出了开始请求（没发 = 游戏自己判断条件不满足）
        public bool ServerRejected;       // 服务器明确回了错误码（不是超时）
        public string StopWhy = "", StartError = "";
        public BgBattleSnap Last = new BgBattleSnap();

        // 正常打完：没被取消 / 中断 / 超时，要的场数都打完了；只有这样才接着开下一批
        public bool Clean
        {
            get
            {
                return Accepted && StopWhy == "" && !Stalled && !PaidUsed && !CancelFailed && !LostTrack
                    && Last.State != Define_BackgroundBattleStateType.BbstInterrupted.ToString()
                    && Last.Completed >= Count;
            }
        }
    }

    // 一轮最多开几批：第 1 批按选项倍率打，第 2 批把不够一场的零头降倍率打掉；留一批余量给打的时候新到的票
    const int BattleMaxBatches = 3;

    // ================= 镜中之战 / 黄金竞技场：游戏自带的后台自动战斗 =================

    // topUp = 「自动打补打」（DailyBattleWrap）调的：一键日常领完任务 / 通行证 / 邮件后补打新到的免费票，不看也不刷新任务，打完才返回
    IEnumerator DailyBackgroundBattle(DailyTask t, Define_BattleModeType mode, bool topUp)
    {
        bool pvp = mode == Define_BattleModeType.Pvp;
        string modeName = pvp ? "镜中之战" : "黄金竞技场";
        int autoMode = DailyOption(pvp ? "pvpMode" : "colosseumMode", DailyOption("autoBattleMode", 1));
        if (autoMode < 0 || autoMode > 2) autoMode = 0;
        int cap = pvp ? BattleMaxPvp : BattleMaxColosseum;
        int custom = Math.Max(1, Math.Min(DailyOption(pvp ? "pvpCount" : "colosseumCount", BattleCountDefault), cap));
        string modeText = autoMode == 1 ? "免费票全部打完" : autoMode == 2 ? "自定义 " + custom + " 场" : "只打任务要的场数";

        // 0. 助手自己上一次开的这个模式还在后台打（上一轮转到后台、还没打完）：不另开
        var mine = bgJobs.FirstOrDefault(other => other.Mode == mode);
        if (mine != null) { t.State = "none"; t.Result = "助手上一次开的" + modeName + "后台战斗还在打（" + mine.Brief() + "），这次不另开"; yield break; }

        t.Live = "检查赛季、编队和今天的任务…";
        // 1. 赛季：与大厅点「自动战斗」前的检查相同，只有赛季中才能打（BattleUIComponent_PVPInfoDefaultUI.cs:166）
        string season = BattleSeasonBlock(pvp ? ὦὩὤὭὯὭὭὨὦὫὭ.Pvp : ὦὩὤὭὯὭὭὨὦὫὭ.Colosseum);
        if (season != "") { t.Result = modeName + season + "，现在不能打"; yield break; }
        dailyBattleInfo = DailyBattleInfo() ?? dailyBattleInfo;

        // 2. 游戏里已经有一轮后台战斗（玩家自己开的或上次没打完）就不另开
        var before = BgRead(mode);
        if (before.Error) { t.State = "fail"; t.Result = "读不到游戏的后台战斗状态（游戏更新后要重新核对）"; yield break; }
        if (before.Exists && !before.Stopped)
        {
            t.State = "none";
            t.Result = "游戏里已经有一轮后台自动战斗在跑（" + before.Completed + "/" + before.Total + "，" + before.Process + "），这次不另开";
            yield break;
        }

        // 3. 编队：与进玩法时游戏拉的相同；没设编队服务器会拒绝，先在这里挡住
        if (pvp)
        {
            yield return DailySend(t, "读取镜中之战进攻编队", delegate { ὭὮὬὤὬὣὫὢὯὭὦ.ὯὦὬὥὬὧὪὫὩὧὢ(delegate { }); }, true);
            if (!DailyOk()) { t.State = "fail"; t.Result = "读不到镜中之战进攻编队（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）"; yield break; }
            int members = BattleDeckMembers(true);
            if (members < 0) { t.State = "fail"; t.Result = "读进攻编队出错（游戏更新后要重新核对）"; yield break; }
            if (members == 0) { t.State = "none"; t.Result = "镜中之战还没设置进攻编队：先在游戏里设好再自动打"; yield break; }
            DailyLog(t.Name + "：进攻编队 " + members + " 人");
        }
        else
        {
            // 竞技场用户信息登录时就拉过，这里再拉一次（回应只更新静态数据，ὮὠὠὡὧὮὬὥὠὨὮ.cs:691）防赛季刚换
            yield return DailySend(t, "刷新黄金竞技场信息", delegate { ὮὠὠὡὧὮὬὥὠὨὮ.ὣὢὢὭὪὥὪὮὣὬὡ(delegate { }, false); }, true);
            yield return DailySend(t, "读取黄金竞技场编队", delegate { ὮὠὠὡὧὮὬὥὠὨὮ.ὥὧὯὢὠὩὩὯὡὥὮ(delegate { }, false); }, true);
            if (!DailyOk()) { t.State = "fail"; t.Result = "读不到黄金竞技场编队（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）"; yield break; }
            int members = BattleDeckMembers(false);
            if (members < 0) { t.State = "fail"; t.Result = "读竞技场编队出错（游戏更新后要重新核对）"; yield break; }
            // 大厅自己的检查：编队为空提示 360089（PVPColosseumLobbyUI.cs:509）
            if (members == 0) { t.State = "none"; t.Result = "黄金竞技场还没设置编队：先在游戏里设好再自动打"; yield break; }
            DailyLog(t.Name + "：竞技场编队 " + members + " 人");
        }

        // 4. 任务：模式 0 只打够每日 / 每周（通行证经验来自这两页）任务还差的场数（补打只在「免费票全部打完」时做，不看任务）
        var counted = new List<MissionRow>();
        int need = 1;
        if (!topUp)
        {
            yield return DailySend(t, "刷新任务", delegate { ὣὬὭὧὯὨὤὫὮὤὤ.ὪὧὥὧὠὡὫὮὮὭὧ(true, null, false); }, true);
            bool missionsOk = DailyOk();
            if (missionsOk) counted = BattleMissionRows(t, mode);
            if (!missionsOk) DailyLog(t.Name + "：任务没刷新到，算不出还差几场，按 1 场算");
            else if (counted.Count == 0) DailyLog(t.Name + "：今天的每日 / 每周任务里没找到" + modeName + "的场数任务，按 1 场算");
            else
            {
                need = BattleNeed(counted);
                DailyLog(t.Name + "：相关任务 " + string.Join("、", counted.Select(row => row.Text).ToArray()) + "，还差 " + need + " 场");
            }
            if (autoMode == 0 && missionsOk && counted.Count > 0 && need == 0)
            {
                t.State = "already";
                t.Result = "今天的" + modeName + "任务已做完：" + string.Join("、", counted.Select(row => row.Text).ToArray());
                yield break;
            }
        }

        // 5. 每场消耗：镜中之战按选项 pvpBoost 的倍率（游戏弹窗「加速」），竞技场没有加速
        int boost = 0, boostMax = 1;
        if (pvp)
        {
            boostMax = BattlePvpBoostMax();
            if (boostMax <= 0) boostMax = 1;
            int want = DailyOption("pvpBoost", 20); // 12-09 起默认 20 倍（作者在用的），超过游戏上限按上限
            bool followGame = want <= 0;
            if (followGame) want = BattlePvpBoostGame();
            boost = Math.Max(1, Math.Min(want, boostMax));
            if (followGame) DailyLog(t.Name + "：每场消耗跟游戏弹窗上次设的一样：" + boost + " 倍");
            else if (boost != want) DailyLog(t.Name + "：选项要每场 " + want + " 倍，游戏上限 " + boostMax + " 倍，按 " + boost + " 倍打");
        }

        // 6. 免费票：场数 ≤ 免费票 ÷（每场张数 × 倍率）；付费票一张都不用
        var freeType = pvp ? ὬὢὩὮὠὫὨὨὦὦὥ.FreePVPTicket : ὬὢὩὮὠὫὨὨὦὦὥ.ColosseumTicketFree;
        var paidType = pvp ? ὬὢὩὮὠὫὨὨὦὦὥ.PayPVPTicket : ὬὢὩὮὠὫὨὨὦὦὥ.ColosseumTicketPaid;
        long free = BattleTickets(freeType), paid = BattleTickets(paidType);
        int perBattle = pvp ? BattlePvpTicketsPerBattle() : 1;
        bool unlimited = !pvp && BattleColosseumUnlimited();
        if (free < 0 || paid < 0 || perBattle <= 0) { t.State = "fail"; t.Result = "读不到门票数（游戏更新后要重新核对）"; yield break; }
        int perRun = perBattle * Math.Max(1, boost);   // 按选项倍率每场扣的免费票
        // 这一轮要打的场数：免费票全部打完 = 兜底上限（实际受免费票限制），自定义 = 自定义场数，只打任务 = 还差的场数；
        // 竞技场本赛季不限次数（不扣票）时「全部打完」没有尽头，按任务场数算
        int target = autoMode == 1 ? cap : autoMode == 2 ? custom : need;
        if (unlimited && autoMode == 1) target = need;
        long freeBattles = free / perRun;
        if (target > cap) { DailyLog(t.Name + "：要打 " + target + " 场，超过兜底上限 " + cap + " 场，只打 " + cap + " 场"); target = cap; }
        else if (!unlimited && autoMode == 1 && freeBattles > cap) DailyLog(t.Name + "：免费票够打 " + freeBattles + " 场，超过兜底上限 " + cap + " 场，只打 " + cap + " 场");
        int count, batchBoost;
        if (unlimited) { count = target; batchBoost = boost; }
        else BattlePlanBatch(free, perBattle, boost, target, out count, out batchBoost);
        // 开打前记下付费 / 免费钻石：后台战斗不该动它们，少了就取消
        long jewel = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.Jewelry), freeJewel = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.FreeJewelry);
        string costText = pvp ? BattleCostText(perBattle, count > 0 ? batchBoost : boost) : "每场 " + perBattle + " 张";
        string ticketText = unlimited ? "本赛季不限次数" : "免费票 " + free + " 张，" + costText + "，付费票 " + paid + " 张不用";
        if (count <= 0)
        {
            t.State = "none";
            t.Result = "免费票不够打一场（" + ticketText + "）";
            yield break;
        }
        if (!unlimited && batchBoost < boost)
            DailyLog(t.Name + "：免费票 " + free + " 张不够每场 " + boost + " 倍（" + perRun + " 张），这一场降到 " + batchBoost + " 倍把它用完");
        else if (!unlimited && autoMode == 2 && custom > count)
            DailyLog(t.Name + "：自定义 " + custom + " 场，免费票按每场 " + perRun + " 张只够 " + count + " 场，先打 " + count + " 场" + (boost > 1 ? "，剩下不够一场的零头再降倍率打" : ""));
        DailyLog(t.Name + "：准备后台自动战斗 " + count + " 场（模式 " + autoMode + "：" + modeText + "；" + ticketText + "）");

        // 7–10 交给单独的协程：开打、盯进度、零头再开一批、汇总。这里等第一批有了着落
        var job = new BgJob
        {
            Mode = mode, Shown = t, TopUp = topUp, RunId = dailyRunId, ModeName = modeName, ModeText = modeText,
            AutoMode = autoMode, Cap = cap, Target = target, Count = count, BatchBoost = batchBoost, Boost = boost, PerBattle = perBattle,
            Free = free, Paid = paid, Jewel = jewel, FreeJewel = freeJewel, Unlimited = unlimited, FreeType = freeType, PaidType = paidType, Counted = counted,
            Work = new DailyTask { Id = t.Id, Group = t.Group, Name = t.Name, State = "run" }
        };
        bgJobs.Add(job);
        NetWrapUpdate();
        StartCoroutine(BgJobDriver(job));
        while (!job.Started && !job.Finished)
        {
            if (dailyStopAsked) BgStop(job, "玩家要求停止");
            t.Live = job.Work.Live;
            yield return null;
        }
        if (!job.Finished && !topUp)
        {
            // 转到后台：这一行显示「后台进行中」和实时进度，一键日常接着做下一项（领任务奖励前等它打完，见 DailyRunner.BattleAfterIds）
            job.Detached = true;
            t.State = "bg";
            t.Live = job.Work.Live;
            DailyLog(t.Name + "：后台战斗已开打，转到后台盯着，一键日常接着做下一项（领任务奖励前会等它打完）");
            yield break;
        }
        // 补打（或第一批就没开成）：等它结束，结果由 BgJobFinish 抄到 t
        while (!job.Finished)
        {
            if (dailyStopAsked) BgStop(job, "玩家要求停止");
            t.Live = job.Work.Live;
            yield return new WaitForSecondsRealtime(0.5f);
        }
    }

    // 后台战斗协程：和 DailyDriver 一样就地展开嵌套的 IEnumerator（DailySendCore 的结果要在同一帧里读），异常在这里接住
    IEnumerator BgJobDriver(BgJob job)
    {
        var stack = new Stack<IEnumerator>();
        stack.Push(BgJobRun(job));
        string lost = "";
        while (stack.Count > 0)
        {
            var top = stack.Peek();
            bool more;
            try { more = top.MoveNext(); }
            catch (Exception error) { DailyFail(job.Work, error); break; }
            if (!more) { stack.Pop(); continue; }
            var inner = top.Current as IEnumerator;
            if (inner != null) { stack.Push(inner); continue; }
            if (job.Shown.State == "bg") job.Shown.Live = job.Work.Live;
            yield return top.Current;
            // 后台战斗不管「正在战斗」（PVP 界面也会触发）和别的一键操作，只在游戏数据没了（断线 / 回标题）时停下不盯
            if (!gameReady) { lost = NetLost() ? NetWhy() : "游戏数据没载入（断线或在标题画面）"; break; }
        }
        BgJobFinish(job, lost);
    }

    // 协程结束（打完、出错、停下不盯）：结果抄回列表那一行；转到后台的那一轮由这里记 daily-done.json 和日志（一键日常已经不等它了）
    void BgJobFinish(BgJob job, string lost)
    {
        var w = job.Work;
        var s = job.Shown;
        NetUnlock(job);
        string banner = "去大厅" + job.ModeName + "横幅看结果";
        if (lost != "")
        {
            w.State = "fail";
            w.Result = "中途停下：" + lost + (job.Started ? "；后台战斗不受影响，还在服务器上继续" + (w.Live != "" ? "（停下时：" + w.Live + "）" : "") + "，" + banner : "");
        }
        else if (w.State == "fail" && w.Result.StartsWith("出错：") && job.Started) w.Result += "；后台战斗可能还在服务器上继续，" + banner;
        else if (w.State == "run") { w.State = w.Done > 0 ? "done" : "none"; if (w.Result == "") w.Result = w.Done > 0 ? "完成" : "没有可做的"; }
        s.State = w.State;
        s.Result = w.Result;
        s.Alert = w.Alert;
        s.Done = w.Done;
        s.Live = "";
        job.Finished = true;
        bgJobs.Remove(job);
        if (job.Detached || !dailyRunning)
        {
            // 转到后台的、或一键日常已经结束没人等的（例如补打途中被停下）：这里记结果和日志
            if (s.State == "done" && job.Detached) RememberDailyDone(s);
            DailyLog(s.Name + "：" + s.Result);
            if (!job.TopUp) DailyReportBg(job.RunId, s);
            if (!dailyRunning)
            {
                dailyStatus = s.Name + (s.State == "fail" ? "（后台）失败：" : "（后台）打完了：") + s.Result;
                if (s.State == "fail") dailyLevel = Math.Max(dailyLevel, 1);
                dailyEndedAt = DateTime.Now;
            }
        }
        NetWrapUpdate();
        if (!dailyRunning && netLockOwner == null) { netWaitKind = null; netArmed = false; netCollect = false; }
        nextDailyStatus = 0f;
    }

    // 第 7–10 步：在 job.Work 上做，发请求都用 DailySendCore + 自己的 SendResult（不碰一键日常的 dailySent / dailyReply）
    IEnumerator BgJobRun(BgJob job)
    {
        var t = job.Work;
        var mode = job.Mode;
        string modeName = job.ModeName;
        int cap = job.Cap, target = job.Target, count = job.Count, batchBoost = job.BatchBoost, boost = job.Boost, perBattle = job.PerBattle;
        long free = job.Free, paid = job.Paid, jewel = job.Jewel, freeJewel = job.FreeJewel;
        bool unlimited = job.Unlimited, topUp = job.TopUp;
        var freeType = job.FreeType;
        var paidType = job.PaidType;
        var counted = job.Counted;

        // 7–8. 开打并等它打完。打完一批、场数还没到、剩的免费票还够 1 倍一场，就按剩的票再开一批：
        // 选项倍率下不够一场的零头降倍率打掉（12-09 实机：每场 20 倍，多出来不够 20 张的票原样剩着）
        var batches = new List<BgBatch>();
        int played = 0;
        long freeLeft = free;
        bool retried = false;
        while (true)
        {
            var b = new BgBatch { Count = count, Boost = batchBoost, PerRun = perBattle * Math.Max(1, batchBoost), FreeBefore = freeLeft, CapLeft = cap - played };
            batches.Add(b);
            t.Live = (batches.Count > 1 ? "第 " + batches.Count + " 批：" : "") + "开始后台自动战斗 " + count + " 场" + (batchBoost > 1 ? "（每场加速 " + batchBoost + " 倍）" : "") + "，等服务器接受…";
            yield return BgRunBatch(job, b, batches.Count, paid, jewel, freeJewel);
            if (!b.Accepted && batches.Count == 1 && b.ServerRejected && !retried && !job.StopAsked && bgJobs.Any(other => other != job))
            {
                // 服务器拒绝了第一批，而另一种模式正在后台打：多半是不让同时打两种。等它打完、免费票没变再开一次
                retried = true;
                string others = string.Join("、", bgJobs.Where(other => other != job).Select(other => other.ModeName).ToArray());
                DailyLog(t.Name + "：服务器拒绝开始（" + b.StartError + "），" + others + "正在后台打，可能不让同时打两种：等它打完再开一次");
                job.Started = true;   // 一键日常不必等它，先转到后台
                while (bgJobs.Any(other => other != job) && !job.StopAsked)
                {
                    t.Live = "等" + others + "后台打完再开（服务器拒绝同时开：" + b.StartError + "）";
                    job.BriefText = "等" + others + "打完再开";
                    yield return new WaitForSecondsRealtime(1f);
                }
                if (job.StopAsked) { b.StartError += "；等的时候被取消了，没再开"; break; }
                long now = BattleTickets(freeType);
                if (now != free) { b.StartError += "；等完后免费票 " + free + " → " + now + "，和开打前对不上，不再开"; break; }
                DailyLog(t.Name + "：" + others + "打完了，免费票还是 " + free + " 张，再开一次");
                batches.Clear();
                continue;
            }
            if (!b.Accepted)
            {
                // 开不成：服务器拒绝 / 超时算一次拒绝（整轮 3 次停下，与 DailySend 相同）；第二批起结果标失败、写明原因
                if (b.Sent) dailyRejects++;
                if (batches.Count > 1) { t.State = "fail"; t.Result = b.StartError; }
                break;
            }
            played += b.Last.Completed;
            yield return new WaitForSecondsRealtime(1.5f);   // 等游戏打完后自己发的用户信息刷新回来，再读剩的票、刷新任务
            if (!b.Clean || unlimited || job.StopAsked || batches.Count >= BattleMaxBatches) break;
            long freeWas = freeLeft;
            freeLeft = BattleTickets(freeType);
            if (freeLeft < 0) break;
            // 本地票数要和这批扣的对得上（打几场 × 每场张数）才信它再开：对不上说明本地还没跟服务器同步，
            // 照着多出来的票开打，服务器会先扣付费票
            long expected = (long)b.Last.Completed * b.PerRun;
            if (freeWas - freeLeft != expected)
            {
                DailyLog(t.Name + "：免费票 " + freeWas + " → " + freeLeft + "，和这批该扣的 " + expected + " 张对不上，不再开下一批");
                break;
            }
            BattlePlanBatch(freeLeft, perBattle, boost, target - played, out count, out batchBoost);
            if (count <= 0) break;
            DailyLog(t.Name + "：还剩免费票 " + freeLeft + " 张，再开一批 " + count + " 场（" + BattleCostText(perBattle, batchBoost) + "）");
        }
        job.Started = true;

        var first = batches[0];
        if (!first.Accepted)
        {
            if (job.StopAsked) { t.State = "none"; t.Result = "没开打就取消了：" + first.StartError; }
            else { t.State = "fail"; t.Result = first.StartError; }
            yield break;
        }
        t.Live = "打完了，核对票数和任务…";
        job.BriefText = "打完了，核对票数和任务";

        // 9. 结果：胜负、VP、票数，再刷新任务看服务器计没计数
        var ran = batches.Where(x => x.Accepted).ToList();
        var lastBatch = ran[ran.Count - 1];
        int completed = ran.Sum(x => x.Last.Completed), total = ran.Sum(x => x.Last.Total);
        int win = ran.Sum(x => x.Last.Win), lose = ran.Sum(x => x.Last.Lose);
        string stopWhy = string.Join("；", ran.Where(x => x.StopWhy != "").Select(x => x.StopWhy).ToArray());
        bool stalled = ran.Any(x => x.Stalled), cancelFailed = ran.Any(x => x.CancelFailed);
        bool lostTrack = ran.Any(x => x.LostTrack), cancelGaveUp = ran.Any(x => x.CancelGaveUp);
        bool paidUsed = ran.Any(x => x.PaidUsed);
        long paidAfter = BattleTickets(paidType), freeAfter = BattleTickets(freeType);
        long jewelAfter = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.Jewelry), freeJewelAfter = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.FreeJewelry);
        dailyBattleInfo = DailyBattleInfo() ?? dailyBattleInfo;
        if (paidAfter >= 0 && paidAfter < paid) paidUsed = true;
        bool jewelUsed = (jewel >= 0 && jewelAfter >= 0 && jewelAfter < jewel) || (freeJewel >= 0 && freeJewelAfter >= 0 && freeJewelAfter < freeJewel);
        if (jewelUsed) paidUsed = true;
        string summary = "后台打了 " + completed + "/" + total + " 场" + BattleBoostText(ran) + "：胜 " + win + " 负 " + lose;
        int startVp = ran[0].Last.StartVp, endVp = 0;
        foreach (var x in ran) if (x.Last.UpdatedVp != 0) endVp = x.Last.UpdatedVp;
        if (startVp != 0 || endVp != 0) summary += "，积分 " + startVp + " → " + endVp;
        if (!unlimited) summary += "，免费票 " + free + " → " + freeAfter;
        if (lastBatch.Last.State == Define_BackgroundBattleStateType.BbstInterrupted.ToString() && stopWhy == "") summary += "（服务器中断了这轮后台战斗）";
        if (retried) summary += "（服务器不让同时开，等另一种打完才开的）";
        string laterStartError = "";
        for (int i = 1; i < batches.Count; i++)
            if (!batches[i].Accepted) { laterStartError = batches[i].StartError; summary += "（第 " + (i + 1) + " 批没开成：" + laterStartError + "）"; }
        DailyLog(t.Name + "：" + summary + (lostTrack ? "（游戏的后台战斗记录没了，多半是赛季到点）" : ""));

        string missionText = "";
        if (!topUp)
        {
            var refreshed = new SendResult();
            yield return DailySendCore(t, "刷新任务", delegate { ὣὬὭὧὯὨὤὫὮὤὤ.ὪὧὥὧὠὡὫὮὮὭὧ(true, null, false); }, true, refreshed);
            if (refreshed.Ok)
            {
                var after = BattleMissionRows(t, mode);
                if (after.Count > 0)
                {
                    missionText = "任务 " + string.Join("、", after.Select(row => row.Text).ToArray());
                    bool moved = after.Any(row => row.Done || counted.Any(old => old.Table.Id == row.Table.Id && row.Value > old.Value));
                    if (completed > 0 && counted.Count > 0 && !moved) missionText += "（服务器没给任务计数：后台战斗可能不算任务，要实机确认）";
                }
            }
        }

        // 10. 定状态
        string text = summary + (missionText != "" ? "；" + missionText : "") + (stopWhy != "" ? "；" + stopWhy : "");
        if (paidUsed)
        {
            t.State = "fail";
            string spent = (paidAfter >= 0 && paidAfter < paid ? "付费票少了 " + (paid - paidAfter) + " 张" : "")
                + (jewelUsed ? (paidAfter >= 0 && paidAfter < paid ? "、" : "") + "钻石少了（付费 " + jewel + " → " + jewelAfter + "，免费 " + freeJewel + " → " + freeJewelAfter + "）" : "");
            if (spent == "") spent = "后台战斗中途发现付费资源变少";
            t.Result = spent + "（已取消剩下的）：" + text;
            t.Alert = modeName + "后台战斗动了付费资源：" + spent + "。已取消；去大厅" + modeName + "横幅和背包核对";
        }
        else if (lostTrack && completed == 0)
        {
            t.State = "fail";
            t.Result = "开打后读不到游戏的后台战斗记录（赛季到点或游戏更新）：去大厅" + modeName + "横幅看";
        }
        else if (stalled || cancelFailed)
        {
            t.State = "fail";
            t.Result = (cancelGaveUp ? "取消 60 秒后还没停下" : stalled ? "超时停下" : "取消失败") + "：" + text + "；后台战斗可能还在服务器上跑，去大厅" + modeName + "横幅看";
            if (cancelGaveUp || cancelFailed) t.Alert = modeName + "后台战斗没能确认停下（" + stopWhy + "）：可能还在服务器上跑，去大厅" + modeName + "横幅手动停";
        }
        else if (completed > 0)
        {
            // 后面一批被服务器拒绝时上面已标失败、写了原因，原因也在 summary 里了，不重复
            if (t.State == "fail") t.Result = (t.Result != "" && t.Result != laterStartError ? t.Result + "；" : "") + text;
            else Got(t, text);
        }
        else
        {
            if (t.State != "fail") t.State = "none";
            t.Result = "一场都没打完：" + text;
        }
    }

    // 一批：调游戏的开始，每秒读状态等它打完；付费票 / 钻石变少、免费票多扣、超过兜底场数、读不到付费票、玩家停止、太久没进度就调游戏自己的取消（输赢不管）。
    // paid / jewel / freeJewel 是整轮开打前的数（哪一批都不许比它少），b.FreeBefore 是这一批开打前的免费票
    IEnumerator BgRunBatch(BgJob job, BgBatch b, int batchNo, long paid, long jewel, long freeJewel)
    {
        var t = job.Work;
        var mode = job.Mode;
        var freeType = job.FreeType;
        var paidType = job.PaidType;
        bool unlimited = job.Unlimited;
        int count = b.Count, boost = b.Boost, cap = b.CapLeft;
        long free = b.FreeBefore;
        // 开打：调用游戏自带的后台自动战斗（与弹窗「后台」开关点确定相同；镜中之战第三个参数是加速倍率）。
        // soft：被拒时不在这里记失败，由 BgJobRun 决定是等另一种打完重开还是标失败
        var started = new SendResult();
        yield return DailySendCore(t, "开始后台自动战斗 " + count + " 场" + (boost > 1 ? "（每场 " + boost + " 倍）" : ""), delegate { BgStart(mode, count, boost); }, true, started);
        b.Sent = started.Sent;
        if (!started.Sent)
        {
            var now = BgRead(mode);
            b.StartError = "游戏没接受开始后台战斗" + (now.Exists && !now.Stopped ? "（已有一轮在 " + now.Process + "）" : "（条件不满足，看 BepInEx 日志 [BackgroundBattle]）");
            yield break;
        }
        if (!started.Ok)
        {
            b.ServerRejected = started.Reply != null;
            b.StartError = started.Reply == null ? "服务器 20 秒没回应开始后台战斗" : "服务器拒绝开始后台战斗（错误 " + started.Reply.Error + "）";
            yield break;
        }
        b.Accepted = true;
        job.Started = true;

        long freeBudget = unlimited ? long.MaxValue : (long)count * b.PerRun;   // 这一批最多该扣的免费票
        int interval = BgStatusInterval();
        float stallLimit = Math.Max(300f, interval * 2f + 60f);
        float startAt = Time.realtimeSinceStartup, lastProgressAt = startAt, cancelAt = 0f, cancelTryAt = 0f, paidBlindSince = -1f;
        int lastCompleted = -1;
        string stopWhy = "";
        var snap = BgRead(mode);
        b.Last = snap;
        job.BriefText = BgBriefText(snap, count, 0f, batchNo);
        DailyLog(t.Name + "：服务器已接受，后台开打（游戏每 " + interval + " 秒自己查一次进度；超过 " + (int)stallLimit + " 秒没有新一场打完就取消）");
        while (true)
        {
            yield return new WaitForSecondsRealtime(1f);
            snap = BgRead(mode);
            if (snap.Error || !snap.Exists) { b.LostTrack = true; break; }   // 赛季到点时游戏会清掉记录
            b.Last = snap;
            if (snap.Stopped) break;
            float nowAt = Time.realtimeSinceStartup;
            if (snap.Completed != lastCompleted)
            {
                if (snap.Completed > 0) DailyLog(t.Name + "：进度 " + snap.Completed + "/" + snap.Total + "，胜 " + snap.Win + " 负 " + snap.Lose);
                lastCompleted = snap.Completed;
                lastProgressAt = nowAt;
            }
            t.Live = BgLiveText(snap, count, boost, nowAt - startAt, interval, stopWhy);
            job.BriefText = BgBriefText(snap, count, nowAt - startAt, batchNo) + (stopWhy != "" ? "，正在取消" : "");
            if (stopWhy == "")
            {
                long paidNow = BattleTickets(paidType), freeNow = BattleTickets(freeType);
                long jewelNow = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.Jewelry), freeJewelNow = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.FreeJewelry);
                if (paidNow < 0) { if (paidBlindSince < 0f) paidBlindSince = nowAt; } else paidBlindSince = -1f;
                if (paidNow >= 0 && paidNow < paid) { b.PaidUsed = true; stopWhy = "付费票变少了（" + paid + " → " + paidNow + "）"; }
                else if ((jewel >= 0 && jewelNow >= 0 && jewelNow < jewel) || (freeJewel >= 0 && freeJewelNow >= 0 && freeJewelNow < freeJewel))
                { b.PaidUsed = true; stopWhy = "钻石变少了（付费 " + jewel + " → " + jewelNow + "，免费 " + freeJewel + " → " + freeJewelNow + "）"; }
                else if (paidBlindSince >= 0f && nowAt - paidBlindSince > 10f) stopWhy = "连续 10 秒读不到付费票数，没法确认有没有扣付费票";
                else if (freeNow >= 0 && free - freeNow > freeBudget) stopWhy = "免费票扣了 " + (free - freeNow) + " 张，超过这批该扣的 " + freeBudget + " 张";
                else if (snap.Total > cap || snap.Completed > cap) stopWhy = "游戏报的场数 " + snap.Completed + "/" + snap.Total + " 超过兜底上限还剩的 " + cap + " 场";
                else if (snap.Total > count) stopWhy = "游戏报的总场数 " + snap.Total + " 比助手要求的 " + count + " 场多";
                else if (job.StopAsked) stopWhy = job.StopWhy != "" ? job.StopWhy : "玩家要求停止";
                else if (nowAt - lastProgressAt > stallLimit) { b.Stalled = true; stopWhy = "超过 " + (int)stallLimit + " 秒没有新的一场打完"; }
                if (stopWhy != "")
                {
                    DailyLog(t.Name + "：" + stopWhy + "，取消剩下的后台战斗");
                    cancelAt = nowAt;
                }
            }
            if (stopWhy != "")
            {
                if (nowAt - cancelAt > 60f)
                {
                    // 取消后 60 秒还没停下：不再等，结果标失败并提醒去大厅横幅看
                    b.Stalled = true;
                    b.CancelGaveUp = true;
                    break;
                }
                // 还没在取消中：发取消，没生效每 10 秒重发一次
                if (!snap.Cancelling && (cancelTryAt == 0f || nowAt - cancelTryAt >= 10f))
                {
                    cancelTryAt = nowAt;
                    if (NetBusyFor(job))
                    {
                        // 一键日常正占着网络通道（在等它自己那个请求的回应）：取消不排队，直接调游戏的取消、不等回应；没停下 10 秒后再发
                        BgCancel(mode);
                        DailyLog(t.Name + "：网络通道正被一键日常占着，直接发取消、不等回应");
                    }
                    else
                    {
                        var cancelled = new SendResult();
                        yield return DailySendCore(t, "取消后台自动战斗", delegate { BgCancel(mode); }, false, cancelled);
                        if (cancelled.Sent && !cancelled.Ok) b.CancelFailed = true;
                        if (!cancelled.Sent) DailyLog(t.Name + "：游戏没发取消请求（还没进入运行状态），10 秒后再试");
                    }
                }
            }
        }
        b.StopWhy = stopWhy;
    }

    // 给一键日常等待 / F10 总览 / 终端顶部看的短句：「37/100 场，预计 22:05 打完」
    static string BgBriefText(BgBattleSnap snap, int count, float elapsed, int batchNo)
    {
        int total = snap.Total > 0 ? snap.Total : count;
        string text = (batchNo > 1 ? "第 " + batchNo + " 批 " : "") + snap.Completed + "/" + total + " 场";
        if (snap.Completed > 0 && snap.Completed < total)
        {
            float remain = elapsed / snap.Completed * (total - snap.Completed);
            text += "，预计 " + DateTime.Now.AddSeconds(remain).ToString("HH:mm") + " 打完";
        }
        return text;
    }

    // 这一批打几场、每场几倍：按选项倍率 boost 能打满一场就按它打（最多 left 场）；剩的免费票不够这个倍率一场、
    // 但够 1 倍一场时，降到票刚好够的倍率打一场，把零头用完（镜中之战的「加速」，竞技场 boost 是 0 不降）
    static void BattlePlanBatch(long free, int perBattle, int boost, int left, out int count, out int batchBoost)
    {
        count = 0;
        batchBoost = boost;
        if (left <= 0 || perBattle <= 0 || free < perBattle) return;
        long full = free / ((long)perBattle * Math.Max(1, boost));
        if (full >= 1 || boost <= 1) { count = (int)Math.Min(full, (long)left); return; }
        batchBoost = (int)Math.Min(free / perBattle, (long)boost - 1);
        count = 1;
    }

    // 「每场 20 张（加速 20 倍 × 1 张）」
    static string BattleCostText(int perBattle, int boost)
    {
        int unit = Math.Max(1, boost);
        return "每场 " + perBattle * unit + " 张（" + (unit > 1 ? "加速 " + unit + " 倍 × " : "") + perBattle + " 张）";
    }

    // 结果里的倍率：一批「（每场加速 20 倍）」；几批倍率不同「（2 场加速 20 倍 + 1 场加速 10 倍）」；都是 1 倍不写
    static string BattleBoostText(List<BgBatch> ran)
    {
        if (ran.All(x => x.Boost <= 1)) return "";
        if (ran.Select(x => x.Boost).Distinct().Count() == 1) return "（每场加速 " + ran[0].Boost + " 倍）";
        return "（" + string.Join(" + ", ran.Select(x => x.Last.Completed + " 场" + (x.Boost > 1 ? "加速 " + x.Boost + " 倍" : " 1 倍")).ToArray()) + "）";
    }

    // ================= 自动打补打（隐藏项，排在邮件和活动收尾后面） =================
    // 自动打要推进每日 / 每周任务，所以排在领任务奖励前面；可之后领任务、通行证、邮件还可能发来免费票，到「今天还剩」时原样剩着
    // （12-09 实机：镜中之战 2 场 × 20 倍打完 40 → 0，领完奖励又有 10 张）。这里只在「免费票全部打完」时补：
    // 主项这轮跑过、没出错（动了付费资源、没能停下的都不补），剩的免费票够 1 倍一场，就按同样的选项和保护再开一轮后台战斗。
    // 开关跟着「镜中之战自动打」「黄金竞技场自动打」（FollowHiddenTasks）；结果并进主项那一行。
    IEnumerator DailyBattleWrap(DailyTask t)
    {
        var parts = new List<string>();
        foreach (var mode in new[] { Define_BattleModeType.Pvp, Define_BattleModeType.Colosseum })
        {
            if (dailyStopAsked) break;
            bool pvp = mode == Define_BattleModeType.Pvp;
            string modeName = pvp ? "镜中之战" : "黄金竞技场";
            var main = dailyTasks.FirstOrDefault(task => task.Id == (pvp ? "pvpauto" : "colosseumauto"));
            if (main == null || (main.State != "done" && main.State != "none")) continue;   // 这轮没跑（关着 / 没选 / 已停止）或出了错
            if (DailyOption(pvp ? "pvpMode" : "colosseumMode", DailyOption("autoBattleMode", 1)) != 1) continue;
            if (!pvp && BattleColosseumUnlimited()) continue;
            long free = BattleTickets(pvp ? ὬὢὩὮὠὫὨὨὦὦὥ.FreePVPTicket : ὬὢὩὮὠὫὨὨὦὦὥ.ColosseumTicketFree);
            int perBattle = pvp ? BattlePvpTicketsPerBattle() : 1;
            if (free < 0 || perBattle <= 0) { parts.Add(modeName + "：读不到免费票数，没补打"); continue; }
            if (free < perBattle) { parts.Add(modeName + "：没有新到的免费票"); continue; }
            DailyLog(t.Name + "：" + modeName + "打完后又有免费票 " + free + " 张（领任务 / 通行证 / 邮件等奖励发的），补打");
            var sub = new DailyTask { Id = main.Id, Group = main.Group, Name = main.Name + "（领奖后补打）" };
            yield return DailyBackgroundBattle(sub, mode, true);
            t.Live = "";
            string what = sub.Result != "" ? sub.Result : "没有可做的";
            parts.Add(modeName + "：" + what);
            if (sub.Alert != "") { main.Alert = sub.Alert; t.Alert = sub.Alert; }
            if (sub.State == "fail")
            {
                t.State = "fail";
                main.State = "fail";
                main.Result = (main.Result != "" ? main.Result + "；" : "") + "领奖后补打出错：" + what;
            }
            else if (sub.Done > 0)
            {
                t.Done += sub.Done;
                main.Result = (main.State == "done" && main.Result != "" ? main.Result + "；" : "") + "领奖后补打：" + what;
                main.Done += sub.Done;
                main.State = "done";
                RememberDailyDone(main);
            }
        }
        if (parts.Count == 0) parts.Add("没有要补打的（只在「免费票全部打完」时补）");
        t.Result = string.Join("；", parts.ToArray());
    }

    // 正在打时给 F10 / 终端看的一行：第几场、胜负、用了多久、预计几点结束。
    // 游戏每 interval 秒才查一次进度（没有剩余时间字段），所以按「已用时间 ÷ 已打场数」估每场多久，进度是一跳一跳的。
    static string BgLiveText(BgBattleSnap snap, int count, int boost, float elapsed, int interval, string stopWhy)
    {
        int total = snap.Total > 0 ? snap.Total : count;
        string text = "后台第 " + snap.Completed + " / " + total + " 场";
        if (snap.Completed > 0) text += "（胜 " + snap.Win + " 负 " + snap.Lose + "）";
        if (boost > 1) text += " · 每场加速 " + boost + " 倍";
        text += " · 已用 " + BgDuration(elapsed);
        if (stopWhy != "") return text + " · 正在取消：" + stopWhy;
        if (snap.Cancelling) return text + " · 游戏正在取消";
        if (snap.Completed <= 0) return text + " · 等第一批结果（游戏每 " + interval + " 秒查一次进度），之后才估得出几点结束";
        int left = Math.Max(0, total - snap.Completed);
        if (left == 0) return text + " · 收尾中";
        float perBattle = elapsed / snap.Completed;
        float remain = perBattle * left;
        return text + " · 每场约 " + BgDuration(perBattle) + " · 预计 " + DateTime.Now.AddSeconds(remain).ToString("HH:mm") + " 结束（还要约 " + BgDuration(remain) + "）";
    }

    static string BgDuration(float seconds)
    {
        int s = (int)Math.Round(Math.Max(0f, seconds));
        if (s < 60) return s + " 秒";
        if (s < 3600) return (s / 60) + " 分" + (s % 60 >= 30 && s < 600 ? "半" : "");
        return (s / 3600) + " 小时 " + (s % 3600 / 60) + " 分";
    }

    // 后台战斗状态拷贝出来（游戏没有这个模式的记录时 Exists = false）
    static BgBattleSnap BgRead(Define_BattleModeType mode)
    {
        var s = new BgBattleSnap();
        try
        {
            ὤὢὣὤὧὪὩὨὫὯὧ.ὫὥὩὬὦὣὥὧὩὭὬ d;
            if (!ὤὢὣὤὧὪὩὨὫὯὧ.ὮὣὦὩὢὪὮὮὭὮὩ(mode, out d)) return s;
            s.Exists = true;
            s.Process = d.ὩὠὪὪὯὬὨὧὧὭὩ.ToString();
            s.Stopped = d.ὩὠὪὪὯὬὨὧὧὭὩ == ὤὢὣὤὧὪὩὨὫὯὧ.ὩὣὠὥὬὯὤὦὢὨὥ.Stopped;
            s.Cancelling = d.ὩὠὪὪὯὬὨὧὧὭὩ == ὤὢὣὤὧὪὩὨὫὯὧ.ὩὣὠὥὬὯὤὦὢὨὥ.Cancelling;
            s.HasStatus = d.ὥὭὬὣὯὪὯὩὭὫὩ;
            s.State = d.ὪὦὤὨὤὢὦὥὢὯὯ.ToString();
            s.Unconfirmed = d.ὠὬὢὠὭὡὠὨὣὧὦ;
            s.Total = d.ὤὪὯὥὭὧὬὥὥὧὣ;
            s.Completed = d.ὤὥὥὪὫὠὫὧὡὡὩ;
            s.Win = d.ὥὭὯὮὩὤὥὨὦὬὠ;
            s.Lose = d.ὦὨὤὨὣὣὤὭὧὥὯ;
            s.StartVp = d.ὪὩὮὬὮὬὫὬὯὭὡ;
            s.UpdatedVp = d.ὫὧὣὯὤὯὫὪὢὪὯ;
        }
        catch { s.Exists = false; s.Error = true; }
        return s;
    }

    void BgStart(Define_BattleModeType mode, int count, int boost)
    {
        try
        {
            bool accepted = ὤὢὣὤὧὪὩὨὫὯὧ.ὧὭὥὩὡὭὡὩὣὢὥ(mode, count, boost, null, null);
            if (!accepted) DailyLog("后台自动战斗：游戏拒绝开始（模式 " + mode + "）");
        }
        catch (Exception error) { DailyLog("后台自动战斗：开始时出错 " + error.Message); }
    }

    void BgCancel(Define_BattleModeType mode)
    {
        try
        {
            bool accepted = ὤὢὣὤὧὪὩὨὫὯὧ.ὤὪὭὩὯὧὦὫὮὢὪ(mode, null, null);
            if (!accepted) DailyLog("后台自动战斗：游戏拒绝取消（模式 " + mode + "，可能不在运行中）");
        }
        catch (Exception error) { DailyLog("后台自动战斗：取消时出错 " + error.Message); }
    }

    // 游戏查后台战斗进度的间隔（设计表 BackGroundBattleTime，秒）
    static int BgStatusInterval()
    {
        try { return Math.Max(1, ὫὠὠὯὥὡὦὤὫὮὠ.ὩὡὧὡὤὨὡὣὨὥὣ); } catch { return 60; }
    }

    // 赛季状态：只有赛季中（ScheduleSeason）能打；返回空串 = 可以
    static string BattleSeasonBlock(ὦὩὤὭὯὭὭὨὦὫὭ content)
    {
        try
        {
            var state = ὩὯὪὧὥὩὪὨὭὢὫ.ὪὡὬὦὭὪὮὭὡὡὥ(content);
            if (state == Define_ScheduleStateType.ScheduleSeason) return "";
            if (state == Define_ScheduleStateType.ScheduleCalculate) return "赛季结算中";
            if (state == Define_ScheduleStateType.ScheduleComingSoon) return "赛季还没开始";
            if (state == Define_ScheduleStateType.ScheduleTraining) return "在练习期";
            return "不在赛季中";
        }
        catch { return "读不到赛季状态"; }
    }

    // 编队里有几个角色（-1 = 读出错）：PVP 看进攻编队，竞技场看竞技场编队
    static int BattleDeckMembers(bool pvp)
    {
        try
        {
            if (pvp)
            {
                var list = ὭὮὬὤὬὣὫὢὯὭὦ.ὥὥὯὢὦὣὣὨὯὦὢ;
                return list == null ? 0 : list.Count(d => d != null && d.CharInvenIndex > 0);
            }
            var decks = ὮὠὠὡὧὮὬὥὠὨὮ.ὠὡὢὣὦὣὭὦὧὩὥ;
            return decks == null ? 0 : decks.Count(d => d != null && d.CharInvenIndex > 0);
        }
        catch { return -1; }
    }

    // 门票数（-1 = 读出错）
    static long BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ type)
    {
        try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(type, false); } catch { return -1; }
    }

    // PVP 每场要几张票（设计表 PvpUseCoinCount）
    static int BattlePvpTicketsPerBattle()
    {
        try { return Math.Max(1, ὡὭὭὩὭὨὭὠὭὡὩ.ὮὮὣὬὣὫὫὬὥὩὪ); } catch { return -1; }
    }

    // 镜中之战加速倍率上限（设计表 ApBoostMaxCount；-1 = 读出错）
    static int BattlePvpBoostMax()
    {
        try { return ὡὭὭὩὭὨὭὠὭὡὩ.ὤὪὢὥὣὤὢὭὤὮὪ; } catch { return -1; }
    }

    // 游戏弹窗上次选的加速倍率（PlayerPrefs「PVPBoostCount」，没设过是 1）
    static int BattlePvpBoostGame()
    {
        try { return Math.Max(1, ὭὮὬὤὬὣὫὢὯὭὦ.ὡὨὬὡὥὣὭὧὮὯὧ); } catch { return 1; }
    }

    // 自定义场数的默认值（终端选项 pvpCount / colosseumCount 没设时）
    const int BattleCountDefault = 5;
    // 兜底：一轮后台战斗最多几场（用户 12-06 定）
    const int BattleMaxPvp = 40, BattleMaxColosseum = 100;

    // 给终端日常页「选项」卡看的：加速上限、每场张数、现有免费票。写进 daily-status.json 的是缓存 dailyBattleInfo，
    // 只在一键日常运行中（「今天还剩」和自动打这两处）刷新：0.6.3 首版在每 5 秒写状态时直接读设计表，
    // 游戏启动时数据库还没载入，游戏弹「Data not found exception. (common, id:0) - db is not loaded」（12-06 实机）。
    static JObject dailyBattleInfo;
    static JObject DailyBattleInfo()
    {
        try
        {
            int per = BattlePvpTicketsPerBattle(), max = BattlePvpBoostMax();
            long pvpFree = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.FreePVPTicket), colFree = BattleTickets(ὬὢὩὮὠὫὨὨὦὦὥ.ColosseumTicketFree);
            if (per <= 0 || max < 0) return null;
            var info = new JObject();
            info["pvpTicketsPerBattle"] = per;
            info["pvpBoostMax"] = Math.Max(1, max);
            info["pvpBoostGame"] = BattlePvpBoostGame();
            if (pvpFree >= 0) info["pvpFree"] = pvpFree;
            if (colFree >= 0) info["colosseumFree"] = colFree;
            info["colosseumUnlimited"] = BattleColosseumUnlimited();
            return info;
        }
        catch { return null; }
    }

    // 竞技场本赛季不限次数（规则 CRuleApChargeCount 为 0，大厅不扣票）
    static bool BattleColosseumUnlimited()
    {
        try { return ὦὬὪὫὧὧὡὬὫὠὧ.ὭὠὢὧὩὧὠὢὩὬὢ.ὭὮὮὠὣὮὤὨὤὤὩ; } catch { return false; }
    }

    // 能用后台战斗推进的每日 / 每周任务（只取服务器给了进度的，即今天 / 本周真的在列表里的）：
    // PVP = 条件 18「某模式开始战斗」且模式是镜中之战，或条件 10「在某玩法战斗」且那个玩法是镜中之战；
    // 竞技场 = 条件 345「竞技场胜利」，或条件 18 且模式是黄金竞技场。
    // 只是捷径指向这个玩法、条件对不上的（例如指定角色出战、段位目标）只记日志，不按它算场数。
    List<MissionRow> BattleMissionRows(DailyTask t, Define_BattleModeType mode)
    {
        var counted = new List<MissionRow>();
        try
        {
            int modeId = (int)mode;
            int packType = mode == Define_BattleModeType.Pvp ? (int)Define_PackType.PackPvp : (int)Define_PackType.PackColosseum;
            foreach (var row in MissionRows(-1))
            {
                if (row.Info == null) continue;
                var table = row.Table;
                int condition = table.ConditionType;
                bool hit = false;
                if (condition == (int)Define_MissionConditionType.McBattleModeStartTry)
                    hit = table.ConditionSubType == modeId || table.ConditionSubTypeParams.Contains(modeId);
                else if (condition == (int)Define_MissionConditionType.McPackBattle)
                    hit = BattlePackTypeOf(table.ConditionSubType) == packType || BattleShortcutPackType(table.ShortCutId) == packType;
                else if (condition == (int)Define_MissionConditionType.McColosseumBattleWin)
                    hit = mode == Define_BattleModeType.Colosseum;
                if (hit) { counted.Add(row); continue; }
                if (BattleShortcutPackType(table.ShortCutId) == packType)
                    DailyLog(t.Name + "：另有任务 " + row.Text + "（条件 " + condition + "，不是单纯打几场，不按它算场数）");
            }
        }
        catch (Exception error) { DailyLog(t.Name + "：读任务出错：" + error.Message); }
        return counted;
    }

    // 还差几场：同一场同时给每日、每周任务计数，所以取各项差值的最大值
    static int BattleNeed(List<MissionRow> rows)
    {
        int need = 0;
        foreach (var row in rows)
            if (!row.Done) need = Math.Max(need, row.Table.ConditionValue - row.Value);
        return need;
    }

    // 任务「前往」捷径指向哪类玩法（ShortCutTable.UiName = PackInfoUI 时 MagicValue[0] 是玩法 PackId）；0 = 不是玩法捷径
    static int BattleShortcutPackType(int shortCutId)
    {
        try
        {
            if (shortCutId <= 0) return 0;
            ShortCutTable shortCut = ὮὩὦὡὨὬὡὡὧὮὭ.ὪὥὡὤὩὤὣὪὦὡὬ(shortCutId);
            if (shortCut == null || shortCut.UiName != "PackInfoUI" || shortCut.MagicValue.Count == 0) return 0;
            return BattlePackTypeOf(shortCut.MagicValue[0]);
        }
        catch { return 0; }
    }

    static int BattlePackTypeOf(int packId)
    {
        try
        {
            if (packId <= 0) return 0;
            PackTable pack = ὤὪὬὫὩὤὬὮὦὧὠ.ὧὥὯὨὯὫὯὠὥὣὤ(packId);
            return pack == null ? 0 : pack.PackType;
        }
        catch { return 0; }
    }
}
