// 格鲁菲终端 · 自动更新（终端 0.0.5 起）
// 1. 检查：启动 20 秒后查一次，之后每 6 小时查一次（游戏内助手报「未适配当前客户端」时改成每 30 分钟，等作者发适配好的插件）。
//    查 GitHub API releases/latest（YuuseiP/GlupyTerminal）；API 不通时退回看 github.com/…/releases/latest 跳到哪个标签。
// 2. 下载：GlupyTerminal-win-x64.zip + .sha256，核对哈希后解压到 captures/update/stage/<版本>/，用包里 exe 的版本号复核。
// 3. 安装：终端退出后，由「更新助手」（当前 exe 复制到 captures/update/apply-*.exe，参数 --apply-update <任务文件>）覆盖文件：
//    只改和新包不同的文件，被替换 / 删除的旧文件备份到 captures/update/backup/<旧版本>-<时间>/，中途失败整批还原。
//    什么时候装：updateMode = auto（默认）时，①终端缩在托盘里、游戏没开、没在同步 / 录问题时自动重启更新（重开后仍在托盘）；
//    ②托盘「退出」时；③下次打开终端时（先更新再打开）。页面上也可以点「立即重启并更新」。notify = 只提示，点了才下载、安装；off = 不检查。
// 4. 插件：新包里的 plugin/AccountSnapshot.dll（作者适配好、修好的游戏内助手）装完就换进游戏的 BepInEx\plugins\AccountSnapshot\；
//    游戏开着就记成「待替换」，终端每 10 秒看一次，游戏一关就换。只替换已经装过的插件（游戏里没装就不动，装法见 install-plugin.cmd）；
//    旧插件备份到 captures/backup/AccountSnapshot.<时间>.dll，换完写 captures/build/installed-plugin.json（和 install-plugin.ps1 同一个格式）。
//    终端每次启动也核对一次（PluginStartupTick）：手动解压覆盖终端的玩家，包里的插件同样会换进游戏。
//    比新旧用 dll 的文件版本（= 助手版本）：游戏里的比包里的新就不动（不降级）；没写版本的老插件算最旧。
// 开发目录（根目录有 .git）只检查、提示，不下载也不覆盖：源码由 git 管，插件由开发者自己编译、安装。
// 状态 captures/update/update-state.json，日志 captures/update/update.log（同时写进 captures/logs/terminal.log，问题反馈会带上）。
// 测试用：环境变量 GLUPY_UPDATE_URL 指向一份和 GitHub API releases/latest 同格式的 JSON（可以是 file:/// 地址，里面的资产地址也可以是 file:///）；
// GLUPY_GAME_DIR 指向一个假的游戏目录（里面要有 BrownDust II.exe 和 BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll）。
// 注意：只能用 C# 5 语法（不能用 ?.、$""、out var、表达式体成员）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

public sealed class ReleaseInfo
{
    public string Tag = "", Version = "", Url = "", Notes = "", ZipUrl = "", ShaUrl = "";
}

public sealed class PluginResult
{
    // installed = 换好了；same = 游戏里已经是这一版；running = 游戏开着，等关掉；notInstalled = 游戏里没装过插件，不自动装；
    // noGame = 找不到游戏目录；missing = 新包里没有插件；newer = 游戏里的插件版本更高，不降级；error = 复制失败（稍后重试）
    public string Code = "", Message = "", Hash = "", Version = "";
}

public static class UpdateCore
{
    public const string Repo = "YuuseiP/GlupyTerminal";
    public const string AssetName = "GlupyTerminal-win-x64.zip";
    public const string ExeName = "格鲁菲终端.exe";
    public const string PluginRel = @"plugin\AccountSnapshot.dll";
    public const int MaxAutoAttempts = 2;   // 同一个版本自动安装最多试两次，免得失败了反复重启
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };
    static readonly object stateLock = new object(), logLock = new object();

    public static string Dir(string root) { return Path.Combine(root, "captures", "update"); }
    static string StateFile(string root) { return Path.Combine(Dir(root), "update-state.json"); }
    static string PrefsFile(string root) { return Path.Combine(root, "captures", "app-prefs.json"); }

    // ---------------- 小工具 ----------------
    public static Dictionary<string, object> ReadJsonFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(file, Encoding.UTF8))
                return Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
        }
        catch { return null; }
    }

    public static void WriteJsonFile(string path, object data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string staging = path + ".upd.tmp";
        File.WriteAllText(staging, Json.Serialize(data), new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(staging, path, null);
        else File.Move(staging, path);
    }

    public static Dictionary<string, object> ReadState(string root)
    {
        lock (stateLock) return ReadJsonFile(StateFile(root)) ?? new Dictionary<string, object>();
    }

    public static void WriteState(string root, Dictionary<string, object> state)
    {
        lock (stateLock)
        {
            try { WriteJsonFile(StateFile(root), state); } catch { }
        }
    }

    public static string Str(Dictionary<string, object> map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) && value != null ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : "";
    }

    public static Dictionary<string, object> Map(Dictionary<string, object> map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
    }

    public static int Int(Dictionary<string, object> map, string key)
    {
        int value;
        return int.TryParse(Str(map, key), out value) ? value : 0;
    }

    public static bool Bool(Dictionary<string, object> map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) && value is bool && (bool)value;
    }

    public static Dictionary<string, object> Obj(params object[] pairs)
    {
        var map = new Dictionary<string, object>();
        for (int i = 0; i + 1 < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
        return map;
    }

    // 日志：captures/update/update.log（超过 256 KB 滚到 .1）+ captures/logs/terminal.log（终端的事件日志，问题反馈打包时带上）
    public static void Log(string root, string message)
    {
        lock (logLock)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine;
            try
            {
                string dir = Dir(root);
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "update.log");
                if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024)
                {
                    string old = Path.Combine(dir, "update.1.log");
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(file, old);
                }
                File.AppendAllText(file, line, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    // 更新助手是另一个进程，终端的 Log() 用不了：直接追加到 terminal.log（滚动由终端负责）
    public static void LogTerminal(string root, string message)
    {
        Log(root, message);
        try
        {
            string dir = Path.Combine(root, "captures", "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "terminal.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [更新助手] " + message + Environment.NewLine, new UTF8Encoding(false));
        }
        catch { }
    }

    public static bool IsDevCheckout(string root)
    {
        string git = Path.Combine(root, ".git");
        return Directory.Exists(git) || File.Exists(git);
    }

    // 设置页三档：auto（默认）/ notify / off，存 captures/app-prefs.json 的 updateMode
    public static string Mode(string root)
    {
        string mode = Str(ReadJsonFile(PrefsFile(root)), "updateMode");
        return mode == "notify" || mode == "off" ? mode : "auto";
    }

    public static Version ParseVersion(string text)
    {
        Match match = Regex.Match(text ?? "", @"\d+(\.\d+){1,3}");
        Version version;
        return match.Success && Version.TryParse(match.Value, out version) ? version : null;
    }

    // a 比 b 新返回正数；读不出版本号的一方算最旧
    public static int CompareVersions(string a, string b)
    {
        Version va = ParseVersion(a), vb = ParseVersion(b);
        if (va == null) return vb == null ? 0 : -1;
        if (vb == null) return 1;
        return va.CompareTo(vb);
    }

    public static string Sha256(string path)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    // exe 的版本号（AssemblyInformationalVersion → ProductVersion，如 0.0.5）
    public static string ExeVersion(string exe)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            Version version = ParseVersion(info.ProductVersion);
            if (version == null) version = ParseVersion(info.FileVersion);
            if (version == null) return "";
            return version.Revision > 0 ? version.ToString(4) : version.Build >= 0 ? version.ToString(3) : version.ToString(2);
        }
        catch { return ""; }
    }

    public static bool GameRunning()
    {
        try { return Process.GetProcessesByName("BrownDust II").Length > 0; } catch { return false; }
    }

    // 游戏目录：测试用环境变量 → 插件心跳 assistant-status.json 里记下的 gameDir → 官方启动器注册表（和 LocalServer.ResolveGameDir 同一套来源）
    public static string FindGameDir(string root)
    {
        string test = Environment.GetEnvironmentVariable("GLUPY_GAME_DIR");
        if (!string.IsNullOrEmpty(test)) return Directory.Exists(test) ? test : "";
        string dir = Str(ReadJsonFile(Path.Combine(root, "captures", "account", "assistant-status.json")), "gameDir");
        if (dir != "" && File.Exists(Path.Combine(dir, "BrownDust II.exe"))) return dir;
        try
        {
            using (var starter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Neowiz\BrownDust2Starter"))
            {
                if (starter == null) return "";
                foreach (string name in starter.GetSubKeyNames())
                    using (var key = starter.OpenSubKey(name))
                    {
                        string path = key == null ? null : key.GetValue("path") as string;
                        if (!string.IsNullOrEmpty(path) && File.Exists(Path.Combine(path, "BrownDust II.exe"))) return path;
                    }
            }
        }
        catch { }
        return "";
    }

    // 插件 dll 的文件版本（= 助手版本 AssistantVersion，插件 0.1.1 起才写）；没写的读出来是 0.0.0，这里当成空串
    public static string PluginVersion(string dll)
    {
        string version = ExeVersion(dll);
        return version == "" || CompareVersions(version, "0.0.0") <= 0 ? "" : version;
    }

    // ---------------- 插件替换：把新包里的 AccountSnapshot.dll 换进游戏（游戏必须关着；只替换已经装过的） ----------------
    public static PluginResult InstallPlugin(string root, string dll)
    {
        var result = new PluginResult();
        try
        {
            if (!File.Exists(dll)) { result.Code = "missing"; result.Message = "新版本里没有 plugin\\AccountSnapshot.dll，跳过插件替换"; return result; }
            result.Hash = Sha256(dll);
            string game = FindGameDir(root);
            if (game == "") { result.Code = "noGame"; result.Message = "找不到游戏目录，没替换插件（先启动一次游戏，或运行 install-plugin.cmd 装插件）"; return result; }
            string dest = Path.Combine(game, @"BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll");
            if (!File.Exists(dest)) { result.Code = "notInstalled"; result.Message = "游戏里还没装过助手插件，不自动装（要用游戏内助手请运行 install-plugin.cmd）"; return result; }
            if (Sha256(dest) == result.Hash) { result.Code = "same"; result.Message = "游戏里的助手插件已经是新版（" + result.Hash.Substring(0, 8) + "）"; return result; }
            // 比新旧：插件 0.1.1 起把助手版本写进了文件版本，更早的读出来是 0.0.0（算最旧）。游戏里的比终端带的还新就不动（不降级）
            string newVersion = PluginVersion(dll), oldVersion = PluginVersion(dest);
            result.Version = newVersion;
            if (CompareVersions(oldVersion, newVersion) > 0)
            {
                result.Code = "newer";
                result.Message = "游戏里的助手插件（" + oldVersion + "）比终端带的（" + (newVersion == "" ? "旧版" : newVersion) + "）还新，不替换";
                return result;
            }
            if (GameRunning()) { result.Code = "running"; result.Message = "游戏开着，关掉游戏后自动替换助手插件"; return result; }
            string backupDir = Path.Combine(root, "captures", "backup");
            Directory.CreateDirectory(backupDir);
            string backup = Path.Combine(backupDir, "AccountSnapshot." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".dll");
            File.Copy(dest, backup, true);
            Exception last = null;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try { File.Copy(dll, dest, true); last = null; break; }
                catch (Exception error) { last = error; Thread.Sleep(500); }
            }
            if (last != null) throw last;
            if (Sha256(dest) != result.Hash)
            {
                try { File.Copy(backup, dest, true); } catch { }
                result.Code = "error"; result.Message = "替换后哈希对不上，已换回原来的插件";
                return result;
            }
            try { File.Delete(dest + ":Zone.Identifier"); } catch { }
            string build = Path.Combine(root, "captures", "build");
            Directory.CreateDirectory(build);
            File.WriteAllText(Path.Combine(build, "installed-plugin.json"), "{ \"hash\": \"" + result.Hash + "\", \"at\": \"" + DateTime.Now.ToString("o") + "\" }", new UTF8Encoding(false));
            try { File.AppendAllText(Path.Combine(build, "install-plugin.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  自动更新换上助手插件 " + result.Hash.Substring(0, 16) + "…（原来的备份在 " + backup + "）" + Environment.NewLine, new UTF8Encoding(false)); } catch { }
            result.Code = "installed";
            result.Message = "已把新版助手插件换进游戏（" + (oldVersion == "" ? "旧版" : oldVersion) + " → " + (newVersion == "" ? "" : newVersion + " ") + result.Hash.Substring(0, 8) + "，旧插件备份在 captures\\backup\\" + Path.GetFileName(backup) + "）";
            return result;
        }
        catch (Exception error)
        {
            result.Code = "error";
            result.Message = "替换助手插件失败：" + error.Message;
            return result;
        }
    }

    // ---------------- 检查：GitHub API → 退回看 releases/latest 的跳转 ----------------
    static WebRequest NewRequest(string url, int timeout)
    {
        var request = WebRequest.Create(url);
        request.Timeout = timeout;
        var http = request as HttpWebRequest;
        if (http != null)
        {
            http.UserAgent = "GlupyTerminal/" + Program.AppVersion + " (+https://github.com/" + Repo + ")";
            http.ReadWriteTimeout = 60000;
            http.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        }
        return request;
    }

    static string Fetch(string url)
    {
        var request = NewRequest(url, 30000);
        var http = request as HttpWebRequest;
        if (http != null) http.Accept = "application/vnd.github+json";
        using (var response = request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            return reader.ReadToEnd();
    }

    // 只认 https（测试时 GLUPY_UPDATE_URL 才放行 file:///）
    static bool AllowedUrl(string url, bool test)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
        return uri.Scheme == "https" || (test && uri.Scheme == "file");
    }

    public static ReleaseInfo FetchLatest()
    {
        string test = Environment.GetEnvironmentVariable("GLUPY_UPDATE_URL");
        bool isTest = !string.IsNullOrEmpty(test);
        string apiError = "";
        try { return ParseApi(Fetch(isTest ? test : "https://api.github.com/repos/" + Repo + "/releases/latest"), isTest); }
        catch (Exception error) { apiError = error.Message; if (isTest) throw; }
        // API 被限流（每小时 60 次）或不通：看网页版 latest 跳到哪个标签，资产地址按固定格式拼
        try
        {
            var request = (HttpWebRequest)NewRequest("https://github.com/" + Repo + "/releases/latest", 30000);
            request.AllowAutoRedirect = false;
            request.Method = "HEAD";
            string location;
            using (var response = (HttpWebResponse)request.GetResponse()) location = response.Headers["Location"] ?? "";
            Match match = Regex.Match(location, @"/releases/tag/([^/?#]+)");
            if (!match.Success) throw new Exception("没找到最新版本的标签");
            string tag = Uri.UnescapeDataString(match.Groups[1].Value);
            var info = new ReleaseInfo { Tag = tag, Version = VersionOfTag(tag), Url = "https://github.com/" + Repo + "/releases/tag/" + tag };
            info.ZipUrl = "https://github.com/" + Repo + "/releases/download/" + tag + "/" + AssetName;
            info.ShaUrl = info.ZipUrl + ".sha256";
            if (info.Version == "") throw new Exception("标签 " + tag + " 读不出版本号");
            return info;
        }
        catch (Exception error) { throw new Exception("连不上 GitHub（" + apiError + "；" + error.Message + "）"); }
    }

    static string VersionOfTag(string tag)
    {
        Version version = ParseVersion(tag);
        return version == null ? "" : version.ToString();
    }

    static ReleaseInfo ParseApi(string text, bool isTest)
    {
        var data = Json.Deserialize<Dictionary<string, object>>(text);
        var info = new ReleaseInfo { Tag = Str(data, "tag_name"), Url = Str(data, "html_url"), Notes = Str(data, "body") };
        info.Version = VersionOfTag(info.Tag);
        if (info.Version == "") throw new Exception("最新发布的标签「" + info.Tag + "」读不出版本号");
        object assets;
        if (data.TryGetValue("assets", out assets) && assets is IEnumerable)
            foreach (object item in (IEnumerable)assets)
            {
                var asset = item as Dictionary<string, object>;
                string name = Str(asset, "name"), url = Str(asset, "browser_download_url");
                if (!AllowedUrl(url, isTest)) continue;
                if (name == AssetName) info.ZipUrl = url;
                else if (name == AssetName + ".sha256") info.ShaUrl = url;
            }
        if (info.ZipUrl == "") throw new Exception(info.Tag + " 里没有 " + AssetName);
        if (info.ShaUrl == "") throw new Exception(info.Tag + " 里没有 " + AssetName + ".sha256，不敢装没法核对的包");
        if (info.Notes.Length > 4000) info.Notes = info.Notes.Substring(0, 4000) + "…";
        return info;
    }

    // 下载到 .part，完整后改名；progress(已下载, 总字节) 每 64 KB 回调一次
    public static void Download(string url, string file, Action<long, long> progress)
    {
        string part = file + ".part";
        var request = NewRequest(url, 30000);
        using (var response = request.GetResponse())
        using (var input = response.GetResponseStream())
        using (var output = new FileStream(part, FileMode.Create, FileAccess.Write))
        {
            long total = response.ContentLength, done = 0;
            var buffer = new byte[65536];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                done += read;
                if (progress != null) progress(done, total);
            }
            if (total > 0 && done != total) throw new Exception("没下载完（" + done + " / " + total + " 字节）");
        }
        if (File.Exists(file)) File.Delete(file);
        File.Move(part, file);
    }

    // 解压发布包：去掉顶层的 GlupyTerminal\ 文件夹，防目录穿越；包名按 UTF-8 解（exe 名是中文）
    public static void Extract(string zip, string dest)
    {
        if (Directory.Exists(dest)) Directory.Delete(dest, true);
        Directory.CreateDirectory(dest);
        string full = Path.GetFullPath(dest).TrimEnd('\\') + "\\";
        using (var file = new FileStream(zip, FileMode.Open, FileAccess.Read))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Read, false, Encoding.UTF8))
        {
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName.Replace('/', '\\');
                if (name.StartsWith("GlupyTerminal\\", StringComparison.OrdinalIgnoreCase)) name = name.Substring("GlupyTerminal\\".Length);
                if (name == "" || name.EndsWith("\\")) continue;
                string target = Path.GetFullPath(Path.Combine(dest, name));
                if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new Exception("发布包里有越界路径：" + entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var input = entry.Open())
                using (var output = new FileStream(target, FileMode.Create, FileAccess.Write)) input.CopyTo(output);
            }
        }
    }

    // 已下载好、比当前新、还能自动装（同一版本自动装最多两次；上次装这个版本失败了就不再自动装，等手动点）
    public static bool CanAutoApply(Dictionary<string, object> state, string current)
    {
        var staged = Map(state, "staged");
        if (staged == null) return false;
        string version = Str(staged, "version");
        if (CompareVersions(version, current) <= 0) return false;
        if (Int(staged, "attempts") >= MaxAutoAttempts) return false;
        var last = Map(state, "lastApply");
        if (last != null && Str(last, "to") == version && !Bool(last, "ok")) return false;
        string dir = Str(staged, "dir");
        return dir != "" && File.Exists(Path.Combine(dir, ExeName));
    }

    // ---------------- 启动更新助手：复制当前 exe 当助手（新包的 exe 留在原地不运行），写任务文件 ----------------
    public static string SpawnHelper(string root, bool relaunch, bool tray, bool launchGame)
    {
        try
        {
            var state = ReadState(root);
            var staged = Map(state, "staged");
            if (staged == null) return "还没有下载好的新版本";
            string stage = Str(staged, "dir"), to = Str(staged, "version");
            if (!File.Exists(Path.Combine(stage, ExeName))) return "下载好的新版本不完整，重新检查一次更新";
            staged["attempts"] = Int(staged, "attempts") + 1;
            WriteState(root, state);
            string dir = Dir(root);
            Directory.CreateDirectory(dir);
            string self = Process.GetCurrentProcess().MainModule.FileName;
            string helper = Path.Combine(dir, "apply-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".exe");
            File.Copy(self, helper, true);
            string job = Path.Combine(dir, "apply-job.json");
            WriteJsonFile(job, Obj("stage", stage, "root", root, "pid", Process.GetCurrentProcess().Id, "from", Program.AppVersion, "to", to,
                "relaunch", relaunch, "tray", tray, "launchGame", launchGame, "exe", Path.Combine(root, ExeName)));
            Process.Start(new ProcessStartInfo(helper, "--apply-update \"" + job + "\"") { UseShellExecute = false, WorkingDirectory = dir });
            Log(root, "更新助手已启动：终端退出后把 " + Program.AppVersion + " 更新到 " + to + (relaunch ? "，装完重新打开终端" : ""));
            return "";
        }
        catch (Exception error)
        {
            Log(root, "⚠ 更新助手没能启动：" + error.Message);
            return "更新助手没能启动：" + error.Message;
        }
    }

    // 打开终端时：有下载好的新版本就先更新再打开（auto 模式；开发目录不装）。返回 true = 已交给更新助手，本次启动到此为止
    public static bool StartupApply(string root, bool tray, bool launchGame)
    {
        try
        {
            if (IsDevCheckout(root) || Mode(root) != "auto") return false;
            if (!CanAutoApply(ReadState(root), Program.AppVersion)) return false;
            return SpawnHelper(root, true, tray, launchGame) == "";
        }
        catch { return false; }
    }
}

// ---------------- 更新助手（--apply-update <任务文件>）：等旧终端退出 → 覆盖文件 → 换插件 → 按需重开终端 ----------------
public static class UpdateApply
{
    public static int Run(string jobFile)
    {
        var job = UpdateCore.ReadJsonFile(jobFile);
        if (job == null) return 2;
        string root = UpdateCore.Str(job, "root"), stage = UpdateCore.Str(job, "stage"), from = UpdateCore.Str(job, "from"), to = UpdateCore.Str(job, "to");
        bool ok = false;
        string message = "", backupRel = "";
        try
        {
            WaitForOldTerminal(UpdateCore.Int(job, "pid"));
            message = Apply(root, stage, from, to, out backupRel);
            ok = true;
        }
        catch (Exception error) { message = error.Message; }
        UpdateCore.LogTerminal(root, ok ? "已从 " + from + " 更新到 " + to + "：" + message : "⚠ 更新到 " + to + " 失败，已还原原来的文件：" + message);

        var state = UpdateCore.ReadState(root);
        state["lastApply"] = UpdateCore.Obj("from", from, "to", to, "at", DateTime.Now.ToString("o"), "ok", ok, "message", message, "announced", false, "backup", backupRel);
        if (ok)
        {
            state.Remove("staged");
            state["state"] = "uptodate";
            state["error"] = "";
            // 新包带来的助手插件：游戏关着就马上换，开着就记成待替换，终端每 10 秒看一次
            string dll = Path.Combine(root, UpdateCore.PluginRel);
            if (File.Exists(dll))
            {
                var result = UpdateCore.InstallPlugin(root, dll);
                bool pending = result.Code == "running" || result.Code == "error";
                if (pending) state["pluginPending"] = UpdateCore.Obj("version", to, "hash", result.Hash, "at", DateTime.Now.ToString("o"), "message", result.Message);
                else
                {
                    state.Remove("pluginPending");
                    state["plugin"] = UpdateCore.Obj("at", DateTime.Now.ToString("o"), "version", to, "code", result.Code, "ok", result.Code == "installed" || result.Code == "same", "message", result.Message, "hash", result.Hash);
                }
                UpdateCore.LogTerminal(root, (result.Code == "error" ? "⚠ " : "") + result.Message);
            }
        }
        else
        {
            state["state"] = "error";
            state["error"] = "更新到 " + to + " 失败：" + message;
        }
        UpdateCore.WriteState(root, state);
        if (ok) Cleanup(root, stage);

        if (UpdateCore.Bool(job, "relaunch"))
        {
            try
            {
                string exe = UpdateCore.Str(job, "exe");
                string args = (UpdateCore.Bool(job, "tray") ? "--tray" : "") + (UpdateCore.Bool(job, "launchGame") ? " --launch-game" : "");
                Process.Start(new ProcessStartInfo(exe, args.Trim()) { UseShellExecute = true, WorkingDirectory = root });
            }
            catch (Exception error) { UpdateCore.LogTerminal(root, "⚠ 更新后没能重新打开终端：" + error.Message); }
        }
        return ok ? 0 : 1;
    }

    // 等旧终端进程退出、单实例互斥锁放开（最多 90 秒）
    static void WaitForOldTerminal(int pid)
    {
        try
        {
            using (var old = Process.GetProcessById(pid))
                if (!old.WaitForExit(90000)) throw new Exception("旧终端 90 秒还没退出，这次不更新");
        }
        catch (ArgumentException) { }   // 已经退出了
        bool created;
        for (int i = 0; i < 60; i++)
        {
            bool free = false;
            using (var mutex = new Mutex(false, "Local\\BD2GearApp", out created))
            {
                try { free = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { free = true; }   // 旧终端被强行结束：锁已经归我们
                if (free) mutex.ReleaseMutex();
            }
            if (free) break;
            Thread.Sleep(500);
        }
        Thread.Sleep(500);
    }

    static bool SameFile(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        return fa.Length == fb.Length && UpdateCore.Sha256(a) == UpdateCore.Sha256(b);
    }

    static void CopyWithRetry(string src, string dst)
    {
        Exception last = null;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal);
                File.Copy(src, dst, true);
                return;
            }
            catch (Exception error) { last = error; Thread.Sleep(500); }
        }
        throw new Exception("复制 " + dst + " 失败：" + (last == null ? "" : last.Message));
    }

    // 不碰的路径：用户数据（captures 里的快照、设置、计划、日志）和 git 仓库
    static bool Protected(string rel)
    {
        return rel.StartsWith("captures\\", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(".git\\", StringComparison.OrdinalIgnoreCase) || rel.Equals(".git", StringComparison.OrdinalIgnoreCase);
    }

    static string Apply(string root, string stage, string from, string to, out string backupRel)
    {
        backupRel = "";
        if (UpdateCore.IsDevCheckout(root)) throw new Exception("这是开发目录（有 .git），不自动覆盖文件");
        if (!File.Exists(Path.Combine(stage, UpdateCore.ExeName)) || !File.Exists(Path.Combine(stage, "ui", "index.html"))) throw new Exception("下载好的新版本不完整");
        string stageFull = Path.GetFullPath(stage).TrimEnd('\\') + "\\";
        var files = Directory.GetFiles(stage, "*", SearchOption.AllDirectories).Select(f => Path.GetFullPath(f).Substring(stageFull.Length)).Where(rel => !Protected(rel)).ToList();
        var fresh = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        // 上一个发布包装过、新包里没有的文件：挪进备份（第一次自动更新没有清单，不删任何文件）
        string manifest = Path.Combine(UpdateCore.Dir(root), "installed-files.txt");
        var stale = new List<string>();
        if (File.Exists(manifest))
            foreach (string line in File.ReadAllLines(manifest, Encoding.UTF8))
            {
                string rel = line.Trim();
                if (rel == "" || fresh.Contains(rel) || Protected(rel) || rel.Contains("..") || Path.IsPathRooted(rel)) continue;
                if (File.Exists(Path.Combine(root, rel))) stale.Add(rel);
            }

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        backupRel = @"captures\update\backup\" + (from == "" ? "old" : from) + "-" + stamp;
        string backup = Path.Combine(root, backupRel);
        var replaced = new List<string>();
        var created = new List<string>();
        var removed = new List<string>();
        try
        {
            foreach (string rel in files)
            {
                string src = Path.Combine(stage, rel), dst = Path.Combine(root, rel);
                if (File.Exists(dst))
                {
                    if (SameFile(src, dst)) continue;
                    CopyWithRetry(dst, Path.Combine(backup, rel));
                    replaced.Add(rel);
                }
                else created.Add(rel);
                CopyWithRetry(src, dst);
            }
            foreach (string rel in stale)
            {
                string dst = Path.Combine(root, rel);
                CopyWithRetry(dst, Path.Combine(backup, rel));
                File.SetAttributes(dst, FileAttributes.Normal);
                File.Delete(dst);
                removed.Add(rel);
            }
        }
        catch (Exception error)
        {
            // 整批还原：换过的拷回来，新建的删掉，删掉的放回去
            foreach (string rel in replaced) { try { CopyWithRetry(Path.Combine(backup, rel), Path.Combine(root, rel)); } catch { } }
            foreach (string rel in created) { try { File.Delete(Path.Combine(root, rel)); } catch { } }
            foreach (string rel in removed) { try { CopyWithRetry(Path.Combine(backup, rel), Path.Combine(root, rel)); } catch { } }
            throw new Exception(error.Message);
        }
        File.WriteAllLines(manifest, files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray(), new UTF8Encoding(false));
        if (!Directory.Exists(backup)) backupRel = "";
        return "换了 " + replaced.Count + " 个文件、新增 " + created.Count + " 个、删掉 " + removed.Count + " 个旧文件" + (backupRel != "" ? "（旧文件备份在 " + backupRel + "）" : "");
    }

    // 装好后清掉下载的包和解压目录；备份只留最近 3 份
    static void Cleanup(string root, string stage)
    {
        string dir = UpdateCore.Dir(root);
        try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
        try { foreach (string zip in Directory.GetFiles(dir, "GlupyTerminal-*.zip*")) File.Delete(zip); } catch { }
        try
        {
            string backups = Path.Combine(dir, "backup");
            if (Directory.Exists(backups))
                foreach (string old in Directory.GetDirectories(backups).OrderByDescending(d => Directory.GetCreationTime(d)).Skip(3))
                {
                    try { Directory.Delete(old, true); } catch { }
                }
        }
        catch { }
    }
}

// ---------------- 终端这边：定时检查、下载、待替换插件、自动重启更新、/api/update ----------------
public sealed partial class LocalServer
{
    readonly object updateLock = new object();
    Dictionary<string, object> updateState;
    Thread updateThread;
    DateTime updateNextCheck = DateTime.MinValue, pluginNextTry = DateTime.MinValue, pluginCheckAt = DateTime.MinValue;
    bool pluginChecked;
    long updateDone, updateTotal;
    bool updateHelperStarted, updateRestartAsked, updateCleaned;
    string updateLastError = "", updateNoticed = "";
    bool? devCheckout;
    // 终端窗口在不在屏幕上（AppForm 设置）：缩在托盘里时才会自动重启更新
    public volatile bool WindowHidden;
    // 要求重启终端来装更新：参数 = 重开后是否留在托盘（自动更新时 true，页面上点「立即重启并更新」时 false）
    public event Action<bool> UpdateRestartRequested;

    bool DevCheckout { get { if (devCheckout == null) devCheckout = UpdateCore.IsDevCheckout(Root); return devCheckout.Value; } }

    Dictionary<string, object> UpdState()
    {
        if (updateState == null) updateState = UpdateCore.ReadState(Root);
        return updateState;
    }

    // 改状态都在 updateLock 里做，改完写盘；不要在锁里调 Log()（Log 拿 statusLock）
    void UpdSet(Action<Dictionary<string, object>> change)
    {
        lock (updateLock)
        {
            change(UpdState());
            UpdateCore.WriteState(Root, updateState);
        }
    }

    bool UpdateBusy { get { var thread = updateThread; return thread != null && thread.IsAlive; } }

    void UpdateLog(string message)
    {
        UpdateCore.Log(Root, message);
        Log(message);
    }

    // Watch() 每 2 秒调一次。blocked = 游戏内助手报「未适配当前客户端」
    void UpdateTick(bool blocked)
    {
        try
        {
            if (!updateCleaned) { updateCleaned = true; UpdateCleanup(); }
            string mode = UpdateCore.Mode(Root);
            DateTime now = DateTime.Now;
            if (updateNextCheck == DateTime.MinValue) updateNextCheck = now.AddSeconds(20);
            if (blocked && updateNextCheck > now.AddMinutes(30)) updateNextCheck = now.AddMinutes(30);   // 游戏更新了、插件停用：勤快点查，作者一发适配版就装上
            if (mode != "off" && now >= updateNextCheck && !UpdateBusy)
            {
                updateNextCheck = now.AddHours(6);
                StartUpdateWork(mode == "auto" && !DevCheckout, false);
            }
            PluginStartupTick(now, mode);
            PluginPendingTick(now);
            AutoRestartTick(mode);
        }
        catch (Exception error) { UpdateCore.Log(Root, "⚠ 更新检查出错：" + error.Message); }
    }

    // 启动后清理：上次留下的更新助手副本、已经装过的旧解压目录
    void UpdateCleanup()
    {
        try
        {
            string dir = UpdateCore.Dir(Root);
            if (!Directory.Exists(dir)) return;
            foreach (string helper in Directory.GetFiles(dir, "apply-*.exe")) { try { File.Delete(helper); } catch { } }
            try { File.Delete(Path.Combine(dir, "apply-job.json")); } catch { }
            string stageRoot = Path.Combine(dir, "stage");
            if (Directory.Exists(stageRoot))
            {
                string keep = "";
                lock (updateLock) { var staged = UpdateCore.Map(UpdState(), "staged"); if (staged != null) keep = Path.GetFullPath(UpdateCore.Str(staged, "dir")).TrimEnd('\\'); }
                foreach (string old in Directory.GetDirectories(stageRoot))
                    if (!Path.GetFullPath(old).TrimEnd('\\').Equals(keep, StringComparison.OrdinalIgnoreCase)) { try { Directory.Delete(old, true); } catch { } }
            }
            // 已经装上的版本（或更旧）就不再算「下载好待安装」
            UpdSet(state =>
            {
                var staged = UpdateCore.Map(state, "staged");
                if (staged != null && UpdateCore.CompareVersions(UpdateCore.Str(staged, "version"), Program.AppVersion) <= 0)
                {
                    state.Remove("staged");
                    if (UpdateCore.Str(state, "state") == "ready") state["state"] = "uptodate";
                }
                // 上次检查 / 下载到一半终端就退了：不再显示「正在检查」
                string st = UpdateCore.Str(state, "state");
                if (st == "checking" || st == "downloading") state["state"] = "idle";
            });
        }
        catch { }
    }

    // 后台检查（download = 有新版就顺便下载、解压）。返回 "" = 已开始
    string StartUpdateWork(bool download, bool manual)
    {
        lock (updateLock)
        {
            if (UpdateBusy) return "正在检查 / 下载更新，稍等";
            updateThread = new Thread(() => UpdateWork(download, manual)) { IsBackground = true, Name = "update" };
            updateThread.Start();
            return "";
        }
    }

    void UpdateWork(bool download, bool manual)
    {
        string version = "";
        try
        {
            UpdSet(state => { state["state"] = "checking"; });
            var info = UpdateCore.FetchLatest();
            version = info.Version;
            bool newer = UpdateCore.CompareVersions(info.Version, Program.AppVersion) > 0;
            bool readyAlready = false;
            UpdSet(state =>
            {
                state["checkedAt"] = DateTime.Now.ToString("o");
                state["latest"] = info.Version;
                state["tag"] = info.Tag;
                state["releaseUrl"] = info.Url;
                state["notes"] = info.Notes;
                state["error"] = "";
                var staged = UpdateCore.Map(state, "staged");
                readyAlready = staged != null && UpdateCore.Str(staged, "version") == info.Version && File.Exists(Path.Combine(UpdateCore.Str(staged, "dir"), UpdateCore.ExeName));
                state["state"] = !newer ? "uptodate" : readyAlready ? "ready" : download ? "downloading" : "available";
            });
            updateLastError = "";
            if (!newer) { if (manual) UpdateLog("检查更新：已是最新版本 " + Program.AppVersion); return; }
            if (readyAlready) return;
            if (!download)
            {
                if (manual || updateNoticed != info.Version) UpdateLog("发现新版本 " + info.Version + (DevCheckout ? "（开发目录：只提示，不自动下载安装）" : "：到「设置 → 自动更新」下载并安装"));
                updateNoticed = info.Version;
                return;
            }
            UpdateLog("发现新版本 " + info.Version + "，开始下载");
            string dir = UpdateCore.Dir(Root);
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, "GlupyTerminal-" + info.Version + ".zip");
            updateDone = 0; updateTotal = 0;
            UpdateCore.Download(info.ZipUrl, zip, (done, total) => { updateDone = done; updateTotal = total; });
            string shaFile = zip + ".sha256";
            UpdateCore.Download(info.ShaUrl, shaFile, null);
            Match expect = Regex.Match(File.ReadAllText(shaFile), "[0-9A-Fa-f]{64}");
            if (!expect.Success) throw new Exception("发布页上的 .sha256 读不出哈希");
            string actual = UpdateCore.Sha256(zip);
            if (!actual.Equals(expect.Value, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(zip); } catch { } throw new Exception("下载的包哈希对不上（可能没下完或被改过），已删掉，下次再试"); }
            string stage = Path.Combine(dir, "stage", info.Version);
            UpdateCore.Extract(zip, stage);
            string exe = Path.Combine(stage, UpdateCore.ExeName);
            if (!File.Exists(exe) || !File.Exists(Path.Combine(stage, "ui", "index.html"))) throw new Exception("发布包里缺 " + UpdateCore.ExeName + " 或 ui\\index.html");
            string exeVersion = UpdateCore.ExeVersion(exe);
            if (UpdateCore.CompareVersions(exeVersion, Program.AppVersion) <= 0) throw new Exception("发布包里的终端版本是 " + (exeVersion == "" ? "（读不出）" : exeVersion) + "，不比当前的 " + Program.AppVersion + " 新");
            string plugin = Path.Combine(stage, UpdateCore.PluginRel);
            string pluginHash = File.Exists(plugin) ? UpdateCore.Sha256(plugin) : "";
            UpdSet(state =>
            {
                state["staged"] = UpdateCore.Obj("version", exeVersion, "tag", info.Tag, "dir", stage, "zipSha", actual, "pluginHash", pluginHash, "at", DateTime.Now.ToString("o"), "attempts", 0);
                state["state"] = "ready";
            });
            UpdateLog("新版本 " + exeVersion + " 已下载好、哈希核对一致" + (pluginHash != "" ? "（带新版助手插件 " + pluginHash.Substring(0, 8) + "）" : "") + "：" + (UpdateCore.Mode(Root) == "auto" ? "终端缩到托盘且游戏没开时自动重启更新，退出终端时也会更新" : "到「设置 → 自动更新」点「立即重启并更新」"));
        }
        catch (Exception error)
        {
            string text = error.Message;
            updateNextCheck = DateTime.Now.AddHours(1);
            UpdSet(state => { state["state"] = "error"; state["error"] = text; state["checkedAt"] = DateTime.Now.ToString("o"); });
            if (manual || text != updateLastError) UpdateLog("⚠ " + (version != "" ? "下载新版本 " + version : "检查更新") + "失败：" + text);
            updateLastError = text;
        }
    }

    // 启动后核对一次游戏里的插件：手动解压覆盖终端（没走自动更新）时，包里的插件也能换进游戏。
    // 只在 auto 模式、非开发目录做；游戏里的比包里的新（newer）、没装过（notInstalled）都不动；游戏开着就记成待替换，交给 PluginPendingTick。
    // 找不到游戏目录时 10 分钟后再看一次（插件心跳写下 gameDir 后就能找到）。
    void PluginStartupTick(DateTime now, string mode)
    {
        if (pluginChecked || now < pluginCheckAt) return;
        if (pluginCheckAt == DateTime.MinValue) { pluginCheckAt = now.AddSeconds(5); return; }
        pluginChecked = true;
        if (mode != "auto" || DevCheckout) return;
        string dll = Path.Combine(Root, UpdateCore.PluginRel);
        if (!File.Exists(dll)) return;
        lock (updateLock) if (UpdateCore.Map(UpdState(), "pluginPending") != null) return;
        var result = UpdateCore.InstallPlugin(Root, dll);
        if (result.Code == "noGame") { pluginChecked = false; pluginCheckAt = now.AddMinutes(10); return; }
        if (result.Code == "running" || result.Code == "error")
        {
            UpdSet(state => state["pluginPending"] = UpdateCore.Obj("version", result.Version == "" ? Program.AppVersion : result.Version, "hash", result.Hash, "at", DateTime.Now.ToString("o"), "message", result.Message));
            UpdateLog("游戏里的助手插件和终端带的不一样：" + result.Message);
            return;
        }
        if (result.Code == "installed")
        {
            UpdSet(state => state["plugin"] = UpdateCore.Obj("at", DateTime.Now.ToString("o"), "version", result.Version == "" ? Program.AppVersion : result.Version, "code", result.Code,
                "ok", true, "message", result.Message, "hash", result.Hash));
            UpdateLog(result.Message);
        }
        else if (result.Code == "newer") UpdateCore.Log(Root, result.Message);
    }

    // 更新带来的新插件：游戏一关就换进去（每 10 秒看一次；复制失败 1 分钟后再试）
    void PluginPendingTick(DateTime now)
    {
        if (now < pluginNextTry) return;
        pluginNextTry = now.AddSeconds(10);
        Dictionary<string, object> pending;
        lock (updateLock) pending = UpdateCore.Map(UpdState(), "pluginPending");
        if (pending == null || UpdateCore.GameRunning()) return;
        var result = UpdateCore.InstallPlugin(Root, Path.Combine(Root, UpdateCore.PluginRel));
        if (result.Code == "running") return;
        if (result.Code == "error")
        {
            pluginNextTry = now.AddMinutes(1);
            string old = UpdateCore.Str(pending, "message");
            UpdSet(state => { var p = UpdateCore.Map(state, "pluginPending"); if (p != null) p["message"] = result.Message; });
            if (old != result.Message) UpdateLog("⚠ " + result.Message + "（1 分钟后再试）");
            return;
        }
        UpdSet(state =>
        {
            state.Remove("pluginPending");
            state["plugin"] = UpdateCore.Obj("at", DateTime.Now.ToString("o"), "version", UpdateCore.Str(pending, "version"), "code", result.Code,
                "ok", result.Code == "installed" || result.Code == "same", "message", result.Message, "hash", result.Hash);
        });
        UpdateLog(result.Message);
    }

    // auto 模式：下载好了、终端缩在托盘里、游戏没开、没在同步 / 刷立绘 / 录问题 → 自动重启更新（重开后仍在托盘）
    void AutoRestartTick(string mode)
    {
        if (mode != "auto" || DevCheckout || updateHelperStarted || updateRestartAsked || !WindowHidden) return;
        bool can;
        lock (updateLock) can = UpdateCore.CanAutoApply(UpdState(), Program.AppVersion);
        if (!can || UpdateCore.GameRunning() || FeedbackRecording() != null) return;
        lock (syncLock) if (syncProcess != null && !syncProcess.HasExited) return;
        lock (artLock) if (artProcess != null && !artProcess.HasExited) return;
        var handler = UpdateRestartRequested;
        if (handler == null) return;
        updateRestartAsked = true;
        UpdateLog("终端在托盘里、游戏没开：自动重启装新版本");
        handler(true);
    }

    // AppForm 调：启动更新助手（成功后 AppForm 退出程序）
    public string StartUpdateHelper(bool relaunch, bool tray, bool launchGame)
    {
        if (DevCheckout) return "这是开发目录（有 .git），不自动覆盖文件：用 git 更新";
        if (updateHelperStarted) return "";
        string error = UpdateCore.SpawnHelper(Root, relaunch, tray, launchGame);
        if (error == "") { updateHelperStarted = true; lock (updateLock) updateState = null; }
        else { updateRestartAsked = false; Log("⚠ " + error); }
        return error;
    }

    // 托盘「退出」时要不要顺手装：auto 模式、下载好了、还能自动装
    public bool ApplyOnExitWanted()
    {
        if (DevCheckout || updateHelperStarted || UpdateCore.Mode(Root) != "auto") return false;
        lock (updateLock) return UpdateCore.CanAutoApply(UpdState(), Program.AppVersion);
    }

    // 更新后第一次打开：托盘气泡说一声（只说一次）
    public string AnnounceUpdate()
    {
        string note = "";
        bool ok = false;
        UpdSet(state =>
        {
            var last = UpdateCore.Map(state, "lastApply");
            if (last == null || UpdateCore.Bool(last, "announced")) return;
            last["announced"] = true;
            ok = UpdateCore.Bool(last, "ok");
            if (ok && UpdateCore.Str(last, "to") == Program.AppVersion) note = "已自动更新到 " + Program.AppVersion + "（原来是 " + UpdateCore.Str(last, "from") + "）";
            else if (!ok) note = "更新到 " + UpdateCore.Str(last, "to") + " 没成功，已还原原来的文件：" + UpdateCore.Str(last, "message");
            var plugin = UpdateCore.Map(state, "plugin");
            var pending = UpdateCore.Map(state, "pluginPending");
            if (ok && pending != null) note += "；助手插件等游戏关掉后自动替换";
            else if (ok && plugin != null && UpdateCore.Str(plugin, "version") == Program.AppVersion) note += "；" + UpdateCore.Str(plugin, "message");
        });
        if (note != "") Log((ok ? "" : "⚠ ") + note);
        return note;
    }

    Dictionary<string, object> UpdateStatus(bool brief)
    {
        lock (updateLock)
        {
            var state = UpdState();
            var staged = UpdateCore.Map(state, "staged");
            var pending = UpdateCore.Map(state, "pluginPending");
            string stagedVersion = staged != null && UpdateCore.CompareVersions(UpdateCore.Str(staged, "version"), Program.AppVersion) > 0 ? UpdateCore.Str(staged, "version") : "";
            string st = UpdateCore.Str(state, "state");
            if ((st == "checking" || st == "downloading") && !UpdateBusy) st = "error";
            var result = UpdateCore.Obj("mode", UpdateCore.Mode(Root), "current", Program.AppVersion, "dev", DevCheckout, "state", st == "" ? "idle" : st,
                "latest", UpdateCore.Str(state, "latest"), "staged", stagedVersion, "error", UpdateCore.Str(state, "error"),
                "done", updateDone, "total", updateTotal, "pluginPending", pending == null ? null : UpdateCore.Str(pending, "message"));
            if (brief) return result;
            result["checkedAt"] = UpdateCore.Str(state, "checkedAt");
            result["releaseUrl"] = UpdateCore.Str(state, "releaseUrl");
            result["notes"] = UpdateCore.Str(state, "notes");
            result["nextCheck"] = updateNextCheck == DateTime.MinValue ? "" : updateNextCheck.ToString("o");
            result["busy"] = UpdateBusy;
            result["plugin"] = UpdateCore.Map(state, "plugin");
            result["lastApply"] = UpdateCore.Map(state, "lastApply");
            result["stagedPlugin"] = staged == null ? "" : UpdateCore.Str(staged, "pluginHash");
            result["attempts"] = staged == null ? 0 : UpdateCore.Int(staged, "attempts");
            return result;
        }
    }

    // GET /api/update：状态；POST { mode } 改设置；POST { action: check | download | apply }
    void UpdateApi(Stream stream, Request request)
    {
        if (request.Method != "POST") { SendJson(stream, 200, UpdateStatus(false)); return; }
        Dictionary<string, object> body = null;
        try { body = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { }
        string mode = UpdateCore.Str(body, "mode"), action = UpdateCore.Str(body, "action");
        if (mode != "")
        {
            if (mode != "auto" && mode != "notify" && mode != "off") { SendJson(stream, 400, Obj("ok", false, "error", "mode 只能是 auto / notify / off")); return; }
            lock (fileLock)
            {
                var prefs = ReadJson(AppPrefsFile()) ?? new Dictionary<string, object>();
                prefs["updateMode"] = mode;
                Directory.CreateDirectory(Path.GetDirectoryName(AppPrefsFile()));
                WriteAtomic(AppPrefsFile(), Json.Serialize(prefs));
            }
            UpdateLog(mode == "auto" ? "自动更新：已改为自动下载并安装（默认）" : mode == "notify" ? "自动更新：已改为只提示，不自动下载安装" : "自动更新：已关闭（不再检查）");
            if (mode != "off" && !UpdateBusy) updateNextCheck = DateTime.Now.AddSeconds(2);
            SendJson(stream, 200, Obj("ok", true));
            return;
        }
        string error;
        if (action == "check") error = StartUpdateWork(UpdateCore.Mode(Root) == "auto" && !DevCheckout, true);
        else if (action == "download") error = DevCheckout ? "这是开发目录（有 .git），不下载安装：用 git 更新" : StartUpdateWork(true, true);
        else if (action == "apply")
        {
            bool ready;
            lock (updateLock) { var staged = UpdateCore.Map(UpdState(), "staged"); ready = staged != null && UpdateCore.CompareVersions(UpdateCore.Str(staged, "version"), Program.AppVersion) > 0; }
            var handler = UpdateRestartRequested;
            error = DevCheckout ? "这是开发目录（有 .git），不自动覆盖文件：用 git 更新" : !ready ? "还没有下载好的新版本" : handler == null ? "只有从「格鲁菲终端.exe」打开时才能装更新" : "";
            if (error == "") { UpdateLog("页面上点了「立即重启并更新」"); handler(false); }
        }
        else error = "action 只能是 check / download / apply";
        SendJson(stream, 200, error == "" ? Obj("ok", true) : Obj("ok", false, "error", error));
    }
}
