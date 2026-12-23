// 格鲁菲终端（原「BD2 规划器」）：BD2 全自动助手的单窗口桌面程序（tools/build-app.ps1 用 Windows 自带的 .NET Framework 4 编译，不需要 node / Edge 窗口）。
// 1. 内置本地服务 127.0.0.1:4173，不可用时自动换端口（LocalServer.cs）；F10 游戏助手读 captures/account 下的计划文件，不依赖端口。
// 2. 窗口内嵌 WebView2（官方 DLL 在 tools/app/runtime，系统自带 WebView2 运行时），界面是 ui/index.html。
// 3. 关窗缩到托盘继续服务；托盘右键「退出」才真正退出。再次双击程序会唤起已有窗口。
// 4. 自动更新（Updater.cs）：参数 --apply-update <任务文件> = 当「更新助手」覆盖文件；--tray = 打开后直接缩在托盘（自动更新重开时用）。
// 注意：只能用 C# 5 语法（不能用 ?.、$""、out var、表达式体成员）。
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("格鲁菲终端")]
[assembly: AssemblyProduct("格鲁菲终端")]
[assembly: AssemblyCopyright("Copyright © 2026 YuuseiP")]
[assembly: AssemblyVersion("0.3.0.0")]
[assembly: AssemblyFileVersion("0.3.0.0")]
[assembly: AssemblyInformationalVersion("0.3.0")]

public static class Program
{
    // 0.0.1 = 首个公开版（内部开发版号到 0.6.2 为止，之后按公开版号继续）
    public const string AppVersion = "0.3.0"; // 版本号只改这里（同时改上面的 AssemblyVersion）
    public static string Root, Runtime;

    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    // 声明按显示器 DPI 渲染：不声明的话系统会把 100% 画好的窗口整体拉伸到 150% 等缩放，文字发糊
    static void EnableHighDpi()
    {
        try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { } // PER_MONITOR_AWARE_V2（Win10 1703+）
        try { SetProcessDPIAware(); } catch { }
    }

    public static bool LaunchGameOnStart; // 参数 --launch-game：打开终端的同时打开 BD2 启动器（桌面快捷方式用）
    public static bool StartInTray;       // 参数 --tray：打开后不显示窗口、直接缩在托盘（托盘里自动更新后重开时用）

    [STAThread]
    public static void Main(string[] argv)
    {
        // 更新助手：旧终端退出后覆盖文件、换插件、按需重开终端，不开窗口、不占单实例锁（Updater.cs）
        if (argv.Length >= 2 && argv[0] == "--apply-update") { Environment.ExitCode = ApplyUpdate(argv[1]); return; }
        foreach (var arg in argv)
        {
            if (arg == "--launch-game" || arg == "/game") LaunchGameOnStart = true;
            if (arg == "--tray") StartInTray = true;
        }
        EnableHighDpi();
        Root = FindRoot();
        Runtime = Path.Combine(Root, "tools", "app", "runtime");
        // WebView2 托管 DLL 不放在 exe 旁边：在这里按名字从 runtime 目录加载（必须在任何用到 WebView2 类型的方法 JIT 之前注册）
        AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
        {
            string name = new AssemblyName(args.Name).Name;
            string file = Path.Combine(Runtime, name + ".dll");
            if (!File.Exists(file)) return null;
            // 从网上下载的 zip 解压出来的 DLL 带「来自互联网」标记（Zone.Identifier），LoadFrom 会以 0x80131515 拒绝加载：先解除标记（同 Unblock-File）
            Unblock(file);
            return Assembly.LoadFrom(file);
        };
        Unblock(Path.Combine(Runtime, "WebView2Loader.dll"));
        bool created;
        using (var mutex = new Mutex(true, "Local\\BD2GearApp", out created))
        {
            if (!created)
            {
                try
                {
                    // 已有实例可能换过端口：按它写下的 port.txt 找
                    int port = LocalServer.SavedPort();
                    string bases = "http://127.0.0.1:" + (port > 0 ? port : LocalServer.PreferredPort);
                    using (var web = new WebClient())
                    {
                        web.DownloadString(bases + "/api/show");
                        if (LaunchGameOnStart) web.UploadString(bases + "/api/launch-game", "");
                    }
                }
                catch { MessageBox.Show("格鲁菲终端已经在运行（在托盘里）。", "格鲁菲终端"); }
                return;
            }
            // 上次已经下载好新版本（自动更新）：先交给更新助手装好再打开，本次到此为止（助手装完会重新打开终端）
            if (UpdateCore.StartupApply(Root, StartInTray, LaunchGameOnStart)) return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Run();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run() { Application.Run(new AppForm()); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ApplyUpdate(string job) { return UpdateApply.Run(job); }

    // 程序放在项目根目录；若放在 tools/app 下也能找到根目录
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool DeleteFile(string name);

    // 删掉文件的 Zone.Identifier 备用数据流；没有这个流或删不掉时什么也不做
    static void Unblock(string file)
    {
        try { DeleteFile(file + ":Zone.Identifier"); } catch { }
    }

    static string FindRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ui", "index.html"))) dir = dir.Parent;
        return dir != null ? dir.FullName : AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    }
}

public sealed class AppForm : Form
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern uint GetDpiForSystem();
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    const int WM_DPICHANGED = 0x02E0;
    static readonly Size BaseMinimum = new Size(960, 620), BaseDefault = new Size(1480, 940);

    static float SystemScale()
    {
        try { return GetDpiForSystem() / 96f; } catch { return 1f; }
    }

    static Size Scaled(Size size, float scale) { return new Size((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale)); }

    readonly LocalServer server;
    readonly WebView2 view;
    readonly NotifyIcon tray;
    readonly Label message;
    readonly string dataDir, windowFile;
    bool quitting, trayHintShown, serverOk, startHidden = Program.StartInTray;

    public AppForm()
    {
        server = new LocalServer(Program.Root);
        dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BD2Gear");
        windowFile = Path.Combine(dataDir, "window-dpi.txt"); // 物理像素；旧 window.txt 是 100% 逻辑像素，不再读

        Text = "格鲁菲终端";
        Icon = LoadAppIcon();
        MinimumSize = Scaled(BaseMinimum, SystemScale());
        StartPosition = FormStartPosition.Manual;
        LoadBounds();
        ApplyTheme();

        message = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Microsoft YaHei UI", 11f), Text = "正在启动…" };
        view = new WebView2 { Dock = DockStyle.Fill, Visible = false };
        try { view.DefaultBackgroundColor = BackColor; } catch { }
        Controls.Add(view);
        Controls.Add(message);

        var menu = new ContextMenuStrip();
        menu.Items.Add("打开格鲁菲终端", null, (s, e) => ShowWindow());
        menu.Items.Add("启动游戏", null, (s, e) => { string error = server.LaunchGame(); if (error != "") tray.ShowBalloonTip(3000, "格鲁菲终端", error, ToolTipIcon.Info); });
        menu.Items.Add("打开数据目录", null, (s, e) => Shell(server.AccountDir));
        // 页面打不开（WebView2 坏了、脚本报错）时也能交日志：直接打包，选中 zip（Feedback.cs）
        menu.Items.Add("打包问题反馈（日志）", null, (s, e) => PackFeedback());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出（停止 F10 助手服务）", null, (s, e) => Quit());
        tray = new NotifyIcon { Icon = new Icon(Icon, SystemInformation.SmallIconSize), Text = "格鲁菲终端 " + Program.AppVersion + " · 本地服务运行中", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        server.ShowRequested += () => { try { BeginInvoke((Action)ShowWindow); } catch { } };
        // 自动更新：缩在托盘时由本地服务发起（重开后仍在托盘），或页面上点「立即重启并更新」（重开后显示窗口）
        server.UpdateRestartRequested += toTray => { try { BeginInvoke((Action)(() => RestartForUpdate(toTray))); } catch { } };
        VisibleChanged += (s, e) => { server.WindowHidden = !Visible; };
        if (startHidden) { Opacity = 0; trayHintShown = true; }   // --tray：先透明显示一下（WebView2 要窗口句柄），Shown 里马上缩回托盘
        server.FocusGameRequested += () => { try { BeginInvoke((Action)FocusGame); } catch { } };
        // 快照一更新就叫页面马上处理（重新分析、把分解清单同步给助手）。终端窗口最小化时页面的定时器会被降速，
        // 12-22 因此晚了 3 分钟才同步，「每日分解」等满 90 秒没等到；脚本由这里直接执行，不受降速影响
        server.SnapshotUpdated += () => { try { BeginInvoke((Action)NudgePage); } catch { } };
        // 一键日常结束 / 卡住 / 意外中断：托盘气泡（LocalServer.DailyBalloons）
        server.BalloonRequested += (title, body, warn) => { try { BeginInvoke((Action)(() => tray.ShowBalloonTip(8000, title, body, warn ? ToolTipIcon.Warning : ToolTipIcon.Info))); } catch { } };
        // 切到终端就请游戏里的采集器刷新快照（游戏不在前台时才采，卡的那一下落在看终端的时候；LocalServer.RequestRefresh）
        Activated += (s, e) => { if (serverOk) server.RequestRefresh(); };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreferenceChanged;

        Shown += (s, e) =>
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288 | SecurityProtocolType.Tls;
            if (startHidden) { Hide(); Opacity = 1; }
            serverOk = server.Start();
            if (!serverOk) { message.Text = "本地服务启动失败\n\n" + server.StartError; if (startHidden) ShowWindow(); return; }
            if (Program.LaunchGameOnStart || server.AutoLaunchGame()) server.LaunchGame(); // 设置页开关，默认关
            InitView();
            string updated = server.AnnounceUpdate();   // 刚自动更新过：托盘气泡说一声
            if (updated != "") tray.ShowBalloonTip(6000, "格鲁菲终端", updated, ToolTipIcon.Info);
        };
        FormClosing += (s, e) =>
        {
            if (!quitting && e.CloseReason == CloseReason.UserClosing && serverOk)
            {
                e.Cancel = true;
                SaveBounds();
                Hide();
                if (!trayHintShown)
                {
                    trayHintShown = true;
                    tray.ShowBalloonTip(4000, "格鲁菲终端还在运行", "已缩到托盘，F10 游戏助手照常取计划。右键托盘图标选「退出」才会停止。", ToolTipIcon.Info);
                }
                return;
            }
            SaveBounds();
        };
        FormClosed += (s, e) =>
        {
            // 托盘「退出」时有下载好的新版本（自动更新）：交给更新助手，终端退出后覆盖文件、换插件，不重新打开
            if (quitting && e.CloseReason != CloseReason.WindowsShutDown && server.ApplyOnExitWanted()) server.StartUpdateHelper(false, false, false);
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            tray.Visible = false;
            tray.Dispose();
        };
    }

    async void NudgePage()
    {
        try { if (view.CoreWebView2 != null) await view.CoreWebView2.ExecuteScriptAsync("window.BD2Nudge && window.BD2Nudge()"); }
        catch { }   // 页面还没开好或正在重载：它自己的定时器稍后会处理
    }

    async void InitView()
    {
        try
        {
            CoreWebView2Environment.SetLoaderDllFolderPath(Program.Runtime);
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(dataDir, "WebView2"), null);
            await view.EnsureCoreWebView2Async(env);
            var core = view.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.DocumentTitleChanged += (s, e) => { Text = string.IsNullOrEmpty(core.DocumentTitle) ? "格鲁菲终端" : core.DocumentTitle; };
            // 页面里的外链（GameKee 原文等）交给系统默认浏览器
            core.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };
            core.NavigationStarting += (s, e) =>
            {
                Uri uri;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https") && !uri.IsLoopback) { e.Cancel = true; OpenExternal(e.Uri); }
            };
            view.Source = new Uri("http://127.0.0.1:" + LocalServer.Port + "/");
            view.Visible = true;
            message.Visible = false;
        }
        catch (Exception error)
        {
            message.Text = "内嵌浏览器（WebView2）启动失败：" + error.Message + "\n\n仍可在浏览器打开 http://127.0.0.1:" + LocalServer.Port + "/";
        }
    }

    // 托盘「打包问题反馈」：后台打包（要读几 MB 日志），完了在资源管理器里选中 zip
    void PackFeedback()
    {
        if (!serverOk) { tray.ShowBalloonTip(4000, "格鲁菲终端", "本地服务没启动，打不了包", ToolTipIcon.Warning); return; }
        ThreadPool.QueueUserWorkItem(state =>
        {
            var desc = new System.Collections.Generic.Dictionary<string, object>();
            desc["desc"] = "（从托盘菜单直接打包，没有填写说明）";
            var result = server.FeedbackPack(desc);
            try
            {
                BeginInvoke((Action)(() =>
                {
                    object ok;
                    if (result.TryGetValue("ok", out ok) && ok is bool && (bool)ok)
                    {
                        server.RevealFeedback(Convert.ToString(result["name"]));
                        tray.ShowBalloonTip(6000, "已打包问题反馈", result["name"] + "\n已在资源管理器里选中。在终端「问题反馈」页能一键打开预填好的 GitHub 反馈页", ToolTipIcon.Info);
                    }
                    else tray.ShowBalloonTip(5000, "格鲁菲终端", Convert.ToString(result["error"]), ToolTipIcon.Warning);
                }));
            }
            catch { }
        });
    }

    static void OpenExternal(string url)
    {
        Uri uri;
        if (Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https" || uri.Scheme == "mailto")) Shell(uri.AbsoluteUri);   // mailto：问题反馈页「用邮件发送」
    }

    // 把游戏窗口切到前台（点击来自终端，本进程有前台权限；游戏进程自己抢前台通常会被 Windows 拦）
    [DllImport("user32.dll", EntryPoint = "ShowWindow")] static extern bool NativeShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    void FocusGame()
    {
        try
        {
            foreach (var game in System.Diagnostics.Process.GetProcessesByName("BrownDust II"))
            {
                IntPtr hwnd = game.MainWindowHandle;
                if (hwnd == IntPtr.Zero) continue;
                NativeShowWindow(hwnd, 9); // SW_RESTORE：最小化时还原
                SetForegroundWindow(hwnd);
                break;
            }
        }
        catch { }
    }

    void ShowWindow()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    void Quit()
    {
        quitting = true;
        Close();
    }

    // 装更新：启动更新助手（它等本进程退出后覆盖文件、换插件，再重新打开终端），然后退出
    void RestartForUpdate(bool toTray)
    {
        string error = server.StartUpdateHelper(true, toTray, false);
        if (error != "") { tray.ShowBalloonTip(5000, "格鲁菲终端", error, ToolTipIcon.Warning); return; }
        SaveBounds();
        quitting = true;
        Close();
    }

    // ---- 跟随系统浅色 / 深色：标题栏和启动底色 ----
    static bool SystemDark()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object value = key == null ? null : key.GetValue("AppsUseLightTheme");
                return value is int && (int)value == 0;
            }
        }
        catch { return false; }
    }

    void ApplyTheme()
    {
        bool dark = SystemDark();
        BackColor = dark ? Color.FromArgb(20, 22, 27) : Color.FromArgb(246, 245, 241);
        ForeColor = dark ? Color.FromArgb(225, 228, 233) : Color.FromArgb(40, 40, 46);
        if (IsHandleCreated) SetTitleBar(dark);
    }

    void SetTitleBar(bool dark)
    {
        try { int on = dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
    }

    // 拖到缩放比例不同的另一块屏幕：按系统建议的矩形换算窗口大小
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED)
        {
            int dpi = (int)((long)m.WParam & 0xFFFF);
            var rect = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            MinimumSize = Scaled(BaseMinimum, dpi / 96f);
            Bounds = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetTitleBar(SystemDark());
    }

    void OnPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) { try { BeginInvoke((Action)ApplyTheme); } catch { } }
    }

    // ---- 窗口位置记忆 ----
    void LoadBounds()
    {
        var bounds = new Rectangle(Point.Empty, Scaled(BaseDefault, SystemScale()));
        bool maximized = false;
        try
        {
            var parts = File.ReadAllText(windowFile).Split(',');
            bounds = new Rectangle(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3]));
            maximized = parts.Length > 4 && parts[4] == "max";
        }
        catch
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            bounds.Width = Math.Min(bounds.Width, area.Width - 40);
            bounds.Height = Math.Min(bounds.Height, area.Height - 40);
            bounds.X = area.X + (area.Width - bounds.Width) / 2;
            bounds.Y = area.Y + (area.Height - bounds.Height) / 2;
        }
        bool visible = false;
        foreach (var screen in Screen.AllScreens) if (screen.WorkingArea.IntersectsWith(bounds)) visible = true;
        if (!visible) bounds.Location = Screen.PrimaryScreen.WorkingArea.Location;
        Bounds = bounds;
        if (maximized) WindowState = FormWindowState.Maximized;
    }

    void SaveBounds()
    {
        try
        {
            var bounds = WindowState == FormWindowState.Normal ? Bounds : base.RestoreBounds;
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(windowFile, bounds.X + "," + bounds.Y + "," + bounds.Width + "," + bounds.Height + (WindowState == FormWindowState.Maximized ? ",max" : ""));
        }
        catch { }
    }

    // ---- 托盘 / 窗口图标：和游戏本体同一张（tools/app/app.ico，从 BrownDust II.exe 提取）----
    // 编译时既作 exe 图标（资源管理器 / 任务栏 / 快捷方式），又嵌成托管资源 BD2App.ico 供这里按系统尺寸取帧。
    // app.ico 只有 256px 一帧是 PNG，其余 16～96px 是 BMP：.NET Framework 的 Icon 解不了 PNG 帧，而 256 帧宽度记作 0，选帧时永远轮不到它。
    public static byte[] AppIconBytes()
    {
        try
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BD2App.ico"))
            {
                if (stream == null) return null;
                var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
        }
        catch { return null; }
    }

    static Icon LoadAppIcon()
    {
        var bytes = AppIconBytes();
        if (bytes != null) try { return new Icon(new MemoryStream(bytes)); } catch { }
        return MakeIcon();
    }

    // 资源缺失时的后备：运行时画一个「棕」字图标
    static Icon MakeIcon()
    {
        using (var bitmap = new Bitmap(64, 64)) // 按 32 坐标画、放大 2 倍，高缩放比例下标题栏 / 托盘图标不糊
        using (var g = Graphics.FromImage(bitmap))
        {
            g.ScaleTransform(2f, 2f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (var path = new GraphicsPath())
            {
                path.AddArc(1, 1, 12, 12, 180, 90); path.AddArc(19, 1, 12, 12, 270, 90);
                path.AddArc(19, 19, 12, 12, 0, 90); path.AddArc(1, 19, 12, 12, 90, 90);
                path.CloseFigure();
                using (var brush = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.FromArgb(196, 120, 52), Color.FromArgb(120, 68, 30), 45f)) g.FillPath(brush, path);
            }
            using (var font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("棕", font, Brushes.White, new RectangleF(0, 1, 32, 32), format);
            return Icon.FromHandle(bitmap.GetHicon());
        }
    }

    static void Shell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }
}
