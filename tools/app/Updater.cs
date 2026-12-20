// 格鲁菲终端 · 自动更新（终端 0.0.5 起）
// 1. 检查：启动 20 秒后查一次，之后每 6 小时查一次（游戏内助手报「未适配当前客户端」时改成每 30 分钟，等作者发适配好的插件）。
//    查 GitHub API releases/latest（YuuseiP/GlupyTerminal）；API 不通时退回看 github.com/…/releases/latest 跳到哪个标签。
// 2. 下载：GlupyTerminal-win-x64.zip + .sha256，核对哈希后解压到 captures/update/stage/<版本>/，用包里 exe 的版本号复核。
// 3. 安装：终端退出后，由「更新助手」（当前 exe 复制到 captures/update/apply-*.exe，参数 --apply-update <任务文件>）覆盖文件：
//    只改和新包不同的文件，被替换 / 删除的旧文件备份到 captures/update/backup/<旧版本>-<时间>/，中途失败整批还原。
//    什么时候装：updateMode = auto（默认）时，①终端缩在托盘里、游戏没开、没在同步 / 录问题时自动重启更新（重开后仍在托盘）；
//    ②托盘「退出」时；③下次打开终端时（先更新再打开）。页面上也可以点「立即重启并更新」。notify = 只提示，点了才下载、安装；off = 不检查。
// 4. 插件：新包里的 plugin/AccountSnapshot.dll（作者适配好、修好的游戏内助手）装完就换进游戏的 BepInEx\plugins\AccountSnapshot\；
//    游戏开着就记成「待替换」，终端每 10 秒看一次，游戏一关就换。
//    旧插件备份到 captures/backup/AccountSnapshot.<时间>.dll，换完写 captures/build/installed-plugin.json（和 install-plugin.ps1 同一个格式）。
//    终端每次启动也核对一次（PluginStartupTick → EnsureAssistant），0.1.1 起缺什么装什么（和 install-plugin.ps1 同样的五步）：
//    缺 BepInEx 就解压包里自带的 runtime\bepinex\BepInEx_x64_5.4.22.0.zip；缺插件就复制 plugin\AccountSnapshot.dll；
//    补上 BepInEx.cfg 的 HideManagerGameObject = true 和 local.browndust.snapshot.cfg 的 [Export] Directory（指向本终端的 captures\account，
//    快照目录归正在运行的终端：原来指向的终端没在运行就改成本终端，之后每分钟再核对一次，见 SnapshotDirTick；开发目录也做这一项）。补装受设置页「自动安装游戏内助手」控制（captures/app-prefs.json 的 assistantAutoInstall，默认开）；
//    换旧插件仍只在 updateMode = auto 时做。
//    比新旧用 dll 的文件版本（= 助手版本）：游戏里的比包里的新就不动（不降级）；没写版本的老插件算最旧。
// 开发目录（根目录有 .git）只检查、提示，不下载也不覆盖：源码由 git 管，插件由开发者自己编译、安装。
// 状态 captures/update/update-state.json，日志 captures/update/update.log（同时写进 captures/logs/terminal.log，问题反馈会带上）。
// 测试用：环境变量 GLUPY_UPDATE_URL 指向一份和 GitHub API releases/latest 同格式的 JSON（可以是 file:/// 地址，里面的资产地址也可以是 file:///）；
// GLUPY_GAME_DIR 指向一个假的游戏目录（里面要有 BrownDust II.exe）；设了它时，GLUPY_GAME_RUNNING=1 表示「游戏开着」（不看真实进程）。
// 注意：只能用 C# 5 语法（不能用 ?.、$""、out var、表达式体成员）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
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
    // EnsureAssistant 的结果：
    // installed = 这次装了 / 换了 / 补了设置；ok = 都齐了，什么都没动；running = 要装要换，但游戏开着，等关掉；
    // missing = 游戏里缺 BepInEx 或插件，但「自动安装游戏内助手」关着，没装；noGame = 找不到游戏目录；
    // noPackage = 终端文件夹里没有 plugin\AccountSnapshot.dll；bep6 = 游戏里是 BepInEx 6，不支持；error = 复制 / 解压失败（稍后重试）
    public string Code = "", Message = "", Hash = "", Version = "", GameDir = "", Title = "";
    public bool BepInstalled, PluginInstalled, PluginReplaced;
    // DirChanged = 这次把快照目录改到了本终端；RestartGame = 改的时候游戏开着（插件只在游戏启动时读一次目录，要重启游戏才写到本终端）
    public bool DirChanged, RestartGame;
}

// 快照目录（local.browndust.snapshot.cfg 的 [Export] Directory）现在归谁：
// ours = 已经是本终端；busy = 另一个正在运行的终端（不抢）；claim = 空、不是终端、或那个终端没在运行 → 改成本终端
public sealed class SnapshotDir
{
    public string Code = "", Current = "", Other = "";
}

public static class UpdateCore
{
    public const string Repo = "YuuseiP/GlupyTerminal";
    public const string AssetName = "GlupyTerminal-win-x64.zip";
    public const string ExeName = "格鲁菲终端.exe";
    public const string SnapCfgRel = @"BepInEx\config\local.browndust.snapshot.cfg";
    public const string PluginDestRel = @"BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll";
    public const string PluginRel = @"plugin\AccountSnapshot.dll";
    // 发布包自带的 BepInEx（官方 GitHub Release 原版，tools/package-release.ps1 下载并核对；大小、哈希和 install-plugin.ps1 一致）
    public const string BepInExRel = @"runtime\bepinex\BepInEx_x64_5.4.22.0.zip";
    public const long BepInExSize = 622553;
    public const string BepInExSha = "4C149960673F0A387BA7C016C837096AB3A41309D9140F88590BB507C59EDA3F";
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
        ReplaceFile(staging, path, null);
    }

    // 终端里所有「临时文件 → 正式文件」的替换都走这里。目标被别的进程短暂占用（F10 助手每 3 秒读）时
    // File.Replace 会报 IOException（1175 无法删除要被替换的文件）或 UnauthorizedAccessException，隔一会儿再试：
    // 最多 10 次、间隔 40ms。最后一次仍失败：用 log 记一行带路径的日志（可为 null），原样抛出。
    public static void ReplaceFile(string staging, string path, Action<string> log)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(staging, path, null);
                else File.Move(staging, path);
                return;
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                if (attempt >= 10)
                {
                    if (log != null) log("写文件失败（已重试 " + attempt + " 次）：" + path + "：" + error.Message);
                    try { File.Delete(staging); } catch { }
                    throw;
                }
                Thread.Sleep(40);
            }
        }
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

    // 设置页「自动安装游戏内助手」：captures/app-prefs.json 的 assistantAutoInstall，没写 = 开
    public static bool AutoInstall(string root)
    {
        object value;
        var prefs = ReadJsonFile(PrefsFile(root));
        return !(prefs != null && prefs.TryGetValue("assistantAutoInstall", out value) && value is bool && !(bool)value);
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
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GLUPY_GAME_DIR"))) return Environment.GetEnvironmentVariable("GLUPY_GAME_RUNNING") == "1";
        try { return Process.GetProcessesByName("BrownDust II").Length > 0; } catch { return false; }
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    // 进程的 exe 完整路径（PROCESS_QUERY_LIMITED_INFORMATION，不需要管理员）；读不到返回空串
    static string ProcessImage(Process process)
    {
        IntPtr handle = OpenProcess(0x1000, false, process.Id);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var name = new StringBuilder(1024);
            int size = name.Capacity;
            return QueryFullProcessImageName(handle, 0, name, ref size) ? name.ToString() : "";
        }
        finally { CloseHandle(handle); }
    }

    // 正在运行的游戏进程所在目录
    static string RunningGameDir()
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("BrownDust II"))
                using (process)
                {
                    string image = ProcessImage(process);
                    if (image != "") return Path.GetDirectoryName(image);
                }
        }
        catch { }
        return "";
    }

    // 某个终端文件夹里的 格鲁菲终端.exe 是不是正在运行（按 exe 完整路径认）。
    // 测试：设了 GLUPY_GAME_DIR 时只看 GLUPY_RUNNING_TERMINALS（分号分隔的终端文件夹）
    public static bool TerminalRunning(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        string exe = Path.Combine(folder, ExeName);
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GLUPY_GAME_DIR")))
            return (Environment.GetEnvironmentVariable("GLUPY_RUNNING_TERMINALS") ?? "").Split(';').Any(f => SamePath(f, folder));
        try
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
                using (process) if (SamePath(ProcessImage(process), exe)) return true;
        }
        catch { }
        return false;
    }

    // 游戏是不是在 time 之前就开着了（那时改的快照目录，这一局游戏读不到）。读不到启动时间就当是
    public static bool GameStartedBefore(DateTime time)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GLUPY_GAME_DIR"))) return GameRunning();
        try
        {
            foreach (var process in Process.GetProcessesByName("BrownDust II"))
                using (process)
                {
                    try { if (process.StartTime < time) return true; } catch { return true; }
                }
        }
        catch { }
        return false;
    }

    // 快照目录归正在运行的终端（本终端此刻就在运行）：指向本终端 → ours；指向另一个正在运行的终端 → busy，不抢
    // （同一个 Windows 会话里两个终端本来就不能同时开，见 BD2App 的互斥 Local\BD2GearApp，busy 只在另一个登录会话里会出现）；
    // 其余（空、插件默认的 AccountSnapshots、已经删掉的终端、在但没运行的终端）→ claim
    public static SnapshotDir SnapshotDirState(string root, string game)
    {
        var dir = new SnapshotDir();
        dir.Current = (GetIni(Path.Combine(game, SnapCfgRel), "Export", "Directory") ?? "").Trim().Trim('"');
        if (SamePath(dir.Current, Path.Combine(root, "captures", "account"))) { dir.Code = "ours"; return dir; }
        dir.Other = OtherTerminal(dir.Current);
        dir.Code = dir.Other != "" && TerminalRunning(dir.Other) ? "busy" : "claim";
        return dir;
    }

    public static void WriteSnapshotDir(string root, string game)
    {
        string account = Path.Combine(root, "captures", "account");
        string cfg = Path.Combine(game, SnapCfgRel);
        Directory.CreateDirectory(account);
        Directory.CreateDirectory(Path.GetDirectoryName(cfg));
        SetIni(cfg, "Export", "Directory", account);
    }

    // 「快照目录从 X 改到本终端」里的 X
    public static string DirFrom(SnapshotDir dir)
    {
        return dir.Current == "" ? "指向本终端" : "从 " + dir.Current + " 改到本终端";
    }

    // 游戏目录：测试用环境变量 → 插件心跳 assistant-status.json 里记下的 gameDir → 正在运行的游戏进程 → 官方启动器注册表 → 各盘默认安装位置
    // （和 tools/find-game.ps1 同一套来源）
    public static string FindGameDir(string root)
    {
        string test = Environment.GetEnvironmentVariable("GLUPY_GAME_DIR");
        if (!string.IsNullOrEmpty(test)) return Directory.Exists(test) ? test : "";
        string dir = Str(ReadJsonFile(Path.Combine(root, "captures", "account", "assistant-status.json")), "gameDir");
        if (dir != "" && File.Exists(Path.Combine(dir, "BrownDust II.exe"))) return dir;
        dir = RunningGameDir();
        if (dir != "" && File.Exists(Path.Combine(dir, "BrownDust II.exe"))) return dir;
        dir = StarterDir();
        if (dir != "") return dir;
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                foreach (string rel in new[] { @"Neowiz\Browndust2\BrownDust2_10000002", @"Program Files\Neowiz\Browndust2\BrownDust2_10000002" })
                {
                    string path = Path.Combine(drive.RootDirectory.FullName, rel);
                    if (File.Exists(Path.Combine(path, "BrownDust II.exe"))) return path;
                }
            }
        }
        catch { }
        return "";
    }

    static string StarterDir()
    {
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

    // ---------------- 游戏内助手：缺什么装什么（BepInEx、插件、两项设置），旧插件换新（游戏必须关着） ----------------
    // install = 「自动安装游戏内助手」开着：缺 BepInEx / 插件就装，补 HideManagerGameObject 和快照目录；
    // replace = 自动更新是「自动」档：游戏里的插件比包里的旧就换（不降级）。两个都 false 时只检查、报告。
    public static PluginResult EnsureAssistant(string root, string dll, bool install, bool replace)
    {
        var result = new PluginResult();
        try
        {
            if (!File.Exists(dll)) { result.Code = "noPackage"; result.Message = "终端文件夹里没有 plugin\\AccountSnapshot.dll（发布包不完整），装不了游戏内助手：重新下载发布包"; return result; }
            result.Hash = Sha256(dll);
            result.Version = PluginVersion(dll);
            string game = FindGameDir(root);
            if (game == "") { result.Code = "noGame"; result.Message = "找不到游戏目录（没用官方启动器装游戏？）：启动一次游戏，终端会从游戏进程找到目录，关掉游戏后自动装"; return result; }
            result.GameDir = game;
            if (File.Exists(Path.Combine(game, @"BepInEx\core\BepInEx.Core.dll")))
            {
                result.Code = "bep6"; result.Message = "游戏里装的是 BepInEx 6，助手插件只支持 BepInEx 5.4（x64）：换成 BepInEx 5 后重开终端"; return result;
            }
            string core = Path.Combine(game, @"BepInEx\core\BepInEx.dll");
            bool hasBep = File.Exists(core) && File.Exists(Path.Combine(game, "winhttp.dll"));
            string dest = Path.Combine(game, @"BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll");
            bool hasPlugin = File.Exists(dest);
            string oldVersion = hasPlugin ? PluginVersion(dest) : "";
            // 插件：install = 没装；replace = 比包里的旧（或一样新但内容不同）；newer = 比包里的新，不降级；"" = 就是这一份
            string plugin = !hasPlugin ? "install" : Sha256(dest) == result.Hash ? "" : CompareVersions(oldVersion, result.Version) > 0 ? "newer" : "replace";
            string bepCfg = Path.Combine(game, @"BepInEx\config\BepInEx.cfg");
            bool needHide = !string.Equals(GetIni(bepCfg, "Chainloader", "HideManagerGameObject"), "true", StringComparison.OrdinalIgnoreCase);
            var dir = SnapshotDirState(root, game);
            bool needDir = dir.Code == "claim";

            var notes = new List<string>();
            if (plugin == "newer") notes.Add("游戏里的助手插件（" + oldVersion + "）比终端带的（" + (result.Version == "" ? "旧版" : result.Version) + "）新，不替换");
            if (plugin == "replace" && !replace) notes.Add("游戏里的助手插件比终端带的旧，自动更新不是「自动」档，没替换（到设置页改回「自动」，或运行 install-plugin.cmd）");
            if (dir.Code == "busy") notes.Add("快照目录指向另一个正在运行的终端（" + dir.Other + "），没改：关掉那个终端后，本终端一分钟内自动接管");
            if (hasBep)
            {
                string door = Path.Combine(game, "doorstop_config.ini");
                string enabled = GetIni(door, "UnityDoorstop", "enabled");
                if (enabled != null && enabled.Equals("false", StringComparison.OrdinalIgnoreCase)) notes.Add("doorstop_config.ini 里 enabled=false：BepInEx 被关掉了，改成 true 插件才会加载");
            }
            string note = notes.Count == 0 ? "" : "；" + string.Join("；", notes);

            if (!install && (!hasBep || plugin == "install"))
            {
                result.Code = "missing";
                result.Message = "游戏里没装" + (!hasBep && plugin == "install" ? " BepInEx 和助手插件" : !hasBep ? " BepInEx" : "助手插件") +
                    "（已关闭「自动安装游戏内助手」）：到「设置 → 自动更新」打开，或运行 install-plugin.cmd" + note;
                return result;
            }
            var todo = new List<string>();
            if (install && !hasBep) todo.Add("装 BepInEx 5.4.22");
            if (install && plugin == "install") todo.Add("装助手插件");
            if (replace && plugin == "replace") todo.Add("换新版助手插件");
            if (install && needHide) todo.Add("打开 BepInEx.cfg 的 HideManagerGameObject");
            const string dirTodo = "把快照目录指向本终端";
            if (install && needDir) todo.Add(dirTodo);
            if (todo.Count == 0)
            {
                result.Code = "ok";
                result.Message = "游戏内助手已就绪：BepInEx " + FileVersionOf(core) + "，助手插件 " + (oldVersion == "" ? "（没写版本的老插件）" : oldVersion) +
                    (plugin == "" ? "（和终端带的同一份）" : "") + note;
                return result;
            }
            if (GameRunning())
            {
                // 插件已经在游戏里：快照目录现在就改（只是一行设置），插件只在游戏启动时读一次，重启游戏后才写到本终端；
                // 还没装插件就和其余几项一起等游戏关掉（游戏开着时不往没装 MOD 的游戏目录里写东西）
                string restart = "";
                if (install && needDir && hasBep && hasPlugin)
                {
                    WriteSnapshotDir(root, game);
                    result.DirChanged = result.RestartGame = true;
                    restart = "快照目录已" + DirFrom(dir) + "，重启游戏后生效";
                    todo.Remove(dirTodo);
                }
                if (todo.Count > 0) { result.Code = "running"; result.Message = "游戏开着，关掉游戏后自动" + string.Join("、", todo) + (restart == "" ? "" : "；" + restart) + note; return result; }
                result.Code = "installed";
                result.Title = "快照目录已改到本终端，重启游戏后生效";
                result.Message = restart + note;
                return result;
            }

            var done = new List<string>();
            if (install && !hasBep)
            {
                InstallBepInEx(root, game);
                result.BepInstalled = true;
                done.Add("装好 BepInEx " + FileVersionOf(core));
            }
            if (install && needHide)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(bepCfg));
                SetIni(bepCfg, "Chainloader", "HideManagerGameObject", "true");
                done.Add("打开 HideManagerGameObject");
            }
            if ((install && plugin == "install") || (replace && plugin == "replace"))
            {
                string backup = CopyPlugin(root, dll, dest, result.Hash);
                if (plugin == "install") { result.PluginInstalled = true; done.Add("装好助手插件 " + (result.Version == "" ? "" : result.Version + " ") + result.Hash.Substring(0, 8)); }
                else
                {
                    result.PluginReplaced = true;
                    done.Add("把新版助手插件换进游戏（" + (oldVersion == "" ? "旧版" : oldVersion) + " → " + (result.Version == "" ? "" : result.Version + " ") + result.Hash.Substring(0, 8) +
                        "，旧插件备份在 captures\\backup\\" + Path.GetFileName(backup) + "）");
                }
            }
            if (install && needDir)
            {
                WriteSnapshotDir(root, game);
                result.DirChanged = true;
                done.Add("把快照目录" + DirFrom(dir));
            }
            result.Code = "installed";
            result.Title = result.BepInstalled ? (result.PluginInstalled ? "已自动安装 BepInEx 和助手插件" : "已自动安装 BepInEx")
                : result.PluginInstalled ? "已自动安装助手插件" : result.PluginReplaced ? "已换上新版助手插件"
                : result.DirChanged && !needHide ? "快照目录已改到本终端" : "已补好游戏内助手的设置";
            result.Message = (done.Count == 1 && result.PluginReplaced ? "已" + done[0] : "已自动" + string.Join("、", done)) +
                (result.BepInstalled ? "（首次启动游戏加载 BepInEx 会慢一些）" : "") + note;
            return result;
        }
        catch (Exception error)
        {
            result.Code = "error";
            result.Message = "安装游戏内助手失败：" + error.Message;
            return result;
        }
    }

    // 存进 update-state.json 的 plugin（设置页「游戏内助手」一行、状态栏用）
    public static Dictionary<string, object> PluginRecord(PluginResult result, string version)
    {
        bool ok = result.Code == "installed" || result.Code == "ok";
        return Obj("at", DateTime.Now.ToString("o"), "version", version, "code", result.Code, "ok", ok, "message", result.Message, "hash", result.Hash,
            "title", result.Title, "bep", result.BepInstalled, "fresh", result.PluginInstalled, "replaced", result.PluginReplaced, "gameDir", result.GameDir,
            "dir", result.DirChanged, "restart", result.RestartGame);
    }

    // 自动更新装完后由更新助手调：开关照设置页，换旧插件总是做（这时就是在装新版本）
    public static PluginResult InstallPlugin(string root, string dll)
    {
        return EnsureAssistant(root, dll, AutoInstall(root), true);
    }

    // 解压包里自带的 BepInEx 到游戏目录：先核对大小和 SHA-256；已有的 doorstop_config.ini 不覆盖（玩家可能改过）；winhttp.dll 最后写
    static void InstallBepInEx(string root, string game)
    {
        string zip = Path.Combine(root, BepInExRel);
        if (!File.Exists(zip)) throw new Exception("终端文件夹里没有 " + BepInExRel + "（发布包不完整）：重新下载发布包，或运行 install-plugin.cmd -InstallBepInEx");
        if (new FileInfo(zip).Length != BepInExSize || Sha256(zip) != BepInExSha) throw new Exception("终端带的 BepInEx 包校验不通过（文件损坏）：重新下载发布包");
        string full = Path.GetFullPath(game).TrimEnd('\\') + "\\";
        using (var file = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
        {
            var entries = archive.Entries.Where(e => e.Name != "" && !e.FullName.Equals("changelog.txt", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName.Equals("winhttp.dll", StringComparison.OrdinalIgnoreCase) ? 1 : 0).ToList();
            foreach (var entry in entries)
            {
                string target = Path.GetFullPath(Path.Combine(game, entry.FullName.Replace('/', '\\')));
                if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new Exception("BepInEx 包里有越界路径：" + entry.FullName);
                if (entry.FullName.Equals("doorstop_config.ini", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
                using (var input = entry.Open())
                using (var output = new FileStream(target, FileMode.Create, FileAccess.Write)) input.CopyTo(output);
            }
        }
        if (!File.Exists(Path.Combine(game, @"BepInEx\core\BepInEx.dll")) || !File.Exists(Path.Combine(game, "winhttp.dll"))) throw new Exception("解压 BepInEx 后仍缺 BepInEx\\core\\BepInEx.dll 或 winhttp.dll");
    }

    // 复制插件：先备份游戏里原来的那份；用读写字节复制（不带「来自互联网」标记），写临时文件再换上；核对哈希，不对就换回去
    static string CopyPlugin(string root, string dll, string dest, string hash)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        string backup = "";
        if (File.Exists(dest))
        {
            string backupDir = Path.Combine(root, "captures", "backup");
            Directory.CreateDirectory(backupDir);
            backup = Path.Combine(backupDir, "AccountSnapshot." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".dll");
            File.Copy(dest, backup, true);
        }
        byte[] bytes = File.ReadAllBytes(dll);
        string temp = dest + ".glupy-new";
        Exception last = null;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(dest)) { File.SetAttributes(dest, FileAttributes.Normal); File.Delete(dest); }
                File.Move(temp, dest);
                last = null;
                break;
            }
            catch (Exception error) { last = error; Thread.Sleep(500); }
        }
        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        if (last != null) throw last;
        if (Sha256(dest) != hash)
        {
            if (backup != "") { try { File.Copy(backup, dest, true); } catch { } }
            throw new Exception("复制后哈希对不上" + (backup != "" ? "，已换回原来的插件" : ""));
        }
        string build = Path.Combine(root, "captures", "build");
        Directory.CreateDirectory(build);
        File.WriteAllText(Path.Combine(build, "installed-plugin.json"), "{ \"hash\": \"" + hash + "\", \"at\": \"" + DateTime.Now.ToString("o") + "\" }", new UTF8Encoding(false));
        try { File.AppendAllText(Path.Combine(build, "install-plugin.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  终端自动" + (backup == "" ? "装上" : "换上") + "助手插件 " + hash.Substring(0, 16) + "…" + (backup != "" ? "（原来的备份在 " + backup + "）" : "") + Environment.NewLine, new UTF8Encoding(false)); } catch { }
        return backup;
    }

    static string FileVersionOf(string file)
    {
        try { string version = FileVersionInfo.GetVersionInfo(file).FileVersion; return string.IsNullOrEmpty(version) ? "" : version; } catch { return ""; }
    }

    static bool SamePath(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try { return Path.GetFullPath(a.Trim().Trim('"')).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // 快照目录是不是另一个还在的终端的 captures\account：是就返回那个终端的文件夹（不抢它的快照）
    static string OtherTerminal(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir)) return "";
            var info = new DirectoryInfo(dir.Trim().Trim('"'));
            if (!info.Name.Equals("account", StringComparison.OrdinalIgnoreCase) || info.Parent == null || !info.Parent.Name.Equals("captures", StringComparison.OrdinalIgnoreCase) || info.Parent.Parent == null) return "";
            string other = info.Parent.Parent.FullName;
            return File.Exists(Path.Combine(other, ExeName)) ? other : "";
        }
        catch { return ""; }
    }

    // ini / cfg：只读或只改一个键（和 install-plugin.ps1 的 Get-IniValue / Set-IniValue 一样）：有就改值，没有就加在该段开头，段也没有就追加到末尾
    public static string GetIni(string path, string section, string key)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string current = "";
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                Match header = Regex.Match(line, @"^\[(.+)\]$");
                if (header.Success) { current = header.Groups[1].Value; continue; }
                if (current != section) continue;
                Match value = Regex.Match(line, "^" + Regex.Escape(key) + @"\s*=\s*(.*)$");
                if (value.Success) return value.Groups[1].Value.Trim();
            }
        }
        catch { }
        return null;
    }

    public static void SetIni(string path, string section, string key, string value)
    {
        string want = key + " = " + value;
        var utf8 = new UTF8Encoding(false);
        if (!File.Exists(path)) { File.WriteAllText(path, "[" + section + "]\r\n" + want + "\r\n", utf8); return; }
        var lines = File.ReadAllLines(path).ToList();
        string current = "";
        int headerAt = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            Match header = Regex.Match(line, @"^\[(.+)\]$");
            if (header.Success)
            {
                current = header.Groups[1].Value;
                if (current == section && headerAt < 0) headerAt = i;
                continue;
            }
            if (current == section && Regex.IsMatch(line, "^" + Regex.Escape(key) + @"\s*="))
            {
                if (line == want) return;
                lines[i] = want;
                File.WriteAllLines(path, lines, utf8);
                return;
            }
        }
        if (headerAt >= 0) lines.Insert(headerAt + 1, want);
        else
        {
            if (lines.Count > 0 && lines[lines.Count - 1].Trim() != "") lines.Add("");
            lines.Add("[" + section + "]");
            lines.Add(want);
        }
        File.WriteAllLines(path, lines, utf8);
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
                    state["plugin"] = UpdateCore.PluginRecord(result, to);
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
    DateTime assistantInstalledAt = DateTime.MinValue;   // 这次运行里自动装 / 换过游戏内助手的时间（状态栏显示「已自动安装…」）
    DateTime dirCheckAt = DateTime.MinValue;             // 下次核对快照目录归属（SnapshotDirTick，每分钟）
    DateTime dirRestartAt = DateTime.MinValue;           // 游戏开着时把快照目录改到本终端的时间：那一局游戏结束前状态栏提示重启游戏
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
            SnapshotDirTick(now);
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

    // 启动后核对一次游戏内助手（EnsureAssistant）：缺 BepInEx / 插件就装（设置页「自动安装游戏内助手」，默认开），
    // 游戏里的插件比包里的旧就换（只在自动更新 = auto 时），补齐两项设置。开发目录（有 .git）不做。
    // 游戏开着就记成待处理，交给 PluginPendingTick；找不到游戏目录时每分钟再看一次（游戏一启动就能从进程找到）。
    void PluginStartupTick(DateTime now, string mode)
    {
        if (pluginChecked || now < pluginCheckAt) return;
        if (pluginCheckAt == DateTime.MinValue) { pluginCheckAt = now.AddSeconds(5); return; }
        pluginChecked = true;
        if (DevCheckout) return;
        lock (updateLock) if (UpdateCore.Map(UpdState(), "pluginPending") != null) return;
        var result = UpdateCore.EnsureAssistant(Root, Path.Combine(Root, UpdateCore.PluginRel), UpdateCore.AutoInstall(Root), mode == "auto");
        string last;
        lock (updateLock) last = UpdateCore.Str(UpdateCore.Map(UpdState(), "plugin"), "message");
        if (result.Code == "noGame")
        {
            pluginChecked = false;
            pluginCheckAt = now.AddMinutes(1);
            if (last != result.Message) { UpdSet(state => state["plugin"] = UpdateCore.PluginRecord(result, Program.AppVersion)); UpdateLog("⚠ " + result.Message); }
            return;
        }
        NoteDirChange(result);
        if (result.Code == "running" || result.Code == "error")
        {
            UpdSet(state => state["pluginPending"] = UpdateCore.Obj("version", result.Version == "" ? Program.AppVersion : result.Version, "hash", result.Hash, "at", DateTime.Now.ToString("o"), "message", result.Message, "replace", mode == "auto"));
            UpdateLog((result.Code == "error" ? "⚠ " : "游戏内助手要补装 / 更新：") + result.Message);
            return;
        }
        RecordAssistant(result, result.Version == "" ? Program.AppVersion : result.Version);
        if (result.Code == "ok") { if (last != result.Message) UpdateCore.Log(Root, result.Message); }
        else UpdateLog((result.Code == "installed" ? "" : "⚠ ") + result.Message);
    }

    void RecordAssistant(PluginResult result, string version)
    {
        if (result.Code == "installed") assistantInstalledAt = DateTime.Now;
        UpdSet(state =>
        {
            state.Remove("pluginPending");
            state["plugin"] = UpdateCore.PluginRecord(result, version);
        });
    }

    // 待处理（游戏开着时要装 / 换的）：游戏一关就做（每 10 秒看一次；复制失败 1 分钟后再试）
    void PluginPendingTick(DateTime now)
    {
        if (now < pluginNextTry) return;
        pluginNextTry = now.AddSeconds(10);
        Dictionary<string, object> pending;
        lock (updateLock) pending = UpdateCore.Map(UpdState(), "pluginPending");
        if (pending == null || UpdateCore.GameRunning()) return;
        var result = UpdateCore.EnsureAssistant(Root, Path.Combine(Root, UpdateCore.PluginRel), UpdateCore.AutoInstall(Root),
            !pending.ContainsKey("replace") || UpdateCore.Bool(pending, "replace"));   // 更新助手记的待替换没有 replace 键：一定换
        NoteDirChange(result);
        if (result.Code == "running") return;
        if (result.Code == "error")
        {
            pluginNextTry = now.AddMinutes(1);
            string old = UpdateCore.Str(pending, "message");
            UpdSet(state => { var p = UpdateCore.Map(state, "pluginPending"); if (p != null) p["message"] = result.Message; });
            if (old != result.Message) UpdateLog("⚠ " + result.Message + "（1 分钟后再试）");
            return;
        }
        RecordAssistant(result, UpdateCore.Str(pending, "version"));
        UpdateLog((result.Code == "installed" || result.Code == "ok" ? "" : "⚠ ") + result.Message);
    }

    void NoteDirChange(PluginResult result)
    {
        if (result.RestartGame) dirRestartAt = DateTime.Now;
    }

    // 快照目录归正在运行的终端：启动约 8 秒后、之后每分钟看一次 local.browndust.snapshot.cfg 的 Directory，
    // 不是本终端、而且原来那个终端没在运行（或已经删掉、或不是终端）就改成本终端（UpdateCore.SnapshotDirState）。
    // 0.1.1 第一版「指向另一个还在的终端就不改」会让玩家正在用的终端连不上助手（旧文件夹没删、新版解压到别处时）。
    // 开发目录（有 .git）也做这一项（只改目录，不装插件）；发布版遵守「自动安装游戏内助手」开关、等启动核对做完。
    // 游戏开着时改的，插件要重启游戏才读到：记 dirRestartAt，状态栏提示。
    void SnapshotDirTick(DateTime now)
    {
        if (now < dirCheckAt) return;
        if (dirCheckAt == DateTime.MinValue) { dirCheckAt = now.AddSeconds(8); return; }
        dirCheckAt = now.AddMinutes(1);
        if (!DevCheckout && (!pluginChecked || !UpdateCore.AutoInstall(Root))) return;
        lock (updateLock) if (UpdateCore.Map(UpdState(), "pluginPending") != null) return;   // 待处理那一轮会一起改
        string game = UpdateCore.FindGameDir(Root);
        if (game == "" || !File.Exists(Path.Combine(game, UpdateCore.PluginDestRel))) return;   // 没装插件：启动核对去装
        var dir = UpdateCore.SnapshotDirState(Root, game);
        if (dir.Code != "claim") return;
        UpdateCore.WriteSnapshotDir(Root, game);
        bool running = UpdateCore.GameRunning();
        var result = new PluginResult();
        result.Code = "installed";
        result.GameDir = game;
        result.DirChanged = true;
        result.RestartGame = running;
        result.Title = running ? "快照目录已改到本终端，重启游戏后生效" : "快照目录已改到本终端";
        result.Message = "快照目录已" + UpdateCore.DirFrom(dir) + (running ? "，重启游戏后生效" : "");
        NoteDirChange(result);
        if (DevCheckout) { UpdateLog(result.Message); return; }
        RecordAssistant(result, Program.AppVersion);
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
                "done", updateDone, "total", updateTotal, "pluginPending", pending == null ? null : UpdateCore.Str(pending, "message"),
                "autoInstall", UpdateCore.AutoInstall(Root),
                // 游戏开着时把快照目录改到了本终端、这一局游戏还没重开：插件还在往原来的目录写
                "dirRestart", dirRestartAt != DateTime.MinValue && UpdateCore.GameStartedBefore(dirRestartAt) ? "快照目录已改到本终端，这一局游戏还在往原来的目录写：重启游戏后终端才能收到快照和助手状态" : null);
            // 游戏内助手的最近一次核对结果（状态栏：这次运行里装好了、缺了没装、装失败）
            var plugin = UpdateCore.Map(state, "plugin");
            if (plugin != null && !DevCheckout)
                result["assistant"] = UpdateCore.Obj("code", UpdateCore.Str(plugin, "code"), "title", UpdateCore.Str(plugin, "title"), "message", UpdateCore.Str(plugin, "message"),
                    "at", UpdateCore.Str(plugin, "at"), "fresh", assistantInstalledAt != DateTime.MinValue && UpdateCore.Str(plugin, "code") == "installed");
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
        object autoInstall;
        if (body != null && body.TryGetValue("autoInstall", out autoInstall))
        {
            if (!(autoInstall is bool)) { SendJson(stream, 400, Obj("ok", false, "error", "autoInstall 必须是 true / false")); return; }
            lock (fileLock)
            {
                var prefs = ReadJson(AppPrefsFile()) ?? new Dictionary<string, object>();
                prefs["assistantAutoInstall"] = (bool)autoInstall;
                Directory.CreateDirectory(Path.GetDirectoryName(AppPrefsFile()));
                WriteAtomic(AppPrefsFile(), Json.Serialize(prefs));
            }
            UpdateLog((bool)autoInstall ? "自动安装游戏内助手：已打开（缺 BepInEx / 插件时自动装）" : "自动安装游戏内助手：已关闭（缺了也不装，只提示）");
            // 马上重新核对一次（开了就补装，关了就刷新提示）
            if (!pluginChecked || pluginCheckAt != DateTime.MinValue) { pluginChecked = false; pluginCheckAt = DateTime.Now.AddSeconds(1); }
            SendJson(stream, 200, Obj("ok", true));
            return;
        }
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
