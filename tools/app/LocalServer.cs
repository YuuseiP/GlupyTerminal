// 格鲁菲终端 · 本地服务 127.0.0.1:4173（不可用时自动换端口，见 PreferredPort；由旧控制台 BD2Console.cs 移植）：静态页面、计划同步 /api/gear-plan、GameKee 转发、
// 攻略缓存、页面设置落盘 app-state.js，以及新增的 /api/app-status（顶部状态栏）、/api/locks（本地装备锁）、/api/show（唤起窗口）。
// 注意：只能用 C# 5 语法（不能用 ?.、$""、out var、表达式体成员）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

public sealed partial class LocalServer   // 问题反馈（/api/feedback、终端日志落盘）在 Feedback.cs
{
    // 首选 4173；被占用或落在 Windows 保留端口段（Hyper-V / WSL 开机时整段保留，netsh int ipv4 show excludedportrange protocol=tcp）
    // 时改用上次成功的端口，再不行让系统分配。实际端口写进 PortFile，重复启动时据此唤起已有窗口。
    public const int PreferredPort = 4173;
    public static int Port = PreferredPort;
    public static readonly string PortFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BD2Gear", "port.txt");
    public readonly string Root;
    readonly string account, guides, stateFile;
    TcpListener listener;
    public string StartError = "";
    public DateTime LastPlanAt = DateTime.MinValue;
    public string LastPlanSummary = "";
    readonly object eventLock = new object();
    readonly Queue<string> events = new Queue<string>();
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
    static readonly object fileLock = new object();

    public event Action ShowRequested;
    public event Action FocusGameRequested;
    public event Action SnapshotUpdated;   // 账号快照更新了、新状态也已经备好：BD2App 立刻通知页面（窗口最小化时页面自己的定时器会被降到一分钟一次甚至更慢）
    public event Action<string, string, bool> BalloonRequested;   // 标题、正文、是否警告（托盘气泡，BD2App 订阅）

    static Action<string> writeLog;   // 写文件重试到底还失败时记日志（终端 terminal.log）
    public LocalServer(string root)
    {
        Root = root;
        writeLog = message => UpdateCore.LogTerminal(root, message);
        account = Path.Combine(root, "captures", "account");
        guides = Path.Combine(root, "captures", "guides");
        stateFile = Path.Combine(root, "captures", "app-state.json");
    }

    public void Post(string message) { lock (eventLock) events.Enqueue(message); }
    public List<string> TakeEvents() { lock (eventLock) { var list = events.ToList(); events.Clear(); return list; } }

    public bool Start()
    {
        try
        {
            AppendTerminalLog("==== 格鲁菲终端 " + Program.AppVersion + " 启动 ====");
            string firstError = "";
            var candidates = new List<int> { PreferredPort };
            int saved = SavedPort();
            if (saved > 0 && saved != PreferredPort) candidates.Add(saved);
            candidates.Add(0); // 0 = 系统分配空闲端口（不会落在保留段里）
            foreach (int candidate in candidates)
            {
                try
                {
                    var next = new TcpListener(IPAddress.Loopback, candidate);
                    next.Start();
                    KeepFromChildren(next.Server);
                    listener = next;
                    break;
                }
                catch (SocketException error) { if (firstError == "") firstError = error.Message; }
            }
            if (listener == null) { StartError = "找不到可用端口：" + firstError; return false; }
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            SavePort();
            var thread = new Thread(AcceptLoop) { IsBackground = true, Name = "http" };
            thread.Start();
            Post("本地服务已启动：http://127.0.0.1:" + Port + (Port != PreferredPort ? "（" + PreferredPort + " 不可用：" + firstError + "）" : ""));
            soul = SoulDecider.TryStart(Root, account, Log);   // 魂之盘自动打的决策（SoulDecide.cs）：终端里没有决策程序时是 null，什么都不做
            watch = new Timer(state => Watch(), null, 0, 2000);
            StartGuideSync(false);
            return true;
        }
        catch (Exception error)
        {
            StartError = error.Message;
            return false;
        }
    }

    public static int SavedPort()
    {
        try
        {
            int port;
            if (File.Exists(PortFile) && int.TryParse(File.ReadAllText(PortFile).Trim(), out port) && port > 0 && port < 65536) return port;
        }
        catch { }
        return 0;
    }

    static void SavePort()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PortFile));
            File.WriteAllText(PortFile, Port.ToString());
        }
        catch { }
    }

    // 不让 node 子进程继承监听端口和连接：否则终端退出（比如自动更新重开）时子进程还没跑完，端口一直被它占着，
    // 重开的终端只能换端口，子进程发来的中转请求也会连得上却没人答，干等几分钟
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);
    static void KeepFromChildren(Socket socket) { try { SetHandleInformation(socket.Handle, 1, 0); } catch { } }

    void AcceptLoop()
    {
        while (true)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); } catch { return; }
            KeepFromChildren(client.Client);
            ThreadPool.QueueUserWorkItem(state => Handle((TcpClient)state), client);
        }
    }

    sealed class Request
    {
        public string Method, Path, Query = "";
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];
        public string Param(string name)
        {
            foreach (var part in Query.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && Uri.UnescapeDataString(part.Substring(0, eq)) == name) return Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
            }
            return "";
        }
        public string Text { get { return Encoding.UTF8.GetString(Body); } }
    }

    static Request Read(Stream stream)
    {
        var head = new MemoryStream();
        int matched = 0;
        while (matched < 4)
        {
            int b = stream.ReadByte();
            if (b < 0) return null;
            head.WriteByte((byte)b);
            matched = (b == (matched % 2 == 0 ? '\r' : '\n')) ? matched + 1 : (b == '\r' ? 1 : 0);
            if (head.Length > 65536) return null;
        }
        var lines = Encoding.UTF8.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var request = new Request { Method = first[0].ToUpperInvariant() };
        string target = first[1];
        int q = target.IndexOf('?');
        request.Path = q >= 0 ? target.Substring(0, q) : target;
        if (q >= 0) request.Query = target.Substring(q + 1);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0) request.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
        }
        string lengthText;
        int length;
        if (request.Headers.TryGetValue("Content-Length", out lengthText) && int.TryParse(lengthText, out length) && length > 0)
        {
            if (length > 50 * 1024 * 1024) return null;
            var body = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = stream.Read(body, read, length - read);
                if (n <= 0) return null;
                read += n;
            }
            request.Body = body;
        }
        return request;
    }

    static void Send(Stream stream, int status, string type, byte[] body, string cache)
    {
        string reason = status == 200 ? "OK" : status == 204 ? "No Content" : status == 400 ? "Bad Request" : status == 403 ? "Forbidden" : status == 404 ? "Not Found" : status == 413 ? "Payload Too Large" : "Error";
        var header = new StringBuilder();
        header.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        if (type != null) header.Append("Content-Type: ").Append(type).Append("\r\n");
        header.Append("Content-Length: ").Append(body == null ? 0 : body.Length).Append("\r\n");
        header.Append("Cache-Control: ").Append(cache ?? "no-store").Append("\r\n");
        header.Append("Access-Control-Allow-Origin: http://127.0.0.1:" + Port + "\r\n");
        header.Append("Access-Control-Allow-Headers: Content-Type\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
        header.Append("Connection: close\r\n\r\n");
        var bytes = Encoding.ASCII.GetBytes(header.ToString());
        stream.Write(bytes, 0, bytes.Length);
        if (body != null && body.Length > 0) stream.Write(body, 0, body.Length);
    }

    static void SendJson(Stream stream, int status, object data)
    {
        Send(stream, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(Json.Serialize(data)), null);
    }

    static void SendRawJson(Stream stream, string json)
    {
        Send(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), null);
    }

    static Dictionary<string, object> Obj(params object[] pairs)
    {
        var map = new Dictionary<string, object>();
        for (int i = 0; i + 1 < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
        return map;
    }

    // 先写临时文件再整体替换：读的一方（F10 插件每 3 秒读计划）不会读到半个文件，也不会碰上「删了还没改名」的空档。
    // 临时文件名带 .srv，避免和插件同时写 gear-locks.json 时撞名。
    static void WriteAtomic(string file, string text)
    {
        string staging = file + ".srv.tmp";
        File.WriteAllText(staging, text, new UTF8Encoding(false));
        UpdateCore.ReplaceFile(staging, file, writeLog);
    }

    // 只服务本机页面：Host 必须是本机端口（防 DNS 重绑定），写操作的 Origin 必须为空（F10 插件 / node）或本机。
    // 0.1.0 起不再放行 Origin: null：任何网页都能用沙箱 iframe 发出 null 来源，借此改计划、启动游戏。
    static bool Allowed(Request request, bool write)
    {
        string host, origin;
        request.Headers.TryGetValue("Host", out host);
        if (host != "127.0.0.1:" + Port && host != "localhost:" + Port) return false;
        if (!write) return true;
        if (!request.Headers.TryGetValue("Origin", out origin)) return true;
        return origin == "http://127.0.0.1:" + Port || origin == "http://localhost:" + Port;
    }

    void Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 30000;
                var stream = client.GetStream();
                var request = Read(stream);
                if (request == null) return;
                bool write = request.Method == "POST";
                if (!Allowed(request, write)) { Send(stream, 403, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Forbidden"), null); return; }
                if (request.Method == "OPTIONS") { Send(stream, 204, null, null, null); return; }
                Route(stream, request);
            }
            catch (Exception error)
            {
                Post("⚠ 服务请求出错：" + error.Message);
            }
        }
    }

    void Route(Stream stream, Request request)
    {
        switch (request.Path)
        {
            case "/favicon.ico": { var icon = AppForm.AppIconBytes(); if (icon != null) Send(stream, 200, "image/x-icon", icon, "public, max-age=86400"); else Send(stream, 204, null, null, null); return; }
            case "/api/ping": SendJson(stream, 200, Obj("ok", true, "port", Port, "version", 3, "app", "bd2app", "appVersion", Program.AppVersion)); return;
            case "/api/app-status": SendJson(stream, 200, AppStatus(request.Param("after"))); return;
            case "/api/show": { var handler = ShowRequested; if (handler != null) handler(); SendJson(stream, 200, Obj("ok", true)); return; }
            case "/api/locks": Locks(stream, request); return;
            case "/api/open": if (request.Method == "POST") { Open(stream, request); return; } break;
            case "/api/status":
                SendJson(stream, 200, Obj("ok", true, "planAt", LastPlanAt == DateTime.MinValue ? null : LastPlanAt.ToString("o")));
                return;
            case "/api/gear-plan": if (request.Method == "POST") { SavePlan(stream, request); return; } break;
            case "/api/tactic-guide": if (request.Method == "POST") { SaveTactic(stream, request); return; } break;
            case "/api/doom-plan": if (request.Method == "POST") { SaveDoomPlan(stream, request); return; } break;
            case "/api/craft-plan": if (request.Method == "POST") { SaveCraftPlan(stream, request); return; } break;
            case "/api/gear-ops": if (request.Method == "POST") { SaveGearOps(stream, request); return; } break;
            case "/api/daily-plan": if (request.Method == "POST") { SaveDaily(stream, request, "daily-plan", "daily-plan.json"); return; } break;
            case "/api/daily-run": if (request.Method == "POST") { SaveDaily(stream, request, "daily-run", "daily-run.json"); return; } break;
            case "/api/soul-run": if (request.Method == "POST") { SaveDaily(stream, request, "soul-run", "soul-run.json"); return; } break;
            case "/api/trade-plan": if (request.Method == "POST") { SaveDaily(stream, request, "trade-plan", "trade-plan.json"); return; } break;
            case "/api/trade-run": if (request.Method == "POST") { SaveDaily(stream, request, "trade-run", "trade-run.json"); return; } break;
            case "/api/snapshot-request": if (request.Method == "POST") { RequestSnapshot(stream); return; } break;
            case "/api/open-item": if (request.Method == "POST") { OpenItem(stream, request); return; } break;
            case "/api/gk": if (request.Method == "POST") { Proxy(stream, request); return; } break;
            case "/api/img": Image(stream, request); return;
            case "/api/guides": SendRawJson(stream, "{\"ok\":true,\"guides\":[" + string.Join(",", GuideFiles().Select(entry => entry.Value).ToArray()) + "]}"); return;
            case "/api/guide-cache": if (request.Method == "POST") { SaveGuide(stream, request); return; } break;
            case "/api/cid-names": CidNames(stream, request); return;
            case "/api/store": if (request.Method == "POST") { SaveStore(stream, request); return; } lock (fileLock) SendJson(stream, 200, LoadStore()); return;
            case "/api/store-rev": StoreRevision(stream); return;
            case "/api/files": FileRevisions(stream); return;   // 页面自动刷新：captures/account 下各文件的修改时间（ui/app.js 每 3 秒查一次）
            case "/api/launch-game":
                if (request.Method == "POST") { string error = LaunchGame(); SendJson(stream, 200, error == "" ? Obj("ok", true) : Obj("ok", false, "error", error)); return; }
                break;
            case "/api/app-prefs": AppPrefs(stream, request); return;
            case "/api/stop-game":
                if (request.Method == "POST") { string error = StopGame(); SendJson(stream, 200, error == "" ? Obj("ok", true) : Obj("ok", false, "error", error)); return; }
                break;
            case "/api/guide-sync":
                if (request.Method == "POST") { string error = StartGuideSync(request.Param("full") == "1"); SendJson(stream, 200, error == "" ? Obj("ok", true) : Obj("ok", false, "error", error)); return; }
                { string file = Path.Combine(guides, "sync-status.json"); SendRawJson(stream, File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : "{}"); }
                return;
            case "/api/art-status": if (request.Method == "POST") { SaveArtMode(stream, request); return; } ArtStatus(stream); return;
            case "/api/art-refresh":
                if (request.Method == "POST") { string error = StartArtRefresh("手动刷新"); SendJson(stream, 200, error == "" ? Obj("ok", true) : Obj("ok", false, "error", error)); return; }
                break;
            case "/api/modcfg": if (request.Method == "POST") { SaveModCfg(stream, request); return; } ModCfg(stream); return;
            case "/api/feedback": Feedback(stream, request); return;
            case "/api/update": UpdateApi(stream, request); return;   // 自动更新（Updater.cs）
            case "/app-state.js": Send(stream, 200, "application/javascript; charset=utf-8", Encoding.UTF8.GetBytes(StoreScript()), null); return;
        }
        if (request.Path.StartsWith("/api/")) { SendJson(stream, 404, Obj("ok", false, "error", "没有这个接口")); return; }
        Static(stream, request);
    }

    // ---- 计划同步 ----
    void SavePlan(Stream stream, Request request)
    {
        if (request.Body.Length > 2000000) { SendJson(stream, 413, Obj("ok", false, "error", "计划过大")); return; }
        Dictionary<string, object> plan;
        try { plan = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object version, teams, tasks, lineups;
        plan.TryGetValue("version", out version);
        if (!(version is int) || ((int)version != 1 && (int)version != 2) || !plan.TryGetValue("teams", out teams) || !(teams is object[] || teams is System.Collections.ArrayList) || !plan.TryGetValue("tasks", out tasks))
        {
            SendJson(stream, 400, Obj("ok", false, "error", "计划格式不符")); return;
        }
        Directory.CreateDirectory(account);
        string file = Path.Combine(account, "gear-plan.json");
        lock (fileLock)
        {
            WriteAtomic(file, request.Text);
        }
        int lineupCount = 0;
        if (plan.TryGetValue("lineups", out lineups))
            foreach (var entry in (System.Collections.IEnumerable)lineups)
            {
                var map = entry as Dictionary<string, object>;
                object chars;
                if (map != null && map.TryGetValue("chars", out chars) && ((System.Collections.ICollection)chars).Count > 0) lineupCount++;
            }
        LastPlanAt = DateTime.Now;
        LastPlanSummary = lineupCount + " 队阵容 · " + ((System.Collections.ICollection)tasks).Count + " 项培养 · " + ((System.Collections.ICollection)teams).Count + " 队可穿戴";
        Post("配装计划已同步：" + LastPlanSummary);
        SendJson(stream, 200, Obj("ok", true));
    }

    // ---- 末日之书穿戴：每人 5 个部位的装备实例，交给 F10 助手走游戏的末日独立穿戴（captures/account/doom-plan.json，不动配装计划） ----
    void SaveDoomPlan(Stream stream, Request request)
    {
        if (request.Body.Length > 2000000) { SendJson(stream, 413, Obj("ok", false, "error", "数据过大")); return; }
        Dictionary<string, object> data;
        try { data = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object kind, members;
        if (data == null || !data.TryGetValue("kind", out kind) || (kind as string) != "doom" || !data.TryGetValue("members", out members) || !(members is object[] || members is System.Collections.ArrayList))
        {
            SendJson(stream, 400, Obj("ok", false, "error", "格式不符")); return;
        }
        Directory.CreateDirectory(account);
        lock (fileLock) WriteAtomic(Path.Combine(account, "doom-plan.json"), request.Text);
        Post("末日之书穿戴已同步给 F10 助手：" + ((System.Collections.ICollection)members).Count + " 人");
        SendJson(stream, 200, Obj("ok", true));
    }

    // ---- 锻造清单：每个配方做几次，交给 F10 助手调游戏制作界面逐个做（captures/account/craft-plan.json） ----
    void SaveCraftPlan(Stream stream, Request request)
    {
        if (request.Body.Length > 2000000) { SendJson(stream, 413, Obj("ok", false, "error", "数据过大")); return; }
        Dictionary<string, object> data;
        try { data = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object kind, items;
        if (data == null || !data.TryGetValue("kind", out kind) || ((kind as string) != "craft-plan" && (kind as string) != "craft-codex") || !data.TryGetValue("items", out items) || !(items is object[] || items is System.Collections.ArrayList))
        {
            SendJson(stream, 400, Obj("ok", false, "error", "格式不符")); return;
        }
        long total = 0; int count = 0;
        foreach (object item in (System.Collections.IEnumerable)items)
        {
            var entry = item as Dictionary<string, object>;
            object recipeId, crafts;
            if (entry == null || !entry.TryGetValue("recipeId", out recipeId) || !entry.TryGetValue("crafts", out crafts) || !IsWholeNumber(recipeId) || !IsWholeNumber(crafts))
            {
                SendJson(stream, 400, Obj("ok", false, "error", "配方格式不符")); return;
            }
            double c = Convert.ToDouble(crafts);
            if (c < 0 || c > 100000) { SendJson(stream, 400, Obj("ok", false, "error", "次数超出范围")); return; }
            total += (long)c; count++;
        }
        Directory.CreateDirectory(account);
        lock (fileLock) WriteAtomic(Path.Combine(account, "craft-plan.json"), request.Text);
        Post((kind as string) == "craft-codex" ? "补装备图鉴：已同步给 F10 助手（" + count + " 个配方，最多 " + total + " 次）" : "锻造清单：已同步给 F10 助手（" + count + " 个配方，合计 " + total + " 次）");
        SendJson(stream, 200, Obj("ok", true));
    }

    static bool IsWholeNumber(object v)
    {
        if (v is int || v is long || v is short || v is byte) return true;
        if (v is double || v is decimal || v is float) { double d = Convert.ToDouble(v); return d == Math.Floor(d) && !double.IsInfinity(d); }
        return false;
    }

    // ---- 一键升级 / 精炼 / 分解：有用的强化到满级再精炼、没用的强化到分解档位再分解，交给 F10 助手（captures/account/gear-ops.json） ----
    // 分解不可逆：保护名单（全部有用装备）里的实例出现在分解清单里就整份拒收
    void SaveGearOps(Stream stream, Request request)
    {
        if (request.Body.Length > 4000000) { SendJson(stream, 413, Obj("ok", false, "error", "数据过大")); return; }
        Dictionary<string, object> data;
        try { data = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object kind, useful, dismantle, protect;
        if (data == null || !data.TryGetValue("kind", out kind) || (kind as string) != "gear-ops"
            || !data.TryGetValue("useful", out useful) || !(useful is System.Collections.IEnumerable)
            || !data.TryGetValue("dismantle", out dismantle) || !(dismantle is System.Collections.IEnumerable)
            || !data.TryGetValue("protect", out protect) || !(protect is System.Collections.IEnumerable))
        {
            SendJson(stream, 400, Obj("ok", false, "error", "格式不符")); return;
        }
        var keep = new HashSet<string>();
        foreach (object inst in (System.Collections.IEnumerable)protect) if (inst != null) keep.Add(inst.ToString());
        int melt = 0;
        foreach (object entry in (System.Collections.IEnumerable)dismantle)
        {
            var map = entry as Dictionary<string, object>;
            object inst;
            if (map == null || !map.TryGetValue("inst", out inst) || inst == null) { SendJson(stream, 400, Obj("ok", false, "error", "分解清单缺装备编号")); return; }
            if (keep.Contains(inst.ToString())) { SendJson(stream, 400, Obj("ok", false, "error", "有用的装备 " + inst + " 被列进分解")); return; }
            melt++;
        }
        Directory.CreateDirectory(account);
        lock (fileLock) WriteAtomic(Path.Combine(account, "gear-ops.json"), request.Text);
        Post("一键升级 / 精炼 / 分解已同步给 F10 助手：" + ((System.Collections.ICollection)useful).Count + " 件强化精炼 · " + melt + " 件分解");
        SendJson(stream, 200, Obj("ok", true));
    }

    // ---- 手动快照（0.6.1）：在快照目录放 request.snapshot，游戏里的采集器（AccountSnapshot.Capture，每 3 秒看一次）
    // 看到就不管状态有没有变都采一份、存档，采完删掉它；和 tools/snapshot.ps1 -Action Capture 同一个约定，插件不用改 ----
    void RequestSnapshot(Stream stream)
    {
        Directory.CreateDirectory(account);
        lock (fileLock) File.WriteAllText(Path.Combine(account, "request.snapshot"), "");
        Post("已请求游戏内采集器马上出一份快照");
        SendJson(stream, 200, Obj("ok", true));
    }

    // ---- 轻量刷新（终端 0.6.2 / 助手 0.6.12）：终端窗口切到前台时放 request.refresh。采集器不再每 60 秒自动重采（整份重算在游戏主线程卡 1～2 秒），
    // 改成游戏窗口不在前台时才按这个请求采：状态有变才重算，只更新 latest-snapshot.js、不存档；游戏已回到前台就丢掉请求。10 秒内只放一次 ----
    DateTime lastRefreshAsk = DateTime.MinValue;
    public void RequestRefresh()
    {
        if ((DateTime.UtcNow - lastRefreshAsk).TotalSeconds < 10) return;
        lastRefreshAsk = DateTime.UtcNow;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (Process.GetProcessesByName("BrownDust II").Length == 0) return;
                Directory.CreateDirectory(account);
                lock (fileLock) File.WriteAllText(Path.Combine(account, "request.refresh"), "");
            }
            catch { }
        });
    }

    // ---- 在游戏中打开装备：写 open-item.json，游戏里的助手（GearOpen.cs）3 秒内轮询到就弹出装备详情；同时请求把游戏窗口切到前面 ----
    void OpenItem(Stream stream, Request request)
    {
        if (request.Body.Length > 2000) { SendJson(stream, 413, Obj("ok", false, "error", "数据过大")); return; }
        Dictionary<string, object> data;
        try { data = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object raw;
        long index;
        if (!data.TryGetValue("instance", out raw) || raw == null || !long.TryParse(raw.ToString(), out index) || index <= 0)
        { SendJson(stream, 400, Obj("ok", false, "error", "装备编号无效")); return; }
        Directory.CreateDirectory(account);
        lock (fileLock) WriteAtomic(Path.Combine(account, "open-item.json"), "{\"instance\":\"" + index + "\"}");
        if (Process.GetProcessesByName("BrownDust II").Length == 0) { SendJson(stream, 200, Obj("ok", false, "error", "游戏没在运行，先启动游戏再点")); return; }
        var focus = FocusGameRequested;
        if (focus != null) focus();
        Post("已请求游戏打开装备 #" + index);
        SendJson(stream, 200, Obj("ok", true));
    }

    SoulDecider soul;

    // ---- 一键日常：daily-plan.json（各项开关、选项）、daily-run.json（开始 / 停止一轮，nonce 区分），F10 助手轮询执行 ----
    // 魂之盘自动打的开始 / 停止（soul-run.json）格式相同，也走这里；跑商的设置（trade-plan.json）和开始 / 停止（trade-run.json）同样
    void SaveDaily(Stream stream, Request request, string kind, string file)
    {
        if (request.Body.Length > 200000) { SendJson(stream, 413, Obj("ok", false, "error", "数据过大")); return; }
        Dictionary<string, object> data;
        try { data = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object value;
        if (data == null || !data.TryGetValue("kind", out value) || (value as string) != kind) { SendJson(stream, 400, Obj("ok", false, "error", "格式不符")); return; }
        if (kind != "daily-plan" && kind != "trade-plan" && (!data.TryGetValue("nonce", out value) || !(value is string) || ((string)value).Length == 0)) { SendJson(stream, 400, Obj("ok", false, "error", "缺 nonce")); return; }
        Directory.CreateDirectory(account);
        lock (fileLock) WriteAtomic(Path.Combine(account, file), request.Text);
        if (kind == "soul-run") Post(Str(data, "action") == "stop" ? "魂之盘自动打：已通知 F10 助手停止" : "魂之盘自动打：已通知 F10 助手开始");
        if (kind == "trade-run") Post(Str(data, "action") == "stop" ? "跑商：已通知 F10 助手停止" : "跑商：已通知 F10 助手开始");
        if (kind == "daily-run") Post(Str(data, "action") == "stop" ? "一键日常：已通知 F10 助手停止" : "一键日常：已通知 F10 助手开始");
        SendJson(stream, 200, Obj("ok", true));
    }

    // ---- 战术教材：每关逐回合站位 / 技能 / 爆发，交给 F10 助手（captures/account/tactic-guide.json，不动配装计划） ----
    // 选轴数据 axes.js 的生成时间（首行注释里的 ISO 时间），读不到返回空串
    string AxesStamp()
    {
        try
        {
            string file = Path.Combine(guides, "axes.js");
            if (!File.Exists(file)) return "";
            using (var reader = new StreamReader(file, Encoding.UTF8))
            {
                var match = System.Text.RegularExpressions.Regex.Match(reader.ReadLine() ?? "", @"\d{4}-\d\d-\d\dT[\d:.]+Z");
                return match.Success ? match.Value : "";
            }
        }
        catch { return ""; }
    }

    void SaveTactic(Stream stream, Request request)
    {
        if (request.Body.Length > 2000000) { SendJson(stream, 413, Obj("ok", false, "error", "数据过大")); return; }
        Dictionary<string, object> data;
        try { data = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object stages;
        if (data == null || !data.TryGetValue("stages", out stages) || !(stages is object[] || stages is System.Collections.ArrayList)) { SendJson(stream, 400, Obj("ok", false, "error", "格式不符")); return; }
        // 页面必须带上它载入的选轴数据生成时间；和磁盘上的 axes.js 不一致 = 页面是旧的（改过解析规则后没刷新），拒收，免得把新数据盖回旧的
        object sentAt;
        string stamp = AxesStamp(), sent = data.TryGetValue("axesAt", out sentAt) && sentAt != null ? sentAt.ToString() : "";
        if (stamp != "" && sent != stamp) { SendJson(stream, 409, Obj("ok", false, "stale", true, "error", "页面里的选轴数据已过期，请按 F5 刷新后再同步")); return; }
        Directory.CreateDirectory(account);
        lock (fileLock) WriteAtomic(Path.Combine(account, "tactic-guide.json"), request.Text);
        Post("战术教材已同步给 F10 助手：" + ((System.Collections.ICollection)stages).Count + " 关");
        SendJson(stream, 200, Obj("ok", true));
    }

    // ---- GameKee / BD2DB 转发（只允许 gamekee.com 及其子域，和立绘刷新要的 BD2DB 三个域名，tools/cache-gear-art.mjs） ----
    static readonly string[] Bd2dbHosts = { "browndust2-db.souseha.com", "image-bd2db.souseha.com", "img-bd2db.souseha.com" };

    static bool GameKeeHost(Uri uri)
    {
        return uri.Scheme == "https" && (uri.Host == "gamekee.com" || uri.Host.EndsWith(".gamekee.com", StringComparison.OrdinalIgnoreCase)
            || Bd2dbHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase));
    }

    // 攻略库脚本直连不通时全部请求都走这里（tools/gk-fetch.mjs），全量扫描会同时发二十来个；.NET 默认每个网站只开 2 条连接，排队就会超时
    const int ProxyConnections = 24;

    // 「无法连接到远程服务器」这类外层说法后面带上底层原因，再说明有没有经过系统代理；代理不在本机时不写它的地址（这段会进日志和反馈包）
    static string ProxyError(Exception error, Uri uri)
    {
        var inner = error.GetBaseException();
        string text = error.Message.Trim().TrimEnd('。');
        if (inner != error && !error.Message.Contains(inner.Message)) text += "（" + inner.Message.Trim().TrimEnd('。') + "）";
        string via = "";
        try
        {
            var proxy = WebRequest.DefaultWebProxy == null ? null : WebRequest.DefaultWebProxy.GetProxy(uri);
            if (proxy != null && proxy.Host != uri.Host) via = LocalAddress(proxy.Authority);
        }
        catch { }
        if (via == "") return text + "，没经过系统代理";
        if (via == "非本机地址") text = Regex.Replace(text, @"(\d{1,3}(\.\d{1,3}){3}|\[[0-9A-Fa-f:.%]+\]):\d+", via);
        return text + "，经系统代理 " + via;
    }

    static byte[] ReadAll(Stream input)
    {
        using (input)
        using (var memory = new MemoryStream()) { input.CopyTo(memory); return memory.ToArray(); }
    }

    const string Agent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    void Proxy(Stream stream, Request request)
    {
        Dictionary<string, object> args;
        try { args = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object urlValue, methodValue, bodyValue, refererValue, binaryValue;
        args.TryGetValue("binary", out binaryValue);   // 图片：正文按字节原样转成 base64 传回（tools/gk-fetch.mjs 的 binary）
        bool binary = binaryValue is bool && (bool)binaryValue;
        args.TryGetValue("url", out urlValue);
        args.TryGetValue("method", out methodValue);
        args.TryGetValue("body", out bodyValue);
        args.TryGetValue("referer", out refererValue);
        Uri uri;
        if (!Uri.TryCreate(urlValue as string ?? "", UriKind.Absolute, out uri) || !GameKeeHost(uri)) { SendJson(stream, 403, Obj("ok", false, "error", "只允许访问 gamekee.com 和 BD2DB 图鉴")); return; }
        try
        {
            var web = (HttpWebRequest)WebRequest.Create(uri);
            web.Method = (methodValue as string) == "POST" ? "POST" : "GET";
            web.UserAgent = Agent;
            web.Timeout = 20000;
            web.ReadWriteTimeout = 60000;
            if (web.ServicePoint.ConnectionLimit < ProxyConnections) web.ServicePoint.ConnectionLimit = ProxyConnections;
            web.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (uri.Host == "www.gamekee.com") { web.Headers["game-id"] = "50118"; web.Headers["game-alias"] = "zsca2"; }
            if (!string.IsNullOrEmpty(refererValue as string)) web.Referer = (string)refererValue;
            if (web.Method == "POST")
            {
                var bytes = Encoding.UTF8.GetBytes(bodyValue as string ?? "");
                web.ContentType = "application/json";
                web.ContentLength = bytes.Length;
                using (var output = web.GetRequestStream()) output.Write(bytes, 0, bytes.Length);
            }
            int status;
            byte[] data;
            try
            {
                using (var response = (HttpWebResponse)web.GetResponse()) { status = (int)response.StatusCode; data = ReadAll(response.GetResponseStream()); }
            }
            catch (WebException error)
            {
                var response = error.Response as HttpWebResponse;
                if (response == null) throw;
                using (response) { status = (int)response.StatusCode; data = ReadAll(response.GetResponseStream()); }
            }
            if (binary) SendJson(stream, 200, Obj("ok", true, "status", status, "base64", Convert.ToBase64String(data)));
            else using (var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8)) SendJson(stream, 200, Obj("ok", true, "status", status, "text", reader.ReadToEnd()));   // 和原来一样去掉 BOM
        }
        catch (Exception error)
        {
            string reason = ProxyError(error, uri);
            Post("⚠ GameKee 请求失败：" + reason);
            SendJson(stream, 200, Obj("ok", false, "error", "GameKee 请求失败：" + reason));
        }
    }

    void Image(Stream stream, Request request)
    {
        string raw = request.Param("url");
        if (raw.StartsWith("//")) raw = "https:" + raw;
        Uri uri;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out uri) || !System.Text.RegularExpressions.Regex.IsMatch(uri.Host, @"^cdnimg(-v\d+)?\.gamekee\.com$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        { Send(stream, 403, "text/plain", Encoding.ASCII.GetBytes("forbidden host"), null); return; }
        try
        {
            var web = (HttpWebRequest)WebRequest.Create(uri);
            web.UserAgent = Agent;
            web.Referer = "https://www.gamekee.com/";
            web.Timeout = 20000;
            using (var response = (HttpWebResponse)web.GetResponse())
            using (var memory = new MemoryStream())
            {
                response.GetResponseStream().CopyTo(memory);
                Send(stream, 200, response.ContentType ?? "image/png", memory.ToArray(), "public, max-age=86400");
            }
        }
        catch (Exception error) { Send(stream, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(error.Message), null); }
    }

    // ---- 攻略缓存 ----
    List<KeyValuePair<string, string>> GuideFiles()
    {
        var list = new List<KeyValuePair<string, string>>();
        if (!Directory.Exists(guides)) return list;
        foreach (var file in Directory.GetFiles(guides, "*.json"))
        {
            if (Path.GetFileName(file) == "cid-names.json") continue;
            try
            {
                string text = File.ReadAllText(file, Encoding.UTF8);
                var guide = Json.Deserialize<Dictionary<string, object>>(text);
                object fetched;
                guide.TryGetValue("fetchedAt", out fetched);
                list.Add(new KeyValuePair<string, string>(Convert.ToString(fetched) ?? "", text));
            }
            catch { }
        }
        return list.OrderByDescending(entry => entry.Key, StringComparer.Ordinal).ToList();
    }

    void SaveGuide(Stream stream, Request request)
    {
        Dictionary<string, object> guide;
        try { guide = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object id, kind, title;
        guide.TryGetValue("id", out id);
        guide.TryGetValue("sourceKind", out kind);
        guide.TryGetValue("title", out title);
        string key = id != null && Convert.ToString(id) != "0" ? (Convert.ToString(kind) ?? "article") + "-" + Convert.ToString(id) : "custom-" + DateTime.Now.Ticks;
        key = string.Concat(key.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
        Directory.CreateDirectory(guides);
        lock (fileLock)
        {
            File.WriteAllText(Path.Combine(guides, key + ".json"), request.Text, new UTF8Encoding(false));
            // 重建离线可用的 latest-guides.js（有轴的最近 20 篇）
            var recent = GuideFiles().Where(entry => entry.Value.Contains("\"axes\":[{")).Take(20).Select(entry => entry.Value).ToArray();
            File.WriteAllText(Path.Combine(guides, "latest-guides.js"), "globalThis.BD2Guides = [" + string.Join(",", recent) + "];\n", new UTF8Encoding(false));
        }
        Post("攻略已缓存：" + Convert.ToString(title));
        SendJson(stream, 200, Obj("ok", true));
    }

    void CidNames(Stream stream, Request request)
    {
        string file = Path.Combine(guides, "cid-names.json");
        lock (fileLock)
        {
            Dictionary<string, object> names;
            try { names = File.Exists(file) ? Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file, Encoding.UTF8)) : new Dictionary<string, object>(); }
            catch { names = new Dictionary<string, object>(); }
            if (request.Method == "POST")
            {
                try { foreach (var pair in Json.Deserialize<Dictionary<string, object>>(request.Text)) names[pair.Key] = pair.Value; }
                catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
                Directory.CreateDirectory(guides);
                File.WriteAllText(file, Json.Serialize(names), new UTF8Encoding(false));
            }
            SendJson(stream, 200, names);
        }
    }

    // ---- 页面设置落盘：页面的 localStorage（bd2-* 键）同步到 captures/app-state.json，换浏览器 / 换电脑也能恢复 ----
    Dictionary<string, object> LoadStore()
    {
        try { return File.Exists(stateFile) ? Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(stateFile, Encoding.UTF8)) : new Dictionary<string, object>(); }
        catch { return new Dictionary<string, object>(); }
    }

    // 版本号 = 文件修改时间，重启控制台也不变；writer 记最后写入的页面，其它页面看到变化会自动刷新
    string storeWriter = "";
    long StoreRev() { return File.Exists(stateFile) ? File.GetLastWriteTimeUtc(stateFile).Ticks : 0; }

    void SaveStore(Stream stream, Request request)
    {
        long rev;
        lock (fileLock)
        {
            var store = LoadStore();
            string page = "";
            bool migrate = false;
            try
            {
                var args = Json.Deserialize<Dictionary<string, object>>(request.Text);
                object pageValue, dataValue, migrateValue;
                args.TryGetValue("page", out pageValue);
                args.TryGetValue("migrate", out migrateValue);
                page = pageValue as string ?? "";
                migrate = migrateValue is bool && (bool)migrateValue;
                var data = args.TryGetValue("data", out dataValue) ? dataValue as Dictionary<string, object> : null;
                if (data == null) throw new FormatException();
                foreach (var pair in data)
                    if (pair.Key.StartsWith("bd2") && pair.Key != "bd2-sync-mark" && pair.Value is string) store[pair.Key] = pair.Value;
            }
            catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile));
            WriteAtomic(stateFile, Json.Serialize(store));
            storeWriter = page;
            rev = StoreRev();
            if (migrate) Post("已从浏览器导入旧设置（" + store.Count + " 项）");
        }
        SendJson(stream, 200, Obj("ok", true, "rev", rev.ToString()));
    }

    // 自动刷新接口：{ ok, files: { "trade-data.json": 修改时间毫秒, … } }，只列 captures/account 顶层的 .json / .log，不读内容
    void FileRevisions(Stream stream)
    {
        var sb = new StringBuilder("{\"ok\":true,\"files\":{");
        bool first = true;
        try
        {
            if (Directory.Exists(account))
                foreach (var file in new DirectoryInfo(account).GetFiles())
                {
                    if (file.Extension != ".json" && file.Extension != ".log") continue;
                    long ms = (long)(file.LastWriteTimeUtc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append('"').Append(file.Name.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\":").Append(ms);
                }
        }
        catch { }
        sb.Append("}}");
        SendRawJson(stream, sb.ToString());
    }

    void StoreRevision(Stream stream)
    {
        SendJson(stream, 200, Obj("ok", true, "rev", StoreRev().ToString(), "writer", storeWriter));
    }

    // 规则：
    // 1. 从没和控制台同步过（没有 bd2-sync-mark）且本地已有 bd2 设置的浏览器 = 旧浏览器，本地值胜出并上传（迁移）。
    // 2. 其余情况磁盘上的设置胜出，写回 localStorage。
    // 3. 之后 setItem 只在值真的变化时上传（防抖 800 ms）；每 3 秒查版本，别的窗口改过就自动刷新本页。
    string StoreScript()
    {
        string data, rev;
        lock (fileLock) { data = Json.Serialize(LoadStore()); rev = StoreRev().ToString(); }
        return "(function(){var saved=" + data + ",rev='" + rev + "',MARK='bd2-sync-mark',PAGE=Math.random().toString(36).slice(2);\n" +
            "var ls;try{ls=window.localStorage;}catch(e){return;}var raw=Storage.prototype.setItem;\n" +
            "function push(map,migrate){return fetch('/api/store',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({page:PAGE,data:map,migrate:!!migrate}),keepalive:true}).then(function(r){return r.json();}).then(function(j){if(j&&j.rev)rev=j.rev;}).catch(function(){});}\n" +
            "try{var fresh=!ls.getItem(MARK),local={},hasLocal=false;\n" +
            "for(var i=0;i<ls.length;i++){var key=ls.key(i);if(/^bd2/.test(key)&&key!==MARK){local[key]=ls.getItem(key);hasLocal=true;}}\n" +
            "if(fresh&&hasLocal){var up={},n=0;for(var k in local){if(saved[k]!==local[k]){up[k]=local[k];n++;}}for(var s in saved){if(!(s in local))raw.call(ls,s,saved[s]);}if(n)push(up,true);}\n" +
            "else{for(var s2 in saved){if(ls.getItem(s2)!==saved[s2])raw.call(ls,s2,saved[s2]);}var miss={},m=0;for(var k2 in local){if(!(k2 in saved)){miss[k2]=local[k2];m++;}}if(m)push(miss);}\n" +
            "raw.call(ls,MARK,'1');}catch(e){}\n" +
            "var pending={},timer=0;\n" +
            "Storage.prototype.setItem=function(k,v){var same=false;try{same=this.getItem(k)===String(v);}catch(e){}raw.call(this,k,v);if(!same&&this===ls&&/^bd2/.test(k)&&k!==MARK){pending[k]=String(v);clearTimeout(timer);timer=setTimeout(function(){var p=pending;pending={};push(p);},800);}};\n" +
            "setInterval(function(){if(Object.keys(pending).length)return;fetch('/api/store-rev').then(function(r){return r.json();}).then(function(j){if(j&&j.rev!==rev&&j.writer!==PAGE&&!Object.keys(pending).length)location.reload();}).catch(function(){});},3000);\n" +
            "window.addEventListener('pagehide',function(){if(Object.keys(pending).length){push(pending);pending={};}});})();\n";
    }

    // ---- 静态文件 ----
    static readonly Dictionary<string, string> Mime = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { ".html", "text/html; charset=utf-8" }, { ".js", "application/javascript; charset=utf-8" }, { ".mjs", "application/javascript; charset=utf-8" },
        { ".css", "text/css; charset=utf-8" }, { ".json", "application/json; charset=utf-8" }, { ".png", "image/png" }, { ".jpg", "image/jpeg" },
        { ".jpeg", "image/jpeg" }, { ".webp", "image/webp" }, { ".svg", "image/svg+xml" }, { ".ico", "image/x-icon" }, { ".md", "text/plain; charset=utf-8" }
    };

    void Static(Stream stream, Request request)
    {
        string path = Uri.UnescapeDataString(request.Path);
        if (path == "/") path = "/ui/index.html";
        string full;
        try { full = Path.GetFullPath(Path.Combine(Root, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))); }
        catch { Send(stream, 400, "text/plain", Encoding.ASCII.GetBytes("Bad path"), null); return; }
        string rootFull = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) { Send(stream, 403, "text/plain", Encoding.ASCII.GetBytes("Forbidden"), null); return; }
        if (!File.Exists(full)) { Send(stream, 404, "text/plain", Encoding.ASCII.GetBytes("Not Found"), null); return; }
        string ext = Path.GetExtension(full);
        string type;
        if (!Mime.TryGetValue(ext, out type)) type = "application/octet-stream";
        byte[] bytes;
        using (var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream()) { file.CopyTo(memory); bytes = memory.ToArray(); }
        Send(stream, 200, type, bytes, ext == ".webp" || ext == ".png" ? "public, max-age=3600" : "no-store");
    }

    // ---------------- 一键启动游戏：走官方启动器 Browndust2Starter（负责登录和更新，直接开 BrownDust II.exe 会缺登录参数） ----------------
    DateTime lastLaunch = DateTime.MinValue;

    static string StarterPath()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"browndust2\shell\open\command"))
            {
                string command = key == null ? null : key.GetValue("") as string;
                if (!string.IsNullOrEmpty(command))
                {
                    string exe = command.StartsWith("\"") ? command.Substring(1, command.IndexOf('"', 1) - 1) : command.Split(' ')[0];
                    if (File.Exists(exe)) return exe;
                }
            }
        }
        catch { }
        string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Neowiz\BrownDust2Starter\Browndust2Starter.exe");
        return File.Exists(fallback) ? fallback : null;
    }

    // 启动器必须带游戏链接参数，否则只写一行日志就退出。链接取自安装时在开始菜单 BrownDust2 文件夹里建的 .url 快捷方式，找不到用 PC 版默认值
    static string GameLink()
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BrownDust2");
            if (Directory.Exists(folder))
                foreach (string file in Directory.GetFiles(folder, "*.url"))
                    foreach (string line in File.ReadAllLines(file))
                        if (line.StartsWith("URL=browndust2:", StringComparison.OrdinalIgnoreCase)) return line.Substring(4).Trim();
        }
        catch { }
        return "browndust2:games/10000002?usn=0";
    }

    // 设置页「打开终端时自动启动游戏」：存在 captures/app-prefs.json 的 launchGameOnStart，默认关。
    // 只在终端新启动时生效（AppForm.Shown）；--launch-game 参数不受这个开关影响。
    string AppPrefsFile() { return Path.Combine(Root, "captures", "app-prefs.json"); }

    public bool AutoLaunchGame()
    {
        object value;
        var prefs = ReadJson(AppPrefsFile());
        return prefs != null && prefs.TryGetValue("launchGameOnStart", out value) && value is bool && (bool)value;
    }

    void AppPrefs(Stream stream, Request request)
    {
        if (request.Method == "POST")
        {
            Dictionary<string, object> body = null;
            try { body = Json.Deserialize<Dictionary<string, object>>(request.Text); }
            catch { }
            object value;
            if (body == null || !body.TryGetValue("launchGameOnStart", out value) || !(value is bool)) { SendJson(stream, 400, Obj("ok", false, "error", "launchGameOnStart 必须是 true / false")); return; }
            lock (fileLock)
            {
                var prefs = ReadJson(AppPrefsFile()) ?? new Dictionary<string, object>();
                prefs["launchGameOnStart"] = (bool)value;
                Directory.CreateDirectory(Path.GetDirectoryName(AppPrefsFile()));
                WriteAtomic(AppPrefsFile(), Json.Serialize(prefs));
            }
            Log((bool)value ? "已开启：打开终端时自动启动游戏" : "已关闭：打开终端时自动启动游戏");
            SendJson(stream, 200, Obj("ok", true));
            return;
        }
        SendJson(stream, 200, Obj("ok", true, "launchGameOnStart", AutoLaunchGame()));
    }

    public string LaunchGame()
    {
        try
        {
            if (Process.GetProcessesByName("BrownDust II").Length > 0) return "游戏已经在运行";
            if ((DateTime.Now - lastLaunch).TotalSeconds < 20) return "刚刚已经启动过，稍等启动器窗口";
            string starter = StarterPath();
            if (starter == null) return @"找不到 BD2 启动器 Browndust2Starter.exe（C:\ProgramData\Neowiz\BrownDust2Starter）";
            string link = GameLink();
            Process.Start(new ProcessStartInfo(starter, "\"" + link + "\"") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(starter) });
            lastLaunch = DateTime.Now;
            Log("已通过官方启动器启动 BD2（" + link + "），启动器会先检查更新");
            return "";
        }
        catch (Exception error)
        {
            Log("⚠ 启动游戏失败：" + error.Message);
            return error.Message;
        }
    }

    // ---------------- 一键停止游戏：只发窗口关闭请求（和玩家点游戏的 × 一样），不强杀，免得丢进度 ----------------
    public string StopGame()
    {
        try
        {
            Process[] games = Process.GetProcessesByName("BrownDust II");
            if (games.Length == 0) return "游戏没在运行";
            int asked = 0;
            foreach (Process game in games)
            {
                if (game.MainWindowHandle != IntPtr.Zero && game.CloseMainWindow()) asked++;
                game.Dispose();
            }
            if (asked == 0) return "游戏窗口没有响应关闭请求（可能在加载或弹窗里）：请在游戏里手动关";
            Log("已请求关闭 BD2（发给 " + asked + " 个游戏窗口，和点 × 一样）");
            return "";
        }
        catch (Exception error)
        {
            Log("⚠ 关闭游戏失败：" + error.Message);
            return error.Message;
        }
    }

    // ---------------- 找 node.exe ----------------
    // 终端进程的 PATH 是它启动那一刻的快照：终端开着（或缩在托盘里）时才装的 Node.js 按这个 PATH 找不到，
    // 再次双击程序也只会唤起这个旧进程。所以依次看：本进程 PATH → 注册表里最新的系统 / 用户 PATH（含 nvm-windows 的 NVM_SYMLINK）
    // → 常见安装位置（官方安装包、解压版放在 %LOCALAPPDATA%\Programs\nodejs、scoop）。都没有返回 ""。
    public const string NodeMissing = "没找到 Node.js（node.exe）：发布包里的 runtime\\node\\node.exe 不见了（可能被杀毒软件删了），请重新下载解压发布包，或安装 Node.js LTS（https://nodejs.org/ ），然后在「配队 · 选轴」页点「立即同步」，或重开终端";

    public static string NodeExe()
    {
        // 发布包自带的便携 node（tools/package-release.ps1 放进 runtime\node\），有就用它，玩家不用自己装 Node.js
        try
        {
            string bundled = Path.Combine(Program.Root ?? "", "runtime", "node", "node.exe");
            if (File.Exists(bundled)) return bundled;
        }
        catch { }
        var dirs = new List<string>();
        foreach (EnvironmentVariableTarget target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User })
        {
            try
            {
                string path = Environment.GetEnvironmentVariable("PATH", target);
                if (!string.IsNullOrEmpty(path)) dirs.AddRange(path.Split(';'));
                string symlink = Environment.GetEnvironmentVariable("NVM_SYMLINK", target);
                if (!string.IsNullOrEmpty(symlink)) dirs.Add(symlink);
            }
            catch { }
        }
        foreach (string name in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
        {
            string programs = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(programs)) dirs.Add(Path.Combine(programs, "nodejs"));
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "nodejs"));
        dirs.Add(Path.Combine(home, "scoop", "apps", "nodejs-lts", "current"));
        dirs.Add(Path.Combine(home, "scoop", "apps", "nodejs", "current"));
        foreach (string raw in dirs)
        {
            try
            {
                string dir = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                if (dir == "") continue;
                string exe = Path.Combine(dir, "node.exe");
                if (File.Exists(exe)) return exe;
            }
            catch { }
        }
        return "";
    }

    // 隐藏运行 node 脚本：node 所在目录放到子进程 PATH 最前面（脚本里再起子进程时用的也是这一个 node）；
    // GLUPY_PORT = 本地服务端口，脚本直连 GameKee 不通时从 /api/gk 中转（tools/gk-fetch.mjs）
    static ProcessStartInfo NodeStartInfo(string node, string arguments)
    {
        var info = new ProcessStartInfo(node, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        info.EnvironmentVariables["PATH"] = Path.GetDirectoryName(node) + ";" + (info.EnvironmentVariables["PATH"] ?? "");
        info.EnvironmentVariables["GLUPY_PORT"] = Port.ToString();
        return info;
    }

    // ---------------- 攻略库同步（v5 第 2 批）：隐藏运行 node tools/guide-sync.mjs ----------------
    Process syncProcess;
    readonly object syncLock = new object();
    DateTime syncStatusTime = DateTime.MinValue;
    Dictionary<string, object> syncStatus;

    // ---------------- 后台脚本的输出怎么报给玩家：和 tools/script-output.mjs 的 crashLine / outputTail 同一套规则（改一处两处一起改，selftest 核对正则） ----------------
    // node 崩溃时最后一行总是「Node.js v26.15.0」，只取最后一行就只剩版本号（12-17 社区评论 #34）。
    // 能认出的报错行：XxxError: …、XxxException: …（DOMException [TimeoutError]: …）、[TypeError: fetch failed]、[cause]: …、UnhandledPromiseRejection: …、FATAL ERROR: …；取最后一个。
    // 都认不出时取 node 标 ^ 那行后面第一段不是调用栈的文字。「Node.js v…」这一行永远不返回。弹窗里另给完整输出的末尾（OutputTail）。
    static readonly Regex NodeVersionLine = new Regex(@"^Node\.js v\d");
    static readonly Regex ScriptErrorLine = new Regex(@"^(\[cause\]: )?\[?([A-Za-z0-9_]*(Error|Exception)\b[^:]*|UnhandledPromiseRejection|FATAL ERROR): \S");
    static readonly Regex ScriptStackLine = new Regex(@"^(at |\.\.\. \d+ lines? matching|\(Use `node --trace|\d+: [0-9A-Fa-f]{8,} |\{$|\}$|\]$|[A-Za-z0-9_\[\]]+: [\[{]$)");
    public const int OutputTailLines = 40;

    static string CleanErrorLine(string line)
    {
        line = Regex.Replace(line, @"^\[cause\]: ", "");
        line = Regex.Replace(line, @"^\[(.*?)\]( \{)?$", "$1");
        line = Regex.Replace(line, @" \{$", "");
        line = Regex.Replace(line, @"^Error: ", "");
        return line.Trim();
    }

    // 状态栏的一句话：正常结束取最后一行；出错取真正的原因
    public static string ScriptLastLine(string text, int exitCode)
    {
        var lines = (text ?? "").Split('\n').Select(line => line.Trim()).Where(line => line != "" && !line.StartsWith("RESULT ")).ToList();
        var usable = lines.Where(line => !NodeVersionLine.IsMatch(line)).ToList();
        if (exitCode == 0) return usable.LastOrDefault() ?? "";
        string hit = usable.LastOrDefault(line => ScriptErrorLine.IsMatch(line));
        if (hit != null) return CleanErrorLine(hit);
        int caret = lines.FindLastIndex(line => Regex.IsMatch(line, @"^\^+$"));
        if (caret >= 0)
        {
            var words = new List<string>();
            foreach (string line in lines.Skip(caret + 1))
            {
                if (NodeVersionLine.IsMatch(line) || ScriptStackLine.IsMatch(line)) { if (words.Count > 0) break; continue; }
                words.Add(line);
            }
            string said = CleanErrorLine(string.Join(" ", words));
            if (said != "") return said;
        }
        return usable.LastOrDefault(line => !ScriptStackLine.IsMatch(line)) ?? usable.LastOrDefault() ?? "退出码 " + exitCode + "，没有任何输出";
    }

    // 弹窗里放的输出：太长只留末尾 max 行，前面注明省略了多少行
    public static string OutputTail(string text, int max)
    {
        string[] lines = Regex.Replace(text ?? "", @"\s+$", "").Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        if (lines.Length <= max) return string.Join("\n", lines);
        return "（前面省略 " + (lines.Length - max) + " 行，完整输出见日志文件）\n" + string.Join("\n", lines.Skip(lines.Length - max));
    }

    string ScriptLogPath(string name) { return Path.Combine(LogDir(), name); }

    // 攻略库同步脚本崩溃（退出码不为 0）或没能启动时，脚本自己来不及写结果：终端把原因、退出码、输出末尾和日志路径写进 sync-status.json，页面弹窗显示
    void WriteSyncFailure(string error, object exitCode, string text)
    {
        try
        {
            string file = Path.Combine(guides, "sync-status.json");
            var status = ReadJson(file) ?? new Dictionary<string, object>();
            status["state"] = "error";
            status["error"] = error;
            status["exitCode"] = exitCode;
            status["output"] = OutputTail(text, OutputTailLines);
            status["log"] = ScriptLogPath("guide-sync.log");
            status["step"] = "";
            status["stepAt"] = null;
            if (!status.ContainsKey("startedAt")) status["startedAt"] = DateTime.UtcNow.ToString("o");
            status["finishedAt"] = DateTime.UtcNow.ToString("o");
            lock (fileLock) { Directory.CreateDirectory(guides); WriteAtomic(file, Json.Serialize(status)); }
        }
        catch { }
    }

    public string StartGuideSync(bool full)
    {
        lock (syncLock)
        {
            try
            {
                if (syncProcess != null && !syncProcess.HasExited) return "已经在同步了";
                string script = Path.Combine(Root, "tools", "guide-sync.mjs");
                if (!File.Exists(script)) return "找不到 tools/guide-sync.mjs";
                string node = NodeExe();
                if (node == "")
                {
                    SaveScriptLog("guide-sync.log", "攻略库同步没能启动", NodeMissing);
                    WriteSyncFailure("没能启动：" + NodeMissing, null, NodeMissing);
                    Log("⚠ 攻略库同步没能启动：" + NodeMissing);
                    return NodeMissing;
                }
                var info = NodeStartInfo(node, "\"" + script + "\"" + (full ? " --full" : ""));
                info.WorkingDirectory = Root;
                var process = new Process { StartInfo = info, EnableRaisingEvents = true };
                var output = new StringBuilder();
                process.OutputDataReceived += (sender, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (sender, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.Exited += (sender, e) =>
                {
                    try
                    {
                        process.WaitForExit();   // Exited 可能比最后几行输出先到：等异步读取读完再取，不然会漏掉末尾的报错
                        string text; lock (output) text = output.ToString().Trim();
                        int code = process.ExitCode;
                        string last = ScriptLastLine(text, code);
                        SaveScriptLog("guide-sync.log", "攻略库同步" + (full ? "（全量）" : "") + "结束，退出码 " + code, text);
                        if (code != 0) WriteSyncFailure(last, code, text);
                        // 退出码 0 但同步失败（联网不通等，guide-sync 自己写好了原因和输出）也标 ⚠
                        Log(code == 0 ? (last.StartsWith("同步失败") ? "⚠ 攻略库" : "攻略库：") + last : "⚠ 攻略库同步出错（退出码 " + code + "）：" + last + "。完整输出见 " + ScriptLogPath("guide-sync.log"));
                    }
                    catch { }
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                syncProcess = process;
                Log(full ? "开始全量扫描攻略库" : "开始同步攻略库");
                return "";
            }
            catch (Exception error)
            {
                string text = error is System.ComponentModel.Win32Exception ? "node 启动失败：" + error.Message : error.Message;
                SaveScriptLog("guide-sync.log", "攻略库同步没能启动", error.ToString());
                WriteSyncFailure("没能启动：" + text, null, error.ToString());
                Log("⚠ 攻略库同步没能启动：" + text);
                return text;
            }
        }
    }

    // ---------------- 立绘索引更新：assets/gear/index.js 由 tools/cache-gear-art.mjs 生成（只补还没有的图，已有的跳过） ----------------
    // 手动：设置页「立即刷新立绘」。自动（默认）：游戏版本（globalgamemanagers 的 bundleVersion）或 Assembly-CSharp.dll 的指纹
    // 和上次刷新时记下的不同，就刷新一次（启动后检查一次，之后每 30 分钟查一次）。新服装没进索引时页面会退回角色基础立绘。
    Process artProcess;
    readonly object artLock = new object();
    DateTime artCheckAt = DateTime.MinValue;
    DateTime artStatusTime = DateTime.MinValue;
    Dictionary<string, object> artStatusCache;

    string ArtStatusFile() { return Path.Combine(guides, "art-status.json"); }

    Dictionary<string, object> ArtStatusData() { return ReadJson(ArtStatusFile()) ?? new Dictionary<string, object>(); }

    static string ArtMode(Dictionary<string, object> status) { return Str(status, "mode") == "manual" ? "manual" : "auto"; }

    // 立绘刷新失败（退出码不为 0 或没能启动）：原因、退出码、输出末尾、日志路径写进 art-status.json；成功时清掉这几项
    void SetArtResult(Dictionary<string, object> status, bool ok, string message, object exitCode, string text)
    {
        status["result"] = ok ? "ok" : "error";
        status["message"] = message;
        status["exitCode"] = exitCode;
        status["output"] = ok ? null : OutputTail(text, OutputTailLines);
        status["log"] = ok ? null : ScriptLogPath("art-refresh.log");
        status["refreshedAt"] = DateTime.Now.ToString("o");
    }

    void ArtStartFailed(string text, string detail)
    {
        try
        {
            SaveScriptLog("art-refresh.log", "立绘刷新没能启动", detail);
            var status = ArtStatusData();
            SetArtResult(status, false, "没能启动：" + text, null, detail);
            WriteArtStatus(status);
        }
        catch { }
        Log("⚠ 立绘刷新没能启动：" + text);
    }

    void WriteArtStatus(Dictionary<string, object> status)
    {
        lock (fileLock)
        {
            Directory.CreateDirectory(guides);
            File.WriteAllText(ArtStatusFile(), Json.Serialize(status), Encoding.UTF8);
        }
    }

    // 游戏版本：globalgamemanagers 里 PlayerSettings 的 bundleVersion（Unity 字符串，前面是长度 7 的四字节计数）
    static string GameVersion(string dir)
    {
        try
        {
            string text = Encoding.GetEncoding(28591).GetString(ReadShared(Path.Combine(dir, "BrownDust II_Data", "globalgamemanagers")));
            Match match = Regex.Match(text, "\u0007\u0000\u0000\u0000(\\d+\\.\\d+\\.\\d+)");
            return match.Success ? match.Groups[1].Value : "";
        }
        catch { return ""; }
    }

    // 客户端指纹：Assembly-CSharp.dll 的 SHA256 前 8 位（和 docs/planner/game-update.md 的 client-<哈希> 同一套写法）
    static string FileSha256Prefix(string path)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").Substring(0, 8);
    }

    // 当前游戏的版本键，形如「2.41.12 B709BFE5」；没找到游戏目录返回 ""
    string GameArtKey()
    {
        try
        {
            string dir = ResolveGameDir();
            if (dir == "") return "";
            string dll = Path.Combine(dir, "BrownDust II_Data", "Managed", "Assembly-CSharp.dll");
            if (!File.Exists(dll)) return "";
            return GameVersion(dir) + " " + FileSha256Prefix(dll);
        }
        catch { return ""; }
    }

    // 手动刷新和自动刷新共用：隐藏运行 node tools/cache-gear-art.mjs。返回 "" 表示已经启动。
    public string StartArtRefresh(string reason)
    {
        lock (artLock)
        {
            try
            {
                if (artProcess != null && !artProcess.HasExited) return "已经在刷新立绘了";
                string script = Path.Combine(Root, "tools", "cache-gear-art.mjs");
                if (!File.Exists(script)) return "找不到 tools/cache-gear-art.mjs";
                string node = NodeExe();
                if (node == "") { ArtStartFailed(NodeMissing, NodeMissing); return NodeMissing; }
                string key = GameArtKey();
                var info = NodeStartInfo(node, "\"" + script + "\"");
                info.WorkingDirectory = Root;
                var process = new Process { StartInfo = info, EnableRaisingEvents = true };
                var output = new StringBuilder();
                process.OutputDataReceived += (sender, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (sender, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.Exited += (sender, e) =>
                {
                    try
                    {
                        process.WaitForExit();   // 等异步读取读完再取输出（同攻略库同步）
                        string text; lock (output) text = output.ToString().Trim();
                        int code = process.ExitCode;
                        string[] lines = text.Split(new[] { '\n' }).Select(line => line.Trim()).Where(line => line != "").ToArray();
                        bool ok = code == 0;
                        string summary = (ok ? lines.FirstOrDefault(line => line.StartsWith("本地图像")) : null) ?? ScriptLastLine(text, code);
                        var status = ArtStatusData();
                        if (ok) status["client"] = key;   // 只有成功才记下版本：失败了下次检查还会再试
                        SetArtResult(status, ok, summary, code, text);
                        WriteArtStatus(status);
                        SaveScriptLog("art-refresh.log", "立绘刷新结束，退出码 " + code, text);
                        Log(ok ? "立绘已刷新：" + summary : "⚠ 立绘刷新出错（退出码 " + code + "）：" + summary + "。完整输出见 " + ScriptLogPath("art-refresh.log"));
                    }
                    catch { }
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                artProcess = process;
                Log("开始刷新立绘（" + reason + "）" + (key != "" ? "，游戏版本 " + key : ""));
                return "";
            }
            catch (Exception error)
            {
                string text = error is System.ComponentModel.Win32Exception ? "node 启动失败：" + error.Message : error.Message;
                ArtStartFailed(text, error.ToString());
                return text;
            }
        }
    }

    // 自动模式：游戏版本和上次刷新时记下的不同，就刷新一次
    void CheckArtVersion(string reason)
    {
        var status = ArtStatusData();
        if (ArtMode(status) != "auto") return;
        string key = GameArtKey();
        if (key == "" || key == Str(status, "client")) return;
        StartArtRefresh("游戏版本更新，" + reason);
    }

    void ArtStatus(Stream stream)
    {
        var status = ArtStatusData();
        bool running;
        lock (artLock) running = artProcess != null && !artProcess.HasExited;
        string key = GameArtKey();
        SendJson(stream, 200, Obj("mode", ArtMode(status), "gameKey", key, "client", Str(status, "client"),
            "refreshedAt", Str(status, "refreshedAt"), "result", Str(status, "result"), "message", Str(status, "message"),
            "exitCode", status.ContainsKey("exitCode") ? status["exitCode"] : null, "output", Str(status, "output"), "log", Str(status, "log"),
            "running", running, "stale", key != "" && key != Str(status, "client")));
    }

    void SaveArtMode(Stream stream, Request request)
    {
        Dictionary<string, object> body = null;
        try { body = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { }
        string mode = Str(body, "mode");
        if (mode != "auto" && mode != "manual") { SendJson(stream, 400, Obj("ok", false, "error", "模式只能是 auto 或 manual")); return; }
        var status = ArtStatusData();
        status["mode"] = mode;
        WriteArtStatus(status);
        Log("立绘更新改为：" + (mode == "auto" ? "跟随游戏版本更新自动" : "手动（设置页点刷新）"));
        SendJson(stream, 200, Obj("ok", true));
    }

    // ---------------- 状态监视（顶部状态栏 + 事件日志，移植自旧控制台的 Tick） ----------------
    Timer watch;
    readonly object statusLock = new object();
    Dictionary<string, object> lastStatus = new Dictionary<string, object>();
    readonly List<object[]> log = new List<object[]>();
    int logSeq;
    readonly Dictionary<string, string> lastState = new Dictionary<string, string>();
    string gameDir = "";
    DateTime lastSnapshot = DateTime.MinValue, guideIndexTime = DateTime.MinValue;
    string guideSyncedAt = "";
    int guideCount;
    public string GameDir { get { return gameDir; } }
    public string AccountDir { get { return account; } }

    void Log(string message)
    {
        lock (statusLock)
        {
            log.Add(new object[] { ++logSeq, DateTime.Now.ToString("HH:mm:ss"), message });
            if (log.Count > 120) log.RemoveRange(0, log.Count - 120);
            AppendTerminalLog(message);   // 同时落盘 captures/logs/terminal.log，问题反馈打包时带上
        }
    }

    void Change(string key, string state, string message)
    {
        string old;
        if (lastState.TryGetValue(key, out old) && old == state) return;
        bool first = old == null;
        lastState[key] = state;
        if (!first || message.StartsWith("⚠")) Log(message);
    }

    static Dictionary<string, object> ReadJson(string path)
    {
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(file, Encoding.UTF8))
                return Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
        }
        catch { return null; }
    }

    static string Str(Dictionary<string, object> map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : "";
    }

    static DateTime ParseTime(string text)
    {
        DateTime time;
        return DateTime.TryParse(text, null, System.Globalization.DateTimeStyles.RoundtripKind, out time) ? time.ToLocalTime() : DateTime.MinValue;
    }

    static string Iso(DateTime time) { return time == DateTime.MinValue ? null : time.ToString("o"); }

    static int IntOf(Dictionary<string, object> map, string key)
    {
        object value;
        if (map == null || !map.TryGetValue(key, out value) || value == null) return 0;
        try { return Convert.ToInt32(value); } catch { return 0; }
    }

    static Dictionary<string, object> SubMap(Dictionary<string, object> map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
    }

    // 一键日常气泡：判断要不要弹、弹什么。纯函数，不碰界面。
    // seen = 已见过的键（summary:runId / stuck:runId|id / interrupted:startedAt|id）；seedOnly 为真时只记不弹（终端刚启动第一次读）。
    // 返回每条 {标题, 正文, "1"=警告 / "0"=信息}。
    static List<string[]> DailyBalloons(Dictionary<string, object> daily, DateTime now, HashSet<string> seen, bool seedOnly)
    {
        var result = new List<string[]>();
        if (daily == null) return result;

        var summary = SubMap(daily, "summary");
        string runId = Str(summary, "runId");
        if (runId != "" && seen.Add("summary:" + runId) && !seedOnly)
        {
            object fullValue;
            bool full = summary.TryGetValue("full", out fullValue) && fullValue is bool && (bool)fullValue;
            object stoppedValue;
            bool stopped = summary.TryGetValue("stopped", out stoppedValue) && stoppedValue is bool && (bool)stoppedValue;
            int done = IntOf(summary, "done"), already = IntOf(summary, "already"), failed = IntOf(summary, "failed");
            DateTime endedAt = ParseTime(Str(summary, "endedAt"));
            bool fresh = endedAt != DateTime.MinValue && (now - endedAt).TotalMinutes <= 10;
            if (fresh && (full || failed > 0))
            {
                string title = failed > 0 ? "一键日常：有 " + failed + " 项失败" : stopped ? "一键日常已停止" : "一键日常做完了";
                string body = "完成 " + done + " 项";
                if (already > 0) body += "，已做过跳过 " + already + " 项";
                if (failed > 0)
                {
                    var names = new List<string>();
                    object list;
                    if (summary.TryGetValue("failedNames", out list) && list is System.Collections.IEnumerable && !(list is string))
                        foreach (object item in (System.Collections.IEnumerable)list) if (item != null) names.Add(Convert.ToString(item));
                    body += "，失败 " + failed + " 项";
                    if (names.Count > 0) body += "：" + string.Join("、", names.Take(5).ToArray()) + (names.Count > 5 ? "等" : "");
                }
                result.Add(new[] { title, body, failed > 0 ? "1" : "0" });
            }
        }

        var stuck = SubMap(daily, "stuck");
        if (stuck != null && seen.Add("stuck:" + Str(stuck, "runId") + "|" + Str(stuck, "id")) && !seedOnly)
            result.Add(new[] { "一键日常可能卡住了",
                "「" + Str(stuck, "name") + "」已经做了 " + (IntOf(stuck, "seconds") / 60) + " 分钟（上限 " + (IntOf(stuck, "limit") / 60) + " 分钟），助手没有自动停下，可以在游戏 F10 日常页看日志或点停止", "1" });

        var broken = SubMap(daily, "interrupted");
        if (broken != null && seen.Add("interrupted:" + Str(broken, "startedAt") + "|" + Str(broken, "id")) && !seedOnly)
            result.Add(new[] { "上次一键日常意外中断",
                "停在第 " + IntOf(broken, "index") + " 项（" + Str(broken, "name") + "）：游戏在这一项进行时关闭或崩溃了，可以重新开一轮", "0" });
        return result;
    }

    readonly HashSet<string> dailySeen = new HashSet<string>();
    bool dailySeeded;

    void Watch()
    {
        try
        {
            foreach (var message in TakeEvents()) Log(message);
            if (DateTime.Now - artCheckAt >= TimeSpan.FromMinutes(30)) { bool first = artCheckAt == DateTime.MinValue; artCheckAt = DateTime.Now; CheckArtVersion(first ? "启动后检查" : "定时检查"); }
            var status = new Dictionary<string, object>();
            bool snapshotNew = false;

            Process game = null;
            try { game = Process.GetProcessesByName("BrownDust II").FirstOrDefault(); } catch { }
            double gameAge = 0;
            if (game != null)
            {
                try { gameAge = (DateTime.Now - game.StartTime).TotalSeconds; } catch { }
                try { if (gameDir == "") gameDir = Path.GetDirectoryName(game.MainModule.FileName); } catch { }
            }
            status["game"] = Obj("running", game != null, "pid", game != null ? (object)game.Id : null, "age", (int)gameAge);
            Change("game", game != null ? "on" : "off", game != null ? "检测到游戏启动" : "游戏已退出");

            var beat = ReadJson(Path.Combine(account, "assistant-status.json"));
            DateTime beatAt = ParseTime(Str(beat, "at"));
            bool plugin = game != null && (DateTime.Now - beatAt).TotalSeconds < 8;
            if (beat != null && Str(beat, "gameDir") != "") gameDir = Str(beat, "gameDir");
            string pluginState = plugin ? "on" : game == null ? "idle" : gameAge < 90 ? "waiting" : "missing";
            status["plugin"] = Obj("state", pluginState, "name", Str(beat, "plugin"), "at", Iso(beatAt));
            Change("plugin", plugin ? "on" : "off", plugin ? "游戏插件已连接（" + Str(beat, "plugin") + "）" : "游戏插件已断开");
            if (pluginState == "missing") Change("pluginMissing", "1", "⚠ 游戏已运行 90 秒仍没有插件心跳：插件没加载或版本不符，看 BepInEx 日志");
            else lastState.Remove("pluginMissing");
            // 自动更新（Updater.cs）：插件报「未适配当前客户端」时勤快点查新版本，作者发了适配好的插件就自动装上
            UpdateTick(plugin && Str(beat, "plugin").Contains("未适配"));

            string stamp = Path.Combine(account, "latest-snapshot.js");
            if (File.Exists(stamp))
            {
                var time = File.GetLastWriteTime(stamp);
                if (lastSnapshot != DateTime.MinValue && time != lastSnapshot) { snapshotNew = true; Log("账号快照已更新"); }
                lastSnapshot = time;
                status["snapshot"] = Obj("at", Iso(time), "stale", game != null && (DateTime.Now - time).TotalMinutes >= 5);
            }
            else status["snapshot"] = Obj("at", null, "stale", true);

            string planFile = Path.Combine(account, "gear-plan.json");
            if (File.Exists(planFile))
            {
                var plan = ReadJson(planFile);
                DateTime created = ParseTime(Str(plan, "createdAt"));
                string loaded = Str(beat, "planCreatedAt");
                bool synced = plugin && loaded != "" && ParseTime(loaded) == created;
                status["plan"] = Obj("createdAt", Iso(created), "summary", LastPlanSummary, "loaded", synced);
                if (synced) Change("planLoaded", Str(plan, "createdAt"), "插件已载入最新计划");
            }
            else status["plan"] = Obj("createdAt", null, "summary", "", "loaded", false);

            if (plugin)
            {
                string error = Str(beat, "viewError") + Str(beat, "planError") + Str(beat, "rerollHook");
                string screen = Str(beat, "screen");
                status["assistant"] = Obj("screen", screen, "lineupChanges", Str(beat, "lineupChanges"), "tasksDone", Str(beat, "tasksDone"), "tasksTotal", Str(beat, "tasksTotal"),
                    "equipStatus", Str(beat, "equipStatus"), "lineupStatus", Str(beat, "lineupStatus"), "battleStatus", Str(beat, "battleStatus"), "tactic", Str(beat, "tactic"), "error", error);
                Change("screen", screen, screen == "" ? "离开编辑队伍界面" : "进入" + screen);
                if (Str(beat, "equipStatus") != "") Change("equip", Str(beat, "equipStatus"), "穿戴：" + Str(beat, "equipStatus"));
                if (Str(beat, "lineupStatus") != "") Change("lineup", Str(beat, "lineupStatus"), "上阵：" + Str(beat, "lineupStatus"));
                if (error != "") Change("error", error, "⚠ 助手：" + error);
            }
            else status["assistant"] = null;

            // 一键日常：助手写的 daily-status.json 原样交给页面（插件没连上时也给，页面显示上次结果）
            var daily = ReadJson(Path.Combine(account, "daily-status.json"));
            status["daily"] = daily;
            if (daily != null)
            {
                // 托盘气泡：终端刚启动第一次读到只记下现有的，不弹旧消息
                foreach (var balloon in DailyBalloons(daily, DateTime.Now, dailySeen, !dailySeeded))
                {
                    Log(balloon[0] + "：" + balloon[1]);
                    var handler = BalloonRequested;
                    if (handler != null) handler(balloon[0], balloon[1], balloon[2] == "1");
                }
                dailySeeded = true;
            }
            if (plugin && daily != null)
            {
                object running;
                bool on = daily.TryGetValue("running", out running) && running is bool && (bool)running;
                Change("daily", on ? "run" : Str(daily, "status"), on ? "一键日常进行中…" : "一键日常：" + Str(daily, "status"));
            }

            string indexFile = Path.Combine(guides, "lib", "index.json");
            if (File.Exists(indexFile))
            {
                var time = File.GetLastWriteTime(indexFile);
                if (time != guideIndexTime)
                {
                    guideIndexTime = time;
                    var index = ReadJson(indexFile);
                    guideSyncedAt = Str(index, "syncedAt");
                    int count;
                    guideCount = int.TryParse(Str(index, "count"), out count) ? count : 0;
                }
            }
            status["guides"] = Obj("syncedAt", guideSyncedAt == "" ? null : guideSyncedAt, "count", guideCount);
            string syncFile = Path.Combine(guides, "sync-status.json");
            if (File.Exists(syncFile))
            {
                var time = File.GetLastWriteTime(syncFile);
                if (time != syncStatusTime) { syncStatusTime = time; syncStatus = ReadJson(syncFile); }
            }
            // 立绘刷新失败也放进状态：页面弹一次窗，显示退出码、输出末尾和日志路径（ui/app.js）
            string artFile = ArtStatusFile();
            if (File.Exists(artFile))
            {
                var time = File.GetLastWriteTime(artFile);
                if (time != artStatusTime) { artStatusTime = time; artStatusCache = ReadJson(artFile); }
            }
            status["artError"] = artStatusCache != null && Str(artStatusCache, "result") == "error"
                ? Obj("at", Str(artStatusCache, "refreshedAt"), "message", Str(artStatusCache, "message"), "exitCode", artStatusCache.ContainsKey("exitCode") ? artStatusCache["exitCode"] : null,
                    "output", Str(artStatusCache, "output"), "log", Str(artStatusCache, "log"))
                : null;
            bool syncRunning;
            lock (syncLock) syncRunning = syncProcess != null && !syncProcess.HasExited;
            if (syncStatus != null)
            {
                var copy = new Dictionary<string, object>(syncStatus);
                if (!syncRunning && Str(copy, "state") == "running") { copy["state"] = "error"; copy["error"] = "同步进程意外退出"; copy["log"] = ScriptLogPath("guide-sync.log"); }
                status["guideSync"] = copy;
            }
            else status["guideSync"] = syncRunning ? Obj("state", "running") : null;
            lock (statusLock) lastStatus = status;
            var updated = SnapshotUpdated;
            if (snapshotNew && updated != null) updated();
            if (snapshotNew) { opsFrom = DateTime.Now; opsDue = opsFrom.AddSeconds(12); }
            GearOpsFallback();
        }
        catch (Exception error) { Log("⚠ 状态检查出错：" + error.Message); }
    }

    // 新快照来了 12 秒，页面还没重新同步强化 / 精炼 / 分解清单（窗口最小化、锁屏时页面会变慢甚至停住）：后台用 node 算同一份再同步。
    // 游戏里的「每日分解」最多等 90 秒。没同步过清单（文件不在）的不管；页面之后醒来会照常再同步一次，内容一样
    DateTime opsFrom = DateTime.MinValue, opsDue = DateTime.MinValue;
    Process opsProcess;

    void GearOpsFallback()
    {
        if (opsDue == DateTime.MinValue || DateTime.Now < opsDue) return;
        opsDue = DateTime.MinValue;
        try
        {
            string file = Path.Combine(account, "gear-ops.json"), script = Path.Combine(Root, "tools", "gear-ops-sync.mjs"), node = NodeExe();
            if (!File.Exists(file) || File.GetLastWriteTime(file) >= opsFrom.AddSeconds(-3) || !File.Exists(script) || node == "") return;
            if (opsProcess != null && !opsProcess.HasExited) { opsDue = DateTime.Now.AddSeconds(4); return; }
            var info = NodeStartInfo(node, "\"" + script + "\"");
            info.WorkingDirectory = Root;
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var output = new StringBuilder();
            process.OutputDataReceived += (sender, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (sender, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.Exited += (sender, e) =>
            {
                try
                {
                    process.WaitForExit();
                    string text; lock (output) text = output.ToString().Trim();
                    int code = process.ExitCode;
                    SaveScriptLog("gear-ops-sync.log", "后台同步强化 / 精炼 / 分解清单结束，退出码 " + code, text);
                    Log((code == 0 ? "窗口 12 秒没同步清单（最小化或锁屏），改由后台：" : "⚠ 后台同步强化 / 精炼 / 分解清单出错（退出码 " + code + "）：") + ScriptLastLine(text, code) + (code == 0 ? "" : "。完整输出见 " + ScriptLogPath("gear-ops-sync.log")));
                }
                catch { }
            };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            opsProcess = process;
        }
        catch (Exception error) { Log("⚠ 后台同步强化 / 精炼 / 分解清单没能启动：" + error.Message); }
    }

    Dictionary<string, object> AppStatus(string afterText)
    {
        int after;
        int.TryParse(afterText, out after);
        object feedback = FeedbackStatus();   // 在 statusLock 外取：打包时持有 feedbackLock 再写日志，反过来拿锁会死锁
        object update = UpdateStatus(true);   // 同理：更新状态在 updateLock 里取
        lock (statusLock)
        {
            var result = new Dictionary<string, object>(lastStatus);
            result["ok"] = true;
            result["feedback"] = feedback;
            result["update"] = update;
            result["version"] = Program.AppVersion;
            result["soulDecider"] = soul == null ? null : Obj("ready", soul.Ready, "problem", soul.Problem, "tables", soul.HasTables, "info", soul.InfoFolder, "policies", soul.Policies());   // null = 没有自动打
            result["now"] = DateTime.Now.ToString("o");
            result["seq"] = logSeq;
            result["events"] = log.Where(entry => (int)entry[0] > after).Select(entry => Obj("seq", entry[0], "t", entry[1], "text", entry[2])).ToArray();
            return result;
        }
    }

    // ---- 本地装备锁：captures/account/gear-locks.json，{ instance: { uid, name, at, reason } }；第 3 批游戏插件据此拦截洗词条 / 分解 ----
    void Locks(Stream stream, Request request)
    {
        string file = Path.Combine(account, "gear-locks.json");
        lock (fileLock)
        {
            if (request.Method == "POST")
            {
                if (request.Body.Length > 2000000) { SendJson(stream, 413, Obj("ok", false, "error", "锁定表过大")); return; }
                Dictionary<string, object> locks;
                try { locks = Json.Deserialize<Dictionary<string, object>>(request.Text); }
                catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
                if (locks == null) { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
                Directory.CreateDirectory(account);
                WriteAtomic(file, Json.Serialize(locks));
                SendJson(stream, 200, Obj("ok", true, "count", locks.Count));
                return;
            }
            SendRawJson(stream, File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : "{}");
        }
    }

    // ---- MOD 设置：BepInEx/config/*.cfg 整份读写（解析、翻译、改值都在页面 bd2-modcfg.js 里做） ----
    // 游戏目录：游戏运行时取进程路径，平时取插件心跳 assistant-status.json 里记下的 gameDir；
    // 插件还没跑过（刚装好）时再查官方启动器的注册表 HKCU\SOFTWARE\Neowiz\BrownDust2Starter\<游戏编号>\path。
    string ResolveGameDir()
    {
        if (gameDir != "") return gameDir;
        string dir = Str(ReadJson(Path.Combine(account, "assistant-status.json")), "gameDir");
        if (dir == "" || !Directory.Exists(dir)) dir = StarterGameDir();
        if (dir != "" && Directory.Exists(dir)) gameDir = dir;
        return gameDir;
    }

    static string StarterGameDir()
    {
        try
        {
            using (var starter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Neowiz\BrownDust2Starter"))
            {
                if (starter == null) return "";
                foreach (string name in starter.GetSubKeyNames())
                    using (var key = starter.OpenSubKey(name))
                    {
                        string dir = key == null ? null : key.GetValue("path") as string;
                        if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "BrownDust II.exe"))) return dir;
                    }
            }
        }
        catch { }
        return "";
    }

    static bool GameRunning()
    {
        try { return Process.GetProcessesByName("BrownDust II").Length > 0; } catch { return false; }
    }

    static byte[] ReadShared(string path)
    {
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream())
        {
            file.CopyTo(memory);
            return memory.ToArray();
        }
    }

    static bool HasBom(byte[] bytes) { return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF; }

    static string Utf8Text(byte[] bytes)
    {
        return HasBom(bytes) ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.UTF8.GetString(bytes);
    }

    string ModCfgDir()
    {
        string dir = ResolveGameDir();
        if (dir == "") return "";
        string cfg = Path.Combine(dir, @"BepInEx\config");
        return Directory.Exists(cfg) ? cfg : "";
    }

    void ModCfg(Stream stream)
    {
        string cfgDir = ModCfgDir();
        if (cfgDir == "") { SendJson(stream, 200, Obj("ok", false, "error", "还不知道游戏目录：先启动一次游戏（插件连上后会记住）")); return; }
        var files = new List<object>();
        foreach (string file in Directory.GetFiles(cfgDir, "*.cfg").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try { files.Add(Obj("name", Path.GetFileName(file), "text", Utf8Text(ReadShared(file)), "mtime", File.GetLastWriteTimeUtc(file).Ticks.ToString())); }
            catch { }
        }
        // 上次游戏启动时加载了哪些插件（BepInEx 日志的 Loading [名称 版本] 行），页面据此标出「未加载」的残留配置
        List<string> loaded = null;
        string logAt = null;
        string logFile = Path.Combine(Path.GetDirectoryName(cfgDir), "LogOutput.log");
        try
        {
            if (File.Exists(logFile))
            {
                loaded = new List<string>();
                logAt = File.GetLastWriteTime(logFile).ToString("o");
                foreach (string line in Utf8Text(ReadShared(logFile)).Split('\n'))
                {
                    int at = line.IndexOf("] Loading [", StringComparison.Ordinal);
                    if (at < 0) continue;
                    string inner = line.Substring(at + 11).TrimEnd('\r', ' ');
                    if (inner.EndsWith("]")) inner = inner.Substring(0, inner.Length - 1);
                    int space = inner.LastIndexOf(' ');
                    loaded.Add(space > 0 ? inner.Substring(0, space) : inner);
                }
            }
        }
        catch { loaded = null; }
        SendJson(stream, 200, Obj("ok", true, "dir", cfgDir, "running", GameRunning(), "loaded", loaded, "logAt", logAt, "files", files));
    }

    // 只改已有的 .cfg；写前比对修改时间（游戏可能刚改写过），旧文件先备份到 captures/modcfg-backup（每个文件留最近 10 份）
    void SaveModCfg(Stream stream, Request request)
    {
        if (request.Body.Length > 2000000) { SendJson(stream, 413, Obj("ok", false, "error", "内容过大")); return; }
        Dictionary<string, object> body;
        try { body = Json.Deserialize<Dictionary<string, object>>(request.Text); }
        catch { SendJson(stream, 400, Obj("ok", false, "error", "JSON 无效")); return; }
        object textValue;
        string name = Str(body, "name"), mtime = Str(body, "mtime");
        string text = body != null && body.TryGetValue("text", out textValue) ? textValue as string : null;
        if (text == null || name == "" || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
        { SendJson(stream, 400, Obj("ok", false, "error", "文件名无效")); return; }
        string cfgDir = ModCfgDir();
        string file = cfgDir == "" ? "" : Path.Combine(cfgDir, name);
        if (file == "" || !File.Exists(file)) { SendJson(stream, 200, Obj("ok", false, "error", "找不到配置文件 " + name)); return; }
        lock (fileLock)
        {
            if (File.GetLastWriteTimeUtc(file).Ticks.ToString() != mtime)
            { SendJson(stream, 200, Obj("ok", false, "conflict", true, "error", name + " 刚被游戏改写过，已重新读取，请再改一次")); return; }
            byte[] old = ReadShared(file);
            string backupDir = Path.Combine(Root, "captures", "modcfg-backup");
            Directory.CreateDirectory(backupDir);
            string stem = Path.GetFileNameWithoutExtension(name);
            File.WriteAllBytes(Path.Combine(backupDir, stem + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".cfg"), old);
            foreach (string stale in Directory.GetFiles(backupDir, stem + ".*.cfg").OrderByDescending(f => f, StringComparer.Ordinal).Skip(10))
            {
                try { File.Delete(stale); } catch { }
            }
            string staging = file + ".srv.tmp";
            File.WriteAllText(staging, text, new UTF8Encoding(HasBom(old)));
            UpdateCore.ReplaceFile(staging, file, writeLog);
        }
        Post("已保存 MOD 设置：" + name);
        SendJson(stream, 200, Obj("ok", true, "mtime", File.GetLastWriteTimeUtc(file).Ticks.ToString(), "running", GameRunning()));
    }

    // ---- 打开本机目录 / 日志（只认固定目标） ----
    void Open(Stream stream, Request request)
    {
        string target = request.Param("target"), path = null;
        if (target == "feedback") { string error = RevealFeedback(request.Param("name")); SendJson(stream, 200, error == "" ? Obj("ok", true) : Obj("ok", false, "error", error)); return; }
        if (target == "account") path = account;
        else if (target == "guides") path = guides;
        else if (target == "gamelog" && gameDir != "") path = Path.Combine(gameDir, @"BepInEx\LogOutput.log");
        else if (target == "modcfg") path = ModCfgDir();
        else if (target == "modcfg-backup") path = Path.Combine(Root, "captures", "modcfg-backup");
        if (path == null || (!Directory.Exists(path) && !File.Exists(path))) { SendJson(stream, 200, Obj("ok", false, "error", target == "gamelog" ? "找不到游戏日志：先启动一次游戏" : "目标不存在")); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); SendJson(stream, 200, Obj("ok", true)); }
        catch (Exception error) { SendJson(stream, 200, Obj("ok", false, "error", error.Message)); }
    }
}
