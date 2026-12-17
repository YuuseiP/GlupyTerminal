// 魂之盘自动打 · 决策接力：游戏内助手（tools/SoulAuto.cs）把局面写进 captures/account/soul-auto-ask.json，
// 这里交给决策程序算（常驻 serve，一行进一行出），写回 soul-auto-answer.json。
// - 决策程序随发布包带在 runtime/soul/soul-decide.exe；它要的数据表不在包里，由游戏内助手从玩家自己的游戏导出（captures/soulwager/game-tables/ib.json）。
//   开发时自己编译的 captures/soulwager/fast/out/fast.exe 在就优先用它，数据表用它自己的 captures/soulwager/tables/。两个文件夹都没有时整个功能不启动，页面上也不出现。
// - 先把程序复制到 captures/soulwager/run/ 再运行，常驻时不占着原来的文件：自动更新、重新编译都写得进去。
// - 游戏更新后数据表会换成新的，这时换一个新进程重新读。
// - 低于正常优先级、最多 8 个线程、没有窗口；60 秒没人问就退出；终端退出时它读到输入结束也会自己退出。
// - 每个大关用的打法叫什么（「第 2 轮 · 9.4 成」「预演 · 6 成」）：读决策程序旁边的 policy-info.json，规则和页面的 bd2-soul.js policy() 一样；
//   每开一局写进终端日志，并作为 name 带进回答。网络加载失败时决策程序会改用预演，原因从它的标准错误里读，交给页面照实显示。
// 文件格式：问 {"id":"…","at":"…","question":{…}}；答 {"id":"…","state":"working|done","result":{"name":"…",…}}
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

public sealed class SoulDecider
{
    const int AnswerSeconds = 170, IdleSeconds = 60, FreshSeconds = 60;

    // 决策程序的一套：程序文件夹、文件名、数据表文件夹；Own = 自己编译的那份
    sealed class Kit { public string Folder, Exe, Tables, Page; public bool Own; }
    readonly Kit own, packed;
    readonly string work, askPath, answerPath;
    readonly Action<string> log;
    Process process;
    string tablesSeen = "";   // 正开着的进程读的是哪一份数据表
    DateTime usedAt;
    string failed = "";
    // 决策程序 stderr 的最后 40 行（以前只留第一行，崩溃时看不到真正的原因）：它退出时整段写进报错
    readonly Queue<string> errorLines = new Queue<string>();
    const int ErrorTailLines = 40;

    string ErrorTail()
    {
        lock (errorLines) return string.Join("\n", errorLines.ToArray());
    }

    string WithErrorTail(string text)
    {
        string tail = ErrorTail();
        return tail == "" ? text : text + "，它最后的输出：\n" + tail;
    }
    readonly object policyLock = new object();
    readonly Dictionary<string, object> used = new Dictionary<string, object>(), broken = new Dictionary<string, object>();   // 大关 → 这个进程实际用的打法；大关（或 *）→ 网络加载失败的原因
    int lastD, lastS, lastLife, lastReload;

    Kit Found { get { return new[] { own, packed }.FirstOrDefault(k => File.Exists(Path.Combine(k.Folder, k.Exe))); } }

    // 给页面：决策程序在不在；不在或者上一次没算出来时，Problem 是原因
    public bool Ready { get { return Found != null; } }
    public string Problem { get { return Ready ? failed : "终端里缺魂之盘的决策程序（" + packed.Page.Trim('/').Replace('/', '\\') + "\\" + packed.Exe + "，可能被杀毒软件删了）：重新下载终端，覆盖原来的文件夹"; } }
    // 给页面：数据表有没有（要进游戏登录一次，助手才会导出）
    public bool HasTables { get { var kit = Found; return kit != null && (kit.Own || File.Exists(TableFile(kit))); } }
    // 给页面：打法信息 policy-info.json 在哪个文件夹。决策程序正开着时看它用的 run/，没开时看下次会用的那份
    public string InfoFolder { get { var kit = Found; return process != null ? "/captures/soulwager/run/" : (kit ?? packed).Page; } }

    // 给页面：loaded = 决策程序正开着，它用的是 run/ 里那份；used / broken 见上
    public Dictionary<string, object> Policies()
    {
        lock (policyLock)
            return new Dictionary<string, object> { { "loaded", process != null }, { "used", new Dictionary<string, object>(used) }, { "broken", new Dictionary<string, object>(broken) } };
    }

    SoulDecider(string root, string account, Action<string> log)
    {
        string home = Path.Combine(root, "captures", "soulwager");
        own = new Kit { Own = true, Folder = Path.Combine(home, "fast", "out"), Exe = "fast.exe", Tables = Path.Combine(home, "tables"), Page = "/captures/soulwager/fast/out/" };
        packed = new Kit { Folder = Path.Combine(root, "runtime", "soul"), Exe = "soul-decide.exe", Tables = Path.Combine(home, "game-tables"), Page = "/runtime/soul/" };
        work = Path.Combine(home, "run");
        askPath = Path.Combine(account, "soul-auto-ask.json");
        answerPath = Path.Combine(account, "soul-auto-answer.json");
        this.log = log;
    }

    // 两个位置都没有决策文件夹时返回 null，什么都不做
    public static SoulDecider TryStart(string root, string account, Action<string> log)
    {
        var decider = new SoulDecider(root, account, log);
        if (!Directory.Exists(Path.Combine(root, "captures", "soulwager", "fast")) && !Directory.Exists(decider.packed.Folder)) return null;
        new Thread(decider.Loop) { IsBackground = true, Name = "soul-decide" }.Start();
        return decider;
    }

    void Loop()
    {
        while (true)
        {
            try { Step(); }
            catch (Exception error) { log("⚠ 魂之盘决策出错：" + error.Message); Close(); Thread.Sleep(2000); }
            Thread.Sleep(250);
        }
    }

    void Step()
    {
        if (!File.Exists(askPath))
        {
            if (process != null && (DateTime.UtcNow - usedAt).TotalSeconds > IdleSeconds) Close();
            return;
        }
        string text = File.ReadAllText(askPath, Encoding.UTF8);
        File.Delete(askPath);
        string id = Regex.Match(text, "^\\{\"id\":\"([0-9A-Za-z]+)\"").Groups[1].Value;
        string at = Regex.Match(text, "\"at\":\"([^\"]+)\"").Groups[1].Value;
        int start = text.IndexOf("\"question\":", StringComparison.Ordinal), end = text.LastIndexOf('}');
        DateTime asked;
        if (id == "" || start < 0 || end <= start || !DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out asked)) return;
        if (Math.Abs((DateTime.UtcNow - asked).TotalSeconds) > FreshSeconds) return;   // 上次开游戏留下的
        start += "\"question\":".Length;
        Write(id, "working", null);
        string question = text.Substring(start, end - start).Replace("\r", "").Replace("\n", ""), result;
        try
        {
            // 只是算一手，不碰游戏：进程意外退出时换一个新的，同一个局面再算一次；第二次还不行就报给游戏那边停手
            try { result = Decide(question); }
            catch (InvalidOperationException error) { log("魂之盘" + error.Message + "，换一个再算一次"); Close(); result = Decide(question); }
            failed = "";
            result = Named(question, result);
        }
        catch (Exception error)
        {
            Close();
            log("⚠ 魂之盘决策没算出来：" + error.Message);
            failed = "上一次决策没算出来：" + error.Message;
            result = "{\"ok\":false,\"error\":\"" + Escape(error.Message) + "\"}";
        }
        Write(id, "done", result);
        usedAt = DateTime.UtcNow;
    }

    void Write(string id, string state, string result)
    {
        string temp = answerPath + ".app";
        File.WriteAllText(temp, "{\"id\":\"" + id + "\",\"state\":\"" + state + "\"" + (result == null ? "" : ",\"result\":" + result) + "}", new UTF8Encoding(false));
        for (int i = 0; ; i++)
        {
            try
            {
                if (File.Exists(answerPath)) File.Replace(temp, answerPath, null); else File.Move(temp, answerPath);
                return;
            }
            catch (IOException) { if (i >= 20) throw; Thread.Sleep(50); }   // 游戏那边正在读
        }
    }

    // 记下这一手用的打法、给回答补上名字；认出是新开的一局时写日志
    string Named(string question, string result)
    {
        string play = Regex.Match(question, "\"play\":\\{[^{}]*\\}").Value, policy = Regex.Match(result, "\"policy\":\"([^\"]*)\"").Groups[1].Value;
        int d = Number(play, "d"), s = Number(play, "s"), life = Number(play, "life"), reload = Number(play, "reload");
        if (d <= 0 || policy == "") return result;
        lock (policyLock) used[d.ToString()] = policy;
        string name = PolicyName(d, policy);
        // 同一局里只会：过关、掉命、或者刷新次数变多
        bool same = d == lastD && (s > lastS || s == lastS && (life < lastLife || life == lastLife && reload >= lastReload));
        lastD = d; lastS = s; lastLife = life; lastReload = reload;
        if (!same) log("魂之盘第 " + ((d - 1) % 5 + 1) + " 大关" + (s > 1 ? "接着打" : "开打") + "，打法：" + name);
        return "{\"name\":\"" + Escape(name) + "\"," + result.Substring(1);
    }

    static int Number(string json, string key)
    {
        var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(\\d{1,9})\\s*[,}]");
        return m.Success ? int.Parse(m.Groups[1].Value) : -1;
    }

    string PolicyName(int d, string policy)
    {
        const string lost = "打法信息读不到";
        string text;
        try { text = File.ReadAllText(Path.Combine(work, "policy-info.json"), Encoding.UTF8); } catch { return lost; }
        string entry = Regex.Match(text, "\"" + d + "\"\\s*:\\s*(\\{[^{}]*\\})").Groups[1].Value, kind = Regex.Match(entry, "\"kind\"\\s*:\\s*\"(\\w+)\"").Groups[1].Value;
        int round = Number(entry, "round"), wins = Number(entry, "wins"), games = Number(entry, "games");
        bool untested = Regex.IsMatch(entry, "\"wins\"\\s*:\\s*null");
        if (kind != "sim" && (kind != "net" || round < 1) || !untested && (wins < 0 || games < wins)) return lost;
        if (kind == "net" && policy == "sim")
            lock (policyLock) return "预演（第 " + round + " 轮" + (broken.ContainsKey(d.ToString()) || broken.ContainsKey("*") ? "加载失败" : "没用上") + "）";
        if (kind == "sim" && policy != "sim") return lost;
        return (kind == "net" ? "第 " + round + " 轮" : "预演") + " · " + (untested || games == 0 ? "未测" : Tenths(wins, games) + " 成");
    }

    // 几成：一位小数，整数不带小数。没全胜不写 10 成，赢过不写 0 成
    static string Tenths(int wins, int games)
    {
        double v = Math.Floor(wins * 100.0 / games + 0.5) / 10;
        if (wins < games) v = Math.Min(v, 9.9);
        if (wins > 0) v = Math.Max(v, 0.1);
        return v.ToString("0.#", CultureInfo.InvariantCulture);
    }

    static string Escape(string text)
    {
        var s = new StringBuilder();
        foreach (char c in text ?? "") if (c == '"' || c == '\\') s.Append('\\').Append(c); else s.Append(c < ' ' ? ' ' : c);
        return s.ToString();
    }

    string Decide(string question)
    {
        Open();
        var bytes = Encoding.UTF8.GetBytes(question + "\n");
        try
        {
            process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
            process.StandardInput.BaseStream.Flush();
        }
        catch (IOException) { throw new InvalidOperationException(WithErrorTail("决策程序已经退出")); }
        var output = process.StandardOutput;
        var read = Task.Factory.StartNew(() => output.ReadLine());
        if (!read.Wait(AnswerSeconds * 1000)) throw new TimeoutException("决策程序 " + AnswerSeconds + " 秒没有回答");
        string line = (read.Result ?? "").Trim().TrimStart('﻿');
        if (line == "")
        {
            string code = "";
            try { if (process.WaitForExit(3000)) code = "，退出码 " + process.ExitCode; } catch { }
            throw new InvalidOperationException(WithErrorTail("决策程序中途退出了" + code));
        }
        if (line[0] != '{' || line[line.Length - 1] != '}') throw new InvalidDataException("决策程序的回答不是 JSON：" + line.Substring(0, Math.Min(80, line.Length)));
        return line;
    }

    static string TableFile(Kit kit) { return Path.Combine(kit.Tables, "ib.json"); }

    static string Stamp(Kit kit)
    {
        var file = new FileInfo(TableFile(kit));
        return kit.Folder + "|" + (file.Exists ? file.Length + "|" + file.LastWriteTimeUtc.Ticks : "");
    }

    void Open()
    {
        var kit = Found;
        if (kit == null) throw new FileNotFoundException(Problem);
        string stamp = Stamp(kit);
        if (process != null && !process.HasExited)
        {
            if (kit.Own || stamp == tablesSeen) return;
            log("魂之盘的数据表更新了，决策程序重新读一遍");
        }
        Close();
        if (!kit.Own && !File.Exists(TableFile(kit))) throw new FileNotFoundException("还没有魂之盘的数据表：进游戏登录后等几秒，助手会自动导出");
        Copy(kit.Folder, work);
        Tidy(kit.Folder, work);
        int threads = Math.Max(2, Math.Min(8, Environment.ProcessorCount * 2 / 5));
        var info = new ProcessStartInfo(Path.Combine(work, kit.Exe), "\"" + kit.Tables.Replace('\\', '/') + "/\" serve")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = work,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        info.EnvironmentVariables["SOUL_THREADS"] = threads.ToString();
        info.EnvironmentVariables["DOTNET_PROCESSOR_COUNT"] = threads.ToString();
        info.EnvironmentVariables["DOTNET_GCgen0size"] = "0x10000000";
        lock (errorLines) errorLines.Clear();
        lock (policyLock) { used.Clear(); broken.Clear(); }
        process = new Process { StartInfo = info };
        process.ErrorDataReceived += (sender, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            var fallback = Regex.Match(e.Data, "加载失败，第 (\\d+|\\*) 组改用 sim：(.*)$");
            if (fallback.Success) { lock (policyLock) broken[fallback.Groups[1].Value] = fallback.Groups[2].Value.Trim(); log("⚠ 魂之盘" + Regex.Replace(e.Data.Trim(), "^[\\d:]+ ", "")); }
            else lock (errorLines) { errorLines.Enqueue(e.Data.TrimEnd()); while (errorLines.Count > ErrorTailLines) errorLines.Dequeue(); }
        };
        try { process.Start(); }
        catch (Exception error) { process = null; throw new FileLoadException("决策程序打不开（可能被杀毒软件拦了）：" + error.Message); }
        tablesSeen = stamp;
        process.BeginErrorReadLine();
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        log("魂之盘决策程序已启动（" + threads + " 线程，低优先级）");
    }

    void Close()
    {
        var old = process;
        process = null;
        if (old == null) return;
        try { if (!old.HasExited) { old.StandardInput.Close(); if (!old.WaitForExit(1500)) old.Kill(); } } catch { }
        try { old.Dispose(); } catch { }
    }

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from))
        {
            if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            var now = new FileInfo(file);
            var old = new FileInfo(Path.Combine(to, now.Name));
            if (!old.Exists || old.Length != now.Length || old.LastWriteTimeUtc != now.LastWriteTimeUtc) now.CopyTo(old.FullName, true);
        }
        foreach (string folder in Directory.GetDirectories(from)) Copy(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

    // 上一版留在 run/ 里、现在没有了的文件删掉，免得读到旧的打法；删不掉不影响使用
    static void Tidy(string from, string to)
    {
        foreach (string file in Directory.GetFiles(to))
            if (!File.Exists(Path.Combine(from, Path.GetFileName(file)))) { try { File.Delete(file); } catch { } }
    }
}
