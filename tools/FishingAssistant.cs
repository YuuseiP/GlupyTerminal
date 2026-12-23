using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;
using gamfs;
using gamfs.Fishing;
using Proto.Net;
using Proto.Design.common;

// 自动钓鱼（F11 开 / 关）。只在钓鱼场景（FishingGameFieldDefaultUI）里工作，替玩家按游戏自己的按钮：
//   抛竿：HoldInputBinder.OnPointerDown / OnPointerUp（与按住、松开空格同一入口），在最好的蓄力档位里松手
//   咬钩：BiteDetected 时 OnClickUI(_goBtnHook)；其他状态绝不点（游戏会判「提竿失败」）
//   搏斗：OnClickUI(_goBtnFight)；每一波模拟指针轨迹，比较「现在打普通区」和「等弱点」的伤害 / 时间收益，选伤害最大的；
//         弱点被陷阱 / 贝壳盾 / 牙齿 / 回复挡住或等不到就打普通区；格挡石只挡普通区；定身（Freeze）连点解除，牙齿 / 回复压到就点掉
//   按住型（Hold）：指针压到起点 / 终点时 FishingSkillHoldItem.OnPointerDown，一路按住，压到另一端时松开（成功算弱点命中）
//   收益：开着期间按鱼箱新增的鱼统计每小时条数、珍稀条数和按售价折算的钓鱼币
//   结果弹窗：「获得鱼」「钓鱼升级」弹窗稍等后按返回关闭，然后继续下一竿
//   整理鱼箱（AutoSell）：鱼箱满了才整理，先锁定要保留的鱼、解锁不该留却上了锁的鱼（UnlockBelowKeep），再卖掉其余未锁定的鱼。
//         要保留 = 品阶 ≥ KeepGrade；KeepExtremeOnly 开着时还要尺寸带「MAX / MIN」标记（与鱼箱图标同一判定：
//         Size ≥ 鱼表 MaxSize 或 Size ≤ 鱼表 MinSize），同品阶的普通尺寸也卖掉。
//         锁定 / 出售调用的是商店「一键锁定」「一键出售」用的同一组客户端函数，列表构造方式照抄商店界面。
//   饵团（UseBait / BuyBait）：抛竿前饵团效果没了就用一个（FishingManager.UseItem，和点饵团按钮、确认框「确定」同一函数）；
//         饵团用完了按商店购买窗口的算法用钓鱼币买 BuyBait 个（ὣὪὯὪὦὧὣὥὩὭὢ 的购买函数），只认钓鱼币标价，绝不花钻石。
//   钓点时间到（ReturnOnTimeUp）：钓点房间有时长（FishingDefaultTable.RoomDuration），到点后游戏等这一竿结束、把人送回码头并提示
//         「游戏时间结束」。旁观 FishingManager.EnterLobby 认出这一种回码头，等码头加载完关掉提示，再调钓点「移动」按钮确认后
//         用的同一个 FishingManager.EnterPackFishing(原钓点) 回去，回到钓鱼界面后接着钓。
//   伤害请求跟踪（12-10）：旁观每一下出手发出的「鱼体力更新」请求和服务器的回应 / 拒绝（只记账，不改请求）。客户端要等回应才扣鱼血，
//         网络慢时打死鱼的那一下还没回来、后面几下已经排上队，到服务器时鱼已是 0 血，被拒成「已耗尽体力」（error:150302）。
//         所以出手前先扣掉「还在路上的伤害」：已经够打死就等回应；时限判断按实测往返和排队估到达时间；抛竿前等上一条鱼的请求全部落地。
//         被拒时按「多打了一下 / 出手晚了 / 原因不明」写日志。
// 不发任何自制网络包，所有请求都由游戏原有流程发出。游戏自带的「自动钓鱼」（Auto 状态）运行时本助手不动。
// 2026-11-30 依据反编译 Assembly-CSharp（12-01 客户端；当前适配的 MVID 见编译时生成的 ClientLock）编写，游戏内行为未实机验证。
public sealed class FishingAssistant : MonoBehaviour
{
    public static KeyCode Hotkey = KeyCode.F11;
    public static bool LoopCasting = true;         // 钓完一条自动抛下一竿
    public static bool AutoSell = true;            // 鱼箱满了自动整理（锁要留的、卖其余）后继续钓；关掉则满了就停
    public static int KeepGrade = 4;               // 品阶 ≥ 此值的鱼锁定保留：1 普通、2 稀有、4 传说（游戏商店把 ≥2 当珍稀）
    public static bool KeepExtremeOnly = true;     // 品阶够的鱼里只留尺寸带 MAX / MIN 标记的，其余照卖
    public static bool UnlockBelowKeep = true;     // 整理时把不该留却上了锁的鱼（含手动锁的）先解锁再卖
    public static bool UseBait = true;             // 抛竿前饵团效果没了就用一个
    public static int BuyBait = 10;                // 饵团用完时用钓鱼币买多少个；0 = 不买
    public static bool ReturnOnTimeUp = true;      // 钓点时间到被送回码头后，自动回原钓点接着钓；关掉则到点就停
    const int BaitId = 1;                         // 钓鱼界面饵团按钮固定用 FishingConsumable 1 号道具（FishingBaitInfoItem 里写死）
    static readonly FieldInfo HoldStartField = typeof(FishingSkillHoldItem).GetField("_rectStart", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo HoldEndField = typeof(FishingSkillHoldItem).GetField("_rectEnd", BindingFlags.Instance | BindingFlags.NonPublic);
    // 按住道具的「本轮已结束（成功或超时）」标志；结束后它不再响应按键，助手回到普通出手
    static readonly FieldInfo HoldDoneField = typeof(FishingSkillHoldItem).GetField("ὢὨὡὥὬὩὭὤὦὣὮ", BindingFlags.Instance | BindingFlags.NonPublic);

    const BindingFlags Field = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly FieldInfo CastingField = typeof(FishingGameFieldDefaultUI).GetField("_castingCharger", Field);
    static readonly FieldInfo PickerField = typeof(FishingGameFieldDefaultUI).GetField("_hitzonePicker", Field);
    static readonly FieldInfo SkillField = typeof(FishingGameFieldDefaultUI).GetField("_skillCaster", Field);
    static readonly FieldInfo NeedleField = typeof(FishingGameFieldDefaultUI).GetField("_needleMover", Field);
    static readonly FieldInfo InputField = typeof(FishingGameFieldDefaultUI).GetField("_inputBinder", Field);
    static readonly FieldInfo HookField = typeof(FishingGameFieldDefaultUI).GetField("_goBtnHook", Field);
    static readonly FieldInfo FightField = typeof(FishingGameFieldDefaultUI).GetField("_goBtnFight", Field);
    static readonly FieldInfo BaitField = typeof(FishingGameFieldDefaultUI).GetField("_baitInfo", Field);
    // 鱼箱是否已满（与游戏抛竿前的检查同一方法）；找不到就不检查，靠「抛竿没反应」兜底停手
    static readonly MethodInfo InvenFullMethod = typeof(FishingGameFieldDefaultUI).GetMethod("ὯὦὨὡὯὧὯὤὮὩὭ", Field, null, Type.EmptyTypes, null);

    ManualLogSource log;
    string lastGuardError = "";
    bool active;
    string status = "";
    string warn = "";

    FishingGameFieldDefaultUI ui;
    float nextFind;
    FishingCastingCharger charger;
    FishingHitzonePicker picker;
    FishingSkillCaster skills;
    FishingNeedleMover needle;
    HoldInputBinder input;
    GameObject hookButton;
    GameObject fightButton;
    FishingBaitInfoItem baitButton;   // 可能为空：找不到就不看按钮亮没亮

    ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ lastState;
    float stateSince;
    float actAt = -1f;
    bool pointerDown;
    float pointerAt;
    int castTries;
    float lastPress;
    float nextMash;
    Vector3 lastNeedle;
    float popupSeen = -1f;
    // 服务器报错弹窗（MessagePopupUI）：只自动关「已耗尽体力」（error:150302 = 鱼体力更新请求 503 被拒、错误码 2），别的报错停手、不替玩家点
    static readonly FieldInfo MessageTextField = typeof(MessagePopupUI).GetField("_textMessage", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo MessageOkField = typeof(MessagePopupUI).GetField("_buttonOK", BindingFlags.Instance | BindingFlags.NonPublic);
    float errorSeen = -1f;
    readonly List<float> errorCloses = new List<float>();
    float missingSince = -1f;
    int sessionCasts;
    float settleUntil;   // 伤害请求跟踪不可用时的兜底：鱼跑掉后先等 5 秒再抛竿，上一条鱼的伤害请求可能还在路上，回应迟到会打断下一竿
    int unstuck;

    // ---------- 伤害请求跟踪（12-10 按客户端 1F4C8DDE 的反编译核对，12-17 适配 B709BFE5 时逐行对过没有变化）----------
    // 每一下出手：FishingManager 发 ὣὪὯὪὦὧὣὥὩὭὢ.ὬὠὭὮὨὩὮὬὥὣὯ(-伤害, 回调)（鱼回血也走它，值为正），回调里才扣本地鱼血、做死亡检查。
    // 请求走 NetworkManager 的串行队列（HTTP，前一个回应回来才发下一个；超时 5～6 秒后同一个包退避重发，最长到发出后 20 秒），回应严格按顺序。
    // 服务器拒绝：错误码 1（没有进行中的搏斗）只记游戏日志、不弹窗、不走回调；其他错误码走 NetworkManager.OpenPacketErrorPopup，
    //   文字编号 = 100000 + 包号 × 100 + 错误码，503 × 100 + 2 = 150302「已耗尽体力」，也不走回调。
    // 这里旁观请求函数（记下发出时刻、鱼血、时限、前面还在路上的伤害，并把回调包一层记回应时刻）和 OpenPacketErrorPopup（记拒绝），只记账不改值。
    sealed class NetHit
    {
        public float At;          // 发出（进游戏队列）的时刻，realtimeSinceStartup
        public int Delta;         // 负 = 伤害，正 = 鱼回血
        public int Serial;        // 第几条鱼（fightSerial）
        public float Hp;          // 发出时客户端的鱼血（只含已回应的伤害）
        public float Limit;       // 发出时客户端的时限（界面上的「体力」，按整秒扣）
        public int Ahead;         // 发出时这条鱼前面还在路上的伤害
        public int Queued;        // 发出时前面还在路上的请求个数（不分鱼）
    }
    const int StaminaPacket = (int)PacketCodeTypeProto.Types.PacketCodeType.FishingBiteFishStaminaUpdate;   // 503
    const float NetGiveUp = 25f;   // 游戏退避重发到发出后 20 秒为止，再过 5 秒还没回应就不等了
    readonly List<NetHit> netQueue = new List<NetHit>();
    bool tracking;                 // 两个钩子都挂上了
    string netHook = "";           // 非空：钩子没挂上（游戏更新后要重新核对），退回旧规则
    int fightSerial, caughtSerial = -1, escapedSerial = -1;
    float replyAvg = -1f;          // 前面没有排队时一个伤害请求的往返（滑动平均，秒）
    float fightReplySum, fightReplyMax;
    int fightReplyCount, fightHeld;
    bool replyHolding;
    int totalHeld, rejectExtra, rejectLate, rejectOther, netLost;
    string lastReject = "";        // 最近一次拒绝的原因（给弹窗那行日志用）
    float lastNetTrouble = -100f;  // 最近一次拒绝 / 超时的时刻，realtimeSinceStartup

    // 钓点时间到 → 游戏送回码头 → 自动回原钓点（时间都用 unscaledTime）
    // 切图协程：EnterPackFishing 在钓鱼包内移动时跑它，跑完置空；还在跑时再调 EnterPackFishing 会把它掐掉重来
    static readonly FieldInfo MoveRoutineField = typeof(FishingManager).GetField("ὬὠὭὥὮὤὪὨὠὦὯ", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo TipConfirmField = typeof(AvatarFishingMessagePopupUI).GetField("_objBtnConfirm", BindingFlags.Instance | BindingFlags.NonPublic);
    int backPhase;       // 0 无；1 等码头加载完、弹出「游戏时间结束」提示；2 等码头的弹窗落定；3 已调 EnterPackFishing，等钓鱼界面回来
    float backAt;        // 这一阶段开始的时间
    float tipSeen = -1f;
    int backMap;         // 要回去的钓点（MapGroupId）
    int lastMap;         // 最近在钓鱼界面时的钓点，钩子里读不到时备用
    int backs;           // 这次开游戏自动回钓点的次数
    string backHook = "";   // 非空：EnterLobby 没挂上，时间到只能停手
    float resumeAt;      // 回到钓点后到这个时间（Time.time）再抛竿，让场景、船和蓄力条先就位

    // 抛竿最佳档位（按客户端抛竿表采样得到）
    bool castReady;
    int bestGrade;
    float releaseLow, releaseHigh;

    int casts, catches, misses, crits, hits;

    // 整理鱼箱
    int purgePhase;            // 0 空闲、1 等锁定回应、2 等出售回应
    float purgeAt;
    int purgeLocked, purgeUnlocked, purgeSold, purgeCoins;
    int totalSold, totalCoins, totalLocked, totalUnlocked;

    // 按住型技能
    FishingSkillHoldItem holdItem;
    RectTransform holdTarget;
    bool holdDown;

    // 给 F10 面板「钓鱼」页用（GearAssistant / AssistantUI.cs）：只读状态和开关，不碰钓鱼逻辑
    public static FishingAssistant Current;
    public bool InScene { get { return ui != null; } }
    public bool GoingBack { get { return active && backPhase != 0; } }
    public bool Running { get { return active; } }
    public int Catches { get { return catches; } }
    public bool Purging { get { return purgePhase != 0 || purgeRequested; } }
    // 一键整理鱼箱：钓鱼场景里、没在整理、自动钓鱼开着（排到下一竿前）或没开且没在抛竿 / 搏斗时可用
    public bool CanPurge { get { return ui != null && !Purging && (active || lastState == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.None); } }

    // F10「钓鱼」页「一键整理鱼箱」：与鱼箱满了自动整理同一流程（锁要留的、解锁不该留的、卖其余），不看 AutoSell 开关
    public void PurgeNow()
    {
        if (!CanPurge) return;
        if (active) { purgeRequested = true; status = "排队：下一竿前整理鱼箱"; return; }
        warn = "";
        StartPurge(Time.time, "手动一键整理");
    }

    // 网络一行：跟踪没挂上时说明；往返慢、等过回应或被拒过才显示，平时不占地方
    string NetLine()
    {
        if (netHook != "") return netHook;
        int rejects = rejectExtra + rejectLate + rejectOther;
        if (rejects == 0 && totalHeld == 0 && netLost == 0 && replyAvg < 0.5f) return null;
        string line = "网络：伤害回应往返约 " + (replyAvg < 0f ? "?" : replyAvg.ToString("0.00")) + " 秒";
        if (totalHeld > 0) line += " · 路上的伤害已够打死、等回应 " + totalHeld + " 次";
        if (rejects > 0) line += " · 服务器拒绝伤害 " + RejectSummary();
        if (netLost > 0) line += " · " + netLost + " 个请求超时没回应";
        return line;
    }

    string RejectSummary()
    {
        if (!tracking) return "原因没记到（伤害请求跟踪不可用）";
        return "多打 " + rejectExtra + " / 出手晚 " + rejectLate + " / 原因不明 " + rejectOther + (replyAvg > 0f ? "，往返约 " + replyAvg.ToString("0.00") + " 秒" : "");
    }

    // 与按 F11 完全相同：在钓鱼场景里开 / 关
    public void Toggle()
    {
        if (active) Stop("手动关闭");
        else if (ui != null) Begin();
    }

    void Begin()
    {
        if (GearAssistant.TradeBusy) { warn = "跑商 / 跑图正在进行，自动钓鱼没开"; log.LogInfo(warn); return; }
        active = true;
        warn = "";
        castTries = 0;
        sessionCasts = 0;
        actAt = -1f;
        baitOff = buyOff = "";
        CountNewFish(false);
        log.LogInfo("自动钓鱼开启");
    }

    // 顶部浮条和 F10「钓鱼」页共用的状态行
    public List<string> ReportLines()
    {
        var lines = new List<string>();
        if (active)
        {
            lines.Add("自动钓鱼：开（" + Hotkey + " 关）· " + status);
            lines.Add("抛竿 " + casts + " · 钓到 " + catches + " · 失手 " + misses + " · 出手：弱点 " + crits + " / 普通 " + hits + " · 普通区缩没 " + fails);
            if (AutoSell) lines.Add("鱼箱满了自动整理（" + KeepRule() + "）· 已锁 " + totalLocked + (totalUnlocked > 0 ? " · 已解锁 " + totalUnlocked : "") + " · 已卖 " + totalSold + "（+" + totalCoins + " 钓鱼币）");
            if (UseBait) lines.Add(BaitLine());
            if (backHook != "") lines.Add(backHook);
            else if (backs > 0) lines.Add("钓点时间到已自动回钓点 " + backs + " 次");
            string net = NetLine();
            if (net != null) lines.Add(net);
            lines.Add(RateLine());
        }
        else
        {
            lines.Add("自动钓鱼：关（按 " + Hotkey + " 开）");
            if (purgePhase != 0) lines.Add("整理鱼箱中：" + status);
            else if (warn != "") lines.Add(warn);
            if (casts > 0) lines.Add("这次开游戏累计：抛竿 " + casts + " · 钓到 " + catches + " · 失手 " + misses + (totalSold > 0 ? " · 已卖 " + totalSold + "（+" + totalCoins + " 钓鱼币）" : ""));
        }
        return lines;
    }

    public void Init(ManualLogSource logger)
    {
        Current = this;
        log = logger;
        if (CastingField == null || PickerField == null || SkillField == null || NeedleField == null || InputField == null || HookField == null || FightField == null)
            log.LogWarning("自动钓鱼：钓鱼界面字段缺失，游戏更新后需要重新适配");
        string missing = FieldsMissing();
        if (missing != "") log.LogWarning("自动钓鱼：找不到 " + missing + " 的字段，搏斗取舍会退回旧规则（等弱点最多 " + LegacyWait + " 秒）");
        try
        {
            MethodInfo enterLobby = null;
            foreach (var m in typeof(FishingManager).GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                var ps = m.GetParameters();
                if (m.Name == "EnterLobby" && ps.Length >= 2 && ps[0].ParameterType == typeof(bool) && ps[1].ParameterType == typeof(int)) { enterLobby = m; break; }
            }
            if (enterLobby == null) throw new MissingMethodException("FishingManager", "EnterLobby(bool, int, …)");
            new HarmonyLib.Harmony("local.browndust.fishing").Patch(enterLobby,
                new HarmonyLib.HarmonyMethod(typeof(FishingAssistant).GetMethod("OnEnterLobby", BindingFlags.Static | BindingFlags.NonPublic)));
        }
        catch (Exception error)
        {
            backHook = "钓点时间到后自动回钓点不可用（游戏更新后要重新核对 FishingManager.EnterLobby）：" + error.Message;
            log.LogWarning("自动钓鱼：" + backHook);
        }
        // 伤害请求跟踪：先挂拒绝的钩子，挂上了再挂请求的（只挂一半的话被拒的请求会一直算「在路上」）
        try
        {
            var harmony = new HarmonyLib.Harmony("local.browndust.fishing");
            var popup = typeof(BDNetwork.NetworkManager).GetMethod("OpenPacketErrorPopup", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int), typeof(int), typeof(bool) }, null);
            if (popup == null) throw new MissingMethodException("NetworkManager", "OpenPacketErrorPopup(int, int, bool)");
            harmony.Patch(popup, new HarmonyLib.HarmonyMethod(typeof(FishingAssistant).GetMethod("OnPacketError", BindingFlags.Static | BindingFlags.NonPublic)));
            // 编译期引用：游戏更新改了名字或签名，编译就会报错
            var send = new Action<int, Action<int>>(ὣὪὯὪὦὧὣὥὩὭὢ.ὬὠὭὮὨὩὮὬὥὣὯ).Method;
            harmony.Patch(send, new HarmonyLib.HarmonyMethod(typeof(FishingAssistant).GetMethod("OnStaminaSend", BindingFlags.Static | BindingFlags.NonPublic)));
            tracking = true;
        }
        catch (Exception error)
        {
            netHook = "伤害请求跟踪不可用，按旧规则（最后 1 秒、鱼跑后等 5 秒）出手：" + error.Message;
            log.LogWarning("自动钓鱼：" + netHook);
        }
    }

    // FishingManager.EnterLobby(带提示, 提示文字编号, …) 的前缀，只旁观不拦。2026-12-04 反编译核对，带提示回码头只有两处：
    //   钓鱼界面的房间计时器到点（FishingGameFieldDefaultUI → 等状态回到 None → ReleaseFishing → EnterLobby(true)，编号 0 = 文字 38072「游戏时间结束」）；
    //   多人房重连失败（FishingNetworkManager 重连回应里房间已不在进行中，编号 125891）。手动回码头都不带提示。
    //   前者自动回钓点；后者是网络断线，停手并写清原因。前缀里当前钓点编号还没被改成码头（0）。
    static void OnEnterLobby(bool __0, int __1)
    {
        try
        {
            var self = Current;
            if (self == null || !__0) return;
            if (__1 == 0) self.OnRoomTimeUp();
            else if (__1 == 125891) self.OnRoomLost();
        }
        catch { }
    }

    void OnRoomLost()
    {
        log.LogInfo("自动钓鱼：网络断线后钓鱼房间重连失败，游戏把人送回码头（提示编号 125891）" + (netQueue.Count > 0 ? "，还有 " + netQueue.Count + " 个伤害请求没回应，不再等" : ""));
        netQueue.Clear();
        lastNetTrouble = Time.realtimeSinceStartup;
        if (active) Stop("网络断线：钓鱼房间重连失败，游戏把你送回了码头（网络稳了再进钓点按 " + Hotkey + "）");
    }

    // ---------- 伤害请求跟踪的两个钩子（只记账，不改请求内容；回调包一层，原回调照常调用）----------
    static void OnStaminaSend(int __0, ref Action<int> __1)
    {
        var self = Current;
        if (self == null) return;
        try
        {
            var hit = self.NetSent(__0);
            var inner = __1;
            __1 = delegate(int value)
            {
                try { self.NetReplied(hit); } catch { }
                if (inner != null) inner(value);
            };
        }
        catch { }
    }

    static void OnPacketError(int __0, int __1)
    {
        if (__0 != StaminaPacket) return;
        var self = Current;
        if (self == null) return;
        try { self.NetRejected(__1); } catch (Exception error) { self.Guard("伤害请求被拒", error); }
    }

    NetHit NetSent(int delta)
    {
        float strength, crit, hp, limit;
        ReadFight(out strength, out crit, out hp, out limit);
        int ahead = 0;
        for (int i = 0; i < netQueue.Count; i++)
            if (netQueue[i].Serial == fightSerial && netQueue[i].Delta < 0) ahead -= netQueue[i].Delta;
        var hit = new NetHit { At = Time.realtimeSinceStartup, Delta = delta, Serial = fightSerial, Hp = hp, Limit = limit, Ahead = ahead, Queued = netQueue.Count };
        netQueue.Add(hit);
        return hit;
    }

    void NetReplied(NetHit hit)
    {
        int index = netQueue.IndexOf(hit);
        if (index < 0) return;
        // 回应按顺序：排在它前面还没记到回应的（错误码 1 之类，不走回调也不弹窗）一并算已回应
        netQueue.RemoveRange(0, index + 1);
        float took = Time.realtimeSinceStartup - hit.At;
        if (hit.Queued == 0) replyAvg = replyAvg < 0f ? took : replyAvg * 0.8f + took * 0.2f;
        if (hit.Serial == fightSerial)
        {
            fightReplySum += took;
            fightReplyCount++;
            if (took > fightReplyMax) fightReplyMax = took;
        }
    }

    // 服务器拒绝了队首那个请求：按发出时的账判断原因
    void NetRejected(int code)
    {
        float now = Time.realtimeSinceStartup;
        lastNetTrouble = now;
        NetHit hit = null;
        if (netQueue.Count > 0) { hit = netQueue[0]; netQueue.RemoveAt(0); }
        string head = "自动钓鱼：伤害请求被服务器拒绝（error:" + (100000 + StaminaPacket * 100 + code) + "）——原因：";
        if (hit == null)
        {
            rejectOther++;
            lastReject = "原因不明：没记到对应的出手";
            log.LogInfo(head + lastReject + "（钩子挂上前发出的，或已超过 " + NetGiveUp + " 秒不再等）");
            return;
        }
        float took = now - hit.At;
        float half = replyAvg > 0f ? replyAvg * 0.5f : 0.15f;
        string what = hit.Delta < 0 ? "伤害 " + (-hit.Delta) : "鱼回血 " + hit.Delta;
        string net = "从出手到被拒 " + took.ToString("0.00") + " 秒，发出时前面排着 " + hit.Queued + " 个请求" + (replyAvg > 0f ? "，平时往返约 " + replyAvg.ToString("0.00") + " 秒" : "");
        if (hit.Delta < 0 && hit.Ahead > 0 && hit.Ahead >= hit.Hp)
        {
            rejectExtra++;
            lastReject = "多打了一下：鱼在服务器上已经被打空";
            log.LogInfo(head + "多打了一下。发这一下（" + what + "）时鱼还剩 " + hit.Hp + " 血，前面还在路上的 " + hit.Ahead + " 伤害已经够打空它，服务器上鱼体力已是 0，这一下作废（" + net + "）");
        }
        else if (hit.Serial == caughtSerial)
        {
            rejectExtra++;
            lastReject = "多打了一下：这条鱼已经钓到";
            log.LogInfo(head + "多打了一下。这条鱼已经钓到，这一下（" + what + "）作废（发出时鱼还剩 " + hit.Hp + " 血、前面在路上 " + hit.Ahead + "；" + net + "）");
        }
        else if (hit.Serial == escapedSerial || took - half >= hit.Limit - 1f)
        {
            rejectLate++;
            lastReject = "出手晚了：到服务器时已过时限";
            log.LogInfo(head + "出手晚了。发这一下（" + what + "）时时限只剩 " + hit.Limit.ToString("0.#") + "（按整秒扣），排队加路上约 " + (took - half).ToString("0.00")
                + " 秒才到服务器，已过服务器的时限" + (hit.Serial == escapedSerial ? "（这条鱼时限到跑了）" : "") + "（" + net + "）");
        }
        else
        {
            rejectOther++;
            lastReject = "原因不明：出手时时限和鱼血都还够";
            log.LogInfo(head + "原因不明。发这一下（" + what + "）时时限还剩 " + hit.Limit.ToString("0.#") + "、鱼还剩 " + hit.Hp + " 血、前面在路上 " + hit.Ahead + "，服务器却说体力已耗尽（"
                + net + "）。多半是网络卡住、请求重发后才到，服务器的计时已经走完");
        }
    }

    // 超过 NetGiveUp 秒还没回应的请求不再等（游戏这时多半已弹网络错误窗）
    void PruneNet()
    {
        if (netQueue.Count == 0) return;
        float now = Time.realtimeSinceStartup;
        int drop = 0;
        while (netQueue.Count > 0 && now - netQueue[0].At > NetGiveUp) { netQueue.RemoveAt(0); drop++; }
        if (drop == 0) return;
        netLost += drop;
        lastNetTrouble = now;
        log.LogInfo("自动钓鱼：" + drop + " 个伤害请求 " + NetGiveUp + " 秒没有回应（网络断了，或游戏已放弃重发），不再等");
    }

    // 这条鱼还在路上（已发出、服务器还没回应）的伤害合计
    int PendingDamage(out int count)
    {
        int sum = 0;
        count = 0;
        for (int i = 0; i < netQueue.Count; i++)
        {
            var hit = netQueue[i];
            if (hit.Serial != fightSerial || hit.Delta >= 0) continue;
            sum -= hit.Delta;
            count++;
        }
        return sum;
    }

    // 这一下预计多久到服务器：前面排着的请求一个一个回应完才轮到它，再加它自己的往返
    float ArrivalDelay(int queued)
    {
        return (queued + 1) * (replyAvg > 0f ? replyAvg : 0.3f);
    }

    // 出手前：还在路上的伤害已经够打空这条鱼，就别再打（多打的那几下到服务器时鱼已是 0 血，会被拒成「已耗尽体力」）
    bool WaitReplies()
    {
        if (!tracking) return false;
        PruneNet();
        int count;
        int pending = PendingDamage(out count);
        float strength, crit, hp, limit;
        if (count == 0 || !ReadFight(out strength, out crit, out hp, out limit) || pending < hp)
        {
            replyHolding = false;
            return false;
        }
        if (!replyHolding) { replyHolding = true; fightHeld++; totalHeld++; }
        status = "前面 " + count + " 下伤害（共 " + pending + "）还在路上，已够打空这条鱼（剩 " + hp + " 血），等服务器回应";
        return true;
    }

    void OnRoomTimeUp()
    {
        int map = Singleton<FishingManager>.ὪὡὩὨὪὠὬὬὮὪὣ ? Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ.ὡὣὮὭὤὪὭὯὭὦὥ : 0;
        if (map <= 0) map = lastMap;
        log.LogInfo("自动钓鱼：钓点时间到，游戏送回码头（钓点 " + map + "）" + (active && ReturnOnTimeUp && map > 0 ? "，到码头后自动回去接着钓" : ""));
        if (!active) return;
        if (map <= 0) { Stop("钓点时间到被送回码头（没记下是哪个钓点，没法自动回去）"); return; }
        if (!ReturnOnTimeUp) { Stop("钓点时间到被送回码头（设置为不自动回钓点）"); return; }
        if (pointerDown && input != null) { try { input.OnPointerUp(null); } catch { } }
        pointerDown = false;
        ReleaseHold();
        backMap = map;
        backPhase = 1;
        backAt = Time.unscaledTime;
        tipSeen = -1f;
        status = "钓点时间到，等回到码头";
    }

    // 回码头途中（钓鱼界面不在）每帧调用：等码头加载完 → 关「游戏时间结束」提示 → 等码头的弹窗（渔笼结果等）落定 → 回原钓点
    void GoBack()
    {
        float now = Time.unscaledTime;
        if (!ReturnOnTimeUp) { backPhase = 0; Stop("钓点时间到被送回码头（已关闭自动回钓点）"); return; }
        if (now - backAt > 120f)
        {
            int phase = backPhase;
            backPhase = 0;
            Stop("钓点时间到后 2 分钟没能回到钓点（卡在第 " + phase + " 步），请手动进钓点再按 " + Hotkey);
            return;
        }
        if (!Singleton<FishingManager>.ὪὡὩὨὪὠὬὬὮὪὣ) { status = "等钓鱼管理器"; return; }
        var fm = Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
        bool moving = MoveRoutineField != null && MoveRoutineField.GetValue(fm) != null;
        if (backPhase == 1)
        {
            status = "钓点时间到，等回到码头";
            var harbor = FindObjectOfType<AvatarFishingHarborUI>();
            if (harbor == null || !harbor.gameObject.activeInHierarchy) return;
            var tip = FindObjectOfType<AvatarFishingMessagePopupUI>();
            if (tip != null && tip.gameObject.activeInHierarchy)
            {
                if (tipSeen < 0f) tipSeen = now;
                if (now - tipSeen < 1.5f) return;
                var ok = TipConfirmField == null ? null : TipConfirmField.GetValue(tip) as GameObject;
                if (ok != null) tip.OnClickUI(ok);
                else tip.OnClickBackButton();
                log.LogInfo("自动钓鱼：已关掉码头的「游戏时间结束」提示");
            }
            else if (now - backAt < 30f) return;   // 提示在码头加载完才弹；30 秒还没弹就不等了
            backPhase = 2;
            backAt = now;
            return;
        }
        if (backPhase == 2)
        {
            // 码头加载完还会陆续弹渔笼结果、领奖励的窗口（各要一次请求），等几秒再走；切图时游戏会把这些窗口一起关掉
            status = "回到码头，稍后回原钓点";
            if (now - backAt < 5f || moving) return;
            fm.EnterPackFishing(backMap);
            log.LogInfo("自动钓鱼：回原钓点 " + backMap);
            backPhase = 3;
            backAt = now;
            return;
        }
        status = "正在回到钓点";
    }

    // 回原钓点后钓鱼界面重新出现：清掉上一个界面留下的按键 / 计时状态，稍等再抛竿
    void BackInScene()
    {
        backPhase = 0;
        backs++;
        pointerDown = false;
        castTries = 0;
        settleUntil = 0f;
        popupSeen = -1f;
        errorSeen = -1f;
        if (purgePhase != 0) purgeAt = Time.time;   // 切图前发出的锁定 / 出售请求：回应可能已经到了，没到就从现在起再等 15 秒
        resumeAt = Time.time + 3f;
        status = "回到钓点，稍后接着钓";
        log.LogInfo("自动钓鱼：已回到钓点 " + backMap + "（这次开游戏第 " + backs + " 次），接着钓");
    }

    void Guard(string where, Exception error)
    {
        if (error is ExitGUIException) throw error;
        string key = where + error.GetType().Name + error.Message;
        if (key != lastGuardError) { lastGuardError = key; log.LogWarning("自动钓鱼 " + where + " 出错（已拦截，不影响游戏）：" + error); }
    }

    void Update() { try { UpdateCore(); } catch (Exception error) { Guard("Update", error); Stop("出错已停止：" + error.Message); } }

    void Stop(string reason)
    {
        if (pointerDown && input != null) { try { input.OnPointerUp(null); } catch { } }
        pointerDown = false;
        ReleaseHold();
        if (active) log.LogInfo("自动钓鱼停止：" + reason + "（累计抛竿 " + casts + "，钓到 " + catches + "）");
        active = false;
        backPhase = 0;
        warn = reason;
    }

    bool FindUI()
    {
        if (ui != null && ui.isActiveAndEnabled) return true;
        if (Time.unscaledTime < nextFind) return false;
        nextFind = Time.unscaledTime + 1f;
        ui = FindObjectOfType<FishingGameFieldDefaultUI>();
        if (ui == null || !ui.isActiveAndEnabled) { ui = null; return false; }
        charger = CastingField.GetValue(ui) as FishingCastingCharger;
        picker = PickerField.GetValue(ui) as FishingHitzonePicker;
        skills = SkillField.GetValue(ui) as FishingSkillCaster;
        needle = NeedleField.GetValue(ui) as FishingNeedleMover;
        input = InputField.GetValue(ui) as HoldInputBinder;
        hookButton = HookField.GetValue(ui) as GameObject;
        fightButton = FightField.GetValue(ui) as GameObject;
        baitButton = BaitField == null ? null : BaitField.GetValue(ui) as FishingBaitInfoItem;
        if (charger == null || picker == null || skills == null || needle == null || input == null || hookButton == null || fightButton == null)
        {
            warn = "钓鱼界面结构和预期不符，自动钓鱼不可用";
            ui = null;
            return false;
        }
        return true;
    }

    // 在 0..1 上采样客户端的「蓄力值 → 抛竿档位」函数，取最高档位那一段的中间部分作为松手窗口
    void PrepareCast()
    {
        if (castReady) return;
        var grades = new int[201];
        var buffs = new int[201];
        bestGrade = int.MinValue;
        for (int i = 0; i <= 200; i++)
        {
            int buff;
            grades[i] = ὥὨὤὬὠὨὤὦὯὧὥ.ὨὩὩὣὬὡὫὢὤὧὨ(i / 200f, out buff);
            buffs[i] = buff;
            if (grades[i] > bestGrade) bestGrade = grades[i];
        }
        int lo = -1, hi = -1, bestLen = 0;
        for (int i = 0; i <= 200; i++)
        {
            if (grades[i] != bestGrade) continue;
            int j = i;
            while (j < 200 && grades[j + 1] == bestGrade) j++;
            if (j - i + 1 > bestLen) { bestLen = j - i + 1; lo = i; hi = j; }
            i = j;
        }
        float a = lo / 200f, b = hi / 200f, pad = (b - a) * 0.25f;
        releaseLow = a + pad;
        releaseHigh = Mathf.Max(releaseLow, b - pad);
        var bands = new List<string>();
        for (int i = 0; i <= 200; i++)
            if (i == 0 || grades[i] != grades[i - 1]) bands.Add((i / 200f).ToString("0.000") + "→档" + grades[i] + (buffs[i] != 0 ? "(buff " + buffs[i] + ")" : ""));
        log.LogInfo("自动钓鱼：抛竿档位 " + string.Join("，", bands.ToArray()) + "；在 " + releaseLow.ToString("0.000") + "~" + releaseHigh.ToString("0.000") + " 松手（档" + bestGrade + "）");
        castReady = true;
    }

    void UpdateCore()
    {
        if (active && GearAssistant.NetLost()) Stop(GearAssistant.NetWhy() + "：重新登录后进钓点再按 " + Hotkey);   // NetLost.cs
        if (active && backPhase != 0)
        {
            // 回码头途中钓鱼界面可能还没关，什么都不按；回钓点后界面重新出现才接着钓
            if (backPhase < 3 || !FindUI()) { GoBack(); return; }
            BackInScene();
        }
        if (!FindUI())
        {
            // 弹窗、切场景时钓鱼界面可能短暂不可见，连续 5 秒找不到才算离开
            if (missingSince < 0f) missingSince = Time.unscaledTime;
            if (active && Time.unscaledTime - missingSince > 5f)
            {
                float ago = Time.realtimeSinceStartup - lastNetTrouble;
                Stop("已离开钓鱼场景" + (ago < 60f ? "（" + Mathf.RoundToInt(ago) + " 秒前服务器拒绝过伤害请求或请求超时，多半是网络断线被游戏送回了码头）" : ""));
            }
            return;
        }
        missingSince = -1f;
        if (!Singleton<FishingManager>.ὪὡὩὨὪὠὬὬὮὪὣ) return;
        var fm = Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
        if (fm.ὡὣὮὭὤὪὭὯὭὦὥ > 0) lastMap = fm.ὡὣὮὭὤὪὭὯὭὦὥ;
        float now = Time.time;
        var state = fm.ὤὡὮὭὢὨὠὪὮὡὮ;
        if (state != lastState)
        {
            OnStateChange(lastState, state);
            lastState = state;
            stateSince = now;
            actAt = -1f;
        }
        if (!active)
        {
            if (purgePhase != 0) WaitPurge(now);   // 手动一键整理（或整理到一半关了自动钓鱼）照样等完回应
            return;
        }
        runSeconds += Time.unscaledDeltaTime;

        // 结果弹窗：等 1.2 秒（让玩家看一眼）后按返回关闭
        var popup = (UIBase)FindObjectOfType<AvatarFishingGetPopupUI>() ?? FindObjectOfType<AvatarFishingLevelUpPopupUI>();
        if (popup != null && popup.gameObject.activeInHierarchy)
        {
            if (popupSeen < 0f) popupSeen = now;
            status = "关闭结果弹窗";
            if (now - popupSeen > 1.2f) { popup.OnClickBackButton(); popupSeen = now + 0.8f; }
            return;
        }
        popupSeen = -1f;
        if (ErrorPopup(now)) return;
        if (fm.ὦὤὫὣὣὧὭὯὡὨὩ) { status = "等待游戏"; return; }

        switch (state)
        {
            case ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.None: Idle(now); break;
            case ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Casting: Casting(); break;
            case ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.WaitingForBite: status = "等鱼咬钩"; break;
            case ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.BiteDetected: Bite(now); break;
            case ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Fighting: Fight(now); break;
            case ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Auto: status = "游戏自带自动钓鱼进行中，本助手不动"; break;
            default: status = state.ToString(); break;
        }
    }

    void OnStateChange(ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ from, ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ to)
    {
        if (to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Casting) { casts++; sessionCasts++; castTries = 0; }
        if (to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Caught) { catches++; if (active) fishDirty = true; }
        if (from == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Fighting) ReleaseHold();
        bool wasFight = from == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Fighting || from == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Pause;
        bool isFight = to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Fighting || to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Pause;
        if (to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Fighting)
        {
            if (wasFight) BeginWave(Time.time);   // 出手后的停顿结束，新一波
            else { BeginFight(Time.time); lastPress = Time.time; pressGap = 0.15f; }
        }
        if (wasFight && !isFight)
        {
            if (to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Caught) caughtSerial = fightSerial; else escapedSerial = fightSerial;
            if (active) EndFight(Time.time, to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Caught);
        }
        if (to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.None && (from == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.Fighting || from == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.BiteDetected || from == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.WaitingForBite)) misses++;
        if (to == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.None && wasFight) settleUntil = Time.time + 5f;   // 搏斗中鱼跑了：游戏的伤害回应不认鱼，迟到的回应会把下一竿当成「鱼死了」去结算（跟踪不可用时的兜底）
        if (active && !(wasFight && isFight)) log.LogInfo("自动钓鱼：" + from + " → " + to);   // 每波的 Fighting ↔ Pause 不记
    }

    void Idle(float now)
    {
        if (pointerDown)
        {
            // 按下 0.65 秒后游戏才开始蓄力；超过 2 秒还没进入抛竿就松开重试
            if (now - pointerAt > 2f) { input.OnPointerUp(null); pointerDown = false; castTries++; }
            status = "按住抛竿";
            return;
        }
        // 蓄力条卡住：上一竿蓄力时状态被打断（例如上一条跑掉的鱼的服务器回应迟到，客户端把它当成钓到、走了结算），
        // 松手时状态已不是 Casting，游戏不会调 EndCast，蓄力条一直转；而开始抛竿要求蓄力条没在转，于是再也抛不出去。
        // 用游戏自己的 OnEndCasting 复位（停计时器、清蓄力、移除更新、停音效）。
        if (charger.ὮὯὪὥὢὭὡὣὨὤὮ)
        {
            ui.OnEndCasting();
            castTries = 0;
            unstuck++;
            log.LogInfo("自动钓鱼：抛竿蓄力条卡住（上一竿被打断），已用游戏的 OnEndCasting 复位，第 " + unstuck + " 次");
            status = "蓄力条卡住，已复位";
            actAt = now + 1f;
            return;
        }
        if (castTries >= 3) { Stop("连续 3 次按下抛竿都没反应（鱼箱满了、没朝向水面或被弹窗挡住）"); return; }
        // 上一条鱼的伤害请求还没全部回应就抛竿，迟到的回应会把这一竿当成「鱼死了」去结算（12-01 蓄力条卡死），被拒的还会弹窗打断抛竿
        if (tracking)
        {
            PruneNet();
            if (netQueue.Count > 0) { status = "等上一条鱼的 " + netQueue.Count + " 个伤害请求回应完再抛竿"; return; }
        }
        else if (now < settleUntil) { status = "鱼跑了，等上一条的服务器回应落地再抛竿"; return; }
        if (now < resumeAt) { status = "回到钓点，稍后接着钓"; return; }
        if (fishDirty) CountNewFish(true);
        if (sessionCasts > 0 && !LoopCasting) { Stop("已钓完一竿（设置为不连续抛竿）"); return; }
        if (purgePhase != 0) { WaitPurge(now); return; }
        if (purgeRequested) { purgeRequested = false; StartPurge(now, "手动一键整理"); return; }
        bool full = InvenFullMethod != null && (bool)InvenFullMethod.Invoke(ui, null);
        if (AutoSell && full)
        {
            // 刚整理完还是满的：剩下的全是要保留的鱼，再卖也腾不出位置
            if (full && purgedWhileFull) { Stop(UnlockBelowKeep ? "鱼箱满了，剩下的都是要保留的鱼（" + KeepRule() + "），请扩容或手动处理"
                : "鱼箱满了，剩下的鱼都上了锁或是要保留的鱼（" + KeepRule() + "；「解锁再卖」已关闭），请扩容或手动处理"); return; }
            purgedWhileFull = true;
            StartPurge(now, "鱼箱满了");
            return;
        }
        purgedWhileFull = false;
        if (full) { Stop("鱼箱已满（自动出售已关闭），先去卖鱼或扩容"); return; }
        if (!charger.ὦὮὢὪὫὯὬὩὩὡὨ) { status = "请先站到船边、面朝水面"; return; }
        if (Bait(now, Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ)) return;
        if (actAt < 0f) actAt = now + UnityEngine.Random.Range(0.6f, 1.2f);
        status = "准备抛竿";
        if (now < actAt) return;
        PrepareCast();
        input.OnPointerDown(null);
        pointerDown = true;
        pointerAt = now;
        actAt = -1f;
    }

    void Casting()
    {
        if (!pointerDown) { status = "抛竿中"; return; }
        if (!charger.ὮὯὪὥὢὭὡὣὨὤὮ) { status = "蓄力中"; return; }
        float value = charger.GetNormalizeValue();
        status = "蓄力 " + value.ToString("0.00") + "（目标 " + releaseLow.ToString("0.00") + "~" + releaseHigh.ToString("0.00") + "）";
        if (value < releaseLow || value > releaseHigh) return;
        input.OnPointerUp(null);
        pointerDown = false;
        castTries = 0;
    }

    void Bite(float now)
    {
        if (actAt < 0f) actAt = now + UnityEngine.Random.Range(0.12f, 0.3f);
        status = "咬钩了，提竿";
        if (now < actAt) return;
        actAt = float.MaxValue; // 每次咬钩只点一下，状态变了才会重置
        ui.OnClickUI(hookButton);
    }

    // ---------- 搏斗 ----------
    // 规则（FishingManager.TryHit、FishingSkillCaster.HandleSkillInteraction，2026-12-01 反编译核对）：
    //   每按一下，先看指针压没压着鱼技能道具（顺序：牙齿、回复、陷阱、贝壳盾），压着就只处理那个道具、不出手：
    //     牙齿 / 回复 = 按掉（留着的话技能结束时按剩余个数扣时限 / 给鱼回血）；陷阱 = 扣时限；贝壳盾 = 判 BLOCK，白按。
    //   没压道具：弱点区伤害 = 力量 × 暴击倍率，普通区 = 力量（格挡石只挡普通区，不挡弱点）；两区都没压 = MISS 扣时限。
    //   出手后这一波结束，停顿 DelayTimeWhenStartWave（默认 0.5 秒）换新一波，指针回到最左边重新扫。
    //   普通区每秒缩 NormalHitzoneDecreaseSpeed（默认 100），缩没了判 FAIL 扣时限、直接换一波（格挡石在场时不缩）。
    // 所以每一波都是「现在打普通」还是「等指针走到能打的弱点」二选一：往后模拟指针，算出最早多久能稳稳压到
    // 没被道具挡住的弱点（或走完按住型技能），多出的伤害 > 本条鱼平均每秒伤害 × 多等的秒数才等，否则就地打普通。
    // 弱点被完全挡住、等不到（普通区先缩没 / 时限不够）或不划算，都直接打普通区。
    const float LegacyWait = 1f;   // 读不到指针 / 数值时退回旧规则：一波里等弱点最多这么久
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly FieldInfo RulerField = typeof(FishingManager).GetField("ὯὢὮὪὠὯὩὩὦὡὭ", Hidden);
    static readonly FieldInfo PickerNormalField = typeof(FishingHitzonePicker).GetField("_rectNormal", Hidden);
    static readonly FieldInfo PickerWeakField = typeof(FishingHitzonePicker).GetField("_rectWeak", Hidden);
    static readonly FieldInfo PickerCameraField = typeof(FishingHitzonePicker).GetField("ὫὨὭὮὩὧὧὦὧὡὨ", Hidden);
    static readonly FieldInfo NeedlePhaseField = typeof(FishingNeedleMover).GetField("ὦὠὧὭὤὫὯὩὠὢὧ", Hidden);
    static readonly FieldInfo NeedleDirField = typeof(FishingNeedleMover).GetField("ὫὤὢὯὯὫὪὭὫὭὤ", Hidden);
    static readonly FieldInfo NeedleHalfField = typeof(FishingNeedleMover).GetField("ὨὡὮὤὧὣὦὤὯὪὠ", Hidden);
    static readonly FieldInfo NeedleRunField = typeof(FishingNeedleMover).GetField("ὠὩὧὥὪὨὭὠὯὯὤ", Hidden);
    static readonly FieldInfo NeedleCurveField = typeof(FishingNeedleMover).GetField("_animCurve", Hidden);
    static readonly FieldInfo TeethPoolField = typeof(FishingSkillCaster).GetField("ὫὥὭὯὥὥὤὦὯὠὧ", Hidden);
    static readonly FieldInfo RecoveryPoolField = typeof(FishingSkillCaster).GetField("ὮὥὡὢὨὪὨὬὪὤὣ", Hidden);
    static readonly FieldInfo TrapPoolField = typeof(FishingSkillCaster).GetField("ὯὦὢὯὯὦὨὧὢὤὨ", Hidden);
    static readonly FieldInfo ShieldPoolField = typeof(FishingSkillCaster).GetField("ὬὩὦὢὭὬὮὧὢὦὩ", Hidden);
    static readonly FieldInfo HoldItemField = typeof(FishingSkillCaster).GetField("_holdItem", Hidden);
    static readonly FieldInfo WallItemField = typeof(FishingSkillCaster).GetField("_wallItem", Hidden);
    static readonly FieldInfo WallArmedField = typeof(FishingSkillWallItem).GetField("ὡὨὣὨὩὪὯὤὧὮὧ", Hidden);
    static readonly FieldInfo WallInsideField = typeof(FishingSkillWallItem).GetField("ὣὡὡὪὬὣὬὯὭὮὥ", Hidden);
    static readonly FieldInfo WallHalfField = typeof(FishingSkillWallItem).GetField("ὪὠὡὫὨὨὪὩὦὭὧ", Hidden);
    static readonly FieldInfo HoldKeepField = typeof(FishingSkillHoldItem).GetField("_rectKeep", Hidden);

    float pressGap = 0.15f;
    readonly HashSet<int> clickedItems = new HashSet<int>();   // 已按掉、正在播消失动画的牙齿 / 回复
    float nextPrune;
    // 本条鱼的出手记录：累计伤害、累计用时（每波从开始到出手，加出手后的停顿），用来估「平均每秒伤害」
    float fightDmg, fightTime, fightStart, waveStart, lastNormalWidth = -1f;
    bool waveHit, waitedThisWave;
    int fightWeak, fightNormal, fightWait, fightFail, fails;

    static string FieldsMissing()
    {
        var names = new List<string>();
        if (RulerField == null) names.Add("FishingManager 搏斗数值");
        if (PickerNormalField == null || PickerWeakField == null || PickerCameraField == null) names.Add("命中区");
        if (NeedlePhaseField == null || NeedleDirField == null || NeedleHalfField == null || NeedleRunField == null) names.Add("指针运动");
        if (TeethPoolField == null || RecoveryPoolField == null || TrapPoolField == null || ShieldPoolField == null) names.Add("鱼技能道具池");
        if (WallItemField == null || WallArmedField == null || WallInsideField == null || WallHalfField == null) names.Add("反弹墙");
        if (HoldItemField == null || HoldKeepField == null) names.Add("按住区");
        return string.Join("、", names.ToArray());
    }

    void Press(float now, string what, float gap)
    {
        ui.OnClickUI(fightButton);
        lastPress = now;
        pressGap = gap;
        status = what;
    }

    static FishingSettings Settings()
    {
        return Singleton<FishingManager>.ὪὡὩὨὪὠὬὬὮὪὣ ? Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ.ὫὥὠὧὤὤὠὠὤὬὧ : null;
    }

    static float WaveDelay()
    {
        var settings = Settings();
        return settings == null ? 0.5f : settings.DelayTimeWhenStartWave;
    }

    // 力量（普通区伤害）、暴击倍率、鱼剩余血量、剩余时限（秒）
    static bool ReadFight(out float strength, out float crit, out float hp, out float limit)
    {
        strength = crit = hp = limit = 0f;
        if (RulerField == null || !Singleton<FishingManager>.ὪὡὩὨὪὠὬὬὮὪὣ) return false;
        var ruler = RulerField.GetValue(Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ) as ὥὦὭὧὡὬὦὣὣὨὨ;
        if (ruler == null || ruler.ὨὬὣὢὥὪὪὮὡὮὮ == null || ruler.ὡὯὢὪὡὢὮὡὥὣὣ == null) return false;
        var character = ruler.ὨὬὣὢὥὪὪὮὡὮὮ;
        var fish = ruler.ὡὯὢὪὡὢὮὡὥὣὣ;
        if (character.ὢὪὡὧὤὧὫὡὢὣὪ == null || character.ὭὫὠὤὪὪὢὡὫὭὪ == null || character.ὨὣὫὧὮὡὫὬὠὧὣ == null || fish.ὭὩὩὫὠὮὨὡὢὢὡ == null) return false;
        strength = character.ὢὪὡὧὤὧὫὡὢὣὪ.ὦὭὤὡὨὦὡὥὤὤὢ;
        crit = character.ὭὫὠὤὪὪὢὡὫὭὪ.ὦὭὤὡὨὦὡὥὤὤὢ;
        limit = character.ὨὣὫὧὮὡὫὬὠὧὣ.ὦὭὤὡὨὦὡὥὤὤὢ;
        hp = fish.ὭὩὩὫὠὮὨὡὢὢὡ.ὦὭὤὡὨὦὡὥὤὤὢ;
        return strength > 0f;
    }

    // 与 ὥὦὭὧὡὬὦὣὣὨὨ 的伤害计算一致：普通 (int)力量，弱点 (int)(力量 × 暴击倍率)；超过鱼剩余血量的部分不算
    static void Damages(float strength, float crit, float hp, out int normal, out int weak)
    {
        normal = (int)Mathf.Min((int)strength, Mathf.Max(0f, hp));
        weak = (int)Mathf.Min((int)(strength * crit), Mathf.Max(0f, hp));
    }

    void RecordHit(float now, bool weak)
    {
        float strength, crit, hp, limit;
        if (ReadFight(out strength, out crit, out hp, out limit))
        {
            int dn, dw;
            Damages(strength, crit, hp, out dn, out dw);
            fightDmg += weak ? dw : dn;
        }
        fightTime += now - waveStart + WaveDelay();
        waveHit = true;
        if (weak) { crits++; fightWeak++; } else { hits++; fightNormal++; }
    }

    // 时限（界面上的「体力」）由 START_WAVE 计时器按真实时间每满 1 秒扣 1（出手后的停顿里也照扣），到 0 鱼就跑，所以剩余真实时间至少 limit − 1 秒。
    // 伤害请求要排队、走一个往返才到服务器；到的时候服务器的时限已过，就回「已耗尽体力」（error:150302）并弹窗挡住后续操作。
    // 所以预计到达时已过时限、而且这一下（连同路上的伤害）打不死时不出手；能打死就赌一把（反正不打鱼也要跑）。
    // 跟踪不可用时往返按 0.3 秒、不算排队，时限是整数时就是旧规则「最后 1 秒打不死不出手」。
    bool TooLate(bool weak, out string why)
    {
        why = null;
        float strength, crit, hp, limit;
        if (!ReadFight(out strength, out crit, out hp, out limit)) return false;
        int count = 0;
        int pending = tracking ? PendingDamage(out count) : 0;
        float arrive = ArrivalDelay(tracking ? netQueue.Count : 0);
        if (limit - 1f > arrive + 0.25f) return false;
        int damage = weak ? (int)(strength * crit) : (int)strength;
        if (damage >= hp - pending) return false;
        why = "时限快到、这一下到服务器时已过时限又打不死，不出手（免得服务器报「已耗尽体力」）";
        if (!lateLogged)
        {
            lateLogged = true;
            log.LogInfo("自动钓鱼：时限只剩 " + limit.ToString("0.0") + "，这一下预计 " + arrive.ToString("0.00") + " 秒后才到服务器；鱼还剩 " + hp + " 血"
                + (count > 0 ? "（路上还有 " + count + " 下共 " + pending + "）" : "") + "，" + (weak ? "弱点 " : "普通 ") + damage + " 打不死，不出手");
        }
        return true;
    }
    bool lateLogged;

    // 返回 true 表示这一帧在处理报错弹窗
    bool ErrorPopup(float now)
    {
        var popup = FindObjectOfType<MessagePopupUI>();
        if (popup == null || !popup.gameObject.activeInHierarchy) { errorSeen = -1f; return false; }
        // TMP_Text 在 Unity.TextMeshPro 里，插件没引用它，用反射读 text 属性
        object textField = MessageTextField == null ? null : MessageTextField.GetValue(popup);
        var textProp = textField == null ? null : textField.GetType().GetProperty("text");
        string text = textProp == null ? "" : (textProp.GetValue(textField, null) as string ?? "");
        if (text.IndexOf("error:", StringComparison.Ordinal) < 0) { errorSeen = -1f; return false; }   // 只管网络报错弹窗（固定带「, error:代码」）
        if (text.IndexOf("error:150302", StringComparison.Ordinal) < 0)
        {
            Stop("游戏弹出提示「" + (text == "" ? "（读不到内容）" : text) + "」，已停手（不认识的弹窗不替你点）");
            return true;
        }
        if (errorSeen < 0f)
        {
            errorSeen = now;
            errorCloses.RemoveAll(t => now - t > 600f);
            errorCloses.Add(now);
            // 「服务器报「…error:150302」」这个开头别改：终端「问题反馈」页的诊断包按它计数（tools/app/Feedback.cs FeedbackLogSuspects）
            string cause = tracking ? (lastReject != "" ? lastReject : "原因见上面「伤害请求被服务器拒绝」几行") : "出手晚于服务器时限，或鱼在服务器上已被打空";
            log.LogInfo("自动钓鱼：服务器报「" + text + "」（" + cause + "），关掉弹窗继续；10 分钟内第 " + errorCloses.Count + " 次");
            lastReject = "";
            if (errorCloses.Count > 5)
            {
                Stop("10 分钟内服务器报了 " + errorCloses.Count + " 次「已耗尽体力」（" + RejectSummary() + "），先停手（弹窗没关，多半是网络不稳）");
                return true;
            }
        }
        status = "关闭「已耗尽体力」报错弹窗";
        if (now - errorSeen > 1f)
        {
            var ok = MessageOkField == null ? null : MessageOkField.GetValue(popup) as UnityEngine.UI.Button;
            if (ok != null) popup.OnClickUI(ok.gameObject); else popup.OnClickBackButton();
            errorSeen = now + 0.5f;
        }
        return true;
    }

    void Attack(float now, bool weak, string what)
    {
        RecordHit(now, weak);
        Press(now, what, 0.15f);
    }

    void BeginFight(float now)
    {
        fightSerial++;
        fightReplySum = fightReplyMax = 0f;
        fightReplyCount = fightHeld = 0;
        replyHolding = false;
        fightDmg = fightTime = 0f;
        fightWeak = fightNormal = fightWait = fightFail = 0;
        fightStart = now;
        lateLogged = false;
        clickedItems.Clear();
        BeginWave(now);
    }

    void BeginWave(float now)
    {
        waveStart = now;
        waveHit = waitedThisWave = false;
        lastNormalWidth = -1f;
        pressGap = 0f;
    }

    void EndFight(float now, bool caught)
    {
        if (fightStart <= 0f) return;
        log.LogInfo("自动钓鱼：本条" + (caught ? "钓到" : "跑了") + "，搏斗 " + (now - fightStart).ToString("0.0") + " 秒，弱点 " + fightWeak + "、普通 " + fightNormal
            + "、为等弱点放过普通区 " + fightWait + " 波、普通区缩没（FAIL）" + fightFail + " 波"
            + (fightReplyCount > 0 ? "；伤害回应平均 " + (fightReplySum / fightReplyCount).ToString("0.00") + " 秒、最长 " + fightReplyMax.ToString("0.00") + " 秒" : "")
            + (fightHeld > 0 ? "，路上的伤害已够打死、等回应 " + fightHeld + " 次" : ""));
        fightStart = 0f;
    }

    // 普通区一下子变宽 = 换了新一波（被打中后的换波走 Pause 状态，在 OnStateChange 里处理）；上一波没出过手 = 普通区缩没了
    void TrackWave(float now)
    {
        var rect = PickerNormalField == null ? null : PickerNormalField.GetValue(picker) as RectTransform;
        float width = rect == null ? -1f : rect.rect.width;
        if (lastNormalWidth >= 0f && width > lastNormalWidth + 1f)
        {
            if (!waveHit) { fails++; fightFail++; fightTime += now - waveStart; }
            BeginWave(now);
        }
        lastNormalWidth = width;
    }

    List<T> Items<T>(FieldInfo poolField) where T : Component
    {
        var pool = poolField == null ? null : poolField.GetValue(skills) as global::ὭὪὭὣὮὥὥὥὩὯὥ<T>;
        if (pool != null && pool.ὧὠὨὩὢὪὬὪὦὪὬ != null) return pool.ὧὠὨὩὢὪὬὪὦὪὬ;
        return new List<T>(FindObjectsOfType<T>());
    }

    bool FirstOverlap<T>(List<T> items, out MonoBehaviour hit) where T : MonoBehaviour, ὩὧὬὥὤὧὣὮὥὥὠ
    {
        hit = null;
        foreach (var item in items)
            if (item != null && item.gameObject.activeInHierarchy && item.ὣὨὨὬὤὬὥὣὤὨὬ != null && picker.Overlaps(item.ὣὨὨὬὤὬὥὣὤὨὬ)) { hit = item; return true; }
        return false;
    }

    // 指针此刻压着、会先吃掉这一下按键的道具：0 无，1 牙齿，2 回复，3 陷阱，4 贝壳盾（顺序与游戏一致）
    int Interceptor(out MonoBehaviour item)
    {
        item = null;
        if (skills.IsActiveTeeth() && FirstOverlap(Items<FishingSkillTeethItem>(TeethPoolField), out item)) return 1;
        if (skills.IsActiveRecovery() && FirstOverlap(Items<FishingSkillRecoveryItem>(RecoveryPoolField), out item)) return 2;
        if (skills.IsActiveTrap() && FirstOverlap(Items<FishingSkillTrapItem>(TrapPoolField), out item)) return 3;
        if (skills.IsActiveShellShield() && FirstOverlap(Items<FishingSkillShellShieldItem>(ShieldPoolField), out item)) return 4;
        return 0;
    }

    // 回到对象池的道具会被下一次技能复用，不再算「已按掉」
    void PruneClicked(float now)
    {
        if (clickedItems.Count == 0 || now < nextPrune) return;
        nextPrune = now + 0.25f;
        var alive = new HashSet<int>();
        foreach (var item in Items<FishingSkillTeethItem>(TeethPoolField)) if (item != null && item.gameObject.activeInHierarchy) alive.Add(item.GetInstanceID());
        foreach (var item in Items<FishingSkillRecoveryItem>(RecoveryPoolField)) if (item != null && item.gameObject.activeInHierarchy) alive.Add(item.GetInstanceID());
        clickedItems.IntersectWith(alive);
    }

    void Fight(float now)
    {
        var pos = needle.GetNeedlePosition();
        bool moving = (pos - lastNeedle).sqrMagnitude > 0.0001f;
        if (Mathf.Abs(pos.x - lastNeedle.x) > 0.0001f) needleDir = Mathf.Sign(pos.x - lastNeedle.x);
        lastNeedle = pos;
        TrackWave(now);
        PruneClicked(now);

        // 定身之类需要连点解除的技能：条件没满足前，每一下按键都只算解除进度
        if (!skills.IsSatisfied())
        {
            status = "连点解除鱼技能";
            if (now >= nextMash) { ui.OnClickUI(fightButton); nextMash = now + UnityEngine.Random.Range(0.08f, 0.12f); }
            return;
        }
        if (!holdDown && WaitReplies()) return;   // 路上的伤害已够打死：再打就是多打（按住型已按下的让它走完，中途松开算失手）
        if (skills.IsActiveHold() && Hold()) return;
        if (now - lastPress < pressGap || !moving) { status = "搏斗中"; return; }

        MonoBehaviour item;
        int kind = Interceptor(out item);
        if (kind == 1 || kind == 2)
        {
            int id = item.GetInstanceID();
            if (clickedItems.Contains(id)) { status = "等按掉的道具消失"; return; }
            clickedItems.Add(id);
            Press(now, kind == 1 ? "按掉牙齿（免得技能结束扣时限）" : "按掉回复（免得鱼回血）", 0.05f);
            return;
        }
        if (kind == 3) { status = "指针压着陷阱，不按"; return; }
        if (kind == 4) { status = "指针压着贝壳盾，不按"; return; }
        if (skills.IsActiveHold() && skills.IsOverlapHold()) { status = "按住区内不出手"; return; }

        bool normal, weak;
        picker.TryPickHitzone(out normal, out weak);
        string late;
        if ((weak || normal) && TooLate(weak, out late)) { status = late; return; }
        if (weak) { Attack(now, true, "打弱点"); return; }   // 格挡石不挡弱点
        if (!normal) { status = "等指针进命中区"; return; }
        if (skills.IsActiveBlock())
        {
            var block = skills.GetRectBlock();
            if (block != null && block.gameObject.activeInHierarchy && picker.Overlaps(block)) { status = "格挡石挡着这段普通区，等弱点或没挡的普通区"; return; }
        }
        string why;
        if (WorthWaiting(now, out why))
        {
            if (!waitedThisWave) { waitedThisWave = true; fightWait++; }
            status = why;
            return;
        }
        Attack(now, false, why);
    }

    // ---------- 指针预测 ----------
    Camera cam;
    Rect simNeedle, simWeak, simKeep, simHoldStart, simHoldEnd;
    bool simWeakOk, simKeepOk, simHoldOpen, simWallArmed, simWallInside;
    float simPhase, simDir, simRate, simHalf, simKScreen, simKWorld, simNeedleWorld, simWallX, simWallHalf;
    AnimationCurve simCurve;
    readonly List<Rect> simBlockers = new List<Rect>();

    // 与 FishingNeedleMover.OnUpdate 同一公式：相位每秒走 速度 / (2 × 半宽)，按 0→1→0 三角波过动画曲线
    float NeedleX(float phase)
    {
        float tri = 1f - Mathf.Abs(Mathf.Repeat(phase, 2f) - 1f);
        float value = simCurve != null ? simCurve.Evaluate(tri) : tri;
        return (value * 2f - 1f) * simHalf;
    }

    Rect ScreenRect(RectTransform rect)
    {
        return FishingHitzonePicker.GetScreenRect(rect, cam);
    }

    void AddBlockers<T>(List<T> items) where T : MonoBehaviour, ὩὧὬὥὤὧὣὮὥὥὠ
    {
        foreach (var item in items)
            if (item != null && item.gameObject.activeInHierarchy && item.ὣὨὨὬὤὬὥὣὤὨὬ != null) simBlockers.Add(ScreenRect(item.ὣὨὨὬὤὬὥὣὤὨὬ));
    }

    bool PrepareSim()
    {
        if (NeedlePhaseField == null || NeedleDirField == null || NeedleHalfField == null || NeedleRunField == null || PickerWeakField == null || PickerCameraField == null) return false;
        cam = PickerCameraField.GetValue(picker) as Camera;
        var rect = needle.ὨὮὭὤὤὯὫὧὤὠὬ;
        if (rect == null || rect.parent == null || !(bool)NeedleRunField.GetValue(needle)) return false;
        simPhase = (float)NeedlePhaseField.GetValue(needle);
        simDir = (float)NeedleDirField.GetValue(needle);
        simHalf = (float)NeedleHalfField.GetValue(needle);
        simCurve = NeedleCurveField == null ? null : NeedleCurveField.GetValue(needle) as AnimationCurve;
        float speed = needle.ὧὥὤὫὢὢὮὧὠὬὯ;
        if (simHalf <= 0f || speed <= 0f) return false;
        simRate = speed / (2f * simHalf);
        simNeedle = ScreenRect(rect);
        Vector3 unit = rect.parent.TransformVector(Vector3.right);   // 指针本地坐标 +1 对应的世界位移
        simKWorld = unit.x;
        simNeedleWorld = rect.position.x;
        simKScreen = RectTransformUtility.WorldToScreenPoint(cam, rect.position + unit).x - RectTransformUtility.WorldToScreenPoint(cam, rect.position).x;
        var weak = PickerWeakField.GetValue(picker) as RectTransform;
        simWeakOk = weak != null && weak.gameObject.activeInHierarchy;
        if (simWeakOk) simWeak = ScreenRect(weak);

        simBlockers.Clear();
        if (skills.IsActiveTeeth()) AddBlockers(Items<FishingSkillTeethItem>(TeethPoolField));
        if (skills.IsActiveRecovery()) AddBlockers(Items<FishingSkillRecoveryItem>(RecoveryPoolField));
        if (skills.IsActiveTrap()) AddBlockers(Items<FishingSkillTrapItem>(TrapPoolField));
        if (skills.IsActiveShellShield()) AddBlockers(Items<FishingSkillShellShieldItem>(ShieldPoolField));

        // 按住型技能：压着按住区时游戏不判出手（做完了也一样）；还没做完的话，走完一趟也算一次弱点
        simKeepOk = simHoldOpen = false;
        var hold = HoldItemField == null ? null : HoldItemField.GetValue(skills) as FishingSkillHoldItem;
        if (skills.IsActiveHold() && hold != null)
        {
            var keep = HoldKeepField == null ? null : HoldKeepField.GetValue(hold) as RectTransform;
            if (keep != null) { simKeep = ScreenRect(keep); simKeepOk = true; }
            var start = HoldStartField == null ? null : HoldStartField.GetValue(hold) as RectTransform;
            var end = HoldEndField == null ? null : HoldEndField.GetValue(hold) as RectTransform;
            bool done = HoldDoneField != null && (bool)HoldDoneField.GetValue(hold);
            if (!done && start != null && end != null) { simHoldStart = ScreenRect(start); simHoldEnd = ScreenRect(end); simHoldOpen = true; }
        }

        // 反弹墙：指针第一次碰到墙时掉头
        simWallArmed = false;
        var wall = WallItemField == null ? null : WallItemField.GetValue(skills) as FishingSkillWallItem;
        if (wall != null && wall.gameObject.activeInHierarchy && WallArmedField != null && WallInsideField != null && WallHalfField != null && (bool)WallArmedField.GetValue(wall))
        {
            simWallArmed = true;
            simWallInside = (bool)WallInsideField.GetValue(wall);
            simWallHalf = (float)WallHalfField.GetValue(wall);
            simWallX = wall.transform.position.x;
        }
        return true;
    }

    bool Blocked(Rect needleRect)
    {
        foreach (var rect in simBlockers)
            if (needleRect.Overlaps(rect, true)) return true;
        return false;
    }

    // 往后模拟指针，返回最早多少秒后能稳稳压到没被挡的弱点（连续 window 秒以上），或走完按住型技能；做不到返回 -1
    float PredictWeak(float horizon, float window)
    {
        const float step = 1f / 120f;
        float phase = simPhase, dir = simDir;
        float x0 = NeedleX(phase), prevX = x0;
        bool armed = simWallArmed, inside = simWallInside;
        bool holdArmed = false;
        float holdDir = 0f;
        Rect holdTarget = simHoldEnd;
        float run = 0f, runStart = 0f;
        for (float t = step; t <= horizon; t += step)
        {
            phase += simRate * dir * step;
            float x = NeedleX(phase);
            float dx = x - x0;
            if (armed)
            {
                bool touching = Mathf.Abs(simNeedleWorld + dx * simKWorld - simWallX) <= simWallHalf;
                if (touching && !inside) { dir = -dir; armed = false; }
                inside = touching;
            }
            Rect n = simNeedle;
            n.x += dx * simKScreen;
            float move = Mathf.Sign((x - prevX) * simKScreen);
            prevX = x;

            if (simHoldOpen)
            {
                if (!holdArmed)
                {
                    if (n.Overlaps(simHoldStart, true) && move == Mathf.Sign(simHoldEnd.center.x - simHoldStart.center.x)) { holdArmed = true; holdDir = move; holdTarget = simHoldEnd; }
                    else if (n.Overlaps(simHoldEnd, true) && move == Mathf.Sign(simHoldStart.center.x - simHoldEnd.center.x)) { holdArmed = true; holdDir = move; holdTarget = simHoldStart; }
                }
                else if (move != holdDir) holdArmed = false;
                else if (n.Overlaps(holdTarget, true)) return t;
            }

            bool weak = simWeakOk && n.Overlaps(simWeak, true) && !Blocked(n) && !(simKeepOk && n.Overlaps(simKeep, true));
            if (weak)
            {
                if (run <= 0f) runStart = t;
                run += step;
                if (run >= window) return runStart;
            }
            else run = 0f;
        }
        return -1f;
    }

    // 本条鱼的「平均每秒伤害」：开局按「每波都等到弱点」估一个先验（单程扫描的 55% + 换波停顿），出手越多越以实测为准
    float DamageRate(float strength, float crit, float delay)
    {
        float sweep = 2f * simHalf / Mathf.Max(1f, needle.ὧὥὤὫὢὢὮὧὠὬὯ);
        float guess = 0.55f * sweep + delay;
        float weight = 2f * guess;
        float prior = (int)(strength * crit) / guess;
        return (prior * weight + fightDmg) / (weight + fightTime);
    }

    // 指针正压在可打的普通区上：返回 true = 放过这次、等弱点；why 是给界面看的理由
    bool WorthWaiting(float now, out string why)
    {
        float strength, crit, hp, limit;
        if (!ReadFight(out strength, out crit, out hp, out limit))
        {
            bool legacy = now - waveStart < LegacyWait;
            why = legacy ? "等弱点（读不到伤害数值，按旧规则）" : "打普通区（读不到伤害数值，按旧规则）";
            return legacy;
        }
        int dn, dw;
        Damages(strength, crit, hp, out dn, out dw);
        if (dw <= dn) { why = "打普通 " + dn + "：" + (hp <= dn ? "一下就能收尾" : "弱点不多给伤害"); return false; }
        if (!PrepareSim())
        {
            bool legacy = now - waveStart < LegacyWait;
            why = legacy ? "等弱点（指针预测不可用，按旧规则）" : "打普通 " + dn + "（指针预测不可用，按旧规则）";
            return legacy;
        }
        float horizon = Mathf.Min(6f, limit - 0.3f);
        var settings = Settings();
        var normalRect = PickerNormalField == null ? null : PickerNormalField.GetValue(picker) as RectTransform;
        if (settings != null && !skills.IsActiveBlock() && normalRect != null && settings.NormalHitzoneDecreaseSpeed > 0f)
            horizon = Mathf.Min(horizon, normalRect.rect.width / settings.NormalHitzoneDecreaseSpeed - 0.08f);   // 普通区缩没前
        float window = Mathf.Clamp(Time.smoothDeltaTime * 1.5f, 0.012f, 0.05f);
        float wait = horizon > 0f ? PredictWeak(horizon, window) : -1f;
        if (wait < 0f) { why = "打普通 " + dn + "：弱点被挡住或等不到（普通区先缩没 / 时限不够）"; return false; }
        float rate = DamageRate(strength, crit, WaveDelay());
        float gain = dw - dn, cost = rate * (wait + 0.03f);
        if (gain > cost) { why = "等弱点：" + wait.ToString("0.00") + " 秒后打 " + dw + "（普通 " + dn + "），划算"; return true; }
        why = "打普通 " + dn + "：弱点 " + dw + " 还要等 " + wait.ToString("0.00") + " 秒，不划算";
        return false;
    }

    // ---------- 按住型技能 ----------
    // 规则（FishingSkillHoldItem）：指针压在起点或终点时按下 → 一路按住且指针不能离开按住区 → 指针压到另一端时松开 = 弱点命中；
    // 在按住区中段按下、提前松开、按住时指针跑出按住区都算失手。按键走它自己的 OnPointerDown / OnPointerUp（与空格同一入口）。
    // 返回 true 表示这一帧由按住逻辑接管，不再走普通出手。
    float needleDir; // 指针横向移动方向（Fight 每帧更新）

    bool Hold()
    {
        if (holdItem == null || !holdItem.gameObject.activeInHierarchy)
        {
            holdItem = FindObjectOfType<FishingSkillHoldItem>();
            holdDown = false;
            holdTarget = null;
            if (holdItem == null) return false;
        }
        if (HoldDoneField != null && (bool)HoldDoneField.GetValue(holdItem)) { holdDown = false; return false; }
        var start = HoldStartField == null ? null : HoldStartField.GetValue(holdItem) as RectTransform;
        var end = HoldEndField == null ? null : HoldEndField.GetValue(holdItem) as RectTransform;
        if (start == null || end == null) { status = "按住型技能结构不符，跳过"; return false; }
        if (holdDown)
        {
            status = "按住中，等指针到另一端";
            if (holdTarget != null && picker.Overlaps(holdTarget)) { holdItem.OnPointerUp(null); holdDown = false; RecordHit(Time.time, true); status = "按住到另一端，松开"; }
            return true;
        }
        bool atStart = picker.Overlaps(start), atEnd = picker.Overlaps(end);
        if (atStart || atEnd)
        {
            var target = atStart ? end : start;
            // 只在指针朝另一端移动时按下，否则下一帧就滑出按住区判失手
            float toward = Mathf.Sign(target.position.x - (atStart ? start : end).position.x);
            if (needleDir != 0f && needleDir == toward)
            {
                holdTarget = target;
                holdItem.OnPointerDown(null);
                holdDown = true;
                status = "按住型技能：开始按住";
                return true;
            }
            status = "等指针掉头再按住";
            return true;
        }
        // 指针在按住区中段时绝不能按（游戏判「中途按下」）；在按住区外照常打
        if (holdItem.ὥὯὠὭὦὠὫὪὯὫὣ) { status = "等指针到按住区端点"; return true; }
        return false;
    }

    void ReleaseHold()
    {
        if (holdDown && holdItem != null) { try { holdItem.OnPointerUp(null); } catch { } }
        holdDown = false;
        holdItem = null;
        holdTarget = null;
    }

    // ---------- 饵团：效果没了就用一个，用完了用钓鱼币买 ----------
    // 只在 None 状态、抛竿前处理（游戏的饵团按钮也只在这时亮）；每个请求都等回应落地再抛竿，免得回应迟到打断蓄力。
    int baitBuff = -1;          // 饵团的 buff id：-1 还没读，0 读不到
    int baitPhase;              // 0 空闲、1 等商店购买记录、2 等购买回应、3 等使用回应
    float baitAt;
    bool baitInfoDone, baitBuyDone;
    int baitBefore, baitUnits, baitCost;
    FishingBuyItemTable baitRow;
    string baitOff = "";        // 非空：这次开启不再用饵团（原因）
    string buyOff = "";         // 非空：这次开启不再买饵团（原因）
    int baitUsed, baitBought, baitSpent;

    static int BaitCount() { return ὣὪὯὪὦὧὣὥὩὭὢ.ὥὯὯὧὪὤὥὥὯὪὬ(ὬὢὩὮὠὫὨὨὦὦὥ.FishingConsumable, BaitId); }

    // 返回 true 表示这一帧在处理饵团，先别抛竿
    bool Bait(float now, FishingManager fm)
    {
        if (!UseBait && baitPhase == 0) return false;
        if (baitPhase == 1)
        {
            if (baitInfoDone) { baitInfoDone = false; baitPhase = 0; Buy(now); return true; }
            if (now - baitAt > 10f) { baitPhase = 0; BuyOff("读商店购买记录 10 秒没回应"); return false; }
            status = "读商店购买记录（限购次数）";
            return true;
        }
        if (baitPhase == 2)
        {
            if (baitBuyDone)
            {
                baitBuyDone = false;
                baitPhase = 0;
                int got = baitUnits * baitRow.ItemCount;
                baitBought += got;
                baitSpent += baitCost;
                log.LogInfo("自动钓鱼：买到饵团 " + got + " 个，花 " + baitCost + " 钓鱼币，现有饵团 " + BaitCount() + " 个");
                status = "买到饵团 " + got + " 个";
                return true;
            }
            if (now - baitAt > 15f) { baitPhase = 0; BuyOff("购买请求 15 秒没回应，请到钓鱼商店核对有没有买到"); return false; }
            status = "等购买饵团回应";
            return true;
        }
        if (baitPhase == 3)
        {
            if (fm.HasBuff(baitBuff))
            {
                baitPhase = 0;
                baitUsed++;
                log.LogInfo("自动钓鱼：用了 1 个饵团（第 " + baitUsed + " 个），还剩 " + BaitCount() + " 个");
                status = "已用饵团，等撒饵动作做完";
                actAt = now + 2f;   // 游戏会播撒饵动作，放完再抛竿
                return true;
            }
            // 游戏的回调在同一处扣数量、加效果：数量少了效果却没出现，说明效果表对不上，别再用（免得一个接一个地浪费）
            if (BaitCount() < baitBefore && now - baitAt > 2f) { baitPhase = 0; BaitOff("用掉了饵团却没看到效果"); return false; }
            if (now - baitAt > 10f) { baitPhase = 0; BaitOff("使用饵团 10 秒没回应"); return false; }
            status = "等使用饵团回应";
            return true;
        }
        if (!UseBait || baitOff != "") return false;
        if (baitBuff < 0) baitBuff = ReadBaitBuff();
        if (baitBuff <= 0) { BaitOff("读不到饵团的效果表"); return false; }
        if (fm.HasBuff(baitBuff)) return false;
        if (baitButton != null && !baitButton.ὦὮὢὪὫὯὬὩὩὡὨ) return false;   // 和游戏的饵团按钮同一开关
        int count = BaitCount();
        if (count <= 0)
        {
            if (BuyBait <= 0 || buyOff != "") return false;
            StartBuy(now);
            return baitPhase != 0;
        }
        var item = ὣὪὯὪὦὧὣὥὩὭὢ.ὤὬὭὯὬὯὯὧὪὡὨ(ὬὢὩὮὠὫὨὨὦὦὥ.FishingConsumable, BaitId);
        if (item == null) return false;
        baitBefore = count;
        baitPhase = 3;
        baitAt = now;
        status = "使用饵团（剩 " + count + " 个）";
        fm.UseItem(item.InvenIndex, BaitId, (int)ὬὢὩὮὠὫὨὨὦὦὥ.FishingConsumable);
        return true;
    }

    void BaitOff(string why) { baitOff = why; log.LogWarning("自动钓鱼：这次不再用饵团：" + why); }
    void BuyOff(string why) { buyOff = why; log.LogInfo("自动钓鱼：这次不再买饵团：" + why); }

    int ReadBaitBuff()
    {
        var item = ὥὨὤὬὠὨὤὦὯὧὥ.ὯὡὤὪὢὭὧὭὤὪὪ(BaitId);
        if (item == null || item.BuffId == null || item.BuffId.Count == 0) return 0;
        int id = item.BuffId[0];
        var buff = ὥὨὤὬὠὨὤὦὯὧὥ.ὦὢὤὭὯὬὭὢὥὢὮ(id);
        if (buff == null) return 0;
        log.LogInfo("自动钓鱼：饵团效果 " + id + "：类型 " + (ὠὡὥὠὨὩὥὩὫὭὩ.ὮὦὬὪὫὤὠὢὤὨὮ)buff.BuffType + "，数值 " + buff.BuffValue + "，持续 " + buff.BuffDuration + " 秒");
        return id;
    }

    // 钓鱼商店（购买页）里用钓鱼币标价的饵团，取单价最低的一行；钻石等其他货币标价的一律不看
    FishingBuyItemTable FindBaitRow()
    {
        var shop = ὥὨὤὬὠὨὤὦὯὧὥ.ὫὭὧὩὢὨὯὨὥὭὧ((int)ὥὨὤὬὠὨὤὦὯὧὥ.ὫὠὬὦὣὥὯὦὩὡὪ.Buy);
        if (shop == null) return null;
        var rows = ὥὨὤὬὠὨὤὦὯὧὥ.ὩὪὡὯὧὬὠὪὯὬὨ(shop.ShopItemId);
        if (rows == null) return null;
        FishingBuyItemTable best = null;
        var seen = new List<string>();
        foreach (var row in rows)
        {
            if (row == null || row.ItemType != (int)ὬὢὩὮὠὫὨὨὦὦὥ.FishingConsumable || row.ItemId != BaitId) continue;
            seen.Add("#" + row.GroupId + "-" + row.Id + "：" + row.ItemCount + " 个 / " + row.PriceCount + "（货币 " + (ὬὢὩὮὠὫὨὨὦὦὥ)row.PriceType + "，限购类型 " + row.PurchaseLimitType + " × " + row.PurchaseLimitCount + "）");
            if (row.PriceType != (int)ὬὢὩὮὠὫὨὨὦὦὥ.FishingCoin || row.PriceCount <= 0 || row.ItemCount <= 0) continue;
            if (best == null || (long)row.PriceCount * best.ItemCount < (long)best.PriceCount * row.ItemCount) best = row;
        }
        log.LogInfo("自动钓鱼：商店里的饵团 " + (seen.Count == 0 ? "（没有）" : string.Join("；", seen.ToArray())));
        return best;
    }

    void StartBuy(float now)
    {
        baitRow = FindBaitRow();
        if (baitRow == null) { BuyOff("钓鱼商店里找不到用钓鱼币买的饵团"); return; }
        if (baitRow.PurchaseLimitType == 0) { Buy(now); return; }
        // 有限购：和打开商店时一样先向服务器要一次购买记录，免得按旧记录多买被拒
        baitInfoDone = false;
        baitPhase = 1;
        baitAt = now;
        status = "读商店购买记录（限购次数）";
        ὣὪὯὪὦὧὣὥὩὭὢ.ὡὮὤὦὠὨὭὪὡὥὩ(delegate { baitInfoDone = true; });
    }

    // 与商店购买窗口同一算法：份数 ≤ 剩余限购、≤ 100、≤ 钓鱼币 / 单价，总价 = 单价 × 份数
    void Buy(float now)
    {
        var row = baitRow;
        int units = (BuyBait + row.ItemCount - 1) / row.ItemCount;
        int limitLeft = int.MaxValue;
        if (row.PurchaseLimitType != 0) limitLeft = row.PurchaseLimitCount - ὣὪὯὪὦὧὣὥὩὭὢ.ὯὫὠὬὪὫὤὣὫὩὡ(row.GroupId, row.Id);
        if (units > limitLeft) units = limitLeft;
        if (units > 100) units = 100;
        long coins = ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(ὬὢὩὮὠὫὨὨὦὦὥ.FishingCoin);
        if (coins / row.PriceCount < units) units = (int)(coins / row.PriceCount);
        if (units <= 0)
        {
            BuyOff(limitLeft <= 0 ? "饵团已到商店限购次数" : "钓鱼币不够买饵团（有 " + coins + "，一份 " + row.PriceCount + "）");
            return;
        }
        baitUnits = units;
        baitCost = row.PriceCount * units;
        baitBuyDone = false;
        baitPhase = 2;
        baitAt = now;
        status = "购买饵团 " + units * row.ItemCount + " 个";
        log.LogInfo("自动钓鱼：饵团用完了，买 " + units * row.ItemCount + " 个（" + units + " 份 × " + row.ItemCount + " 个，花 " + baitCost + " 钓鱼币，现有 " + coins + "）");
        ὣὪὯὪὦὧὣὥὩὭὢ.ὬὯὯὭὥὣὤὩὧὤὥ(row.GroupId, row.Id, units, (ὬὢὩὮὠὫὨὨὦὦὥ)row.PriceType, row.PriceId, baitCost, delegate { baitBuyDone = true; });
    }

    string BaitLine()
    {
        string s = "饵团：剩 " + BaitCount() + " 个";
        if (baitBuff > 0 && Singleton<FishingManager>.ὪὡὩὨὪὠὬὬὮὪὣ)
        {
            var hub = Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ.ὯὩὯὡὨὥὩὮὢὮὤ;
            string key = "ADD_BUFF_" + baitBuff;
            if (hub != null && hub.IsRunning(key)) s += "，效果还剩 " + Mathf.CeilToInt(hub.GetRemaining(key)) + " 秒";
        }
        s += " · 已用 " + baitUsed;
        if (baitBought > 0) s += " · 已买 " + baitBought + "（-" + baitSpent + " 钓鱼币）";
        if (baitOff != "") s += " · 停用：" + baitOff;
        else if (BuyBait <= 0) s += " · 用完不买";
        else if (buyOff != "") s += " · 不再买：" + buyOff;
        return s;
    }

    // ---------- 整理鱼箱：锁珍稀、卖其余 ----------
    bool purgedWhileFull;
    bool purgeRequested;       // 自动钓鱼开着时按了「一键整理鱼箱」，排到下一竿前
    bool lockDone, sellDone;
    List<ὣὦὭὠὥὯὨὧὬὦὯ> sellRewards;

    // 单条鱼：1 = 符合保留条件，0 = 不要（解锁、出售），-1 = 查不到鱼表，两边都不碰。
    // 符合条件时 extreme 给出 MAX（1）/ MIN（-1）/ 不看尺寸（0），供按鱼种去重
    static int KeepOf(FishingFishDBInfo fish, out int extreme)
    {
        extreme = 0;
        var table = ὥὨὤὬὠὨὤὦὯὧὥ.ὮὢὤὠὫὦὩὡὪὯὮ(fish.Id);
        if (table == null) return -1;
        if (table.Grade < KeepGrade) return 0;
        if (!KeepExtremeOnly) return 1;
        // 与鱼箱里 MAX / MIN 图标同一判定（ὣὪὯὪὦὧὣὥὩὭὢ 构造鱼箱列表时）
        if ((double)fish.Size >= table.MaxSize) { extreme = 1; return 1; }
        if ((double)fish.Size <= table.MinSize) { extreme = -1; return 1; }
        return 0;
    }

    // 整箱决定：KeepExtremeOnly 时同一鱼种的 MAX、MIN 各只留一条（尺寸更极端的优先，一样大时优先已上锁的，免得来回锁），
    // 多出来的重复按 0 处理。返回 InvenIndex → 1 / 0 / -1
    static Dictionary<long, int> KeepPlan(List<FishingFishDBInfo> fishes)
    {
        var plan = new Dictionary<long, int>();
        var best = new Dictionary<long, FishingFishDBInfo>();   // 键：鱼种 Id × 2 + (MAX ? 1 : 0)
        if (fishes == null) return plan;
        foreach (var fish in fishes)
        {
            if (fish == null) continue;
            int extreme;
            int keep = KeepOf(fish, out extreme);
            plan[fish.InvenIndex] = keep;
            if (keep != 1 || extreme == 0) continue;
            long slot = (long)fish.Id * 2 + (extreme > 0 ? 1 : 0);
            FishingFishDBInfo held;
            if (!best.TryGetValue(slot, out held)) { best[slot] = fish; continue; }
            int more = extreme > 0 ? fish.Size - held.Size : held.Size - fish.Size;   // > 0：这条更极端
            bool better = more > 0 || (more == 0 && fish.IsLock && !held.IsLock);
            if (better) { plan[held.InvenIndex] = 0; best[slot] = fish; }
            else plan[fish.InvenIndex] = 0;
        }
        return plan;
    }

    public static string KeepRuleText() { return KeepRule(); }

    static string KeepRule()
    {
        return "留品阶 ≥" + KeepGrade + (KeepExtremeOnly ? " 且带 MAX / MIN 尺寸，每种各一条" : "");
    }

    void StartPurge(float now, string reason)
    {
        purgeLocked = purgeUnlocked = purgeSold = purgeCoins = 0;
        lockDone = sellDone = false;
        var fishes = ὣὪὯὪὦὧὣὥὩὭὢ.ὭὬὠὥὣὥὭὬὢὫὯ();
        // 同一个锁定请求里：要保留的上锁（true），不该留却上了锁的解锁（false）；查不到鱼表的（KeepOf = -1）两边都不碰
        var changes = new List<ValueTuple<long, bool>>();
        int unlock = 0;
        var plan = KeepPlan(fishes);
        if (fishes != null)
            foreach (var fish in fishes)
            {
                if (fish == null) continue;
                int keep = plan[fish.InvenIndex];
                if (keep == 1 && !fish.IsLock) changes.Add(new ValueTuple<long, bool>(fish.InvenIndex, true));
                else if (keep == 0 && fish.IsLock && UnlockBelowKeep) { changes.Add(new ValueTuple<long, bool>(fish.InvenIndex, false)); unlock++; }
            }
        purgeLocked = changes.Count - unlock;
        purgeUnlocked = unlock;
        log.LogInfo("自动钓鱼：整理鱼箱（" + reason + "），鱼箱 " + (fishes == null ? 0 : fishes.Count) + " 条，锁定 " + purgeLocked + " 条要保留的鱼（" + KeepRule() + "）、解锁 " + unlock + " 条不该留的鱼");
        purgeAt = now;
        if (changes.Count == 0) { Sell(now); return; }
        purgePhase = 1;
        status = "锁定 " + purgeLocked + " 条、解锁 " + unlock + " 条";
        ὣὪὯὪὦὧὣὥὩὭὢ.ὥὬὡὧὣὬὡὯὧὥὡ(changes, delegate { lockDone = true; });
    }

    void Sell(float now)
    {
        var shop = ὥὨὤὬὠὨὤὦὯὧὥ.ὫὭὧὩὢὨὯὨὥὭὧ((int)ὥὨὤὬὠὨὤὦὯὧὥ.ὫὠὬὦὣὥὯὦὩὡὪ.Sell);
        if (shop == null) { purgePhase = 0; Stop("找不到出售商店表，没卖鱼"); return; }
        var sellTable = ὥὨὤὬὠὨὤὦὯὧὥ.ὥὦὠὤὥὯὯὥὪὭὢ(shop.ShopItemId);
        var items = new List<ὣὦὭὠὥὯὨὧὬὦὯ>();
        var fishes = ὣὪὯὪὦὧὣὥὩὭὢ.ὭὬὠὥὣὥὭὬὢὫὯ();
        var plan = KeepPlan(fishes);
        if (fishes != null && sellTable != null)
            foreach (var fish in fishes)
            {
                // 双保险：已锁定的、要保留的、查不到表的都不卖（重新按当前鱼箱算，锁定回应后保留的那条已上锁，去重结果不变）
                if (fish == null || fish.IsLock || plan[fish.InvenIndex] != 0) continue;
                int fishId = fish.Id;
                var row = sellTable.Find(x => x.ItemType == 56 && x.ItemId == fishId);
                if (row == null) continue;
                items.Add(new ὣὦὭὠὥὯὨὧὬὦὯ(row.ItemId, row.ItemType, 1, fish.InvenIndex));
            }
        purgeSold = items.Count;
        purgeAt = now;
        if (items.Count == 0) { FinishPurge(); return; }
        purgePhase = 2;
        status = "出售 " + items.Count + " 条不保留的鱼";
        sellRewards = null;
        ὣὪὯὪὦὧὣὥὩὭὢ.ὮὧὩὫὥὢὠὯὯὬὤ(shop.ShopItemId, items, delegate(List<ὣὦὭὠὥὯὨὧὬὦὯ> rewards) { sellRewards = rewards; sellDone = true; });
    }

    void WaitPurge(float now)
    {
        status = purgePhase == 1 ? "等锁定回应" : "等出售回应";
        if (purgePhase == 1 && lockDone) { lockDone = false; totalLocked += purgeLocked; totalUnlocked += purgeUnlocked; Sell(now); return; }
        if (purgePhase == 2 && sellDone)
        {
            sellDone = false;
            if (sellRewards != null) foreach (var reward in sellRewards) purgeCoins += reward.ὫὭὢὯὮὥὢὧὭὧὡ;
            totalSold += purgeSold;
            totalCoins += purgeCoins;
            FinishPurge();
            return;
        }
        if (now - purgeAt > 15f)
        {
            int phase = purgePhase;
            purgePhase = 0;
            lockDone = sellDone = false;
            Stop(phase == 1 ? "锁定 / 解锁请求 15 秒没回应，已停手（没有卖鱼）" : "出售请求 15 秒没回应，已停手，请到商店核对");
        }
    }

    void FinishPurge()
    {
        purgePhase = 0;
        log.LogInfo("自动钓鱼：整理完成，锁定 " + purgeLocked + " 条，解锁 " + purgeUnlocked + " 条，卖出 " + purgeSold + " 条，得钓鱼币 " + purgeCoins);
        status = "整理完成：锁 " + purgeLocked + "、解锁 " + purgeUnlocked + "、卖 " + purgeSold + "（+" + purgeCoins + " 钓鱼币）";
        if (!active) warn = status;
        CountNewFish(false);   // 卖掉的鱼从基准里去掉，免得鱼箱位置被新鱼复用时漏算
    }

    // ---------- 收益统计（只算自动钓鱼开着的时间） ----------
    float runSeconds;
    int runFish, runRare, runValue;
    readonly HashSet<long> knownFish = new HashSet<long>();
    bool fishDirty, fishKnown;

    static List<FishingSellItemTable> SellTable()
    {
        var shop = ὥὨὤὬὠὨὤὦὯὧὥ.ὫὭὧὩὢὨὯὨὥὭὧ((int)ὥὨὤὬὠὨὤὦὯὧὥ.ὫὠὬὦὣὥὯὦὩὡὪ.Sell);
        return shop == null ? null : ὥὨὤὬὠὨὤὦὯὧὥ.ὥὦὠὤὥὯὯὥὪὭὢ(shop.ShopItemId);
    }

    // 与商店界面显示的售价同一算法（基础价 × 尺寸系数）
    static int SellPrice(FishingFishDBInfo fish, List<FishingSellItemTable> table)
    {
        if (table == null) return 0;
        int fishId = fish.Id;
        var row = table.Find(x => x.ItemType == 56 && x.ItemId == fishId);
        return row == null ? 0 : ὥὨὤὬὠὨὤὦὯὧὥ.ὩὦὠὥὬὠὠὬὤὫὠ(row.PriceCount, fish.Id, fish.Size);
    }

    // 对比鱼箱：新出现的鱼计入收益（count = false 只更新基准）。珍稀鱼留着不卖，也按售价折算
    void CountNewFish(bool count)
    {
        var fishes = ὣὪὯὪὦὧὣὥὩὭὢ.ὭὬὠὥὣὥὭὬὢὫὯ();
        if (fishes == null) return;
        if (!fishKnown) count = false;
        List<FishingSellItemTable> table = null;
        var present = new HashSet<long>();
        foreach (var fish in fishes)
        {
            if (fish == null) continue;
            present.Add(fish.InvenIndex);
            if (!count || knownFish.Contains(fish.InvenIndex)) continue;
            runFish++;
            var row = ὥὨὤὬὠὨὤὦὯὧὥ.ὮὢὤὠὫὦὩὡὪὯὮ(fish.Id);
            if (row != null && row.Grade >= 2) runRare++;
            if (table == null) table = SellTable();
            runValue += SellPrice(fish, table);
        }
        knownFish.Clear();
        knownFish.UnionWith(present);
        fishKnown = true;
        fishDirty = false;
    }

    string RateLine()
    {
        if (runSeconds < 60f) return "收益统计中（开满 1 分钟后显示每小时估计）";
        float hours = runSeconds / 3600f;
        return "每小时约 " + Mathf.RoundToInt(runFish / hours) + " 条（珍稀 " + Mathf.RoundToInt(runRare / hours) + "）· 折合 "
            + Mathf.RoundToInt(runValue / hours).ToString("N0") + " 钓鱼币 · 已开 " + Mathf.FloorToInt(runSeconds / 60f) + " 分钟、钓到 " + runFish + " 条";
    }

    // ---------- 界面 ----------
    // 顶部浮条：F10 面板正开在「钓鱼」页时不画（那里有同样的内容），热键照常响应
    GUIStyle boxStyle;

#if !RELEASE
    // ---------- 开发版录演示用（trade-run.json action = "fish"）：自己去钓点、开自动钓鱼、钓够时间把手上这条钓完再停 ----------
    // 去法和玩家一样：码头（FishingManager.EnterLobby，渔笼窗口「前往」用的同一个）→ 等渔笼结果这类窗口关掉 → 码头地图「移动」确认后的
    // EnterPackFishing(钓点)。只去已经开放的钓点，不花东西开新的。录完人留在钓点
    public string DemoText = "";
    public bool DemoRunning, DemoStop;

    // 已开放的钓点里挑推荐等级不超过自己、又最高的；都超过就挑推荐等级最低的
    static int DemoMap()
    {
        int level = ὣὪὯὪὦὧὣὥὩὭὢ.ὯὮὣὢὯὤὦὮὭὥὢ.Level, best = 0, bestLevel = -1, low = 0, lowLevel = int.MaxValue;
        foreach (int id in ὥὨὤὬὠὨὤὦὯὧὥ.ὥὯὧὩὣὢὡὢὡὠὤ())
        {
            if (id <= 0 || !ὣὪὯὪὦὧὣὥὩὭὢ.ὫὫὣὬὣὣὦὪὬὢὦ(id)) continue;
            if (ὥὨὤὬὠὨὤὦὯὧὥ.ὤὧὨὩὢὧὯὤὣὮὨ(id) != ὥὨὤὬὠὨὤὦὯὧὥ.ὦὧὦὪὮὮὤὧὣὯὠ.Fishing) continue;
            var row = ὥὨὤὬὠὨὤὦὯὧὥ.ὨὮὪὤὩὭὧὭὯὨὤ(id);
            if (row == null) continue;
            int need = row.RecommendFishingLevel;
            if (need <= level && need > bestLevel) { best = id; bestLevel = need; }
            if (need < lowLevel) { low = id; lowLevel = need; }
        }
        return best > 0 ? best : low;
    }

    public System.Collections.IEnumerator DemoRun(float seconds)
    {
        if (DemoRunning) yield break;
        DemoRunning = true;
        DemoStop = false;
        DemoText = "准备去钓鱼";
        bool own = false;
        try
        {
            float start;
            if (!FindUI())
            {
                int map = DemoMap();
                if (map <= 0) { DemoText = "没开始：没有已开放的钓点"; yield break; }
                // 游戏自己的入口也是直接取实例（没有就现建）；这次启动还没进过码头时「已加载」是假的（12-23 实机）
                var fm = Singleton<FishingManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
                if (fm == null) { DemoText = "没开始：游戏的钓鱼管理器叫不起来"; yield break; }
                log.LogInfo("录演示：去码头，再进钓点 " + map);
                DemoText = "去码头";
                fm.EnterLobby();
                AvatarFishingHarborUI harbor = null;
                float shown = -1f;
                start = Time.unscaledTime;
                while (Time.unscaledTime - start < 90f && !DemoStop)
                {
                    harbor = FindObjectOfType<AvatarFishingHarborUI>();
                    bool here = harbor != null && harbor.gameObject.activeInHierarchy && (MoveRoutineField == null || MoveRoutineField.GetValue(fm) == null);
                    var trap = FindObjectOfType<AvatarFishTrapResultPopupUI>();
                    if (!here) shown = -1f;
                    else if (trap != null && trap.gameObject.activeInHierarchy)
                    {
                        // 渔笼结果：让它露个脸再按返回关掉，关完重新计时
                        yield return new WaitForSecondsRealtime(2f);
                        if (trap != null && trap.gameObject.activeInHierarchy) trap.OnClickBackButton();
                        yield return new WaitForSecondsRealtime(1f);
                        shown = -1f;
                    }
                    else if (shown < 0f) shown = Time.unscaledTime;
                    else if (Time.unscaledTime - shown > 5f) break;
                    yield return null;
                }
                if (DemoStop) { DemoText = "已停止（人在码头）"; yield break; }
                if (shown < 0f) { DemoText = "没录成：90 秒没到码头（看游戏画面）"; yield break; }
                DemoText = "进钓点 " + map;
                fm.EnterPackFishing(map);
                start = Time.unscaledTime;
                while (Time.unscaledTime - start < 90f && !FindUI() && !DemoStop) yield return null;
                if (ui == null) { DemoText = DemoStop ? "已停止" : "没录成：90 秒没进到钓点（看游戏画面）"; yield break; }
                yield return new WaitForSecondsRealtime(4f);
            }
            if (!active && FindUI() && !charger.ὦὮὢὪὫὯὬὩὩὡὨ)
            {
                DemoText = "走到船边";
                yield return DemoToRail();
                if (ui == null || !charger.ὦὮὢὪὫὯὬὩὩὡὨ) { DemoText = "没录成：没走到能抛竿的位置"; yield break; }
            }
            int before = catches;
            if (!active) { Begin(); own = active; }
            if (!active) { DemoText = "没开始：" + warn; yield break; }
            start = Time.unscaledTime;
            while (active && !DemoStop && Time.unscaledTime - start < seconds)
            {
                DemoText = "自动钓鱼中，钓到 " + (catches - before) + " 条";
                yield return new WaitForSecondsRealtime(0.5f);
            }
            // 手上这一竿钓完、结果窗口关掉再停
            start = Time.unscaledTime;
            while (active && !DemoStop && Time.unscaledTime - start < 60f)
            {
                if (lastState == ὠὡὥὠὨὩὥὩὫὭὩ.ὤὢὯὦὠὬὮὯὩὣὣ.None && popupSeen < 0f && !pointerDown) break;
                yield return null;
            }
            string early = active ? "" : "（自动钓鱼自己停了：" + warn + "）";
            DemoText = "钓到 " + (catches - before) + " 条" + early;
        }
        finally
        {
            if (own && active) Stop("录演示结束");
            DemoRunning = false;
        }
    }

    // 进钓点时人站的地方不一定能抛竿（要在船边的触发区里、而且面朝船外）：先朝船外走，不行再换三个方向，每个方向最多 1.5 秒
    System.Collections.IEnumerator DemoToRail()
    {
        var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
        var player = field == null ? null : field.ὭὩὩὯὠὪὯὢὯὬὬ;
        var boat = FindObjectOfType<FishingObjectBoat>();
        if (player == null) yield break;
        var mover = player.ὦὨὩὦὦὣὣὠὦὥὫ;
        Vector3 away = boat == null ? Vector3.back : player.transform.position - boat.transform.position;
        away.y = 0f;
        away = away.magnitude < 0.2f ? Vector3.back : away.normalized;
        foreach (float turn in new[] { 0f, 180f, 90f, -90f })
        {
            Vector3 dir = Quaternion.Euler(0f, turn, 0f) * away;
            float begin = Time.unscaledTime;
            while (Time.unscaledTime - begin < 1.5f && ui != null && !DemoStop && !charger.ὦὮὢὪὫὯὬὩὩὡὨ)
            {
                mover.SetRotateAndAnimation(dir, true);
                mover.MoveCharacterController(dir * 2f * Time.deltaTime);
                yield return null;
            }
            mover.StopMove();
            yield return new WaitForSecondsRealtime(0.4f);
            if (ui == null || charger.ὦὮὢὪὫὯὬὩὩὡὨ) yield break;
        }
    }
#endif

    void OnGUI() { try { OnGUICore(); } catch (Exception error) { Guard("OnGUI", error); } }
    void OnGUICore()
    {
        if (ui == null && !GoingBack) return;
        var e = Event.current;
        if (e.type == EventType.KeyDown && e.keyCode == Hotkey)
        {
            e.Use();
            if (active) Stop("手动关闭");
            else Begin();
        }
        if (GearAssistant.FishingTabShown) return;
        var style = GearAssistant.BarStyle();
        if (style == null)
        {
            if (boxStyle == null)
            {
                boxStyle = new GUIStyle(GUI.skin.box);
                boxStyle.alignment = TextAnchor.MiddleCenter;
                boxStyle.wordWrap = true;
            }
            style = boxStyle;
        }
        float scale = Mathf.Max(0.75f, Screen.height / 1080f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        var lines = ReportLines();
        if (!active && lines.Count > 1) lines = lines.GetRange(0, warn != "" ? 2 : 1);
        string text = string.Join("\n", lines.ToArray());
        float width = 620f;
        float height = Mathf.Max(28f, style.CalcHeight(new GUIContent(text), width));
        GUI.Box(new Rect((Screen.width / scale - width) / 2f, 8f, width, height), text, style);
    }
}
