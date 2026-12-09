using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BDNetwork;
using Google.Protobuf;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

// 一键日常（助手 0.4.0 起；0.4.1 随从奖励合并；0.4.2 分「已实现 / 未实现」、做过的自动跳过）：F7、F10「日常」页、格鲁菲终端「日常」页都能开始；像自动钓鱼一样替玩家把每日 / 每周 / 活动该点的都点完。
// 做法：按顺序调用游戏客户端自己的发送函数（和玩家点「全部领取」「扫荡」时同一个函数），不自造网络包、不伪造战斗结果；
//       每发一个请求就等服务器回应（统一旁观 NetworkManager.Send 的回调拿错误码），回应到了再发下一个，两次请求之间至少隔 0.6 秒。
// 安全线：绝不花钻石 / 付费货币，不抽卡，不买付费商品；商店只拿标价 0 的免费商品；扫荡只扫游戏本身允许扫荡的关；
//         断线 / 回标题、进入战斗、别的一键操作在跑时都停下；同一项服务器连续拒绝就跳过该项，累计 3 次拒绝整轮停下。
// 任务清单在 DailyTasks.cs；终端写 captures/account/daily-plan.json（开关）和 daily-run.json（开始一轮），
// 助手写 daily-status.json（每项状态 + 最近日志）和 daily.log。
public sealed partial class GearAssistant
{
    public static KeyCode DailyHotkey = KeyCode.F7;

    // ---------- 统一旁观游戏网络请求 ----------
    sealed class NetReply { public string Kind; public int Error; public byte[] Data; public bool Ok; }
    static bool netWrap;                 // 一键日常执行中 / 录制中才包一层回调
    static bool netRecord;               // 录制：把玩家自己点出来的请求名记进 daily.log，方便核对游戏流程
    static string netWaitKind;           // 正在等的请求类名，例如 "MailOpenRequest"
    static NetReply netReply;            // 等到的回应
    static bool netArmed;                // DailySend 调用游戏函数期间：记下游戏这一步实际发出的第一个请求
    static string netSentKind;           // 那个请求的类名；游戏函数自己判断条件不满足时不发，这里就是 null
    static bool netSentBare;             // 游戏发这个请求时没挂回调（不等回应）
    // DailySendAll：一个游戏函数连发好几个请求（例如点随从一次领派遣 + 末日之书 + 恶魔城）时，全部记下并逐个等回应
    static bool netCollect;              // 收集中：armed 期间发出的请求进 netAllSent，之后游戏自己接着发的进 netAllExtra（只记日志）
    static readonly List<string> netAllSent = new List<string>();
    static readonly List<string> netAllExtra = new List<string>();
    static readonly Dictionary<string, NetReply> netAllReplies = new Dictionary<string, NetReply>();
    static float netAllLastExtra;
    static readonly List<string> netTrace = new List<string>();
    static string netTraceLogPath;       // R6：记录到的请求名即时追加进 daily.log（以前要关掉开关才写）
    string dailyHook = "";

    void InitDaily(string folder)
    {
        dailyPlanPath = Path.Combine(folder, "daily-plan.json");
        dailyRunPath = Path.Combine(folder, "daily-run.json");
        dailyStatusPath = Path.Combine(folder, "daily-status.json");
        dailyLogPath = Path.Combine(folder, "daily.log");
        dailyDonePath = Path.Combine(folder, "daily-done.json");
        netTraceLogPath = dailyLogPath;
        friendshipPath = Path.Combine(folder, "friendship.json");
        InitGacha(folder);   // 招募记录（GachaLog.cs，助手 0.5.5）
        try
        {
            var send = typeof(NetworkManager).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Single(m => m.Name == "Send" && m.GetParameters().Length == 6 && m.GetParameters()[0].ParameterType == typeof(IMessage));
            new Harmony("local.browndust.daily").Patch(send, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnNetSend", Any)));
        }
        catch (Exception error)
        {
            dailyHook = "一键日常不可用（游戏更新后要重新核对 NetworkManager.Send）：" + error.Message;
            log.LogWarning(dailyHook);
        }
        dailyTasks = BuildDailyTasks();
        LoadDailyDone();
        // 启动时已经存在的 daily-run.json 只记下编号不执行（防止重开游戏把旧的「开始」又跑一遍），1 分钟内写的除外
        try
        {
            if (File.Exists(dailyRunPath))
            {
                var run = JObject.Parse(File.ReadAllText(dailyRunPath));
                DateTime at;
                bool fresh = DateTime.TryParse((string)run["at"], out at) && (DateTime.UtcNow - at.ToUniversalTime()).TotalSeconds < 60;
                if (!fresh) dailyNonce = (string)run["nonce"] ?? "";
            }
        }
        catch { }
    }

    // 游戏发每个请求都经过这里：只在一键日常执行 / 录制时把回调包一层，记下请求名、错误码和回应数据，然后原样交还游戏处理
    static void OnNetSend(IMessage __0, ref ὢὥὪὩὡὩὬὫὨὯὮ __1)
    {
        try
        {
            if (!netWrap || __0 == null) return;
            string kind = __0.GetType().Name;
            if (netArmed && netSentKind == null)
            {
                netSentKind = kind;
                netSentBare = __1 == null;
                if (!netSentBare) netWaitKind = kind;
            }
            if (netCollect)
            {
                if (netArmed) { if (__1 != null && !netAllSent.Contains(kind)) netAllSent.Add(kind); }
                else { netAllExtra.Add(kind + (__1 == null ? "（不等回应）" : "")); netAllLastExtra = Time.realtimeSinceStartup; }
            }
            if (netRecord) NetTrace("→ " + kind + (__1 == null ? "（不等回应）" : ""));
            if (__1 == null) return;
            var original = __1;
            __1 = delegate(byte[] data, int code, int error)
            {
                bool ok = false;
                try { ok = original(data, code, error); return ok; }
                finally { NetSeen(kind, data, error, ok); } // 游戏自己的回应处理抛异常也照样记下，异常原样往上抛
            };
        }
        catch { }
    }

    static void NetSeen(string kind, byte[] data, int error, bool ok)
    {
        try
        {
            if (netRecord) NetTrace("← " + kind + (error > 0 ? " 错误 " + error : ""));
            if (netWaitKind != null && kind == netWaitKind && netReply == null)
                netReply = new NetReply { Kind = kind, Error = error, Data = data, Ok = ok && error <= 0 };
            if (netCollect && netAllSent.Contains(kind) && !netAllReplies.ContainsKey(kind))
                netAllReplies[kind] = new NetReply { Kind = kind, Error = error, Data = data, Ok = ok && error <= 0 };
        }
        catch { }
    }

    static void NetTrace(string text)
    {
        lock (netTrace)
        {
            netTrace.Add(DateTime.Now.ToString("HH:mm:ss") + " " + text);
            if (netTrace.Count > 200) netTrace.RemoveAt(0);
        }
        try { if (netTraceLogPath != null) File.AppendAllText(netTraceLogPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " 一键日常：请求 " + text + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
    }

    // ---------- 任务 ----------
    // State：""= 还没跑，run = 进行中，done = 做了，already = 已经做过（查过游戏状态，自动跳过），none = 没有可做的，
    //        skip = 关着 / 这轮没选 / 已停止，fail = 出错或服务器拒绝
    sealed class DailyTask
    {
        public string Id, Group, Name, Desc;
        public Func<DailyTask, IEnumerator> Run;
        public bool Spends;               // 会花行动力 / 门票（扫荡类）：终端里单独标出来
        public bool Ready;                // 已实现：按用户要求做好的（助手 0.6.0 起全部是）；false 只给以后临时挂上的试验项
        public bool Untested;             // 新做 · 待测试：0.6.0 新做或改过、还没实机跑过的（12-09 起终端 / F10 都不再单独列，和已实现合成「日常项目」）
        public bool DefaultOn = true;     // 默认开关（与分类无关：花行动力 / 门票、要真打、要玩家决定的默认关）
        public bool Enabled = true;
        public bool Hidden;               // 不列在终端 / F10（0.6.12，「活动收尾」并入「领取奖励和代币」）：开关跟着主项，见 FollowHiddenTasks；仍在清单里按顺序执行
        public string LastAt = "", LastResult = "";  // 上次真正做了（state = done）的时间和结果，存在 daily-done.json，跨重开游戏保留
        public string State = "", Result = "";
        public string Alert = "";         // 这轮要特别提醒的（免费招募出彩 / UR）：F10 和终端用醒目颜色单独一行
        public string Live = "";          // 正在做时的实时进度（如后台战斗第几场、预计几点结束）：只在 State = run 时显示，不当结果
        public int Done;                  // 这轮做了几次 / 领了几份
        public int Rejects;
    }

    string dailyPlanPath, dailyRunPath, dailyStatusPath, dailyLogPath, dailyDonePath;

    // 每项上次真正做了的时间和结果（daily-done.json：{ 编号: { at, result } }）。只用来显示「上次 …」，跳不跳过看游戏自己的状态
    void LoadDailyDone()
    {
        try
        {
            if (!File.Exists(dailyDonePath)) return;
            var data = JObject.Parse(File.ReadAllText(dailyDonePath));
            foreach (var task in dailyTasks)
            {
                var item = data[task.Id] as JObject;
                if (item == null) continue;
                task.LastAt = DoneAtText(item["at"]);
                task.LastResult = (string)item["result"] ?? "";
            }
        }
        catch (Exception error) { log.LogWarning("读 daily-done.json 失败：" + error.Message); }
    }

    void RememberDailyDone(DailyTask task)
    {
        task.LastAt = DateTime.Now.ToString("o");
        task.LastResult = task.Result;
        try
        {
            var data = new JObject();
            foreach (var t in dailyTasks)
                if (t.LastAt != "") data[t.Id] = J("at", t.LastAt, "result", t.LastResult);
            WriteAtomic(dailyDonePath, data.ToString());
        }
        catch (Exception error) { log.LogWarning("写 daily-done.json 失败：" + error.Message); }
    }

    // daily-done.json 的时间统一成带时区的 ISO 串。JObject.Parse 会把 ISO 日期读成 Date 值，
    // 直接 (string) 会变成「12/03/2026 15:38:09」丢了时区，之后再当 UTC 换算就多出 8 小时（助手 0.5.0 前的旧文件就是这样存的）
    static string DoneAtText(Newtonsoft.Json.Linq.JToken token)
    {
        if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return "";
        if (token.Type == Newtonsoft.Json.Linq.JTokenType.Date)
        {
            DateTime d = (DateTime)token;
            return (d.Kind == DateTimeKind.Utc ? d.ToLocalTime() : d).ToString("o");
        }
        string text = (string)token ?? "";
        DateTime at;
        if (DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out at))
            return (at.Kind == DateTimeKind.Utc ? at.ToLocalTime() : DateTime.SpecifyKind(at, DateTimeKind.Local)).ToString("o");
        return text;
    }

    // 「上次 12-03 14:20 领了：…」；没做过返回空串
    static string LastDoneText(DailyTask task)
    {
        DateTime at;
        if (task.LastAt == "" || !DateTime.TryParse(task.LastAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out at)) return "";
        if (at.Kind == DateTimeKind.Utc) at = at.ToLocalTime();   // 不带时区的按本地时间
        return "上次 " + at.ToString("MM-dd HH:mm") + "：" + task.LastResult;
    }
    DateTime dailyPlanStamp, dailyRunStamp;
    string dailyNonce = "";
    List<DailyTask> dailyTasks = new List<DailyTask>();
    // 终端「顺序」（daily-plan.json 的 order，0.6.11）：列出的按列的先后，没列的按默认顺序接在后面；null = 默认顺序
    List<string> dailyOrder;
    string[] dailyDefaultIds = new string[0];

    // 把 dailyTasks 按 dailyOrder 排（只改顺序，不动开关和状态）
    // 本插件 DLL 的 SHA256 前 16 位（算一次）；算不出来就是空串
    static string dailyBuild;
    static string DailyBuildHash()
    {
        if (dailyBuild != null) return dailyBuild;
        try
        {
            string path = System.Reflection.Assembly.GetExecutingAssembly().Location;
            using (var stream = File.OpenRead(path))
            using (var sha = System.Security.Cryptography.SHA256.Create())
                dailyBuild = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").Substring(0, 16);
        }
        catch { dailyBuild = ""; }
        return dailyBuild;
    }

    // 隐藏项跟着主项（0.6.12）：「活动收尾」（eventwrap，仍排在邮件后面）的开关 = 「领取奖励和代币」（eventmission）的开关；
    // 「自动打补打」（battlewrap）= 镜中之战 / 黄金竞技场自动打有一个开着就开（它自己再看各主项这轮跑没跑）
    void FollowHiddenTasks()
    {
        var main = dailyTasks.FirstOrDefault(task => task.Id == "eventmission");
        var wrap = dailyTasks.FirstOrDefault(task => task.Id == "eventwrap");
        if (main != null && wrap != null) wrap.Enabled = main.Enabled;
        var battleWrap = dailyTasks.FirstOrDefault(task => task.Id == "battlewrap");
        if (battleWrap != null) battleWrap.Enabled = dailyTasks.Any(task => (task.Id == "pvpauto" || task.Id == "colosseumauto") && task.Enabled);
    }

    // 没列进 order 的项（存顺序之后助手新加的，例如「自动打补打」）接在默认顺序里它前面最近一个已列出的项后面，
    // 不再一律排到最后（排到「今天还剩」后面就晚了）；默认顺序里它前面一个都没列的排最前，不在默认清单里的排最后
    static double DailyOrderRank(string id, List<string> saved, string[] defaults)
    {
        int at = saved.IndexOf(id);
        if (at >= 0) return at;
        int def = Array.IndexOf(defaults, id);
        if (def < 0) return saved.Count + 0.5;
        for (int i = def - 1; i >= 0; i--)
        {
            int anchor = saved.IndexOf(defaults[i]);
            if (anchor >= 0) return anchor + 0.5 + def * 0.0001;
        }
        return -1 + def * 0.0001;
    }

    void ApplyDailyOrder()
    {
        var saved = dailyOrder ?? new List<string>();
        var defaults = dailyDefaultIds ?? new string[0];
        var sorted = dailyTasks.OrderBy(task => DailyOrderRank(task.Id, saved, defaults)).ToList();
        dailyTasks.Clear();
        dailyTasks.AddRange(sorted);
    }
    JObject dailyOptions = new JObject();
    bool dailyRunning;
    bool dailyStopAsked;
    DailyTask dailyCurrent;
    string dailyStatus = "";
    int dailyLevel;                       // 0 好 1 提醒 2 坏
    int dailyRejects;
    DateTime dailyStartedAt, dailyEndedAt;
    float nextDailyStatus, dailyLastSend;
    readonly List<string> dailyRecent = new List<string>();
    NetReply dailyReply;                  // 上一个 Send 等到的回应；超时为 null

    public bool DailyRunning { get { return dailyRunning; } }

    void DailyLog(string text)
    {
        log.LogInfo("一键日常：" + text);
        dailyRecent.Add(DateTime.Now.ToString("HH:mm:ss") + " " + text);
        if (dailyRecent.Count > 40) dailyRecent.RemoveAt(0);
        try { File.AppendAllText(dailyLogPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + text + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
    }

    // 不能开始 / 必须停下的原因；空串 = 可以
    string DailyBlock()
    {
        if (dailyHook != "") return dailyHook;
        if (!gameReady) return "游戏数据没载入（断线或在标题画面）";
        // 等后台自动战斗结果时（镜中之战 / 竞技场，DailyBattle.cs）不管「正在战斗」：后台战斗在服务器上打，和玩家在看哪个界面无关。
        // 12-06 实机：36/37 时玩家进镜中之战界面看了一眼（BattlePlayManager 激活），一键日常被当成「正在战斗」停下，最后一场没收尾
        if (inBattle && !dailyBattleBusy) return "正在战斗";
        // 一键日常自己发起的装备精炼 / 分解（DailyGear.cs）在跑时不算阻塞
        if (opsMode != 0 && !dailyGearBusy) return "一键升级 / 精炼 / 分解正在执行";
        if (sendQueue != null || doomQueue != null) return "一键穿戴正在执行";
        if (verifyKind != 0 && !dailyGearBusy) return "正在向服务器回读核对";
        return "";
    }

    public void ToggleDaily()
    {
        if (dailyRunning) { dailyStopAsked = true; DailyLog("玩家要求停止，做完当前这一步就停"); return; }
        StartDaily(null, "F7 / 面板按钮");
    }

    void StartDaily(HashSet<string> only, string from)
    {
        if (dailyRunning) return;
        string block = DailyBlock();
        if (block != "") { dailyStatus = "没开始：" + block; dailyLevel = 1; DailyLog(dailyStatus); return; }
        // only = 单项执行（终端 / F10 每项的「执行」按钮）：玩家点名要做的，关着的也做；其他项的上次结果原样留着
        FollowHiddenTasks();
        var list = dailyTasks.Where(task => only == null ? task.Enabled : only.Contains(task.Id)).ToList();
        if (list.Count == 0) { dailyStatus = only == null ? "没开始：所有项目都关着" : "没开始：助手清单里没有这一项"; dailyLevel = 1; return; }
        foreach (var task in only == null ? dailyTasks : list) { task.State = ""; task.Result = ""; task.Alert = ""; task.Live = ""; task.Done = 0; task.Rejects = 0; }
        if (only == null) foreach (var task in dailyTasks) if (!list.Contains(task)) { task.State = "skip"; task.Result = task.Enabled ? "这轮没选" : "已关闭"; }
        dailyRunning = true;
        dailyStopAsked = false;
        dailyRejects = 0;
        dailyLevel = 0;
        dailyStartedAt = DateTime.Now;
        netWrap = true;
        DailyLog("开始（" + from + "）：" + (only == null ? list.Count + " 项" : "只做 " + string.Join("、", list.Select(task => task.Name).ToArray())));
        dailyStatus = "进行中…";
        StartCoroutine(DailyDriver(list));
    }

    IEnumerator DailyDriver(List<DailyTask> list)
    {
        foreach (var task in list)
        {
            if (dailyStopAsked) { task.State = "skip"; task.Result = "已停止"; continue; }
            string block = DailyBlock();
            if (block != "") { DailyEnd("已停止：" + block, 1); yield break; }
            dailyCurrent = task;
            task.State = "run";
            dailyStatus = "正在做：" + task.Name;
            IEnumerator body = null;
            try { body = task.Run(task); }
            catch (Exception error) { DailyFail(task, error); }
            // 任务里 yield return 另一个 IEnumerator（DailySend、WaitForSecondsRealtime）时就地展开，异常都在这里接住
            var stack = new Stack<IEnumerator>();
            if (body != null) stack.Push(body);
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                bool more;
                try { more = top.MoveNext(); }
                catch (Exception error) { DailyFail(task, error); break; }
                if (!more) { stack.Pop(); continue; }
                var inner = top.Current as IEnumerator;
                if (inner != null) { stack.Push(inner); continue; }
                yield return top.Current;
                block = DailyBlock();
                if (block != "")
                {
                    task.State = "fail";
                    task.Result = "中途停下：" + block;
                    if (dailyBattleBusy)
                    {
                        // 后台战斗不会因为助手停下而停：写明它还在服务器上继续、停下时打到哪
                        task.Result += "；后台战斗不受影响，还在服务器上继续" + (task.Live != "" ? "（停下时：" + task.Live + "）" : "") + "，去大厅横幅看结果";
                        dailyBattleBusy = false;
                    }
                    task.Live = "";
                    DailyEnd("已停止：" + block, 1);
                    yield break;
                }
                if (dailyRejects >= 3) break;
            }
            task.Live = "";
            if (task.State == "run") { task.State = task.Done > 0 ? "done" : "none"; if (task.Result == "") task.Result = task.Done > 0 ? "完成" : "没有可做的"; }
            if (task.State == "done") RememberDailyDone(task);
            DailyLog(task.Name + "：" + task.Result);
            if (dailyRejects >= 3) { DailyEnd("服务器累计拒绝 3 次，整轮停下（看 daily.log）", 2); yield break; }
            yield return new WaitForSecondsRealtime(0.4f);
        }
        int done = list.Count(task => task.State == "done"), already = list.Count(task => task.State == "already"), failed = list.Count(task => task.State == "fail");
        DailyEnd((dailyStopAsked ? "已停止" : "这一轮做完了") + "：完成 " + done + " 项" + (already > 0 ? "，已做过跳过 " + already + " 项" : "") + (failed > 0 ? "，失败 " + failed + " 项" : ""), failed > 0 ? 1 : 0);
    }

    void DailyFail(DailyTask task, Exception error)
    {
        var inner = error.InnerException ?? error;
        task.State = "fail";
        task.Result = "出错：" + inner.Message;
        log.LogError(inner);
    }

    void DailyEnd(string message, int level)
    {
        dailyRunning = false;
        if (dailyGearBusy && opsMode != 0) OpsFinish("一键日常已结束，日常里的装备处理一并停下");
        dailyGearBusy = false;
        dailyCurrent = null;
        netWrap = netRecord;
        netWaitKind = null;
        netArmed = false;
        netCollect = false;
        dailyStatus = message;
        dailyLevel = level;
        dailyEndedAt = DateTime.Now;
        DailyLog(message);
        nextDailyStatus = 0f;
        friendshipDirty = true;   // 咨询、领奖都可能改了好感，下一帧重算 friendship.json
        gachaDirty = true;        // 每日免费招募不经过招募界面：跑完同步一次招募记录
    }

    // 调用一个游戏函数（call），记下它实际发出的第一个请求并等回应（20 秒超时，两次请求至少隔 0.6 秒）。
    // 游戏函数自己判断条件不满足没发请求时 dailySent = false；结果放在 dailyReply（超时为 null）。
    // soft = 「可能本来就没东西可领」的请求：服务器拒绝只记日志，不算失败、不计入整轮 3 次拒绝。
    bool dailySent;
    IEnumerator DailySend(DailyTask task, string what, Action call, bool soft = false)
    {
        float gap = 0.6f - (Time.realtimeSinceStartup - dailyLastSend);
        if (gap > 0f) yield return new WaitForSecondsRealtime(gap);
        dailyReply = null;
        dailySent = false;
        netReply = null;
        netWaitKind = null;
        netSentKind = null;
        netSentBare = false;
        netArmed = true;
        try { call(); }
        finally { netArmed = false; }
        string kind = netSentKind;
        // R6：游戏没发请求时不算一次发送，下一个请求不必再等 0.6 秒
        if (kind == null) { DailyLog(task.Name + "：" + what + "——游戏没发请求（条件不满足）"); yield break; }
        dailyLastSend = Time.realtimeSinceStartup;
        dailySent = true;
        if (netSentBare)
        {
            yield return new WaitForSecondsRealtime(1.5f);
            dailyReply = new NetReply { Kind = kind, Ok = true };
            yield break;
        }
        float start = Time.realtimeSinceStartup;
        while (netReply == null && Time.realtimeSinceStartup - start < 20f) yield return null;
        dailyReply = netReply;
        netWaitKind = null;
        netReply = null;
        if (dailyReply == null)
        {
            DailyLog(task.Name + "：" + what + "——服务器 20 秒没回应（" + kind + "）");
            if (soft) yield break;
            task.State = "fail"; task.Result = "服务器 20 秒没回应（" + what + "）"; dailyRejects++;
        }
        else if (!dailyReply.Ok)
        {
            task.Rejects++;
            DailyLog(task.Name + "：" + what + "——服务器拒绝（" + kind + " 错误 " + dailyReply.Error + "）" + (soft ? "，多半是没有可领的，跳过" : ""));
            if (soft) { if (task.Done == 0) task.Result = "服务器说没有可领的（错误 " + dailyReply.Error + "）"; yield break; }
            dailyRejects++; task.State = "fail"; task.Result = "服务器拒绝（" + what + "，错误 " + dailyReply.Error + "）";
        }
    }

    bool DailyOk() { return dailyReply != null && dailyReply.Ok; }

    // 调用一个会连发几个请求的游戏函数：记下它同步发出的全部请求，逐个等回应（合计 20 秒），
    // 再等游戏在回应里自己接着发的请求（例如领完派遣后按游戏设置自动再派遣）停下来，最多 8 秒。
    // 结果：dailyAllSent（请求类名，按发送顺序）、dailyAllReplies（类名 → 回应，超时的没有）、dailyAllExtra（游戏随后自己发的）。
    List<string> dailyAllSent = new List<string>();
    List<string> dailyAllExtra = new List<string>();
    Dictionary<string, NetReply> dailyAllReplies = new Dictionary<string, NetReply>();
    IEnumerator DailySendAll(DailyTask task, string what, Action call)
    {
        float gap = 0.6f - (Time.realtimeSinceStartup - dailyLastSend);
        if (gap > 0f) yield return new WaitForSecondsRealtime(gap);
        netAllSent.Clear(); netAllExtra.Clear(); netAllReplies.Clear();
        netAllLastExtra = 0f;
        netReply = null; netWaitKind = null; netSentKind = null; netSentBare = false;
        netCollect = true;
        netArmed = true;
        try { call(); }
        finally { netArmed = false; netWaitKind = null; }
        dailyLastSend = Time.realtimeSinceStartup;
        dailyAllSent = new List<string>(netAllSent);
        DailyLog(task.Name + "：" + what + "——游戏发了 " + (dailyAllSent.Count == 0 ? "0 个请求（条件不满足）" : dailyAllSent.Count + " 个：" + string.Join("、", dailyAllSent.ToArray())));
        float start = Time.realtimeSinceStartup;
        while (dailyAllSent.Count > 0 && netAllReplies.Count < dailyAllSent.Count && Time.realtimeSinceStartup - start < 20f) yield return null;
        float settle = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - settle < 8f)
        {
            float last = Math.Max(netAllLastExtra, settle);
            if (Time.realtimeSinceStartup - last >= 1.5f) break;
            yield return null;
        }
        netCollect = false;
        dailyAllReplies = new Dictionary<string, NetReply>(netAllReplies);
        dailyAllExtra = new List<string>(netAllExtra);
        foreach (string kind in dailyAllSent)
        {
            NetReply reply;
            if (!dailyAllReplies.TryGetValue(kind, out reply)) DailyLog(task.Name + "：" + kind + "——服务器 20 秒没回应");
            else DailyLog(task.Name + "：" + kind + "——" + (reply.Ok ? "成功" : "服务器拒绝（错误 " + reply.Error + "）"));
        }
        if (dailyAllExtra.Count > 0) DailyLog(task.Name + "：游戏随后自己又发了 " + dailyAllExtra.Count + " 个请求：" + string.Join("、", dailyAllExtra.ToArray()));
    }

    // 游戏发送函数：类名 + 方法名 + 参数个数唯一确定（混淆名，游戏更新后要重新核对）
    static readonly Dictionary<string, MethodInfo> dailyMethods = new Dictionary<string, MethodInfo>();
    static MethodInfo GameMethod(string type, string name, int count)
    {
        string key = type + ":" + name + ":" + count;
        MethodInfo method;
        if (dailyMethods.TryGetValue(key, out method)) return method;
        method = AccountSnapshot.Client.GetType(type, true).GetMethods(Any).Single(m => m.Name == name && m.GetParameters().Length == count);
        dailyMethods[key] = method;
        return method;
    }

    static object GameCall(string type, string name, params object[] args)
    {
        return GameMethod(type, name, args.Length).Invoke(null, args);
    }

    // 静态字段 / 属性（缓存）
    static object GameStatic(string type, string name)
    {
        var t = AccountSnapshot.Client.GetType(type, true);
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var property = t.GetProperty(name, flags);
        if (property != null) return property.GetValue(null, null);
        var field = t.GetField(name, flags);
        if (field != null) return field.GetValue(null);
        throw new MissingMemberException(type, name);
    }

    // 0.6.11：「活动小游戏」「活动兑换（箱子）」合成「活动兑换 / 小游戏」（eventspend）。旧计划的开关迁过来（终端页 migrateEventSpend 同一规则）：
    // 兑换的开关给合并项；小游戏的开关给选项 eventSpendGames（没设过才迁）
    static void MigrateEventSpend(HashSet<string> off, HashSet<string> on, JObject options)
    {
        string[] legacy = { "eventexchange", "eventgame" };
        if (!legacy.Any(id => off.Contains(id) || on.Contains(id))) return;
        if (!off.Contains("eventspend") && !on.Contains("eventspend"))
        {
            if (off.Contains("eventexchange")) off.Add("eventspend");
            else if (on.Contains("eventexchange")) on.Add("eventspend");
        }
        if (options["eventSpendGames"] == null)
        {
            if (on.Contains("eventgame")) options["eventSpendGames"] = true;
            else if (off.Contains("eventgame")) options["eventSpendGames"] = false;
        }
        foreach (string id in legacy) { off.Remove(id); on.Remove(id); }
    }

    // ---------- 终端文件 ----------
    void PollDaily()
    {
        try
        {
            if (File.Exists(dailyPlanPath))
            {
                var stamp = File.GetLastWriteTimeUtc(dailyPlanPath);
                if (stamp != dailyPlanStamp)
                {
                    var data = JObject.Parse(File.ReadAllText(dailyPlanPath));
                    if ((string)data["kind"] != "daily-plan") throw new Exception("不是一键日常设置");
                    var off = new HashSet<string>(((data["off"] as JArray) ?? new JArray()).Select(token => (string)token));
                    var on = new HashSet<string>(((data["on"] as JArray) ?? new JArray()).Select(token => (string)token));
                    var options = (data["options"] as JObject) ?? new JObject();
                    MigrateEventSpend(off, on, options);
                    foreach (var task in dailyTasks) task.Enabled = off.Contains(task.Id) ? false : on.Contains(task.Id) ? true : task.DefaultOn;
                    FollowHiddenTasks();
                    dailyOptions = options;
                    var order = data["order"] as JArray;
                    dailyOrder = order == null ? null : order.Select(token => (string)token).Where(id => !string.IsNullOrEmpty(id)).ToList();
                    ApplyDailyOrder();
                    dailyPlanStamp = stamp;
                }
            }
        }
        catch (Exception error) { dailyStatus = "一键日常设置读取失败：" + error.Message; dailyLevel = 1; }
        try
        {
            if (File.Exists(dailyRunPath))
            {
                var stamp = File.GetLastWriteTimeUtc(dailyRunPath);
                if (stamp != dailyRunStamp)
                {
                    var data = JObject.Parse(File.ReadAllText(dailyRunPath));
                    dailyRunStamp = stamp;
                    string nonce = (string)data["nonce"] ?? "";
                    if ((string)data["kind"] == "daily-run" && nonce != "" && nonce != dailyNonce)
                    {
                        dailyNonce = nonce;
                        if ((string)data["action"] == "stop") { if (dailyRunning) { dailyStopAsked = true; DailyLog("终端要求停止"); } }
                        else
                        {
                            var only = data["only"] as JArray;
                            StartDaily(only == null ? null : new HashSet<string>(only.Select(token => (string)token)), "格鲁菲终端");
                        }
                    }
                }
            }
        }
        catch (Exception error) { dailyStatus = "一键日常开始指令读取失败：" + error.Message; dailyLevel = 1; }
    }

    int DailyOption(string key, int fallback)
    {
        try { var token = dailyOptions[key]; return token == null ? fallback : (int)token; } catch { return fallback; }
    }

    bool DailyFlag(string key, bool fallback)
    {
        try { var token = dailyOptions[key]; return token == null ? fallback : (bool)token; } catch { return fallback; }
    }

    void WriteDailyStatus()
    {
        try
        {
            var tasks = new JArray();
            foreach (var task in dailyTasks)
                tasks.Add(J("id", task.Id, "group", task.Group, "name", task.Name, "desc", task.Desc,
                    "spends", task.Spends, "ready", task.Ready, "untested", task.Untested, "hidden", task.Hidden, "defaultOn", task.DefaultOn, "enabled", task.Enabled, "state", task.State, "result", task.Result, "alert", task.Alert == "" ? null : task.Alert, "live", task.State == "run" && task.Live != "" ? task.Live : null, "done", task.Done,
                    "lastAt", task.LastAt == "" ? null : task.LastAt, "lastResult", task.LastResult));
            var data = J("kind", "daily-status", "at", DateTime.UtcNow.ToString("o"), "running", dailyRunning,
                "current", dailyCurrent == null ? null : dailyCurrent.Id, "status", dailyStatus, "level", dailyLevel, "block", DailyBlock(),
                "nonce", dailyNonce, "assistant", AssistantVersion, "options", dailyOptions, "battle", dailyBattleInfo,
                "startedAt", dailyStartedAt == DateTime.MinValue ? null : dailyStartedAt.ToUniversalTime().ToString("o"),
                "endedAt", dailyEndedAt == DateTime.MinValue ? null : dailyEndedAt.ToUniversalTime().ToString("o"),
                "build", DailyBuildHash() == "" ? null : DailyBuildHash(), // 0.6.12：本进程加载的插件 DLL 哈希前 16 位，终端据此判断是不是新版
                "tasks", tasks, "log", new JArray(dailyRecent.ToArray()),
                "remain", dailyRemain == null ? null : new JArray(dailyRemain.ToArray()),
                "remainAt", dailyRemainAt == DateTime.MinValue ? null : dailyRemainAt.ToUniversalTime().ToString("o"),
                // 活动一览（助手 0.6.4，DailyEvents.cs）：活动一览 / 活动收尾两项跑过才有
                "events", dailyEvents == null ? null : new JArray(dailyEvents.ToArray()),
                "eventsAt", dailyEventsAt == DateTime.MinValue ? null : dailyEventsAt.ToUniversalTime().ToString("o"));
            WriteAtomic(dailyStatusPath, data.ToString());
        }
        catch (Exception error) { if (!dailyStatusFailed) { dailyStatusFailed = true; log.LogWarning("写一键日常状态失败：" + error.Message); } }
    }
    bool dailyStatusFailed;

    // C# 5 没有索引初始化器：键值交替传入
    static JObject J(params object[] pairs)
    {
        var o = new JObject();
        for (int i = 0; i + 1 < pairs.Length; i += 2) o[(string)pairs[i]] = pairs[i + 1] == null ? JValue.CreateNull() : (pairs[i + 1] as JToken ?? JToken.FromObject(pairs[i + 1]));
        return o;
    }

    // 每帧：读终端文件（3 秒一次，跟着计划轮询）、写状态（运行中 1 秒一次，平时 5 秒一次）
    void TickDaily()
    {
        if (Time.realtimeSinceStartup >= nextDailyStatus)
        {
            nextDailyStatus = Time.realtimeSinceStartup + (dailyRunning ? 1f : 5f);
            WriteDailyStatus();
        }
    }
}

// F10「日常」页
public sealed partial class GearAssistant
{
    // ---------- 每一项：一张浅底小卡片 ----------
    // 第一行：[开 / 关 胶囊开关] 名字（花行动力的带黄色小字）……右侧状态小字 [▶ 执行]
    // 下面：结果拆开显示——「领了：A×1、B×2」变成一个个「名字 ×数量」小标签，地点 / 来源（冒号前）是一行灰色小字；
    //       拆不开的（精炼分数、分解件数、失败原因）照原文，失败红字；出彩 / UR 提醒粉紫色。
    void DrawDailyItem(DailyTask task)
    {
        GUIStyle box = task.State == "run" ? sItemRun : task.State == "fail" ? sItemBad : task.Alert != "" ? sItemAlert : sItem;
        float inner = Mathf.Max(260f, window.width - 90f);          // 卡片里能用的宽（减掉页边距、卡片内边距、滚动条）
        const float switchW = 46f, buttonW = 60f + 8f, chipW = 104f;
        float nameW = Mathf.Max(80f, inner - switchW - buttonW - chipW);
        float detailW = inner - switchW;

        GUILayout.BeginVertical(box ?? GUIStyle.none);
        GUILayout.BeginHorizontal();
        GUI.enabled = !dailyRunning;
        bool on = GUILayout.Toggle(task.Enabled, task.Enabled ? "开" : "关", sSwitch ?? GUI.skin.button);
        GUI.enabled = true;
        if (on != task.Enabled) task.Enabled = on;
        string name = task.Enabled ? task.Name : "<color=#a0a6b0>" + task.Name + "</color>";
        if (task.Spends) name += "  <size=11><color=#e6b450>花行动力 / 门票</color></size>";
        GUILayout.Label(name, sItemName ?? GUI.skin.label, GUILayout.Width(nameW));
        GUILayout.FlexibleSpace();
        Color chipColor;
        GUILayout.Label(StateChip(task, out chipColor), Chip(chipColor), GUILayout.Width(chipW));
        if (dailyRunning && task.State == "run")
        {
            // 正在做的这一项：按钮换成「中断」（和顶部「停止」/ F7 同一个停法；后台战斗会调游戏自己的取消）
            GUI.enabled = !dailyStopAsked;
            if (GUILayout.Button(dailyStopAsked ? "中断中" : "■ 中断", sMini ?? GUI.skin.button, GUILayout.Width(60f))) { dailyStopAsked = true; DailyLog("玩家在「" + task.Name + "」上点了中断"); }
        }
        else
        {
            GUI.enabled = !dailyRunning;
            if (GUILayout.Button("▶ 执行", sMini ?? GUI.skin.button, GUILayout.Width(60f))) StartDaily(new HashSet<string> { task.Id }, "F10 单项");
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        // 结果：本轮做了的看本轮结果；没做 / 跳过的看上次真正做了的结果
        string detail;
        Color detailColor = CText;
        if (task.State == "run") { detail = task.Live != "" ? task.Live : task.Result != "" ? task.Result : "正在做…"; detailColor = CAmber; }
        else if (task.State == "fail") { detail = task.Result; detailColor = CBad; }
        else if (task.State == "done") detail = task.Result;
        else if (task.State == "already" || task.State == "none") { detail = task.Result; detailColor = CMuted; }
        else detail = task.LastResult;
        if (!string.IsNullOrEmpty(detail) || task.Alert != "")
        {
            GUILayout.Space(3f);
            GUILayout.BeginHorizontal();
            GUILayout.Space(switchW);
            GUILayout.BeginVertical(GUILayout.Width(detailW));
            if (task.Alert != "") GUILayout.Label("★ " + task.Alert, Colored(CAlert, true));
            if (!string.IsNullOrEmpty(detail))
            {
                if (detailColor != CText) GUILayout.Label(detail, Colored(detailColor, false));
                else DrawResult(detail, detailW);
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }
        GUILayout.EndVertical();
        GUILayout.Space(5f);
    }

    static string StateChip(DailyTask task, out Color color)
    {
        color = CMuted;
        switch (task.State)
        {
            case "run": color = CAmber; return "● 进行中";
            case "done": color = CGood; return "● 完成";
            case "fail": color = CBad; return "● 失败";
            case "already": return "● 今天已做过";
            case "none": return "● 没有可做的";
            case "skip": return "● " + (task.Result != "" ? task.Result : "跳过");
        }
        DateTime at;
        if (task.LastAt != "" && DateTime.TryParse(task.LastAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out at))
        {
            if (at.Kind == DateTimeKind.Utc) at = at.ToLocalTime();
            return "上次 " + at.ToString("MM-dd HH:mm");
        }
        return "还没做过";
    }

    // 结果文字拆段：「；」分段，段里「：」前是来源（如「史莱姆王国·极难 ×15（米饭 −90）」「常客笔记领了」），
    // 后面「、」分开的每一样都是「名字×数量」就画成小标签，否则照原文
    sealed class ResultPart
    {
        public string Head = "", Text = "";
        public List<GUIContent> Pills = new List<GUIContent>();
    }
    static readonly Dictionary<string, List<ResultPart>> resultParts = new Dictionary<string, List<ResultPart>>();
    static readonly System.Text.RegularExpressions.Regex PillPattern = new System.Text.RegularExpressions.Regex(@"^(.+?)\s*×\s*([\d,]+)\s*(.*)$");

    static List<ResultPart> ParseResult(string text)
    {
        List<ResultPart> parts;
        if (resultParts.TryGetValue(text, out parts)) return parts;
        parts = new List<ResultPart>();
        foreach (var raw in text.Split('；'))
        {
            string segment = raw.Trim();
            if (segment == "") continue;
            var part = new ResultPart();
            string head = "", body = segment;
            int colon = segment.IndexOf('：');
            if (colon > 0 && colon < segment.Length - 1) { head = segment.Substring(0, colon).Trim(); body = segment.Substring(colon + 1); }
            // 「、」分开的多样（如「天赋派遣 6 队、恶魔城每日」「镜中之战（免费票 40）、…」）或单样「名字×数量」都画成标签；
            // 只有一样又不是「名字×数量」的（「服务器确认今天已领」「18 → 18 分」）照原文
            var pieces = body.Split('、').Select(piece => piece.Trim()).Where(piece => piece != "").ToList();
            var pills = new List<GUIContent>();
            string tail = "";
            foreach (var piece in pieces)
            {
                var match = PillPattern.Match(piece);
                if (!match.Success) { pills.Add(new GUIContent(piece)); continue; }
                long count;
                string number = long.TryParse(match.Groups[2].Value.Replace(",", ""), out count) ? count.ToString("N0") : match.Groups[2].Value;
                pills.Add(new GUIContent(match.Groups[1].Value.Trim() + "  <color=#e0a458><b>×" + number + "</b></color>"));
                string rest = match.Groups[3].Value.Trim();
                if (rest != "") tail += rest;
            }
            bool asPills = pieces.Count >= 2 || (pieces.Count == 1 && PillPattern.IsMatch(pieces[0]));
            if (asPills) { part.Head = head == "领了" ? "" : head; part.Pills = pills; part.Text = tail; }
            else part.Text = segment;
            parts.Add(part);
        }
        if (resultParts.Count > 400) resultParts.Clear();
        resultParts[text] = parts;
        return parts;
    }

    void DrawResult(string text, float width)
    {
        foreach (var part in ParseResult(text))
        {
            if (part.Head != "") GUILayout.Label(part.Head, Colored(CMuted, false));
            if (part.Pills.Count > 0) DrawPills(part.Pills, width);
            if (part.Text != "") GUILayout.Label(part.Text, Colored(part.Pills.Count > 0 ? CMuted : CText, false));
        }
    }

    // 小标签按宽度自动换行（IMGUI 没有流式布局：量每个标签的宽，放不下就另起一行）
    static void DrawPills(List<GUIContent> pills, float width)
    {
        var style = sPill ?? GUI.skin.box;
        float x = 0f;
        GUILayout.BeginHorizontal();
        foreach (var pill in pills)
        {
            float w = Mathf.Min(style.CalcSize(pill).x, width);
            float need = w + style.margin.right;
            if (x > 0f && x + need > width)
            {
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                x = 0f;
            }
            GUILayout.Label(pill, style, GUILayout.Width(w));
            x += need;
        }
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
    }

    // F10「项目」卡片的分组，与终端日常页（ui/view-daily.js 的 groupOf / SECTION_DEFS）相同：
    // 实现了的（Ready）不论待测试与否合成「日常项目」一组，没实现的另成一组；组内顺序就是 dailyTasks 的顺序
    // （ApplyDailyOrder 按终端存的 daily-plan.json order 排过），所以两边的先后一致。改分组时两边一起改（selftest 会核对）
    static readonly string[] DailySections = { "日常项目", "未实现" };

    void DrawDailyTab()
    {
        Card(dailyRunning ? sFocus : dailyLevel >= 2 ? sAlert : sCard, "一键日常", () =>
        {
            Heading("一键日常");
            string block = DailyBlock();
            GUI.enabled = dailyRunning || block == "";
            if (GUILayout.Button(dailyRunning ? (dailyStopAsked ? "正在停止…" : "停止（" + DailyHotkey + "）") : "开始一键日常（" + DailyHotkey + "）", dailyRunning ? GUI.skin.button : PrimaryButton()))
                ToggleDaily();
            GUI.enabled = true;
            if (!dailyRunning && block != "") GUILayout.Label("现在不能开始：" + block, Colored(CWarn, false));
            if (dailyStatus != "") GUILayout.Label(dailyStatus, Colored(dailyRunning ? CGood : dailyLevel >= 2 ? CBad : dailyLevel == 1 ? CWarn : Color.white, true));
            GUILayout.Label("按顺序调用游戏自己的「全部领取」「扫荡」等函数，不花钻石、不抽卡、不伪造战斗；断线、进战斗时自动停。各项开关在格鲁菲终端「日常」页改（这里勾选只管本次游戏）。", Colored(CMuted, false));
        });
        Card(sCard, "项目", () =>
        {
            Heading("项目");
            GUILayout.Label("左边胶囊是开关（这里改只管本次游戏）；「▶ 执行」只做这一项，关着的也做，用来单独测试。", Colored(CMuted, false));
            for (int section = 0; section < DailySections.Length; section++)
            {
                var rows = dailyTasks.Where(task => !task.Hidden && (section == 0) == task.Ready).ToList();
                if (rows.Count == 0) continue;
                GUILayout.Label(DailySections[section] + "  <size=12><color=#a0a6b0>" + rows.Count + " 项 · 开着 " + rows.Count(task => task.Enabled) + "</color></size>", sSection ?? Colored(CAmber, true));
                foreach (var task in rows) DrawDailyItem(task);
            }
        });
        Card(sCard, "好感", () =>
        {
            Heading("好感（咨询能不能涨）");
            if (friendshipError != "") GUILayout.Label(friendshipError, Colored(CBad, false));
            GUILayout.Label(friendshipSummary != "" ? friendshipSummary : "进游戏约 20 秒后统计一次，之后每 10 分钟一次", Colored(Color.white, false));
            GUI.enabled = !dailyRunning;
            if (GUILayout.Button("重新统计", GUILayout.Width(120f))) { friendshipDirty = true; nextFriendshipScan = 0f; }
            GUI.enabled = true;
            GUILayout.Label("名单在格鲁菲终端「日常」页「好感」卡片：按「还能涨 / 要觉醒角色 / 要服装潜能全开 / 已满级」分开列出。", Colored(CMuted, false));
        });
        DrawGachaCard();
        if (dailyRecent.Count > 0)
            Card(sCard, "日志", () =>
            {
                Heading("最近日志");
                for (int i = Math.Max(0, dailyRecent.Count - 12); i < dailyRecent.Count; i++) GUILayout.Label(dailyRecent[i], Colored(Color.white, false));
                GUILayout.Label("完整记录：captures/account/daily.log", Colored(CMuted, false));
            });
        Card(sCard, "记录游戏请求", () =>
        {
            Heading("记录游戏请求（核对用）");
            bool record = GUILayout.Toggle(netRecord, "记录游戏发出的请求名（手动点一遍某个功能，看游戏发了哪些请求，写进 daily.log）");
            if (record != netRecord)
            {
                netRecord = record;
                netWrap = record || dailyRunning;
                DailyLog(record ? "开始记录游戏请求" : "停止记录游戏请求");
                if (!record) lock (netTrace) netTrace.Clear();   // 每条请求在 NetTrace 里已即时写进 daily.log
            }
            if (netRecord)
            {
                List<string> lines;
                lock (netTrace) lines = netTrace.Skip(Math.Max(0, netTrace.Count - 15)).ToList();
                foreach (var line in lines) GUILayout.Label(line, Colored(Color.white, false));
            }
        });
    }
}
