using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 一键日常的活动流程（助手 0.6.4，用户 12-06：「先获取一共都有什么活动，然后再全部领取并做完，防止出现活动过期的情况」）。
// 起因：0.6.3 的「活动兑换」排在「活动任务」前面，兑换时 3.5 周年兑换所硬币还是 0，记成「今天已做过」；
// 随后活动任务才把硬币领下来，兑换所一个没换。现在活动这一块按三步走：
//   ① 活动一览 eventlist：和游戏「活动」界面左边那一栏同一份清单（ὮὦὡὡὡὮὭὩὣὥὫ.ὢὠὥὤὮὡὨὣὫὦὩ() 再按日程开放判断
//      ὣὧὥὨὪὨὤὥὦὤὨ.ὫὨὥὯὧὮὤὯὬὠὨ 过滤，EventUI 里同一写法），列出每个活动的类型、名字、还剩多久、由哪一项处理，
//      写进 daily-status.json 的 events（终端日常页「活动一览」卡片）。只读游戏缓存，不发请求。
//   ② 领取在前、花掉在后：烟花 → 活动商店免费 → 活动扫荡 → 活动任务 → 活动小游戏 → 活动兑换（顺序在 DailyTasks.cs）。
//   ③ 活动收尾 eventwrap：排在邮件之后。再领一次活动任务（兑换 / 小游戏刚做完的），代币有新的就再兑一次；
//      最后重新列一遍，3 天内结束、还有奖励没领 / 代币没换 / 道具没玩的活动标红提醒（DailyTask.Alert）。
// 混淆名对应客户端 1F4C8DDE（tools/snapshot.ps1 锁定的版本），游戏更新后要重新核对。全部未实机验证。
public sealed partial class GearAssistant
{
    const double EventWarnHours = 72;      // 这么多小时内结束的活动，收尾时还有剩就提醒
    const double EventLastDayHours = 24;   // 兑换剩不到这么多小时、活动商店也不比它晚结束：不再给商店留代币（DailyEventShop.cs）

    static List<JObject> dailyEvents;      // daily-status.json 的 events
    static DateTime dailyEventsAt = DateTime.MinValue;

    sealed class OpenEvent
    {
        public int TableId, Type, EventId, SubType, ScheduleId, SortId;
        public string Name = "", Banner = "", TypeName = "", Task = "", Note = "", State = "", Leftover = "";
        public long EndMs;            // 活动结束：Unix 毫秒（EventScheduleDBInfo.EndDate）
        public double HoursLeft;      // 离结束还有几小时（按游戏的服务器时间）
    }

    sealed class EventScan
    {
        public List<OpenEvent> Events = new List<OpenEvent>();
        public string Error;
    }

    // Define_EventType 的中文名
    static string EventTypeName(int type)
    {
        switch (type)
        {
            case 0: return "登录签到";
            case 1: return "限时签到";
            case 3: return "全服加成";
            case 4: return "活动任务";
            case 5: return "活动通行证";
            case 6: return "掉落加成";
            case 7: return "兑换";
            case 8: return "礼包";
            case 9: return "活动关卡";
            case 10: return "活动剧情";
            case 11: return "小游戏";
            case 12: return "骰子盘";
            case 13: return "宾果";
            case 14: return "野外拾取";
            case 15: return "活动商店";
            case 16: return "阶梯招募";
            case 17: return "拼图";
            case 18: return "充值活动";
            case 19: return "轮盘";
            case 20: return "战术宾果";
            case 21: return "野外刷怪";
            case 22: return "烟花";
            case 23: return "角色投票";
            case 24: return "好感特别篇";
            case 25: return "活跃加成";
            default: return "类型 " + type;
        }
    }

    // 这类活动由一键日常的哪一项处理（返回任务编号）；不处理的返回空串，note 写原因
    static string EventHandledBy(int type, int subType, out string note)
    {
        note = "";
        switch (type)
        {
            case 0: case 1: note = "游戏登录时自己签到，不用领"; return "";
            case 3: case 6: case 25: note = "开着就生效，不用领"; return "";
            case 4: return "eventmission";
            case 5: note = "活动通行证的奖励在「通行证奖励」一项里领"; return "pass";
            case 7:
                if (subType == 0) return "eventspend";
                note = subType == 3 ? "钻石兑换，不碰" : "幸运抽奖（代币来自付费礼包），不碰";
                return "";
            case 8: note = "礼包，不碰"; return "";
            case 9: note = "剧情 / 挑战要自己打；扫荡只花免费活动 AP"; return "eventsweep";
            case 10: note = "活动剧情要自己看"; return "";
            case 11: case 12: case 13: case 17: case 19: return "eventspend";
            case 14: note = "要在野外地图上捡"; return "";
            case 15: note = "免费商品在「领取奖励和代币」里领；限购商品要的代币，兑换时先留着"; return "eventmission";
            case 16: note = "招募，不碰"; return "";
            case 18: note = "充值活动，不碰"; return "";
            case 20: note = "战术宾果要自己打"; return "";
            case 21: note = "野外刷怪要自己打"; return "";
            case 22: note = "烟花在「领取奖励和代币」里领"; return "eventmission";
            case 23: note = "投票要自己投"; return "";
            case 24: note = "好感特别篇要自己看"; return "";
            default: note = "助手还不认识这类活动"; return "";
        }
    }

    // 文本表取名（富文本标签、换行去掉）；取不到返回空串
    static string EventText(int textId, bool local)
    {
        if (textId <= 0) return "";
        try
        {
            string text = local ? ὨὧὣὮὢὬὣὩὯὦὩ.ὦὠὢὡὬὮὦὧὢὨὬ(textId) : ὨὧὣὮὢὬὣὩὯὦὩ.ὩὠὢὩὣὡὡὢὭὯὪ(textId);
            if (string.IsNullOrEmpty(text)) return "";
            text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", "");
            return System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        }
        catch { return ""; }
    }

    static string HoursLeftText(double hours)
    {
        if (hours <= 0) return "已结束";
        if (hours < 1) return "剩不到 1 小时";
        int total = (int)Math.Floor(hours);
        int days = total / 24, rest = total % 24;
        if (days == 0) return "剩 " + rest + " 小时";
        return "剩 " + days + " 天" + (rest > 0 ? " " + rest + " 小时" : "");
    }

    // 读出现在开放中的活动（和游戏「活动」界面左边那一栏同一份清单），按结束时间从早到晚排
    static EventScan ScanOpenEvents()
    {
        var scan = new EventScan();
        List<EventTable> rows;
        DateTime now;
        try
        {
            rows = ὮὦὡὡὡὮὭὩὣὥὫ.ὢὠὥὤὮὡὨὣὫὦὩ();
            now = ὧὥὪὬὥὩὫὦὫὨὧ.ὤὮὩὯὥὧὠὦὠὫὨ.Now();
        }
        catch (Exception error) { scan.Error = error.Message; return scan; }
        if (rows == null) return scan;
        var seen = new HashSet<int>();
        foreach (var row in rows)
        {
            try
            {
                if (row == null || !seen.Add(row.Id)) continue;
                EventScheduleDBInfo schedule = ὣὧὥὨὪὨὤὥὦὤὨ.ὬὪὩὥὩὪὠὣὢὥὣ((Define_EventType)row.EventType, row.EventId);
                if (schedule == null || !ὣὧὥὨὪὨὤὥὦὤὨ.ὫὨὥὯὧὮὤὯὬὠὨ(schedule)) continue;
                var e = new OpenEvent
                {
                    TableId = row.Id,
                    Type = row.EventType,
                    EventId = row.EventId,
                    SubType = row.EventSubType,
                    ScheduleId = schedule.Id,
                    SortId = row.SortId,
                    EndMs = schedule.EndDate,
                    HoursLeft = (ὧὥὪὬὥὩὫὦὫὨὧ.ὤὮὩὯὥὧὠὦὠὫὨ.UnixTimeStampToDateTime(schedule.EndDate) - now).TotalHours,
                    TypeName = EventTypeName(row.EventType),
                    Name = EventText(row.EventNameTextId, false),
                    Banner = EventText(row.BannerFontLocalTextId, true)
                };
                if (e.Name == "") e.Name = e.Banner != "" ? e.Banner : "活动 " + e.EventId;
                string note;
                e.Task = EventHandledBy(e.Type, e.SubType, out note);
                e.Note = note;
                scan.Events.Add(e);
            }
            catch { }   // 表里有、数据对不上的旧活动
        }
        scan.Events.Sort(delegate(OpenEvent a, OpenEvent b)
        {
            int c = a.EndMs.CompareTo(b.EndMs);
            return c != 0 ? c : a.SortId.CompareTo(b.SortId);
        });
        FillEventStates(scan.Events);
        return scan;
    }

    // 每个活动现在的进度，以及「快结束了还有剩」的东西（只读游戏缓存）
    static void FillEventStates(List<OpenEvent> events)
    {
        Dictionary<int, ExchangeBox> boxes = null;
        foreach (var e in events)
        {
            try
            {
                switch (e.Type)
                {
                    case 4:
                    {
                        int ready = ὮὬὡὤὩὨὮὤὪὨὫ.ὠὤὣὠὥὧὠὢὬὯὦ(e.EventId);
                        bool clear = false;
                        try { clear = ὣὧὥὨὪὨὤὥὦὤὨ.ὭὣὬὠὩὫὮὬὥὠὧ(Define_EventType.EventMission, e.EventId); } catch { }
                        e.State = ready > 0 ? "有 " + ready + " 个任务奖励可领" : clear ? "任务全部完成" : "任务进行中";
                        if (ready > 0) e.Leftover = "还有 " + ready + " 个任务奖励没领";
                        break;
                    }
                    case 7:
                    {
                        if (e.SubType != 0) break;
                        if (boxes == null)
                        {
                            boxes = new Dictionary<int, ExchangeBox>();
                            foreach (var b in ReadExchangeBoxes().Boxes) if (!boxes.ContainsKey(b.EventId)) boxes[b.EventId] = b;
                        }
                        ExchangeBox box;
                        if (!boxes.TryGetValue(e.EventId, out box)) { e.State = "兑换要花付费 / 钻石类道具，不自动兑"; break; }
                        var page = ReadExchangePage(box);
                        if (page.Error != null) break;
                        bool more = page.Remain > 0 || box.Repeatable;
                        e.State = "持有「" + box.CostName + "」" + page.Have + " 个；" + (page.Remain > 0 ? "第 " + page.Page + " 页还能兑 " + page.Remain + " 次" : box.Repeatable ? "第 " + page.Page + " 页兑完，可翻下一页" : "已全部兑完");
                        if (more && page.Have >= box.CostEach)
                        {
                            long reserve = EventShopReserve(box).Coins;
                            e.Leftover = "还有 " + page.Have + " 个「" + box.CostName + "」没换" + (reserve > 0 ? "（其中 " + reserve + " 留给活动商店的限购商品，要自己去买）" : "");
                        }
                        break;
                    }
                    case 12: case 13: case 17: case 19:
                        if (ὣὧὥὨὪὨὤὥὦὤὨ.ὧὪὡὫὮὦὣὡὢὫὡ((Define_EventType)e.Type, e.EventId)) { e.State = "背包里有道具可以玩"; e.Leftover = "还有小游戏道具没用完"; }
                        break;
                    case 15:
                    {
                        var shop = ScanFreeShop(e.EventId);
                        if (shop.Error == null && shop.Picks.Count > 0) { e.State = "有 " + shop.Picks.Count + " 件免费商品没领"; e.Leftover = e.State; }
                        break;
                    }
                    case 22:
                        if (ὣὢὨὮὣὠὣὣὠὫὢ.ὬὬὣὧὫὭὭὥὣὨὦ(e.EventId)) e.State = "今天已领";
                        else { e.State = "今天还没领"; e.Leftover = "今天的烟花奖励没领"; }
                        break;
                }
            }
            catch { }
        }
    }

    string EventTaskName(string id)
    {
        if (id == "") return "";
        var task = dailyTasks.FirstOrDefault(x => x.Id == id);
        return task == null ? id : task.Name;
    }

    bool DailyTaskOn(string id)
    {
        var task = dailyTasks.FirstOrDefault(x => x.Id == id);
        return task != null && task.Enabled;
    }

    // 写进 daily-status.json：终端「活动一览」卡片按 endsAt 自己算剩余时间
    void PublishEvents(List<OpenEvent> events)
    {
        var list = new List<JObject>();
        var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var e in events)
            list.Add(J("id", e.TableId, "type", e.Type, "typeName", e.TypeName, "eventId", e.EventId, "name", e.Name, "banner", e.Banner,
                "endsAt", epoch.AddMilliseconds(e.EndMs).ToString("o"), "hoursLeft", Math.Round(e.HoursLeft, 1),
                "task", e.Task == "" ? null : e.Task, "taskName", e.Task == "" ? null : EventTaskName(e.Task), "taskOn", e.Task != "" && DailyTaskOn(e.Task),
                "note", e.Note, "state", e.State, "leftover", e.Leftover == "" ? null : e.Leftover));
        dailyEvents = list;
        dailyEventsAt = DateTime.UtcNow;
    }

    string EventLine(OpenEvent e)
    {
        string who = e.Task != "" ? "由「" + EventTaskName(e.Task) + "」做" + (DailyTaskOn(e.Task) ? "" : "（这项关着）") : "助手不处理";
        return "[" + e.TypeName + "] " + e.Name + "（活动 " + e.EventId + "，" + HoursLeftText(e.HoursLeft) + "）" + who +
            (e.Note != "" ? "：" + e.Note : "") + (e.State != "" ? "；现在：" + e.State : "");
    }

    // ================= ① 活动一览 =================
    IEnumerator DailyEventList(DailyTask t)
    {
        var scan = ScanOpenEvents();
        if (scan.Error != null) { t.State = "fail"; t.Result = "读取活动清单出错：" + scan.Error; yield break; }
        PublishEvents(scan.Events);
        if (scan.Events.Count == 0) { t.Result = "现在没有开放中的活动"; yield break; }
        foreach (var e in scan.Events) DailyLog(t.Name + "：" + EventLine(e));
        var kinds = scan.Events.GroupBy(e => e.TypeName).Select(g => g.Key + " " + g.Count()).ToArray();
        var manual = scan.Events.Where(e => e.Task == "" && e.Note != "" && !e.Note.Contains("不用领") && !e.Note.Contains("不碰")).Select(e => e.Name + "（" + e.Note + "）").ToArray();
        var soon = scan.Events.Where(e => e.HoursLeft <= EventWarnHours).Select(e => e.Name + " " + HoursLeftText(e.HoursLeft)).ToArray();
        t.Done = scan.Events.Count;
        t.Result = "开放中的活动 " + scan.Events.Count + " 个：" + string.Join("、", kinds) +
            "；最早结束：" + scan.Events[0].Name + "（" + HoursLeftText(scan.Events[0].HoursLeft) + "）" +
            (soon.Length > 0 ? "；3 天内结束 " + soon.Length + " 个：" + SettleShort(string.Join("、", soon), 80) : "") +
            (manual.Length > 0 ? "；要自己动手的：" + SettleShort(string.Join("、", manual), 120) : "");
        yield break;
    }

    // ================= ③ 活动收尾 =================
    IEnumerator DailyEventWrap(DailyTask t)
    {
        var parts = new List<string>();
        // 再领一次活动任务：兑换 / 小游戏 / 邮件之后刚完成的
        if (DailyTaskOn("eventmission") && !dailyStopAsked)
        {
            var pass = new MissionPass();
            yield return RunEventMissions(t, pass);
            if (pass.Claimed.Count > 0) { t.Done += pass.Claimed.Count; parts.Add("补领活动任务：" + string.Join("、", pass.Claimed.ToArray())); }
        }
        // 再兑一次：上一步领到的、邮件里来的代币
        if (DailyTaskOn("eventspend") && DailyFlag("eventExchange", true) && !dailyStopAsked)
        {
            var run = new ExchangeRun { Quiet = true };
            yield return RunEventExchange(t, run);
            if (run.Error != null) parts.Add(run.Error);
            if (run.Total > 0)
            {
                t.Done += run.Total;
                string text = SettleShort(SettleRewardText(run.Rewards), 120);
                parts.Add("补兑 " + run.Total + " 次" + (text != "" ? "：" + text : ""));
            }
            if (run.Failed) { t.State = "fail"; parts.Add("兑换停下：" + string.Join("；", run.Endings.ToArray())); }
        }
        // 重新列一遍：快结束还有剩的标红
        var scan = ScanOpenEvents();
        if (scan.Error != null) parts.Add("重新读活动清单出错：" + scan.Error);
        else
        {
            PublishEvents(scan.Events);
            var left = scan.Events.Where(e => e.HoursLeft <= EventWarnHours && e.Leftover != "").ToList();
            foreach (var e in left) DailyLog(t.Name + "：快结束了还有剩——" + e.Name + "（" + HoursLeftText(e.HoursLeft) + "）：" + e.Leftover);
            if (left.Count > 0)
                t.Alert = left.Count + " 个活动 3 天内结束还有剩：" + SettleShort(string.Join("；", left.Select(e => e.Name + "（" + HoursLeftText(e.HoursLeft) + "）" + e.Leftover).ToArray()), 220);
            else parts.Add(scan.Events.Count == 0 ? "现在没有开放中的活动" : "3 天内结束的活动都清完了");
        }
        if (t.Done == 0 && t.State != "fail") parts.Insert(0, "没有要补领 / 补兑的");
        t.Result = string.Join("；", parts.ToArray());
    }
}
