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
// 反编译（客户端 1F4C8DDE…，混淆名见下）查明的做法：
// - 镜中之战 / 黄金竞技场都用游戏自带的「后台自动战斗」（BackgroundBattleManager = ὡὧὭὣὫὬὥὯὯὠὣ）：
//   游戏的自动战斗设置弹窗打开「后台」开关后点确定，调的就是
//   ὡὧὭὣὫὬὥὯὯὠὣ.ὦὢὩὨὬὦὣὬὪὭὩ(模式, 场数, 加成, 成功回调)（ὡὧὭὣὫὬὥὯὯὠὣ.cs:302；
//   PVP 弹窗 BattleAutoSettingPopupUI.cs:268 传加速倍率（见下），竞技场弹窗 ColosseumBattleAutoSettingPopupUI.cs:170 传 0）。
//   它发 BackgroundBattleRunRequest（ὩὣὦὮὡὬὦὮὦὭὢ.cs:11378），服务器在后台打，客户端每隔设计表 BackGroundBattleTime 秒
//   自己发 BackgroundBattleStatusRequest 拿进度（ὡὧὭὣὫὬὥὯὯὠὣ.cs:579/601，回应里的扣票 DecreaseItemInfo 在 ὩὣὦὮὡὬὦὮὦὭὢ.cs:11399 记到本地）。
//   不进战斗场景、不出结算窗口；打完游戏自己刷新 PVP / 竞技场用户信息（ὡὧὭὣὫὬὥὯὯὠὣ.cs:655），大厅横幅留着「n/N」战报供玩家点开看。
//   这里只调用这同一个游戏函数（不切场景、不开弹窗），每秒读它的状态（ὥὡὨὥὬὧὮὬὨὡὠ，:464），要停时调游戏自己的取消（ὧὭὢὠὫὣὭὯὬὤὪ，:358）。
// - 镜中之战每场消耗（游戏弹窗的「加速」，BattleAutoSettingPopupUI.cs:267 / 350）：第三个参数是倍率 1..设计表 ApBoostMaxCount，
//   每场扣「倍率 × PvpUseCoinCount」张票（弹窗把选的倍率存在 PlayerPrefs「PVPBoostCount」，ὦὧὮὯὦὥὢὥὨὨὦ.ὥὠὬὯὨὨὮὫὣὫὪ）；
//   0.6.3 前这里写死 1。竞技场弹窗没有加速，固定传 0（ColosseumBattleAutoSettingPopupUI.cs:170）。
// - 场数：终端选项按模式分开（0.6.3 起；旧键 autoBattleMode 两边共用，没设新键时照旧读它）：
//   镜中之战 pvpMode / pvpCount / pvpBoost，黄金竞技场 colosseumMode / colosseumCount；
//   mode 0 = 只打够今天每日 / 每周任务要的场数（默认），1 = 免费票全部打完，2 = 自定义场数（count，仍不超过免费票够打的场数）。
// - 只用免费票：场数 ≤ 免费票 ÷（每场张数 × 倍率）（与弹窗「只用免费」相同的算法，QuickBattleUI.cs:188、BattleAutoSettingPopupUI.cs:363）；
//   开打前记下付费票数，一旦变少（服务器先扣了付费票）立刻取消。绝不买票、不刷新对手、不碰钻石。
// - 输赢不管（0.6.5 起，用户 12-06：PVP 输了很正常）：0.6.0–0.6.4「输一场就停」已删。
// - 兜底（用户 12-06 定）：一轮最多镜中之战 40 场、黄金竞技场 100 场（BattleMaxPvp / BattleMaxColosseum，场数先按它封顶，
//   游戏报的总场数或已打场数超过也立刻取消）；开打后每秒核对付费票、付费 / 免费钻石不能少，免费票扣的不能超过「场数 × 每场张数」，
//   付费票连续 10 秒读不到就当监控失效取消；取消没生效每 10 秒重发、60 秒后放弃等待并标失败。
//   动了付费资源时结果标失败并写醒目提醒（DailyTask.Alert），终端和 F10 都会粉紫色单独显示。
// 未实机验证：后台战斗从大厅直接开服务器认不认、算不算每日 / 通行证任务，要看第一次实跑的 daily.log。
public sealed partial class GearAssistant
{
    // 一键日常的后台自动战斗正在等结果。后台战斗不进战斗场景，inBattle 不会因此变 true；
    // DailyBlock 在它为 true 时不管「正在战斗」（玩家这时进镜中之战界面看一眼不该打断，0.6.7）；
    // 一键日常中途被打断时 DailyRunner 负责把它清掉。
    static bool dailyBattleBusy;

    // 读到的后台战斗状态（游戏结构 ὡὧὭὣὫὬὥὯὯὠὣ.ὪὨὣὭὧὯὢὧὫὣὠ 的拷贝）
    sealed class BgBattleSnap
    {
        public bool Exists, Error, Stopped, Cancelling, HasStatus, Unconfirmed;
        public string Process = "", State = "";
        public int Total, Completed, Win, Lose, StartVp, UpdatedVp;
    }

    IEnumerator DailyPvpAuto(DailyTask t)
    {
        return DailyBackgroundBattle(t, Define_BattleModeType.Pvp);
    }

    IEnumerator DailyColosseumAuto(DailyTask t)
    {
        return DailyBackgroundBattle(t, Define_BattleModeType.Colosseum);
    }

    // ================= 镜中之战 / 黄金竞技场：游戏自带的后台自动战斗 =================

    IEnumerator DailyBackgroundBattle(DailyTask t, Define_BattleModeType mode)
    {
        dailyBattleBusy = false;
        bool pvp = mode == Define_BattleModeType.Pvp;
        string modeName = pvp ? "镜中之战" : "黄金竞技场";
        int autoMode = DailyOption(pvp ? "pvpMode" : "colosseumMode", DailyOption("autoBattleMode", 0));
        if (autoMode < 0 || autoMode > 2) autoMode = 0;
        int cap = pvp ? BattleMaxPvp : BattleMaxColosseum;
        int custom = Math.Max(1, Math.Min(DailyOption(pvp ? "pvpCount" : "colosseumCount", BattleCountDefault), cap));
        string modeText = autoMode == 1 ? "免费票全部打完" : autoMode == 2 ? "自定义 " + custom + " 场" : "只打任务要的场数";

        t.Live = "检查赛季、编队和今天的任务…";
        // 1. 赛季：与大厅点「自动战斗」前的检查相同，只有赛季中才能打（BattleUIComponent_PVPInfoDefaultUI.cs:166）
        string season = BattleSeasonBlock(pvp ? ὤὢὪὧὠὥὠὡὬὢὥ.Pvp : ὤὢὪὧὠὥὠὡὬὢὥ.Colosseum);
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
            yield return DailySend(t, "读取镜中之战进攻编队", delegate { ὦὧὮὯὦὥὢὥὨὨὦ.ὦὦὢὭὡὤὠὮὬὪὯ(delegate { }); }, true);
            if (!DailyOk()) { t.State = "fail"; t.Result = "读不到镜中之战进攻编队（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）"; yield break; }
            int members = BattleDeckMembers(true);
            if (members < 0) { t.State = "fail"; t.Result = "读进攻编队出错（游戏更新后要重新核对）"; yield break; }
            if (members == 0) { t.State = "none"; t.Result = "镜中之战还没设置进攻编队：先在游戏里设好再自动打"; yield break; }
            DailyLog(t.Name + "：进攻编队 " + members + " 人");
        }
        else
        {
            // 竞技场用户信息登录时就拉过，这里再拉一次（回应只更新静态数据，ὣὯὯὯὠὡὩὩὨὨὮ.cs:691）防赛季刚换
            yield return DailySend(t, "刷新黄金竞技场信息", delegate { ὣὯὯὯὠὡὩὩὨὨὮ.ὠὫὣὢὣὢὫὫὡὡὯ(delegate { }, false); }, true);
            yield return DailySend(t, "读取黄金竞技场编队", delegate { ὣὯὯὯὠὡὩὩὨὨὮ.ὦὣὢὬὭὨὡὨὦὤὣ(delegate { }, false); }, true);
            if (!DailyOk()) { t.State = "fail"; t.Result = "读不到黄金竞技场编队（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）"; yield break; }
            int members = BattleDeckMembers(false);
            if (members < 0) { t.State = "fail"; t.Result = "读竞技场编队出错（游戏更新后要重新核对）"; yield break; }
            // 大厅自己的检查：编队为空提示 360089（PVPColosseumLobbyUI.cs:509）
            if (members == 0) { t.State = "none"; t.Result = "黄金竞技场还没设置编队：先在游戏里设好再自动打"; yield break; }
            DailyLog(t.Name + "：竞技场编队 " + members + " 人");
        }

        // 4. 任务：模式 0 只打够每日 / 每周（通行证经验来自这两页）任务还差的场数
        yield return DailySend(t, "刷新任务", delegate { ὠὤὫὣὥὧὢὭὯὬὫ.ὦὥὡὢὩὡὩὣὯὩὩ(true, null, false); }, true);
        bool missionsOk = DailyOk();
        var counted = new List<MissionRow>();
        if (missionsOk) counted = BattleMissionRows(t, mode);
        int need;
        if (!missionsOk) { need = 1; DailyLog(t.Name + "：任务没刷新到，算不出还差几场，按 1 场算"); }
        else if (counted.Count == 0) { need = 1; DailyLog(t.Name + "：今天的每日 / 每周任务里没找到" + modeName + "的场数任务，按 1 场算"); }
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

        // 5. 每场消耗：镜中之战按选项 pvpBoost 的倍率（游戏弹窗「加速」），竞技场没有加速
        int boost = 0, boostMax = 1;
        if (pvp)
        {
            boostMax = BattlePvpBoostMax();
            if (boostMax <= 0) boostMax = 1;
            int want = DailyOption("pvpBoost", 1);
            bool followGame = want <= 0;
            if (followGame) want = BattlePvpBoostGame();
            boost = Math.Max(1, Math.Min(want, boostMax));
            if (followGame) DailyLog(t.Name + "：每场消耗跟游戏弹窗上次设的一样：" + boost + " 倍");
            else if (boost != want) DailyLog(t.Name + "：选项要每场 " + want + " 倍，游戏上限 " + boostMax + " 倍，按 " + boost + " 倍打");
        }

        // 6. 免费票：场数 ≤ 免费票 ÷（每场张数 × 倍率）；付费票一张都不用
        var freeType = pvp ? ὥὢὩὬὬὣὦὮὢὫὪ.FreePVPTicket : ὥὢὩὬὬὣὦὮὢὫὪ.ColosseumTicketFree;
        var paidType = pvp ? ὥὢὩὬὬὣὦὮὢὫὪ.PayPVPTicket : ὥὢὩὬὬὣὦὮὢὫὪ.ColosseumTicketPaid;
        long free = BattleTickets(freeType), paid = BattleTickets(paidType);
        int perBattle = pvp ? BattlePvpTicketsPerBattle() : 1;
        bool unlimited = !pvp && BattleColosseumUnlimited();
        if (free < 0 || paid < 0 || perBattle <= 0) { t.State = "fail"; t.Result = "读不到门票数（游戏更新后要重新核对）"; yield break; }
        int perRun = perBattle * Math.Max(1, boost);   // 每场实际扣的免费票
        int freeBattles = (int)Math.Min(free / perRun, 1000L);
        int count;
        if (unlimited) count = autoMode == 2 ? custom : need;   // 竞技场本赛季不限次数（不扣票）：自定义按自定义，其余只打任务要的场数
        else if (autoMode == 1) count = freeBattles;
        else if (autoMode == 2) count = Math.Min(custom, freeBattles);
        else count = Math.Min(need, freeBattles);
        if (count > cap) { DailyLog(t.Name + "：要打 " + count + " 场，超过兜底上限 " + cap + " 场，只打 " + cap + " 场"); count = cap; }
        // 开打前记下付费 / 免费钻石：后台战斗不该动它们，少了就取消
        long jewel = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.Jewelry), freeJewel = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.FreeJewelry);
        long freeBudget = unlimited ? long.MaxValue : (long)count * perRun;   // 这轮最多该扣的免费票
        string costText = pvp ? "每场 " + perRun + " 张（" + (boost > 1 ? "加速 " + boost + " 倍 × " : "") + perBattle + " 张）" : "每场 " + perBattle + " 张";
        string ticketText = unlimited ? "本赛季不限次数" : "免费票 " + free + " 张，" + costText + "，付费票 " + paid + " 张不用";
        if (count <= 0)
        {
            t.State = "none";
            t.Result = "免费票不够打一场（" + ticketText + "）";
            yield break;
        }
        if (!unlimited && autoMode == 2 && custom > freeBattles)
            DailyLog(t.Name + "：自定义 " + custom + " 场，免费票只够 " + freeBattles + " 场，打 " + freeBattles + " 场");
        DailyLog(t.Name + "：准备后台自动战斗 " + count + " 场（模式 " + autoMode + "：" + modeText + "；" + ticketText + "）");
        t.Live = "开始后台自动战斗 " + count + " 场" + (boost > 1 ? "（每场加速 " + boost + " 倍）" : "") + "，等服务器接受…";

        // 7. 开打：调用游戏自带的后台自动战斗（与弹窗「后台」开关点确定相同；镜中之战第三个参数是加速倍率）
        yield return DailySend(t, "开始后台自动战斗 " + count + " 场", delegate { BgStart(mode, count, boost); });
        if (!dailySent)
        {
            t.State = "fail";
            var now = BgRead(mode);
            t.Result = "游戏没接受开始后台战斗" + (now.Exists && !now.Stopped ? "（已有一轮在 " + now.Process + "）" : "（条件不满足，看 BepInEx 日志 [BackgroundBattle]）");
            yield break;
        }
        if (!DailyOk()) yield break;   // 服务器拒绝 / 没回应：DailySend 已写失败原因

        // 8. 等它打完：每秒读状态；付费票 / 钻石变少、免费票多扣、超过兜底场数、读不到付费票、玩家停止、太久没进度就调游戏自己的取消（输赢不管）
        int interval = BgStatusInterval();
        float stallLimit = Math.Max(300f, interval * 2f + 60f);
        float startAt = Time.realtimeSinceStartup, lastProgressAt = startAt, cancelAt = 0f, cancelTryAt = 0f, paidBlindSince = -1f;
        int lastCompleted = -1;
        string stopWhy = "";
        bool stalled = false, paidUsed = false, cancelFailed = false, lostTrack = false, cancelGaveUp = false;
        var snap = BgRead(mode);
        var last = snap;
        dailyBattleBusy = true;
        DailyLog(t.Name + "：服务器已接受，后台开打（游戏每 " + interval + " 秒自己查一次进度；超过 " + (int)stallLimit + " 秒没有新一场打完就取消）");
        while (true)
        {
            yield return new WaitForSecondsRealtime(1f);
            snap = BgRead(mode);
            if (snap.Error || !snap.Exists) { lostTrack = true; break; }   // 赛季到点时游戏会清掉记录
            last = snap;
            if (snap.Stopped) break;
            float nowAt = Time.realtimeSinceStartup;
            if (snap.Completed != lastCompleted)
            {
                if (snap.Completed > 0) DailyLog(t.Name + "：进度 " + snap.Completed + "/" + snap.Total + "，胜 " + snap.Win + " 负 " + snap.Lose);
                lastCompleted = snap.Completed;
                lastProgressAt = nowAt;
            }
            t.Live = BgLiveText(snap, count, boost, nowAt - startAt, interval, stopWhy);
            if (stopWhy == "")
            {
                long paidNow = BattleTickets(paidType), freeNow = BattleTickets(freeType);
                long jewelNow = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.Jewelry), freeJewelNow = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.FreeJewelry);
                if (paidNow < 0) { if (paidBlindSince < 0f) paidBlindSince = nowAt; } else paidBlindSince = -1f;
                if (paidNow >= 0 && paidNow < paid) { paidUsed = true; stopWhy = "付费票变少了（" + paid + " → " + paidNow + "）"; }
                else if ((jewel >= 0 && jewelNow >= 0 && jewelNow < jewel) || (freeJewel >= 0 && freeJewelNow >= 0 && freeJewelNow < freeJewel))
                { paidUsed = true; stopWhy = "钻石变少了（付费 " + jewel + " → " + jewelNow + "，免费 " + freeJewel + " → " + freeJewelNow + "）"; }
                else if (paidBlindSince >= 0f && nowAt - paidBlindSince > 10f) stopWhy = "连续 10 秒读不到付费票数，没法确认有没有扣付费票";
                else if (freeNow >= 0 && free - freeNow > freeBudget) stopWhy = "免费票扣了 " + (free - freeNow) + " 张，超过这轮该扣的 " + freeBudget + " 张";
                else if (snap.Total > cap || snap.Completed > cap) stopWhy = "游戏报的场数 " + snap.Completed + "/" + snap.Total + " 超过兜底上限 " + cap + " 场";
                else if (snap.Total > count) stopWhy = "游戏报的总场数 " + snap.Total + " 比助手要求的 " + count + " 场多";
                else if (dailyStopAsked) stopWhy = "玩家要求停止";
                else if (nowAt - lastProgressAt > stallLimit) { stalled = true; stopWhy = "超过 " + (int)stallLimit + " 秒没有新的一场打完"; }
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
                    stalled = true;
                    cancelGaveUp = true;
                    break;
                }
                // 还没在取消中：发取消，没生效每 10 秒重发一次
                if (!snap.Cancelling && (cancelTryAt == 0f || nowAt - cancelTryAt >= 10f))
                {
                    cancelTryAt = nowAt;
                    yield return DailySend(t, "取消后台自动战斗", delegate { BgCancel(mode); });
                    if (dailySent && !DailyOk()) cancelFailed = true;
                    if (!dailySent) DailyLog(t.Name + "：游戏没发取消请求（还没进入运行状态），10 秒后再试");
                }
            }
        }
        dailyBattleBusy = false;
        t.Live = "打完了，核对票数和任务…";

        // 9. 结果：胜负、VP、票数，再刷新任务看服务器计没计数
        long paidAfter = BattleTickets(paidType), freeAfter = BattleTickets(freeType);
        long jewelAfter = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.Jewelry), freeJewelAfter = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.FreeJewelry);
        dailyBattleInfo = DailyBattleInfo() ?? dailyBattleInfo;
        if (paidAfter >= 0 && paidAfter < paid) paidUsed = true;
        bool jewelUsed = (jewel >= 0 && jewelAfter >= 0 && jewelAfter < jewel) || (freeJewel >= 0 && freeJewelAfter >= 0 && freeJewelAfter < freeJewel);
        if (jewelUsed) paidUsed = true;
        string summary = "后台打了 " + last.Completed + "/" + last.Total + " 场" + (boost > 1 ? "（每场加速 " + boost + " 倍）" : "") + "：胜 " + last.Win + " 负 " + last.Lose;
        if (last.StartVp != 0 || last.UpdatedVp != 0) summary += "，积分 " + last.StartVp + " → " + last.UpdatedVp;
        if (!unlimited) summary += "，免费票 " + free + " → " + freeAfter;
        if (last.State == Define_BackgroundBattleStateType.BbstInterrupted.ToString() && stopWhy == "") summary += "（服务器中断了这轮后台战斗）";
        DailyLog(t.Name + "：" + summary + (lostTrack ? "（游戏的后台战斗记录没了，多半是赛季到点）" : ""));

        yield return new WaitForSecondsRealtime(1.5f);   // 等游戏打完后自己发的用户信息刷新回来
        string missionText = "";
        yield return DailySend(t, "刷新任务", delegate { ὠὤὫὣὥὧὢὭὯὬὫ.ὦὥὡὢὩὡὩὣὯὩὩ(true, null, false); }, true);
        if (DailyOk())
        {
            var after = BattleMissionRows(t, mode);
            if (after.Count > 0)
            {
                missionText = "任务 " + string.Join("、", after.Select(row => row.Text).ToArray());
                bool moved = after.Any(row => row.Done || counted.Any(old => old.Table.Id == row.Table.Id && row.Value > old.Value));
                if (last.Completed > 0 && counted.Count > 0 && !moved) missionText += "（服务器没给任务计数：后台战斗可能不算任务，要实机确认）";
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
        else if (lostTrack && last.Completed == 0)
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
        else if (last.Completed > 0)
        {
            if (t.State == "fail") t.Result = t.Result + "；" + text;
            else Got(t, text);
        }
        else
        {
            if (t.State != "fail") t.State = "none";
            t.Result = "一场都没打完：" + text;
        }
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
            ὡὧὭὣὫὬὥὯὯὠὣ.ὪὨὣὭὧὯὢὧὫὣὠ d;
            if (!ὡὧὭὣὫὬὥὯὯὠὣ.ὥὡὨὥὬὧὮὬὨὡὠ(mode, out d)) return s;
            s.Exists = true;
            s.Process = d.ὫὦὯὠὦὪὠὡὧὦὨ.ToString();
            s.Stopped = d.ὫὦὯὠὦὪὠὡὧὦὨ == ὡὧὭὣὫὬὥὯὯὠὣ.ὪὣὨὡὢὭὮὬὤὭὬ.Stopped;
            s.Cancelling = d.ὫὦὯὠὦὪὠὡὧὦὨ == ὡὧὭὣὫὬὥὯὯὠὣ.ὪὣὨὡὢὭὮὬὤὭὬ.Cancelling;
            s.HasStatus = d.ὬὫὥὯὮὮὦὨὫὮὦ;
            s.State = d.ὯὢὫὢὠὫὡὭὪὨὦ.ToString();
            s.Unconfirmed = d.ὪὫὩὥὭὩὫὣὩὬὢ;
            s.Total = d.ὮὢὠὩὠὩὮὤὥὨὠ;
            s.Completed = d.ὢὬὦὫὮὨὨὣὦὣὦ;
            s.Win = d.ὭὭὫὩὦὯὯὫὬὢὠ;
            s.Lose = d.ὧὨὢὮὡὥὫὡὡὧὮ;
            s.StartVp = d.ὣὣὫὬὫὫὣὯὪὯὭ;
            s.UpdatedVp = d.ὤὠὠὤὥὫὪὦὬὡὨ;
        }
        catch { s.Exists = false; s.Error = true; }
        return s;
    }

    void BgStart(Define_BattleModeType mode, int count, int boost)
    {
        try
        {
            bool accepted = ὡὧὭὣὫὬὥὯὯὠὣ.ὦὢὩὨὬὦὣὬὪὭὩ(mode, count, boost, null, null);
            if (!accepted) DailyLog("后台自动战斗：游戏拒绝开始（模式 " + mode + "）");
        }
        catch (Exception error) { DailyLog("后台自动战斗：开始时出错 " + error.Message); }
    }

    void BgCancel(Define_BattleModeType mode)
    {
        try
        {
            bool accepted = ὡὧὭὣὫὬὥὯὯὠὣ.ὧὭὢὠὫὣὭὯὬὤὪ(mode, null, null);
            if (!accepted) DailyLog("后台自动战斗：游戏拒绝取消（模式 " + mode + "，可能不在运行中）");
        }
        catch (Exception error) { DailyLog("后台自动战斗：取消时出错 " + error.Message); }
    }

    // 游戏查后台战斗进度的间隔（设计表 BackGroundBattleTime，秒）
    static int BgStatusInterval()
    {
        try { return Math.Max(1, ὣὢὠὪὦὭὪὢὤὯὤ.ὩὯὭὬὧὫὫὥὡὯὡ); } catch { return 60; }
    }

    // 赛季状态：只有赛季中（ScheduleSeason）能打；返回空串 = 可以
    static string BattleSeasonBlock(ὤὢὪὧὠὥὠὡὬὢὥ content)
    {
        try
        {
            var state = ὯὢὫὪὯὦὮὢὪὩὧ.ὠὧὦὢὥὣὫὡὡὪὤ(content);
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
                var list = ὦὧὮὯὦὥὢὥὨὨὦ.ὣὤὯὩὭὩὣὬὢὪὡ;
                return list == null ? 0 : list.Count(d => d != null && d.CharInvenIndex > 0);
            }
            var decks = ὣὯὯὯὠὡὩὩὨὨὮ.ὮὭὭὢὧὩὫὦὤὣὡ;
            return decks == null ? 0 : decks.Count(d => d != null && d.CharInvenIndex > 0);
        }
        catch { return -1; }
    }

    // 门票数（-1 = 读出错）
    static long BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ type)
    {
        try { return ὩὣὦὮὡὬὦὮὦὭὢ.ὦὯὠὫὡὮὥὩὢὥὧ(type, false); } catch { return -1; }
    }

    // PVP 每场要几张票（设计表 PvpUseCoinCount）
    static int BattlePvpTicketsPerBattle()
    {
        try { return Math.Max(1, ὪὥὯὦὭὣὥὧὬὠὪ.ὥὩὦὪὨὠὤὬὥὯὨ); } catch { return -1; }
    }

    // 镜中之战加速倍率上限（设计表 ApBoostMaxCount；-1 = 读出错）
    static int BattlePvpBoostMax()
    {
        try { return ὪὥὯὦὭὣὥὧὬὠὪ.ὩὥὥὥὣὡὫὤὠὫὭ; } catch { return -1; }
    }

    // 游戏弹窗上次选的加速倍率（PlayerPrefs「PVPBoostCount」，没设过是 1）
    static int BattlePvpBoostGame()
    {
        try { return Math.Max(1, ὦὧὮὯὦὥὢὥὨὨὦ.ὥὠὬὯὨὨὮὫὣὫὪ); } catch { return 1; }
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
            long pvpFree = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.FreePVPTicket), colFree = BattleTickets(ὥὢὩὬὬὣὦὮὢὫὪ.ColosseumTicketFree);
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
        try { return ὥὩὢὭὨὯὤὯὭὢὩ.ὡὭὪὣὤὯὫὢὮὩὨ.ὡὨὭὭὩὨὥὨὥὭὩ; } catch { return false; }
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
            ShortCutTable shortCut = ὡὧὦὬὥὣὠὥὩὯὮ.ὢὯὨὬὥὡὭὦὢὡὬ(shortCutId);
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
            PackTable pack = ὣὡὣὦὢὧὠὩὩὮὨ.ὦὪὦὠὭὣὦὯὩὬὩ(packId);
            return pack == null ? 0 : pack.PackType;
        }
        catch { return 0; }
    }
}
