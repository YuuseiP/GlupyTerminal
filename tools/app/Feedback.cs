// 格鲁菲终端 · 问题反馈（页面 ui/view-feedback.js，托盘菜单「打包问题反馈」）
// 玩家在「问题反馈」页点「开始记录」→ 把出问题的操作再做一遍 → 点「结束并打包」：
//   · 开始时记下各日志的真实长度（游戏开着时资源管理器里显示的大小不准，要打开文件取 Length），结束时截取这段时间新写的部分；
//   · 连同最近的完整日志、状态文件、插件列表、MOD 配置和环境信息一起，脱敏（用户目录、用户名、电脑名、令牌、邮箱）后
//     打成 captures/feedback/GlupyTerminal-feedback-时间.zip（只留最近 10 个）；账号快照默认不放，页面勾选才放；
//   · 返回预填好的 GitHub issue 链接（只带 title / body：labels 等参数没权限的人打开会 404）和可复制的文字版。
// 接口 /api/feedback：GET 状态与最近的反馈包；POST {action: start | cancel | pack}。终端事件同时落盘到 captures/logs/terminal.log。
// 只能用 C# 5 语法（不能用 ?.、$""、out var、表达式体成员）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

public sealed partial class LocalServer
{
    public const string RepoUrl = "https://github.com/YuuseiP/GlupyTerminal";
    // 问题类型：和 ui/view-feedback.js 的 KINDS 一一对应（tools/selftest.mjs「问题反馈」核对两边没各改各的）
    static readonly string[][] FeedbackKinds =
    {
        new[] { "fishing", "自动钓鱼（F11）" },
        new[] { "daily", "一键日常" },
        new[] { "guides", "攻略库 / 毕业面板同步" },
        new[] { "gear", "配装 / 穿戴 / 养成" },
        new[] { "doom", "末日之书" },
        new[] { "gacha", "抽卡记录" },
        new[] { "plugin", "游戏内助手没反应 / 连不上" },
        new[] { "ui", "终端页面显示不对" },
        new[] { "other", "其他" },
    };
    // 预填链接长度上限。12-10 实测（中文为主）：约 4500 字符以内，没登录的人被送去登录页时 return_to 还在，登录完回到预填页；
    // 约 4800 起 GitHub 改跳光秃秃的 /login（登录后预填内容丢了）；约 8000 起 502 / 414。所以正文只放摘要，完整日志在 zip 里
    const int IssueUrlBudget = 4000;
    const int KeepPackages = 10;
    readonly object feedbackLock = new object();
    Dictionary<string, object> feedbackRec;   // 正在记录：{ startedAt, kind, offsets: { 日志名: 开始时的长度，-1 = 当时还没有 } }；null = 没在记录
    bool feedbackLoaded;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetFileAttributesW(string name);

    sealed class FeedbackEntry { public string Name, Note; public byte[] Data; }

    string FeedbackDir() { return Path.Combine(Root, "captures", "feedback"); }
    string FeedbackRecFile() { return Path.Combine(FeedbackDir(), "recording.json"); }
    string LogDir() { return Path.Combine(Root, "captures", "logs"); }
    string TerminalLogFile() { return Path.Combine(LogDir(), "terminal.log"); }
    static string UnityLogDir() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Gamfs", "BrownDust II"); }

    static string KindName(string id)
    {
        foreach (var kind in FeedbackKinds) if (kind[0] == id) return kind[1];
        return "其他";
    }

    static bool KnownKind(string id) { return FeedbackKinds.Any(kind => kind[0] == id); }

    // ---------------- 终端日志落盘 ----------------
    // 终端事件同时写进 captures/logs/terminal.log（页面「日志」只在内存里留最近 120 条）；超过 1 MB 挪成 terminal.1.log
    void AppendTerminalLog(string message)
    {
        try
        {
            string file = TerminalLogFile();
            Directory.CreateDirectory(LogDir());
            if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024)
            {
                string old = Path.Combine(LogDir(), "terminal.1.log");
                if (File.Exists(old)) File.Delete(old);
                File.Move(file, old);
            }
            File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine, new UTF8Encoding(false));
        }
        catch { }
    }

    // 后台脚本（攻略库同步、立绘刷新）的完整输出：页面日志只记最后一行，反馈包里要全文
    void SaveScriptLog(string name, string header, string text)
    {
        try
        {
            // 追加写（问题反馈录制按长度切片，覆盖写会丢掉同一段时间里前几次的输出），超过 512 KB 滚到 .1
            Directory.CreateDirectory(LogDir());
            string file = Path.Combine(LogDir(), name);
            var info = new FileInfo(file);
            if (info.Exists && info.Length > 512 * 1024)
            {
                string old = file + ".1";
                if (File.Exists(old)) File.Delete(old);
                File.Move(file, old);
            }
            File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + header + Environment.NewLine + text + Environment.NewLine + Environment.NewLine, new UTF8Encoding(false));
        }
        catch { }
    }

    // ---------------- 记录 ----------------
    // 录制时要跟踪的日志：名字 → 路径（不存在的也记，录制中可能新建）
    List<KeyValuePair<string, string>> FeedbackLogs()
    {
        var list = new List<KeyValuePair<string, string>>();
        string game = ResolveGameDir();
        if (game != "") list.Add(new KeyValuePair<string, string>("BepInEx-LogOutput.log", Path.Combine(game, "BepInEx", "LogOutput.log")));
        list.Add(new KeyValuePair<string, string>("Unity-Player.log", Path.Combine(UnityLogDir(), "Player.log")));
        list.Add(new KeyValuePair<string, string>("daily.log", Path.Combine(account, "daily.log")));
        list.Add(new KeyValuePair<string, string>("gear-ops.log", Path.Combine(account, "gear-ops.log")));
        list.Add(new KeyValuePair<string, string>("soul-auto.log", Path.Combine(account, "soul-auto.log")));
        list.Add(new KeyValuePair<string, string>("trade.log", Path.Combine(account, "trade.log")));
        list.Add(new KeyValuePair<string, string>("map-progress.json", Path.Combine(account, "map-progress.json")));   // 跑图按图进度（助手 0.1.29）；跑图日志在 trade.log
        list.Add(new KeyValuePair<string, string>("terminal.log", TerminalLogFile()));
        list.Add(new KeyValuePair<string, string>("guide-sync.log", Path.Combine(LogDir(), "guide-sync.log")));
        list.Add(new KeyValuePair<string, string>("art-refresh.log", Path.Combine(LogDir(), "art-refresh.log")));
        return list;
    }

    // 文件的真实长度：游戏开着时 LogOutput.log / Player.log 在目录里显示 0 字节，要打开文件取
    static long LiveLength(string path)
    {
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return file.Length;
        }
        catch { return -1; }
    }

    // 读 [from, 末尾]，最多 max 字节：超了只留最后 max 字节、去掉被截断的半行。from 超过文件长度（文件被重写过）就从头读。读不到返回 null
    static string ReadPart(string path, long from, int max, out bool cut)
    {
        cut = false;
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long length = file.Length;
                if (from < 0 || from > length) from = 0;
                long start = Math.Max(from, length - max);
                cut = start > from;
                file.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[length - start];
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = file.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < buffer.Length) Array.Resize(ref buffer, read);
                string text = Utf8Text(buffer);
                if (cut)
                {
                    int newline = text.IndexOf('\n');
                    if (newline >= 0) text = text.Substring(newline + 1);
                    text = "……（前面省略，只保留最后 " + (max / 1024) + " KB）\n" + text;
                }
                return text;
            }
        }
        catch { return null; }
    }

    Dictionary<string, object> FeedbackRecording()
    {
        lock (feedbackLock)
        {
            if (!feedbackLoaded) { feedbackLoaded = true; feedbackRec = ReadJson(FeedbackRecFile()); }
            return feedbackRec;
        }
    }

    // 给状态栏和页面：正在记录时状态栏显示红色「● 正在记录问题」
    object FeedbackStatus()
    {
        var rec = FeedbackRecording();
        return rec == null ? null : Obj("recording", true, "startedAt", Str(rec, "startedAt"), "kind", Str(rec, "kind"), "kindName", KindName(Str(rec, "kind")));
    }

    void Feedback(Stream stream, Request request)
    {
        if (request.Method != "POST")
        {
            SendJson(stream, 200, Obj("ok", true, "recording", FeedbackStatus(), "packages", FeedbackPackages(), "repo", RepoUrl));
            return;
        }
        Dictionary<string, object> body = null;
        try { body = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { }
        if (body == null) { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        string action = Str(body, "action");
        if (action == "start") { SendJson(stream, 200, FeedbackStart(Str(body, "kind"))); return; }
        if (action == "cancel") { FeedbackCancel(); SendJson(stream, 200, Obj("ok", true)); return; }
        if (action == "pack") { SendJson(stream, 200, FeedbackPack(body)); return; }
        SendJson(stream, 400, Obj("ok", false, "error", "action 只能是 start / cancel / pack"));
    }

    Dictionary<string, object> FeedbackStart(string kind)
    {
        if (!KnownKind(kind)) kind = "other";
        lock (feedbackLock)
        {
            if (FeedbackRecording() != null) return Obj("ok", true, "already", true, "recording", FeedbackStatus());
            var offsets = new Dictionary<string, object>();
            foreach (var log in FeedbackLogs()) offsets[log.Key] = LiveLength(log.Value);
            var rec = Obj("startedAt", DateTime.Now.ToString("o"), "kind", kind, "offsets", offsets);
            Directory.CreateDirectory(FeedbackDir());
            WriteAtomic(FeedbackRecFile(), Json.Serialize(rec));
            feedbackRec = rec;
        }
        Post("开始记录问题（" + KindName(kind) + "）：把出问题的操作再做一遍，做完回到「问题反馈」页点「结束并打包」");
        // 攻略库同步的问题：马上重新同步一次，把这次的完整输出录进去
        string sync = kind == "guides" ? StartGuideSync(false) : "";
        return Obj("ok", true, "recording", FeedbackStatus(), "sync", sync);
    }

    void FeedbackCancel()
    {
        lock (feedbackLock)
        {
            feedbackRec = null;
            feedbackLoaded = true;
            try { File.Delete(FeedbackRecFile()); } catch { }
        }
        Post("已取消记录问题");
    }

    object[] FeedbackPackages()
    {
        try
        {
            string dir = FeedbackDir();
            if (!Directory.Exists(dir)) return new object[0];
            return new DirectoryInfo(dir).GetFiles("GlupyTerminal-feedback-*.zip").OrderByDescending(f => f.Name, StringComparer.Ordinal).Take(KeepPackages)
                .Select(f => (object)Obj("name", f.Name, "size", f.Length, "at", f.LastWriteTime.ToString("o"))).ToArray();
        }
        catch { return new object[0]; }
    }

    // 在资源管理器里选中反馈包（给的名字不对就选最新的一个），方便直接拖进 GitHub issue。返回 "" 表示成功
    public string RevealFeedback(string name)
    {
        try
        {
            string dir = FeedbackDir(), file = "";
            if (Regex.IsMatch(name ?? "", @"^GlupyTerminal-feedback-\d{8}-\d{6}\.zip$") && File.Exists(Path.Combine(dir, name))) file = Path.Combine(dir, name);
            else if (Directory.Exists(dir)) file = Directory.GetFiles(dir, "GlupyTerminal-feedback-*.zip").OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault() ?? "";
            if (file == "") return "还没有反馈包：先点「结束并打包」或「直接打包」";
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true });
            return "";
        }
        catch (Exception error) { return error.Message; }
    }

    // ---------------- 打包 ----------------
    public Dictionary<string, object> FeedbackPack(Dictionary<string, object> body)
    {
        try
        {
            lock (feedbackLock) return FeedbackPackLocked(body ?? new Dictionary<string, object>());
        }
        catch (Exception error)
        {
            Post("⚠ 问题反馈打包失败：" + error.Message);
            return Obj("ok", false, "error", "打包失败：" + error.Message);
        }
    }

    Dictionary<string, object> FeedbackPackLocked(Dictionary<string, object> body)
    {
        DateTime now = DateTime.Now;
        var rec = FeedbackRecording();
        string kind = Str(body, "kind");
        if (kind == "" && rec != null) kind = Str(rec, "kind");
        if (!KnownKind(kind)) kind = "other";
        string desc = Clip(Str(body, "desc").Trim(), 4000), steps = Clip(Str(body, "steps").Trim(), 4000);
        object flag;
        bool withSnapshot = body.TryGetValue("includeSnapshot", out flag) && flag is bool && (bool)flag;
        DateTime startedAt = rec != null ? ParseTime(Str(rec, "startedAt")) : DateTime.MinValue;
        string game = ResolveGameDir();
        var entries = new List<FeedbackEntry>();
        var texts = new Dictionary<string, string>();   // 找疑点、挑关键行用：录了就用录制期间的，没录用最近的
        var quiet = new List<string>();                  // 录制期间没写新内容的日志
        var skipped = new List<string>();                // 太大没放的文件

        // 1. 录制期间新写的日志
        if (rec != null)
        {
            object raw;
            var offsets = rec.TryGetValue("offsets", out raw) ? raw as Dictionary<string, object> : null;
            foreach (var log in FeedbackLogs())
            {
                long from = -1;
                object value;
                if (offsets != null && offsets.TryGetValue(log.Key, out value) && value != null) { try { from = Convert.ToInt64(value); } catch { } }
                long length = LiveLength(log.Value);
                if (length < 0) continue;
                bool rewritten = from > length, cut;
                string text = ReadPart(log.Value, rewritten ? 0 : from, 2 * 1024 * 1024, out cut);
                if (text == null || text.Trim() == "") { quiet.Add(log.Key); continue; }
                texts[log.Key] = text;
                AddText(entries, "recording/" + log.Key, text,
                    (rewritten ? "录制期间文件被重写过（游戏或终端重启了），这是新文件的全部内容" : from < 0 ? "开始记录时还没有这个文件，这是全部内容" : "开始记录后新写的部分")
                    + (cut ? "，太长只留最后 2 MB" : ""));
            }
        }

        // 2. 最近的完整日志（只取尾部）。录了的话，找疑点、挑关键行只看录制期间的部分；没录才看这些尾部
        bool tails = rec == null;
        AddTail(entries, texts, "logs/BepInEx-LogOutput.log", game == "" ? null : Path.Combine(game, "BepInEx", "LogOutput.log"), 1536, tails ? "BepInEx-LogOutput.log" : null, "游戏插件日志（这次开游戏以来）");
        AddTail(entries, texts, "logs/Unity-Player.log", Path.Combine(UnityLogDir(), "Player.log"), 768, null, "Unity 日志（这次开游戏以来）");
        AddTail(entries, texts, "logs/Unity-Player-prev.log", Path.Combine(UnityLogDir(), "Player-prev.log"), 256, null, "Unity 日志（上一次开游戏）");
        AddTail(entries, texts, "logs/daily.log", Path.Combine(account, "daily.log"), 256, tails ? "daily.log" : null, "一键日常日志");
        AddTail(entries, texts, "logs/gear-ops.log", Path.Combine(account, "gear-ops.log"), 128, tails ? "gear-ops.log" : null, "升级 / 精炼 / 分解日志");
        AddTail(entries, texts, "logs/soul-auto.log", Path.Combine(account, "soul-auto.log"), 128, tails ? "soul-auto.log" : null, "魂之盘自动打日志");
        AddTail(entries, texts, "logs/trade.log", Path.Combine(account, "trade.log"), 128, tails ? "trade.log" : null, "跑商日志");
        AddTail(entries, texts, "logs/soul-wager.jsonl", Path.Combine(account, "soul-wager.jsonl"), 256, null, "魂之盘对局记录（最近的一段）");
        AddTail(entries, texts, "logs/terminal.log", TerminalLogFile(), 256, tails ? "terminal.log" : null, "终端事件日志");
        AddTail(entries, texts, "logs/guide-sync.log", Path.Combine(LogDir(), "guide-sync.log"), 256, "guide-sync.log", "最近几次攻略库同步的完整输出");
        AddTail(entries, texts, "logs/art-refresh.log", Path.Combine(LogDir(), "art-refresh.log"), 64, null, "最近几次立绘刷新的完整输出");
        AddTail(entries, texts, "logs/install-plugin.log", Path.Combine(Root, "captures", "build", "install-plugin.log"), 64, null, "插件安装日志");

        // 3. 状态文件（小的 JSON）：助手心跳、日常状态与计划、同步给 F10 的计划、页面设置、同步状态
        foreach (string name in new[] { "assistant-status.json", "daily-status.json", "daily-plan.json", "daily-run.json", "daily-done.json", "gear-ops.json", "gear-plan.json", "doom-plan.json", "friendship.json", "tactic-guide.json", "soul-run.json", "soul-auto.json" })
            AddFile(entries, skipped, "state/" + name, Path.Combine(account, name), 512);
        if (kind == "gacha") AddFile(entries, skipped, "state/gacha-log.json", Path.Combine(account, "gacha-log.json"), 4096);
        AddFile(entries, skipped, "state/app-prefs.json", Path.Combine(Root, "captures", "app-prefs.json"), 64);
        AddFile(entries, skipped, "state/app-state.json", Path.Combine(Root, "captures", "app-state.json"), 512);
        AddFile(entries, skipped, "state/sync-status.json", Path.Combine(guides, "sync-status.json"), 256);
        AddFile(entries, skipped, "state/art-status.json", Path.Combine(guides, "art-status.json"), 64);

        // 4. 游戏这边：MOD 配置、doorstop、插件列表
        if (game != "")
        {
            string cfgDir = Path.Combine(game, "BepInEx", "config");
            if (Directory.Exists(cfgDir))
                foreach (string cfg in Directory.GetFiles(cfgDir, "*.cfg").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    AddFile(entries, skipped, "config/" + AsciiName(Path.GetFileName(cfg)), cfg, 128);
            AddFile(entries, skipped, "config/doorstop_config.ini", Path.Combine(game, "doorstop_config.ini"), 64);
            AddText(entries, "plugins.txt", PluginList(game), "BepInEx/plugins 和 patchers 里的文件：大小、版本、SHA256 前 8 位、修改时间");
        }

        // 5. 页面带来的信息：当前页、内核版本、页面报错、最近弹出的提示、状态栏数据
        object page;
        if (body.TryGetValue("page", out page) && page != null) AddText(entries, "page.json", Clip(Json.Serialize(page), 300000), "终端页面：当前页、内核版本、页面报错、最近弹出的提示、状态栏数据");

        // 6. 账号快照：含整个账号的角色 / 装备，勾选才放
        if (withSnapshot)
        {
            string snapshot = Path.Combine(account, "latest-snapshot.js");
            bool cut;
            string text = File.Exists(snapshot) ? ReadPart(snapshot, 0, 32 * 1024 * 1024, out cut) : null;
            if (text != null) AddText(entries, "snapshot/latest-snapshot.js", text, "账号快照（反馈人勾选了附上）");
        }

        // 7. 环境、疑点、关键日志 → env.json、report.md
        var suspects = new List<string>();
        var env = FeedbackEnv(game, suspects);
        FeedbackLogSuspects(texts, suspects);
        if (rec != null && (now - startedAt).TotalSeconds >= 60 && quiet.Contains("BepInEx-LogOutput.log") && GameRunning())
            suspects.Add("录制期间游戏插件日志没有任何新内容（插件可能没在运行，或者出问题的操作没在游戏里做）");
        var lines = KeyLines(texts, 15, tails ? now.AddDays(-1) : DateTime.MinValue);   // 没录时只要最近 24 小时的（带时间的行）
        var envMap = new Dictionary<string, object>();
        foreach (var pair in env) envMap[pair.Key] = pair.Value;
        AddText(entries, "env.json", Json.Serialize(envMap), "环境信息（同 report.md 的「环境」）");

        string zipName = "GlupyTerminal-feedback-" + now.ToString("yyyyMMdd-HHmmss") + ".zip";
        string recordText = rec == null ? "没有录制（直接打包）"
            : startedAt.ToString("HH:mm:ss") + " – " + now.ToString("HH:mm:ss") + "（" + Duration(now - startedAt) + "）";
        string report = FeedbackReport(now, kind, desc, steps, recordText, env, suspects, lines, entries, quiet, skipped, withSnapshot);
        entries.Insert(0, new FeedbackEntry { Name = "report.md", Note = "先看这个：说明、自动发现的疑点、环境、关键日志、文件清单", Data = new UTF8Encoding(false).GetBytes(Redact(report)) });

        // 8. 写 zip（先写临时文件再改名），只留最近 10 个
        string dir = FeedbackDir();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, zipName), staging = path + ".tmp";
        using (var file = new FileStream(staging, FileMode.Create, FileAccess.Write))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            foreach (var entry in entries)
            {
                var item = zip.CreateEntry(entry.Name, CompressionLevel.Optimal);
                using (var output = item.Open()) output.Write(entry.Data, 0, entry.Data.Length);
            }
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(staging, path);
        foreach (string old in Directory.GetFiles(dir, "GlupyTerminal-feedback-*.zip").OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepPackages))
        {
            try { File.Delete(old); } catch { }
        }
        long size = new FileInfo(path).Length;

        // 打包完就结束记录
        if (rec != null)
        {
            feedbackRec = null;
            try { File.Delete(FeedbackRecFile()); } catch { }
        }

        // 9. GitHub issue 预填链接（太长就逐步删关键日志、截短说明）和文字版
        string title = Redact("[反馈] " + KindName(kind) + (desc != "" ? "：" + FirstLine(desc, 40) : ""));
        string envLine = EnvLine(env);
        string url = "";
        for (int keep = Math.Min(lines.Count, 12), clip = 1500; ; )
        {
            string issue = Redact(IssueBody(kind, Clip(desc, clip), Clip(steps, clip), rec == null ? "" : recordText, envLine, suspects.Take(clip >= 1500 ? 8 : 4).ToList(), lines.Skip(lines.Count - keep).ToList(), zipName, withSnapshot));
            url = RepoUrl + "/issues/new?title=" + Uri.EscapeDataString(title) + "&body=" + Uri.EscapeDataString(issue);
            if (url.Length <= IssueUrlBudget) break;
            if (keep > 0) keep--;
            else if (clip > 120) clip = clip / 2;
            else break;
        }
        string plain = Redact(PlainText(kind, desc, steps, rec == null ? "" : recordText, envLine, suspects, zipName));
        Post("已生成问题反馈包 " + zipName + "（" + (size / 1024 + 1) + " KB）");
        return Obj("ok", true, "name", zipName, "path", path, "size", size,
            "files", entries.Select(entry => (object)Obj("name", entry.Name, "size", entry.Data.Length, "note", entry.Note)).ToArray(),
            "suspects", suspects.Select(Redact).ToArray(), "issueUrl", url, "issueTitle", title, "text", plain,
            "recorded", rec != null ? (object)(int)(now - startedAt).TotalSeconds : null);
    }

    static void AddText(List<FeedbackEntry> entries, string name, string text, string note)
    {
        if (text == null) return;
        entries.Add(new FeedbackEntry { Name = name, Note = note, Data = new UTF8Encoding(false).GetBytes(Redact(text)) });
    }

    static void AddTail(List<FeedbackEntry> entries, Dictionary<string, string> texts, string name, string path, int kb, string key, string note)
    {
        if (path == null || !File.Exists(path)) return;
        bool cut;
        string text = ReadPart(path, 0, kb * 1024, out cut);
        if (text == null) return;
        if (key != null && !texts.ContainsKey(key)) texts[key] = text;
        AddText(entries, name, text, note + (cut ? "，只取最后 " + kb + " KB" : ""));
    }

    static void AddFile(List<FeedbackEntry> entries, List<string> skipped, string name, string path, int kb)
    {
        if (!File.Exists(path)) return;
        long length = LiveLength(path);
        if (length > kb * 1024L) { skipped.Add(name + "（" + (length / 1024) + " KB，超过 " + kb + " KB）"); return; }
        bool cut;
        AddText(entries, name, ReadPart(path, 0, kb * 1024, out cut), "");
    }

    static string AsciiName(string name)
    {
        var builder = new StringBuilder();
        foreach (char ch in name) builder.Append(ch < 128 && ch > 32 ? ch : '_');
        return builder.ToString();
    }

    static string Clip(string text, int max) { return text == null ? "" : text.Length <= max ? text : text.Substring(0, max) + "…"; }

    static string FirstLine(string text, int max)
    {
        string line = (text ?? "").Split('\n')[0].Trim();
        return line.Length <= max ? line : line.Substring(0, max) + "…";
    }

    static string Duration(TimeSpan span)
    {
        if (span.TotalSeconds < 60) return (int)span.TotalSeconds + " 秒";
        if (span.TotalMinutes < 60) return (int)span.TotalMinutes + " 分 " + span.Seconds + " 秒";
        return (int)span.TotalHours + " 小时 " + span.Minutes + " 分";
    }

    static string Ago(DateTime time)
    {
        if (time == DateTime.MinValue) return "从没有";
        double seconds = (DateTime.Now - time).TotalSeconds;
        if (seconds < 60) return "刚刚";
        if (seconds < 3600) return (int)(seconds / 60) + " 分钟前";
        if (seconds < 172800) return (int)(seconds / 3600) + " 小时前";
        return (int)(seconds / 86400) + " 天前";
    }

    // ---------------- 环境与疑点 ----------------
    List<KeyValuePair<string, string>> FeedbackEnv(string game, List<string> suspects)
    {
        var env = new List<KeyValuePair<string, string>>();
        Action<string, string> add = (key, value) => env.Add(new KeyValuePair<string, string>(key, value ?? ""));
        add("终端版本", Program.AppVersion);
        add("终端目录", Root + (IsAscii(Root) ? "" : "（含中文等非英文字符）"));
        string exe = "";
        try { exe = Process.GetCurrentProcess().MainModule.FileName; } catch { }
        string[] marked = new[] { exe, Path.Combine(Root, "install-plugin.cmd"), Path.Combine(Root, "tools", "install-plugin.ps1"), Path.Combine(Root, "tools", "guide-sync.mjs") }
            .Where(HasInternetMark).Select(file => Path.GetFileName(file)).ToArray();
        add("「来自互联网」标记", marked.Length == 0 ? "没有" : string.Join("、", marked));
        if (marked.Length > 0) suspects.Add("这些文件还带着「来自互联网」标记：" + string.Join("、", marked) + "（可能被 Windows 拦下：在终端文件夹里对全部文件「解除锁定」，或在 PowerShell 里跑 Get-ChildItem -Recurse | Unblock-File）");
        add("Windows", WindowsName());
        add(".NET Framework", NetFrameworkVersion());
        add("语言 / 时区", CultureInfo.CurrentUICulture.Name + " / " + TimeZoneInfo.Local.Id);
        add("本地服务端口", Port.ToString());
        add("系统代理", SystemProxy());
        string node = NodeVersion();
        add("Node.js", node == "" ? "没找到" : node);
        if (node == "") suspects.Add("没找到 Node.js：攻略库、毕业面板和立绘都不会同步（装 Node.js LTS：https://nodejs.org/ ，装好后在「配队 · 选轴」页点「立即同步」）");
        Match nodeMajor = Regex.Match(node, @"^v(\d+)\.");
        if (nodeMajor.Success && int.Parse(nodeMajor.Groups[1].Value) < 18) suspects.Add("Node.js 版本太旧（" + node + "）：攻略库同步要 Node.js 18 以上，请装 LTS 版");

        bool running = GameRunning();
        double gameAge = 0;
        try
        {
            var process = Process.GetProcessesByName("BrownDust II").FirstOrDefault();
            if (process != null) gameAge = (DateTime.Now - process.StartTime).TotalSeconds;
        }
        catch { }
        add("游戏目录", game == "" ? "没找到" : game);
        add("游戏在运行", running ? "是（已开 " + Duration(TimeSpan.FromSeconds(gameAge)) + "）" : "否");
        if (game == "") suspects.Add("终端还不知道游戏目录：没检测到游戏运行过，也读不到 BD2 启动器的注册表（先用官方启动器开一次游戏）");
        else
        {
            add("游戏版本", GameArtKey());
            string bepinex = Path.Combine(game, "BepInEx");
            string core = Path.Combine(bepinex, "core", "BepInEx.dll");
            add("BepInEx", File.Exists(core) ? FileVersion(core) : "没装");
            if (!Directory.Exists(bepinex)) suspects.Add("游戏目录里没有 BepInEx：插件没装上（运行终端文件夹里的 install-plugin.cmd）");
            string doorstop = Path.Combine(game, "doorstop_config.ini");
            string enabled = IniValue(doorstop, "enabled");
            add("doorstop enabled", File.Exists(doorstop) ? enabled : "没有 doorstop_config.ini");
            if (enabled.Trim().ToLowerInvariant() == "false") suspects.Add("doorstop_config.ini 里 enabled = false：BepInEx 被关掉了，所有插件都不会加载");
            string plugins = Path.Combine(bepinex, "plugins");
            bool hasPlugin = false;
            try { hasPlugin = Directory.Exists(plugins) && Directory.GetFiles(plugins, "AccountSnapshot.dll", SearchOption.AllDirectories).Length > 0; } catch { }
            if (Directory.Exists(bepinex) && !hasPlugin) suspects.Add("BepInEx/plugins 里没找到助手插件 AccountSnapshot.dll（重新运行 install-plugin.cmd）");
        }

        var beat = ReadJson(Path.Combine(account, "assistant-status.json"));
        DateTime beatAt = ParseTime(Str(beat, "at"));
        add("助手心跳", beat == null ? "从没收到" : Str(beat, "plugin") + " · " + beatAt.ToString("MM-dd HH:mm:ss") + "（" + Ago(beatAt) + "）");
        if (beat != null) add("助手状态", "游戏数据 " + Str(beat, "gameData") + " · BepInEx 管理对象 " + Str(beat, "bepinexManager") + " · 界面 " + (Str(beat, "screen") == "" ? "-" : Str(beat, "screen")));
        if (running && gameAge > 90 && (DateTime.Now - beatAt).TotalSeconds > 90)
            suspects.Add("游戏已开 " + Duration(TimeSpan.FromSeconds(gameAge)) + "，但 90 秒以上没收到助手心跳：插件没加载、加载出错，或游戏版本还没适配（看 logs/BepInEx-LogOutput.log）");
        if (Str(beat, "plugin").Contains("未适配")) suspects.Add("助手报告当前游戏版本还没适配：F7 / F10 / F11 和快照采集都停用了，要等新版插件");
        string manager = Str(beat, "bepinexManager");
        if (manager != "" && manager != "正常") suspects.Add("BepInEx 管理对象：" + manager);
        foreach (string field in new[] { "viewError", "planError", "rerollHook" })
            if (Str(beat, field) != "") suspects.Add("助手报错（" + field + "）：" + Str(beat, field));

        add("账号快照", SnapshotSummary());
        var sync = ReadJson(Path.Combine(guides, "sync-status.json"));
        var index = ReadJson(Path.Combine(guides, "lib", "index.json"));   // 直接读：托盘打包时状态轮询可能还没跑过
        int count;
        if (!int.TryParse(Str(index, "count"), out count)) count = 0;
        string syncedAt = Str(index, "syncedAt");
        add("攻略库", count + " 篇 · 上次同步 " + (syncedAt == "" ? "从没成功" : syncedAt) + (sync != null ? " · 状态 " + Str(sync, "state") + (Str(sync, "error") != "" ? "：" + Str(sync, "error") : "") : ""));
        if (Str(sync, "state") == "error") suspects.Add("攻略库上次同步失败：" + Str(sync, "error"));
        if (count == 0) suspects.Add("攻略库还是空的（从没同步成功过）");
        return env;
    }

    static void FeedbackLogSuspects(Dictionary<string, string> texts, List<string> suspects)
    {
        string text;
        if (texts.TryGetValue("BepInEx-LogOutput.log", out text) && text != null)
        {
            // 自动钓鱼关掉报错弹窗时写「服务器报「<弹窗原文>」」（原文随游戏语言变，按错误码认）；12-10 起每个被服务器拒绝的伤害请求
            // 另有一行「伤害请求被服务器拒绝（error:150302）——原因：多打了一下 / 出手晚了 / 原因不明」（tools/FishingAssistant.cs NetRejected）
            int stamina = Regex.Matches(text, "服务器报「[^」\\n]*error:150302").Count;
            if (stamina > 0)
            {
                int extra = Regex.Matches(text, "伤害请求被服务器拒绝[^\\n]*原因：多打了一下").Count;
                int late = Regex.Matches(text, "伤害请求被服务器拒绝[^\\n]*原因：出手晚了").Count;
                int other = Regex.Matches(text, "伤害请求被服务器拒绝[^\\n]*原因：原因不明").Count;
                string why = extra + late + other > 0
                    ? "被拒的伤害请求里，多打了一下 " + extra + " 次（网络慢，鱼在服务器上已被打空）、出手晚了 " + late + " 次（到服务器时已过时限）、原因不明 " + other + " 次"
                    : "插件较旧、日志没分原因（多半是网络慢：鱼已被打空后又多打了一下，或最后几秒出手晚了）";
                suspects.Add("钓鱼时服务器报了 " + stamina + " 次「已耗尽体力」（error:150302）；" + why);
            }
            int errors = Regex.Matches(text, @"\[(Error|Fatal)\s*:").Count;
            if (errors > 0) suspects.Add("游戏插件日志里有 " + errors + " 条 Error / Fatal");
        }
        if (texts.TryGetValue("guide-sync.log", out text) && text != null && Regex.IsMatch(text, "没能启动|连不上 |ENOTFOUND|ETIMEDOUT|ECONNRESET|fetch failed|EACCES|EPERM"))
            suspects.Add("攻略库同步的输出里有网络或权限错误（看 logs/guide-sync.log）");
    }

    // 「成功 13，失败 0」这种不算
    static readonly Regex ImportantLine = new Regex(@"\[(Warning|Error|Fatal)\s*:|⚠|出错|失败(?!\s*[:：]?\s*0(?!\d))|异常|Exception|error:|耗尽|停止：|停下|拒绝", RegexOptions.IgnoreCase);
    // daily.log / gear-ops.log 行首「MM-dd HH:mm:ss」，terminal.log 行首「yyyy-MM-dd HH:mm:ss」
    static readonly Regex LineTime = new Regex(@"^(?:(\d{4})-)?(\d{2})-(\d{2}) (\d{2}):(\d{2}):(\d{2})");

    static bool OlderThan(string line, DateTime since)
    {
        if (since == DateTime.MinValue) return false;
        var match = LineTime.Match(line);
        if (!match.Success) return false;   // 没有时间的行（BepInEx 日志）不按时间筛
        try
        {
            int year = match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : DateTime.Now.Year;
            var time = new DateTime(year, int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value), int.Parse(match.Groups[4].Value), int.Parse(match.Groups[5].Value), int.Parse(match.Groups[6].Value));
            if (!match.Groups[1].Success && time > DateTime.Now.AddDays(1)) time = time.AddYears(-1);   // 跨年：12 月的记录在 1 月看
            return time < since;
        }
        catch { return false; }
    }

    // 关键日志行：报错、警告、失败、停止；连续重复的合并成一行；每个来源取最后 perSource 条；带时间且早于 since 的不要
    static List<string> KeyLines(Dictionary<string, string> texts, int perSource, DateTime since)
    {
        var all = new List<string>();
        foreach (string key in new[] { "BepInEx-LogOutput.log", "daily.log", "gear-ops.log", "trade.log", "guide-sync.log", "terminal.log" })
        {
            string text;
            if (!texts.TryGetValue(key, out text) || text == null) continue;
            string tag = key == "BepInEx-LogOutput.log" ? "BepInEx" : key.Replace(".log", "");
            var lines = new List<string>();
            string last = null;
            int repeat = 0;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line == "" || !ImportantLine.IsMatch(line) || OlderThan(line, since)) continue;
                if (line == last) { repeat++; continue; }
                if (repeat > 0) lines[lines.Count - 1] += "（连续 " + (repeat + 1) + " 次）";
                repeat = 0;
                last = line;
                lines.Add("[" + tag + "] " + (line.Length > 220 ? line.Substring(0, 220) + "…" : line));
            }
            if (repeat > 0) lines[lines.Count - 1] += "（连续 " + (repeat + 1) + " 次）";
            all.AddRange(lines.Count > perSource ? lines.Skip(lines.Count - perSource) : lines);
        }
        return all;
    }

    static bool IsAscii(string text) { return text.All(ch => ch < 128); }

    static bool HasInternetMark(string file)
    {
        try { return file != "" && File.Exists(file) && GetFileAttributesW(file + ":Zone.Identifier") != 0xFFFFFFFF; }
        catch { return false; }
    }

    static string FileVersion(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path).FileVersion ?? "?"; }
        catch { return "?"; }
    }

    static string IniValue(string path, string key)
    {
        try
        {
            if (!File.Exists(path)) return "";
            foreach (string line in File.ReadAllLines(path))
            {
                var match = Regex.Match(line, @"^\s*" + Regex.Escape(key) + @"\s*=\s*(.*?)\s*$", RegexOptions.IgnoreCase);
                if (match.Success) return match.Groups[1].Value;
            }
        }
        catch { }
        return "";
    }

    // ---- 系统代理：开没开、用不用 PAC。地址只有是本机时才写出来（看得出是哪个代理软件的端口），别的一律写「非本机地址」；账号密码和 PAC 路径从不写 ----
    [StructLayout(LayoutKind.Sequential)] struct IeProxyConfig { public bool AutoDetect; public IntPtr AutoConfigUrl, Proxy, Bypass; }
    [DllImport("winhttp.dll", SetLastError = true)] static extern bool WinHttpGetIEProxyConfigForCurrentUser(out IeProxyConfig config);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);

    static string SystemProxy()
    {
        try
        {
            IeProxyConfig config;
            if (!WinHttpGetIEProxyConfigForCurrentUser(out config)) return "读不到（" + Marshal.GetLastWin32Error() + "）";
            try { return ProxyText(config.AutoDetect, Marshal.PtrToStringUni(config.AutoConfigUrl), Marshal.PtrToStringUni(config.Proxy)); }
            finally { foreach (var memory in new[] { config.AutoConfigUrl, config.Proxy, config.Bypass }) if (memory != IntPtr.Zero) GlobalFree(memory); }
        }
        catch (Exception error) { return "读不到（" + error.GetType().Name + "）"; }
    }

    // proxy 形如「127.0.0.1:7890」或「http=127.0.0.1:7890;https=…;socks=…」
    static string ProxyText(bool autoDetect, string pac, string proxy)
    {
        string[] hosts = (proxy ?? "").Split(new[] { ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => LocalAddress(Regex.Replace(part, @"^\w+=", ""))).Distinct().ToArray();
        return (hosts.Length == 0 ? "关" : "开，" + string.Join("、", hosts))
            + (string.IsNullOrEmpty(pac) ? " · 没用 PAC" : " · 用 PAC，" + LocalAddress(pac)) + (autoDetect ? " · 自动检测开" : "");
    }

    // 本机地址写成「主机:端口」，其他只写「非本机地址」
    static string LocalAddress(string address)
    {
        string text = Regex.Replace(address ?? "", @"^\w+://", "").Split('/', '?', '#')[0];
        text = text.Substring(text.LastIndexOf('@') + 1);
        string host = Regex.Replace(text, @":\d+$", "").Trim('[', ']');
        System.Net.IPAddress ip;
        bool local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (System.Net.IPAddress.TryParse(host, out ip) && System.Net.IPAddress.IsLoopback(ip));
        return local ? text : "非本机地址";
    }

    static string WindowsName()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                string product = Convert.ToString(key.GetValue("ProductName", "Windows"));
                string build = Convert.ToString(key.GetValue("CurrentBuild", ""));
                int number;
                if (int.TryParse(build, out number) && number >= 22000) product = product.Replace("Windows 10", "Windows 11");   // Win11 注册表里仍写 Windows 10
                string display = Convert.ToString(key.GetValue("DisplayVersion", ""));
                object ubr = key.GetValue("UBR");
                return product + (display != "" ? " " + display : "") + "（" + build + (ubr != null ? "." + ubr : "") + "）" + (Environment.Is64BitOperatingSystem ? " 64 位" : " 32 位");
            }
        }
        catch { return Environment.OSVersion.VersionString; }
    }

    static string NetFrameworkVersion()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
            {
                int release = Convert.ToInt32(key.GetValue("Release", 0));
                string name = release >= 533320 ? "4.8.1" : release >= 528040 ? "4.8" : release >= 461808 ? "4.7.2" : release >= 460798 ? "4.7" : release >= 394802 ? "4.6.2" : "4.6.1 或更早";
                return name + "（release " + release + "，CLR " + Environment.Version + "）";
            }
        }
        catch { return "CLR " + Environment.Version; }
    }

    // node -v：用的是终端自己同步攻略库时找到的那个 node.exe（LocalServer.NodeExe）。没找到返回 ""；找到了返回「v24.12.0（路径）」
    static string NodeVersion()
    {
        string node = NodeExe();
        if (node == "") return "";
        try
        {
            var info = new ProcessStartInfo(node, "-v") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WindowStyle = ProcessWindowStyle.Hidden };
            using (var process = Process.Start(info))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(5000)) { try { process.Kill(); } catch { } return "node 5 秒没响应（" + node + "）"; }
                return output.Result.Trim() + "（" + node + "）";
            }
        }
        catch (Exception error) { return "检测出错：" + error.Message + "（" + node + "）"; }
    }

    // 快照摘要：只读文件开头几百字节（整份快照几 MB，里面是整个账号）
    string SnapshotSummary()
    {
        string file = Path.Combine(account, "latest-snapshot.js");
        if (!File.Exists(file)) return "还没有（进到游戏大厅后助手会自动出一份）";
        try
        {
            var head = new byte[2048];
            int read;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) read = stream.Read(head, 0, head.Length);
            string text = Encoding.UTF8.GetString(head, 0, read);
            Func<string, string> field = key => { var match = Regex.Match(text, "\"" + key + "\":\"?([^\",]*)"); return match.Success ? match.Groups[1].Value : "?"; };
            DateTime at = ParseTime(field("capturedAt"));
            return "采集器 " + field("generator") + " · schema " + field("schema") + " · " + (at == DateTime.MinValue ? "?" : at.ToString("MM-dd HH:mm")) + "（" + Ago(at) + "）· 角色 " + field("characterCount") + " / 装备 " + field("gearCount") + " / 服装 " + field("costumeCount");
        }
        catch (Exception error) { return "读不了：" + error.Message; }
    }

    static string PluginList(string game)
    {
        var builder = new StringBuilder();
        foreach (string sub in new[] { "plugins", "patchers" })
        {
            string dir = Path.Combine(game, "BepInEx", sub);
            builder.AppendLine("== BepInEx/" + sub + " ==");
            if (!Directory.Exists(dir)) { builder.AppendLine("（没有这个目录）"); continue; }
            foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var info = new FileInfo(file);
                    string relative = file.Substring(dir.Length).TrimStart('\\');
                    string version = relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? FileVersion(file) : "-";
                    string hash = "-";
                    if (info.Length <= 32 * 1024 * 1024) { try { hash = FileSha256Prefix(file); } catch { } }
                    builder.AppendLine(relative + " | " + info.Length + " 字节 | 版本 " + version + " | SHA256 " + hash + " | " + info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                }
                catch (Exception error) { builder.AppendLine(file + " | 读不了：" + error.Message); }
            }
        }
        string off = Path.Combine(game, "BepInEx", "plugins_disabled");
        if (Directory.Exists(off))
        {
            builder.AppendLine("== BepInEx/plugins_disabled（停用的）==");
            foreach (string entry in Directory.GetFileSystemEntries(off)) builder.AppendLine(Path.GetFileName(entry));
        }
        return builder.ToString();
    }

    // ---------------- 脱敏 ----------------
    // 用户目录 → %USERPROFILE%，其他 Users\名字 → <用户名>，用户名 / 电脑名 → 占位符，令牌 / 密码 / Cookie 的值、JWT、邮箱 → 已隐去
    static readonly Regex OtherProfile = new Regex(@"([A-Za-z]:[\\/]+Users[\\/]+)(?!Public\b|Default\b|<)[^\\/""'\s:*?<>|]+", RegexOptions.IgnoreCase);
    static readonly Regex TokenPattern = new Regex(@"\b(access_?token|refresh_?token|id_?token|auth_?token|token|session_?(?:id|key|token)?|password|passwd|pwd|secret|client_?secret|api_?key|authorization|cookie)(\s*[""']?\s*[:=]\s*[""']?\s*)(?:Bearer\s+|Basic\s+)?[^\s""'&,;<>]{6,}", RegexOptions.IgnoreCase);
    static readonly Regex JwtPattern = new Regex(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}");
    static readonly Regex EmailPattern = new Regex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b");

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (profile.Length > 3)
        {
            text = Regex.Replace(text, Regex.Escape(profile).Replace(@"\\", @"[\\/]+"), "%USERPROFILE%", RegexOptions.IgnoreCase);   // 也认 JSON 里的 \\ 和 /
        }
        text = OtherProfile.Replace(text, "$1<用户名>");
        string user = Environment.UserName ?? "";
        if (user.Length >= (IsAscii(user) ? 3 : 2))
            text = Regex.Replace(text, @"(?<![A-Za-z0-9_])" + Regex.Escape(user) + @"(?![A-Za-z0-9_])", "<用户名>", RegexOptions.IgnoreCase);
        string machine = Environment.MachineName ?? "";
        if (machine.Length >= 3)
            text = Regex.Replace(text, @"(?<![A-Za-z0-9_-])" + Regex.Escape(machine) + @"(?![A-Za-z0-9_-])", "<电脑名>", RegexOptions.IgnoreCase);
        text = TokenPattern.Replace(text, "$1$2<已隐去>");
        text = JwtPattern.Replace(text, "<已隐去的令牌>");
        text = EmailPattern.Replace(text, "<邮箱>");
        return text;
    }

    // ---------------- 报告、issue 正文、文字版 ----------------
    static string Cell(string text) { return (text ?? "").Replace("|", "\\|").Replace("\r", "").Replace("\n", " "); }

    static string EnvLine(List<KeyValuePair<string, string>> env)
    {
        Func<string, string> get = key => { foreach (var pair in env) if (pair.Key == key) return pair.Value; return "?"; };
        string beat = get("助手心跳");
        int dot = beat.IndexOf(" · ", StringComparison.Ordinal);
        return "终端 " + get("终端版本") + " · 助手 " + (dot > 0 ? beat.Substring(0, dot) : beat) + " · 游戏 " + get("游戏版本") + " · BepInEx " + get("BepInEx")
            + " · " + get("Windows") + " · Node " + get("Node.js");
    }

    static string FeedbackReport(DateTime now, string kind, string desc, string steps, string recordText, List<KeyValuePair<string, string>> env,
        List<string> suspects, List<string> lines, List<FeedbackEntry> entries, List<string> quiet, List<string> skipped, bool withSnapshot)
    {
        var b = new StringBuilder();
        b.AppendLine("# 格鲁菲终端 问题反馈").AppendLine();
        b.AppendLine("- 生成时间：" + now.ToString("yyyy-MM-dd HH:mm:ss"));
        b.AppendLine("- 问题类型：" + KindName(kind));
        b.AppendLine("- 录制：" + recordText);
        if (quiet.Count > 0) b.AppendLine("- 录制期间没有新内容的日志：" + string.Join("、", quiet));
        b.AppendLine().AppendLine("## 发生了什么").AppendLine().AppendLine(desc == "" ? "（没填）" : desc);
        b.AppendLine().AppendLine("## 怎么触发的").AppendLine().AppendLine(steps == "" ? "（没填）" : steps);
        b.AppendLine().AppendLine("## 自动发现").AppendLine();
        if (suspects.Count == 0) b.AppendLine("（没发现明显问题）");
        foreach (string item in suspects) b.AppendLine("- " + item);
        b.AppendLine().AppendLine("## 环境").AppendLine().AppendLine("| 项目 | 值 |").AppendLine("|---|---|");
        foreach (var pair in env) b.AppendLine("| " + Cell(pair.Key) + " | " + Cell(pair.Value) + " |");
        b.AppendLine().AppendLine("## 关键日志（报错 / 警告 / 失败 / 停止，每个来源取最后 15 条）").AppendLine().AppendLine("```text");
        if (lines.Count == 0) b.AppendLine("（没有）");
        foreach (string line in lines) b.AppendLine(line);
        b.AppendLine("```").AppendLine();
        b.AppendLine("## 包里有什么").AppendLine().AppendLine("| 文件 | 大小 | 说明 |").AppendLine("|---|---|---|");
        b.AppendLine("| report.md | - | 就是这份 |");
        foreach (var entry in entries) b.AppendLine("| " + Cell(entry.Name) + " | " + (entry.Data.Length < 1024 ? entry.Data.Length + " B" : (entry.Data.Length / 1024) + " KB") + " | " + Cell(entry.Note) + " |");
        if (skipped.Count > 0) b.AppendLine().AppendLine("太大没放：" + string.Join("、", skipped));
        b.AppendLine().AppendLine("## 隐私").AppendLine();
        b.AppendLine("已把用户目录换成 %USERPROFILE%，用户名、电脑名、令牌 / 密码 / Cookie 的值和邮箱换成占位符。"
            + (withSnapshot ? "**附上了账号快照**（反馈人勾选的，含整个账号的角色和装备）。" : "没有放账号快照和存档（只在「环境」里写了摘要）。")
            + "上传前可以打开 zip 自己看一遍。");
        return b.ToString();
    }

    static string IssueBody(string kind, string desc, string steps, string recordText, string envLine, List<string> suspects, List<string> lines, string zipName, bool withSnapshot)
    {
        var b = new StringBuilder();
        b.AppendLine("**问题类型**：" + KindName(kind)).AppendLine();
        b.AppendLine("**发生了什么**").AppendLine(desc == "" ? "（没填）" : desc).AppendLine();
        b.AppendLine("**怎么触发的**").AppendLine(steps == "" ? "（没填）" : steps);
        if (recordText != "") b.AppendLine("（打包前录了一遍：" + recordText + "）");
        b.AppendLine().AppendLine("**环境**：" + envLine).AppendLine();
        if (suspects.Count > 0)
        {
            b.AppendLine("**自动发现**");
            foreach (string item in suspects) b.AppendLine("- " + item);
            b.AppendLine();
        }
        if (lines.Count > 0)
        {
            b.AppendLine("<details><summary>关键日志（节选）</summary>").AppendLine().AppendLine("```text");
            foreach (string line in lines) b.AppendLine(line.Length > 160 ? line.Substring(0, 160) + "…" : line);
            b.AppendLine("```").AppendLine("</details>").AppendLine();
        }
        b.AppendLine("**诊断包**：请把 `" + zipName + "` 拖到这个输入框（终端已经在资源管理器里选中了它；包里已隐去用户名和电脑名，" + (withSnapshot ? "附上了账号快照" : "不含账号快照") + "）");
        return b.ToString();
    }

    static string PlainText(string kind, string desc, string steps, string recordText, string envLine, List<string> suspects, string zipName)
    {
        var b = new StringBuilder();
        b.AppendLine("【格鲁菲终端 问题反馈】");
        b.AppendLine("类型：" + KindName(kind));
        b.AppendLine("发生了什么：" + (desc == "" ? "（没填）" : desc));
        b.AppendLine("怎么触发的：" + (steps == "" ? "（没填）" : steps) + (recordText != "" ? "（录了一遍：" + recordText + "）" : ""));
        b.AppendLine("环境：" + envLine);
        if (suspects.Count > 0)
        {
            b.AppendLine("自动发现：");
            foreach (string item in suspects) b.AppendLine("· " + item);
        }
        b.AppendLine("诊断包：" + zipName);
        return b.ToString();
    }
}
