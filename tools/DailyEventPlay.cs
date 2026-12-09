using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Proto.Net;
using Proto.Design.common;
using UnityEngine;

// 一键日常 · 活动小游戏 / 今日任务（只新增方法，由 DailyTasks.cs 登记）
//   DailyEventMiniGames：开放中的活动小游戏只用免费次数和活动道具——骰子盘、宾果、拼图、轮盘（只用免费次数）、
//                        竞速 / 跑酷 / 躲避类小游戏的「快速完成」（每天一次的免费结算）。
//   DailyTodayQuest：今日任务只读状态（游戏没有今日任务的快速通关函数，不发任何会改变进度的请求）。
//   RogueQuickClearFloor / RogueQuickClearDiag：救赎之塔快速通关能用的层和诊断文字（给 DailyRogueSweep 用）。
//   EventApAfterSweep：活动关卡扫荡成功后按游戏界面的做法在本地扣掉免费活动 AP（给 DailyEventSweep 用）。
// 安全规则：绝不花钻石 / 付费货币；消耗品只许背包里的活动道具（小游戏币等货币一律不花），名字带 Jewel / Cash / Pay / Mileage 的一律拒绝；
//           轮盘只用 MGRB_FREE；只调用游戏自己的函数，回应由游戏自己处理（奖励入账、扣道具都是游戏代码做的）。
// 跳过不做的小游戏：
//   · 小活动答题（MiniEventQuiz）：要看对话 / 答题，直接调用通关函数等于替玩家交答案，属于伪造结果；
//   · 碎罐（PotBreak）、生存、四川麻将、塔防、动作、节奏、跳房子、吃豆等要真玩的小游戏：游戏没有快速完成，只能实时操作（协程 + 动画 + 玩家输入）。
public sealed partial class GearAssistant
{
    // 本轮小游戏的统计：找到几个开放中的玩法、几个被拦下 / 出错、说明文字
    int evFound, evBlocked;
    List<string> evNotes = new List<string>();

    // 名字里带这些词的货币一律不碰（钻石、付费钻石、现金、里程……）
    static readonly string[] EvBannedWords = { "Jewel", "Cash", "Pay", "Paid", "Mileage" };

    // 每个小游戏最多发几次游玩请求（终端选项 eventGameMax，默认 100，限 1..1000）
    int EvGameMax()
    {
        int n = DailyOption("eventGameMax", 300);
        if (n < 1) n = 1;
        if (n > 1000) n = 1000;
        return n;
    }

    void EvNote(string text, bool blocked)
    {
        if (blocked) evBlocked++;
        if (!string.IsNullOrEmpty(text) && !evNotes.Contains(text)) evNotes.Add(text);
        DailyLog("活动小游戏：" + text);
    }

    bool EvStop(DailyTask t) { return dailyStopAsked || t.State == "fail"; }

    // 把游戏调用包一层：出异常只记下来，不让协程崩掉；异常发生在发请求之前时 DailySend 会记为「游戏没发请求」
    Action EvCall(string what, Action call)
    {
        return delegate
        {
            try { call(); }
            catch (Exception error) { EvNote(what + "出错：" + error.Message, true); }
        };
    }

    // 开放中的某类活动日程（游戏自己的列表已按活动开关过滤，这里再按起止时间筛一遍）
    List<EventScheduleDBInfo> EvSchedules(Define_EventType type)
    {
        var list = new List<EventScheduleDBInfo>();
        try
        {
            var all = ὣὧὥὨὪὨὤὥὦὤὨ.ὠὯὭὬὪὭὧὢὪὩὨ(type);
            if (all != null)
                foreach (var schedule in all)
                    if (schedule != null && ὣὧὥὨὪὨὤὥὦὤὨ.ὫὨὥὯὧὮὤὯὬὠὨ(schedule)) list.Add(schedule);
        }
        catch (Exception error) { DailyLog("活动小游戏：读活动日程 " + type + " 出错：" + error.Message); }
        return list;
    }

    static bool EvStillOpen(EventScheduleDBInfo schedule)
    {
        try { return ὣὧὥὨὪὨὤὥὦὤὨ.ὫὨὥὯὧὮὤὯὬὠὨ(schedule); } catch { return false; }
    }

    // 消耗品是否允许：只许背包里的普通道具（活动骰子、宾果券、拼图钥匙等）
    static bool EvItemAllowed(int typeValue, out string why)
    {
        why = "";
        ὥὢὩὬὬὣὦὮὢὫὪ type = (ὥὢὩὬὬὣὦὮὢὫὪ)typeValue;
        string name = type.ToString();
        foreach (string bad in EvBannedWords)
            if (name.IndexOf(bad, StringComparison.OrdinalIgnoreCase) >= 0) { why = "消耗品是 " + name + "（钻石 / 付费类），不碰"; return false; }
        bool currency;
        try { currency = ὧὮὯὨὡὮὥὩὢὢὡ.ὬὠὤὥὠὦὭὩὫὬὤ(type); }
        catch { why = "认不出消耗品类型 " + name + "，不碰"; return false; }
        // 小游戏币也不花：它是小游戏商店的兑换币，花在哪要玩家决定（0.6.0 合并时收紧）
        if (currency) { why = "消耗品是货币 " + name + "，只许背包里的活动道具"; return false; }
        return true;
    }

    static long EvHave(int typeValue, int id)
    {
        try { return ὩὣὦὮὡὬὦὮὦὭὢ.ὭὣὭὫὤὦὡὭὠὤὮ((ὥὢὩὬὬὣὦὮὢὫὪ)typeValue, id); } catch { return 0; }
    }

    static string EvItemLabel(int typeValue, int id)
    {
        string name = "";
        try { name = SettleItemLabel(AccountSnapshot.ItemName(typeValue, id)); } catch { }
        return name != "" ? name : "道具 " + typeValue + "-" + id;
    }

    // 用游戏自己的函数拼消耗清单，再逐条核对：类型必须是允许的那一种、背包道具编号必须对得上、合计数量必须正好等于要花的数
    static List<ItemDBInfo> EvConsume(int typeValue, int id, int total, out string why)
    {
        why = "";
        if (total <= 0) { why = "要花的数量不对"; return null; }
        if (!EvItemAllowed(typeValue, out why)) return null;
        List<ItemDBInfo> consume = null;
        bool enough;
        try { enough = ὩὣὦὮὡὬὦὮὦὭὢ.ὡὪὪὯὨὤὫὧὬὧὭ((ὥὢὩὬὬὣὦὮὢὫὪ)typeValue, id, total, out consume); }
        catch (Exception error) { why = "拼消耗清单出错：" + error.Message; return null; }
        if (!enough || consume == null || consume.Count == 0) { why = "道具不够"; return null; }
        bool currency = false;
        try { currency = ὧὮὯὨὡὮὥὩὢὢὡ.ὬὠὤὥὠὦὭὩὫὬὤ((ὥὢὩὬὬὣὦὮὢὫὪ)typeValue); } catch { }
        long sum = 0;
        foreach (var item in consume)
        {
            if (item == null || item.Type != typeValue || (!currency && item.Id != id) || item.Count <= 0)
            {
                why = "消耗清单里混进了别的东西（类型 " + (item == null ? 0 : item.Type) + "），不发";
                return null;
            }
            sum += item.Count;
        }
        if (sum != total) { why = "消耗清单合计 " + sum + " 与应花的 " + total + " 对不上，不发"; return null; }
        return consume;
    }

    static void EvAddRewards(List<ὢὭὪὪὦὠὪὧὨὪὠ> into, List<ὢὭὪὪὦὠὪὧὨὪὠ> part)
    {
        try { if (into != null && part != null) into.AddRange(part); } catch { }
    }

    static string EvRewardText(List<ὢὭὪὪὦὠὪὧὨὪὠ> rewards)
    {
        string text = SettleShort(SettleRewardText(rewards), 80);
        return text == "" ? "（回应里没有奖励明细）" : text;
    }

    // ==================== 活动小游戏 ====================
    IEnumerator DailyEventMiniGames(DailyTask t)
    {
        evFound = 0;
        evBlocked = 0;
        evNotes = new List<string>();
        int max = EvGameMax();
        yield return EvBoard(t, max);
        if (EvStop(t)) yield break;
        yield return EvBingo(t, max);
        if (EvStop(t)) yield break;
        yield return EvPuzzle(t, max);
        if (EvStop(t)) yield break;
        yield return EvRoulette(t, max);
        if (EvStop(t)) yield break;
        yield return EvQuickReward(t);
        if (t.State == "fail") yield break;
        string notes = string.Join("；", evNotes.ToArray());
        if (t.Done > 0)
        {
            if (evBlocked > 0 && notes != "") t.Result += "；另：" + SettleShort(notes, 120);
            yield break;
        }
        if (evFound == 0) { t.Result = "现在没有开放的活动小游戏（骰子盘 / 宾果 / 拼图 / 轮盘 / 可快速完成的小游戏）"; yield break; }
        if (evBlocked == 0)
        {
            t.State = "already";
            t.Result = "开放中的活动小游戏今天没有能用的免费次数 / 活动道具" + (notes != "" ? "（" + SettleShort(notes, 150) + "）" : "");
            yield break;
        }
        t.Result = notes != "" ? SettleShort(notes, 200) : "活动小游戏没做成，原因见日志";
    }

    // ---------- 骰子盘：每次请求掷一次骰子，道具够一次就掷 ----------
    IEnumerator EvBoard(DailyTask t, int max)
    {
        var list = EvSchedules(Define_EventType.EventMiniGameBoard);
        if (list.Count == 0) yield break;
        evFound += list.Count;
        var ids = list.Select(s => s.Id).ToList();
        yield return DailySend(t, "刷新骰子盘", EvCall("刷新骰子盘", () => ὢὧὠὪὤὭὧὢὨὭὢ.ὯὦὤὣὯὥὧὠὫὬὪ(ids, delegate { })), true);
        if (!DailyOk()) { EvNote("骰子盘：查不到进度（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); yield break; }
        foreach (var schedule in list)
        {
            if (EvStop(t)) yield break;
            MiniGameBoardTable table = null;
            try { table = ὯὯὩὫὠὪὤὠὮὤὭ.ὣὯὫὪὡὣὣὭὨὪὢ(schedule.EventId); } catch { }
            if (table == null || table.ItemCount <= 0) { EvNote("骰子盘（活动 " + schedule.EventId + "）：读不到配置表", true); continue; }
            string why;
            if (!EvItemAllowed(table.ItemType, out why)) { EvNote("骰子盘：" + why, true); continue; }
            string label = EvItemLabel(table.ItemType, table.ItemId);
            var rewards = new List<ὢὭὪὪὦὠὪὧὨὪὠ>();
            int plays = 0;
            bool stopped = false;
            while (plays < max && !EvStop(t) && EvStillOpen(schedule))
            {
                if (EvHave(table.ItemType, table.ItemId) < table.ItemCount) break;
                var consume = EvConsume(table.ItemType, table.ItemId, table.ItemCount, out why);
                if (consume == null) { EvNote("骰子盘：" + why, true); stopped = true; break; }
                int scheduleId = schedule.Id;
                yield return DailySend(t, "骰子盘掷骰（第 " + (plays + 1) + " 次）", EvCall("骰子盘掷骰", () => ὢὧὠὪὤὭὧὢὨὭὢ.ὠὨὯὧὠὥὪὨὣὠὫ(scheduleId, consume,
                    delegate(IList<ValueTuple<int, int>> moves, List<ὢὭὪὪὦὠὪὧὨὪὠ> stepRewards, List<ὢὭὪὪὦὠὪὧὨὪὠ> completeRewards)
                    {
                        try { EvAddRewards(rewards, stepRewards); EvAddRewards(rewards, completeRewards); } catch { }
                    },
                    delegate { })), true);
                if (!DailyOk()) { EvNote("骰子盘：第 " + (plays + 1) + " 次没成功（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); stopped = true; break; }
                plays++;
            }
            if (plays > 0) Got(t, "骰子盘掷 " + plays + " 次（花 " + label + "×" + (plays * table.ItemCount) + "）：" + EvRewardText(rewards));
            else if (!stopped) EvNote("骰子盘：" + label + " 不够掷一次（剩 " + EvHave(table.ItemType, table.ItemId) + "，一次 " + table.ItemCount + "）", false);
        }
    }

    // ---------- 宾果：与游戏「全部开」相同，一次请求开 min(道具够开几格, 剩几格) 格 ----------
    IEnumerator EvBingo(DailyTask t, int max)
    {
        var list = EvSchedules(Define_EventType.EventMiniGameBingo);
        if (list.Count == 0) yield break;
        evFound += list.Count;
        var ids = list.Select(s => s.Id).ToList();
        yield return DailySend(t, "刷新宾果", EvCall("刷新宾果", () => ὡὠὥὣὡὥὫὨὤὢὡ.ὠὭὧὯὭὩὯὭὤὧὠ(ids, delegate { })), true);
        if (!DailyOk()) { EvNote("宾果：查不到进度（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); yield break; }
        foreach (var schedule in list)
        {
            if (EvStop(t)) yield break;
            MiniGameBingoTable table = null;
            int maxClear = int.MaxValue;
            try { table = ὮὧὫὩὢὦὥὮὫὣὤ.ὤὩὣὣὡὩὩὤὯὦὦ(schedule.EventId); } catch { }
            if (table == null || table.ItemCount <= 0 || table.ColumnCount <= 0) { EvNote("宾果（活动 " + schedule.EventId + "）：读不到配置表", true); continue; }
            try { maxClear = ὮὧὫὩὢὦὥὮὫὣὤ.ὮὩὠὤὯὣὩὥὫὫὠ(table.BingoRewardGroupId); } catch { }
            string why;
            if (!EvItemAllowed(table.ItemType, out why)) { EvNote("宾果：" + why, true); continue; }
            string label = EvItemLabel(table.ItemType, table.ItemId);
            var rewards = new List<ὢὭὪὪὦὠὪὧὨὪὠ>();
            int requests = 0, opened = 0;
            bool stopped = false, finished = false;
            while (requests < max && !EvStop(t) && EvStillOpen(schedule))
            {
                MiniGameBingoDBInfo info = null;
                try { ὡὠὥὣὡὥὫὨὤὢὡ.ὮὯὡὭὤὮὣὫὭὬὢ(schedule.Id, out info); } catch { }
                // 游戏界面：通关次数超过上限就提示「已全部完成」不再开
                if (info != null && info.ClearCount > maxClear) { finished = true; break; }
                long can = EvHave(table.ItemType, table.ItemId) / table.ItemCount;
                long left = (long)table.ColumnCount * table.ColumnCount - (info == null ? 0 : info.OpenBingoBoardIndex.Count);
                long n = Math.Min(can, left);
                if (n <= 0) break;
                var consume = EvConsume(table.ItemType, table.ItemId, (int)(n * table.ItemCount), out why);
                if (consume == null) { EvNote("宾果：" + why, true); stopped = true; break; }
                int scheduleId = schedule.Id, count = (int)n;
                yield return DailySend(t, "宾果开 " + count + " 格", EvCall("宾果开格", () => ὡὠὥὣὡὥὫὨὤὢὡ.ὡὧὥὠὭὡὢὫὬὭὬ(scheduleId, count, consume,
                    delegate(MiniGameBingoDBInfo before, IList<int> openIndex, IList<MiniGameBingoLineInfo> lines, List<ὢὭὪὪὦὠὪὧὨὪὠ> spaceRewards, List<ὢὭὪὪὦὠὪὧὨὪὠ> completeRewards)
                    {
                        try { EvAddRewards(rewards, spaceRewards); EvAddRewards(rewards, completeRewards); } catch { }
                    },
                    delegate(int error) { })), true);
                if (!DailyOk()) { EvNote("宾果：开格没成功（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); stopped = true; break; }
                requests++;
                opened += count;
            }
            if (opened > 0) Got(t, "宾果开 " + opened + " 格（花 " + label + "×" + ((long)opened * table.ItemCount) + "）：" + EvRewardText(rewards));
            else if (finished) EvNote("宾果：已全部完成", false);
            else if (!stopped) EvNote("宾果：" + label + " 不够开一格（剩 " + EvHave(table.ItemType, table.ItemId) + "，一格 " + table.ItemCount + "）", false);
        }
    }

    // 拼图：这一版要凑的词是否已经凑齐（与游戏「换下一版」按钮的条件相同）
    static bool EvPuzzleWordDone(MiniGamePuzzleEventTable table, MiniPuzzleDBInfo info)
    {
        try
        {
            var group = ὤὭὪὥὦὠὧὨὤὫὯ.ὮὪὡὤὢὡὦὥὯὩὯ(table.PuzzleCompleteRewardGroupId, info.ClearCount);
            if (group == null) return false;
            return ὤὭὪὥὦὠὧὨὤὫὯ.ὪὡὭὪὬὦὫὯὮὣὠ(group.PuzzleRewardgroupId, info.PuzzleOpen);
        }
        catch { return false; }
    }

    // ---------- 拼图：与游戏「全部翻开」相同；只有这一版所有格子都翻完（不丢任何格子）才换下一版 ----------
    IEnumerator EvPuzzle(DailyTask t, int max)
    {
        var list = EvSchedules(Define_EventType.EventPuzzle);
        if (list.Count == 0) yield break;
        evFound += list.Count;
        var ids = list.Select(s => s.Id).ToList();
        yield return DailySend(t, "刷新拼图", EvCall("刷新拼图", () => ὤὬὣὦὢὬὥὪὫὦὭ.ὥὫὣὤὬὠὫὣὤὣὥ(ids, delegate { })), true);
        if (!DailyOk()) { EvNote("拼图：查不到进度（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); yield break; }
        foreach (var schedule in list)
        {
            if (EvStop(t)) yield break;
            MiniGamePuzzleEventTable table = null;
            int maxClear = 0;
            try { table = ὤὭὪὥὦὠὧὨὤὫὯ.ὮὧὮὭὩὢὤὨὧὦὥ(schedule.EventId); } catch { }
            if (table == null || table.ItemCount <= 0 || table.ColumnCount <= 0) { EvNote("拼图（活动 " + schedule.EventId + "）：读不到配置表", true); continue; }
            try { maxClear = ὤὭὪὥὦὠὧὨὤὫὯ.ὦὫὩὬὪὧὮὠὦὠὠ(table.PuzzleRewardGroupId); } catch { }
            string why;
            if (!EvItemAllowed(table.ItemType, out why)) { EvNote("拼图：" + why, true); continue; }
            string label = EvItemLabel(table.ItemType, table.ItemId);
            var rewards = new List<ὢὭὪὪὦὠὪὧὨὪὠ>();
            int requests = 0, opened = 0, renews = 0;
            bool stopped = false, finished = false;
            while (requests < max && !EvStop(t) && EvStillOpen(schedule))
            {
                MiniPuzzleDBInfo info = null;
                try { info = ὤὬὣὦὢὬὥὪὫὦὭ.ὩὦὠὠὠὨὬὠὠὦὪ(schedule.Id); } catch { }
                if (info == null) { EvNote("拼图（活动 " + schedule.EventId + "）：查不到进度", true); stopped = true; break; }
                bool allDone = false;
                try { allDone = ὤὭὪὥὦὠὧὨὤὫὯ.ὯὮὡὫὣὯὪὨὧὭὬ(table, info); } catch { }
                if (allDone) { finished = true; break; }
                long left = (long)table.ColumnCount * table.ColumnCount - info.PuzzleOpen.Count;
                if (left <= 0)
                {
                    // 这一版全翻完了：词凑齐且还没到最后一版才换下一版（换版不花道具）
                    if (info.ClearCount < maxClear && EvPuzzleWordDone(table, info))
                    {
                        int eventId = schedule.EventId, scheduleId = schedule.Id;
                        yield return DailySend(t, "拼图换下一版", EvCall("拼图换版", () => ὤὬὣὦὢὬὥὪὫὦὭ.ὢὫὤὥὣὦὡὬὬὠὨ(eventId, scheduleId,
                            delegate(MiniPuzzleDBInfo before, MiniPuzzleDBInfo after, HashSet<int> newOpen, List<ὢὭὪὪὦὠὪὧὨὪὠ> openRewards, List<ὢὭὪὪὦὠὪὧὨὪὠ> wordRewards) { })), true);
                        if (!DailyOk()) { EvNote("拼图：换下一版没成功（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); stopped = true; break; }
                        requests++;
                        renews++;
                        continue;
                    }
                    finished = info.ClearCount >= maxClear;
                    break;
                }
                long n = Math.Min(EvHave(table.ItemType, table.ItemId) / table.ItemCount, left);
                if (n <= 0) break;
                var consume = EvConsume(table.ItemType, table.ItemId, (int)(n * table.ItemCount), out why);
                if (consume == null) { EvNote("拼图：" + why, true); stopped = true; break; }
                int eventId2 = schedule.EventId, scheduleId2 = schedule.Id, count = (int)n;
                yield return DailySend(t, "拼图翻开 " + count + " 格", EvCall("拼图翻开", () => ὤὬὣὦὢὬὥὪὫὦὭ.ὢὬὨὩὠὧὣὨὦὨὧ(eventId2, scheduleId2, consume,
                    delegate(MiniPuzzleDBInfo before, MiniPuzzleDBInfo after, HashSet<int> newOpen, List<ὢὭὪὪὦὠὪὧὨὪὠ> openRewards, List<ὢὭὪὪὦὠὪὧὨὪὠ> wordRewards)
                    {
                        try { EvAddRewards(rewards, openRewards); EvAddRewards(rewards, wordRewards); } catch { }
                    })), true);
                if (!DailyOk()) { EvNote("拼图：翻开没成功（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); stopped = true; break; }
                requests++;
                opened += count;
            }
            if (opened > 0) Got(t, "拼图翻开 " + opened + " 格" + (renews > 0 ? "、换版 " + renews + " 次" : "") + "（花 " + label + "×" + ((long)opened * table.ItemCount) + "）：" + EvRewardText(rewards));
            else if (renews > 0) Got(t, "拼图换下一版 " + renews + " 次（没花道具）");
            else if (finished) EvNote("拼图：已全部完成", false);
            else if (!stopped) EvNote("拼图：" + label + " 不够翻一格（剩 " + EvHave(table.ItemType, table.ItemId) + "，一格 " + table.ItemCount + "）", false);
        }
    }

    // ---------- 轮盘：只用免费次数（MGRB_FREE，每次 1 抽，不带任何消耗品） ----------
    IEnumerator EvRoulette(DailyTask t, int max)
    {
        var list = EvSchedules(Define_EventType.EventMiniGameRoulette);
        if (list.Count == 0) yield break;
        evFound += list.Count;
        var ids = list.Select(s => s.Id).ToList();
        yield return DailySend(t, "刷新轮盘", EvCall("刷新轮盘", () => ὥὭὧὮὦὣὯὪὧὯὠ.ὦὨὤὬὬὢὥὮὦὩὭ(ids, delegate { })), true);
        if (!DailyOk()) { EvNote("轮盘：查不到免费次数（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); yield break; }
        foreach (var schedule in list)
        {
            if (EvStop(t)) yield break;
            var rewards = new List<ὢὭὪὪὦὠὪὧὨὪὠ>();
            int draws = 0;
            bool stopped = false;
            while (draws < max && !EvStop(t) && EvStillOpen(schedule))
            {
                int free = 0;
                try { var info = ὥὭὧὮὦὣὯὪὧὯὠ.ὤὢὦὮὩὩὪὩὡὩὭ(schedule.Id); free = info == null ? 0 : info.FreeApCount; } catch { }
                if (free <= 0) break;
                int scheduleId = schedule.Id, eventId = schedule.EventId;
                yield return DailySend(t, "轮盘免费转（第 " + (draws + 1) + " 次）", EvCall("轮盘免费转", () => ὥὭὧὮὦὣὯὪὧὯὠ.ὭὣὩὭὥὫὬὡὠὭὦ(scheduleId, eventId, Define_MiniGameRouletteDrawType.MgrbFree, 1,
                    delegate(List<ὢὭὪὪὦὠὪὧὨὪὠ> drawRewards, List<ὢὭὪὪὦὠὪὧὨὪὠ> accumulatedRewards, List<MiniGameRouletteRewardInfo> result)
                    {
                        try { EvAddRewards(rewards, drawRewards); EvAddRewards(rewards, accumulatedRewards); } catch { }
                    })), true);
                if (!DailyOk()) { EvNote("轮盘：免费转没成功（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); stopped = true; break; }
                draws++;
                // 防死循环：回应后免费次数没减少（缓存没更新）就停
                int after = 0;
                try { var info2 = ὥὭὧὮὦὣὯὪὧὯὠ.ὤὢὦὮὩὩὪὩὡὩὭ(schedule.Id); after = info2 == null ? 0 : info2.FreeApCount; } catch { }
                if (after >= free) { EvNote("轮盘：转完免费次数没减少，先停下（游戏里看一眼）", false); break; }
            }
            if (draws > 0) Got(t, "轮盘免费转 " + draws + " 次：" + EvRewardText(rewards));
            else if (!stopped) EvNote("轮盘：今天的免费次数已用完", false);
        }
    }

    // 竞速 / 跑酷 / 躲避：快速完成能领到几档奖励（照抄游戏界面的算法；0 档时游戏只弹提示、不发请求）
    static int EvQuickRewardRows(ὨὮὧὥὩὥὠὪὬὫὫ clearType, PackEventMiniGameTable table, MiniGameDBInfo info)
    {
        try
        {
            var rows = ὥὠὦὡὬὪὨὭὨὪὤ.ὥὡὡὫὢὦὡὫὡὢὧ(table.MiniGameRewardGroupId);
            if (rows == null) return 0;
            int last = info.LastRewardPoint, best = info.BestRecordValue, count = 0;
            foreach (var row in rows)
            {
                int point = row.Point;
                if (clearType == ὨὮὧὥὩὥὠὪὬὫὫ.Racing) { if (last > point || best < point) continue; }
                else if (clearType == ὨὮὧὥὩὥὠὪὬὫὫ.Run) { point = row.Point * 1000; if (last < point && best > point) continue; }
                else if (clearType == ὨὮὧὥὩὥὠὪὬὫὫ.Dodge) { point = row.Point * 1000; if (last > point || best < point) continue; }
                else continue;
                count++;
            }
            return count;
        }
        catch { return 0; }
    }

    // ---------- 竞速（Racing）/ 跑酷（Run）/ 躲避（Dodge）小游戏的「快速完成」：按最佳纪录直接结算，每天一次、不花东西 ----------
    IEnumerator EvQuickReward(DailyTask t)
    {
        var racing = new List<EventScheduleDBInfo>();
        var running = new List<EventScheduleDBInfo>();
        var types = new Dictionary<int, ὨὮὧὥὩὥὠὪὬὫὫ>();
        var tables = new Dictionary<int, PackEventMiniGameTable>();
        int other = 0;
        foreach (var schedule in EvSchedules(Define_EventType.EventMiniGame))
        {
            PackEventMiniGameTable table = null;
            try { table = ὥὠὦὡὬὪὨὭὨὪὤ.ὩὨὣὮὩὢὮὢὣὭὬ(schedule.EventId); } catch { }
            if (table == null) continue;
            var clearType = (ὨὮὧὥὩὥὠὪὬὫὫ)table.EventClearType;
            if (clearType == ὨὮὧὥὩὥὠὪὬὫὫ.Racing) racing.Add(schedule);
            else if (clearType == ὨὮὧὥὩὥὠὪὬὫὫ.Run || clearType == ὨὮὧὥὩὥὠὪὬὫὫ.Dodge) running.Add(schedule);
            else { other++; continue; }
            types[schedule.Id] = clearType;
            tables[schedule.Id] = table;
        }
        if (other > 0) EvNote("另有 " + other + " 个活动小游戏要实时操作、游戏没有快速完成，跳过", false);
        if (racing.Count + running.Count == 0) yield break;
        evFound += racing.Count + running.Count;
        // 竞速和跑酷 / 躲避共用同一个缓存，刷新会清空，所以先刷竞速、领完再刷跑酷
        for (int pass = 0; pass < 2; pass++)
        {
            if (EvStop(t)) yield break;
            var list = pass == 0 ? racing : running;
            if (list.Count == 0) continue;
            var ids = list.Select(s => s.Id).ToList();
            string kind = pass == 0 ? "竞速小游戏" : "跑酷 / 躲避小游戏";
            if (pass == 0) yield return DailySend(t, "刷新" + kind, EvCall("刷新" + kind, () => ὠὣὣὠὨὨὠὢὪὨὪ.ὯὧὥὣὭὫὬὧὩὡὮ(ids, delegate { })), true);
            else yield return DailySend(t, "刷新" + kind, EvCall("刷新" + kind, () => ὠὣὣὠὨὨὠὢὪὨὪ.ὧὬὤὤὢὭὢὩὩὯὮ(ids, delegate { })), true);
            if (!DailyOk()) { EvNote(kind + "：查不到纪录（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); continue; }
            foreach (var schedule in list)
            {
                if (EvStop(t)) yield break;
                if (!EvStillOpen(schedule)) continue;
                MiniGameDBInfo info = null;
                try { info = ὠὣὣὠὨὨὠὢὪὨὪ.ὧὬὭὣὢὦὬὠὭὡὮ(schedule.Id); } catch { }
                if (info == null) { EvNote(kind + "（活动 " + schedule.EventId + "）：没有纪录", false); continue; }
                if (!info.IsPossibleQuickReward) { EvNote(kind + "：今天的快速完成已领过", false); continue; }
                if (EvQuickRewardRows(types[schedule.Id], tables[schedule.Id], info) <= 0) { EvNote(kind + "：最佳纪录没有新的奖励档（先去玩一次刷新纪录）", false); continue; }
                int scheduleId = schedule.Id;
                if (pass == 0) yield return DailySend(t, kind + "快速完成", EvCall(kind + "快速完成", () => ὠὣὣὠὨὨὠὢὪὨὪ.ὥὧὧὤὦὢὢὠὯὬὧ(scheduleId, delegate { })), true);
                else yield return DailySend(t, kind + "快速完成", EvCall(kind + "快速完成", () => ὠὣὣὠὨὨὠὢὪὨὪ.ὧὢὩὭὭὨὭὤὡὯὤ(scheduleId, delegate { })), true);
                if (!DailyOk()) { EvNote(kind + "：快速完成没成功（" + (dailySent ? "服务器没回应或拒绝" : "游戏没发请求") + "）", true); continue; }
                // 游戏的回应处理只把奖励给弹窗看，这里从回应数据里再读一遍奖励明细
                var rewards = new List<ὢὭὪὪὦὠὪὧὨὪὠ>();
                try
                {
                    if (dailyReply != null && dailyReply.Data != null)
                    {
                        RewardDBInfoBundle bundle = pass == 0
                            ? MiniGameFieldQuickRewardResponse.Parser.ParseFrom(dailyReply.Data).RewardInfoBundle
                            : MiniGameRunQuickRewardResponse.Parser.ParseFrom(dailyReply.Data).RewardInfoBundle;
                        if (bundle != null) ὧὮὯὨὡὮὥὩὢὢὡ.ὠὥὭὢὬὡὨὧὬὯὢ(bundle, ref rewards);
                    }
                }
                catch { }
                Got(t, kind + "快速完成：" + EvRewardText(rewards));
            }
        }
    }

    // ==================== 今日任务（只读状态） ====================
    // 游戏里今日任务（任务板）只有「接受 → 去做 → 交付」，没有快速通关函数；IsQuickPlay 的 QuestClear 是主线 / 支线剧情的快速通关，与今日任务无关。
    // 所以这一项不发任何会改变进度的请求：缓存过期时只发一次查询（与打开任务板相同），然后报告还能接几个、进行中几个。
    IEnumerator DailyTodayQuest(DailyTask t)
    {
        bool stale = true;
        try
        {
            long end = ὬὯὦὦὣὣὫὧὭὩὬ.ὤὣὥὧὨὩὭὦὦὥὤ;
            stale = end <= 0 || ὧὥὪὬὥὩὫὦὫὨὧ.ὤὮὩὯὥὧὠὦὠὫὨ.Now().Ticks > end;
        }
        catch { }
        if (stale)
        {
            yield return DailySend(t, "刷新今日任务", EvCall("刷新今日任务", () => ὬὯὦὦὣὣὫὧὭὩὬ.ὮὠὪὦὮὡὦὯὢὯὡ(delegate { })), true);
            if (!DailyOk()) { t.Result = "今日任务查不到（任务板没开放或服务器没回应）"; yield break; }
        }
        int limit = 0, remain = 0, doing = 0;
        try
        {
            limit = ὣὢὠὠὨὧὠὪὠὢὯ.ὡὠὯὩὯὩὧὡὤὧὠ;
            remain = ὬὯὦὦὣὣὫὧὭὩὬ.ὣὤὩὭὢὫὬὧὧὧὩ;
            var list = ὬὯὦὦὣὣὫὧὭὩὬ.ὫὠὥὦὩὡὨὩὢὩὡ;
            doing = list == null ? 0 : list.Count;
        }
        catch (Exception error) { t.Result = "读今日任务出错：" + error.Message; yield break; }
        if (remain <= 0 && doing == 0)
        {
            t.State = "already";
            t.Result = "今天的今日任务都做完了（上限 " + limit + " 个）";
            yield break;
        }
        t.Result = "今日任务还能接 " + Math.Max(0, remain) + " 个、进行中 " + doing + " 个（上限 " + limit + "）——游戏没有今日任务的快速通关，要在任务板接了去做";
    }

    // ==================== 救赎之塔：快速通关能用的层 ====================
    // 游戏大厅（RogueLikeLobbyMainPage.SetEnterButtonState）只在「不在挑战中」且 MaxRewardLevel ≥ 选中层时点亮快速通关，
    // 所以能快速通关的最高层就是 MaxRewardLevel（不超过配置表最高层）；0 = 服务器说本赛季还没有可快速通关的层（游戏里按钮也是灰的）。
    static int RogueQuickClearFloor()
    {
        try
        {
            int floor = ὥὮὩὤὦὫὯὬὡὪὠ.ὩὨὢὮὭὡὡὮὬὥὩ;
            int top = 0;
            try { top = ὥὫὥὠὮὤὧὠὦὨὧ.ὤὠὡὠὨὥὪὢὠὦὠ(); } catch { }
            if (top > 0 && floor > top) floor = top;
            return floor < 0 ? 0 : floor;
        }
        catch { return 0; }
    }

    // 诊断文字：读到 0 时写进结果 / 日志，方便判断是赛季刚重置、还在挑战中，还是字段读错
    static string RogueQuickClearDiag()
    {
        var parts = new List<string>();
        try { parts.Add("可快速通关层 MaxRewardLevel=" + ὥὮὩὤὦὫὯὬὡὪὠ.ὩὨὢὮὭὡὡὮὬὥὩ); } catch { parts.Add("MaxRewardLevel 读不到"); }
        try { parts.Add("最高挑战层 MaxTryLevel=" + ὥὮὩὤὦὫὯὬὡὪὠ.ὯὦὫὮὥὫὩὧὨὣὣ); } catch { }
        try { parts.Add("上次层 Level=" + ὥὮὩὤὦὫὯὬὡὪὠ.ὭὠὯὬὦὯὭὪὯὣὪ); } catch { }
        try { parts.Add("配置表最高层=" + ὥὫὥὠὮὤὧὠὦὨὧ.ὤὠὡὠὨὥὪὢὠὦὠ()); } catch { }
        try { parts.Add("大厅记的层 RL_LatestPlayLevel=" + ὨὠὡὠὡὩὯὨὮὮὮ.ὭὨὪὣὬὧὪὯὬὬὣ("RL_LatestPlayLevel", 0)); } catch { }
        try
        {
            bool idle = ὥὮὩὤὦὫὯὬὡὪὠ.ὠὬὪὮὢὯὥὥὪὪὤ();
            var state = ὥὮὩὤὦὫὯὬὡὪὠ.ὨὤὩὡὯὡὦὥὤὢὧ;
            parts.Add(idle ? "不在挑战中" : "正在挑战中（第 " + (state == null ? 0 : state.Floor) + " 层，大厅不给快速通关）");
        }
        catch { }
        try
        {
            parts.Add("免费券=" + ὩὣὦὮὡὬὦὮὦὭὢ.ὦὯὠὫὡὮὥὩὢὥὧ(ὥὢὩὬὬὣὦὮὢὫὪ.RoguelikeTicketFree, false)
                + "，一次 " + ὥὫὥὠὮὤὧὠὦὨὧ.ὭὩὨὫὤὬὡὯὨὪὥ.RoguelikeApCount);
        }
        catch { }
        return string.Join("，", parts.ToArray());
    }

    // ==================== 活动关卡扫荡后的本地 AP ====================
    // 扫荡回应（QuickBattleResponse）不带 AP，游戏界面是自己在本地扣（EventMainBaseUI 扣货币动画结束时调 ὩὩὠὦὠὢὯὡὮὣὥ）。
    // 一键日常不走界面，不扣的话 UserInfo 里的免费活动 AP 一直是旧值：「今天还剩」显示错，再跑一次会按旧值算次数、服务器转去扣付费 / 囤积 AP。
    // 用法：DailyEventSweep 里 DailyOk() 成功后调 EventApAfterSweep((long)count * pick.Cost)。
    static void EventApAfterSweep(long spent)
    {
        if (spent <= 0) return;
        try { ὩὣὦὮὡὬὦὮὦὭὢ.ὩὩὠὦὠὢὯὡὮὣὥ(ὥὢὩὬὬὣὦὮὢὫὪ.FreeEventAP, spent); } catch { }
    }
}
