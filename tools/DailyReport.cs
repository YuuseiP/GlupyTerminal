using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

// 一键日常的结束摘要、报表、存活标记、单项超时报警（助手 0.1.17）
// D1 summary：DailyEnd 生成，写进 daily-status.json 顶层 summary
// D2 报表：captures/account/daily-report.json（最近 7 天、每天最多 30 轮，每项带耗时和这一项期间的日志行）
// D3 存活标记：captures/account/daily-alive.json，每项开始时写、每 5 秒刷新 beat，DailyEnd 删掉；插件启动时发现残留 = 上次游戏中途关闭 / 崩溃
// D4 超时报警：每项有时间上限，超了只写日志 + 状态里的 stuck，不停任务；计时不含「等后台战斗打完」和「战斗中暂停」
public sealed partial class GearAssistant
{
    string dailyReportPath, dailyAlivePath;
    JObject dailyReport;                       // 报表整个文件
    JObject dailyRunObj;                       // 这一轮在报表里的那一条
    string dailyRunId = "", dailyRunFrom = "";
    List<DailyTask> dailyRunList = new List<DailyTask>();
    DailyTask dailyItemTask;                   // 正在计时 / 记日志的这一项；null = 没有
    List<string> dailyItemLog;
    int dailyItemIndex;
    JObject dailyAlive;
    float nextDailyAlive;
    float dailyTaskClock = -1f, dailyHoldFrom;
    bool dailyTaskHold, dailyStuckReported;
    JObject dailyStuck, dailySummary, dailyInterrupted;

    const int ReportDays = 7, ReportRunsPerDay = 30, ReportItemLogLines = 15;

    static string DailyUtc(DateTime time) { return time.ToUniversalTime().ToString("o"); }

    // 不把 ISO 时间串转成 Date：读回再写，格式原样
    static JObject ParseJsonKeepText(string text)
    {
        using (var reader = new Newtonsoft.Json.JsonTextReader(new StringReader(text)))
        {
            reader.DateParseHandling = Newtonsoft.Json.DateParseHandling.None;
            return JObject.Load(reader);
        }
    }

    static DateTime DailyParseUtc(string text)
    {
        DateTime at;
        if (!DateTime.TryParse(text ?? "", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out at)) return DateTime.MinValue;
        return at.Kind == DateTimeKind.Local ? at.ToUniversalTime() : at;
    }

    static string DailyClock(string utcText, string format)
    {
        var at = DailyParseUtc(utcText);
        return at == DateTime.MinValue ? "?" : at.ToLocalTime().ToString(format);
    }

    void DailyReportInit(string folder)
    {
        dailyReportPath = Path.Combine(folder, "daily-report.json");
        dailyAlivePath = Path.Combine(folder, "daily-alive.json");
        try { DailyLog("游戏后台运行设置：runInBackground = " + Application.runInBackground); } catch { }
        LoadDailyReport();
        try { RecoverDailyAlive(); } catch (Exception error) { log.LogWarning("读 daily-alive.json 失败：" + error.Message); }
    }

    void LoadDailyReport()
    {
        dailyReport = null;
        try
        {
            if (File.Exists(dailyReportPath))
            {
                var data = ParseJsonKeepText(File.ReadAllText(dailyReportPath));
                if (data["days"] is JArray) dailyReport = data;
            }
        }
        catch (Exception error) { log.LogWarning("读 daily-report.json 失败，从空报表开始：" + error.Message); }
        if (dailyReport == null) dailyReport = J("kind", "daily-report", "at", DailyUtc(DateTime.Now), "days", new JArray());
    }

    void WriteDailyReport()
    {
        try
        {
            if (dailyReport == null) return;
            dailyReport["kind"] = "daily-report";
            dailyReport["at"] = DailyUtc(DateTime.Now);
            WriteAtomic(dailyReportPath, dailyReport.ToString());
        }
        catch (Exception error) { log.LogWarning("写 daily-report.json 失败：" + error.Message); }
    }

    // 把一轮放进报表：按本机日期找那一天（没有就新建、放最前面），每天最多 30 轮丢最旧的，最多保留 7 天
    void AddRunToReport(JObject run, DateTime startedLocal)
    {
        if (dailyReport == null) LoadDailyReport();
        var days = (JArray)dailyReport["days"];
        string date = startedLocal.ToString("yyyy-MM-dd");
        JObject day = null;
        foreach (var token in days)
        {
            var d = token as JObject;
            if (d != null && (string)d["date"] == date) { day = d; break; }
        }
        if (day == null)
        {
            day = J("date", date, "runs", new JArray());
            int at = 0;
            while (at < days.Count && string.CompareOrdinal((string)((JObject)days[at])["date"], date) > 0) at++;
            days.Insert(at, day);
        }
        var runs = day["runs"] as JArray;
        if (runs == null) { runs = new JArray(); day["runs"] = runs; }
        runs.Add(run);
        while (runs.Count > ReportRunsPerDay) runs.RemoveAt(0);
        while (days.Count > ReportDays) days.RemoveAt(days.Count - 1);
    }

    JObject FindReportRun(string runId)
    {
        if (dailyReport == null || runId == "") return null;
        var days = dailyReport["days"] as JArray;
        if (days == null) return null;
        foreach (var dayToken in days)
        {
            var runs = ((JObject)dayToken)["runs"] as JArray;
            if (runs == null) continue;
            foreach (var runToken in runs)
            {
                var run = runToken as JObject;
                if (run != null && (string)run["runId"] == runId) return run;
            }
        }
        return null;
    }

    // ---------- 一轮开始 / 结束 ----------
    void DailyRunBegin(string from)
    {
        try
        {
            dailyRunId = dailyStartedAt.ToString("yyyyMMdd-HHmmss");
            dailyRunFrom = from ?? "";
            dailyItemTask = null; dailyItemLog = null; dailyStuck = null; dailyStuckReported = false; dailyTaskHold = false;
            if (dailyRunFull) dailyInterrupted = null;   // 下一次整轮开始才清掉「上次意外中断」
            dailyRunObj = J("runId", dailyRunId, "full", dailyRunFull, "from", dailyRunFrom, "startedAt", DailyUtc(dailyStartedAt), "endedAt", null,
                "message", "", "stopped", false, "interrupted", false, "items", new JArray());
            AddRunToReport(dailyRunObj, dailyStartedAt);
        }
        catch (Exception error) { log.LogWarning("一键日常报表开始失败：" + error.Message); }
    }

    // DailyEnd 调：收掉没结束的那一项、生成摘要、写报表、删存活标记
    void DailyReportEnd(string message, int level)
    {
        try
        {
            if (dailyItemTask != null) DailyItemEnd(dailyItemTask, false);
            dailyTaskHold = false;
            dailyStuck = null;
            bool stopped = dailyStopAsked || !message.StartsWith("这一轮做完了");
            int done = dailyRunList.Count(t => t.State == "done"), already = dailyRunList.Count(t => t.State == "already");
            var failedTasks = dailyRunList.Where(t => t.State == "fail").ToList();
            var names = new JArray();
            foreach (var t in failedTasks) names.Add(t.Name);
            dailySummary = J("runId", dailyRunId, "full", dailyRunFull, "from", dailyRunFrom, "endedAt", DailyUtc(DateTime.Now), "stopped", stopped,
                "done", done, "already", already, "failed", failedTasks.Count, "failedNames", names, "message", message);
            if (dailyRunObj != null)
            {
                dailyRunObj["endedAt"] = DailyUtc(DateTime.Now);
                dailyRunObj["message"] = message;
                dailyRunObj["stopped"] = stopped;
            }
            WriteDailyReport();
        }
        catch (Exception error) { log.LogWarning("一键日常摘要 / 报表失败：" + error.Message); }
        dailyAlive = null;
        try { if (File.Exists(dailyAlivePath)) File.Delete(dailyAlivePath); } catch { }
    }

    // ---------- 一项开始 / 结束 ----------
    void DailyItemBegin(DailyTask task)
    {
        try
        {
            dailyItemTask = task;
            dailyItemLog = new List<string>();
            dailyItemIndex = Math.Max(1, dailyRunList.IndexOf(task) + 1);
            dailyTaskClock = Time.realtimeSinceStartup;
            dailyTaskHold = false;
            dailyStuckReported = false;
            dailyStuck = null;
            dailyAlive = J("runId", dailyRunId, "startedAt", DailyUtc(dailyStartedAt), "full", dailyRunFull, "from", dailyRunFrom,
                "index", dailyItemIndex, "total", dailyRunList.Count, "id", task.Id, "name", task.Name,
                "taskStartedAt", DailyUtc(DateTime.Now), "beat", DailyUtc(DateTime.Now));
            nextDailyAlive = Time.realtimeSinceStartup + 5f;
            WriteDailyAlive();
        }
        catch (Exception error) { log.LogWarning("一键日常存活标记失败：" + error.Message); }
    }

    void WriteDailyAlive()
    {
        try { if (dailyAlive != null) WriteAtomic(dailyAlivePath, dailyAlive.ToString()); } catch { }
    }

    float DailyItemSeconds()
    {
        if (dailyTaskClock < 0f) return 0f;
        float end = dailyTaskHold ? dailyHoldFrom : Time.realtimeSinceStartup;
        return Math.Max(0f, end - dailyTaskClock);
    }

    // 暂停计时：等后台战斗打完 / 战斗中暂停那一段不算这项的用时
    void DailyHoldBegin()
    {
        if (dailyItemTask == null || dailyTaskHold) return;
        dailyTaskHold = true;
        dailyHoldFrom = Time.realtimeSinceStartup;
    }

    // reset = true：等后台战斗那一段，结束后从头计；false：暂停那一段，把暂停时长加回起点
    void DailyHoldEnd(bool reset)
    {
        if (!dailyTaskHold) return;
        dailyTaskHold = false;
        if (reset) dailyTaskClock = Time.realtimeSinceStartup;
        else dailyTaskClock += Time.realtimeSinceStartup - dailyHoldFrom;
    }

    // 一项做完（含停在中途）：记进报表并写文件；整轮结束时 DailyReportEnd 会再收一遍，重复调用无副作用
    void DailyItemEnd(DailyTask task, bool write)
    {
        if (dailyItemTask == null || dailyItemTask != task) return;
        try
        {
            var logLines = new JArray();
            foreach (var line in dailyItemLog) logLines.Add(line);
            var item = J("id", task.Id, "name", task.Name, "state", task.State, "result", task.Result, "seconds", (int)Math.Round(DailyItemSeconds()), "log", logLines);
            if (dailyRunObj != null) ((JArray)dailyRunObj["items"]).Add(item);
            dailyItemTask = null;
            dailyItemLog = null;
            dailyStuck = null;
            dailyTaskHold = false;
            if (write) WriteDailyReport();
        }
        catch (Exception error) { log.LogWarning("一键日常报表记一项失败：" + error.Message); }
    }

    void DailyItemEnd(DailyTask task) { DailyItemEnd(task, true); }

    // DailyLog 调：当前这一项进行期间的日志行（最多 15 行，超了留最后 15 行）
    void DailyItemLogLine(string text)
    {
        var lines = dailyItemLog;
        if (lines == null) return;
        lines.Add(DateTime.Now.ToString("HH:mm:ss") + " " + text);
        if (lines.Count > ReportItemLogLines) lines.RemoveAt(0);
    }

    // 后台战斗打完（BgJobFinish）：按编号在它那一轮里找到那一项，更新结果
    void DailyReportBg(string runId, DailyTask shown)
    {
        try
        {
            JObject run = (runId == dailyRunId && dailyRunObj != null) ? dailyRunObj : FindReportRun(runId);
            if (run == null) return;
            var items = run["items"] as JArray;
            if (items == null) return;
            foreach (var token in items)
            {
                var item = token as JObject;
                if (item == null || (string)item["id"] != shown.Id) continue;
                item["state"] = shown.State;
                item["result"] = shown.Result;
                WriteDailyReport();
                return;
            }
        }
        catch (Exception error) { log.LogWarning("一键日常报表更新后台战斗结果失败：" + error.Message); }
    }

    // ---------- 存活标记残留 = 上次意外中断 ----------
    void RecoverDailyAlive()
    {
        if (!File.Exists(dailyAlivePath)) return;
        JObject alive = null;
        try { alive = ParseJsonKeepText(File.ReadAllText(dailyAlivePath)); }
        catch (Exception error) { log.LogWarning("daily-alive.json 读不出来，直接删掉：" + error.Message); }
        try { File.Delete(dailyAlivePath); } catch { }
        if (alive == null) return;
        string runId = (string)alive["runId"] ?? "";
        string id = (string)alive["id"] ?? "", name = (string)alive["name"] ?? id;
        string startedAt = (string)alive["startedAt"] ?? "", beat = (string)alive["beat"] ?? "", taskStartedAt = (string)alive["taskStartedAt"] ?? "";
        int index = alive["index"] == null ? 0 : (int)alive["index"], total = alive["total"] == null ? 0 : (int)alive["total"];
        DailyLog("上次一键日常意外中断：停在第 " + index + " 项（" + name + "），这一轮 " + DailyClock(startedAt, "HH:mm") + " 点开始，最后一次心跳 " + DailyClock(beat, "HH:mm:ss"));
        dailyInterrupted = J("at", DailyUtc(DateTime.Now), "index", index, "total", total, "id", id, "name", name, "startedAt", startedAt, "beat", beat);

        var run = FindReportRun(runId);
        if (run == null)
        {
            var started = DailyParseUtc(startedAt);
            var startedLocal = started == DateTime.MinValue ? DateTime.Now : started.ToLocalTime();
            run = J("runId", runId, "full", alive["full"] == null ? false : (bool)alive["full"], "from", (string)alive["from"] ?? "", "startedAt", startedAt, "endedAt", null,
                "message", "", "stopped", true, "interrupted", true, "items", new JArray());
            AddRunToReport(run, startedLocal);
        }
        run["interrupted"] = true;
        run["stopped"] = true;
        if (run["endedAt"] == null || run["endedAt"].Type == JTokenType.Null) run["endedAt"] = beat;
        run["message"] = "意外中断（游戏关闭或崩溃）：停在第 " + index + " 项（" + name + "）";
        double seconds = 0;
        var t0 = DailyParseUtc(taskStartedAt); var t1 = DailyParseUtc(beat);
        if (t0 != DateTime.MinValue && t1 != DateTime.MinValue) seconds = Math.Max(0, (t1 - t0).TotalSeconds);
        var items = run["items"] as JArray;
        if (items == null) { items = new JArray(); run["items"] = items; }
        items.Add(J("id", id, "name", name, "state", "fail", "result", "意外中断（游戏关闭或崩溃）", "seconds", (int)Math.Round(seconds), "log", new JArray()));
        WriteDailyReport();
    }

    // ---------- 单项超时 ----------
    static int DailyItemLimit(string id)
    {
        switch (id)
        {
            case "dailymelt": case "eventspend": return 600;
            case "trade": return 1800;   // 跑商要跑好几张卡带（TradeRunner.cs）
            case "pvpauto": case "colosseumauto": case "battlewrap":
            case "eventmission": case "eventwrap": case "counsel": case "hunt": case "craftweekly": return 300;
            default: return 180;
        }
    }

    // 每帧（TickDaily）：存活标记 5 秒一刷；这一项超过上限只报警，不停
    void TickDailyWatch()
    {
        if (!dailyRunning || dailyItemTask == null) return;
        float now = Time.realtimeSinceStartup;
        if (dailyAlive != null && now >= nextDailyAlive)
        {
            nextDailyAlive = now + 5f;
            dailyAlive["beat"] = DailyUtc(DateTime.Now);
            WriteDailyAlive();
        }
        if (dailyTaskHold) return;
        int limit = DailyItemLimit(dailyItemTask.Id);
        float seconds = DailyItemSeconds();
        if (seconds <= limit) return;
        if (!dailyStuckReported)
        {
            dailyStuckReported = true;
            int total = (int)seconds;
            string text = "⚠「" + dailyItemTask.Name + "」已经做了 " + (total / 60) + " 分 " + (total % 60) + " 秒，超过上限 " + (limit / 60) + " 分钟，可能卡住了；助手没有停下，看 daily.log";
            DailyLog(text);
            log.LogWarning("一键日常：" + text);
            dailyStuck = J("runId", dailyRunId, "id", dailyItemTask.Id, "name", dailyItemTask.Name, "seconds", total, "limit", limit);
        }
        else if (dailyStuck != null) dailyStuck["seconds"] = (int)seconds;
    }

    // F10 日常页「一键日常」卡片：两行提醒（没有就返回空串）
    string DailyStuckText()
    {
        var stuck = dailyStuck;
        if (stuck == null || !dailyRunning) return "";
        try { return "⚠ " + (string)stuck["name"] + " 已经做了 " + ((int)stuck["seconds"] / 60) + " 分钟（上限 " + ((int)stuck["limit"] / 60) + " 分钟），可能卡住了，没有自动停"; }
        catch { return ""; }
    }

    string DailyInterruptedText()
    {
        var info = dailyInterrupted;
        if (info == null) return "";
        try { return "上次一键日常意外中断：停在第 " + (int)info["index"] + " 项（" + (string)info["name"] + "），" + DailyClock((string)info["startedAt"], "HH:mm") + " 开始"; }
        catch { return ""; }
    }

    // ---------- 失焦记录（切到后台 / 最小化时助手是否照跑，实机核对用） ----------
    void OnApplicationFocus(bool focus)
    {
        try
        {
            if (dailyRunning) DailyLog(focus ? "游戏窗口回到前台" : "游戏窗口失去焦点（切到后台 / 最小化），助手照常跑");
        }
        catch { }
    }
}
