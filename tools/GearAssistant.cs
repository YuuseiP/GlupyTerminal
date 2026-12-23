using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Proto.Net;
using Proto.Design.common;
using UnityEngine;
using UnityEngine.EventSystems;

// 游戏内配装助手（随 AccountSnapshot 插件加载，热键默认 F10，BepInEx 配置 [Assistant] Hotkey 可改）
// 1. 读配装页同步来的 gear-plan.json，列出强化 / 精炼 / 洗练进度，洗练出结果时判断「达标停手 / 保留新的继续 / 取消继续」。
//    洗练只做旁观：Harmony 只读取客户端发出的洗练请求与收到的结果，不改任何行为，点击仍由玩家完成。
// 2. 按计划上阵：在游戏「编辑队伍」界面（TeamManageUI，编辑模式；魔兽讨伐用它）或公会战「角色编队」（GuildRaidTeamSettingUI，0.1.14 起）里，用界面自己的移出 / 放入方法把计划阵容填进各队，不保存，由玩家点游戏的「确认」。
// 3. 按队伍一键穿戴：走客户端自己的批量穿戴方法（与游戏「队伍装备」界面相同的两步：先从原主身上卸下，再整套穿上），执行前在游戏内列出全部变更并二次确认。
// 4. 战术教材：读规划器同步的 tactic-guide.json（全部关卡），按场上角色认出是哪一关，逐回合换位、选技能 / 爆发、排出手顺序；不碰装备和配装计划。
// 窗口（「格鲁菲终端」F10 面板）：分标签、按场景自动切页、深色主题，见 AssistantUI.cs；本文件只放各功能区块的内容。
public sealed partial class GearAssistant : MonoBehaviour
{
    const string GearMgr = "ὬὪὤὧὪὩὣὪὨὬὮ";
    const string GearData = "ὭὭὡὥὠὭὬὥὫὪὥ";
    const string AccountMgr = "ὪὮὣὫὮὮὣὩὥὯὠ";
    static readonly string[] SlotNames = { "武器", "盔甲", "头盔", "饰品", "手部" };
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    static GearAssistant instance;
    string planPath;
    ManualLogSource log;
    // 战术教材（官方固定角色）：规划器「配队 → 战术教材」同步的全部关卡
    string tacticPath;
    DateTime tacticStamp;
    JObject tactic;
    string tacticError = "";
    DateTime planStamp;
    JObject plan;
    string planError = "";
    string viewError = "";
    float nextPoll;
    public static KeyCode Hotkey = KeyCode.F10;
    bool visible = true;
    Rect window = new Rect(20, 90, 560, 660);
    Vector2 scroll;
    bool hover;
    string rerollHook = "";
    float nextView;
    sealed class Row { public string Text; public bool Done; }
    List<Row> taskRows = new List<Row>();
    List<int> teamCounts = new List<int>();
    List<List<string>> teamGaps = new List<List<string>>();

    // 洗练旁观状态
    static long pendingEquip;
    static bool[] pendingLocks = new bool[0];
    static long verdictEquip;
    static int[] verdictSubs = new int[0];
    static DateTime verdictAt;
    static string confirmNote = "";

    // 本地装备锁（规划器装备页「锁定」写的 captures/account/gear-locks.json）：洗已锁装备时红框提醒
    // 只能提醒、不能拦下请求：洗练请求在提醒出现时已经发出，结果出来后请选「保留原词条」
    string locksPath;
    DateTime locksStamp;
    static Dictionary<long, string> lockedGear = new Dictionary<long, string>();
    static readonly HashSet<long> releasedLocks = new HashSet<long>();
    static long lockAlert;
    static DateTime lockAlertAt;
    string lockStatus = "";

    // 一键穿戴状态
    int confirmTeam = -1;
    List<string> confirmLines = new List<string>();
    Queue<List<EquipBatchUseInfo>> sendQueue;
    int phase;
    int runTeam = -1;
    bool waiting;
    float waitStart;
    string equipStatus = "";

    // 末日之书一键穿戴（规划器「装备 → 末日之书」同步的 doom-plan.json）
    // 末日之书的装备和外面的配装互相独立：客户端缓存在 DoomMgr 的静态字典里（进过一次末日之书界面才有），
    // 每个角色固定 5 条，第 i 条的 EquipType = i，装备按装备表里的类型放进对应那条（游戏 ὢὢὡὦὨὪὯὫὣὨὨ 的格式）。
    // 保存走游戏自己的 TotalWarEquipSave（游戏在装备界面批量清除时也用它，整份字典分批发）。
    // 2026-12-01 第一次实机：第一批就被服务器拒收（QUERY_ERROR），游戏随即断线回标题。所以现在：
    // 每人都按游戏格式重建、清掉背包里已不存在的装备，整体核对通过才发；第一批只发 1 人试探；每批内容写日志；
    // 全部成功后像游戏一样把结果提交回原始列表（否则重开末日界面会显示旧状态）
    // 助手 0.2.3：发完（或中途停下）后用游戏的 TotalWarDeckInfoRequest 向服务器回读、逐人逐格核对，对上了面板才说「穿好了」（GearVerify.cs）
    const string DoomMgr = "ὭὭὣὬὯὯὯὫὠὪὨ";
    string doomPath;
    DateTime doomStamp;
    JObject doomPlan;
    string doomError = "";
    Queue<List<ContentsCharItemInfo>> doomQueue;
    List<ContentsCharItemInfo> doomWear;
    bool doomWaiting;
    float doomWaitStart;
    int doomBatchNo, doomAccepted;
    string doomStatus = "";
    bool doomConfirm;
    int doomConfirmCount;
    List<string> doomLines = new List<string>();
    int doomChanges = -1; // -1 = 客户端还没有末日之书数据
    int doomDangling;     // 末日缓存里还挂着、背包里已经没有的装备件数（多半被分解了）
    float nextDoomCount;

    // 按计划上阵状态
    TeamManageUI teamUI;
    GuildRaidTeamSettingUI guildUI;   // 公会战「角色编队」界面（和 teamUI 二选一，公会战优先）
    int guildPlanTeam;                // 公会战用计划里的哪一队（0 = 计划里第一支有人的队）
    bool teamEditing;
    List<string> lineupLines = new List<string>();
    int lineupChanges;
    string lineupStatus = "";

    public void Init(string folder, ManualLogSource logger)
    {
        instance = this;
        planPath = Path.Combine(folder, "gear-plan.json");
        tacticPath = Path.Combine(folder, "tactic-guide.json");
        doomPath = Path.Combine(folder, "doom-plan.json");
        locksPath = Path.Combine(folder, "gear-locks.json");
        log = logger;
        try
        {
            var harmony = new Harmony("local.browndust.gearassist");
            var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
            var request = mgr.GetMethods(Any).Single(m => m.Name == "ὦὬὫὮὫὩὭὠὫὠὣ" && m.GetParameters().Length == 5);
            var response = mgr.GetMethod("ὩὣὢὢὠὩὭὧὠὣὨ", Any, null, new[] { typeof(byte[]), typeof(int), typeof(int) }, null);
            var confirm = mgr.GetMethods(Any).Single(m => m.Name == "ὢὬὭὣὨὦὡὭὮὥὥ" && m.GetParameters().Length == 2);
            harmony.Patch(request, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnRerollRequest", Any)));
            harmony.Patch(response, null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnRerollResponse", Any)));
            harmony.Patch(confirm, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnRerollConfirm", Any)));
        }
        catch (Exception error)
        {
            rerollHook = "洗练结果判断不可用：" + error.Message;
            log.LogWarning(rerollHook);
        }
        // 战斗管理器是常驻单例，退出战斗回到大厅后仍然启用，单看它在不在会把大厅当成战斗（一键升级被当成「战斗中」藏起来）。
        // 游戏退出战斗都走 ReleaseBattle，进战斗都走 InitBattleCommon / BattleStart / EnterPVPBattle：只旁观这几个方法记下进出。
        try
        {
            var harmony = new Harmony("local.browndust.gearassist.battle");
            var bpmType = typeof(BattlePlayManager);
            var left = new HarmonyMethod(typeof(GearAssistant).GetMethod("OnBattleReleased", Any));
            var entered = new HarmonyMethod(typeof(GearAssistant).GetMethod("OnBattleEntered", Any));
            const BindingFlags member = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Func<string, MethodInfo> find = n => { var m = bpmType.GetMethod(n, member); if (m == null) throw new MissingMethodException("BattlePlayManager", n); return m; };
            harmony.Patch(find("ReleaseBattle"), null, left);
            foreach (var name in new[] { "InitBattleCommon", "BattleStart", "EnterPVPBattle" }) harmony.Patch(find(name), null, entered);
            battleHook = true;
        }
        catch (Exception error)
        {
            battleHookError = "进出战斗判断退回旧办法（大厅可能被当成战斗）：" + error.Message;
            log.LogWarning(battleHookError);
        }
        InitOps(folder); // 一键升级 / 精炼 / 分解（GearOps.cs）
        InitOpen(folder); // 在游戏中打开装备（GearOpen.cs）
        InitMeltGuard(); // 游戏里手动分解时拦下受保护装备（GearMeltGuard.cs）
        InitVerify();    // 服务器回读的回应诊断（GearVerify.cs）
        InitDaily(folder); // 一键日常（DailyRunner.cs / DailyTasks.cs）
        InitNetLost();     // 断线窗（NetLost.cs）
        InitTrade(folder); // 跑商（TradeRunner.cs / TradeGame.cs）
        try { InitSoulWager(folder); } catch (Exception error) { soulHook = "初始化失败：" + error.Message; log.LogWarning("魂之盘记录：" + error); } // 魂之盘只读记录（SoulWager.cs）
        try { InitSoulAuto(folder); } catch (Exception error) { soulAuto = null; log.LogWarning("魂之盘自动打：" + error); } // 默认关，F10「日常」页手动开（SoulAuto.cs）
    }

    // ---------- Harmony 旁观（只读） ----------
    static void OnRerollRequest(object[] __args)
    {
        try
        {
            pendingEquip = (long)__args[0];
            var locks = __args[3] as IList<bool>;
            pendingLocks = locks == null ? new bool[0] : locks.ToArray();
            if (lockedGear.ContainsKey(pendingEquip) && !releasedLocks.Contains(pendingEquip))
            {
                lockAlert = pendingEquip;
                lockAlertAt = DateTime.Now;
                if (instance != null) instance.visible = true;
                requestTab = TabGrow;
            }
        }
        catch { }
    }

    static void OnRerollResponse(object[] __args, bool __result)
    {
        try
        {
            if (!__result || (int)__args[2] > 0) return;
            var response = EquipOptionReRollResponse.Parser.ParseFrom((byte[])__args[0]);
            var current = FindEquip(pendingEquip);
            var subs = new List<int>();
            for (int i = 0; i < Math.Max(response.SubOption.Count, current == null ? 0 : current.BaseInfo.SubOption.Count); i++)
            {
                var option = i < response.SubOption.Count ? response.SubOption[i] : null;
                if ((option == null || option.GroupId == 0) && current != null && i < current.BaseInfo.SubOption.Count) option = current.BaseInfo.SubOption[i];
                subs.Add(option == null || option.GroupId == 0 ? 0 : option.Id);
            }
            verdictEquip = pendingEquip;
            verdictSubs = subs.ToArray();
            verdictAt = DateTime.Now;
            confirmNote = "";
            if (instance != null) instance.visible = true;
            requestTab = TabGrow;
        }
        catch (Exception error) { if (instance != null) instance.log.LogWarning("读取洗练结果失败：" + error.Message); }
    }

    static void OnRerollConfirm(object[] __args)
    {
        try
        {
            if ((long)__args[0] == verdictEquip) confirmNote = (bool)__args[1] ? "已采用新词条" : "已保留原词条";
        }
        catch { }
    }

    // ---------- 客户端数据 ----------
    static EquipDBInfo[] AllGear()
    {
        return (EquipDBInfo[])AccountSnapshot.Prop(GearMgr, "ὯὩὧὩὢὬὬὣὫὬὤ") ?? new EquipDBInfo[0];
    }

    static EquipDBInfo FindEquip(long index)
    {
        if (index <= 0) return null;
        return AllGear().FirstOrDefault(item => item.InvenIndex == index);
    }

    static readonly Dictionary<int, int> slotCache = new Dictionary<int, int>();
    static int SlotOf(EquipDBInfo item)
    {
        int slot;
        if (slotCache.TryGetValue(item.BaseInfo.Id, out slot)) return slot;
        var table = (EquipmentTable)AccountSnapshot.Call(GearData, "ὮὯὣὤὥὧὧὡὩὣὮ", item.BaseInfo.Id);
        slot = table == null ? -1 : table.SlotType;
        slotCache[item.BaseInfo.Id] = slot;
        return slot;
    }

    static string NameOf(EquipDBInfo item)
    {
        try
        {
            var table = (EquipmentTable)AccountSnapshot.Call(GearData, "ὮὯὣὤὥὧὧὡὩὣὮ", item.BaseInfo.Id);
            return AccountSnapshot.Label(table.ItemNameTextId);
        }
        catch { return "#" + item.BaseInfo.Id; }
    }

    static Dictionary<long, CharDBInfo> Roster()
    {
        return (Dictionary<long, CharDBInfo>)AccountSnapshot.Client.GetType(AccountMgr).GetField("ὢὠὫὠὥὣὩὡὨὮὦ", Any).GetValue(null);
    }

    static string CharName(long index)
    {
        try
        {
            CharDBInfo character;
            if (!Roster().TryGetValue(index, out character)) return "#" + index;
            var table = (CharTable)AccountSnapshot.Call("ὠὤὫὠὪὢὭὢὯὫὬ", "ὦὬὣὢὤὥὯὣὬὦὪ", character.Id);
            return AccountSnapshot.Label(table.CharNameTextId);
        }
        catch { return "#" + index; }
    }

    static int RefineScore(EquipDBInfo item)
    {
        var rank = item.BaseInfo.Rank;
        if (rank.Count != 3 || rank.Any(value => value < 1 || value > 4)) return 0;
        return rank[0] + 2 * rank[1] + 3 * rank[2];
    }

    string OptionName(int id)
    {
        var names = plan == null ? null : plan["optionNames"] as JArray;
        if (id <= 0) return "—";
        if (names != null && id - 1 < names.Count) return (string)names[id - 1];
        return ((Define_CharStatOption)id).ToString();
    }

    static string LockHint(JToken task)
    {
        var slots = ((JArray)task["lockSlots"]).Select(token => (int)token).ToList();
        string label = (string)task["lockLabel"];
        if (slots.Count > 0) return "锁第 " + string.Join("、", slots.Select(slot => (slot + 1).ToString()).ToArray()) + " 条洗其余（" + label + "）";
        return label.StartsWith("0") ? "不锁重洗" : "先不锁洗出一条目标，再锁住它（" + label + "）";
    }

    static int Matched(IEnumerable<int> have, IEnumerable<int> want)
    {
        var pool = have.Where(id => id > 0).ToList();
        int count = 0;
        foreach (var id in want) if (pool.Remove(id)) count++;
        return count;
    }

    // ---------- 计划文件 ----------
    // 游戏的 CrashReporter 看到任何未捕获异常都会直接退出游戏，所以所有 Unity 回调都必须兜住异常
    string lastGuardError = "";
    void Guard(string where, Exception error)
    {
        if (error is ExitGUIException) throw error;
        string key = where + error.GetType().Name + error.Message;
        if (key != lastGuardError) { lastGuardError = key; log.LogWarning("助手 " + where + " 出错（已拦截，不影响游戏）：" + error); }
    }

    // 断线 / 回标题时游戏会关掉数据库（RawDataManager 的连接表里删掉 "common"），这时再读任何设计表都会弹
    // 「Data not found exception. (common, id:0) - db is not loaded」。助手每帧先看一眼，没载入就整体暂停。
    // 读不到连接表（游戏更新改了结构）时当作已载入，不影响原有功能
    static FieldInfo dbTableField;
    static bool dbProbeBroken;
    static bool GameDataReady()
    {
        if (dbProbeBroken) return true;
        try
        {
            if (!gamfs.Singleton<RawDataManager>.ὪὡὩὨὪὠὬὬὮὪὣ) return false;
            var manager = gamfs.Singleton<RawDataManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (manager == null) return false;
            if (dbTableField == null) dbTableField = typeof(RawDataManager).GetField("ὭὥὠὦὧὯὣὢὦὬὮ", BindingFlags.NonPublic | BindingFlags.Instance);
            var map = dbTableField == null ? null : dbTableField.GetValue(manager) as System.Collections.IDictionary;
            if (map == null) { dbProbeBroken = true; return true; }
            return map.Contains("common") && map["common"] != null;
        }
        catch { dbProbeBroken = true; return true; }
    }

    // 登录了没有：用户信息登录后才由服务器下发，登出清空。gameReady 只说明本地数据库已载入，停在标题画面也是 true。
    // 定时自己跑的功能要先过这一关：登录前去查账号数据，游戏会弹 Data not found 错误窗（不是异常，try/catch 拦不住）
    static bool LoggedIn()
    {
        try { var user = ὪὮὣὫὮὮὣὩὥὯὠ.ὪὨὪὩὮὨὧὮὩὦὧ; return user != null && user.OwnerIndex > 0; }
        catch { return false; }
    }

    bool gameReady = true;

    void Update() { try { UpdateCore(); } catch (Exception error) { Guard("Update", error); } }
    void UpdateCore()
    {
        bool data = GameDataReady();
        TickNetLost(data);
        bool ready = data && !NetLost();   // 断线窗一开就当成断线：下面和各流程的「断线就停」当场生效，不等回到标题
        if (ready != gameReady)
        {
            gameReady = ready;
            log.LogInfo(ready ? "助手：游戏数据已载入，恢复工作" : "助手：游戏数据已卸载（断线 / 回到标题），暂停一切读取");
            if (!ready)
            {
                string why = NetWhy();
                TradeAbort(why);
                if (opsMode != 0) OpsFinish(why + "，一键升级已停止；重新登录后看实际状态");
                if (sendQueue != null) Finish(why + "，穿戴已停止；重新登录后看实际状态");
                if (doomQueue != null) DoomFinish(why + "，末日之书穿戴已停止；重新登录后进一次末日之书界面看实际状态");
                // 正在回读或等着回读的：结果一律记成「未确认」
                if (verifyKind == 1 || doomCheckPending) VerifyFailed(1, why);
                if (verifyKind == 2 || equipCheckTeam >= 0 || opsCheckMode != 0) VerifyFailed(2, why);
                verifyKind = 0;
                doomCheckPending = false;
                equipCheckTeam = -1;
                opsCheckMode = 0;
                doomConfirm = false;
                opsConfirm = false;
                meltConfirm = false;
                doomChanges = -1;
            }
            nextDoomCount = 0f;
            nextOpsCount = 0f;
            nextView = 0f;
        }
        if (Time.realtimeSinceStartup >= nextPoll)
        {
            nextPoll = Time.realtimeSinceStartup + 3f;
            try
            {
                if (File.Exists(planPath))
                {
                    var stamp = File.GetLastWriteTimeUtc(planPath);
                    if (stamp != planStamp)
                    {
                        // 解析成功才记下时间戳：读到一半失败时 3 秒后会重读，而不是一直卡在旧计划
                        plan = JObject.Parse(File.ReadAllText(planPath));
                        planStamp = stamp;
                        planError = "";
                        confirmTeam = -1;
                        nextView = 0f;
                    }
                }
            }
            catch (Exception error) { planError = "计划读取失败：" + error.Message; }
            try
            {
                if (File.Exists(tacticPath))
                {
                    var stamp = File.GetLastWriteTimeUtc(tacticPath);
                    if (stamp != tacticStamp) { tactic = JObject.Parse(File.ReadAllText(tacticPath)); tacticStamp = stamp; tacticError = ""; nextView = 0f; }
                }
            }
            catch (Exception error) { tacticError = "战术教材读取失败：" + error.Message; }
            try
            {
                if (File.Exists(doomPath))
                {
                    var stamp = File.GetLastWriteTimeUtc(doomPath);
                    if (stamp != doomStamp) { doomPlan = JObject.Parse(File.ReadAllText(doomPath)); doomStamp = stamp; doomError = ""; doomConfirm = false; nextDoomCount = 0f; }
                }
            }
            catch (Exception error) { doomError = "末日之书计划读取失败：" + error.Message; }
            try { ReadLocks(); } catch (Exception error) { lockStatus = "本地锁读取失败：" + error.Message; }
            PollOps();
            PollOpenItem(ready);
            PollDaily();
            try { BindMeltGuardSetting(); } catch { }
        }
        try { TickSoul(); } catch (Exception error) { Guard("TickSoul", error); }
        try { TickSoulAuto(); } catch (Exception error) { Guard("TickSoulAuto", error); }
        try { TickSoulTables(); } catch (Exception error) { Guard("TickSoulTables", error); }
        try { PumpMeltGuard(ready); } catch (Exception error) { meltHold = null; meltDecision = 0; Guard("PumpMeltGuard", error); }
        if (!ready)
        {
            // 只读写本地文件：心跳照写（规划器能看到「游戏数据未载入」），游戏里的东西一概不碰
            if (Time.realtimeSinceStartup >= nextBeat) { nextBeat = Time.realtimeSinceStartup + 2f; WriteHeartbeat(); }
            try { TickDaily(); } catch { }
            try { TickTrade(); } catch { }
            FriendshipNotReady();
            GachaNotReady();
            return;
        }
        try { PumpOps(); } catch (Exception error) { OpsFinish("一键升级出错已停止：" + error.Message); }
        try { TickDaily(); } catch (Exception error) { Guard("TickDaily", error); }
        try { TickTrade(); } catch (Exception error) { Guard("TickTrade", error); }
        try { TickFriendship(); } catch (Exception error) { Guard("TickFriendship", error); }
        try { TickGacha(); } catch (Exception error) { Guard("TickGacha", error); }
        try { RefreshOpsCounts(); } catch { }
        if (Time.realtimeSinceStartup >= nextBeat)
        {
            nextBeat = Time.realtimeSinceStartup + 2f;
            WriteHeartbeat();
        }
        if (sendQueue != null && waiting && Time.realtimeSinceStartup - waitStart > 15f) FinishAndCheck("服务器 15 秒没有回应，已停止；接着回读核对实际状态…");
        if (sendQueue != null && !waiting && verifyKind == 0) Pump();
        if (doomQueue != null && doomWaiting && Time.realtimeSinceStartup - doomWaitStart > 15f) DoomFinish("服务器 15 秒没有回应，已停止；接着回读核对实际状态…");
        if (doomQueue != null && !doomWaiting && verifyKind == 0) DoomPump();
        try { PumpVerify(); } catch (Exception error) { verifyKind = 0; log.LogError(error); }
        if (visible && doomPlan != null && doomQueue == null && verifyKind == 0 && Time.realtimeSinceStartup >= nextDoomCount)
        {
            nextDoomCount = Time.realtimeSinceStartup + 2f;
            try
            {
                var moves = DoomMoves(null);
                doomChanges = moves == null ? -1 : moves.Count;
                doomDangling = moves == null ? 0 : DoomDangling(DoomCache(), GearByIndex());
            }
            catch (Exception error) { doomChanges = -1; doomError = "读取末日之书装备失败：" + error.Message; }
        }
        if (Time.realtimeSinceStartup >= nextTrack) { nextTrack = Time.realtimeSinceStartup + 1f; try { TrackBattle(); } catch { } }
        // 场景变了就切到对应标签（AssistantUI.cs）
        if (Time.realtimeSinceStartup >= nextScene) { nextScene = Time.realtimeSinceStartup + 0.5f; try { TrackScene(); } catch (Exception error) { Guard("TrackScene", error); } }
        if (visible && (plan != null || tactic != null) && Time.realtimeSinceStartup >= nextView)
        {
            nextView = Time.realtimeSinceStartup + 1f;
            try { RefreshView(); viewError = ""; } catch (Exception error) { viewError = "读取客户端失败：" + error.Message; log.LogWarning(error); }
        }
    }

    // ---------- 心跳：BD2 规划器读这个文件显示「插件已连接」与助手状态 ----------
    float nextBeat;
    void WriteHeartbeat()
    {
        try
        {
            // 窗口隐藏时也要知道是否在编辑队伍界面
            if (!gameReady) { teamUI = null; guildUI = null; teamEditing = false; }
            else if (!visible || plan == null) FindTeamScreens();
            var beat = new JObject();
            beat["at"] = DateTime.UtcNow.ToString("o");
            beat["plugin"] = "1.3.5 / 助手 " + AssistantVersion;
            beat["gameData"] = !gameReady ? "未载入（标题 / 断线中，助手暂停）" : LoggedIn() ? "已载入" : "已载入，还没登录（标题界面）";
            beat["bepinexManager"] = PluginHost.ManagerState;
            beat["doomDangling"] = doomDangling;
            beat["battleHook"] = battleHook ? (battleReleased ? "已退出战斗" : "战斗中") : battleHookError;
            beat["opsPlanCreatedAt"] = opsPlan == null ? null : opsPlan["createdAt"];
            beat["opsStatus"] = opsStatus;
            beat["opsRunning"] = opsMode != 0;
            beat["gameDir"] = Path.GetDirectoryName(Application.dataPath);
            beat["planCreatedAt"] = plan == null ? null : plan["createdAt"];
            beat["planError"] = planError;
            beat["viewError"] = viewError;
            beat["rerollHook"] = rerollHook;
            beat["visible"] = visible;
            beat["screen"] = inBattle ? "战斗（第 " + battleTurn + " 回合）" : guildUI != null ? (teamEditing ? "公会战编队（编辑模式）" : "公会战编队") : teamUI == null ? "" : (teamEditing ? "编辑队伍（编辑模式）" : "编辑队伍");
            beat["battleStatus"] = battleStatus;
            beat["guideRounds"] = guideRounds.Count;
            beat["tactic"] = !inBattle || tactic == null ? (tactic == null ? "" : "已载入战术教材 " + ((JArray)tactic["stages"] ?? new JArray()).Count + " 关") : tacticStage >= 0 ? "认出战术教材第 " + tacticStage + " 关" : "场上角色对不上任何一关";
            beat["lineupChanges"] = lineupChanges;
            beat["lineupStatus"] = lineupStatus;
            beat["equipStatus"] = equipStatus;
            beat["equipRunning"] = sendQueue != null;
            beat["doomPlanCreatedAt"] = doomPlan == null ? null : doomPlan["createdAt"];
            beat["doomChanges"] = doomChanges;
            beat["doomStatus"] = doomStatus;
            beat["doomTrusted"] = doomTrusted;
            beat["verify"] = verifyKind == 1 ? "回读末日之书中" : verifyKind == 2 ? "回读装备中" : VerifyBusy() ? "等待回读" : "";
            beat["soulWager"] = SoulBeat();
            beat["soulAuto"] = SoulAutoBeat();
#if !RELEASE
            if (FishingAssistant.Current != null) beat["demoFish"] = new JObject { { "running", FishingAssistant.Current.DemoRunning }, { "status", FishingAssistant.Current.DemoText } };
#endif
            beat["tasksDone"] = taskRows.Count(row => row.Done);
            beat["tasksTotal"] = taskRows.Count;
            beat["verdictAt"] = verdictEquip > 0 ? verdictAt.ToUniversalTime().ToString("o") : null;
            string path = Path.Combine(Path.GetDirectoryName(planPath), "assistant-status.json");
            WriteAtomic(path, beat.ToString());
        }
        catch (Exception error) { if (!beatFailed) { beatFailed = true; log.LogWarning("写心跳失败：" + error.Message); } }
    }
    bool beatFailed;

    // 先写临时文件再整体替换（规划器同时在读）；临时文件名带 .game，避免和规划器同时写 gear-locks.json 时撞名
    static void WriteAtomic(string file, string text)
    {
        string staging = file + ".game.tmp";
        File.WriteAllText(staging, text, new System.Text.UTF8Encoding(false));
        AccountSnapshot.ReplaceFile(staging, file);
    }

    // 每秒刷新一次显示用的数据，OnGUI 只负责画
    void RefreshView()
    {
        var gear = AllGear().ToDictionary(item => item.InvenIndex);
        var rows = new List<Row>();
        foreach (var task in Tasks())
        {
            EquipDBInfo item;
            string head = (string)task["who"] + " · " + (string)task["name"];
            if (!gear.TryGetValue(long.Parse((string)task["equip"]), out item)) { rows.Add(new Row { Text = head + "：装备已不在背包", Done = false }); continue; }
            var parts = new List<string>();
            bool done = true;
            int level = (int)task["level"], refine = (int)task["refine"];
            var want = ((JArray)task["targetSubs"]).Select(token => (int)token).ToList();
            if (level > 0) { bool ok = item.BaseInfo.Level >= level; done &= ok; parts.Add("强化 +" + item.BaseInfo.Level + "/+" + level + (ok ? "✔" : "")); }
            if (refine > 0) { int score = RefineScore(item); bool ok = score >= refine; done &= ok; parts.Add("精炼 " + score + "/" + refine + "分" + (ok ? "✔" : "")); }
            if (want.Count > 0)
            {
                int hit = Matched(item.BaseInfo.SubOption.Select(option => option == null || option.GroupId == 0 ? 0 : option.Id), want);
                bool ok = hit >= want.Count; done &= ok;
                parts.Add("词条 " + hit + "/" + want.Count + (ok ? "✔" : "（目标 " + string.Join("/", want.Select(OptionName).ToArray()) + "，" + LockHint(task) + "）"));
            }
            rows.Add(new Row { Text = (done ? "✔ " : "· ") + head + "：" + string.Join("，", parts.ToArray()), Done = done });
        }
        taskRows = rows.OrderBy(row => row.Done).ToList();
        var counts = new List<int>();
        for (int i = 0; i < Teams().Count; i++) counts.Add(Moves(i, null).Count);
        teamCounts = counts;
        var gaps = new List<List<string>>();
        for (int i = 0; i < Teams().Count; i++) gaps.Add(Gaps(i));
        teamGaps = gaps;
        FindTeamScreens();
        if (!TeamScreen) lineupStatus = "";
        lineupLines = new List<string>();
        lineupChanges = guildUI != null ? GuildDiff(guildUI, lineupLines) : teamUI != null ? LineupDiff(teamUI, lineupLines) : 0;
        try { RefreshBattle(); } catch (Exception error) { battleLines = new List<string> { "读取战斗数据失败：" + error.Message }; Guard("RefreshBattle", error); }
        try { RefreshPvp(); } catch (Exception error) { pvpLines = new List<string> { "读取 PVP 阵形失败：" + error.Message }; Guard("RefreshPvp", error); }
    }

    // ---------- 按计划上阵 ----------
    bool loggedTeamUI;
    // 先用游戏自己的界面管理器取当前打开的 TeamManageUI（与推荐编队弹窗相同），取不到再全场景查找
    TeamManageUI FindTeamUI()
    {
        TeamManageUI ui = null;
        try { ui = ὫὨὨὣὠὥὢὠὪὮὣ.ὦὭὪὪὢὨὠὩὢὬὥ<TeamManageUI>(); } catch (Exception error) { log.LogWarning("界面管理器查找失败：" + error.Message); }
        if (ui == null || !ui.gameObject.activeInHierarchy) ui = UnityEngine.Object.FindObjectOfType<TeamManageUI>();
        bool found = ui != null && ui.gameObject.activeInHierarchy;
        if (found != loggedTeamUI) { loggedTeamUI = found; log.LogInfo(found ? "检测到编辑队伍界面（编辑模式：" + ui.ὠὬὫὬὢὡὧὡὭὦὥ + "）" : "编辑队伍界面已关闭"); }
        return found ? ui : null;
    }

    // 公会战编队开着就只认它（它是另一套界面类，TeamManageUI 不会同时在用）；teamEditing 两种界面共用
    bool TeamScreen { get { return teamUI != null || guildUI != null; } }
    void FindTeamScreens()
    {
        guildUI = FindGuildUI();
        teamUI = guildUI != null ? null : FindTeamUI();
        teamEditing = guildUI != null ? guildUI.ὨὤὡὩὣὨὤὡὦὡὦ : teamUI != null && teamUI.ὠὬὫὬὢὡὧὡὭὦὥ;
    }

    JArray Lineups() { return plan == null ? new JArray() : (plan["lineups"] as JArray ?? new JArray()); }

    // 计划阵容：队伍号 → 角色实例（只保留当前账号有的、去重）
    Dictionary<int, List<long>> PlannedLineups(List<string> lines)
    {
        var roster = Roster();
        var result = new Dictionary<int, List<long>>();
        var seen = new HashSet<long>();
        foreach (var lineup in Lineups())
        {
            int team = (int)lineup["team"];
            var list = new List<long>();
            foreach (var entry in (JArray)lineup["chars"])
            {
                long who = long.Parse((string)entry["char"]);
                if (!roster.ContainsKey(who)) { if (lines != null) lines.Add((string)entry["name"] + "：角色不在当前账号，跳过"); continue; }
                if (seen.Add(who)) list.Add(who);
            }
            if (list.Count > 0) result[team] = list;
        }
        return result;
    }

    static List<long> Members(TeamManageDeck deck)
    {
        return deck.ὫὨὮὮὢὪὦὪὥὦὯ.Where(index => index > 0).ToList();
    }

    static string Names(IEnumerable<long> list)
    {
        var names = list.Select(CharName).ToArray();
        return names.Length == 0 ? "空" : string.Join("、", names);
    }

    int LineupDiff(TeamManageUI ui, List<string> lines)
    {
        var decks = ui.ὩὢὣὮὭὤὯὩὠὦὤ;
        int changes = 0;
        foreach (var pair in PlannedLineups(lines).OrderBy(entry => entry.Key))
        {
            if (pair.Key < 1 || pair.Key > decks.Length) { lines.Add("队伍 " + pair.Key + "：游戏里没有这一队，跳过"); continue; }
            var deck = decks[pair.Key - 1];
            if (!deck.ὭὧὢὬὡὦὫὡὩὩὤ) { lines.Add("队伍 " + pair.Key + "：未开放，跳过"); continue; }
            var now = Members(deck);
            int diff = pair.Value.Count(who => !now.Contains(who)) + now.Count(who => !pair.Value.Contains(who));
            if (pair.Value.Count > deck.ὠὢὪὩὡὮὦὦὫὩὧ.Length) lines.Add("队伍 " + pair.Key + "：计划 " + pair.Value.Count + " 人，超过 " + deck.ὠὢὪὩὡὮὦὦὫὩὧ.Length + " 个栏位，多出的放不进");
            foreach (long who in pair.Value.Where(who => ui.IsBannedCostume(who) || ui.IsBurstBannedCostume(who))) lines.Add(CharName(who) + "：当前服装在本模式被禁用，放入后游戏可能不允许保存");
            if (diff == 0) { lines.Add("队伍 " + pair.Key + "：已与计划一致"); continue; }
            changes += diff;
            lines.Add("队伍 " + pair.Key + "：" + Names(now) + " → " + Names(pair.Value));
        }
        return changes;
    }

    void ApplyLineup()
    {
        try
        {
            var guild = FindGuildUI();
            if (guild != null) { ApplyGuildLineup(guild); return; }
            var ui = FindTeamUI();
            if (ui == null) { lineupStatus = "没有找到「编辑队伍」或公会战「角色编队」界面"; return; }
            if (!ui.ὠὬὫὬὢὡὧὡὭὦὥ) { lineupStatus = "请先在游戏里进入队伍编辑模式（出现「恢复 / 取消 / 确认」按钮时）再点"; return; }
            var decks = ui.ὩὢὣὮὭὤὯὩὠὦὤ;
            var planned = PlannedLineups(null);
            var target = new Dictionary<long, int>();
            foreach (var pair in planned) foreach (long who in pair.Value) target[who] = pair.Key;
            // 第一步：移出不在本队计划里的人，以及要调去别队的人；没有计划的队只让出被计划占用的角色
            for (int i = 0; i < decks.Length; i++)
            {
                if (!decks[i].ὭὧὢὬὡὦὫὡὩὩὤ) continue;
                int team = i + 1;
                foreach (long who in Members(decks[i]))
                {
                    int want;
                    bool inPlan = target.TryGetValue(who, out want);
                    if ((planned.ContainsKey(team) && !(inPlan && want == team)) || (inPlan && want != team)) ui.RemoveTeamDeck(team, who);
                }
            }
            // 第二步：按计划顺序放入空位（界面自己分配站位格）
            var roster = Roster();
            int added = 0, failed = 0;
            foreach (var pair in planned.OrderBy(entry => entry.Key))
            {
                if (pair.Key < 1 || pair.Key > decks.Length || !decks[pair.Key - 1].ὭὧὢὬὡὦὫὡὩὩὤ) continue;
                var deck = decks[pair.Key - 1];
                foreach (long who in pair.Value)
                {
                    if (Members(deck).Contains(who)) continue;
                    if (!deck.IsExistEmptySlot() || !deck.AddDeck(roster[who])) { failed++; continue; }
                    TeamManageDeck.DeckSlot last = null;
                    int count = 0;
                    foreach (var slot in deck.ὠὢὪὩὡὮὦὦὫὩὧ) if (slot.charInvenIndex != 0L) { count++; last = slot; }
                    ui.AddPresetDeck(last, count, pair.Key);
                    added++;
                }
            }
            ui.RefreshDeckList(false);
            nextView = 0f;
            lineupStatus = "已放入 " + added + " 人" + (failed > 0 ? "，" + failed + " 人没放进（栏位已满）" : "") + "。检查站位后点游戏右下角「确认」保存；不满意点「恢复」或「取消」。";
        }
        catch (Exception error)
        {
            lineupStatus = "上阵失败：" + (error.InnerException ?? error).Message;
            log.LogError(error);
        }
    }

    // ---------- 按计划上阵：公会战「角色编队」（GuildRaidTeamSettingUI） ----------
    // 公会战只有一支队：自己的角色，加上打首领时最多 2 个支援角色，合计最多 7 人（ὠὩὣὫὨὭὯὦὡὠὧ.ὮὩὮὯὡὬὠὮὡὮὭ），同一角色（UniqueCharId）只能上一个。
    // 计划阵容按队伍号分，这里取一支（默认计划里第一支有人的队，F10 里可切换）。
    // 放入走界面自己的 OnSelected（和点左下角色列表相同，界面自己挑第一个空格），移出走 OnUnselected（和编辑模式下点队伍格子相同），
    // 都不发包、不保存，由玩家点游戏的「确认」。OnSelected 遇到满员、同一角色、服装被禁用会弹窗或不接受，这里先按同样的条件判断，放不进的写原因。
    bool loggedGuildUI;
    GuildRaidTeamSettingUI FindGuildUI()
    {
        // 公会战编队由界面管理器打开（GuildRaidTab_Battle 等），管理器查得到就不再全场景查找，免得每次刷新多扫一遍场景
        GuildRaidTeamSettingUI ui = null;
        bool managerOk = true;
        try { ui = ὫὨὨὣὠὥὢὠὪὮὣ.ὦὭὪὪὢὨὠὩὢὬὥ<GuildRaidTeamSettingUI>(); } catch { managerOk = false; }
        if (!managerOk) ui = UnityEngine.Object.FindObjectOfType<GuildRaidTeamSettingUI>();
        bool found = ui != null && ui.gameObject.activeInHierarchy;
        if (found != loggedGuildUI) { loggedGuildUI = found; log.LogInfo(found ? "检测到公会战角色编队界面（编辑模式：" + ui.ὨὤὡὩὣὨὤὡὦὡὦ + "）" : "公会战角色编队界面已关闭"); }
        return found ? ui : null;
    }

    // 计划里有人的队伍号（从小到大）
    List<int> GuildTeams()
    {
        var teams = new List<int>();
        foreach (var token in Lineups())
        {
            var lineup = token as JObject;
            var chars = lineup == null ? null : lineup["chars"] as JArray;
            int team = lineup == null ? 0 : IntOr(lineup["team"], 0);
            if (team > 0 && chars != null && chars.Count > 0 && !teams.Contains(team)) teams.Add(team);
        }
        teams.Sort();
        return teams;
    }

    int GuildTeamNow()
    {
        var teams = GuildTeams();
        if (teams.Count == 0) return 0;
        return teams.Contains(guildPlanTeam) ? guildPlanTeam : teams[0];
    }

    static int GuildUnique(ὤὭὤὦὫὩὡὫὣὥὬ data)
    {
        try { CharTable table = data.ὫὫὦὥὡὫὣὩὩὫὠ(); return table == null ? 0 : table.UniqueCharId; } catch { return 0; }
    }

    static int UniqueOf(long who)
    {
        try
        {
            CharDBInfo character;
            if (!Roster().TryGetValue(who, out character)) return 0;
            var table = (CharTable)AccountSnapshot.Call("ὠὤὫὠὪὢὭὢὯὫὬ", "ὦὬὣὢὤὥὯὣὬὦὪ", character.Id);
            return table == null ? 0 : table.UniqueCharId;
        }
        catch { return 0; }
    }

    static string GuildName(ὤὭὤὦὫὩὡὫὣὥὬ data)
    {
        var mine = data as ὢὦὣὯὡὧὥὦὠὫὩ;
        if (mine != null) return CharName(mine.ὫὤὠὮὮὩὮὥὢὦὫ);
        try { CharTable table = data.ὫὫὦὥὡὫὣὩὩὫὠ(); return AccountSnapshot.Label(table.CharNameTextId) + "（支援）"; } catch { return "支援角色"; }
    }

    // 公会战首领禁用的服装（和角色列表上的「禁用」标记同一个判断）：当前服装被禁用、又没有可换的服装时，游戏不让选
    static bool GuildBanned(CharDBInfo character, out bool replaceable)
    {
        replaceable = false;
        try
        {
            var info = ὠὩὣὫὨὭὯὦὡὠὧ.ὪὥὣὫὣὧὢὭὡὪὪ;
            HashSet<int> set = info == null ? null : info.ὯὠὭὣὮὫὤὦὣὦὢ;
            if (set == null || set.Count == 0) return false;
            // 这个函数返回值元组，C# 5 接不住，用反射调用再取 Item1 / Item2
            object result = typeof(ὦὧὬὥὬὢὯὣὦὭὥ).GetMethod("ὭὤὤὪὢὢὯὥὧὦὫ", Any).Invoke(null, new object[] { character, set });
            bool banned = (bool)result.GetType().GetField("Item1").GetValue(result);
            replaceable = result.GetType().GetField("Item2").GetValue(result) != null;
            return banned;
        }
        catch { return false; }
    }

    sealed class GuildPick
    {
        public int Team;
        public List<long> Want = new List<long>();
        public List<ὤὭὤὦὫὩὡὫὣὥὬ> Drop = new List<ὤὭὤὦὫὩὡὫὣὥὬ>();
        public List<long> Add = new List<long>();
        public List<string> Notes = new List<string>();
    }

    // 算公会战这一队要移出谁、放入谁：不在计划里的自己的角色移出；支援角色和计划里的角色是同一人时移出，人数超过上限时从后往前让出
    GuildPick GuildPlan(GuildRaidTeamSettingUI ui)
    {
        var pick = new GuildPick { Team = GuildTeamNow() };
        if (pick.Team == 0) return pick;
        var roster = Roster();
        foreach (var token in Lineups())
        {
            var lineup = token as JObject;
            if (lineup == null || IntOr(lineup["team"], 0) != pick.Team) continue;
            foreach (var entry in (lineup["chars"] as JArray ?? new JArray()))
            {
                long who;
                if (!(entry is JObject) || !long.TryParse((string)entry["char"], out who)) continue;
                CharDBInfo character;
                if (!roster.TryGetValue(who, out character)) { pick.Notes.Add((string)entry["name"] + "：角色不在当前账号，跳过"); continue; }
                if (!pick.Want.Contains(who)) pick.Want.Add(who);
            }
        }
        var wantUnique = new HashSet<int>(pick.Want.Select(UniqueOf).Where(id => id != 0));
        var keep = new List<ὤὭὤὦὫὩὡὫὣὥὬ>();
        foreach (var data in ui.ὨὭὡὩὩὦὨὠὬὪὡ.ToList())
        {
            var mine = data as ὢὦὣὯὡὧὥὦὠὫὩ;
            if (mine != null) { if (pick.Want.Contains(mine.ὫὤὠὮὮὩὮὥὢὦὫ)) keep.Add(data); else pick.Drop.Add(data); continue; }
            int unique = GuildUnique(data);
            if (unique != 0 && wantUnique.Contains(unique)) { pick.Drop.Add(data); pick.Notes.Add(GuildName(data) + "：和计划里的角色是同一人，要移出"); continue; }
            keep.Add(data);
        }
        pick.Add = pick.Want.Where(who => !keep.Any(data => { var mine = data as ὢὦὣὯὡὧὥὦὠὫὩ; return mine != null && mine.ὫὤὠὮὮὩὮὥὢὦὫ == who; })).ToList();
        int cap = ὠὩὣὫὨὭὯὦὡὠὧ.ὮὩὮὯὡὬὠὮὡὮὭ();
        int over = keep.Count + pick.Add.Count - cap;
        for (int i = keep.Count - 1; i >= 0 && over > 0; i--)
        {
            if (keep[i] is ὢὦὣὯὡὧὥὦὠὫὩ) continue;
            pick.Drop.Add(keep[i]);
            pick.Notes.Add(GuildName(keep[i]) + "：给计划里的角色让出位置（公会战最多 " + cap + " 人）");
            keep.RemoveAt(i);
            over--;
        }
        if (over > 0)
        {
            pick.Notes.Add("计划 " + pick.Want.Count + " 人，超过公会战 " + cap + " 人上限，最后 " + over + " 人放不进");
            pick.Add = pick.Add.Take(Math.Max(0, pick.Add.Count - over)).ToList();
        }
        foreach (long who in pick.Add.ToList())
        {
            bool replaceable;
            if (!GuildBanned(roster[who], out replaceable)) continue;
            if (replaceable) { pick.Notes.Add(CharName(who) + "：当前服装本期首领禁用，放入后保存时游戏会要求换成可用的服装"); continue; }
            pick.Notes.Add(CharName(who) + "：本期首领禁用了这个角色的服装（没有可换的），游戏不让上阵，跳过");
            pick.Add.Remove(who);
        }
        return pick;
    }

    int GuildDiff(GuildRaidTeamSettingUI ui, List<string> lines)
    {
        var teams = GuildTeams();
        if (teams.Count == 0) return 0;
        var pick = GuildPlan(ui);
        lines.Add("公会战只有一支队，用计划队伍 " + pick.Team + (teams.Count > 1 ? "（计划里有 " + teams.Count + " 队，可在上面切换）" : ""));
        lines.AddRange(pick.Notes);
        int changes = pick.Drop.Count + pick.Add.Count;
        var now = ui.ὨὭὡὩὩὦὨὠὬὪὡ.Select(GuildName).ToArray();
        var want = pick.Want.Select(CharName).ToArray();
        if (changes == 0) lines.Add("队伍：已与计划一致");
        else lines.Add("队伍：" + (now.Length == 0 ? "空" : string.Join("、", now)) + " → " + (want.Length == 0 ? "空" : string.Join("、", want)));
        return changes;
    }

    // 游戏角色列表里现成的那一项（服装为 0 或就是当前穿的服装，选中时不会触发换装）；列表还没建好就按游戏自己的写法新建一项
    static ὢὦὣὯὡὧὥὦὠὫὩ GuildCandidate(GuildRaidTeamSettingUI ui, long who, CharDBInfo character)
    {
        try
        {
            var field = typeof(GuildRaidTeamSettingUI).GetField("ὢὯὯὨὢὨὪὩὧὥὣ", BindingFlags.NonPublic | BindingFlags.Instance);
            var lists = field == null ? null : field.GetValue(ui) as Dictionary<ὬὡὤὧὡὬὡὮὩὫὧ, List<ὤὭὤὦὫὩὡὫὣὥὬ>>;
            List<ὤὭὤὦὫὩὡὫὣὥὬ> list;
            if (lists != null && lists.TryGetValue(ὬὡὤὧὡὬὡὮὩὫὧ.MY_CHAR, out list) && list != null)
                foreach (var data in list)
                {
                    var mine = data as ὢὦὣὯὡὧὥὦὠὫὩ;
                    if (mine != null && !mine.ὦὨὩὫὯὤὠὤὡὡὮ && mine.ὫὤὠὮὮὩὮὥὢὦὫ == who && (mine.ὧὫὨὢὢὥὫὢὪὫὡ == 0L || mine.ὧὫὨὢὢὥὫὢὪὫὡ == character.UseCostume)) return mine;
                }
        }
        catch { }
        return new ὢὦὣὯὡὧὥὦὠὫὩ(ὬὡὤὧὡὬὡὮὩὫὧ.MY_CHAR, false, 0, 0, who, 0L);
    }

    void ApplyGuildLineup(GuildRaidTeamSettingUI ui)
    {
        if (!ui.ὨὤὡὩὣὨὤὡὦὡὦ) { lineupStatus = "请先在公会战「角色编队」里进入编辑模式（出现「恢复 / 取消 / 确认」按钮时）再点"; return; }
        var pick = GuildPlan(ui);
        if (pick.Team == 0) { lineupStatus = "计划里没有阵容：在格鲁菲终端「配队」页重新同步一次"; return; }
        log.LogInfo("按计划上阵（公会战）：计划队伍 " + pick.Team + "，移出 " + pick.Drop.Count + " 人，放入 " + pick.Add.Count + " 人");
        // 第一步：移出（OnUnselected 只改界面的已选列表，格子统一由 UpdateGrid 按已选列表重画）
        foreach (var data in pick.Drop) ui.OnUnselected(data);
        if (pick.Drop.Count > 0) ui.UpdateGrid(true);
        // 第二步：按计划顺序放入，界面自己挑第一个空格
        var roster = Roster();
        int cap = ὠὩὣὫὨὭὯὦὡὠὧ.ὮὩὮὯὡὬὠὮὡὮὭ();
        int added = 0;
        var failed = new List<string>();
        foreach (long who in pick.Add)
        {
            var selected = ui.ὨὭὡὩὩὦὨὠὬὪὡ;
            if (selected.Count >= cap) { failed.Add(CharName(who) + "（已满 " + cap + " 人）"); continue; }
            int unique = UniqueOf(who);
            if (unique != 0 && selected.Any(data => GuildUnique(data) == unique)) { failed.Add(CharName(who) + "（队里已有同一角色）"); continue; }
            int before = selected.Count;
            ui.OnSelected(GuildCandidate(ui, who, roster[who]));
            if (ui.ὨὭὡὩὩὦὨὠὬὪὡ.Count > before) added++;
            else failed.Add(CharName(who) + "（界面没有接受）");
        }
        nextView = 0f;
        lineupStatus = "公会战：移出 " + pick.Drop.Count + " 人，放入 " + added + " 人" + (failed.Count > 0 ? "；没放进：" + string.Join("、", failed.ToArray()) : "")
            + "。检查站位后点游戏右下角「确认」保存；不满意点「恢复」或「取消」。";
        log.LogInfo(lineupStatus);
    }

    JArray Teams() { return plan == null ? new JArray() : (plan["teams"] as JArray ?? new JArray()); }
    JArray Tasks() { return plan == null ? new JArray() : (plan["tasks"] as JArray ?? new JArray()); }

    // ---------- 一键穿戴 ----------
    sealed class Move { public long Char; public int Slot; public EquipDBInfo Item; }

    // 计算某队的变更：只处理计划里指定了实例、且装备仍存在、部位一致的槽位
    List<Move> Moves(int teamIndex, List<string> lines)
    {
        var moves = new List<Move>();
        var team = Teams()[teamIndex];
        var gear = AllGear();
        var roster = Roster();
        var taken = new HashSet<long>();
        foreach (var member in (JArray)team["members"])
        {
            long who = long.Parse((string)member["char"]);
            if (!roster.ContainsKey(who)) { if (lines != null) lines.Add((string)member["name"] + "：角色不在当前账号，跳过"); continue; }
            var slots = (JArray)member["slots"];
            for (int slot = 0; slot < 5 && slot < slots.Count; slot++)
            {
                if (slots[slot].Type == JTokenType.Null) continue;
                long index = long.Parse((string)slots[slot]);
                var item = gear.FirstOrDefault(entry => entry.InvenIndex == index);
                if (item == null || SlotOf(item) != slot || !taken.Add(index))
                {
                    if (lines != null) lines.Add((string)member["name"] + " · " + SlotNames[slot] + "：计划中的装备已不存在或部位不符，跳过");
                    continue;
                }
                if (item.UseChar == who) continue;
                moves.Add(new Move { Char = who, Slot = slot, Item = item });
                if (lines != null)
                {
                    var old = gear.FirstOrDefault(entry => entry.UseChar == who && SlotOf(entry) == slot);
                    lines.Add((string)member["name"] + " · " + SlotNames[slot] + "：" + (old == null ? "空" : NameOf(old)) + " → " + NameOf(item)
                        + (item.UseChar > 0 ? "（从 " + CharName(item.UseChar) + " 身上取下）" : ""));
                }
            }
        }
        return moves;
    }

    // 计划里留空（null = 不动）的部位：角色现在身上也没有装备时提示，附上计划给的原因（如「建议制作」）
    List<string> Gaps(int teamIndex)
    {
        var result = new List<string>();
        var team = Teams()[teamIndex];
        var gear = AllGear();
        foreach (var member in (JArray)team["members"])
        {
            long who;
            if (!long.TryParse((string)member["char"], out who)) continue;
            var slots = (JArray)member["slots"];
            var warn = member["warn"] as JArray;
            for (int slot = 0; slot < 5 && slot < slots.Count; slot++)
            {
                if (slots[slot].Type != JTokenType.Null) continue;
                int s = slot;
                if (gear.Any(entry => entry.UseChar == who && SlotOf(entry) == s)) continue;
                string why = "";
                if (warn != null)
                    foreach (var w in warn) { string text = (string)w; if (text != null && text.StartsWith(SlotNames[slot] + "：")) { why = text.Substring(SlotNames[slot].Length + 1); break; } }
                result.Add((string)member["name"] + " · " + SlotNames[slot] + " 空着" + (why.Length > 0 ? "（" + why + "）" : ""));
            }
        }
        return result;
    }

    static EquipBatchUseInfo Loadout(long who, EquipDBInfo[] gear)
    {
        var info = new EquipBatchUseInfo { CharInvenIndex = who };
        for (int i = 0; i < 5; i++) info.EquipInvenIndex.Add(0L);
        foreach (var item in gear.Where(entry => entry.UseChar == who))
        {
            int slot = SlotOf(item);
            if (slot >= 0 && slot < 5) info.EquipInvenIndex[slot] = item.InvenIndex;
        }
        return info;
    }

    static int BatchSize()
    {
        try
        {
            var property = AccountSnapshot.Client.GetType("ὭὣὫὢὬὡὪὫὤὫὤ", true).GetProperty("ὦὫὨὤὤὫὡὮὣὢὥ", Any);
            int size = (int)property.GetValue(null, null);
            return Math.Max(1, Math.Min(10, size));
        }
        catch { return 5; }
    }

    void Enqueue(List<EquipBatchUseInfo> list)
    {
        int size = BatchSize();
        for (int i = 0; i < list.Count; i += size) sendQueue.Enqueue(list.GetRange(i, Math.Min(size, list.Count - i)));
    }

    void StartEquip(int teamIndex)
    {
        if (tradeRunning) { equipStatus = "没开始：跑商正在进行"; equipLevel = 1; return; }
        if (craftRunning) { equipStatus = "没开始：" + CraftPlanBlockText; equipLevel = 1; return; }   // F10「按锻造清单制作」在跑（DailyCraft.cs）
        var moves = Moves(teamIndex, null);
        log.LogInfo("一键穿戴：玩家点了「确认穿戴」，队伍 " + (teamIndex + 1) + "，" + moves.Count + " 件变更");
        if (moves.Count == 0) { equipStatus = "这一队已经穿好了"; equipLevel = 0; return; }
        var gear = AllGear();
        // 第一步：把要被取走的装备从原主身上卸下（原主其余部位不动）
        var movingIndex = new HashSet<long>(moves.Select(move => move.Item.InvenIndex));
        var clear = new List<EquipBatchUseInfo>();
        foreach (long donor in moves.Where(move => move.Item.UseChar > 0).Select(move => move.Item.UseChar).Distinct())
        {
            var info = Loadout(donor, gear);
            for (int i = 0; i < 5; i++) if (movingIndex.Contains(info.EquipInvenIndex[i])) info.EquipInvenIndex[i] = 0L;
            clear.Add(info);
        }
        sendQueue = new Queue<List<EquipBatchUseInfo>>();
        Enqueue(clear);
        phase = 1;
        runTeam = teamIndex;
        equipStatus = clear.Count > 0 ? "正在从原主身上卸下 " + movingIndex.Count + " 件…" : "正在穿戴…";
        if (sendQueue.Count == 0) QueueWear();
    }

    // 第二步：按卸下后的实时状态整套穿上
    void QueueWear()
    {
        phase = 2;
        var moves = Moves(runTeam, null);
        var gear = AllGear();
        var wear = new List<EquipBatchUseInfo>();
        foreach (var group in moves.GroupBy(move => move.Char))
        {
            var info = Loadout(group.Key, gear);
            foreach (var move in group) info.EquipInvenIndex[move.Slot] = move.Item.InvenIndex;
            wear.Add(info);
        }
        Enqueue(wear);
        equipStatus = "正在穿戴 " + moves.Count + " 件…";
        if (sendQueue.Count == 0) Finish("没有需要穿戴的变更");
    }

    void Pump()
    {
        nextView = 0f;
        if (sendQueue.Count == 0)
        {
            if (phase == 1) QueueWear();
            else FinishAndCheck("请求已发完，等服务器回读核对…");
            return;
        }
        var batch = sendQueue.Dequeue();
        waiting = true;
        waitStart = Time.realtimeSinceStartup;
        try
        {
            var method = AccountSnapshot.Client.GetType(GearMgr, true).GetMethods(Any).Single(m => m.Name == "ὦὦὫὦὥὮὧὩὮὫὮ" && m.GetParameters().Length == 3);
            Action<bool> done = ok =>
            {
                waiting = false;
                if (!ok) Finish("服务器拒绝了穿戴请求，已停止（已完成的部分保留）", 2);
            };
            method.Invoke(null, new object[] { batch, done, true });
        }
        catch (Exception error)
        {
            waiting = false;
            Finish("穿戴失败：" + (error.InnerException ?? error).Message, 2);
            log.LogError(error);
        }
    }

    void Finish(string message, int level = 1)
    {
        sendQueue = null;
        phase = 0;
        runTeam = -1;
        waiting = false;
        equipStatus = message;
        equipLevel = level;
    }

    // 发完（或超时停下）后登记回读核对：服务器上的实际穿戴和计划对上了才说「穿好了」
    void FinishAndCheck(string message)
    {
        int team = runTeam;
        string label = team >= 0 && team < Teams().Count ? (string)Teams()[team]["label"] : "这一队";
        Finish(message);
        if (!gameReady || team < 0) return;
        equipCheckTeam = team;
        equipCheckLabel = label;
    }

    // ---------- 末日之书一键穿戴 ----------
    sealed class DoomMove { public long Char; public int Slot; public long Item; public long Donor; }

    static Dictionary<long, ContentsCharItemInfo> DoomCache()
    {
        return AccountSnapshot.Client.GetType(DoomMgr, true).GetField("ὬὠὩὤὥὤὫὣὩὯὤ", Any).GetValue(null) as Dictionary<long, ContentsCharItemInfo>;
    }

    // 游戏保存末日之书装备时每件都带的类型编号（装备表里的字段），查不到返回 -1
    static readonly Dictionary<int, int> doomTypeCache = new Dictionary<int, int>();
    static int DoomType(EquipDBInfo item)
    {
        int type;
        if (doomTypeCache.TryGetValue(item.BaseInfo.Id, out type)) return type;
        type = -1;
        try
        {
            var row = AccountSnapshot.Call(GearData, "ὯὭὫὧὢὪὣὡὬὧὥ", item.BaseInfo.Id);
            if (row != null) type = (int)row.GetType().GetField("ὥὪὬὬὠὠὢὪὦὭὪ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(row);
        }
        catch { }
        if (type >= 0) doomTypeCache[item.BaseInfo.Id] = type;
        return type;
    }

    static Dictionary<long, EquipDBInfo> GearByIndex()
    {
        var byIndex = new Dictionary<long, EquipDBInfo>();
        foreach (var entry in AllGear()) byIndex[entry.InvenIndex] = entry;
        return byIndex;
    }

    // 末日缓存里还挂着、背包里已经没有的装备（多半被分解了：分解拦截在没进过末日界面时看不到末日穿戴）
    static int DoomDangling(Dictionary<long, ContentsCharItemInfo> cache, Dictionary<long, EquipDBInfo> byIndex)
    {
        int count = 0;
        if (cache == null) return 0;
        foreach (var pair in cache)
            foreach (var equip in pair.Value.EquipInfo)
                if (equip.EquipInvenIndex > 0 && !byIndex.ContainsKey(equip.EquipInvenIndex)) count++;
        return count;
    }

    // 按游戏的格式重建一个角色的末日装备（同游戏的 ὢὢὡὦὨὪὯὫὣὨὨ）：5 条、第 i 条类型为 i，装备按装备表类型放进对应那条；
    // 背包里没有的、类型读不到或撞格的、已经算在别人身上的，都清成空格并记进 fixes
    static ContentsCharItemInfo DoomNormalize(ContentsCharItemInfo source, Dictionary<long, EquipDBInfo> byIndex, HashSet<long> used, List<string> fixes)
    {
        var info = new ContentsCharItemInfo { CharInvenIndex = source.CharInvenIndex, ConnectPotentialCostume = source.ConnectPotentialCostume };
        for (int i = 0; i < 5; i++) info.EquipInfo.Add(new ContentsEquipDBInfo { EquipInvenIndex = 0L, EquipType = i });
        string who = CharName(source.CharInvenIndex);
        foreach (var equip in source.EquipInfo)
        {
            long index = equip.EquipInvenIndex;
            if (index <= 0) continue;
            EquipDBInfo item;
            if (!byIndex.TryGetValue(index, out item)) { fixes.Add(who + "：装备 " + index + " 已不在背包，清成空格"); continue; }
            int type = DoomType(item);
            if (type < 0 || type > 4) { fixes.Add(who + "：读不到「" + NameOf(item) + "」的装备类型，清成空格"); continue; }
            if (info.EquipInfo[type].EquipInvenIndex != 0) { fixes.Add(who + "：「" + NameOf(item) + "」和同类型装备撞格，清成空格"); continue; }
            if (!used.Add(index)) { fixes.Add(who + "：「" + NameOf(item) + "」同时挂在别人身上，清成空格"); continue; }
            info.EquipInfo[type].EquipInvenIndex = index;
        }
        return info;
    }

    static bool DoomSame(ContentsCharItemInfo a, ContentsCharItemInfo b)
    {
        if (a.EquipInfo.Count != 5 || b.EquipInfo.Count != 5) return false;
        for (int i = 0; i < 5; i++)
            if (a.EquipInfo[i].EquipType != i || b.EquipInfo[i].EquipType != i || a.EquipInfo[i].EquipInvenIndex != b.EquipInfo[i].EquipInvenIndex) return false;
        return true;
    }

    static string DoomText(ContentsCharItemInfo info)
    {
        return info.CharInvenIndex + "[" + string.Join(",", info.EquipInfo.Select(equip => equip.EquipType + ":" + equip.EquipInvenIndex).ToArray()) + "]";
    }

    // 计算末日之书的变更：只处理计划里指定了实例、装备仍存在、部位一致的格子；
    // 客户端还没有末日之书数据（这次登录没进过末日之书界面）时返回 null
    List<DoomMove> DoomMoves(List<string> lines)
    {
        var moves = new List<DoomMove>();
        if (doomPlan == null) return moves;
        var cache = DoomCache();
        if (cache == null || cache.Count == 0) return null;
        var byIndex = new Dictionary<long, EquipDBInfo>();
        foreach (var entry in AllGear()) byIndex[entry.InvenIndex] = entry;
        var roster = Roster();
        var owner = new Dictionary<long, long>();
        foreach (var pair in cache)
            foreach (var equip in pair.Value.EquipInfo)
                if (equip.EquipInvenIndex > 0) owner[equip.EquipInvenIndex] = pair.Key;
        var taken = new HashSet<long>();
        int offRoster = 0;
        foreach (var member in (doomPlan["members"] as JArray ?? new JArray()))
        {
            string name = (string)member["name"] ?? "?";
            long who;
            if (member["char"] == null || !long.TryParse(member["char"].ToString(), out who) || !roster.ContainsKey(who))
            {
                if (lines != null) lines.Add(name + "：角色不在当前账号，跳过");
                continue;
            }
            var slots = member["slots"] as JArray;
            if (slots == null) continue;
            // 游戏只给末日之书名单里的角色存装备（新服装入名单时游戏自己加），名单外的发了也不会生效：不算进「需换」
            if (!cache.ContainsKey(who))
            {
                int planned = slots.Count(token => token.Type != JTokenType.Null);
                offRoster += planned;
                if (lines != null && planned > 0) lines.Add(name + "：不在末日之书名单里（游戏只给名单里的角色存装备），" + planned + " 件跳过");
                continue;
            }
            for (int slot = 0; slot < 5 && slot < slots.Count; slot++)
            {
                if (slots[slot].Type == JTokenType.Null) continue;
                long index;
                EquipDBInfo item;
                if (!long.TryParse(slots[slot].ToString(), out index) || !byIndex.TryGetValue(index, out item) || SlotOf(item) != slot || !taken.Add(index))
                {
                    if (lines != null) lines.Add(name + " · " + SlotNames[slot] + "：计划中的装备已不存在或部位不符，跳过");
                    continue;
                }
                long donor;
                if (!owner.TryGetValue(index, out donor)) donor = 0;
                if (donor == who) continue;
                moves.Add(new DoomMove { Char = who, Slot = slot, Item = index, Donor = donor });
                if (lines != null)
                {
                    string old = "空";
                    ContentsCharItemInfo mine;
                    if (cache.TryGetValue(who, out mine))
                        foreach (var equip in mine.EquipInfo)
                        {
                            EquipDBInfo worn;
                            if (equip.EquipInvenIndex > 0 && byIndex.TryGetValue(equip.EquipInvenIndex, out worn) && SlotOf(worn) == slot) { old = NameOf(worn); break; }
                        }
                    lines.Add(name + " · " + SlotNames[slot] + "：" + old + " → " + NameOf(item) + (donor > 0 ? "（从 " + CharName(donor) + " 身上取下）" : ""));
                }
            }
        }
        doomOffRoster = offRoster;
        return moves;
    }

    // 算出发给服务器的两步内容（只发有变化的角色）：
    //   清格：有变化的角色先只留「最终还在原格」的装备，其余清掉——被别人取走的装备先从原主身上卸下，缓存里已分解的也一并清掉
    //   穿戴：有变化的角色的最终状态
    // 发之前整体核对：每人 5 格且类型对位、每件装备都在背包、类型对得上、只在一个人身上；不过就一件都不发
    sealed class DoomJob
    {
        public List<ContentsCharItemInfo> Clear = new List<ContentsCharItemInfo>();
        public List<ContentsCharItemInfo> Wear = new List<ContentsCharItemInfo>();
        public List<string> Fixes = new List<string>();
        public int Skipped;
    }

    DoomJob DoomBuild(List<DoomMove> moves)
    {
        var cache = DoomCache();
        if (cache == null || cache.Count == 0) throw new Exception("客户端还没有末日之书数据：先进入一次游戏「末日之书」界面");
        var byIndex = GearByIndex();
        var job = new DoomJob();
        var used = new HashSet<long>();
        var now = new Dictionary<long, ContentsCharItemInfo>();
        foreach (var pair in cache) now[pair.Key] = DoomNormalize(pair.Value, byIndex, used, job.Fixes);
        var after = new Dictionary<long, ContentsCharItemInfo>();
        var holder = new Dictionary<long, long>();
        foreach (var pair in now)
        {
            after[pair.Key] = pair.Value.Clone();
            foreach (var equip in pair.Value.EquipInfo) if (equip.EquipInvenIndex > 0) holder[equip.EquipInvenIndex] = pair.Key;
        }
        foreach (var move in moves)
        {
            ContentsCharItemInfo mine;
            // 游戏只给末日之书名单里的角色存装备（新服装入名单时游戏自己加），名单外的不新建
            if (!after.TryGetValue(move.Char, out mine)) { job.Skipped++; continue; }
            EquipDBInfo item;
            if (!byIndex.TryGetValue(move.Item, out item)) continue;
            int type = DoomType(item);
            if (type < 0 || type > 4) throw new Exception("读不到「" + NameOf(item) + "」的装备类型");
            long from;
            if (holder.TryGetValue(move.Item, out from))
                foreach (var equip in after[from].EquipInfo) if (equip.EquipInvenIndex == move.Item) equip.EquipInvenIndex = 0L;
            var target = mine.EquipInfo[type];
            if (target.EquipInvenIndex > 0) holder.Remove(target.EquipInvenIndex);
            target.EquipInvenIndex = move.Item;
            holder[move.Item] = move.Char;
        }
        var seen = new HashSet<long>();
        foreach (var pair in after)
        {
            if (pair.Value.EquipInfo.Count != 5) throw new Exception("核对失败：" + CharName(pair.Key) + " 不是 5 个格子");
            for (int i = 0; i < 5; i++)
            {
                var equip = pair.Value.EquipInfo[i];
                if (equip.EquipType != i) throw new Exception("核对失败：" + CharName(pair.Key) + " 第 " + (i + 1) + " 格类型错位");
                if (equip.EquipInvenIndex == 0) continue;
                EquipDBInfo item;
                if (!byIndex.TryGetValue(equip.EquipInvenIndex, out item)) throw new Exception("核对失败：" + CharName(pair.Key) + " 身上有背包里不存在的装备");
                if (DoomType(item) != i) throw new Exception("核对失败：「" + NameOf(item) + "」放错了格子");
                if (!seen.Add(equip.EquipInvenIndex)) throw new Exception("核对失败：「" + NameOf(item) + "」同时在两个角色身上");
            }
        }
        foreach (var pair in after)
        {
            var raw = cache[pair.Key];
            if (DoomSame(raw, pair.Value)) continue;
            var current = now[pair.Key];
            var clear = current.Clone();
            var kept = new HashSet<long>();
            for (int i = 0; i < 5; i++)
            {
                long worn = current.EquipInfo[i].EquipInvenIndex;
                if (worn != 0 && worn != pair.Value.EquipInfo[i].EquipInvenIndex) clear.EquipInfo[i].EquipInvenIndex = 0L;
                else if (worn != 0) kept.Add(worn);
            }
            // 服务器上现在这人身上有、清格后不留的（被取走的、要换掉的、已分解的），就要先发一次清格
            if (raw.EquipInfo.Any(equip => equip.EquipInvenIndex != 0 && !kept.Contains(equip.EquipInvenIndex))) job.Clear.Add(clear);
            job.Wear.Add(pair.Value);
        }
        return job;
    }

    void StartDoom()
    {
        doomBatchNo = 0;
        doomAccepted = 0;
        doomExpect = null;
        try
        {
            if (!gameReady) { doomStatus = "游戏数据未载入，不能穿戴"; doomLevel = 1; return; }
            if (tradeRunning) { doomStatus = "没开始：跑商正在进行"; doomLevel = 1; return; }
            if (craftRunning) { doomStatus = "没开始：" + CraftPlanBlockText; doomLevel = 1; return; }   // F10「按锻造清单制作」在跑（DailyCraft.cs）
            var moves = DoomMoves(null);
            if (moves == null) { doomStatus = "客户端还没有末日之书数据：先进入一次游戏「末日之书」界面再点"; doomLevel = 1; return; }
            var job = DoomBuild(moves);
            log.LogInfo("末日之书一键穿戴：玩家点了「确认穿戴」，计划变更 " + moves.Count + " 件；清格 " + job.Clear.Count + " 人、穿戴 " + job.Wear.Count + " 人；缓存修正 " + job.Fixes.Count + " 处；角色不在末日名单 " + (doomOffRoster + job.Skipped) + " 件（不发）；批大小 " + BatchSize());
            foreach (var line in job.Fixes) log.LogInfo("末日之书缓存修正：" + line);
            if (job.Wear.Count == 0) { doomStatus = "没有要发给服务器的变更（角色都不在末日之书名单里）"; doomLevel = 1; return; }
            doomQueue = new Queue<List<ContentsCharItemInfo>>();
            DoomEnqueue(job.Clear, true);
            doomWear = job.Wear;
            if (doomQueue.Count == 0) { DoomEnqueue(doomWear, true); doomWear = null; }
            doomLevel = 1;
            doomStatus = job.Clear.Count > 0 ? "第一步：先清掉 " + job.Clear.Count + " 人要换掉的格子…" : "正在给 " + job.Wear.Count + " 人穿戴末日之书装备…";
        }
        catch (Exception error)
        {
            DoomFinish("末日之书穿戴没有发出：" + (error.InnerException ?? error).Message);
            log.LogError(error);
        }
    }

    // 批大小用游戏自己分批保存时的值（common 表 EquipmentOnceClear）；probe = 第一批只放 1 人试探，被拒时影响最小
    void DoomEnqueue(List<ContentsCharItemInfo> list, bool probe)
    {
        int size = BatchSize();
        int start = 0;
        if (probe && list.Count > 0) { doomQueue.Enqueue(list.GetRange(0, 1)); start = 1; }
        for (int i = start; i < list.Count; i += size) doomQueue.Enqueue(list.GetRange(i, Math.Min(size, list.Count - i)));
    }

    void DoomPump()
    {
        nextDoomCount = 0f;
        if (doomQueue.Count == 0)
        {
            if (doomWear != null)
            {
                var wear = doomWear;
                doomWear = null;
                DoomEnqueue(wear, doomAccepted == 0);
                doomStatus = "第二步：给 " + wear.Count + " 人穿戴末日之书装备…";
                if (doomQueue.Count == 0) DoomFinish("没有需要穿戴的变更");
                return;
            }
            DoomCommit();
            DoomFinish("请求已发完（" + doomBatchNo + " 批，服务器都回了 ok），等服务器回读核对…");
            log.LogInfo("末日之书一键穿戴请求发完：" + doomBatchNo + " 批、" + doomAccepted + " 人次，接着回读核对");
            return;
        }
        var batch = doomQueue.Dequeue();
        int number = ++doomBatchNo;
        string text = string.Join("；", batch.Select(info => DoomText(info)).ToArray());
        log.LogInfo("末日之书保存第 " + number + " 批（" + batch.Count + " 人）：" + text);
        doomWaiting = true;
        doomWaitStart = Time.realtimeSinceStartup;
        try
        {
            var method = AccountSnapshot.Client.GetType(DoomMgr, true).GetMethods(Any).Single(m => m.Name == "ὮὭὪὬὩὦὧὬὪὭὦ" && m.GetParameters().Length == 2);
            Action<bool> done = ok =>
            {
                try
                {
                    doomWaiting = false;
                    if (doomQueue == null) return; // 已经停了（超时 / 断线），晚到的回应不再处理
                    if (!ok)
                    {
                        log.LogError("末日之书保存第 " + number + " 批被服务器拒收：" + text);
                        DoomFinish("服务器拒收了第 " + number + " 批（内容已写进 BepInEx 日志），已停止；之前回了 ok 的 " + doomAccepted + " 人次待核对", 2);
                        return;
                    }
                    doomAccepted += batch.Count;
                    DoomExpect(batch);
                    // 游戏的保存方法不改本地缓存（界面自己改），这里把服务器回了 ok 的内容写回去，下一批和界面都按新状态算；
                    // 写进去的是助手自己的内容，不算服务器数据：回读核对之前面板不说「穿好了」
                    doomTrusted = false;
                    var cache = DoomCache();
                    if (cache != null) foreach (var info in batch) cache[info.CharInvenIndex] = info.Clone();
                }
                catch (Exception error) { DoomFinish("末日之书保存回调出错：" + error.Message); }
            };
            method.Invoke(null, new object[] { batch, done });
        }
        catch (Exception error)
        {
            doomWaiting = false;
            DoomFinish("末日之书穿戴失败：" + (error.InnerException ?? error).Message);
            log.LogError(error);
        }
    }

    // 游戏批量保存完会把整份结果提交回原始列表（ὫὮὩὬὦὩὧὠὮὠὨ），末日界面打开时从原始列表重建工作字典；
    // 不提交的话重开界面会显示旧状态，界面里再保存还会把旧状态发回服务器
    void DoomCommit()
    {
        try
        {
            var cache = DoomCache();
            if (cache == null || doomAccepted == 0) return;
            var list = cache.Values.Select(info => info.Clone()).ToList();
            var method = AccountSnapshot.Client.GetType(DoomMgr, true).GetMethods(Any).Single(m => m.Name == "ὫὮὩὬὦὩὧὠὮὠὨ" && m.GetParameters().Length == 1);
            method.Invoke(null, new object[] { list });
        }
        catch (Exception error) { log.LogWarning("末日之书结果提交回游戏列表失败（服务器上已保存的不受影响，重新登录即可看到）：" + (error.InnerException ?? error).Message); }
    }

    // 发过请求的（不管做完、超时还是中途停）都登记一次回读核对；断线时 gameReady 已是 false，不登记
    void DoomFinish(string message, int level = 1)
    {
        doomQueue = null;
        doomWear = null;
        doomWaiting = false;
        doomStatus = message;
        doomLevel = level;
        nextDoomCount = 0f;
        if (gameReady && doomBatchNo > 0) doomCheckPending = true;
    }

    // ---------- 本地装备锁 ----------
    void ReadLocks()
    {
        if (!File.Exists(locksPath)) { if (lockedGear.Count > 0) lockedGear = new Dictionary<long, string>(); return; }
        var stamp = File.GetLastWriteTimeUtc(locksPath);
        if (stamp == locksStamp) return;
        var map = new Dictionary<long, string>();
        foreach (var property in JObject.Parse(File.ReadAllText(locksPath)).Properties())
        {
            long id;
            if (!long.TryParse(property.Name, out id)) continue;
            var value = property.Value as JObject;
            string text = value == null ? "" : (string)value["item"] + " · 锁给 " + (string)value["name"] + "（" + (string)value["reason"] + "）";
            map[id] = text;
        }
        lockedGear = map;
        locksStamp = stamp; // 解析成功才记下，读到一半失败时下次重读
    }

    // 「仍要继续」：从 gear-locks.json 删掉这件，规划器装备页随之解除锁定
    void ReleaseLock(long id)
    {
        try
        {
            releasedLocks.Add(id);
            if (File.Exists(locksPath))
            {
                var data = JObject.Parse(File.ReadAllText(locksPath));
                data.Remove(id.ToString());
                WriteAtomic(locksPath, data.ToString(Newtonsoft.Json.Formatting.None));
            }
            lockStatus = "已解除本地锁，格鲁菲终端会同步取消锁定";
        }
        catch (Exception error) { lockStatus = "解除本地锁失败：" + error.Message; }
        lockAlert = 0;
    }

    // 洗已锁装备的红框提醒（10 分钟内有效）；调用方（养成页）负责外框
    bool LockAlertActive() { return lockAlert > 0 && (DateTime.Now - lockAlertAt).TotalMinutes <= 10; }

    void DrawLockAlert(Color bad, Color muted)
    {
        if (!LockAlertActive()) { if (lockStatus != "") GUILayout.Label(lockStatus, Colored(muted, false)); return; }
        string text;
        if (!lockedGear.TryGetValue(lockAlert, out text)) text = "#" + lockAlert;
        Heading("⚠ 正在洗一件已锁定的装备", bad);
        GUILayout.Label(text, Colored(Color.white, true));
        GUILayout.Label("这件在格鲁菲终端里判为完美适配并锁定了。助手只能提醒，拦不下这次洗练：结果出来后请选「保留原词条」，以后别再洗它。", Colored(bad, false));
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("知道了", PrimaryButton())) lockAlert = 0;
        if (GUILayout.Button("仍要继续（解除本地锁）")) ReleaseLock(lockAlert);
        GUILayout.EndHorizontal();
    }

    // ---------- 战斗：按攻略排轴调整站位 / 服装 / 行动顺序 ----------
    // 每回合点一次：换到攻略本回合的站位，按攻略选好每人的技能服装或普攻，排好行动顺序；只改客户端，不发请求。
    // Unit：战术教材里直接记场上单位（官方固定角色的实例号和账号对不上）；BurstCap：该服装允许的爆发等级，-1 = 按背包服装查
    sealed class GuideAct { public long Char; public string Name; public long Costume; public string CostumeName; public int Burst; public int Order; public int Pos; public bool Skill; public bool Missing; public bool Pet; public object Unit; public int BurstCap = -1; public bool Tactic; public string Act = ""; public bool Repel { get { return Act == "repel"; } } }
    bool inBattle;
    int battleTurn, roundShift, gridCols = 3, guideTeam = -1;
    List<List<GuideAct>> guideRounds = new List<List<GuideAct>>();
    List<string> battleLines = new List<string>();
    string battleStatus = "";
    // 魔兽讨伐等多队模式：记录本场每个游戏回合是攻略哪一队在场，用「本队第几次上场」对攻略回合
    object trackBpm;
    int trackLastTurn;
    float nextTrack;
    readonly Dictionary<int, int> teamAtTurn = new Dictionary<int, int>();

    JObject GuidePlan() { return plan == null ? null : plan["guide"] as JObject; }
    // 本场实际用的攻略：认出战术教材某一关时是那一关，否则是配装计划里的轴
    JObject activeGuide;
    int tacticStage = -1, blueBefore;
    string tacticNote = "";
    string tacticSig = ""; // 上次写进日志的认关结果，变了才再写
    List<FieldUnit> tacticPreempt = new List<FieldUnit>(); // 本关要开先发制人的场上单位
    HashSet<object> preemptDone = new HashSet<object>(); // 已经替它开过先发制人的单位（每场战斗是新对象）

    // 进出战斗（见 Init）：钩子装上时，ReleaseBattle 之后到下一场开始前都算不在战斗；插件随游戏启动，起始就是不在战斗
    static volatile bool battleReleased = true;
    static bool battleHook;
    static string battleHookError = "";
    static void OnBattleReleased() { try { battleReleased = true; } catch { } }
    static void OnBattleEntered() { try { battleReleased = false; } catch { } }

    static BattlePlayManager Bpm()
    {
        try
        {
            if (battleHook && battleReleased) return null;
            var bpm = BattlePlayManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            return bpm != null && bpm.isActiveAndEnabled ? bpm : null;
        }
        catch { return null; }
    }

    static List<ὩὥὢὣὯὣὧὫὠὫὭ> Grid(BattlePlayManager bpm)
    {
        var data = bpm.GetPlayData(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE);
        return data == null ? null : data.ὦὤὧὠὫὪὧὪὣὩὬ;
    }

    // 攻略本队全部角色（不含召唤物）的实例号
    HashSet<long> guideIds = new HashSet<long>();
    HashSet<object> guideUnits = new HashSet<object>();

    // 召唤物（如魔法增幅器）：场上有单位、但不是攻略本队任何角色的那一格
    int FindPet(List<ὩὥὢὣὯὣὧὫὠὫὭ> grid)
    {
        for (int i = 0; i < grid.Count; i++) if (grid[i] != null && grid[i].ὢὧὥὬὤὦὡὪὨὮὡ != 0 && !guideUnits.Contains(grid[i]) && (guideUnits.Count > 0 || !guideIds.Contains(grid[i].ὫὤὠὮὮὩὮὥὢὦὫ))) return i;
        return -1;
    }

    int Locate(List<ὩὥὢὣὯὣὧὫὠὫὭ> grid, GuideAct a)
    {
        if (a.Pet) return FindPet(grid);
        if (a.Unit != null) { for (int i = 0; i < grid.Count; i++) if (ReferenceEquals(grid[i], a.Unit)) return i; return -1; }
        return a.Char > 0 ? FindInGrid(grid, a.Char) : -1;
    }
    static bool Same(ὩὥὢὣὯὣὧὫὠὫὭ c, GuideAct a)
    {
        if (c == null) return false;
        if (a.Unit == null) return a.Char > 0 && c.ὫὤὠὮὮὩὮὥὢὦὫ == a.Char;
        if (ReferenceEquals(c, a.Unit)) return true;
        var u = (ὩὥὢὣὯὣὧὫὠὫὭ)a.Unit;
        return u.ὫὤὠὮὮὩὮὥὢὦὫ != 0 && c.ὫὤὠὮὮὩὮὥὢὦὫ == u.ὫὤὠὮὮὩὮὥὢὦὫ && c.ὢὧὥὬὤὦὡὪὨὮὡ == u.ὢὧὥὬὤὦὡὪὨὮὡ;
    }

    static int FindInGrid(List<ὩὥὢὣὯὣὧὫὠὫὭ> grid, long who)
    {
        for (int i = 0; i < grid.Count; i++) if (grid[i] != null && grid[i].ὢὧὥὬὤὦὡὪὨὮὡ != 0 && grid[i].ὫὤὠὮὮὩὮὥὢὦὫ == who) return i;
        return -1;
    }

    // 攻略（GameKee）格子：3 行 × 4 列，pos = 行×4 + 列，最右一列是前排（朝敌人）。
    // 游戏格子：每排 gridCols(=3) 格、共 gridRows(=4) 排，下标 = 深度×3 + 线，深度 0 是前排（敌方选目标从深度 0 往后找）。
    // 线下标 = 攻略行号（第 1 行 = 线 0），2026-11-25 实机确认。
    int gridRows = 4;
    bool Standard() { return gridCols == 3 && gridRows == 4; }
    int GuideToGame(int pos)
    {
        if (pos < 0 || !Standard()) return pos;
        int row = pos / 4, col = pos % 4;
        return (3 - col) * 3 + row;
    }
    string Cell(int index)
    {
        if (index < 0) return "?";
        if (!Standard()) return "格 " + index;
        int depth = index / 3, lane = index % 3;
        return "第" + (lane + 1) + "行第" + (4 - depth) + "列";
    }

    static int TeamCount(JObject guide) { var teams = guide == null ? null : guide["teams"] as JArray; return teams == null ? 0 : teams.Count; }

    // 本场之前的回合里，当前这队已经上场了几次（只数插件看到的回合）
    int TeamAppearances() { return teamAtTurn.Count(kv => kv.Key < battleTurn && kv.Value == guideTeam); }

    // 单队攻略：攻略第 k 回合 = 我方第 k 次行动。游戏回合敌我交替计数（BattlePlayManager.IsBlueTurn：默认奇数回合是我方），
    // 所以数本场此前有几个我方回合（blueBefore，用游戏自己的判定逐回合算）；多队（魔兽讨伐）：只算本队上场的回合
    int RawRound() { return (TeamCount(activeGuide) > 1 ? TeamAppearances() : blueBefore) + roundShift; }

    static int BlueTurnsBefore(BattlePlayManager bpm, int turn)
    {
        int n = 0;
        object proc = null;
        try { proc = bpm.ὢὬὦὫὬὪὢὮὧὠὪ; } catch { }
        for (int t = 1; t < turn; t++)
        {
            bool blue = t % 2 != 0;
            try { if (proc != null) blue = bpm.ὢὬὦὫὬὪὢὮὧὠὪ.ὧὣὬὪὦὤὥὪὪὠὠ(t); } catch { }
            if (blue) n++;
        }
        return n;
    }

    int CurrentRound() { return guideRounds.Count == 0 ? -1 : Math.Max(0, Math.Min(guideRounds.Count - 1, RawRound())); }

    // 攻略里和当前出战阵容重合最多的那一队
    static int BestTeam(JObject guide, List<ὩὥὢὣὯὣὧὫὠὫὭ> grid)
    {
        var teams = guide == null ? null : guide["teams"] as JArray;
        if (teams == null || grid == null) return -1;
        int best = -1, bestHit = 0;
        for (int t = 0; t < teams.Count; t++)
        {
            var who = new HashSet<long>();
            foreach (JArray round in (JArray)teams[t]["rounds"]) foreach (var act in round) { long id; if (long.TryParse((string)act["char"], out id)) who.Add(id); }
            int hit = who.Count(id => FindInGrid(grid, id) >= 0);
            if (hit > bestHit) { bestHit = hit; best = t; }
        }
        return best;
    }

    // 每秒记一次（窗口隐藏时也记）：本场每个游戏回合在场的是攻略哪一队
    void TrackBattle()
    {
        var bpm = Bpm();
        if (bpm == null) return; // 换队 / 过场时可能短暂取不到，不清记录；新战斗靠回合数变小来识别
        int turn = bpm.GetBattleTurn();
        if (!ReferenceEquals(bpm, trackBpm) || turn < trackLastTurn) { trackBpm = bpm; teamAtTurn.Clear(); roundShift = 0; }
        trackLastTurn = turn;
        if (!bpm.ὥὣὦὩὥὤὫὪὤὯὡ || !bpm.IsBlueTurn()) return;
        int team = BestTeam(GuidePlan(), Grid(bpm));
        if (team >= 0) teamAtTurn[turn] = team;
    }

    void RefreshBattle()
    {
        var bpm = Bpm();
        inBattle = bpm != null;
        battleLines = new List<string>();
        if (!inBattle) { TradeAutoRestore(); guideTeam = -1; roundShift = 0; tacticStage = -1; activeGuide = null; return; }
        try { TrackBattle(); } catch { }
        battleTurn = bpm.GetBattleTurn();
        blueBefore = BlueTurnsBefore(bpm, battleTurn);
        try { gridCols = Math.Max(1, ὪὮὫὥὢὯὯὧὨὥὩ.ὪὤὯὣὦὫὦὣὨὪὨ(bpm.ὥὩὡὣὡὩὬὣὣὨὪ)); } catch { gridCols = 3; }
        try { gridRows = Math.Max(1, ὪὮὫὥὢὯὯὧὨὥὩ.ὡὠὦὬὨὬὩὢὤὦὤ(bpm.ὥὩὡὣὡὩὬὣὣὨὪ)); } catch { gridRows = 4; }
        guideRounds = new List<List<GuideAct>>();
        guideIds = new HashSet<long>();
        guideUnits = new HashSet<object>();
        tacticPreempt = new List<FieldUnit>();
        activeGuide = null;
        tacticStage = -1;
        tacticNote = "";
        var grid = Grid(bpm);
        if (grid == null) return;
        if (tactic != null) { try { TryTactic(bpm, grid); } catch (Exception error) { tacticNote = "战术教材认关失败：" + error.Message; Guard("TryTactic", error); } }
        if (activeGuide == null)
        {
            var guide = GuidePlan();
            if (guide == null || !(guide["teams"] is JArray)) return;
            activeGuide = guide;
            var teams = (JArray)guide["teams"];
            int best = BestTeam(guide, grid);
            guideTeam = best;
            if (best < 0) return;
            foreach (JArray round in (JArray)teams[best]["rounds"])
            {
                var acts = new List<GuideAct>();
                foreach (var act in round)
                {
                    long who, costume;
                    long.TryParse((string)act["char"], out who);
                    long.TryParse((string)act["costume"], out costume);
                    bool pet = act["pet"] != null && act["pet"].Type == JTokenType.Boolean && (bool)act["pet"];
                    if (!pet && who > 0) guideIds.Add(who);
                    acts.Add(new GuideAct { Pet = pet, Char = who, Name = (string)act["name"], Costume = costume, CostumeName = (string)act["costumeName"], Burst = IntOr(act["burst"], 0),
                        Order = IntOr(act["order"], 99), Pos = GuideToGame(IntOr(act["pos"], -1)), Skill = (string)act["act"] == "skill", Act = (string)act["act"] ?? "", Missing = (string)act["note"] != "" });
                }
                guideRounds.Add(acts.OrderBy(a => a.Order).ToList());
            }
        }
        int r = CurrentRound();
        if (r < 0) return;
        int n = 0;
        foreach (var a in guideRounds[r])
        {
            int now = Locate(grid, a);
            string where = now < 0 ? (a.Pet ? "场上没找到召唤物" : "不在场上") : now == a.Pos ? Cell(a.Pos) + " ✔" : Cell(now) + " → " + Cell(a.Pos);
            int burst = a.Skill ? BurstOf(a) : 0;
            string what = a.Pet ? "召唤物（调站位和行动顺序）" : a.Skill ? (a.Missing ? "技能（缺服装，跳过）" : "技能·" + a.CostumeName + (burst > 0 ? " 爆" + burst : "") + (a.Burst > burst ? "（攻略要爆 " + a.Burst + "，服装只到 " + burst + "，请手动调）" : "")) : a.Repel ? "击退" : a.Act == "dead" ? "阵亡（作者图里已倒下，不操作）" : "普攻";
            battleLines.Add((++n) + ". " + a.Name + "：" + where + " · " + what);
        }
    }

    // ---------- 战术教材：按场上角色认关 ----------
    static string Fold(string text)
    {
        if (text == null) return "";
        var sb = new System.Text.StringBuilder();
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch) || "·・()（）「」".IndexOf(ch) >= 0) continue;
            char c = ch;
            if ("娅雅".IndexOf(c) >= 0) c = '亚';
            else if ("丽莉".IndexOf(c) >= 0) c = '利';
            else if (c == '薇') c = '维';
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    sealed class FieldUnit { public ὩὥὢὣὯὣὧὫὠὫὭ Unit; public long Uid; public string Name; public string Key; }

    static FieldUnit Describe(ὩὥὢὣὯὣὧὫὠὫὭ c)
    {
        var f = new FieldUnit { Unit = c, Name = "#" + c.ὢὧὥὬὤὦὡὪὨὮὡ };
        try
        {
            var table = c.ὡὬὤὣὡὠὣὩὯὡὥ;
            if (table != null)
            {
                f.Uid = table.UniqueCharId;
                try { f.Name = AccountSnapshot.Label(table.CharNameTextId); } catch { }
            }
        }
        catch { }
        f.Key = Fold(f.Name);
        return f;
    }

    // 每名成员对一个场上单位：先 UniqueCharId（规划器按账号快照填），再名字，最后只剩一人一格且该单位读不出名字时直接配对
    static Dictionary<string, FieldUnit> MatchStage(JArray members, List<FieldUnit> field)
    {
        var map = new Dictionary<string, FieldUnit>();
        var used = new HashSet<FieldUnit>();
        var list = members.OfType<JObject>().ToList();
        foreach (var m in list)
        {
            long uid = 0; long.TryParse((string)m["uid"], out uid);
            if (uid <= 0) continue;
            var hit = field.FirstOrDefault(f => !used.Contains(f) && f.Uid == uid);
            if (hit != null) { map[(string)m["cid"]] = hit; used.Add(hit); }
        }
        foreach (var m in list)
        {
            string cid = (string)m["cid"];
            if (map.ContainsKey(cid)) continue;
            string key = Fold((string)m["name"]);
            if (key == "") continue;
            var hit = field.FirstOrDefault(f => !used.Contains(f) && f.Key == key)
                ?? (field.Count(f => !used.Contains(f) && f.Key != "" && (f.Key.Contains(key) || key.Contains(f.Key))) == 1 ? field.First(f => !used.Contains(f) && f.Key != "" && (f.Key.Contains(key) || key.Contains(f.Key))) : null);
            if (hit != null) { map[cid] = hit; used.Add(hit); }
        }
        var restMembers = list.Where(m => !map.ContainsKey((string)m["cid"])).ToList();
        var restField = field.Where(f => !used.Contains(f)).ToList();
        // 只剩一人一格时直接配对，但只限场上这个单位读不出名字（名字是「#角色Id」）；读得出名字却对不上，说明根本不是这一关
        // （否则第 8 关黛安娜 / 悠丝缇亚 / 莎赫拉查德 会把第 3 关的伊柯利普斯配给黛安娜，认成第 3 关）
        if (restMembers.Count == 1 && restField.Count == 1 && (restField[0].Key == "" || restField[0].Key.StartsWith("#"))) map[(string)restMembers[0]["cid"]] = restField[0];
        return map;
    }

    void TryTactic(BattlePlayManager bpm, List<ὩὥὢὣὯὣὧὫὠὫὭ> grid)
    {
        var stages = tactic["stages"] as JArray;
        if (stages == null || bpm.IsPVPMode()) return;
        var field = new List<FieldUnit>();
        foreach (var c in grid) if (c != null && c.ὢὧὥὬὤὦὡὪὨὮὡ != 0 && !field.Any(f => ReferenceEquals(f.Unit, c))) field.Add(Describe(c));
        if (field.Count == 0) return;
        int pick = IntOr(tactic["pick"], 0);
        JObject best = null;
        Dictionary<string, FieldUnit> bestMap = null;
        int bestScore = int.MinValue;
        foreach (var token in stages)
        {
            var stage = token as JObject;
            var members = stage == null ? null : stage["members"] as JArray;
            if (members == null || members.Count == 0) continue;
            var map = MatchStage(members, field);
            if (map.Count < members.Count) continue; // 攻略这一关的人必须都在场上
            int score = members.Count * 100 - (field.Count - map.Count) * 10 + (IntOr(stage["no"], 0) == pick ? 1 : 0);
            if (score > bestScore) { bestScore = score; best = stage; bestMap = map; }
        }
        if (best == null)
        {
            tacticNote = "已载入战术教材 " + stages.Count + " 关，场上角色对不上任何一关（不是战术教材就忽略）";
            string miss = "没认出关卡 · 场上 " + string.Join("、", field.Select(f => f.Name + "(" + f.Uid + ")@" + grid.IndexOf(f.Unit)).ToArray());
            if (miss != tacticSig) { tacticSig = miss; log.LogInfo("战术教材认关：" + miss); }
            return;
        }
        bool flip = tactic["flip"] != null && tactic["flip"].Type == JTokenType.Boolean && (bool)tactic["flip"];
        // 战术教材是官方固定练度，和我的账号无关：不查账号服装库，爆发上限只看这套服装的爆发表
        var costumeOf = new Dictionary<FieldUnit, KeyValuePair<long, int>>();
        foreach (var f in bestMap.Values.Distinct()) costumeOf[f] = TacticCostume(f);
        foreach (JArray round in (JArray)best["rounds"])
        {
            var acts = new List<GuideAct>();
            foreach (var token in round)
            {
                var act = token as JObject;
                if (act == null) continue;
                bool pet = act["pet"] != null && act["pet"].Type == JTokenType.Boolean && (bool)act["pet"];
                int pos = IntOr(act["pos"], -1);
                if (flip && pos >= 0) pos = pos / 4 * 4 + (3 - pos % 4);
                var g = new GuideAct { Pet = pet, Name = (string)act["name"], Burst = IntOr(act["burst"], 0), Order = IntOr(act["order"], 99), Pos = GuideToGame(pos), Skill = (string)act["act"] == "skill", Act = (string)act["act"] ?? "", CostumeName = (string)act["skin"] ?? "" };
                FieldUnit f;
                if (!pet && bestMap.TryGetValue((string)act["cid"] ?? "", out f))
                {
                    g.Unit = f.Unit;
                    g.Tactic = true;
                    g.Char = f.Unit.ὫὤὠὮὮὩὮὥὢὦὫ;
                    var cos = costumeOf[f];
                    g.Costume = cos.Key;
                    g.BurstCap = cos.Value;
                    g.Missing = false; // 官方角色只有本场那一套服装，技能交给游戏按模式取（序号 -2），不查账号服装库
                    guideUnits.Add(f.Unit);
                    if (g.Char != 0) guideIds.Add(g.Char);
                }
                else if (!pet) g.Missing = true;
                acts.Add(g);
            }
            guideRounds.Add(acts.OrderBy(a => a.Order).ToList());
        }
        tacticStage = IntOr(best["no"], 0);
        guideTeam = 0;
        string sig = "第 " + tacticStage + " 关（得分 " + bestScore + "，网格 " + gridCols + "×" + gridRows + "）· 场上 " + string.Join("、", field.Select(f => f.Name + "(" + f.Uid + ")@" + grid.IndexOf(f.Unit)).ToArray())
            + " · 对应 " + string.Join("、", bestMap.Select(kv => kv.Key + "→" + kv.Value.Name).ToArray());
        if (sig != tacticSig) { tacticSig = sig; log.LogInfo("战术教材认关：" + sig); }
        var hints = best["hints"] as JArray ?? new JArray();
        activeGuide = new JObject { { "title", "战术教材第 " + tacticStage + " 关" }, { "teams", new JArray { new JObject { { "hints", hints } } } } };
        var preempt = best["notes"] == null ? null : best["notes"]["preempt"] as JArray;
        if (preempt != null && preempt.Count > 0)
        {
            var names = new List<string>();
            foreach (var p in preempt)
            {
                FieldUnit f;
                if (bestMap.TryGetValue((string)p["cid"] ?? "", out f)) tacticPreempt.Add(f);
                else names.Add((string)p["name"]);
            }
            tacticNote = "本关要开先发制人：" + string.Join("、", preempt.Select(p => (string)p["name"]).ToArray()) + "（第 1 回合点「按攻略调整」会先替你开）"
                + (names.Count > 0 ? "；" + string.Join("、", names.ToArray()) + " 没对上场上单位，请手动开" : "");
        }
    }

    // 先发制人：照游戏开关「先发制人」打开时的做法（BattleUIComponent_CharActionSelectItem.PriorityToggleButton）：
    // 记下开启状态（按服装 Id，游戏自己也这么记）→ 控制器排队 → 立即放出。SP / 冷却 / 能否先发由游戏的控制器判断。
    // 返回放出的人名；没被接受的写进 refused。
    // 控制器待放队列长度（私有 Queue），读不到时退回「队列非空」
    static int PreemptQueued(BattlePrioritySkillUseController ctrl)
    {
        try { return Traverse.Create(ctrl).Field("ὬὨὨὤὬὮὮὩὧὮὨ").Property("Count").GetValue<int>(); }
        catch { return ctrl.ὩὦὧὩὣὬὫὭὮὭὦ ? 1 : 0; }
    }

    List<string> FirePreempt(BattlePlayManager bpm, List<string> refused)
    {
        var fired = new List<string>();
        var ctrl = bpm.ὣὮὥὠὪὪὦὠὭὮὤ;
        if (ctrl == null || bpm.GetBattleTurn() > 1) return fired;
        foreach (var fu in tacticPreempt)
        {
            var unit = fu.Unit;
            if (unit == null || preemptDone.Contains(unit)) continue;
            preemptDone.Add(unit);
            string name = fu.Name;
            try
            {
                int costumeId = unit.ὥὤὩὢὩὯὢὧὮὢὬ;
                if (costumeId == 0 || bpm.IsCostumeBanned(costumeId)) { refused.Add(name); continue; }
                int burst = unit.ὧὥὯὠὭὫὢὯὯὨὪ(costumeId);
                Proto.Local.ClientLocalInfo.AddPrioritySkillUseState(costumeId, burst, true);
                int before = PreemptQueued(ctrl);
                ctrl.SetPrioritySkillUse(unit);
                if (PreemptQueued(ctrl) > before) fired.Add(name); else refused.Add(name);
            }
            catch (Exception error) { refused.Add(name); Guard("FirePreempt", error); }
        }
        if (fired.Count > 0) ctrl.StartPrioritySkillUse();
        log.LogInfo("战术/先发制人：放出 " + string.Join("、", fired.ToArray()) + (refused.Count > 0 ? "；游戏没接受 " + string.Join("、", refused.ToArray()) : ""));
        return fired;
    }

    // 战术教材单位：当前服装（只作记录）与爆发上限（只看服装爆发表的最高级，不查账号服装库）
    static KeyValuePair<long, int> TacticCostume(FieldUnit f)
    {
        long inven = 0;
        int cap = -1;
        try { inven = f.Unit.ὧὫὨὢὢὥὫὢὪὫὡ; } catch { }
        try { cap = BurstCapOf(f.Unit.ὥὤὩὢὩὯὢὧὮὢὬ); } catch { }
        return new KeyValuePair<long, int>(inven, cap);
    }

    // 战术教材爆发上限：只看这套服装爆发表的最高级（官方固定练度，和我的账号无关）；查不到返回 -1
    static int BurstCapOf(int costumeId)
    {
        try { return costumeId != 0 ? ὥὩὭὯὯὠὤὦὩὣὯ.ὦὣὧὤὡὨὫὭὩὠὭ(costumeId) : -1; } catch { return -1; }
    }

    int BurstOf(GuideAct a)
    {
        if (a.Burst <= 0) return 0;
        if (a.BurstCap >= 0) return Math.Min(a.Burst, a.BurstCap);
        if (a.Tactic) return a.Burst; // 战术教材不按账号服装截爆发
        return ClampBurst(a.Costume, a.Burst);
    }

    // 共用：把本回合每人换到攻略站位（游戏自己的交换方法，与拖动角色相同），再按游戏拖动后的流程刷新
    int ApplyPositions(BattlePlayManager bpm, List<GuideAct> acts)
    {
        var data = bpm.GetPlayData(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE);
        var grid = data.ὦὤὧὠὫὪὧὪὣὩὬ;
        var ground = bpm.ὦὯὯὮὠὪὯὬὩὣὠ;
        if (ground != null) ground.OnReleaseBattleCharTarget();
        int swaps = 0;
        var targets = acts.Where(a => (a.Char > 0 || a.Pet || a.Unit != null) && a.Pos >= 0 && a.Pos < grid.Count).GroupBy(a => a.Pos).Select(g => g.First()).ToList();
        for (int pass = 0; pass < 3; pass++)
        {
            bool moved = false;
            foreach (var a in targets)
            {
                int now = Locate(grid, a);
                if (now < 0 || now == a.Pos) continue;
                if (data.ὣὦὥὥὪὨὩὢὤὬὬ(now, a.Pos)) { swaps++; moved = true; }
            }
            if (!moved) break;
        }
        if (swaps > 0)
        {
            var ui = ὫὨὨὣὠὥὢὠὪὮὣ.ὨὢὤὫὠὨὦὭὨὬὥ<BattleUIBase>();
            if (ui != null) ui.RefreshCharChange();
            var processor = bpm.ὢὬὦὫὬὪὢὮὧὠὪ;
            processor.ὨὢὭὦὭὥὨὫὡὬὫ(ὪὮὫὥὢὯὯὧὨὥὩ.ὫὤὧὮὤὫὨὧὣὡὬ(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE, bpm.IsActiveBattleMachine() ? null : processor));
            bpm.ShowAuraReserveRange(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE);
        }
        return swaps;
    }

    // 行动顺序：攻略里的人按攻略顺序排在前面，其余保持原顺序（与游戏自己调整顺序的写法相同）
    void ApplyOrder(BattlePlayManager bpm, List<GuideAct> acts)
    {
        var data = bpm.GetPlayData(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE);
        var list = data.ὤὮὦὩὢὥὩὯὠὮὪ;
        if (list == null || list.Count == 0) return;
        var ordered = new List<ὩὥὢὣὯὣὧὫὠὫὭ>();
        // 召唤物也按攻略顺序（魔法增幅器通常排第 1）：行动列表里不属于攻略角色的那个单位
        foreach (var a in acts.Where(x => (x.Pet || x.Char > 0 || x.Unit != null) && x.Order >= 0).OrderBy(x => x.Order))
        {
            var hit = a.Pet
                ? list.FirstOrDefault(c => c != null && !guideUnits.Contains(c) && (guideUnits.Count > 0 || !guideIds.Contains(c.ὫὤὠὮὮὩὮὥὢὦὫ)) && !ordered.Contains(c))
                : list.FirstOrDefault(c => Same(c, a) && !ordered.Contains(c));
            if (hit != null) ordered.Add(hit);
        }
        foreach (var c in list.ToList()) if (c != null && !ordered.Contains(c)) ordered.Add(c);
        for (int i = 0; i < ordered.Count; i++) ordered[i].ὤὠὡὤὢὢὢὤὪὠὫ = i + 1;
        data.ὩὬὡὣὠὥὢὣὯὬὮ();
    }

    static int ClampBurst(long costume, int burst)
    {
        if (costume <= 0 || burst <= 0) return 0;
        try { var info = ὦὧὬὥὬὢὯὣὦὭὥ.ὫὮὨὩὬὢὥὮὥὬὢ(costume); return info == null ? 0 : Math.Min(burst, info.BurstLevel); } catch { return 0; }
    }

    DeckCostumeSettingSeqInfo SeqOf(GuideAct a)
    {
        if (a.Skill && a.Missing) return new DeckCostumeSettingSeqInfo(-2L, 0);   // 缺服装：留空交给游戏
        // 战术教材：正数序号会让游戏去账号服装库查（官方角色查不到 → 弹「Data not found」）；-2 走游戏按模式取当前服装的分支，爆发另由 ApplyTacticBursts 加
        if (a.Repel) return new DeckCostumeSettingSeqInfo(-1L, 0); // 击退：游戏读到 -1 会把该角色设成击退（BCA_KNOCKBACK）
        if (a.Tactic) return new DeckCostumeSettingSeqInfo(a.Skill ? -2L : 0L, 0);
        if (!a.Skill || a.Costume <= 0) return new DeckCostumeSettingSeqInfo(0L, 0); // 普攻
        return new DeckCostumeSettingSeqInfo(a.Costume, BurstOf(a));
    }

    // 该单位当前服装有没有击退（游戏 ὬὭὥὧὧὠὣὤὤὡὦ：服装技能表的击退技能 Id 非 0 才给「击退」选项）
    static bool CanRepel(ὩὥὢὣὯὣὧὫὠὫὭ c)
    {
        try { return c.ὥὤὩὢὩὯὢὧὮὢὬ != 0 && c.ὩὪὨὡὭὤὨὤὧὬὤ != null && c.ὩὪὨὡὭὤὨὤὧὬὤ.ὠὣὦὪὦὨὧὠὪὨὪ != 0; } catch { return true; }
    }

    // 战术教材的爆发：序号 -2 的分支不带爆发，选完技能后照游戏「单人开爆发」的写法逐级加，每级先查剩余 SP
    string ApplyTacticBursts(BattlePlayManager bpm, List<GuideAct> acts, List<ὩὥὢὣὯὣὧὫὠὫὭ> grid)
    {
        var data = bpm.GetPlayData(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE);
        int done = 0;
        var lowSp = new List<string>();
        foreach (var a in acts)
        {
            if (!a.Tactic || !a.Skill || a.Burst <= 0) continue;
            int at = Locate(grid, a);
            if (at < 0) continue;
            var c = grid[at];
            try
            {
                int costumeId = c.ὫὥὮὨὢὭὬὦὮὢὡ;
                if (costumeId == 0 || bpm.IsBurstBanned(costumeId)) continue; // 没选上技能（SP 不够已改普攻）或本关禁爆发
                var info = ὥὩὭὯὯὠὤὦὩὣὯ.ὦὤὥὦὦὬὣὬὣὮὥ(costumeId);
                if (info == null) continue;
                var skill = ὬὫὭὮὢὩὯὯὡὭὣ.ὤὧὨὩὬὣὠὧὦὩὣ(info.ὪὡὭὥὨὯὥὨὡὥὥ, c.ὤὢὡὤὤὨὬὤὭὩὢ);
                if (skill == null) continue;
                int cap = BurstCapOf(costumeId);
                if (cap < 0) cap = a.BurstCap;
                int target = cap >= 0 ? Math.Min(a.Burst, cap) : a.Burst;
                int level = c.ὫὢὤὨὬὠὮὦὬὯὦ;
                bool raised = false;
                while (level < target)
                {
                    int step = ὥὩὭὯὯὠὤὦὩὣὯ.ὭὮὭὦὭὤὤὬὦὪὩ(skill.GroupId, level + 1) - ὥὩὭὯὯὠὤὦὩὣὯ.ὭὮὭὦὭὤὤὬὦὪὩ(skill.GroupId, level);
                    if (data.ὪὣὥὧὮὫὦὢὭὮὢ() < step) { lowSp.Add(a.Name); break; }
                    level++;
                    c.ὫὦὫὪὪὯὡὤὧὧὢ(skill.GroupId, level);
                    bpm.SetReserveSkill(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE, 0, step);
                    raised = true;
                }
                if (raised)
                {
                    done++;
                    try { c.ὪὦὬὠὬὩὩὬὣὦὫ.ὤὨὧὢὩὥὭὡὭὪὢ.ActivateBurstEffect(); } catch { }
                }
            }
            catch (Exception error) { log.LogWarning("战术教材爆发 " + a.Name + "：" + error.Message); }
        }
        string note = done > 0 ? "，开了 " + done + " 人的爆发" : "";
        if (lowSp.Count > 0) note += "（SP 不够，没开满爆发：" + string.Join("、", lowSp.ToArray()) + "）";
        return note;
    }

    // 让游戏按（当前的）服装顺序重新选本回合技能：清掉本回合已选，再走游戏自己的「按顺序自动选」
    static void ReselectFromSequence(BattleUIBase ui)
    {
        ὪὮὫὥὢὯὯὧὨὥὩ.ὫὠὥὤὥὠὦὮὠὠὠ(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE, ui, true);
        ὪὮὫὥὢὯὯὧὨὥὩ.ὫὥὦὬὩὨὦὩὢὥὩ(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE, ui);
    }

    static void RefreshBattleUI(BattleUIBase ui)
    {
        if (ui == null) return;
        try { ui.RefreshMyCharInfoList(); } catch { }
        try { ui.RefreshCharActionSelect(); } catch { }
        try { ui.RefreshCharSequenceChangeUI(); } catch { }
        try { ui.RefreshBubble(ὤὨὡὠὮὣὦὩὮὤὮ.TT_BLUE); } catch { }
    }

    string BattleBlock(BattlePlayManager bpm)
    {
        if (bpm == null) return "不在战斗中";
        if (!bpm.ὥὣὦὩὥὤὫὪὤὯὡ) return "现在不是布阵 / 选技能阶段（等己方回合开始再点）";
        if (!bpm.IsBlueTurn()) return "现在不是己方回合";
        if (bpm.IsPVPMode()) return "PVP 模式不支持";
        return "";
    }

    // A：站位 + 本回合服装
    void ApplyRoundA()
    {
        var bpm = Bpm();
        string block = BattleBlock(bpm);
        if (block != "") { battleStatus = block; return; }
        int r = CurrentRound();
        if (r < 0) { battleStatus = "没有攻略回合数据"; return; }
        var acts = guideRounds[r];
        var saved = new List<KeyValuePair<ὩὥὢὣὯὣὧὫὠὫὭ, List<DeckCostumeSettingSeqInfo>>>();
        try
        {
            var before = Grid(bpm);
            var trace = acts.Select(a => a.Name + ":" + (before == null ? -9 : Locate(before, a)) + "→" + a.Pos).ToList();
            int swaps = ApplyPositions(bpm, acts);
            var grid = Grid(bpm);
            for (int i = 0; i < acts.Count; i++) trace[i] += "=" + Locate(grid, acts[i]) + "[" + acts[i].Act + (acts[i].Burst > 0 ? "/" + acts[i].Burst : "") + "]";
            log.LogInfo("战术/攻略调整：" + (activeGuide == null ? "" : (string)activeGuide["title"]) + " 第 " + (r + 1) + " 回合（游戏回合 " + battleTurn + "，网格 " + gridCols + "×" + gridRows + "，" + (grid == null ? 0 : grid.Count) + " 格）换位 " + swaps + " 次：" + string.Join("；", trace.ToArray()));
            var ui = ὫὨὨὣὠὥὢὠὪὮὣ.ὨὢὤὫὠὨὦὭὨὬὥ<BattleUIBase>();
            if (r == 0 && tacticPreempt.Any(u => u.Unit != null && !preemptDone.Contains(u.Unit)) && bpm.GetBattleTurn() <= 1)
            {
                // 先发制人要在选技能之前放（它会先花 SP）：这次只换位 + 放先发制人，技能等动画放完再点一次
                var refused = new List<string>();
                var fired = FirePreempt(bpm, refused);
                RefreshBattleUI(ui);
                battleStatus = "第 1 回合：换位 " + swaps + " 次" + (fired.Count > 0 ? "，已放出 " + string.Join("、", fired.ToArray()) + " 的先发制人" : "")
                    + (refused.Count > 0 ? "（" + string.Join("、", refused.ToArray()) + " 的先发制人游戏没接受：可能 SP 不够、已经放过或这套服装不能先发，请看技能栏的「先发制人」开关）" : "")
                    + "。等先发制人动画放完，再点一次本按钮选技能和爆发。";
                return;
            }
            // 临时把每人的服装顺序换成「整条都是本回合目标」，让游戏自己的选择逻辑（含 SP 检查）选中它，然后立刻还原
            int set = 0;
            var noRepel = new List<string>();
            foreach (var a in acts)
            {
                if (a.Pet || (a.Char <= 0 && a.Unit == null) || (a.Skill && a.Missing)) continue;
                int at = Locate(grid, a);
                if (at < 0) continue;
                var c = grid[at];
                var original = c.ὡὧὢὡὪὢὡὩὧὥὫ == null ? null : new List<DeckCostumeSettingSeqInfo>(c.ὡὧὢὡὪὢὡὩὧὥὫ);
                saved.Add(new KeyValuePair<ὩὥὢὣὯὣὧὫὠὫὭ, List<DeckCostumeSettingSeqInfo>>(c, original));
                var temp = new List<DeckCostumeSettingSeqInfo>();
                int length = Math.Max(10, Math.Max(c.ὩὭὥὥὮὯὣὭὩὣὦ + 1, original == null ? 0 : original.Count));
                var seq = SeqOf(a);
                if (a.Repel && !CanRepel(c)) { seq = new DeckCostumeSettingSeqInfo(0L, 0); noRepel.Add(a.Name); } // 这套服装没有击退：退回普攻
                for (int i = 0; i < length; i++) temp.Add(seq);
                c.ὡὧὢὡὪὢὡὩὧὥὫ = temp;
                set++;
            }
            ReselectFromSequence(ui);
            string burstNote = ApplyTacticBursts(bpm, acts, grid);
            ApplyOrder(bpm, acts);
            // 兰斯洛特放在重选技能之后，免得被「按顺序自动选」盖掉
            var planGuide = activeGuide ?? GuidePlan();
            burstNote += ApplyGolem(bpm, planGuide, planGuide == null ? null : planGuide["teams"] as JArray, r, ui);
            RefreshBattleUI(ui);
            battleStatus = "第 " + (r + 1) + " 回合：换位 " + swaps + " 次，按攻略选了 " + set + " 人的行动" + burstNote + (noRepel.Count > 0 ? "（" + string.Join("、", noRepel.ToArray()) + " 这套服装没有击退，改成普攻）" : "") + "。请核对后自己点「开始」；SP 不够的技能游戏会改成普攻。";
        }
        catch (Exception error)
        {
            battleStatus = "调整失败：" + (error.InnerException ?? error).Message;
            log.LogError(error);
        }
        finally
        {
            foreach (var pair in saved) { try { pair.Key.ὡὧὢὡὪὢὡὩὧὥὫ = pair.Value ?? new List<DeckCostumeSettingSeqInfo>(); } catch { } }
        }
    }

    // 本队的兰斯洛特行动表（计划 teams[].lancelot = [{ skill, level, idle }]），攻略整队没写或旧计划时为 null
    JArray LancelotList(JArray teamsJson)
    {
        var team = teamsJson != null && guideTeam >= 0 && guideTeam < teamsJson.Count ? teamsJson[guideTeam] as JObject : null;
        return team == null ? null : team["lancelot"] as JArray;
    }

    // 攻略第 r 回合兰斯洛特的行动，没有这一项返回 null
    JObject LancelotItem(JArray teamsJson, int r)
    {
        var list = LancelotList(teamsJson);
        return list != null && r >= 0 && r < list.Count ? list[r] as JObject : null;
    }

    // 「辉煌武技」或「辉煌武技 Lv5」；不出手 / 待命返回 ""
    string LancelotText(JArray teamsJson, int r)
    {
        var item = LancelotItem(teamsJson, r);
        string skill = item == null ? "" : ((string)item["skill"] ?? "").Trim();
        if (skill == "") return "";
        int level = IntOr(item["level"], 0);
        return skill + (level > 0 ? " Lv" + level : "");
    }

    // 攻略这回合对兰斯洛特的安排。计划没有 lancelot 版本标记 = 助手 0.1.15 之前生成的旧计划，要重新同步；
    // 有标记但本队没有 lancelot = 攻略本身没写兰斯洛特行动。
    string LancelotGuideLine(JObject guide, JArray teamsJson, int r)
    {
        string text = LancelotText(teamsJson, r);
        if (text != "") return "本回合兰斯洛特用「" + text + "」";
        if (LancelotList(teamsJson) == null)
        {
            if (guide != null && IntOr(guide["lancelot"], 0) >= 1) return "这条攻略没写兰斯洛特行动";
            return "计划里没有兰斯洛特数据（计划生成于 " + PlanTime() + "，早于助手 0.1.15），请在配队页重新点「按此轴配装并同步助手」";
        }
        var item = LancelotItem(teamsJson, r);
        return item != null && item["idle"] != null && item["idle"].Type == JTokenType.Boolean && (bool)item["idle"] ? "本回合兰斯洛特待命" : "本回合攻略没安排兰斯洛特";
    }

    // 配装计划的生成时间（本地时间 MM-dd HH:mm），读不出时写「未知时间」
    string PlanTime()
    {
        var token = plan == null ? null : plan["createdAt"];
        if (token == null) return "未知时间";
        DateTime at;
        if (token.Type == JTokenType.Date) at = (DateTime)token;
        else if (!DateTime.TryParse((string)token, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out at)) return "未知时间";
        if (at.Kind != DateTimeKind.Local) at = DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime();
        return at.ToString("MM-dd HH:mm");
    }

    // 场上兰斯洛特的状态（能量槽 / 是否启用 / 剩余回合 / 当前预约）；不是公会战首领战或没有兰斯洛特返回 ""
    static string GolemState(BattlePlayManager bpm)
    {
        try
        {
            if (bpm == null || !bpm.IsGuildRaidBoss()) return "";
            var gc = bpm.ὦὦὮὤὨὤὡὡὫὯὭ;
            var golem = gc == null ? null : gc.ὩὥὢὣὯὣὧὫὠὫὭ;
            if (golem == null) return "";
            int remain = gc.ὥὩὤὥὨὡὬὧὪὨὭ;
            string state;
            if (remain < 0) state = "本场已经用过";
            else if (remain > 0) state = "已启用，还剩 " + remain + " 回合";
            else if (gc.IsPossibleActive()) state = "能量已满，可以启用";
            else
            {
                var table = ὮὣὣὧὩὫὯὦὩὭὦ.ὩὫὨὮὤὮὤὪὪὦὯ();
                state = "能量 " + Math.Floor(gc.GetGolemGaugeValue()) + (table == null ? "" : " / " + table.MaxGolemGauge) + "，还不能启用";
            }
            int reserved = golem.ὫὥὮὨὢὭὬὦὮὢὡ;
            string skill = remain > 0 ? (reserved > 0 ? "，预约了「" + GolemSkillName(reserved) + "」" : "，没有预约技能") : "";
            return "兰斯洛特：" + state + skill;
        }
        catch (Exception error) { return "兰斯洛特：读状态出错（" + (error.InnerException ?? error).Message + "）"; }
    }

    // ---------- 公会战兰斯洛特（游戏里是 Golem：BattlePlayManager.ὦὦὮὤὨὤὡὡὫὯὭ 的 ὩὥὢὣὯὣὧὫὠὫὭ） ----------
    // 四个技能是四套「服装」，列表在 ὪὯὨὬὢὡὭὩὥὮὭ（第 0 项是启用开关）。能量槽满后可以启用一次，持续 GolemRemainTurn 回合。
    // 选择只改本地数据：启用照抄游戏开关按钮（GolemToggleButton），换技能照抄游戏每回合的自动预约（AutoSkillReserve），
    // 都不发包，玩家点「开始」时才随本回合一起提交。

    // 技能名：CostumeTable → SkillGroupId → SkillTable.SkillNameSkillTextId（同游戏的兰斯洛特技能预览）
    static readonly Dictionary<int, string> golemSkillNames = new Dictionary<int, string>();
    static string GolemSkillName(int costumeId)
    {
        string cached;
        if (golemSkillNames.TryGetValue(costumeId, out cached)) return cached;
        string name = "";
        try
        {
            var costume = ὥὩὭὯὯὠὤὦὩὣὯ.ὫὥὫὭὭὭὤὬὫὠὨ(costumeId);
            var skill = costume == null ? null : ὬὫὭὮὢὩὯὯὡὭὣ.ὤὧὨὩὬὣὠὧὦὩὣ(costume.SkillGroupId, 0);
            name = skill == null ? "" : (ὢὦὢὥὣὭὤὩὯὬὨ.ὨὯὨὬὬὡὠὫὧὧὤ(skill.SkillNameSkillTextId) ?? "").Trim();
        }
        catch { return "#" + costumeId; }
        if (name != "") golemSkillNames[costumeId] = name;
        return name == "" ? "#" + costumeId : name;
    }

    // 冷却判断照抄 AutoSkillReserve：「上次使用回合 + 冷却 > 当前回合」
    static bool GolemCooling(ὩὥὢὣὯὣὧὫὠὫὭ golem, ὥὢὧὣὪὥὯὣὨὪὭ item)
    {
        int costumeId = item.ὣὨὬὭὢὣὥὤὤὥὠ;
        SkillTable skill = ὬὫὭὮὢὩὯὯὡὭὣ.ὤὧὨὩὬὣὠὧὦὩὣ(ὥὩὭὯὯὠὤὦὩὣὯ.ὦὤὥὦὦὬὣὬὣὮὥ(costumeId).ὪὡὭὥὨὯὥὨὡὥὥ, item.ὭὦὧὮὠὮὬὦὫὠὠ);
        return golem.ὨὯὠὥὯὤὦὮὫὨὡ(costumeId, ὬὫὭὮὢὩὯὯὡὭὣ.ὢὪὣὭὤὦὤὩὡὡὯ(skill, costumeId, null, null, 0, golem.ὯὯὭὤὢὮὩὫὣὡὡ(costumeId)));
    }

    // 按攻略给兰斯洛特选本回合技能，返回写进状态行的说明（"" = 攻略这回合不要兰斯洛特出手）
    string ApplyGolem(BattlePlayManager bpm, JObject guide, JArray teamsJson, int r, BattleUIBase ui)
    {
        var want = LancelotItem(teamsJson, r);
        string name = want == null ? "" : ((string)want["skill"] ?? "").Trim();
        if (name == "")
        {
            // 攻略这回合不要兰斯洛特出手（待命 / 没写 / 旧计划）：不动兰斯洛特，场上有兰斯洛特时把原因写进状态行
            return GolemState(bpm) == "" ? "" : "；" + LancelotGuideLine(guide, teamsJson, r) + "，兰斯洛特没动";
        }
        int wantLevel = IntOr(want["level"], 0);
        try
        {
            if (!bpm.IsGuildRaidBoss()) return "；攻略要兰斯洛特用「" + name + "」，但这场不是公会战首领战，没操作";
            var gc = bpm.ὦὦὮὤὨὤὡὡὫὯὭ;
            var golem = gc == null ? null : gc.ὩὥὢὣὯὣὧὫὠὫὭ;
            var actions = golem == null ? null : golem.ὪὯὨὬὢὡὭὩὥὮὭ;
            if (actions == null) return "；没找到兰斯洛特（攻略要用「" + name + "」），没操作";
            int hitIndex = -1;
            var names = new List<string>();
            for (int i = 1; i < actions.Count; i++)
            {
                var item = actions[i];
                if (item.ὣὨὬὭὢὣὥὤὤὥὠ <= 0) continue;
                string skillName = GolemSkillName(item.ὣὨὬὭὢὣὥὤὤὥὠ);
                names.Add(skillName == "" ? "#" + item.ὣὨὬὭὢὣὥὤὤὥὠ : skillName);
                if (hitIndex < 0 && skillName == name) hitIndex = i;
            }
            int level = 0;
            try { level = ὠὩὣὫὨὭὯὦὡὠὧ.ὣὪὯὫὫὮὦὩὡὯὣ; } catch { }
            string levelNote = wantLevel > 0 && level > 0 && level != wantLevel ? "（攻略写的是 Lv" + wantLevel + "，现在 Lv" + level + "）" : "";
            if (hitIndex < 0) return "；兰斯洛特现在的技能里没有「" + name + "」" + levelNote + "（有：" + string.Join("、", names.ToArray()) + "），没操作";
            var hit = actions[hitIndex];
            int costumeId = hit.ὣὨὬὭὢὣὥὤὤὥὠ;
            if (gc.ὯὤὨὨὮὮὩὩὩὮὣ) return "；兰斯洛特本场已经用过（每场只能启用一次），没选「" + name + "」";
            bool active = gc.ὬὪὭὠὫὡὩὭὨὤὢ;
            if (!active && !gc.IsPossibleActive()) return "；兰斯洛特能量槽还没满，现在不能启用「" + name + "」";
            if (golem.ὬὫὥὤὡὪὮὥὮὧὦ && golem.ὫὥὮὨὢὭὬὦὮὢὡ == costumeId) return "；兰斯洛特已是「" + name + "」";
            if (GolemCooling(golem, hit)) return "；兰斯洛特的「" + name + "」还在冷却，没换";
            if (golem.ὥὤὩὢὩὯὢὧὮὢὬ != costumeId)
            {
                golem.ὯὣὬὯὨὠὧὡὥὢὠ(costumeId, active ? hit.ὬὫὬὫὫὮὦὤὩὫὨ : 0);
                golem.ὪὦὬὠὬὩὩὬὣὦὫ.ὣὠὧὥὠὩὪὬὣὢὠ.SetBattleCharData(golem);
            }
            golem.ὫὡὤὥὬὬὯὦὥὯὬ(costumeId);
            if (!active) gc.ὥὩὤὥὨὡὬὧὪὨὭ = ὮὣὣὧὩὫὯὦὩὭὦ.ὩὫὨὮὤὮὤὪὪὦὯ().GolemRemainTurn;
            if (ui != null) { try { ui.RefreshMyGolemInfo(); } catch { } }
            bool done = golem.ὬὫὥὤὡὪὮὥὮὧὦ && golem.ὫὥὮὨὢὭὬὦὮὢὡ == costumeId && gc.ὥὩὤὥὨὡὬὧὪὨὭ > 0;
            log.LogInfo("兰斯洛特：攻略第 " + (r + 1) + " 回合「" + name + "」= 服装 " + costumeId + "，" + (active ? "换技能" : "启用") + "，剩余回合 " + gc.ὥὩὤὥὨὡὬὧὪὨὭ + (done ? "" : "，游戏没接受"));
            return done ? "；兰斯洛特已" + (active ? "换成" : "启用并选") + "「" + name + "」" + levelNote : "；兰斯洛特「" + name + "」游戏没接受，请手动点兰斯洛特的技能";
        }
        catch (Exception error)
        {
            log.LogError(error);
            return "；兰斯洛特「" + name + "」没选上：" + (error.InnerException ?? error).Message;
        }
    }

    void DrawBattle(Color good, Color warn, Color bad, Color muted)
    {
        var guide = activeGuide ?? GuidePlan();
        string title = guide == null ? "" : (string)guide["title"];
        Heading("按攻略排轴" + (string.IsNullOrEmpty(title) ? "" : " · " + title));
        // 公会战首领战里场上有兰斯洛特就一直显示它的状态（不管有没有攻略、攻略对不对得上）
        string golemState = GolemState(Bpm());
        if (golemState != "") GUILayout.Label(golemState, Colored(golemState.Contains("出错") ? bad : Color.white, false));
        if (tacticError != "") GUILayout.Label(tacticError, Colored(bad, false));
        if (tacticNote != "") GUILayout.Label(tacticNote, Colored(tacticStage >= 0 ? warn : muted, tacticStage >= 0));
        if (guide == null) { GUILayout.Label("还没有攻略轴：在格鲁菲终端「配队」页选一条轴同步过来；官方固定角色的关卡在「配队 → 战术教材」同步。", Colored(warn, false)); return; }
        if (guide["missing"] != null) { GUILayout.Label((string)guide["missing"], Colored(warn, false)); return; }
        if (guideTeam < 0 || guideRounds.Count == 0) { GUILayout.Label("场上角色和攻略对不上（攻略角色都不在本场战斗里）。", Colored(warn, false)); return; }
        int r = CurrentRound();
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("◀", GUILayout.Width(32))) { roundShift--; nextView = 0f; }
        int teamCount = TeamCount(guide);
        GUILayout.Label("游戏第 " + battleTurn + " 回合" + (teamCount > 1 ? " · 攻略第 " + (guideTeam + 1) + " 队第 " + (TeamAppearances() + 1) + " 次上场" : "") + " → 本队攻略第 " + (r + 1) + "/" + guideRounds.Count + " 回合" + (roundShift != 0 ? "（手动偏移 " + roundShift + "）" : "") + (RawRound() >= guideRounds.Count ? "（已超出攻略回合）" : ""), Colored(Color.white, false));
        if (GUILayout.Button("▶", GUILayout.Width(32))) { roundShift++; nextView = 0f; }
        GUILayout.EndHorizontal();
        foreach (var line in battleLines) GUILayout.Label(line, Colored(Color.white, false));
        // 规划器选轴页算好的逐回合 SP / CD 提示：显示本回合，并提前一回合预告下一回合
        var teamsJson = guide["teams"] as JArray;
        var hints = teamsJson != null && guideTeam < teamsJson.Count ? teamsJson[guideTeam]["hints"] as JArray : null;
        if (hints != null && r >= 0)
        {
            if (r < hints.Count) GUILayout.Label("本回合：" + (string)hints[r], Colored(((string)hints[r]).Contains("⚠") ? bad : Color.white, false));
            if (r + 1 < hints.Count) GUILayout.Label("下回合预告：" + (string)hints[r + 1], Colored(((string)hints[r + 1]).Contains("⚠") ? bad : warn, ((string)hints[r + 1]).Contains("⚠")));
            else GUILayout.Label("下回合：攻略排轴已到最后一回合。", Colored(muted, false));
        }
        // 公会战兰斯洛特：场上有兰斯洛特就一直显示它的状态和攻略本回合的安排（计划 teams[].lancelot[r]，配队页从攻略排轴带过来）
        string lance = LancelotText(teamsJson, r);
        if (golemState != "")
        {
            string line = LancelotGuideLine(guide, teamsJson, r);
            GUILayout.Label(line, Colored(line.StartsWith("计划里没有") ? bad : lance != "" ? warn : muted, lance != "" || line.StartsWith("计划里没有")));
        }
        else if (lance != "") GUILayout.Label("本回合兰斯洛特用「" + lance + "」", Colored(warn, true));
        GUILayout.Label(Standard() ? "「第几行第几列」与攻略图一致（最右列 = 前排）。" : "此模式格子不是 3×4，按原下标放置，请核对。", Colored(muted, false));
        if (battleStatus != "") GUILayout.Label(battleStatus, Colored(battleStatus.Contains("失败") || battleStatus.Contains("拒绝") ? bad : good, false));
        if (GUILayout.Button("按攻略调整本回合（站位 + 技能服装 + 行动顺序" + (lance != "" ? " + 兰斯洛特" : "") + "）", PrimaryButton())) { ApplyRoundA(); nextView = 0f; }
    }

    // ---------- 镜中之战：按攻略摆进攻 / 防守阵形 ----------
    // 阵形编辑时，游戏把当前这一边的阵容放在静态列表里（BattleUIComponent_PVPInfo.ὦὮὡὭὦὨὠὡὥὪὦ，防守 / 进攻各一份）。
    // 换掉列表内容后走游戏自己的 RefreshDeckEnvrionment 重建场上角色。不发请求；玩家点游戏「保存」才提交，保存时会拍下当前装备。
    sealed class PvpChar
    {
        public long Char; public string Name; public int Pos; public int Order; public long Costume; public string CostumeName; public string Note;
        public List<long> SeqCostume = new List<long>(); public List<int> SeqBurst = new List<int>(); public List<string> SeqName = new List<string>();
    }
    bool pvpMode, pvpDeck, pvpDefense, pvpFlip;
    BattleUIComponent_PVPInfo pvpInfo;
    string pvpStatus = "", pvpTitle = "";
    List<PvpChar> pvpChars = new List<PvpChar>();
    List<string> pvpLines = new List<string>();
    int pvpChanges;

    // 计划 JSON 里的数字可能缺失或是 null：直接 (int) 强转会抛异常，整块界面就显示不出来
    static int IntOr(JToken token, int fallback)
    {
        if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)) return fallback;
        try { return (int)token; } catch { return fallback; }
    }

    JObject PvpSide(string side)
    {
        var root = plan == null ? null : plan["pvp"] as JObject;
        var sides = root == null ? null : root["sides"] as JArray;
        if (sides == null) return null;
        foreach (var token in sides) { var s = token as JObject; if (s != null && (string)s["side"] == side) return s; }
        return null;
    }

    void RefreshPvp()
    {
        pvpMode = false; pvpDeck = false; pvpTitle = ""; pvpChanges = 0;
        pvpChars = new List<PvpChar>();
        pvpLines = new List<string>();
        var bpm = Bpm();
        bool isPvp = false;
        try { isPvp = bpm != null && bpm.IsPVPMode(); } catch { }
        if (!isPvp) { pvpInfo = null; pvpStatus = ""; return; }
        pvpMode = true;
        if (pvpInfo == null) pvpInfo = UnityEngine.Object.FindObjectOfType<BattleUIComponent_PVPInfo>();
        if (pvpInfo == null) return;
        var ui = pvpInfo.ὮὨὢὧὮὩὦὠὮὧὩ;
        pvpDefense = ui != null && ui.ὡὨὠὢὡὭὫὤὭὭὭ;
        pvpDeck = pvpInfo.ὣὯὠὭὫὭὡὣὫὭὠ == ὪὨὡὣὡὠὯὮὭὯὡ.DeckSetting;
        var side = PvpSide(pvpDefense ? "defense" : "attack");
        if (side == null) return;
        pvpTitle = (string)side["title"];
        pvpFlip = side["flip"] != null && side["flip"].Type == JTokenType.Boolean && (bool)side["flip"];
        var chars = side["chars"] as JArray;
        if (chars == null) return;
        foreach (var token in chars)
        {
            var c = new PvpChar();
            long v;
            long.TryParse((string)token["char"], out v); c.Char = v;
            long.TryParse((string)token["costume"], out v); c.Costume = v;
            c.Name = (string)token["name"] ?? "?";
            c.Pos = GuideToGame(IntOr(token["pos"], -1));
            c.Order = IntOr(token["order"], 99);
            c.CostumeName = (string)token["costumeName"] ?? "";
            c.Note = (string)token["note"] ?? "";
            var seq = token["seq"] as JArray;
            if (seq != null) foreach (var q in seq)
            {
                long cos;
                if (!long.TryParse((string)q["costume"], out cos) || cos <= 0 || c.SeqCostume.Count >= 10) continue;
                c.SeqCostume.Add(cos);
                c.SeqBurst.Add(ClampBurst(cos, IntOr(q["burst"], 0)));
                c.SeqName.Add((string)q["name"] ?? "");
            }
            pvpChars.Add(c);
        }
        var deck = pvpDeck ? pvpInfo.ὦὮὡὭὦὨὠὡὥὪὦ : null;
        int n = 0;
        foreach (var c in pvpChars.OrderBy(x => x.Order))
        {
            var now = deck == null ? null : deck.FirstOrDefault(d => d != null && d.CharInvenIndex == c.Char);
            bool same = now != null && now.Position == c.Pos && now.Sequence == n + 1;
            if (deck != null && !same) pvpChanges++;
            string where = c.Char <= 0 ? "账号没有这个角色" : c.Pos < 0 ? "攻略没给站位" : Cell(c.Pos) + (deck == null ? "" : now == null ? "（不在阵上）" : same ? " ✔" : "（现在 " + Cell(now.Position) + " · 第 " + now.Sequence + " 个出手）");
            string seqText = c.SeqName.Count > 0 ? string.Join(" → ", c.SeqName.ToArray()) : (c.CostumeName != "" ? c.CostumeName + "（只普攻）" : "默认服装");
            pvpLines.Add((++n) + ". " + c.Name + "：" + where + " · " + seqText + (c.Note != "" ? " · ⚠ " + c.Note : ""));
        }
        if (deck != null && deck.Count != pvpChars.Count(x => x.Char > 0 && x.Pos >= 0)) pvpChanges++;
    }

    static long CurrentCostume(long charInvenIndex)
    {
        try { var info = ὪὮὣὫὮὮὣὩὥὯὠ.ὦὬὣὢὤὥὯὣὬὦὪ(charInvenIndex); return info == null ? 0L : info.UseCostume; } catch { return 0L; }
    }

    void ApplyPvp()
    {
        try
        {
            if (pvpInfo == null || !pvpDeck) { pvpStatus = "先进入游戏的「防御阵形」或「攻击阵形」编辑界面"; return; }
            var use = pvpChars.Where(c => c.Char > 0 && c.Pos >= 0).OrderBy(c => c.Order).ToList();
            if (use.Count == 0) { pvpStatus = "计划里这一边没有能摆的角色"; return; }
            if (use.GroupBy(c => c.Pos).Any(g => g.Count() > 1)) { pvpStatus = "攻略站位有重叠，没有摆"; return; }
            var built = new List<PvpBattleUserDeckInfo>();
            for (int i = 0; i < use.Count; i++)
            {
                var c = use[i];
                long main = c.SeqCostume.Count > 0 ? c.SeqCostume[0] : c.Costume > 0 ? c.Costume : CurrentCostume(c.Char);
                if (PvpCharInfo(c.Char) == null) { pvpStatus = "账号里找不到「" + c.Name + "」，没有摆（快照可能过旧，先同步一次）"; return; }
                if (main <= 0) { pvpStatus = "读不到「" + c.Name + "」的服装，没有摆"; return; }
                var info = new PvpBattleUserDeckInfo { CharInvenIndex = c.Char, Position = c.Pos, Sequence = i + 1, CostumeInvenIndex = main };
                for (int k = 0; k < c.SeqCostume.Count; k++) info.CostumeSeq.Add(new PvpBattleUserDeckCostumeSeq(c.SeqCostume[k], c.SeqBurst[k]));
                built.Add(info);
            }
            var deck = pvpInfo.ὦὮὡὭὦὨὠὡὥὪὦ;
            deck.Clear();
            deck.AddRange(built);
            int added = PvpSyncItems(built);
            pvpInfo.RefreshDeckEnvrionment(false);
            pvpStatus = "已按攻略摆好" + (pvpDefense ? "防守" : "进攻") + "阵形（" + built.Count + " 人）：确认无误后点游戏的「保存」；不想要就点游戏的取消 / 返回放弃";
            log.LogInfo("PVP 摆阵：" + (pvpDefense ? "防守" : "进攻") + " " + string.Join("，", use.Select(c => c.Name + "@" + c.Pos).ToArray()) + "（补装备信息 " + added + " 人）");
        }
        catch (Exception error) { pvpStatus = "摆阵失败：" + error.Message; Guard("ApplyPvp", error); }
    }

    static CharDBInfo PvpCharInfo(long charInvenIndex)
    {
        try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὦὬὣὢὤὥὯὣὬὦὪ(charInvenIndex); } catch { return null; }
    }

    // 游戏发 PvpBattleDeckSave 时，每个上阵角色的装备信息（ContentsItemInfo）从这一边的「编辑中装备表」按角色查；
    // 游戏自己加人时会顺手补一条（先抄存档里那条，没有就按当前穿戴新建），直接改阵容列表不补，
    // 新上阵的角色就缺这一项，服务器回 RPE_REQUEST_MISSING_PARAM 并断线（issue #8，2.41.13 反编译核对）。
    // 这里照游戏的做法补齐，并去掉已不在阵上的角色。返回新补的人数。
    int PvpSyncItems(List<PvpBattleUserDeckInfo> built)
    {
        var list = ὭὮὬὤὬὣὫὢὯὭὦ.ὥὤὡὮὩὦὧὭὣὬὦ(pvpDefense);
        var saved = ὭὮὬὤὬὣὫὢὯὭὦ.ὣὫὭὮὭὡὩὯὩὩὡ(pvpDefense);
        var keep = new HashSet<long>(built.Select(b => b.CharInvenIndex));
        list.RemoveAll(x => x == null || !keep.Contains(x.CharInvenIndex));
        int added = 0;
        foreach (var d in built)
        {
            long ci = d.CharInvenIndex;
            if (list.Any(x => x.CharInvenIndex == ci)) continue;
            var old = saved == null ? null : saved.Find(x => x != null && x.CharInvenIndex == ci);
            if (old != null) { list.Add(old.Clone()); added++; continue; }
            var info = new ContentsCharItemInfo { CharInvenIndex = ci };
            var ch = PvpCharInfo(ci);
            if (ch != null) info.ConnectPotentialCostume = ch.ConnectPotentialCostume;
            for (int i = 0; i < 5; i++) info.EquipInfo.Add(new ContentsEquipDBInfo { EquipInvenIndex = 0L, EquipType = i });
            List<EquipDBInfo> worn = null;
            try { ὬὪὤὧὪὩὣὪὨὬὮ.ὯὭὪὮὥὤὨὬὮὤὣ(ci, out worn); } catch { worn = null; }
            if (worn != null)
                foreach (var equip in worn)
                {
                    if (equip == null || equip.InvenIndex == 0L) continue;
                    int type = DoomType(equip);
                    if (type >= 0 && type <= 4) info.EquipInfo[type].EquipInvenIndex = equip.InvenIndex;
                }
            list.Add(info);
            added++;
        }
        return added;
    }

    void DrawPvp(Color good, Color warn, Color bad, Color muted)
    {
        string label = pvpDefense ? "防守" : "进攻";
        Heading("镜中之战 · " + label + "阵形");
        if (PvpSide("attack") == null && PvpSide("defense") == null)
        {
            GUILayout.Label("计划里没有 PVP 阵容：在格鲁菲终端「配队 → PVP」各选一套进攻、防守，同步过来。", Colored(warn, false));
            return;
        }
        if (pvpInfo == null) { GUILayout.Label("没找到游戏的 PVP 阵形界面。", Colored(muted, false)); return; }
        if (pvpTitle == "") { GUILayout.Label("计划里没有" + label + "阵容。", Colored(warn, false)); return; }
        GUI.enabled = pvpDeck;
        if (GUILayout.Button(pvpChanges > 0 || !pvpDeck ? "按攻略摆好" + label + "阵形（不保存，需点游戏「保存」）" : "阵形已与攻略一致，再摆一次", PrimaryButton())) ApplyPvp();
        GUI.enabled = true;
        if (pvpStatus != "") GUILayout.Label(pvpStatus, Colored(pvpStatus.StartsWith("已") ? good : bad, false));
        if (!pvpDeck) GUILayout.Label("点游戏的「" + label + "阵形」进入编辑后再摆。", Colored(warn, false));
        GUILayout.Label("攻略：" + pvpTitle + (pvpFlip ? "（攻略图已左右翻转）" : ""), Colored(Color.white, true));
        foreach (var line in pvpLines) GUILayout.Label(line, Colored(line.Contains("⚠") || line.Contains("没有") ? warn : Color.white, false));
        GUILayout.Label("保存阵形时游戏会拍下这一刻的装备：先在大厅用「穿戴」页的一键穿戴穿好「" + label + "队」再来保存；之后改了装备，点游戏的「更新装备信息」。", Colored(muted, false));
    }

    // ---------- 界面（窗口与标签在 AssistantUI.cs） ----------
    // 防点穿：在助手窗口下面放一块透明 uGUI 挡板，游戏的点击会落在挡板上（和点到游戏自己的面板一样）。
    // 绝不能禁用 EventSystem：战斗里 BattleGridTouchManager 每帧调用 EventSystem.current.RaycastAll，
    // current 变成 null 会抛空引用，游戏的 CrashReporter 随即退出游戏（2026-11-25 两次闪退的原因）。
    GameObject blockerRoot;
    RectTransform blockerRect;

    void Block(Rect screenRect)
    {
        try
        {
            if (blockerRoot == null)
            {
                blockerRoot = new GameObject("GearAssistantBlocker");
                UnityEngine.Object.DontDestroyOnLoad(blockerRoot);
                blockerRoot.layer = 2;
                var canvas = blockerRoot.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32000;
                blockerRoot.AddComponent<UnityEngine.UI.GraphicRaycaster>();
                var child = new GameObject("Area");
                child.layer = 2;
                child.transform.SetParent(blockerRoot.transform, false);
                var image = child.AddComponent<UnityEngine.UI.Image>();
                image.color = new Color(0f, 0f, 0f, 0f);
                image.raycastTarget = true;
                blockerRect = child.GetComponent<RectTransform>();
                blockerRect.anchorMin = Vector2.zero;
                blockerRect.anchorMax = Vector2.zero;
                blockerRect.pivot = Vector2.zero;
            }
            if (!blockerRoot.activeSelf) blockerRoot.SetActive(true);
            // IMGUI 原点在左上，uGUI 在左下；Overlay 画布无缩放时 1 单位 = 1 像素
            var canvasScale = blockerRoot.transform.lossyScale.x;
            if (canvasScale <= 0f) canvasScale = 1f;
            blockerRect.anchoredPosition = new Vector2(screenRect.x, Screen.height - screenRect.y - screenRect.height) / canvasScale;
            blockerRect.sizeDelta = new Vector2(screenRect.width, screenRect.height) / canvasScale;
        }
        catch (Exception error)
        {
            if (!blockerFailed) { blockerFailed = true; log.LogWarning("防点穿挡板创建失败：" + error.Message); }
        }
    }

    bool blockerFailed;

    void Unblock()
    {
        try { if (blockerRoot != null && blockerRoot.activeSelf) blockerRoot.SetActive(false); } catch { }
    }

    void OnDisable() { Unblock(); }
    void OnDestroy() { try { if (blockerRoot != null) UnityEngine.Object.Destroy(blockerRoot); } catch { } }

    // 长清单只列前 max 条，免得把按钮挤到下面
    static void DrawLines(List<string> lines, int max, Color color)
    {
        for (int i = 0; i < lines.Count && i < max; i++) GUILayout.Label("· " + lines[i], Colored(color, false));
        if (lines.Count > max) GUILayout.Label("…还有 " + (lines.Count - max) + " 项", Colored(color, false));
    }

    // 按队伍一键穿戴：先放全部按钮，确认时「确认 / 取消」在变更清单前面
    void DrawEquip(Color good, Color warn, Color bad, Color muted)
    {
        var teams = Teams();
        if (teams.Count == 0) return;
        Heading("队伍一键穿戴");
        if (confirmTeam >= 0 && confirmTeam < teams.Count && sendQueue == null)
        {
            GUILayout.Label("确认为「" + (string)teams[confirmTeam]["label"] + "」执行以下变更？", Colored(warn, true));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("确认穿戴", PrimaryButton())) { int team = confirmTeam; confirmTeam = -1; StartEquip(team); }
            if (GUILayout.Button("取消")) confirmTeam = -1;
            GUILayout.EndHorizontal();
            DrawLines(confirmLines, 40, Color.white);
        }
        else
        {
            for (int i = 0; i < teams.Count; i++)
            {
                int count = i < teamCounts.Count ? teamCounts[i] : 0;
                var gapLines = i < teamGaps.Count ? teamGaps[i] : new List<string>();
                GUI.enabled = sendQueue == null && !VerifyBusy() && doomQueue == null && opsMode == 0 && count > 0;
                string state = count > 0 ? " · 需换 " + count + " 件"
                    : equipCheckTeam == i ? " · 正在向服务器核对"
                    : equipUncheckedTeam == i ? " · 请求已发完，未经服务器核对"
                    : gapLines.Count > 0 ? " · 已按计划穿好，" + gapLines.Count + " 格空着" : " · 已穿好";
                if (GUILayout.Button((string)teams[i]["label"] + "（" + ((JArray)teams[i]["members"]).Count + " 人）" + state))
                {
                    confirmLines = new List<string>();
                    if (Moves(i, confirmLines).Count > 0) { confirmLines.AddRange(gapLines.Select(line => "注意：" + line)); confirmTeam = i; }
                }
                GUI.enabled = true;
            }
        }
        if (equipUncheckedTeam >= 0 && equipUncheckedTeam < teams.Count && sendQueue == null)
        {
            GUI.enabled = !VerifyBusy() && doomQueue == null && opsMode == 0 && !inBattle;
            if (GUILayout.Button("向服务器核对「" + (string)teams[equipUncheckedTeam]["label"] + "」的穿戴"))
            {
                equipCheckTeam = equipUncheckedTeam;
                equipCheckLabel = (string)teams[equipUncheckedTeam]["label"];
            }
            GUI.enabled = true;
        }
        if (equipStatus != "") GUILayout.Label(equipStatus, Colored(sendQueue != null || verifyKind == 2 ? warn : Level(equipLevel, good, warn, bad), false));
        if (confirmTeam < 0)
        {
            for (int i = 0; i < teams.Count && i < teamGaps.Count; i++)
                foreach (var line in teamGaps[i]) GUILayout.Label("  ⚠ " + (string)teams[i]["label"] + " · " + line, Colored(warn, false));
            GUILayout.Label("会从队外角色身上取下装备；请在大厅或角色界面使用，不要在战斗中点。", Colored(muted, false));
        }
    }

    // 末日之书一键穿戴：只改末日之书里的装备，和外面的配装互不影响
    void DrawDoom(Color good, Color warn, Color bad, Color muted)
    {
        if (doomPlan == null && doomError == "") return;
        Heading("末日之书 · 一键穿戴");
        if (doomPlan != null)
        {
            int people = (doomPlan["members"] as JArray ?? new JArray()).Count;
            if (doomConfirm && doomQueue == null)
            {
                GUILayout.Label("确认按末日之书计划换 " + doomConfirmCount + " 件？只改末日之书里的装备。", Colored(warn, true));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("确认穿戴", PrimaryButton())) { doomConfirm = false; StartDoom(); }
                if (GUILayout.Button("取消")) doomConfirm = false;
                GUILayout.EndHorizontal();
                DrawLines(doomLines, 40, Color.white);
            }
            else
            {
                bool busy = doomQueue != null || VerifyBusy() || sendQueue != null || opsMode != 0;
                GUI.enabled = !busy && doomTrusted && doomChanges > 0 && !inBattle;
                // 「穿好了」只在缓存是服务器数据时说：助手自己写进缓存、还没回读核对的，一律标「未经服务器核对」
                string text = doomQueue != null ? "末日之书穿戴中…"
                    : verifyKind == 1 || doomCheckPending ? "末日之书：正在向服务器核对…"
                    : doomChanges < 0 ? "末日之书：先进入一次游戏「末日之书」界面"
                    : !doomTrusted ? "末日之书：上次保存未经服务器核对（点下面「向服务器核对」）"
                    : doomChanges == 0 ? "末日之书已按计划穿好（" + people + " 人" + (doomCheckedAt != default(DateTime) ? " · 服务器核对 " + Clock(doomCheckedAt) : "") + "）"
                    : "末日之书一键穿戴（" + people + " 人 · 需换 " + doomChanges + " 件）";
                if (GUILayout.Button(text, doomChanges > 0 && doomTrusted ? PrimaryButton() : GUI.skin.button))
                {
                    doomLines = new List<string>();
                    var moves = DoomMoves(doomLines);
                    if (moves == null) { doomStatus = "客户端还没有末日之书数据：先进入一次游戏「末日之书」界面再点"; doomLevel = 1; }
                    else if (moves.Count > 0)
                    {
                        // 点的时候就把要发的内容整体算一遍、核对一遍；核对不过不让确认
                        try
                        {
                            var job = DoomBuild(moves);
                            doomLines.Insert(0, "分两步保存：先清格 " + job.Clear.Count + " 人，再穿戴 " + job.Wear.Count + " 人；第一批只发 1 人试探，每批内容写进 BepInEx 日志；发完向服务器回读核对，对上了才算穿好"
                                + (job.Fixes.Count > 0 ? "；顺带修正末日缓存 " + job.Fixes.Count + " 处（已不在背包的装备清成空格）" : "")
                                + (doomOffRoster + job.Skipped > 0 ? "；" + (doomOffRoster + job.Skipped) + " 件的角色不在末日之书名单里，不发" : ""));
                            doomConfirmCount = moves.Count;
                            doomConfirm = true;
                            doomStatus = "";
                        }
                        catch (Exception error) { doomStatus = "核对没通过，不发送：" + error.Message; doomLevel = 2; }
                    }
                }
                // 随时可以向服务器回读一次：面板上的数字就按服务器数据算
                GUI.enabled = !busy && !inBattle && doomChanges >= 0;
                if (GUILayout.Button(!doomTrusted ? "向服务器核对（上次结果未确认）" : "向服务器核对末日之书装备")) doomCheckPending = true;
                GUI.enabled = true;
            }
            if (doomOffRoster > 0 && !doomConfirm) GUILayout.Label("另有 " + doomOffRoster + " 件：角色不在末日之书名单里（游戏只给名单里的角色存装备），不算进「需换」，也不会发", Colored(muted, false));
        }
        if (doomStatus != "") GUILayout.Label(doomStatus, Colored(doomQueue != null || verifyKind == 1 ? warn : Level(doomLevel, good, warn, bad), false));
        if (doomError != "") GUILayout.Label(doomError, Colored(bad, false));
        if (doomDangling > 0 && !doomConfirm) GUILayout.Label("⚠ 末日之书里有 " + doomDangling + " 件装备已不在背包（多半被分解了），一键穿戴时会一并清成空格", Colored(warn, false));
        if (doomPlan != null && !doomConfirm)
        {
            DateTime created;
            string line = "计划 " + (DateTime.TryParse((string)doomPlan["createdAt"], out created) ? created.ToLocalTime().ToString("MM-dd HH:mm") : "?");
            var summary = doomPlan["summary"] as JObject;
            if (summary != null)
            {
                var carries = summary["carries"] as JArray;
                if (carries != null && carries.Count > 0) line += " · 主 C：" + string.Join("、", carries.Select(token => (string)token).ToArray());
                int missing = (int?)summary["short"] ?? 0;
                if (missing > 0) line += " · 还缺 " + missing + " 件（格鲁菲终端「末日之书」页看要造什么）";
            }
            GUILayout.Label(line, Colored(muted, false));
            GUILayout.Label(inBattle ? "战斗中不能换末日之书装备。" : "要先在这次登录里进过一次末日之书界面，再回大厅点（不要开着末日之书界面）；穿完重进末日之书即可看到。", Colored(inBattle ? warn : muted, false));
        }
    }
}
