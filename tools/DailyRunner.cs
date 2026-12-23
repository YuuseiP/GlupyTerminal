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
    static readonly List<string> netAllExtraErrors = new List<string>();   // 游戏自己接着发的请求里被服务器拒绝的（游戏会弹报错窗），只记日志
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
        DailyReportInit(folder);   // 报表 / 存活标记残留 / 失焦设置记录（DailyReport.cs）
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
    static void OnNetSend(IMessage __0, ref ὡὡὮὫὠὦὦὢὨὦὧ __1)
    {
        try
        {
            if (__0 != null) SoulAutoSent(__0.GetType().Name);   // 魂之盘自动打（SoulAuto.cs）：记下还没回应的请求
            if (!netWrap || __0 == null) return;
            string kind = __0.GetType().Name;
            if (kind == "ClientCustomLogRequest") return; // 客户端 2.41.12 新增的界面使用统计，凑满条数时随界面操作一起发出；不算日常的请求，原样放行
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
            if (netCollect && error > 0 && !netAllSent.Contains(kind)) netAllExtraErrors.Add(kind + "（错误 " + error + "）");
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
    int dailyPlanRev;   // 0.1.19：daily-plan.json 的版本号（终端和 F10 每写一次 +1），状态里报给终端，页面据此判断该不该重读 / 显示「同步中」

    // 0.1.19：F10 里拨开关也写回 daily-plan.json（与终端同一份计划、同一规则：只记与默认不同的项），终端下次拉状态就一致。
    // 读最新的文件再改（终端刚存的不会被冲掉），其余字段（options / order / tested）原样保留
    void SaveDailyToggle(DailyTask task)
    {
        try
        {
            FollowHiddenTasks();
            JObject plan = null;
            try { if (File.Exists(dailyPlanPath)) plan = JObject.Parse(File.ReadAllText(dailyPlanPath)); } catch { plan = null; }
            if (plan == null || (string)plan["kind"] != "daily-plan") plan = new JObject { { "kind", "daily-plan" } };
            var off = new List<string>(((plan["off"] as JArray) ?? new JArray()).Select(token => (string)token).Where(id => !string.IsNullOrEmpty(id)));
            var on = new List<string>(((plan["on"] as JArray) ?? new JArray()).Select(token => (string)token).Where(id => !string.IsNullOrEmpty(id)));
            off.Remove(task.Id); on.Remove(task.Id);
            if (task.Enabled != task.DefaultOn) (task.Enabled ? on : off).Add(task.Id);
            int rev = plan["rev"] != null && plan["rev"].Type == JTokenType.Integer ? (int)plan["rev"] : 0;
            rev = Math.Max(rev, dailyPlanRev) + 1;
            plan["off"] = new JArray(off.ToArray());
            plan["on"] = new JArray(on.ToArray());
            plan["rev"] = rev;
            plan["at"] = DateTime.UtcNow.ToString("o");
            plan["by"] = "F10";
            WriteAtomic(dailyPlanPath, plan.ToString());
            dailyPlanRev = rev;
            dailyPlanStamp = File.GetLastWriteTimeUtc(dailyPlanPath);   // 自己写的不再重读
            DailyLog("F10 里把「" + task.Name + "」" + (task.Enabled ? "打开" : "关闭") + "，已写回一键日常设置（终端同步显示）");
            nextDailyStatus = 0f;
        }
        catch (Exception error) { dailyStatus = "开关已改，但写回一键日常设置失败：" + error.Message + "（只管本次游戏）"; dailyLevel = 1; }
    }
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
        if (!TradeEnabled)
        {
            var tradeItem = dailyTasks.FirstOrDefault(task => task.Id == "trade");
            if (tradeItem != null) tradeItem.Enabled = false;
        }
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
        // 黄金竞技场（主人 12-22「隐藏或者排到最下面」）：关着沉到清单最后；开着固定跟在镜中之战后面做——
        // 不能真的最后才打，它在后台打的场数要赶在领任务奖励之前算进去。终端 view-daily.js orderTasks 同一规则
        var arena = sorted.FirstOrDefault(task => task.Id == "colosseumauto");
        if (arena != null)
        {
            sorted.Remove(arena);
            int mirror = arena.Enabled ? sorted.FindIndex(task => task.Id == "pvpauto") : -1;
            sorted.Insert(mirror >= 0 ? mirror + 1 : sorted.Count, arena);
        }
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
        DailyItemLogLine(text);
        if (dailyRecent.Count > 40) dailyRecent.RemoveAt(0);
        try { File.AppendAllText(dailyLogPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + text + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
    }

    const string BlockBattle = "正在战斗";

    // 不能开始 / 必须停下的原因；空串 = 可以
    string DailyBlock()
    {
        if (dailyHook != "") return dailyHook;
        if (NetLost()) return NetWhy();   // 断线窗开着（NetLost.cs）
        if (!gameReady) return "游戏数据没载入（断线或在标题画面）";
        // 「正在战斗」= BattlePlayManager 在（进镜中之战 / 竞技场界面也会激活它，12-06 实机误判过）。
        // 0.0.5 之后后台战斗交给单独的协程（DailyBattle.cs BgJobDriver），它不看这一条；
        // 一键日常自己遇到这一条时：有后台战斗在打就先暂停、离开后接着做（DailyDriver），没有就照旧整轮停下
        if (inBattle) return BlockBattle;
        // 一键日常自己发起的装备精炼 / 分解（DailyGear.cs）在跑时不算阻塞
        if (opsMode != 0 && !dailyGearBusy) return "一键升级 / 精炼 / 分解正在执行";
        if (sendQueue != null || doomQueue != null) return "一键穿戴正在执行";
        if (verifyKind != 0 && !dailyGearBusy) return "正在向服务器回读核对";
        if (SoulAutoRunning) return "魂之盘自动打正在进行";
        if (tradeRunning && tradeTask == null) return "跑商正在进行";   // TradeRunner.cs：F10 / 终端单独开的跑商
        if (craftRunning) return CraftPlanBlockText;   // F10「按锻造清单制作」在跑（DailyCraft.cs）：一键日常不能开始；放在最后，制作自己判断时去掉这一条
        return "";
    }

    // F7 / 面板「停止」：停下这一轮，连同后台战斗一起取消（和 0.6.8 起的「中断」一样）；没在跑就开始一轮
    public void ToggleDaily()
    {
        if (dailyRunning)
        {
            dailyStopAsked = true;
            DailyLog("玩家要求停止，做完当前这一步就停" + (BgAny() ? "；后台战斗一并取消" : ""));
            BgStopAll("玩家要求停止");
            return;
        }
        StartDaily(null, "F7 / 面板按钮");
    }

    // 这一轮是不是整轮（不是单项「执行」）：只有整轮才在领任务奖励前等后台战斗打完（单项是玩家点名要马上做的）
    bool dailyRunFull;
    // 要等后台战斗（镜中之战 / 黄金竞技场）打完才做的项：它们领 / 读的是战斗给的任务、成就、通行证进度，补打要打完才知道剩几张票
    static readonly string[] BattleAfterIds = { "mission", "achieve", "pass", "eventwrap", "battlewrap", "remain" };

    void StartDaily(HashSet<string> only, string from)
    {
        if (dailyRunning) return;
        string block = DailyBlock();
        if (block != "") { dailyStatus = "没开始：" + block; dailyLevel = 1; DailyLog(dailyStatus); return; }
        // only = 单项执行（终端 / F10 每项的「执行」按钮）：玩家点名要做的，关着的也做；其他项的上次结果原样留着
        FollowHiddenTasks();
        var list = dailyTasks.Where(task => only == null ? task.Enabled : only.Contains(task.Id)).ToList();
        if (!TradeEnabled && list.RemoveAll(task => task.Id == "trade") > 0)
        {
            TradeBlocked("一键日常 · " + from);
            DailyLog("跑商还没开放（" + from + "）");
            if (list.Count == 0) { dailyStatus = "没开始：跑商还没开放"; dailyLevel = 1; return; }
        }
        if (list.Count == 0) { dailyStatus = only == null ? "没开始：所有项目都关着" : "没开始：助手清单里没有这一项"; dailyLevel = 1; return; }
        // 上一轮开的后台战斗还在打的那几项（State = bg）原样留着，这一轮不重开、不清结果
        foreach (var task in only == null ? dailyTasks : list)
        {
            if (BgJobShown(task) != null) continue;
            task.State = ""; task.Result = ""; task.Alert = ""; task.Live = ""; task.Done = 0; task.Rejects = 0;
        }
        if (only == null) foreach (var task in dailyTasks) if (!list.Contains(task) && BgJobShown(task) == null) { task.State = "skip"; task.Result = task.Enabled ? "这轮没选" : "已关闭"; }
        dailyRunning = true;
        dailyRunFull = only == null;
        dailyStopAsked = false;
        dailyRejects = 0;
        dailyLevel = 0;
        dailyStartedAt = DateTime.Now;
        dailyRunList = list;
        DailyRunBegin(from);
        netWrap = true;
        DailyLog("开始（" + from + "）：" + (only == null ? list.Count + " 项" : "只做 " + string.Join("、", list.Select(task => task.Name).ToArray())));
        dailyStatus = "进行中…";
        StartCoroutine(DailyDriver(list));
    }

    IEnumerator DailyDriver(List<DailyTask> list)
    {
        foreach (var task in list)
        {
            if (BgJobShown(task) != null)
            {
                // 上一轮开的后台战斗还在打：不重开，接着让它在后台打（结果打完自己写回这一行）
                DailyLog(task.Name + "：上一轮开的后台战斗还在打，这轮不重开");
                continue;
            }
            if (dailyStopAsked) { task.State = "skip"; task.Result = "已停止"; continue; }
            string block = DailyBlock();
            if (block == BlockBattle && BgAny())
            {
                // 后台战斗在打时进了战斗 / PVP 界面：下一项先不开始，离开后接着做
                DailyLog("正在战斗（或在镜中之战 / 竞技场界面里），后台战斗还在打：一键日常先暂停，离开后接着做「" + task.Name + "」");
                while (block == BlockBattle && !dailyStopAsked)
                {
                    dailyStatus = "暂停：正在战斗或在 PVP 界面里，离开后接着做「" + task.Name + "」";
                    yield return new WaitForSecondsRealtime(1f);
                    block = DailyBlock();
                }
                if (dailyStopAsked) { task.State = "skip"; task.Result = "已停止"; continue; }
                if (block == "") DailyLog("离开了战斗 / PVP 界面，接着做");
            }
            if (block != "") { DailyEnd("已停止：" + block, 1); yield break; }
            dailyCurrent = task;
            task.State = "run";
            dailyStatus = "正在做：" + task.Name;
            DailyItemBegin(task);
            // 领任务奖励等要等后台战斗打完（只在整轮里等；这期间一键日常不发请求，玩家进战斗 / PVP 界面也照等）
            if (dailyRunFull && BgAny() && Array.IndexOf(BattleAfterIds, task.Id) >= 0)
            {
                DailyHoldBegin();
                DailyLog(task.Name + "：要等后台战斗打完再做（" + BgBriefAll() + "）");
                while (BgAny() && !dailyStopAsked)
                {
                    task.Live = "等后台战斗打完再做：" + BgBriefAll();
                    dailyStatus = "等后台战斗打完再做「" + task.Name + "」：" + BgBriefAll();
                    yield return new WaitForSecondsRealtime(1f);
                    block = DailyBlock();
                    if (block != "" && block != BlockBattle)
                    {
                        task.State = "skip"; task.Result = "没等到后台战斗打完：" + block; task.Live = "";
                        DailyEnd("已停止：" + block, 1);
                        yield break;
                    }
                }
                task.Live = "";
                DailyHoldEnd(true);
                if (dailyStopAsked) { task.State = "skip"; task.Result = "已停止"; DailyItemEnd(task); continue; }
                DailyLog(task.Name + "：后台战斗打完了，接着做");
                dailyStatus = "正在做：" + task.Name;
            }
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
                if (block != "" && tradeRunning && tradeTask == task)
                {
                    // 跑商项（TradeRunner.cs）自己会等战斗 / 剧情、出错会收尾（关界面、回卡带）：不在这里丢下它（冷审 M1）。
                    // 战斗交给它等；别的阻塞让它停下、收完尾再结束这一轮（最多再给 5 分钟）
                    if (block != BlockBattle && !tradeStopAsked) TradeStop("一键日常（" + block + "）");
                    if (block == BlockBattle) tradeDrainStart = 0f;   // 战斗交给跑商自己等，不计时
                    else if (tradeDrainStart <= 0f) tradeDrainStart = Time.realtimeSinceStartup;
                    if (tradeDrainStart <= 0f || Time.realtimeSinceStartup - tradeDrainStart < 300f) block = "";
                    else { TradeSay("一键日常等跑商收尾超过 5 分钟，丢下它"); MapStopWalk(); tradeRunning = TradeBusy = tradeForceStop = false; tradeStopAsked = false; tradeFinishing = false; tradeTask = null; craftWatch = false; tradeDrainStart = 0f; block = "跑商收尾超时"; }
                }
                else tradeDrainStart = 0f;
                if (block == BlockBattle && BgAny())
                {
                    // 后台战斗在打时进了战斗 / PVP 界面（玩家多半是去看战报）：先暂停，离开后从这一步接着做，不整轮停下
                    DailyLog("正在战斗（或在镜中之战 / 竞技场界面里），后台战斗还在打：一键日常先暂停在「" + task.Name + "」，离开后自动接着做");
                    DailyHoldBegin();
                    while (block == BlockBattle && !dailyStopAsked)
                    {
                        dailyStatus = "暂停：正在战斗或在 PVP 界面里，离开后接着做「" + task.Name + "」";
                        yield return new WaitForSecondsRealtime(1f);
                        block = DailyBlock();
                    }
                    DailyHoldEnd(false);
                    if (block == "") { DailyLog("离开了战斗 / PVP 界面，接着做「" + task.Name + "」"); dailyStatus = "正在做：" + task.Name; }
                }
                if (block != "")
                {
                    task.State = "fail";
                    task.Result = "中途停下：" + block;
                    task.Live = "";
                    // 这一项刚开打、还没转到后台的那一轮：转到后台接着盯（打完由协程写结果），不当失败
                    foreach (var job in bgJobs) if (job.Shown == task && !job.TopUp) { job.Detached = true; task.State = "bg"; task.Result = ""; }
                    DailyEnd("已停止：" + block, 1);
                    yield break;
                }
                if (dailyRejects >= 3) break;
            }
            NetUnlock(netDriverToken);
            if (task.State == "bg")
            {
                // 后台战斗已开打、转到后台盯着（DailyBattle.cs BgJobDriver）：这一行打完由它写结果和日志
                DailyItemEnd(task);
                yield return new WaitForSecondsRealtime(0.4f);
                continue;
            }
            task.Live = "";
            if (task.State == "run") { task.State = task.Done > 0 ? "done" : "none"; if (task.Result == "") task.Result = task.Done > 0 ? "完成" : "没有可做的"; }
            if (task.State == "done") RememberDailyDone(task);
            DailyLog(task.Name + "：" + task.Result);
            DailyItemEnd(task);
            if (dailyRejects >= 3) { DailyEnd("服务器累计拒绝 3 次，整轮停下（看 daily.log）", 2); yield break; }
            yield return new WaitForSecondsRealtime(0.4f);
        }
        int done = list.Count(task => task.State == "done"), already = list.Count(task => task.State == "already"), failed = list.Count(task => task.State == "fail");
        int background = list.Count(task => task.State == "bg");
        DailyEnd((dailyStopAsked ? "已停止" : "这一轮做完了") + "：完成 " + done + " 项" + (already > 0 ? "，已做过跳过 " + already + " 项" : "") + (failed > 0 ? "，失败 " + failed + " 项" : "")
            + (background > 0 ? "；还在后台打：" + BgBriefAll() + "，打完自动记结果" : ""), failed > 0 ? 1 : 0);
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
        DailyReportEnd(message, level);   // 摘要 / 报表 / 删存活标记（DailyReport.cs）
        if (dailyGearBusy && opsMode != 0) OpsFinish("一键日常已结束，日常里的装备处理一并停下");
        dailyGearBusy = false;
        dailyCurrent = null;
        // 网络记录：后台战斗协程还在用时不关、不清它正在等的请求
        NetUnlock(netDriverToken);
        NetWrapUpdate();
        if (netLockOwner == null)
        {
            netWaitKind = null;
            netArmed = false;
            netCollect = false;
        }
        dailyStatus = message;
        dailyLevel = level;
        dailyEndedAt = DateTime.Now;
        DailyLog(message);
        nextDailyStatus = 0f;
        friendshipDirty = true;   // 咨询、领奖都可能改了好感，下一帧重算 friendship.json
        gachaDirty = true;        // 每日免费招募不经过招募界面：跑完同步一次招募记录
    }

    // ---------- 网络通道锁（0.0.5 之后，后台战斗和一键日常并行） ----------
    // 一键日常和后台战斗协程共用一套请求记录（netArmed / netWaitKind / netReply / netCollect…），同一时间只能有一方在发、在等回应。
    // 持锁的一方：一键日常（netDriverToken，整轮共用一个）或某个后台战斗（BgJob）。持有者已经不在了（一键日常结束、后台战斗结束）的锁直接收回。
    static readonly object netDriverToken = new object();
    object netLockOwner;

    object NetOwner(DailyTask task)
    {
        foreach (var job in bgJobs) if (job.Work == task) return job;
        return netDriverToken;
    }

    bool NetOwnerAlive(object owner)
    {
        if (owner == null) return false;
        if (owner == netDriverToken) return dailyRunning;
        var job = owner as BgJob;
        return job != null && bgJobs.Contains(job);
    }

    // 别人正拿着锁（且还在）
    bool NetBusyFor(object owner)
    {
        return netLockOwner != null && netLockOwner != owner && NetOwnerAlive(netLockOwner);
    }

    IEnumerator NetLock(object owner)
    {
        while (NetBusyFor(owner)) yield return null;
        netLockOwner = owner;
    }

    void NetUnlock(object owner)
    {
        if (netLockOwner == owner) netLockOwner = null;
    }

    // 一键日常在跑、有后台战斗、或在录制请求名时都要包一层回调
    void NetWrapUpdate()
    {
        netWrap = netRecord || dailyRunning || BgAny();
    }

    // 一次请求的结果：后台战斗协程和一键日常可能同时在等，各存各的（DailySend 只在结束时同步写 dailySent / dailyReply）
    sealed class SendResult
    {
        public bool Sent;
        public NetReply Reply;
        public bool Ok { get { return Reply != null && Reply.Ok; } }
    }

    // 调用一个游戏函数（call），记下它实际发出的第一个请求并等回应（20 秒超时，两次请求至少隔 0.6 秒）。
    // 游戏函数自己判断条件不满足没发请求时 dailySent = false；结果放在 dailyReply（超时为 null）。
    // soft = 「可能本来就没东西可领」的请求：服务器拒绝只记日志，不算失败、不计入整轮 3 次拒绝。
    // dailySent / dailyReply 只在请求结束时同步写（调用方紧接着读，中间不会插进别的协程）；后台战斗协程用 DailySendCore 自己的结果，不碰它们。
    bool dailySent;
    IEnumerator DailySend(DailyTask task, string what, Action call, bool soft = false)
    {
        var result = new SendResult();
        yield return DailySendCore(task, what, call, soft, result);
        dailySent = result.Sent;
        dailyReply = result.Reply;
    }

    IEnumerator DailySendCore(DailyTask task, string what, Action call, bool soft, SendResult result)
    {
        object owner = NetOwner(task);
        yield return NetLock(owner);
        float gap = 0.6f - (Time.realtimeSinceStartup - dailyLastSend);
        if (gap > 0f) yield return new WaitForSecondsRealtime(gap);
        netLockOwner = owner;   // 等间隔时持有者若被判为不在了（不会发生，保险）也重新拿回
        netReply = null;
        netWaitKind = null;
        netSentKind = null;
        netSentBare = false;
        netArmed = true;
        try { call(); }
        finally { netArmed = false; }
        string kind = netSentKind;
        // R6：游戏没发请求时不算一次发送，下一个请求不必再等 0.6 秒
        if (kind == null) { NetUnlock(owner); DailyLog(task.Name + "：" + what + "——游戏没发请求（条件不满足）"); yield break; }
        dailyLastSend = Time.realtimeSinceStartup;
        result.Sent = true;
        if (netSentBare)
        {
            yield return new WaitForSecondsRealtime(1.5f);
            result.Reply = new NetReply { Kind = kind, Ok = true };
            NetUnlock(owner);
            yield break;
        }
        float start = Time.realtimeSinceStartup;
        while (netReply == null && NetWaiting(start)) yield return null;
        result.Reply = netReply;
        netWaitKind = null;
        netReply = null;
        NetUnlock(owner);
        var reply = result.Reply;
        if (reply == null)
        {
            DailyLog(task.Name + "：" + what + "——服务器 20 秒没回应（" + kind + "）");
            if (soft) yield break;
            task.State = "fail"; task.Result = "服务器 20 秒没回应（" + what + "）"; dailyRejects++;
        }
        else if (!reply.Ok)
        {
            task.Rejects++;
            DailyLog(task.Name + "：" + what + "——服务器拒绝（" + kind + " 错误 " + reply.Error + "）" + (soft ? "，多半是没有可领的，跳过" : ""));
            if (soft) { if (task.Done == 0) task.Result = "服务器说没有可领的（错误 " + reply.Error + "）"; yield break; }
            dailyRejects++; task.State = "fail"; task.Result = "服务器拒绝（" + what + "，错误 " + reply.Error + "）";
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
        object owner = NetOwner(task);
        yield return NetLock(owner);
        float gap = 0.6f - (Time.realtimeSinceStartup - dailyLastSend);
        if (gap > 0f) yield return new WaitForSecondsRealtime(gap);
        netLockOwner = owner;
        netAllSent.Clear(); netAllExtra.Clear(); netAllExtraErrors.Clear(); netAllReplies.Clear();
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
        while (dailyAllSent.Count > 0 && netAllReplies.Count < dailyAllSent.Count && NetWaiting(start)) yield return null;
        float settle = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - settle < 8f)
        {
            float last = Math.Max(netAllLastExtra, settle);
            if (Time.realtimeSinceStartup - last >= 1.5f) break;
            yield return null;
        }
        netCollect = false;
        NetUnlock(owner);
        dailyAllReplies = new Dictionary<string, NetReply>(netAllReplies);
        dailyAllExtra = new List<string>(netAllExtra);
        foreach (string kind in dailyAllSent)
        {
            NetReply reply;
            if (!dailyAllReplies.TryGetValue(kind, out reply)) DailyLog(task.Name + "：" + kind + "——服务器 20 秒没回应");
            else DailyLog(task.Name + "：" + kind + "——" + (reply.Ok ? "成功" : "服务器拒绝（错误 " + reply.Error + "）"));
        }
        if (dailyAllExtra.Count > 0) DailyLog(task.Name + "：游戏随后自己又发了 " + dailyAllExtra.Count + " 个请求：" + string.Join("、", dailyAllExtra.ToArray()));
        if (netAllExtraErrors.Count > 0) DailyLog(task.Name + "：其中被服务器拒绝的（游戏会弹报错窗）：" + string.Join("、", netAllExtraErrors.ToArray()));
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
                    dailyPlanRev = data["rev"] != null && data["rev"].Type == JTokenType.Integer ? (int)data["rev"] : 0;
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
                        if ((string)data["action"] == "stop") DailyStopFromTerminal(data["only"] as JArray);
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

    // 终端「中断」：顶部按钮（没带 only）= 停下这一轮并取消全部后台战斗；某一行的「中断」带 only = [编号]：
    // 那一项在后台打就只取消它，是一键日常正在做的那一项就停下这一轮（后台战斗接着打，各自的行里另有「中断」）
    void DailyStopFromTerminal(JArray only)
    {
        var ids = only == null ? null : new HashSet<string>(only.Select(token => (string)token));
        if (ids == null)
        {
            if (dailyRunning) { dailyStopAsked = true; DailyLog("终端要求停止" + (BgAny() ? "，后台战斗一并取消" : "")); }
            BgStopAll("终端要求停止");
            return;
        }
        foreach (string id in ids)
        {
            var job = bgJobs.FirstOrDefault(j => j.Shown.Id == id && j.Detached);
            if (job != null) BgStop(job, "终端在「" + job.Shown.Name + "」上点了中断");
            else if (dailyRunning && dailyCurrent != null && dailyCurrent.Id == id) { dailyStopAsked = true; DailyLog("终端在「" + dailyCurrent.Name + "」上点了中断，这一轮停下" + (BgAny() ? "（后台战斗接着打，要停在它那一行点中断）" : "")); }
        }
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
                    "spends", task.Spends, "ready", task.Ready, "untested", task.Untested, "hidden", task.Hidden, "defaultOn", task.DefaultOn, "enabled", task.Enabled, "state", task.State, "result", task.Result, "alert", task.Alert == "" ? null : task.Alert, "live", (task.State == "run" || task.State == "bg") && task.Live != "" ? task.Live : null, "done", task.Done,
                    "lastAt", task.LastAt == "" ? null : task.LastAt, "lastResult", task.LastResult));
            var data = J("kind", "daily-status", "at", DateTime.UtcNow.ToString("o"), "running", dailyRunning,
                "current", dailyCurrent == null ? null : dailyCurrent.Id, "status", dailyStatus, "level", dailyLevel, "block", DailyBlock(),
                "nonce", dailyNonce, "assistant", AssistantVersion, "options", dailyOptions, "battle", dailyBattleInfo,
                "startedAt", dailyStartedAt == DateTime.MinValue ? null : dailyStartedAt.ToUniversalTime().ToString("o"),
                "endedAt", dailyEndedAt == DateTime.MinValue ? null : dailyEndedAt.ToUniversalTime().ToString("o"),
                "build", DailyBuildHash() == "" ? null : DailyBuildHash(), // 0.6.12：本进程加载的插件 DLL 哈希前 16 位，终端据此判断是不是新版
                "planRev", dailyPlanRev, "tasks", tasks, "log", new JArray(dailyRecent.ToArray()),
                "remain", dailyRemain == null ? null : new JArray(dailyRemain.ToArray()),
                "remainAt", dailyRemainAt == DateTime.MinValue ? null : dailyRemainAt.ToUniversalTime().ToString("o"),
                // 活动一览（助手 0.6.4，DailyEvents.cs）：活动一览 / 活动收尾两项跑过才有
                "events", dailyEvents == null ? null : new JArray(dailyEvents.ToArray()),
                "eventsAt", dailyEventsAt == DateTime.MinValue ? null : dailyEventsAt.ToUniversalTime().ToString("o"),
                // 后台战斗（0.0.5 之后）：开打后转到后台、一键日常接着做别的；一轮结束后还在打的也在这里
                "background", BgStatusJson(),
                // 0.1.17：结束摘要、上次意外中断、单项超时（DailyReport.cs）
                "summary", dailySummary, "interrupted", dailyInterrupted, "stuck", dailyStuck);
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

    // 一键日常期间弹出来的「获得奖励」窗（只展示、点画面就关）：亮 2 秒后替玩家关掉，不然会一直挡着画面（12-23 实机，挡了一分多钟）。
    // 开始之前就开着的不动；制作、跑商自己会看这个窗、自己关，那时不管
    float nextRewardLook, rewardShownAt = -1f;
    bool rewardMine = true;
    void TickDailyReward()
    {
        if (Time.realtimeSinceStartup < nextRewardLook) return;
        nextRewardLook = Time.realtimeSinceStartup + 0.25f;
        var popup = CraftUi<ItemGetPopupUI>(true);
        if (popup == null) { rewardShownAt = -1f; rewardMine = true; return; }
        if (!dailyRunning && rewardShownAt < 0f) { rewardMine = false; return; }   // 日常期间弹的、刚好日常结束了：照样关
        if (!rewardMine || craftWatch || craftRunning || tradeRunning) return;
        if (rewardShownAt < 0f) { rewardShownAt = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - rewardShownAt < 2f) return;
        CraftCloseUi(popup);
        rewardShownAt = -1f;
    }

    // 每帧：读终端文件（3 秒一次，跟着计划轮询）、写状态（运行中 1 秒一次，平时 5 秒一次）
    void TickDaily()
    {
        TickDailyWatch();
        TickDailyReward();
        if (Time.realtimeSinceStartup >= nextDailyStatus)
        {
            nextDailyStatus = Time.realtimeSinceStartup + (dailyRunning || BgAny() ? 1f : 5f);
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
        GUIStyle box = task.State == "run" || task.State == "bg" ? sItemRun : task.State == "fail" ? sItemBad : task.Alert != "" ? sItemAlert : sItem;
        float inner = Mathf.Max(260f, window.width - 90f);          // 卡片里能用的宽（减掉页边距、卡片内边距、滚动条）
        const float switchW = 46f, buttonW = 60f + 8f, chipW = 104f;
        float nameW = Mathf.Max(80f, inner - switchW - buttonW - chipW);
        float detailW = inner - switchW;

        GUILayout.BeginVertical(box ?? GUIStyle.none);
        GUILayout.BeginHorizontal();
        GUI.enabled = !dailyRunning;
        bool on = GUILayout.Toggle(task.Enabled, task.Enabled ? "开" : "关", sSwitch ?? GUI.skin.button);
        GUI.enabled = true;
        if (on != task.Enabled) { task.Enabled = on; SaveDailyToggle(task); if (task.Id == "colosseumauto") ApplyDailyOrder(); }
        string name = task.Enabled ? task.Name : "<color=#a0a6b0>" + task.Name + "</color>";
        if (task.Spends) name += "  <size=11><color=#e6b450>" + (task.Id == "craftweekly" ? "花材料" : task.Id == "trade" ? "卖物品 / 花天赋神药和金币" : "花行动力 / 门票") + "</color></size>";
        GUILayout.Label(name, sItemName ?? GUI.skin.label, GUILayout.Width(nameW));
        GUILayout.FlexibleSpace();
        Color chipColor;
        GUILayout.Label(StateChip(task, out chipColor), Chip(chipColor), GUILayout.Width(chipW));
        var bgJob = task.State == "bg" ? BgJobShown(task) : null;
        if (bgJob != null)
        {
            // 在后台打的这一项：「中断」只取消它（调游戏自己的取消），一键日常接着做别的
            GUI.enabled = !bgJob.StopAsked;
            if (GUILayout.Button(bgJob.StopAsked ? "中断中" : "■ 中断", sMini ?? GUI.skin.button, GUILayout.Width(60f))) BgStop(bgJob, "玩家在「" + task.Name + "」上点了中断");
        }
        else if (dailyRunning && task.State == "run")
        {
            // 正在做的这一项：按钮换成「中断」= 停下这一轮（后台在打的战斗不停，各自那一行另有「中断」；F7 / 顶部「停止」连它们一起取消）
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
        if (task.State == "run" || task.State == "bg") { detail = task.Live != "" ? task.Live : task.Result != "" ? task.Result : task.State == "bg" ? "在后台打…" : "正在做…"; detailColor = CAmber; }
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
            case "bg": color = CAmber; return "● 后台进行中";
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
            string stuckText = DailyStuckText(), interruptedText = DailyInterruptedText();
            if (stuckText != "") GUILayout.Label(stuckText, Colored(CBad, true));
            if (interruptedText != "") GUILayout.Label(interruptedText, Colored(CAmber, false));
            foreach (var job in bgJobs.Where(j => j.Detached)) GUILayout.Label("后台：" + job.Brief(), Colored(CAmber, false));
            GUILayout.Label("按顺序调用游戏自己的「全部领取」「扫荡」等函数，不花钻石、不抽卡、不伪造战斗；断线时自动停。镜中之战 / 竞技场开打后转到后台，一键日常接着做别的，领任务奖励前等它打完；后台在打时进战斗 / PVP 界面只暂停，离开后接着做。各项开关在这里或终端「日常」页改都行，两边同步。", Colored(CMuted, false));
        });
        Card(sCard, "项目", () =>
        {
            Heading("项目");
            GUILayout.Label("左边胶囊是开关（这里改会写回一键日常设置，和终端「日常」页同步）；「▶ 执行」只做这一项，关着的也做，用来单独测试。", Colored(CMuted, false));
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
#if !RELEASE
        if (demoSoulFocus && Event.current.type == EventType.Repaint) { demoSoulFocus = false; scroll.y = GUILayoutUtility.GetLastRect().yMax; }   // 录演示：翻到魂之盘卡片（TradeRunner.cs DemoPanel）
#endif
        DrawSoulAutoCard();   // 魂之盘自动打（SoulAuto.cs，助手 0.1.5；本机没有决策程序时不显示）
        DrawSoulCard();   // 魂之盘记录（SoulWager.cs，助手 0.1.4）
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
                NetWrapUpdate();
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
