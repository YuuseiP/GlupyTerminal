using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 制作装备（trade-daily-plan.md §2.2 D5 / D6，助手 0.1.17 起，全部未实机验证）。
// 一律走游戏「装备制作」界面自己的流程，不自造请求：
// - 打开：EquipmentMakingSelectUI.Open(true)（背包 / 角色装备页「装备制作」按钮调的同一个静态函数，CharEquipmentUI.cs:2326、
//   EquipmentForgeSelector.cs:678）：它自己挑锻造天赋（TalentSkillTable.ClassType = 9 EquipmentMaking）等级最高的角色，
//   ui.SetUI(角色) + SetRecipeList()；没有这样的角色就弹游戏提示 9339。界面是异步加载的（UI 管理器 ὨὣὫὦὨὦὣὫὯὥὩ<T> 回调里才有 ui）。
// - 选配方：EquipmentMakingSelectUI.OnEquipmentMakingUI(配方项)（玩家点配方时调的），它打开 EquipmentMakingUI 并 SetChar / SetUI。
// - 数量：与界面 +/- 按钮相同，EquipCraftMaterial.ὢὡὣὤὠὤὪὢὯὭὤ(数量) 再调界面私有 ὢὭὩὣὡὥὥὫὭὬὠ(数量)（刷新材料、按钮、天赋神药数）。
// - 制作：EquipmentMakingUI.OnClickUI(_craftButton.objButtonRoot) = 玩家点「制作」：游戏先过 ὠὬὥὤὥὡὫὣὦὯὠ（背包满 / 天赋不够 / 材料不够
//   就弹自己的提示并返回），再调 ὮὤὥὭὫὮὨὢὥὨὡ.ὨὩὮὤὥὠὡὥὠὠὩ 发 EquipMakingRequest。每次数量不超过每批上限，所以一次点击只有一个请求。
// - 完成：ὮὤὥὭὫὮὨὢὥὨὡ.ὥὩὫὦὪὨὫὥὢὩὧ.ὣὨὣὯὫὬὫὢὭὮὭ（批量制作中）在最后一批回应成功后由 ὫὡὤὫὬὧὩὣὣὤὧ 清掉；服务器拒绝时游戏弹错误窗、
//   这个标志不清（游戏自己的行为），所以靠 Harmony 旁观提示函数拿到错误原文，再加 40 秒超时。弹窗 / 超时后再等最多 60 秒让游戏自己结算，
//   按产出补记件数；仍不清就标「待核对」（craft-status.json pending，D5 / D6 都不再开始，F10「已核对，继续」清掉），提示要重启游戏。
// - 每周任务防重复：按「任务 id@本周起始」记本周已为它做过几件（craft-status.json weekly），做够差额、进度却没涨的不再自动做。
// - 只花材料：配方材料里出现钻石 / 付费货币类型（1/2/3）的不选；制作按钮上的天赋神药数（_craftButton.UseResourceCount = 天赋表 CatalystValue × 件数，免费资源、制作本来的花费）照游戏算的付，只记进日志，不改它；
//   制作过程中出现任何确认弹窗（MessagePopupUI）就停。
public sealed partial class GearAssistant
{
    const int CraftClassType = 9;                                                             // ὢὮὭὠὮὨὥὨὯὩὪ.EquipmentMaking
    const int MissionCraftGrade = (int)Define_MissionConditionType.McEquipMakeGrade;          // 20 制作某品阶装备 N 件
    const int MissionCraftEnter = (int)Define_MissionConditionType.McEquipMakingUiEnter;      // 44 进入制作界面
    const string CraftPlanBlockText = "按锻造清单制作正在进行";

    // ---------- 反射：EquipmentMakingUI 的私有成员（混淆名，客户端 2.41.12 / 2.41.13） ----------
    static FieldInfo craftButtonField, craftMaterialField, craftBusyField, craftRecipeField, craftTalentMaxField, craftSelectCharField;
    static MethodInfo craftSetCountMethod;
    // ---------- 反射：EquipCraftMaterial / EquipCraftResource 的原生自动炼金成员 ----------
    static FieldInfo craftResourcesField, craftAlchemyBtnField, craftAlchemyEnableField, craftAlchemyCatalystField;
    static FieldInfo craftAlchemyMatOkField, craftAlchemyCatOkField, craftAlchemyLvlOkField, craftAlchemyCharOkField;
    static bool craftAutoAlchemyReady;
    string craftHook = "";

    // ---------- 提示旁观：制作进行中游戏弹的提示 / 错误窗原文 ----------
    static bool craftWatch;
    static readonly List<string> craftNotices = new List<string>();
    static bool craftPaidPopup;    // 看到了带钻石 / 付费货币的确认窗
    const string ToastName = "ὡὫὡὦὠὭὢὡὫὠὨ", ErrorPopupName = "ὭὭὧὬὩὠὧὯὯὣὮ", MessagePopupName = "ὥὢὠὠὨὨὡὭὪὧὧ";

    // ---------- D6 按锻造清单制作 ----------
    // Targets 不为空 = 补图鉴（craft-plan.json mode = codex）：集齐这几件就停，Want 是上限（免得运气差把材料做光）
    sealed class CraftTarget { public int Book; public double Prob; public string Name = ""; }
    sealed class CraftItem { public int RecipeId; public string Name = "", Note = ""; public int Want, Made, Kept; public List<CraftTarget> Targets; }
    string craftPlanMode = "";
    bool CraftCodex { get { return craftPlanMode == "codex"; } }
    int craftKeepQuality = -1;           // -1 全部保留（不分解）；1 高级及以上；2 顶级及以上；3 仅保留传说
    int craftBatchSize = 0;              // 0 不限（按锻造天赋单次上限）；>0 每批最多做这么多个
    bool craftKeepUpgrade;               // true 保留下来的新搓装备自动强化满（MaxLevel，一般 +9）
    int craftKeepRefineTo = 0;           // 0 不精炼；16..24 强化满后继续精炼到该目标分
    int craftKeepRefineMaxClicks = 0;    // 0 不限；>0 单件装备精炼次数上限（达到后停止精炼该件继续下一件）
    Dictionary<int, int> craftDismantleLevels = new Dictionary<int, int>(); // 各品阶（1..4）非专武分解前的强化目标等级
    string craftDismantleTier = "";      // 分解档位名称（如「金币充足」/「缺金币、不缺天赋神药」/「缺金币且缺天赋神药」）
    bool craftConfirm;   // F10「开始制作」的二次确认
    string craftPlanPath, craftStatusPath, craftLogPath;
    string craftPlanCreatedAt = "", craftPlanError = "";
    DateTime craftPlanWrite = DateTime.MinValue;
    List<CraftItem> craftItems = new List<CraftItem>();
    Dictionary<int, int> craftSavedMade = new Dictionary<int, int>();   // 启动时从 craft-status.json 读回的已做数（同一份计划才用）
    Dictionary<int, int> craftSavedKept = new Dictionary<int, int>();   // 启动时从 craft-status.json 读回的达标保留数（同一份计划才用）
    string craftSavedPlan = "";
    JArray craftSavedItems = new JArray();                              // 同上，原样的 items（计划没读进来时照样写回，不覆盖成空）
    bool craftRunning, craftStopAsked, craftTickerOn;
    bool craftAnimSkipSaved, craftAnimSkipPrev;
    string craftMessage = "";
    int craftLevel;                       // 0 好 1 提醒 2 坏
    readonly List<string> craftRecent = new List<string>();
    float nextCraftStatus, nextCraftPlanRead, nextCraftBlock;
    string craftBlockCache = "";
    // 待核对：制作时游戏弹了窗 / 超时、再等 60 秒游戏的批量制作标志仍没清，做没做成说不准。存进 craft-status.json「pending」，
    // 设上后 D5 / D6 都不开始，玩家在 F10 核对游戏背包 / 任务后点「已核对，继续」清掉
    string craftPending = "";
    // D5 本周为某个周任务做过的记录：键「任务 id@本周起始」，值 = 第一次为它制作时的服务器进度 Start + 之后做了 Did 件；
    // 存进 craft-status.json「weekly」（{ 键: { start, did } }，两周以前的键按本机时间删掉）
    sealed class CraftWeekRec { public int Start, Did; }
    readonly Dictionary<string, CraftWeekRec> craftWeekMade = new Dictionary<string, CraftWeekRec>();
    // 在途：点「制作」前预记的这一批（来源、任务 id、配方、件数、时间），游戏结算后清掉；存进 craft-status.json「inflight」。
    // 插件启动或下一次 D5 / D6 开始时还在 = 上次点了没等到结算（重开游戏 / 一键日常中途停下），按待核对处理
    JObject craftInflight;

    // 一次制作 / 一轮的上下文：在一键日常里（Task 不为空）日志写 daily.log，否则写 craft.log
    sealed class CraftCtx
    {
        public DailyTask Task;
        public string Fail = "";
        public int Level = 2;             // 失败的严重程度：1 = 材料不够这类正常停下，2 = 出错
        public bool OpenedSelect;         // 制作选择界面是这次打开的（结束时关掉）
        public CharDBInfo Char;
        public string CloseNote = "";     // CraftCloseAll 没能关掉界面时的说明（写进结果）
        public int MissionId;             // D5 正在做的周任务 id（在途记录用）
        public Action<int> OnMade;        // CraftOnce 拿到做出的件数后、清在途之前马上调：记账并写盘
    }

    // Pending = 做没做成说不准（已设 craftPending）；Stuck = 游戏的批量制作标志一直不清（要重启游戏才能再做）；GlobalStop = 遇到停止/断线/弹窗等全局阻塞
    sealed class CraftResult { public bool Ok, Pending, Stuck, GlobalStop; public int Made; public string Why = ""; }

    const string CraftStuckText = "游戏的批量制作卡住了，要重启游戏才能再做";

    // 由 BuildDailyTasks（InitDaily 里、路径已设好）调一次
    void InitCraft()
    {
        try
        {
            string folder = Path.GetDirectoryName(dailyStatusPath);
            craftPlanPath = Path.Combine(folder, "craft-plan.json");
            craftStatusPath = Path.Combine(folder, "craft-status.json");
            craftLogPath = Path.Combine(folder, "craft.log");
        }
        catch (Exception error) { craftHook = "制作装备初始化失败：" + error.Message; log.LogWarning(craftHook); return; }
        try
        {
            const BindingFlags inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var ui = typeof(EquipmentMakingUI);
            Func<string, FieldInfo> field = name => { var f = ui.GetField(name, inst); if (f == null) throw new MissingFieldException("EquipmentMakingUI", name); return f; };
            craftButtonField = field("_craftButton");
            craftMaterialField = field("_craftMaterial");
            craftBusyField = field("ὮὡὭὧὠὪὡὠὬὭὨ");          // 界面忙（点了制作、还没收到完成）EquipmentMakingUI.cs:1062
            craftRecipeField = field("ὠὡὠὮὪὩὤὦὩὦὮ");          // 当前配方项 :1050
            craftTalentMaxField = field("ὯὭὯὫὣὬὣὡὡὮὥ");       // 天赋一次最多做几件 :1058（SetUI 里 = TalentSkillTable.ValueList[0]）
            craftSetCountMethod = ui.GetMethods(inst).Single(m => m.Name == "ὢὭὩὣὡὥὥὫὭὬὠ" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(int));
            craftSelectCharField = typeof(CraftSelectUI).GetField("ὨὨὩὯὣὧὩὪὥὧὫ", inst);   // 选择界面用的角色（protected）
        }
        catch (Exception error)
        {
            craftHook = "制作装备不可用（游戏更新后要重新核对 EquipmentMakingUI）：" + error.Message;
            log.LogWarning(craftHook);
        }
        try
        {
            const BindingFlags inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var matType = typeof(EquipmentMakingUI.EquipCraftMaterial);
            var resType = typeof(EquipmentMakingUI.EquipCraftResource);
            Func<Type, string, FieldInfo> reqField = (type, name) => { var f = type.GetField(name, inst); if (f == null) throw new MissingFieldException(type.Name, name); return f; };
            craftResourcesField = reqField(matType, "commonUICraftResources");
            craftAlchemyBtnField = reqField(resType, "_objAlchemyButton");
            craftAlchemyEnableField = reqField(resType, "_objAlchemyEnable");
            craftAlchemyCatalystField = reqField(resType, "_textCatalystCount");
            craftAlchemyMatOkField = reqField(resType, "_isEnoughMaterial");
            craftAlchemyCatOkField = reqField(resType, "_isEnoughCatalyst");
            craftAlchemyLvlOkField = reqField(resType, "_isEnoughTalentLevel");
            craftAlchemyCharOkField = reqField(resType, "_isEnoughCharState");
            craftAutoAlchemyReady = true;
        }
        catch (Exception error)
        {
            craftAutoAlchemyReady = false;
            log.LogWarning("制作装备：自动炼金成员反射失败，已降级关闭自动炼金（不影响普通制作）：" + error.Message);
        }
        // 旁观游戏弹提示的三个函数（只记原文，不改行为）：ὡὫὡὦὠὭὢὡὫὠὨ = 飘字提示、ὭὭὧὬὩὠὧὯὯὣὮ = 错误窗、ὥὢὠὠὨὨὡὭὪὧὧ = 确认窗（含带货币的重载）
        try
        {
            var harmony = new Harmony("local.browndust.craft");
            var prefix = new HarmonyMethod(typeof(GearAssistant).GetMethod("OnCraftNotice", Any));
            int patched = 0;
            foreach (var method in typeof(ὫὨὨὣὠὥὢὠὪὮὣ).GetMethods(Any))
            {
                if (method.IsGenericMethodDefinition) continue;
                if (method.Name != ToastName && method.Name != ErrorPopupName && method.Name != MessagePopupName) continue;
                harmony.Patch(method, prefix);
                patched++;
            }
            if (patched == 0) throw new MissingMethodException("UI 管理器", "提示函数");
        }
        catch (Exception error) { log.LogWarning("制作装备：游戏提示原文旁观不可用（失败时只写不出游戏的提示原文）：" + error.Message); }
        LoadCraftSaved();
        LoadCraftPlan(true);
        EnsureCraftTicker();
    }

    static void OnCraftNotice(MethodBase __originalMethod, object[] __args)
    {
        if (!craftWatch || __args == null) return;
        try
        {
            var texts = __args.OfType<string>().Where(s => !string.IsNullOrEmpty(s)).Select(CraftPlain).Where(s => s != "").ToArray();
            string kind = __originalMethod.Name == ToastName ? "提示" : __originalMethod.Name == ErrorPopupName ? "错误窗" : "确认窗";
            foreach (var arg in __args)
                if (arg is ὬὢὩὮὠὫὨὨὦὦὥ)
                {
                    var type = (ὬὢὩὮὠὫὨὨὦὦὥ)arg;
                    if (type == ὬὢὩὮὠὫὨὨὦὦὥ.Cash || type == ὬὢὩὮὠὫὨὨὦὦὥ.Jewelry || type == ὬὢὩὮὠὫὨὨὦὦὥ.FreeJewelry) craftPaidPopup = true;
                }
            lock (craftNotices)
            {
                craftNotices.Add(kind + "：" + (texts.Length == 0 ? "（没有文字）" : string.Join(" / ", texts)));
                while (craftNotices.Count > 50) craftNotices.RemoveAt(0);   // 上限 50 条
            }
        }
        catch { }
    }

    static string CraftPlain(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return Regex.Replace(text, "<[^>]*>", "").Replace("\r", " ").Replace("\n", " ").Trim();
    }

    static string CraftNoticeText()
    {
        lock (craftNotices) return craftNotices.Count == 0 ? "" : string.Join("；", craftNotices.ToArray());
    }

    static bool CraftErrorPopupSeen()
    {
        lock (craftNotices) return craftNotices.Any(n => n.StartsWith("错误窗") || n.StartsWith("确认窗"));
    }

    // ================= 读游戏状态（只读） =================

    static T CraftUi<T>(bool activeOnly) where T : UIBase
    {
        T ui = null;
        try { ui = ὫὨὨὣὠὥὢὠὪὮὣ.ὦὭὪὪὢὨὠὩὢὬὥ<T>(); } catch { }
        if (ui == null) return null;
        return !activeOnly || ui.ὬὪὭὠὫὡὩὭὨὤὢ ? ui : null;
    }

    // 开着的确认窗 / 提示窗。游戏把 MessagePopupUI 用 "DefaultPopupUI"、"OutMessagePopupUI" 这些名字登记（ὫὨὨὣὠὥὢὠὪὮὣ.cs:3336 起），
    // CraftUi<MessagePopupUI> 按类名找，永远找不到（12-22 查出，之前跑商、制作、魂之盘的「有确认窗就停」都没生效过），所以按类型找，取最后打开的。
    // 服务器错误窗（"ErrorMessagePopupUI"）不算
    static MessagePopupUI ConfirmPopup()
    {
        MessagePopupUI found = null;
        try
        {
            foreach (var ui in ὫὨὨὣὠὥὢὠὪὮὣ.ὪὢὧὤὬὢὢὡὢὬὠ<MessagePopupUI>())
                if (ui.ὬὪὭὠὫὡὩὭὨὤὢ && ui.ὩὮὥὣὫὤὩὩὬὩὥ != "ErrorMessagePopupUI") found = ui as MessagePopupUI;
        }
        catch { }
        return found;
    }

    static bool CraftBatchBusy()
    {
        try { var state = ὮὤὥὭὫὮὨὢὥὨὡ.ὥὩὫὦὪὨὫὥὢὩὧ; return state != null && state.ὣὨὣὯὫὬὫὢὭὮὭ; } catch { return false; }
    }

    static bool CraftUiBusy(EquipmentMakingUI ui)
    {
        try { return ui != null && craftBusyField != null && (bool)craftBusyField.GetValue(ui); } catch { return false; }
    }

    // 做完后游戏放的锻造结果动画界面（EquipmentMakingEffectUI，结束时重新显示制作界面并刷新，EquipmentMakingEffectUI.cs EndProcess）
    static bool CraftEffectOpen()
    {
        return CraftUi<EquipmentMakingEffectUI>(false) != null;
    }

    // 跳过锻造结果动画：停协程后调用 EndProcess()（内部走 CloseUI 恢复状态、上报任务并重新显示刷新制作界面）
    static bool CraftSkipEffect()
    {
        var effect = CraftUi<EquipmentMakingEffectUI>(false);
        if (effect == null) return false;
        try
        {
            effect.StopAllCoroutines();
            effect.EndProcess();
            return true;
        }
        catch { return false; }
    }

    // 临时打开游戏原生的「跳过野外天赋演出」（AppManager FieldCharacterFix）开关：
    // EquipmentMakingUI.OnCompleteEquipmentMaking 看到它为 true 时直接走无动画快捷分支（不切镜头、不放蕾拉对话、不隐藏制作界面）；制作结束时恢复原值
    void CraftAnimSkipOn()
    {
        try
        {
            var app = ὥὠὧὣὧὬὮὢὨὢὭ.ὦὠὣὤὠὤὣὠὨὫὨ;
            if (app == null) return;
            if (!craftAnimSkipSaved) { craftAnimSkipPrev = app.ὥὠὢὨὨὪὨὪὯὠὭ; craftAnimSkipSaved = true; }
            if (!app.ὥὠὢὨὨὪὨὪὯὠὭ) app.ὥὠὢὨὨὪὨὪὯὠὭ = true;
        }
        catch { }
    }

    void CraftAnimSkipRestore()
    {
        if (!craftAnimSkipSaved) return;
        craftAnimSkipSaved = false;
        try
        {
            var app = ὥὠὧὣὧὬὮὢὨὢὭ.ὦὠὣὤὠὤὣὠὨὫὨ;
            if (app != null && app.ὥὠὢὨὨὪὨὪὯὠὭ != craftAnimSkipPrev) app.ὥὠὢὨὨὪὨὪὯὠὭ = craftAnimSkipPrev;
        }
        catch { }
    }

    static int CraftUiRecipe(EquipmentMakingUI ui)
    {
        try { var item = craftRecipeField == null || ui == null ? null : craftRecipeField.GetValue(ui) as ὡὤὧὣὭὠὢὫὠὥὩ; return item == null ? 0 : item.ὩὭὠὭὠὠὫὯὮὢὭ; } catch { return 0; }
    }

    // 不在能走动的地图（大厅 / 野外）就不能制作：两个制作界面都要用地图上的主角（SetUI / SetChar 里直接取 GameFieldManager 的玩家）
    static string CraftFieldBlock()
    {
        try
        {
            var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (field == null || field.ὭὩὩὯὠὪὯὢὯὬὬ == null) return "不在大厅 / 野外地图上（制作界面要用地图上的主角）";
        }
        catch { return "不在大厅 / 野外地图上"; }
        if (ConfirmPopup() != null) return "游戏里有提示窗，先看一眼关掉";
        return "";
    }

    // 带锻造天赋的角色：与 EquipmentMakingSelectUI.Open 同一规则（天赋等级高的优先，同级天赋 Id 大的优先），全部自己判空（游戏的断言会弹错误窗）
    static CharDBInfo CraftChar(out TalentSkillTable skill)
    {
        skill = null;
        CharDBInfo best = null;
        int bestLevel = -1, bestTalent = -1;
        IReadOnlyDictionary<long, CharDBInfo> all = null;
        try { all = ὪὮὣὫὮὮὣὩὥὯὠ.ὫὭὨὥὭὭὮὤὬὯὪ(); } catch { }
        if (all == null) return null;
        foreach (var pair in all)
        {
            try
            {
                var c = pair.Value;
                if (c == null) continue;
                var table = ὠὤὫὠὪὢὭὢὯὫὬ.ὦὬὣὢὤὥὯὣὬὦὪ(c.Id);
                if (table == null || table.TalentId == 0) continue;
                var talent = ὭὦὯὡὫὭὩὨὡὧὨ.ὣὢὫὤὬὡὡὨὠὪὮ(table.TalentId);
                if (talent == null) continue;
                var s = ὭὦὯὡὫὭὩὨὡὧὨ.ὥὣὧὫὬὣὠὡὥὫὪ(talent.TalentSkillGroupId, c.TalentLevel);
                if (s == null || s.ClassType != CraftClassType) continue;
                if (c.TalentLevel > bestLevel || (c.TalentLevel == bestLevel && talent.Id > bestTalent))
                {
                    best = c; bestLevel = c.TalentLevel; bestTalent = talent.Id; skill = s;
                }
            }
            catch { }
        }
        return best;
    }

    static List<EquipmentMakingTable> CraftRecipes()
    {
        List<EquipmentMakingTable> list = null;
        try { ὡὯὧὢὬὭὣὤὯὮὦ.ὡὤὬὧὬὦὮὩὯὫὣ(out list); } catch { }
        return (list ?? new List<EquipmentMakingTable>()).Where(r => r != null).ToList();
    }

    static EquipmentMakingTable CraftRecipe(int id)
    {
        try { return ὡὯὧὢὬὭὣὤὯὮὦ.ὢὩὠὩὡὫὥὧὣὯὠ(id); } catch { return null; }
    }

    // 配方出的装备品阶：与 SetRecipeList 同一取法（盒子 → 奖励组第一件 → 装备表）
    static readonly Dictionary<int, int> craftGrades = new Dictionary<int, int>();
    static int CraftGrade(EquipmentMakingTable recipe)
    {
        int grade;
        if (craftGrades.TryGetValue(recipe.Id, out grade)) return grade;
        grade = 0;
        try
        {
            var box = ὬὢὧὯὤὮὬὬὭὯὬ.ὫὨὮὡὨὤὯὮὦὮὤ(recipe.ResultItemId);
            var group = box == null ? null : ὬὢὧὯὤὮὬὬὭὯὬ.ὯὪὪὢὤὦὨὮὩὩὥ(box.ὣὣὨὦὭὠὦὪὪὭὣ);
            if (group != null && group.ItemId.Count > 0)
            {
                var table = (EquipmentTable)AccountSnapshot.Call(GearData, "ὮὯὣὤὥὧὧὡὩὣὮ", group.ItemId[0]);
                if (table != null) grade = table.Grade;
            }
        }
        catch { }
        craftGrades[recipe.Id] = grade;
        return grade;
    }

    static string CraftName(EquipmentMakingTable recipe)
    {
        string name = SafeLabel(recipe.ItemNameLocalTextId);
        return name == "" ? "配方 " + recipe.Id : name;
    }

    static long CraftHave(int type, int id)
    {
        try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὥὯὯὧὪὤὥὥὯὪὬ((ὬὢὩὮὠὫὨὨὦὦὥ)type, id, ὬὧὮὧὪὡὫὩὪὨὢ.Inven); } catch { return 0; }
    }

    static string CraftItemName(int type, int id)
    {
        try { string name = AccountSnapshot.ItemName(type, id); if (!string.IsNullOrEmpty(name)) return SettleItemLabel(name); } catch { }
        return "道具 " + id;
    }

    // 材料里有钻石 / 付费货币（类型 1/2/3）的配方一律不碰
    static bool CraftPaid(EquipmentMakingTable recipe)
    {
        foreach (int type in recipe.MaterialItemType)
            if (type == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Cash || type == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Jewelry || type == (int)ὬὢὩὮὠὫὨὨὦὦὥ.FreeJewelry) return true;
        return false;
    }

    static int CraftMaterialTotal(EquipmentMakingTable recipe)
    {
        int sum = 0;
        foreach (int count in recipe.MaterialItemCount) sum += count;
        return sum;
    }

    // 材料够做几件；一件都不够时 lack = 「材料名 ×差几个」（按做 want 件算差额）
    static int CraftByMaterials(EquipmentMakingTable recipe, int want, out string lack)
    {
        lack = "";
        int max = int.MaxValue;
        var short_ = new List<string>();
        int n = Math.Min(recipe.MaterialItemId.Count, Math.Min(recipe.MaterialItemType.Count, recipe.MaterialItemCount.Count));
        for (int i = 0; i < n; i++)
        {
            int per = recipe.MaterialItemCount[i];
            if (per <= 0) continue;
            long have = CraftHave(recipe.MaterialItemType[i], recipe.MaterialItemId[i]);
            max = (int)Math.Min(max, have / per);
            long need = (long)per * Math.Max(1, want);
            if (have < need) short_.Add(CraftItemName(recipe.MaterialItemType[i], recipe.MaterialItemId[i]) + " ×" + (need - have));
        }
        if (max == int.MaxValue) max = 0;
        lack = string.Join("、", short_.ToArray());
        return max;
    }

    // 做一次这个配方花多少天赋神药：按配方要的等级查（EquipmentMakingUI.cs:1337），不是角色现在的等级
    static int CraftCatalyst(TalentSkillTable skill, EquipmentMakingTable recipe)
    {
        try { var row = skill == null ? null : ὭὦὯὡὫὭὩὨὡὧὨ.ὥὣὧὫὬὣὠὡὥὫὪ(skill.GroupId, recipe.TalentLevel); return row == null ? 0 : Math.Max(0, row.CatalystValue); } catch { return 0; }
    }

    static string CraftCharName(int id)
    {
        try { var table = ὠὤὫὠὪὢὭὢὯὫὬ.ὦὬὣὢὤὥὯὣὬὦὪ(id); return table == null ? "" : ὢὦὢὥὣὭὤὩὯὬὨ.ὤὢὮὨὠὧὦὣὡὠὬ(table.CharNameTextId) ?? ""; } catch { return ""; }
    }

    // 快照的 crafting.talent：锻造天赋等级、每级配方一次花多少天赋神药、每次最多几件
    internal static object CraftTalentInfo()
    {
        TalentSkillTable skill;
        var who = CraftChar(out skill);
        if (who == null || skill == null) return new { level = 0, name = "", catalyst = new int[0], batch = 0 };
        var cost = new List<int>();
        for (int level = 1; level <= 5; level++)
        {
            int value = 0;
            try { var row = ὭὦὯὡὫὭὩὨὡὧὨ.ὥὣὧὫὬὣὠὡὥὫὪ(skill.GroupId, level); if (row != null) value = row.CatalystValue; } catch { }
            cost.Add(value);
        }
        return new { level = who.TalentLevel, name = CraftCharName(who.Id), catalyst = cost.ToArray(), batch = CraftBatchLimit(skill) };
    }

    // ---------- 补图鉴：制作回应一到，游戏就把新装备登记进图鉴字典（ὬὪὤὧὪὩὣὪὨὬὮ.cs:2937 AddEquipment），所以每批做完直接查它 ----------
    static HashSet<int> craftBook = new HashSet<int>();
    static float craftBookAt = -100f;

    static HashSet<int> CraftBook(bool fresh)
    {
        float now = Time.realtimeSinceStartup;
        if (!fresh && now - craftBookAt < 1f) return craftBook;
        craftBookAt = now;
        try { HashSet<int> set; craftBook = AccountSnapshot.CollectionOwned().TryGetValue("Equipment", out set) ? set : new HashSet<int>(); }
        catch { craftBook = new HashSet<int>(); }
        return craftBook;
    }

    // 这个配方还缺哪几件；图鉴记录没读到时当作都缺（开始前会先拦下）
    static List<CraftTarget> CraftMissing(CraftItem item, bool fresh)
    {
        if (item.Targets == null) return new List<CraftTarget>();
        var book = CraftBook(fresh);
        return item.Targets.Where(t => !book.Contains(t.Book)).ToList();
    }

    static string CraftQualityName(int q)
    {
        if (q == 0) return "普通";
        if (q == 1) return "高级";
        if (q == 2) return "顶级";
        if (q == 3) return "传说";
        return "全部";
    }

    static EquipmentTable CraftEquipTable(int id)
    {
        try { return AccountSnapshot.Call(GearData, "ὮὯὣὤὥὧὧὡὩὣὮ", id) as EquipmentTable; }
        catch { return null; }
    }

    static bool CraftDone(CraftItem item)
    {
        if (item.Targets != null) return item.Made >= item.Want || CraftMissing(item, false).Count == 0;
        if (instance != null && instance.craftKeepQuality >= 0) return item.Kept >= item.Want;
        return item.Made >= item.Want;
    }

    // 一批做几件：出率高的一件一件做，出率低的一批多做几件（最多 5），少做白费的
    static int CraftCodexStep(List<CraftTarget> missing)
    {
        double any = Math.Min(1, missing.Sum(t => t.Prob));
        return any <= 0 ? 1 : Math.Max(1, Math.Min(5, (int)Math.Floor(0.25 / any)));
    }

    static int CraftFreeSlots()
    {
        try
        {
            var user = ὪὮὣὫὮὮὣὩὥὯὠ.ὪὨὪὩὮὨὧὮὩὦὧ;
            var gear = ὬὪὤὧὪὩὣὪὨὬὮ.ὯὩὧὩὢὬὬὣὫὬὤ;
            if (user == null || gear == null) return 0;
            return Math.Max(0, user.EquipSlot - gear.Length);
        }
        catch { return 0; }
    }

    static int CraftGearCount()
    {
        try { var gear = ὬὪὤὧὪὩὣὪὨὬὮ.ὯὩὧὩὢὬὬὣὫὬὤ; return gear == null ? 0 : gear.Length; } catch { return 0; }
    }

    // 每次点「制作」最多几件：每批上限（TalentSkillMakingDevideValue）和天赋一次上限（TalentSkillTable.ValueList[0]）取小
    static int CraftBatchLimit(TalentSkillTable skill)
    {
        int batch = 1, talent = int.MaxValue;
        try { batch = Math.Max(1, ὮὤὥὭὫὮὨὢὥὨὡ.ὢὢὠὧὡὩὨὯὨὭὪ()); } catch { }
        try { if (skill != null && skill.ValueList.Count > 0 && skill.ValueList[0] >= 1f) talent = (int)skill.ValueList[0]; } catch { }
        return Math.Max(1, Math.Min(batch, talent));
    }

    // 任务条件 20 的 ConditionSubType：与客户端上报任务时同一规则（ὣὬὭὧὯὨὤὫὮὤὤ.ὭὮὣὠὠὠὭὬὨὩὦ，ὣὬὭὧὯὨὤὫὮὤὤ.cs:2503-2511）——
    // SubType = 0：任何值都算；IsConditionSubTypeMoreCheck = 1：值 ≥ SubType 就算；= 0：要等于 SubType。这里的「值」按品阶（推测：条件 20 的计数在服务器，客户端看不到）
    static bool CraftGradeFits(MissionTable mission, int grade)
    {
        if (mission.ConditionSubType == 0) return true;
        if (mission.IsConditionSubTypeMoreCheck == 1) return grade >= mission.ConditionSubType;
        return grade == mission.ConditionSubType;
    }

    // 任务是否已解锁：与游戏任务列表 / 上报任务同一判定（ὫὤὬὮὡὣὯὮὮὩὮ.ὦὬὠὪὠὥὬὨὨὪὦ(UnlockPackId, UnlockQuestId)，ὣὬὭὧὯὨὤὫὮὤὤ.cs:2499、MissionLoopScrollItem.cs:585）
    static bool CraftMissionUnlocked(MissionTable mission)
    {
        try { return ὫὤὬὮὡὣὯὮὮὩὮ.ὦὬὠὪὠὥὬὨὨὪὦ(mission.UnlockPackId, mission.UnlockQuestId); } catch { return false; }
    }

    // 本周起始：游戏自己的周重置时间（TimerManager.GetWeeklyResetTime() 是下一次重置，减 7 天，TimerManager.cs:903）。
    // 注意：游戏这个函数读 GameDefaultTable 出错时会走 AppManager.RecoveryCommonData（删补丁数据目录，ὠὠὫὫὤὭὡὦὧὮὯ.cs:775 起），
    // 所以只在 D5 执行中、gameReady（已登录、数据载入）时调；其余（状态写回、两周清理、启动读状态、D6）一律只用本机时间。
    // 取不到时退回本机时间本周一 0 点（与游戏重置时刻可能差几个小时，只用来给「本周为任务做过几件」分周）
    string CraftWeekStartForD5()
    {
        if (gameReady)
        {
            try
            {
                var next = ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.GetWeeklyResetTime();
                if (next.Year > 2000) return next.AddDays(-7).ToString("yyyy-MM-dd HH:mm");
            }
            catch { }
        }
        var today = DateTime.Now.Date;
        int back = ((int)today.DayOfWeek + 6) % 7;
        return "本机 " + today.AddDays(-back).ToString("yyyy-MM-dd HH:mm");
    }

    // weekly 键「任务 id@[本机 ]yyyy-MM-dd HH:mm」里的日期是不是两周以前（只按本机时间比；解析不了的当作不旧，留着）
    static bool CraftWeekKeyOld(string key)
    {
        int at = key.IndexOf('@');
        if (at < 0) return false;
        string date = key.Substring(at + 1).Replace("本机 ", "").Trim();
        DateTime when;
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out when)) return false;
        return when < DateTime.Now.AddDays(-14);
    }

    // 以下三个只在 D5（一键日常、gameReady）里调；week = 这一轮开始时取一次的 CraftWeekStartForD5()
    CraftWeekRec CraftWeekGet(MissionTable mission, string week)
    {
        CraftWeekRec rec;
        return craftWeekMade.TryGetValue(mission.Id + "@" + week, out rec) ? rec : null;
    }

    // 本周为它做过、做够了件数（did ≥ 条件值 - 第一次制作时的进度）进度却没到 start + did：判「做过但进度没涨」
    static bool CraftWeekNoProgress(CraftWeekRec rec, MissionTable mission, int value)
    {
        return rec != null && rec.Did > 0 && rec.Did >= mission.ConditionValue - rec.Start && value < rec.Start + rec.Did;
    }

    // 做出 made 件就马上记下并写盘；start = 第一次为它制作前的服务器进度（记录已有时不改）
    void CraftWeekAdd(MissionTable mission, string week, int start, int made)
    {
        if (made <= 0) return;
        string key = mission.Id + "@" + week;
        CraftWeekRec rec;
        if (!craftWeekMade.TryGetValue(key, out rec)) { rec = new CraftWeekRec { Start = start }; craftWeekMade[key] = rec; }
        rec.Did += made;
        WriteCraftStatus();   // 马上存，重开游戏也记得
    }

    static string CraftInflightText(JObject f)
    {
        string from = (string)f["from"] == "craftweekly" ? "周常制作装备" + ((int?)f["missionId"] > 0 ? " 任务 " + (int?)f["missionId"] : "") : "按锻造清单制作";
        return from + "：" + ((string)f["name"] ?? ("配方 " + (int?)f["recipeId"])) + " ×" + ((int?)f["count"] ?? 0) + "，" + ((string)f["at"] ?? "");
    }

    void CraftInflightBegin(CraftCtx ctx, EquipmentMakingTable recipe, int count)
    {
        craftInflight = J("from", ctx.Task != null ? "craftweekly" : "plan", "missionId", ctx.MissionId, "recipeId", recipe.Id, "name", CraftName(recipe), "count", count,
            "at", DateTime.Now.ToString("MM-dd HH:mm:ss"));
        WriteCraftStatus();
    }

    void CraftInflightEnd()
    {
        if (craftInflight == null) return;
        craftInflight = null;
        WriteCraftStatus();
    }

    // D5 / D6 开始时还有在途记录（同一次游戏里一键日常中途停下，制作那一项没走到结算）：按待核对处理
    void CraftInflightToPending()
    {
        if (craftInflight == null) return;
        var f = craftInflight;
        craftInflight = null;
        CraftSetPending("上次点了「制作」没等到结算（" + CraftInflightText(f) + "），做没做成说不准");
    }

    void CraftSetPending(string why)
    {
        craftPending = DateTime.Now.ToString("MM-dd HH:mm") + " " + why;
        CraftLog("待核对：" + why);
        nextCraftStatus = 0f;
        WriteCraftStatus();
    }

    void CraftSay(CraftCtx ctx, string text)
    {
        if (ctx != null && ctx.Task != null) { DailyLog(ctx.Task.Name + "：" + text); return; }
        CraftLog(text);
    }

    void CraftLog(string text)
    {
        log.LogInfo("锻造清单：" + text);
        craftRecent.Add(DateTime.Now.ToString("HH:mm:ss") + " " + text);
        if (craftRecent.Count > 40) craftRecent.RemoveAt(0);
        try { if (craftLogPath != null) File.AppendAllText(craftLogPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + text + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
    }

    // ================= 操作游戏界面 =================

    // 打开「装备制作」选择界面（背包里「装备制作」按钮调的同一个函数）；已经开着就直接用
    IEnumerator CraftOpenSelect(CraftCtx ctx)
    {
        var select = CraftUi<EquipmentMakingSelectUI>(false);
        if (select == null)
        {
            lock (craftNotices) craftNotices.Clear();
            craftWatch = true;
            try { EquipmentMakingSelectUI.Open(true); }
            catch (Exception error) { craftWatch = false; ctx.Fail = "打开制作界面出错：" + error.Message; yield break; }
            craftWatch = false;
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 15f)
            {
                select = CraftUi<EquipmentMakingSelectUI>(true);
                if (select != null) break;
                if (CraftNoticeText() != "") break;   // 没有锻造角色：游戏弹提示 9339、不开界面
                yield return null;
            }
            if (select == null) { ctx.Fail = "15 秒内制作界面没打开" + (CraftNoticeText() == "" ? "" : "（游戏提示：" + CraftNoticeText() + "）"); yield break; }
            ctx.OpenedSelect = true;
            CraftSay(ctx, "已打开装备制作界面（" + (int)((Time.realtimeSinceStartup - start) * 1000) + " 毫秒）");
            yield return new WaitForSecondsRealtime(0.5f);
        }
        try
        {
            var used = craftSelectCharField == null ? null : craftSelectCharField.GetValue(select) as CharDBInfo;
            if (used != null) ctx.Char = used;
        }
        catch { }
    }

    // 让制作界面停在这个配方上：开着别的配方就先按「返回」关掉它，再像玩家点配方一样 OnEquipmentMakingUI
    IEnumerator CraftOpenRecipe(CraftCtx ctx, EquipmentMakingTable recipe)
    {
        // 先等锻造动画放完、制作界面重新显示（检测到动画则直接跳过，最多 30 秒）
        float settle = Time.realtimeSinceStartup;
        int skipTries = 0;
        float nextSkip = 0f;
        while (Time.realtimeSinceStartup - settle < 30f)
        {
            if (CraftEffectOpen() && skipTries < 5 && Time.realtimeSinceStartup >= nextSkip)
            {
                if (skipTries == 0) yield return null;
                if (CraftEffectOpen())
                {
                    skipTries++;
                    nextSkip = Time.realtimeSinceStartup + 0.2f;
                    if (CraftSkipEffect()) CraftSay(ctx, "已跳过锻造结果动画");
                }
            }
            var shown = CraftUi<EquipmentMakingUI>(false);
            if (!CraftEffectOpen() && (shown == null || shown.ὬὪὭὠὫὡὩὭὨὤὢ)) break;
            yield return null;
        }
        if (CraftEffectOpen()) { ctx.Fail = "锻造结果动画 30 秒还没放完，没接着做（看游戏画面）"; yield break; }
        var ui = CraftUi<EquipmentMakingUI>(false);
        if (ui != null && CraftUiRecipe(ui) == recipe.Id && ui.ὬὪὭὠὫὡὩὭὨὤὢ) yield break;
        if (ui != null)
        {
            if (CraftBatchBusy() || CraftUiBusy(ui)) { ctx.Fail = "游戏还在制作上一批"; yield break; }
            // 制作界面在、但没显示又不忙：说不清游戏在做什么，不关掉重开，停下
            if (!ui.ὬὪὭὠὫὡὩὭὨὤὢ) { ctx.Fail = "制作界面在但没显示（游戏也不在制作），助手没去关它重开：看游戏画面"; yield break; }
            CraftCloseUi(ui);
            float wait = Time.realtimeSinceStartup;
            while (CraftUi<EquipmentMakingUI>(false) != null && Time.realtimeSinceStartup - wait < 5f) yield return null;
        }
        var select = CraftUi<EquipmentMakingSelectUI>(false);
        if (select == null) { yield return CraftOpenSelect(ctx); if (ctx.Fail != "") yield break; select = CraftUi<EquipmentMakingSelectUI>(false); }
        if (select == null) { ctx.Fail = "制作选择界面没开着"; yield break; }
        // 配方项优先用游戏自己列出来的（SetRecipeList 建的，可能被筛选器滤掉），没有就照它的字段自己建一个
        ὡὤὧὣὭὠὢὫὠὥὩ item = null;
        try { item = select.EquipmentMakingDatas.FirstOrDefault(d => d != null && d.ὩὭὠὭὠὠὫὯὮὢὭ == recipe.Id); } catch { }
        if (item == null)
        {
            int level = ctx.Char == null ? 0 : ctx.Char.TalentLevel;
            item = new ὡὤὧὣὭὠὢὫὠὥὩ { ὩὭὠὭὠὠὫὯὮὢὭ = recipe.Id, ὨὧὧὩὪὪὢὥὠὮὤ = CraftGrade(recipe) };
            item.ὣὬὯὣὢὢὢὪὤὤὭ = level >= recipe.TalentLevel;
        }
        try { select.OnEquipmentMakingUI(item); }
        catch (Exception error) { ctx.Fail = "打开配方出错：" + error.Message; yield break; }
        float start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < 15f)
        {
            ui = CraftUi<EquipmentMakingUI>(true);
            if (ui != null && CraftUiRecipe(ui) == recipe.Id) break;
            yield return null;
        }
        if (ui == null || CraftUiRecipe(ui) != recipe.Id) { ctx.Fail = "15 秒内「" + CraftName(recipe) + "」的制作界面没打开"; yield break; }
        yield return new WaitForSecondsRealtime(0.4f);
    }

    static void CraftCloseUi(UIBase ui)
    {
        if (ui == null) return;
        try { if (ui.CanCloseUI()) ui.CloseUI(); else ui.CloseForceUI(true); } catch { }
    }

    // 关掉这次打开的：结果弹窗、制作界面、选择界面（选择界面不是这次打开的就留着）
    IEnumerator CraftCloseAll(CraftCtx ctx)
    {
        CraftAnimSkipRestore();
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        var ui = CraftUi<EquipmentMakingUI>(false);
        if (ui != null)
        {
            if (CraftBatchBusy() || CraftUiBusy(ui))
            {
                // 游戏自己在批量制作中会挡住返回按钮（EquipmentMakingUI.OnClickUI :1515），助手不强关
                ctx.CloseNote = "游戏还在制作（或批量制作卡住了），制作界面关不掉、留着没关";
                CraftSay(ctx, ctx.CloseNote);
                yield break;
            }
            CraftCloseUi(ui);
            float wait = Time.realtimeSinceStartup;
            while (CraftUi<EquipmentMakingUI>(false) != null && Time.realtimeSinceStartup - wait < 5f) yield return null;
        }
        if (ctx.OpenedSelect)
        {
            yield return new WaitForSecondsRealtime(0.3f);
            CraftCloseUi(CraftUi<EquipmentMakingSelectUI>(false));
            float wait = Time.realtimeSinceStartup;
            while (CraftUi<EquipmentMakingSelectUI>(false) != null && Time.realtimeSinceStartup - wait < 5f) yield return null;
            if (CraftUi<EquipmentMakingSelectUI>(false) != null) { ctx.CloseNote = "制作选择界面 5 秒内没关上，请在游戏里点返回"; CraftSay(ctx, ctx.CloseNote); }
            else CraftSay(ctx, "已关掉制作界面，回到原来的画面");
        }
    }

    // ================= 自动炼金补料（游戏制作界面原生机制） =================

    sealed class CraftAlchemySlot
    {
        public int Index, ItemType, ItemId;
        public long NeedTotal, CatalystCost;
        public string Name = "";
    }

    static long CraftParseCatalystText(object textObj)
    {
        if (textObj == null) return 0L;
        try
        {
            var prop = textObj.GetType().GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
            string raw = prop == null ? "" : (prop.GetValue(textObj, null) as string ?? "");
            string plain = Regex.Replace(raw, "<[^>]*>", "");
            string digits = Regex.Replace(plain, "[^0-9]", "");
            long value;
            return digits != "" && long.TryParse(digits, out value) ? value : 0L;
        }
        catch { return 0L; }
    }

    static string CraftAlchemySlotBlock(object slot, out GameObject button, out long catalystCost)
    {
        button = null;
        catalystCost = 0L;
        if (slot == null) return "材料槽位为空";
        try { button = craftAlchemyBtnField.GetValue(slot) as GameObject; } catch { }
        if (button == null || !button.activeSelf) return "没有炼金配方、没有炼金角色或基础原料不足";
        bool lvlOk = true, matOk = true, catOk = true, charOk = true;
        try { lvlOk = (bool)craftAlchemyLvlOkField.GetValue(slot); } catch { }
        try { matOk = (bool)craftAlchemyMatOkField.GetValue(slot); } catch { }
        try { catOk = (bool)craftAlchemyCatOkField.GetValue(slot); } catch { }
        try { charOk = (bool)craftAlchemyCharOkField.GetValue(slot); } catch { }
        if (!lvlOk) return "炼金天赋等级不足";
        if (!matOk) return "基础原料不足";
        if (!catOk) return "炼金天赋神药不足";
        if (!charOk) return "炼金角色阵亡";
        GameObject enable = null;
        try { enable = craftAlchemyEnableField.GetValue(slot) as GameObject; } catch { }
        if (enable == null || !enable.activeSelf) return "炼金按钮未激活";
        object catText = null;
        try { catText = craftAlchemyCatalystField.GetValue(slot); } catch { }
        catalystCost = CraftParseCatalystText(catText);
        return "";
    }

    // 在已打开的 EquipmentMakingUI 上尝试通过原生炼金按钮一次补齐 count 件所需的全部缺失材料。
    // 只有全部缺失槽位都校验可炼且「炼金 + 制作」天赋神药总量充足时才会点击炼金，绝不触发部分炼金后做不了装备。
    IEnumerator CraftTryAutoAlchemy(CraftCtx ctx, EquipmentMakingUI ui, EquipmentMakingTable recipe, int count, int makeCatalystPerItem, CraftResult result)
    {
        result.Ok = false;
        result.GlobalStop = false;
        result.Why = "";
        if (!craftAutoAlchemyReady) { result.Why = "自动炼金不可用"; yield break; }
        if (ui == null || recipe == null || count < 1) { result.Why = "制作界面未就绪"; yield break; }
        var material = craftMaterialField.GetValue(ui) as EquipmentMakingUI.EquipCraftMaterial;
        if (material == null) { result.Why = "制作界面的材料区未找到"; yield break; }
        Array resources = null;
        try { resources = craftResourcesField.GetValue(material) as Array; } catch { }
        if (resources == null) { result.Why = "制作界面的材料槽位未找到"; yield break; }

        try
        {
            material.ὢὡὣὤὠὤὪὢὯὭὤ(count);
            craftSetCountMethod.Invoke(ui, new object[] { count, true });
        }
        catch (Exception error)
        {
            result.Why = "刷新自动炼金状态出错：" + (error.InnerException ?? error).Message;
            yield break;
        }
        yield return null;

        int n = Math.Min(recipe.MaterialItemId.Count, Math.Min(recipe.MaterialItemType.Count, recipe.MaterialItemCount.Count));
        var plan = new List<CraftAlchemySlot>();
        long alchemyCatalyst = 0L;
        for (int i = 0; i < n; i++)
        {
            int per = recipe.MaterialItemCount[i];
            if (per <= 0) continue;
            int itemType = recipe.MaterialItemType[i];
            int itemId = recipe.MaterialItemId[i];
            long needTotal = (long)per * count;
            long have = CraftHave(itemType, itemId);
            if (have >= needTotal) continue;
            string matName = CraftItemName(itemType, itemId);
            if (i >= resources.Length)
            {
                result.Why = matName + " 找不到对应的材料槽位";
                yield break;
            }
            GameObject btn;
            long slotCat;
            string block = CraftAlchemySlotBlock(resources.GetValue(i), out btn, out slotCat);
            if (block != "")
            {
                result.Why = "自动炼金补足 " + matName + " 失败：" + block;
                yield break;
            }
            alchemyCatalyst += slotCat;
            plan.Add(new CraftAlchemySlot { Index = i, ItemType = itemType, ItemId = itemId, NeedTotal = needTotal, CatalystCost = slotCat, Name = matName });
        }

        if (plan.Count == 0)
        {
            string checkLack;
            if (CraftByMaterials(recipe, count, out checkLack) >= count) { result.Ok = true; yield break; }
            result.Why = "缺 " + checkLack;
            yield break;
        }

        long makeCatalyst = (long)Math.Max(0, makeCatalystPerItem) * count;
        long totalCatalyst = alchemyCatalyst + makeCatalyst;
        long potion = TradeCrystal();
        if (potion >= 0 && potion < totalCatalyst)
        {
            result.Why = "天赋神药不够（炼金 + 制作共需 " + totalCatalyst + "，现在 " + potion + "）";
            yield break;
        }

        for (int step = 0; step < plan.Count; step++)
        {
            var slotInfo = plan[step];
            long haveBefore = CraftHave(slotInfo.ItemType, slotInfo.ItemId);
            if (haveBefore >= slotInfo.NeedTotal) continue;
            if (craftStopAsked) { result.GlobalStop = true; result.Why = "已停止（玩家点了停止）"; yield break; }
            if (ConfirmPopup() != null) { result.GlobalStop = true; result.Why = "游戏里有提示窗，先看一眼关掉"; yield break; }
            if (!gameReady) { result.GlobalStop = true; result.Why = NetWhy(); yield break; }

            GameObject alchemyBtn;
            long slotCatNow;
            string blockNow = CraftAlchemySlotBlock(resources.GetValue(slotInfo.Index), out alchemyBtn, out slotCatNow);
            if (blockNow != "")
            {
                result.Why = (step > 0 ? "已先炼金补足前 " + step + " 种材料，但 " : "") + "自动炼金补足 " + slotInfo.Name + " 失败：" + blockNow;
                yield break;
            }
            long curPotion = TradeCrystal();
            long restCat = slotCatNow + makeCatalyst;
            for (int rest = step + 1; rest < plan.Count; rest++) restCat += plan[rest].CatalystCost;
            if (curPotion >= 0 && curPotion < restCat)
            {
                result.Why = "天赋神药不够（剩余炼金 + 制作共需 " + restCat + "，现在 " + curPotion + "）";
                yield break;
            }

            lock (craftNotices) craftNotices.Clear();
            craftPaidPopup = false;
            craftWatch = true;
            try { ui.OnClickUI(alchemyBtn); }
            catch (Exception error)
            {
                craftWatch = false;
                result.Why = "点击自动炼金按钮出错：" + error.Message;
                yield break;
            }

            float start = Time.realtimeSinceStartup;
            bool done = false;
            while (Time.realtimeSinceStartup - start < 15f)
            {
                if (!gameReady) { craftWatch = false; result.GlobalStop = true; result.Why = NetWhy(); yield break; }
                if (craftStopAsked) { craftWatch = false; result.GlobalStop = true; result.Why = "已停止（玩家点了停止）"; yield break; }
                if (craftPaidPopup) { craftWatch = false; result.GlobalStop = true; result.Why = "游戏弹出了带钻石 / 付费货币的确认窗，立即停下"; yield break; }
                if (ConfirmPopup() != null) { craftWatch = false; result.GlobalStop = true; result.Why = "自动炼金时游戏弹了提示窗：" + (CraftNoticeText() == "" ? "请看游戏界面" : CraftNoticeText()); yield break; }
                if (CraftErrorPopupSeen()) { craftWatch = false; result.GlobalStop = true; result.Why = "自动炼金时游戏弹了错误窗：" + CraftNoticeText(); yield break; }
                if (CraftHave(slotInfo.ItemType, slotInfo.ItemId) >= slotInfo.NeedTotal) { done = true; break; }
                yield return new WaitForSecondsRealtime(0.1f);
            }
            craftWatch = false;
            if (!done)
            {
                string notice = CraftNoticeText();
                result.Why = "自动炼金等待 " + slotInfo.Name + " 超时（15 秒）" + (notice == "" ? "" : "：" + notice);
                yield break;
            }
            long gained = CraftHave(slotInfo.ItemType, slotInfo.ItemId) - haveBefore;
            CraftSay(ctx, "自动炼金补足：" + slotInfo.Name + " ×" + gained + (slotCatNow > 0 ? "（消耗天赋神药约 " + slotCatNow + "）" : ""));
            yield return new WaitForSecondsRealtime(0.2f);
        }

        string finalLack;
        if (CraftByMaterials(recipe, count, out finalLack) >= count) result.Ok = true;
        else result.Why = "自动炼金后材料仍不够：缺 " + finalLack;
    }

    // 按界面「制作」按钮做 count 件（count 不超过每批上限，一次点击 = 一个请求）。res.Made = 这次实际做出的件数
    IEnumerator CraftOnce(CraftCtx ctx, EquipmentMakingTable recipe, int count, CraftResult res)
    {
        string name = CraftName(recipe);
        var ui = CraftUi<EquipmentMakingUI>(true);
        if (ui == null || CraftUiRecipe(ui) != recipe.Id) { res.Why = "「" + name + "」的制作界面没开着"; yield break; }
        if (CraftBatchBusy() || CraftUiBusy(ui)) { res.Why = "游戏还在制作上一批"; yield break; }
        var material = craftMaterialField.GetValue(ui) as EquipmentMakingUI.EquipCraftMaterial;
        var button = craftButtonField.GetValue(ui) as CraftButton;
        if (material == null || button == null) { res.Why = "制作界面的数量 / 按钮没找到（游戏更新后要重新核对）"; yield break; }
        // 与界面 +/- 按钮相同：先设数量再让界面自己刷新材料、按钮和天赋神药数
        try
        {
            material.ὢὡὣὤὠὤὪὢὯὭὤ(count);
            craftSetCountMethod.Invoke(ui, new object[] { material.craftCount, false });
        }
        catch (Exception error) { res.Why = "设置制作数量出错：" + (error.InnerException ?? error).Message; yield break; }
        yield return null;
        if (material.craftCount != count) { res.Why = "制作数量没设上（想设 " + count + "，界面是 " + material.craftCount + "）"; yield break; }
        TalentSkillTable skill;
        var who = ctx.Char ?? CraftChar(out skill);
        if (!button.objEnableButton.activeSelf || button.objDisableButton.activeSelf)
        {
            string lack;
            CraftByMaterials(recipe, count, out lack);
            if (CraftFreeSlots() < count) res.Why = "背包装备格不够（还空 " + CraftFreeSlots() + " 格，要做 " + count + " 件）";
            else if (who != null && who.TalentLevel < recipe.TalentLevel) res.Why = "锻造天赋等级不够（要 " + recipe.TalentLevel + " 级，现在 " + who.TalentLevel + " 级）";
            else if (lack != "") res.Why = "材料不够：缺 " + lack;
            else res.Why = "游戏的「制作」按钮是灰的（天赋神药不够或别的原因，看游戏界面）";
            ctx.Level = 1;
            yield break;
        }
        // UseResourceCount = 天赋表 CatalystValue × 件数，是游戏自己算的天赋神药（免费资源）花费，够不够由游戏判断（不够时按钮是灰的，上面已拦下）；只记账，不改它
        if (button.UseResourceCount < 0)
        {
            res.Why = "「制作」按钮上的天赋神药数不对（" + button.UseResourceCount + "），没点";
            ctx.Level = 2;
            yield break;
        }
        int gearBefore = CraftGearCount();
        lock (craftNotices) craftNotices.Clear();
        craftPaidPopup = false;
        craftWatch = true;
        int requests = -1;
        string rejected = "";   // 服务器拒绝的错误码（只在一键日常里看得到回应）
        CraftSay(ctx, "点游戏「制作」：" + name + " ×" + count + (button.UseResourceCount > 0 ? "（游戏算的天赋神药 ×" + button.UseResourceCount + "）" : ""));
        CraftAnimSkipOn();
        CraftInflightBegin(ctx, recipe, count);   // 先预记这一批（在途），结算后清掉
        if (ctx.Task != null)
        {
            // 一键日常里：用 DailySendAll 记下游戏发出的 EquipMakingRequest 和服务器回应（错误码写进日志）
            yield return DailySendAll(ctx.Task, "制作 " + name + " ×" + count, () => ui.OnClickUI(button.objButtonRoot));
            requests = dailyAllSent.Count(kind => kind == "EquipMakingRequest");
            NetReply reply;
            if (dailyAllReplies.TryGetValue("EquipMakingRequest", out reply) && !reply.Ok)
            {
                rejected = reply.Error.ToString();
                CraftSay(ctx, "服务器拒绝了制作（错误 " + reply.Error + "）");
            }
        }
        else
        {
            try { ui.OnClickUI(button.objButtonRoot); }
            catch (Exception error) { craftWatch = false; CraftInflightEnd(); res.Why = "点「制作」出错：" + error.Message; yield break; }
        }
        yield return null;
        if (requests == 0 || (!CraftBatchBusy() && !CraftUiBusy(ui) && CraftGearCount() == gearBefore))
        {
            craftWatch = false;
            string notice = CraftNoticeText();
            CraftInflightEnd();
            res.Why = "游戏没开始制作" + (notice == "" ? "（没有弹提示，看游戏界面）" : "：" + notice);
            CraftSay(ctx, res.Why);
            yield break;
        }
        // 等这一批做完：批量制作标志清掉 = 游戏收到成功回应并结算完；弹了错误窗 / 确认窗或 40 秒没完成就停
        float start = Time.realtimeSinceStartup;
        bool timeout = false, popup = false;
        while (CraftBatchBusy())
        {
            if (CraftErrorPopupSeen() || craftPaidPopup || ConfirmPopup() != null) { popup = true; break; }
            if (Time.realtimeSinceStartup - start > 40f) { timeout = true; break; }
            yield return null;
        }
        string head = craftPaidPopup ? "游戏弹出了带钻石 / 付费货币的确认窗，立即停下" : popup ? "制作时游戏弹了窗" : "40 秒没做完";
        if (popup || timeout)
        {
            // 不马上用背包差结算：再等最多 60 秒，让游戏自己收完回应、清掉批量制作标志，再按游戏产出补记件数（助手这期间什么都不点）
            CraftSay(ctx, head + (CraftNoticeText() == "" ? "" : "：" + CraftNoticeText()) + "；再等最多 60 秒看游戏把这一批结算完");
            float extra = Time.realtimeSinceStartup;
            while (CraftBatchBusy() && Time.realtimeSinceStartup - extra < 60f) yield return null;
        }
        craftWatch = false;
        int made = 0;
        try { var got = ὮὤὥὭὫὮὨὢὥὨὡ.ὣὡὢὯὪὩὢὪὡὦὢ; if (got != null) made = got.Sum(g => g == null ? 0 : g.ὫὭὢὯὮὥὢὧὭὧὡ); } catch { }
        int bagDelta = CraftGearCount() - gearBefore;
        if (made <= 0 && bagDelta > 0) made = bagDelta;
        // 60 秒后标志仍没清：服务器拒绝（错误码非 3 时游戏不清这个标志，ὮὤὥὭὫὮὨὢὥὨὡ.cs:2184）或回应丢了，件数只能按背包差先记
        bool stuckNow = (popup || timeout) && CraftBatchBusy();
        res.Made = stuckNow ? Math.Max(0, bagDelta) : made;
        // 先把件数记下并写盘（D5 周记录 / D6 已做数），再清在途，最后才去等动画、关获得窗
        if (res.Made > 0 && ctx.OnMade != null)
        {
            try { ctx.OnMade(res.Made); }
            catch (Exception error) { CraftSay(ctx, "记录做出的件数出错：" + error.Message); }
        }
        CraftInflightEnd();   // 结算了（或下面转成待核对）：清掉在途
        if (popup || timeout)
        {
            string notice = CraftNoticeText();
            if (!stuckNow)
            {
                // 游戏随后结算完了：按产出记，照样停下（弹过窗）
                res.Why = head + (notice == "" ? "" : "：" + notice) + "（游戏随后结算完了，按产出记 " + made + " 件）";
            }
            else
            {
                // 件数说不准，标「待核对」
                res.Stuck = true;
                res.Pending = true;
                res.Why = (rejected != "" ? "服务器拒绝了制作（错误 " + rejected + "）" : head) + (notice == "" ? "" : "：" + notice)
                    + "。" + CraftStuckText + "（这一批做没做成说不准，背包装备数变化 " + bagDelta + "，先按 " + res.Made + " 件记）";
                CraftSetPending(name + " ×" + count + "：" + res.Why);
            }
            CraftSay(ctx, res.Why);
            yield break;
        }
        res.Ok = made > 0;
        CraftSay(ctx, "做好了 " + name + " ×" + made + (bagDelta != made ? "（背包装备数变化 " + bagDelta + "）" : "") + (CraftNoticeText() == "" ? "" : "；游戏提示：" + CraftNoticeText()));
        if (!res.Ok) res.Why = "游戏说做完了，但没看到新装备";
        // 做完后：野外会先放天赋动画（界面暂时隐藏，放完游戏自己重新显示），大厅等地方弹获得窗。检测到动画则直接跳过，等界面回来、关掉获得窗
        float back = Time.realtimeSinceStartup;
        int skipTries = 0;
        float nextSkip = 0f;
        while (Time.realtimeSinceStartup - back < 30f)
        {
            if (CraftEffectOpen() && skipTries < 5 && Time.realtimeSinceStartup >= nextSkip)
            {
                if (skipTries == 0) yield return null;
                if (CraftEffectOpen())
                {
                    skipTries++;
                    nextSkip = Time.realtimeSinceStartup + 0.2f;
                    if (CraftSkipEffect()) CraftSay(ctx, "已跳过锻造结果动画");
                }
            }
            var again = CraftUi<EquipmentMakingUI>(false);
            if (!CraftEffectOpen() && (again == null || (again.ὬὪὭὠὫὡὩὭὨὤὢ && !CraftUiBusy(again)))) break;
            yield return null;
        }
        yield return new WaitForSecondsRealtime(craftAnimSkipSaved || skipTries > 0 ? 0.15f : 0.5f);
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        yield return new WaitForSecondsRealtime(craftAnimSkipSaved || skipTries > 0 ? 0.1f : 0.3f);
    }

    // ================= D5 一键日常「周常制作装备」 =================

    // 周任务的一份快照：读的时候把服务器进度复制成 int / bool 存下（不留 MissionDBInfo 引用，刷新后旧值不会跟着变）
    sealed class CraftMission
    {
        public MissionTable Table;
        public string Title = "", Text = "";
        public int Value;
        public bool Done;
    }

    // 每周任务里条件 20 / 44、已解锁、有服务器进度（Info 不为空，同 DailyMyRoom.cs LogDailyMissions 的筛法）的项
    List<CraftMission> CraftMissionRows()
    {
        return MissionRows(-1).Where(row => row.Group == "每周" && row.Info != null && CraftMissionUnlocked(row.Table)
                && (row.Table.ConditionType == MissionCraftGrade || row.Table.ConditionType == MissionCraftEnter))
            .Select(row => new CraftMission { Table = row.Table, Title = row.Title, Text = row.Text, Value = row.Value, Done = row.Done }).ToList();
    }

    static string CraftMissionText(CraftMission row)
    {
        string sub = row.Table.ConditionType == MissionCraftGrade
            ? "（条件 20，品阶 " + (row.Table.ConditionSubType == 0 ? "不限" : row.Table.ConditionSubType + (row.Table.IsConditionSubTypeMoreCheck == 1 ? " 及以上" : "")) + "）"
            : "（条件 44 进入制作界面）";
        return row.Text + sub;
    }

    sealed class CraftRows { public bool Ok; public List<CraftMission> Rows = new List<CraftMission>(); }

    // 向服务器刷新任务，再读条件 20 / 44 的周任务
    IEnumerator CraftMissionRefresh(DailyTask t, string label, CraftRows into)
    {
        into.Ok = false;
        into.Rows.Clear();
        yield return DailySend(t, label, () => ὣὬὭὧὯὨὤὫὮὤὤ.ὪὧὥὧὠὡὫὮὮὭὧ(true, null, false), true);
        if (!DailyOk()) yield break;
        into.Ok = true;
        into.Rows.AddRange(CraftMissionRows());
    }

    static string CraftWeekText(CraftWeekRec rec)
    {
        return rec == null ? "本周还没为它做过" : "本周第一次为它制作时进度 " + rec.Start + "，之后做了 " + rec.Did + " 件";
    }

    IEnumerator DailyCraftWeekly(DailyTask t)
    {
        craftWatch = false;
        lock (craftNotices) craftNotices.Clear();
        if (craftHook != "") { t.State = "fail"; t.Result = craftHook; yield break; }
        CraftInflightToPending();   // 上次点了「制作」没等到结算就断了：按待核对处理
        if (craftPending != "") { t.State = "fail"; t.Result = "上次制作待核对（" + craftPending + "）：在 F10「养成」页「按锻造清单制作」核对后点「已核对，继续」"; yield break; }
        var first = new CraftRows();
        yield return CraftMissionRefresh(t, "刷新任务", first);
        if (!first.Ok) { t.State = "fail"; t.Result = "任务没刷新成功，没法判断本周制作任务"; yield break; }
        string week = CraftWeekStartForD5();   // 一键日常里（gameReady）才取游戏的周重置时间，一轮只取一次
        var rows = first.Rows;
        if (rows.Count == 0) { t.State = "none"; t.Result = "本周任务里没有制作装备"; yield break; }
        foreach (var row in rows) DailyLog(t.Name + "：本周任务 " + CraftMissionText(row) + (row.Table.ConditionType == MissionCraftGrade ? "，" + CraftWeekText(CraftWeekGet(row.Table, week)) : ""));
        var todo = rows.Where(row => !row.Done).ToList();
        if (todo.Count == 0)
        {
            t.State = "already";
            t.Result = "本周已做过：" + string.Join("、", rows.Select(row => row.Text).ToArray());
            yield break;
        }
        // 防重复：本周为它做够了件数、服务器进度却没到「第一次制作时的进度 + 做过的件数」，不再自动做
        foreach (var row in todo.Where(row => row.Table.ConditionType == MissionCraftGrade))
        {
            var rec = CraftWeekGet(row.Table, week);
            if (CraftWeekNoProgress(rec, row.Table, row.Value)) { t.State = "fail"; t.Result = "「" + row.Title + "」本周已经做过 " + rec.Did + " 件，任务进度没涨，不再重复做，请看游戏任务"; yield break; }
        }
        string block = CraftFieldBlock();
        if (block != "") { t.State = "fail"; t.Result = block; yield break; }
        if (CraftUi<EquipmentMakingSelectUI>(false) != null || CraftUi<EquipmentMakingUI>(false) != null)
        {
            t.State = "fail"; t.Result = "游戏里制作界面已经开着，助手不动它：先关掉再执行"; yield break;
        }
        if (CraftBatchBusy()) { t.State = "fail"; t.Result = "游戏正在批量制作"; yield break; }
        TalentSkillTable skill;
        var who = CraftChar(out skill);
        if (who == null) { t.State = "fail"; t.Result = "没有带锻造天赋的角色，做不了"; yield break; }

        var ctx = new CraftCtx { Task = t, Char = who };
        var enterRows = todo.Where(row => row.Table.ConditionType == MissionCraftEnter).ToList();
        if (enterRows.Count > 0)
        {
            // 条件 44：打开选择界面时游戏自己上报（EquipmentMakingSelectUI.Init → ὢὫὭὤὯὨὡὡὢὮὥ(McEquipMakingUiEnter, 1)，EquipmentMakingSelectUI.cs:273）
            yield return CraftOpenSelect(ctx);
            if (ctx.Fail != "") { t.State = "fail"; t.Result = ctx.Fail; yield return CraftCloseAll(ctx); yield break; }
            yield return new WaitForSecondsRealtime(1.5f);
        }
        // 条件 20：一次处理一个任务；先挑好配方再开配方界面（挑不出来就不开），做完刷新任务、按服务器进度重算剩下的
        int madeTotal = 0, limit = CraftBatchLimit(skill);
        string fail = "";
        bool stuck = false, stopped = false;
        var handled = new HashSet<int>();
        var progress = new List<string>();
        var madeRows = new List<CraftMission>();   // 这一轮做过的条件 20 任务（做之前的进度快照），最后再核对一次
        while (fail == "" && !stopped)
        {
            if (dailyStopAsked) { stopped = true; break; }
            var row = todo.FirstOrDefault(r => r.Table.ConditionType == MissionCraftGrade && !r.Done && !handled.Contains(r.Table.Id));
            if (row == null) break;
            handled.Add(row.Table.Id);
            var rec = CraftWeekGet(row.Table, week);
            if (CraftWeekNoProgress(rec, row.Table, row.Value)) { fail = "「" + row.Title + "」本周已经做过 " + rec.Did + " 件，任务进度没涨，不再重复做，请看游戏任务"; break; }
            // 差额按服务器进度算（已含本周做过的）
            int need = Math.Max(1, row.Table.ConditionValue - row.Value);
            string why;
            var recipe = PickWeeklyRecipe(row.Table, need, ctx.Char ?? who, out why);
            if (recipe == null) { fail = "「" + row.Title + "」没有能做的配方：" + why; break; }
            if (need > CraftFreeSlots()) { fail = "背包装备格不够（还空 " + CraftFreeSlots() + " 格，要做 " + need + " 件）"; break; }
            DailyLog(t.Name + "：「" + row.Title + "」差 " + need + " 件（" + CraftWeekText(rec) + "），选 " + CraftName(recipe) + "（品阶 " + CraftGrade(recipe) + "，每件材料 " + CraftMaterialTotal(recipe) + " 个）");
            int rowMade = 0;
            var table = row.Table;
            int startValue = row.Value;
            ctx.MissionId = table.Id;
            ctx.OnMade = n => CraftWeekAdd(table, week, startValue, n);   // 拿到件数就记周记录并写盘（CraftOnce 里、清在途之前）
            madeRows.Add(row);
            while (need > 0)
            {
                if (dailyStopAsked) { stopped = true; break; }
                yield return CraftOpenRecipe(ctx, recipe);
                if (ctx.Fail != "") { fail = ctx.Fail; break; }
                var res = new CraftResult();
                yield return CraftOnce(ctx, recipe, Math.Min(need, limit), res);
                madeTotal += res.Made;
                rowMade += res.Made;
                need -= res.Made;
                if (!res.Ok) { fail = res.Why; stuck = res.Stuck; break; }
            }
            ctx.OnMade = null;
            if (fail != "" || stopped || rowMade == 0) break;
            // 做完这个任务就刷新任务核对进度，并按服务器进度重算剩下的
            var fresh = new CraftRows();
            yield return CraftMissionRefresh(t, "做完「" + row.Title + "」刷新任务核对", fresh);
            if (!fresh.Ok) { progress.Add("「" + row.Title + "」做了 " + rowMade + " 件，任务没刷新成功、没能核对进度"); break; }
            var now = fresh.Rows.FirstOrDefault(r => r.Table.Id == row.Table.Id);
            if (now != null && !now.Done && now.Value <= row.Value)
            {
                fail = "「" + row.Title + "」做了 " + rowMade + " 件，但任务进度没涨（" + now.Text + "）：本周不再自动做，看 daily.log，可能品阶判断不对";
                break;
            }
            progress.Add(now == null ? "「" + row.Title + "」做了 " + rowMade + " 件（刷新后任务列表里没有它了）" : now.Text);
            todo = fresh.Rows.Where(r => !r.Done).ToList();
        }
        if (stuck)
        {
            // 游戏的批量制作卡住了：这一轮一键日常停下（后面的项也会被游戏界面挡住）
            dailyStopAsked = true;
            DailyLog(t.Name + "：" + CraftStuckText + "；这一轮一键日常停下");
        }
        yield return CraftCloseAll(ctx);
        string closeNote = ctx.CloseNote == "" ? "" : "；" + ctx.CloseNote;
        if (fail != "")
        {
            t.State = "fail";
            t.Result = (madeTotal > 0 ? "做了 " + madeTotal + " 件后停下：" : "") + fail + closeNote + (stuck ? "；这一轮一键日常已停下" : "");
            yield break;
        }
        if (stopped)
        {
            t.State = "skip";
            t.Result = "已停止" + (madeTotal > 0 ? "（做了 " + madeTotal + " 件）" : "") + closeNote;
            yield break;
        }

        // 最后再刷新一次任务：核对条件 44 和这一轮做过的条件 20（都和做之前的进度快照比），列出本周制作任务的进度
        var after = new CraftRows();
        yield return CraftMissionRefresh(t, "做完再刷新任务核对", after);
        string what = madeTotal > 0 ? "做了 " + madeTotal + " 件" : "打开了一次制作界面";
        if (!after.Ok) { Got(t, what + "；任务没刷新成功，没能核对进度" + closeNote); yield break; }
        var notUp = enterRows.Concat(madeRows).Where(old =>
        {
            var row = after.Rows.FirstOrDefault(r => r.Table.Id == old.Table.Id);
            return row != null && !row.Done && row.Value <= old.Value;
        }).ToList();
        string list = string.Join("、", after.Rows.Select(row => row.Text).ToArray());
        if (notUp.Count == 0) Got(t, what + "，任务进度：" + list + closeNote);
        else { t.State = "fail"; t.Result = what + "，但「" + string.Join("、", notUp.Select(row => row.Title).ToArray()) + "」进度没涨（" + list + "）" + closeNote; }
    }

    // 条件 20：品阶符合、已解锁（天赋等级够）、材料够做 need 件、材料里没有钻石 / 付费货币的配方里，每件材料总数最少的；同数按游戏排序（品阶、SortOrder）
    EquipmentMakingTable PickWeeklyRecipe(MissionTable mission, int need, CharDBInfo who, out string why)
    {
        why = "";
        var fits = CraftRecipes().Where(r => !CraftPaid(r) && CraftGrade(r) > 0 && CraftGradeFits(mission, CraftGrade(r))).ToList();
        if (fits.Count == 0) { why = "配方表里没有符合品阶的"; return null; }
        var unlocked = fits.Where(r => who.TalentLevel >= r.TalentLevel).ToList();
        if (unlocked.Count == 0) { why = "符合品阶的配方锻造天赋等级都不够（最低要 " + fits.Min(r => r.TalentLevel) + " 级，现在 " + who.TalentLevel + " 级）"; return null; }
        var ordered = unlocked.OrderBy(r => CraftMaterialTotal(r)).ThenBy(r => CraftGrade(r)).ThenBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
        foreach (var r in ordered)
        {
            string lack;
            if (CraftByMaterials(r, need, out lack) >= need) return r;
        }
        string cheapestLack;
        CraftByMaterials(ordered[0], need, out cheapestLack);
        why = "材料都不够（最省的「" + CraftName(ordered[0]) + "」缺 " + cheapestLack + "）";
        return null;
    }

    // ================= D6 按锻造清单制作 =================

    void LoadCraftSaved()
    {
        try
        {
            if (craftStatusPath == null || !File.Exists(craftStatusPath)) return;
            var data = CraftParse(File.ReadAllText(craftStatusPath));
            craftSavedPlan = (string)data["planCreatedAt"] ?? "";
            craftSavedMade.Clear();
            craftSavedKept.Clear();
            int savedKeep = (int?)data["keepQuality"] ?? -1;
            var items = data["items"] as JArray;
            craftSavedItems = items == null ? new JArray() : (JArray)items.DeepClone();
            if (items != null)
                foreach (var token in items)
                {
                    var item = token as JObject;
                    if (item == null) continue;
                    int id = (int?)item["recipeId"] ?? 0;
                    if (id > 0)
                    {
                        int made = Math.Max(0, (int?)item["made"] ?? 0);
                        int kept = item["kept"] != null ? Math.Max(0, (int?)item["kept"] ?? 0) : (savedKeep < 0 ? made : 0);
                        craftSavedMade[id] = made;
                        craftSavedKept[id] = kept;
                    }
                }
            var lines = data["log"] as JArray;
            if (lines != null) foreach (var line in lines.Skip(Math.Max(0, lines.Count - 20))) craftRecent.Add((string)line ?? "");
            craftPending = (string)data["pending"] ?? "";
            var inflight = data["inflight"] as JObject;
            if (inflight != null)
            {
                // 启动时还有在途记录：上次点了「制作」没等到结算（这里只改内存，状态文件等计划读进来后由轮询写）
                string why = "上次点了「制作」没等到结算（" + CraftInflightText(inflight) + "），做没做成说不准";
                craftPending = craftPending == "" ? why : craftPending + "；" + why;
                craftRecent.Add(DateTime.Now.ToString("HH:mm:ss") + " 待核对：" + why);
            }
            craftWeekMade.Clear();
            var weekly = data["weekly"] as JObject;
            if (weekly != null)
                foreach (var pair in weekly.Properties())
                {
                    var rec = pair.Value as JObject;
                    if (rec == null) continue;
                    int did = (int?)rec["did"] ?? 0;
                    if (did > 0) craftWeekMade[pair.Name] = new CraftWeekRec { Start = (int?)rec["start"] ?? 0, Did = did };
                }
        }
        catch (Exception error) { log.LogWarning("读 craft-status.json 失败：" + error.Message); }
    }

    // 日期字符串原样保留（终端拿 planCreatedAt 和自己同步的 createdAt 逐字比较）
    static JObject CraftParse(string text)
    {
        using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
            return JObject.Load(reader);
    }

    // 读终端写的 craft-plan.json；同一份计划（createdAt 相同）沿用已做数，换了计划从 0 算。制作中不换计划
    void LoadCraftPlan(bool force)
    {
        if (craftRunning || craftPlanPath == null) return;
        try
        {
            if (!File.Exists(craftPlanPath))
            {
                if (craftItems.Count > 0 || craftPlanCreatedAt != "") { craftItems = new List<CraftItem>(); craftPlanCreatedAt = ""; craftPlanMode = ""; craftKeepQuality = -1; craftBatchSize = 0; craftKeepUpgrade = false; craftKeepRefineTo = 0; craftKeepRefineMaxClicks = 0; craftDismantleLevels = new Dictionary<int, int>(); craftDismantleTier = ""; }
                craftPlanError = "";
                return;
            }
            var stamp = File.GetLastWriteTimeUtc(craftPlanPath);
            if (!force && stamp == craftPlanWrite) return;
            var data = CraftParse(File.ReadAllText(craftPlanPath));   // 读失败（终端正写到一半等）不记时间戳，下次接着读
            // craft-plan = 按清单做满次数；craft-codex = 补图鉴（集齐就停）。补图鉴用另一个 kind：0.1.37 以前的助手不认，不会把上限当成要做的次数一直做
            string kind = (string)data["kind"] ?? "";
            if (kind != "craft-plan" && kind != "craft-codex") { craftPlanError = "craft-plan.json 格式不对"; return; }
            string created = (string)data["createdAt"] ?? "";
            var old = craftItems.ToDictionary(i => i.RecipeId, i => i.Made);
            var oldKept = craftItems.ToDictionary(i => i.RecipeId, i => i.Kept);
            bool same = created != "" && created == craftPlanCreatedAt;
            bool saved = created != "" && created == craftSavedPlan;
            string mode = kind == "craft-codex" ? "codex" : ((string)data["mode"] ?? "");
            int keepQ = mode == "codex" ? -1 : ((int?)data["keepQuality"] ?? -1);
            if (keepQ < 0) keepQ = -1;
            else if (keepQ > 3) keepQ = 3;
            int batchSz = Math.Max(0, (int?)data["batchSize"] ?? 0);
            int keepRef = mode == "codex" ? 0 : Math.Min(24, Math.Max(0, (int?)data["keepRefineTo"] ?? 0));
            bool keepUp = mode != "codex" && (((bool?)data["keepUpgrade"] ?? false) || keepRef > 0 || ((int?)data["keepUpgradeTo"] ?? 0) > 0);
            if (!keepUp) keepRef = 0;
            int keepRefMax = keepUp && keepRef > 0 ? Math.Max(0, (int?)data["keepRefineMaxClicks"] ?? 0) : 0;
            var dismantleLevels = new Dictionary<int, int>();
            string dismantleTier = "";
            if (mode != "codex" && keepQ >= 0)
            {
                dismantleTier = (string)data["dismantleTier"] ?? "";
                var dObj = data["dismantleLevels"] as JObject;
                if (dObj != null)
                {
                    foreach (var prop in dObj.Properties())
                    {
                        int grade;
                        if (int.TryParse(prop.Name, out grade) && grade >= 1 && grade <= 4)
                        {
                            int lv = (int?)prop.Value ?? 0;
                            if (lv < 0) lv = 0;
                            if (lv > 9) lv = 9;
                            dismantleLevels[grade] = lv;
                        }
                    }
                }
            }
            var list = new List<CraftItem>();
            var items = data["items"] as JArray;
            if (items != null)
                foreach (var token in items)
                {
                    var item = token as JObject;
                    if (item == null) continue;
                    int id = (int?)item["recipeId"] ?? 0, want = (int?)item["crafts"] ?? (int?)item["targetKept"] ?? 0;
                    if (id <= 0 || want <= 0) continue;
                    var row = list.FirstOrDefault(r => r.RecipeId == id);
                    if (row != null) { row.Want += want; continue; }
                    int made = 0, kept = 0;
                    if (same && old.ContainsKey(id)) { made = old[id]; kept = oldKept.ContainsKey(id) ? oldKept[id] : (keepQ < 0 ? made : 0); }
                    else if (saved && craftSavedMade.ContainsKey(id)) { made = craftSavedMade[id]; kept = craftSavedKept.ContainsKey(id) ? craftSavedKept[id] : (keepQ < 0 ? made : 0); }
                    var add = new CraftItem { RecipeId = id, Name = (string)item["name"] ?? ("配方 " + id), Want = want, Made = made, Kept = keepQ < 0 ? made : kept };
                    var targets = item["targets"] as JArray;
                    if (mode == "codex" && targets != null)
                        add.Targets = targets.OfType<JObject>().Select(t => new CraftTarget { Book = (int?)t["book"] ?? 0, Prob = (double?)t["prob"] ?? 0, Name = (string)t["name"] ?? "" }).Where(t => t.Book > 0).ToList();
                    if (mode == "codex" && (add.Targets == null || add.Targets.Count == 0)) continue;   // 补图鉴没写缺哪几件：不做，免得一直做到上限
                    list.Add(add);
                }
            craftItems = list;
            craftPlanMode = mode;
            craftKeepQuality = keepQ;
            craftBatchSize = batchSz;
            craftKeepUpgrade = keepUp;
            craftKeepRefineTo = keepRef;
            craftKeepRefineMaxClicks = keepRefMax;
            craftDismantleLevels = dismantleLevels;
            craftDismantleTier = dismantleTier;
            if (!same && craftPlanCreatedAt != "")
            {
                string dText = CraftDismantleSummary();
                string upText = keepUp ? (keepRef > 0 ? "，保留强化满并精炼到 " + keepRef + " 分" + (keepRefMax > 0 ? "（单件上限 " + keepRefMax + " 次）" : "") : "，保留强化满") : "";
                CraftLog("终端同步了新的装备制作计划（" + list.Count + " 个配方" + (keepQ >= 0 ? "，保留门槛：" + CraftQualityName(keepQ) + (dText != "" ? "，分解档位：" + dText : "") : "") + upText + (batchSz > 0 ? "，单次 " + batchSz + " 个" : "") + "），已做数从 0 算");
            }
            if (!same) craftConfirm = false;
            craftPlanCreatedAt = created;
            craftPlanError = "";
            craftPlanWrite = stamp;   // 解析成功后才记
            if (!same && !craftRunning) { craftMessage = ""; craftLevel = 0; }
            nextCraftStatus = 0f;
        }
        catch (Exception error) { craftPlanError = "读 craft-plan.json 失败：" + error.Message; }
    }

    void WriteCraftStatus()
    {
        if (craftStatusPath == null) return;
        try
        {
            // 计划没成功读进来（启动时还没读 / 读失败）：planCreatedAt 和 items 照读回的原样写回，不覆盖成空
            bool planLoaded = craftPlanCreatedAt != "";
            var items = new JArray();
            if (planLoaded)
                foreach (var item in craftItems)
                {
                    var row = J("recipeId", item.RecipeId, "name", item.Name, "want", item.Want, "made", item.Made, "kept", item.Kept);
                    if (item.Targets != null) { row["targets"] = item.Targets.Count; row["left"] = new JArray(CraftMissing(item, false).Select(t => t.Name).ToArray()); }
                    if (item.Note != "") row["note"] = item.Note;
                    items.Add(row);
                }
            else
                items = (JArray)craftSavedItems.DeepClone();
            string plan = planLoaded ? craftPlanCreatedAt : craftSavedPlan;
            // 周任务记录：只按本机时间删两周以前的键（不调游戏的周重置函数）
            var weekly = new JObject();
            foreach (var pair in craftWeekMade)
                if (!CraftWeekKeyOld(pair.Key)) weekly[pair.Key] = J("start", pair.Value.Start, "did", pair.Value.Did);
            // 待核对时状态 message 也带上（终端只显示 message）
            string message = craftPending != "" && !craftRunning ? "待核对：" + craftPending + (craftMessage == "" ? "" : "｜" + craftMessage) : craftMessage;
            var dLevels = new JObject();
            foreach (var pair in craftDismantleLevels) dLevels[pair.Key.ToString()] = pair.Value;
            var data = J("kind", "craft-status", "at", DateTime.UtcNow.ToString("o"), "planCreatedAt", plan == "" ? null : plan, "mode", craftPlanMode,
                "keepQuality", craftKeepQuality, "batchSize", craftBatchSize, "keepUpgrade", craftKeepUpgrade, "keepRefineTo", craftKeepRefineTo, "keepRefineMaxClicks", craftKeepRefineMaxClicks,
                "dismantleTier", craftDismantleTier, "dismantleLevels", dLevels,
                "running", craftRunning, "message", message, "level", craftPending != "" ? Math.Max(craftLevel, 1) : craftLevel, "block", craftRunning ? "" : CraftStartBlock(),
                "pending", craftPending == "" ? null : craftPending, "weekly", weekly, "inflight", craftInflight,
                "assistant", AssistantVersion, "items", items, "log", new JArray(craftRecent.ToArray()));
            WriteAtomic(craftStatusPath, data.ToString());
            if (planLoaded)
            {
                craftSavedPlan = craftPlanCreatedAt;
                craftSavedItems = (JArray)items.DeepClone();
                craftSavedMade.Clear();
                craftSavedKept.Clear();
                foreach (var item in craftItems) { craftSavedMade[item.RecipeId] = item.Made; craftSavedKept[item.RecipeId] = item.Kept; }
            }
        }
        catch (Exception error) { log.LogWarning("写 craft-status.json 失败：" + error.Message); }
    }

    // 读计划 3 秒一次；写状态运行中 1 秒一次、平时 5 秒一次
    void EnsureCraftTicker()
    {
        if (craftTickerOn) return;
        try { StartCoroutine(CraftTicker()); craftTickerOn = true; }
        catch (Exception error) { log.LogWarning("制作装备状态轮询没启动：" + error.Message); }
    }

    IEnumerator CraftTicker()
    {
        while (true)
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                if (now >= nextCraftPlanRead) { nextCraftPlanRead = now + 3f; LoadCraftPlan(false); }
                if (now >= nextCraftStatus) { nextCraftStatus = now + (craftRunning ? 1f : 5f); WriteCraftStatus(); }
                // 一键日常中途停下 / 出错时制作那一项的 IEnumerator 不会走到复位那一行：没人在制作就复位提示旁观
                // 跑商 / 跑图也用这套旁观（craftNotices、craftPaidPopup），它在跑时不能清（清了付费检查就失效）
                if (craftWatch && !craftRunning && !tradeRunning && !(dailyRunning && dailyCurrent != null && dailyCurrent.Id == "craftweekly"))
                {
                    craftWatch = false;
                    lock (craftNotices) craftNotices.Clear();
                }
            }
            catch { }
            yield return new WaitForSecondsRealtime(0.25f);
        }
    }

    // 一键日常 / 一键升级 / 战斗等别的阻塞（不算按锻造清单制作自己）
    string CraftOtherBlock()
    {
        string block = DailyBlock();
        if (block == CraftPlanBlockText) block = "";
        if (block == "" && dailyRunning) block = "一键日常正在进行";
        return block;
    }

    // 现在能不能开始（F10 每秒算一次）
    string CraftStartBlock()
    {
        if (craftHook != "") return craftHook;
        if (craftPending != "") return "上次制作待核对：在游戏里看一眼背包 / 制作界面，确认后点「已核对，继续」";
        if (craftItems.Count == 0) return craftPlanError != "" ? craftPlanError : "还没有锻造清单";
        if (CraftCodex && CraftBook(false).Count == 0) return "还没读到珍藏集记录：进主界面等一分钟";
        if (craftItems.All(CraftDone)) return CraftCodex ? "清单里缺的都集齐了，或做到上限了" : "锻造清单做完了";
        string block = CraftOtherBlock();
        if (block != "") return block;
        block = CraftFieldBlock();
        if (block != "") return block;
        if (CraftBatchBusy()) return "游戏正在批量制作";
        TalentSkillTable skill;
        if (CraftChar(out skill) == null) return "没有带锻造天赋的角色";
        return "";
    }

    void CraftPlanStart()
    {
        if (craftRunning) return;
        LoadCraftPlan(true);
        string block = CraftStartBlock();
        if (block != "") { craftMessage = "没开始：" + block; craftLevel = 1; CraftLog(craftMessage); nextCraftStatus = 0f; return; }
        // 阻塞检查之后再看在途（一键日常里的制作正在途时会被上面的阻塞挡住，不会被误转成待核对）
        CraftInflightToPending();
        if (craftPending != "") { craftMessage = "没开始：上次制作待核对"; craftLevel = 1; CraftLog(craftMessage); nextCraftStatus = 0f; return; }
        craftRunning = true;
        craftStopAsked = false;
        craftWatch = false;
        lock (craftNotices) craftNotices.Clear();
        craftMessage = "进行中…";
        craftLevel = 0;
        nextCraftStatus = 0f;
        craftConfirm = false;
        foreach (var i in craftItems) i.Note = "";
        CraftLog((CraftCodex ? "开始补装备图鉴：" : "开始按锻造清单制作：") + craftItems.Count(i => !CraftDone(i)) + " 个配方还没做完（计划同步于 " + CraftWhen(craftPlanCreatedAt) + "）");
        StartCoroutine(CraftRun(CraftPlanDriver()));
    }

    void CraftPlanStop()
    {
        if (!craftRunning || craftStopAsked) return;
        craftStopAsked = true;
        CraftLog("玩家要求停止：" + (CraftBatchBusy() ? "等游戏把这一批做完就停" : "做完当前这一步就停"));
    }

    // F10「已核对，继续」：玩家看过游戏背包 / 任务后清掉待核对（已做数不改，有出入请在终端重新同步清单）
    void CraftPendingClear()
    {
        if (craftPending == "" || craftRunning) return;
        CraftLog("玩家已核对，清掉待核对：" + craftPending);
        craftPending = "";
        if (craftMessage.StartsWith("停在") || craftMessage.StartsWith("出错")) craftLevel = Math.Min(craftLevel, 1);
        nextCraftStatus = 0f;
        nextCraftBlock = 0f;
        WriteCraftStatus();
    }

    static string CraftWhen(string iso)
    {
        DateTime at;
        if (DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.RoundtripKind, out at)) return at.ToLocalTime().ToString("MM-dd HH:mm");
        return iso == "" ? "未知" : iso;
    }

    // 展开嵌套的 IEnumerator（与 DailyDriver 同一做法），任何异常都接住并结束这一轮
    IEnumerator CraftRun(IEnumerator body)
    {
        var stack = new Stack<IEnumerator>();
        stack.Push(body);
        while (stack.Count > 0)
        {
            var top = stack.Peek();
            bool more;
            try { more = top.MoveNext(); }
            catch (Exception error)
            {
                var inner = error.InnerException ?? error;
                log.LogError(inner);
                craftWatch = false;
                CraftEnd("出错停下：" + inner.Message, 2);
                yield break;
            }
            if (!more) { stack.Pop(); continue; }
            var nested = top.Current as IEnumerator;
            if (nested != null) { stack.Push(nested); continue; }
            yield return top.Current;
            if (!gameReady)
            {
                // 断线（NetLost.cs）：当场停，不关界面；做到一半的那一批转成「待核对」
                craftWatch = false;
                CraftInflightToPending();
                CraftEnd("停下：" + NetWhy() + (craftPending == "" ? "" : "；做到一半的那一批要核对"), 2);
                yield break;
            }
        }
        if (craftRunning) CraftEnd("已结束", 0);
    }

    void CraftEnd(string message, int level)
    {
        CraftAnimSkipRestore();
        if (opsMode == 0 && opsWaiting) { opsWaiting = false; opsReply = null; }
        craftRunning = false;
        craftStopAsked = false;
        craftMessage = message;
        craftLevel = level;
        CraftLog(message);
        nextCraftStatus = 0f;
        WriteCraftStatus();
    }

    int CraftDismantleGoal(EquipmentTable table)
    {
        if (table == null || table.PrivateUniqueCharId != 0) return 0;
        int goal;
        if (!craftDismantleLevels.TryGetValue(table.Grade, out goal) || goal <= 0) return 0;
        int max = table.MaxLevel > 0 ? table.MaxLevel : 9;
        return Math.Min(goal, max);
    }

    string CraftDismantleSummary()
    {
        if (craftDismantleLevels == null || craftDismantleLevels.Count == 0) return "";
        var order = new int[] { 4, 3, 2, 1 };
        var labels = new string[] { "UR", "SR", "R", "N" };
        var parts = new List<string>();
        for (int i = 0; i < order.Length; i++)
        {
            int lv;
            if (craftDismantleLevels.TryGetValue(order[i], out lv)) parts.Add(labels[i] + " +" + lv);
        }
        if (parts.Count == 0) return "";
        return (craftDismantleTier != "" ? craftDismantleTier + "：" : "") + string.Join(" / ", parts.ToArray());
    }

    // 分解前把新搓的低品质装备按标准档位强化到 goal 级；遇到缺金币/强化粉/报错/弹窗/停止时设 GlobalStop 并立刻返回，绝不误分未强化的装备
    IEnumerator CraftUpgradeForBreak(CraftCtx ctx, EquipDBInfo item, EquipmentTable table, int goal, CraftResult res)
    {
        res.Ok = false;
        res.GlobalStop = false;
        res.Why = "";
        if (item == null || table == null) { res.GlobalStop = true; res.Why = "读不到要强化分解的新搓装备信息"; yield break; }
        if (opsMode != 0) { res.GlobalStop = true; res.Why = "一键升级 / 分解正在运行，无法强化分解"; yield break; }
        int maxLv = table.MaxLevel > 0 ? table.MaxLevel : 9;
        goal = Math.Min(goal, maxLv);
        if (item.BaseInfo.Level >= goal) { res.Ok = true; yield break; }
        long inst = item.InvenIndex;
        string itemName = NameOf(item);
        if (string.IsNullOrEmpty(itemName)) itemName = "#" + inst;
        int requests = 0;
        while (item != null && item.BaseInfo.Level < goal)
        {
            if (!gameReady) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = NetWhy(); yield break; }
            if (craftStopAsked) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "已停止（玩家点了停止）"; yield break; }
            if (ConfirmPopup() != null) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "强化分解前游戏里有提示窗，先看一眼关掉"; yield break; }
            if (requests >= 20)
            {
                opsWaiting = false;
                opsReply = null;
                res.GlobalStop = true;
                res.Why = "「" + itemName + "」强化到 +" + goal + " 请求次数超过 20 次，已停止（未分解低品质装备）";
                yield break;
            }
            string lack;
            bool stop;
            int tries = UpgradeTries(item, table, out lack, out stop);
            if (tries <= 0)
            {
                opsWaiting = false;
                opsReply = null;
                res.GlobalStop = true;
                res.Why = "缺" + (string.IsNullOrEmpty(lack) ? "金币 / 强化粉" : lack) + "，无法强化到 +" + goal + " 再分解，已停止（未分解低品质装备）";
                yield break;
            }
            requests++;
            OpsSend("upgrade", inst);
            try
            {
                var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
                OpsMethod(mgr, "ὤὧὪὮὩὧὡὨὣὦὣ", 8).Invoke(null, new object[] { inst, goal, tries, false, 0, true, null, true });
            }
            catch (Exception error)
            {
                opsWaiting = false;
                opsReply = null;
                res.GlobalStop = true;
                res.Why = "发出强化请求失败（" + itemName + "）：" + (error.InnerException ?? error).Message + "，已停止（未分解低品质装备）";
                yield break;
            }
            float start = Time.realtimeSinceStartup;
            while (opsReply == null)
            {
                if (!gameReady) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = NetWhy(); yield break; }
                if (craftStopAsked) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "已停止（玩家点了停止）"; yield break; }
                if (ConfirmPopup() != null) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "强化分解时游戏弹了提示窗，已停止（未分解低品质装备）"; yield break; }
                if (Time.realtimeSinceStartup - start > 15f)
                {
                    opsWaiting = false;
                    opsReply = null;
                    res.GlobalStop = true;
                    res.Why = "等待「" + itemName + "」强化回应超时（15 秒），已停止（未分解低品质装备）";
                    yield break;
                }
                yield return null;
            }
            var reply = opsReply;
            opsWaiting = false;
            opsReply = null;
            if (reply.Error != 0)
            {
                res.GlobalStop = true;
                res.Why = "服务器拒绝了强化请求（错误 " + reply.Error + "，" + itemName + "），已停止（未分解低品质装备）";
                yield break;
            }
            if (reply.Result == Define_EquipUpgradeResultType.UpgradeStopNotEnough || reply.LackStop)
            {
                string replyLack = reply.Lack.Count > 0 ? string.Join("、", reply.Lack.ToArray()) : "金币 / 强化粉";
                res.GlobalStop = true;
                res.Why = "缺" + replyLack + "，无法强化到 +" + goal + " 再分解，已停止（未分解低品质装备）";
                yield break;
            }
            item = FindEquip(inst);
            if (item == null)
            {
                res.GlobalStop = true;
                res.Why = "强化后找不到装备「" + itemName + "」，已停止（未分解低品质装备）";
                yield break;
            }
            table = CraftEquipTable(item.BaseInfo.Id) ?? table;
        }
        res.Ok = item != null && item.BaseInfo.Level >= goal;
        if (!res.Ok)
        {
            res.GlobalStop = true;
            res.Why = "「" + itemName + "」没能强化到 +" + goal + "，已停止（未分解低品质装备）";
        }
    }

    // 把已强化满的保留新搓装备精炼到 target 分（目标必须高于当前分且 <= 24，避免服务器断线）；
    // maxClicks > 0 时单件最多精炼 maxClicks 次，达到上限仍未达标则停在当前最高分、不中断整轮制作；缺材料/报错/弹窗/停止时设 GlobalStop 停下
    IEnumerator CraftRefineKeep(CraftCtx ctx, EquipDBInfo item, EquipmentTable table, int target, int maxClicks, CraftResult res)
    {
        res.Ok = false;
        res.GlobalStop = false;
        res.Why = "";
        if (item == null || table == null) { res.GlobalStop = true; res.Why = "读不到要精炼的新搓装备信息"; yield break; }
        if (opsMode != 0) { res.GlobalStop = true; res.Why = "一键升级 / 精炼 / 分解正在运行，无法精炼"; yield break; }
        if (target <= 0 || target > 24 || table.IsMonsterHunt != 0) { res.Ok = true; yield break; }
        int maxLv = table.MaxLevel > 0 ? table.MaxLevel : 9;
        if (item.BaseInfo.Level < maxLv) { res.GlobalStop = true; res.Why = "装备未强化满（+" + item.BaseInfo.Level + " / +" + maxLv + "），无法精炼"; yield break; }
        if (RefineScore(item) >= target) { res.Ok = true; yield break; }
        long inst = item.InvenIndex;
        string itemName = NameOf(item);
        if (string.IsNullOrEmpty(itemName)) itemName = "#" + inst;
        int requests = 0;
        int spentClicks = 0;
        int maxReqs = maxClicks > 0 ? Math.Max(30, (maxClicks + 999) / 1000 + 5) : 200;
        while (item != null && RefineScore(item) < target)
        {
            if (!gameReady) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = NetWhy(); yield break; }
            if (craftStopAsked) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "已停止（玩家点了停止）"; yield break; }
            if (ConfirmPopup() != null) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "精炼保留装备前游戏里有提示窗，先看一眼关掉"; yield break; }
            if (maxClicks > 0 && spentClicks >= maxClicks)
            {
                CraftSay(ctx, "「" + itemName + "」已达单件精炼上限 " + maxClicks + " 次（当前 " + RefineScore(item) + " 分），停止精炼该件");
                res.Ok = true;
                yield break;
            }
            if (requests >= maxReqs)
            {
                CraftSay(ctx, "「" + itemName + "」精炼请求已达保护上限（当前 " + RefineScore(item) + " 分），停止精炼该件");
                res.Ok = true;
                yield break;
            }
            string lack;
            int clicks = SmeltTries(table, out lack);
            if (maxClicks > 0) clicks = Math.Min(clicks, maxClicks - spentClicks);
            if (clicks <= 0)
            {
                opsWaiting = false; opsReply = null;
                res.GlobalStop = true;
                res.Why = "缺" + (string.IsNullOrEmpty(lack) ? "精炼水晶 / 金币" : lack) + "，无法精炼到 " + target + " 分，已停止";
                yield break;
            }
            requests++;
            spentClicks += clicks;
            OpsSend("smelt", inst);
            try
            {
                var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
                OpsMethod(mgr, "ὮὪὨὯὮὭὡὠὮὯὮ", 3).Invoke(null, new object[] { inst, clicks, target });
            }
            catch (Exception error)
            {
                opsWaiting = false; opsReply = null;
                res.GlobalStop = true;
                res.Why = "发出精炼请求失败（" + itemName + "）：" + (error.InnerException ?? error).Message;
                yield break;
            }
            float start = Time.realtimeSinceStartup;
            while (opsReply == null)
            {
                if (!gameReady) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = NetWhy(); yield break; }
                if (craftStopAsked) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "已停止（玩家点了停止）"; yield break; }
                if (ConfirmPopup() != null) { opsWaiting = false; opsReply = null; res.GlobalStop = true; res.Why = "精炼保留装备时游戏弹了提示窗，已停止"; yield break; }
                if (Time.realtimeSinceStartup - start > 15f)
                {
                    opsWaiting = false; opsReply = null;
                    res.GlobalStop = true;
                    res.Why = "等待「" + itemName + "」精炼回应超时（15 秒），已停止";
                    yield break;
                }
                yield return null;
            }
            var reply = opsReply;
            opsWaiting = false;
            opsReply = null;
            if (reply.Error != 0)
            {
                res.GlobalStop = true;
                res.Why = "服务器拒绝了精炼请求（错误 " + reply.Error + "，" + itemName + "），已停止";
                yield break;
            }
            if (reply.LackStop)
            {
                string replyLack = reply.Lack.Count > 0 ? string.Join("、", reply.Lack.ToArray()) : "精炼水晶 / 金币";
                res.GlobalStop = true;
                res.Why = "缺" + replyLack + "，无法精炼到 " + target + " 分，已停止";
                yield break;
            }
            item = FindEquip(inst);
            if (item == null) { res.GlobalStop = true; res.Why = "精炼后找不到装备「" + itemName + "」，已停止"; yield break; }
            table = CraftEquipTable(item.BaseInfo.Id) ?? table;
        }
        res.Ok = item != null && RefineScore(item) >= target;
        if (!res.Ok) { res.GlobalStop = true; res.Why = "「" + itemName + "」没能精炼到 " + target + " 分，已停止"; }
    }

    // 每批做完按保留门槛统计新搓装备：保留下来的按 keepUpgrade 强化满（并按 keepRefineTo 精炼），低于门槛且未上锁/未穿戴的新搓装备先按标准档位强化再自动分解腾出背包
    IEnumerator CraftFilterAndBreak(CraftCtx ctx, CraftItem item, HashSet<long> beforeGear, CraftResult outRes)
    {
        outRes.Ok = true;
        outRes.GlobalStop = false;
        outRes.Why = "";
        if (CraftCodex || (craftKeepQuality < 0 && !craftKeepUpgrade && craftKeepRefineTo <= 0))
        {
            item.Kept = item.Made;
            WriteCraftStatus();
            yield break;
        }
        var added = AllGear().Where(g => g != null && !beforeGear.Contains(g.InvenIndex)).ToList();
        int keptNow = 0;
        var keptItems = new List<EquipDBInfo>();
        var keptTables = new List<EquipmentTable>();
        var toBreakItems = new List<EquipDBInfo>();
        var toBreakTables = new List<EquipmentTable>();
        foreach (var g in added)
        {
            var table = g.BaseInfo == null ? null : CraftEquipTable(g.BaseInfo.Id);
            if (craftKeepQuality < 0 || table == null || table.PrivateUniqueCharId != 0 || table.QualityType >= craftKeepQuality)
            {
                keptNow++;
                if (table != null) { keptItems.Add(g); keptTables.Add(table); }
            }
            else if (g.LockFlag == 0 && g.KeepFlag != 1 && g.UseChar == 0)
            {
                toBreakItems.Add(g);
                toBreakTables.Add(table);
            }
            else
            {
                CraftSay(ctx, "保留了低于门槛但已上锁/穿戴中的新装备：" + g.InvenIndex);
            }
        }
        if (craftKeepQuality >= 0) item.Kept += keptNow;
        else item.Kept = item.Made;
        WriteCraftStatus();
        // 保留下来的新搓装备：若开启了强化满（默认强化一定拉满 MaxLevel），可选继续精炼到 keepRefineTo 分
        int keptUpgraded = 0, keptRefined = 0;
        if ((craftKeepUpgrade || craftKeepRefineTo > 0) && keptItems.Count > 0)
        {
            for (int idx = 0; idx < keptItems.Count; idx++)
            {
                var targetItem = FindEquip(keptItems[idx].InvenIndex) ?? keptItems[idx];
                var targetTable = keptTables[idx];
                int maxLv = targetTable.MaxLevel > 0 ? targetTable.MaxLevel : 9;
                if (targetItem.BaseInfo.Level < maxLv)
                {
                    craftMessage = "强化保留装备 " + item.Name + "（" + (idx + 1) + " / " + keptItems.Count + " → +" + maxLv + "）";
                    var upRes = new CraftResult();
                    yield return CraftUpgradeForBreak(ctx, targetItem, targetTable, maxLv, upRes);
                    if (!upRes.Ok)
                    {
                        outRes.Ok = false;
                        outRes.GlobalStop = true;
                        outRes.Why = upRes.Why;
                        yield break;
                    }
                    keptUpgraded++;
                    targetItem = FindEquip(targetItem.InvenIndex) ?? targetItem;
                }
                if (craftKeepRefineTo > 0 && targetTable.IsMonsterHunt == 0 && RefineScore(targetItem) < craftKeepRefineTo)
                {
                    craftMessage = "精炼保留装备 " + item.Name + "（" + (idx + 1) + " / " + keptItems.Count + " → " + craftKeepRefineTo + " 分）";
                    var refRes = new CraftResult();
                    yield return CraftRefineKeep(ctx, targetItem, targetTable, craftKeepRefineTo, craftKeepRefineMaxClicks, refRes);
                    if (!refRes.Ok)
                    {
                        outRes.Ok = false;
                        outRes.GlobalStop = true;
                        outRes.Why = refRes.Why;
                        yield break;
                    }
                    keptRefined++;
                }
            }
        }
        if (toBreakItems.Count == 0)
        {
            var notes = new List<string>();
            if (keptUpgraded > 0) notes.Add("强化满 " + keptUpgraded + " 件");
            if (keptRefined > 0) notes.Add("精炼到 " + craftKeepRefineTo + " 分 " + keptRefined + " 件");
            string upNote = notes.Count > 0 ? "（" + string.Join("、", notes.ToArray()) + "）" : "";
            CraftSay(ctx, item.Name + " 本批新增 " + added.Count + " 件：保留 " + keptNow + " 件" + upNote + (craftKeepQuality >= 0 ? "，无需分解，累计达标 " + item.Kept + " / " + item.Want : "") + "（已搓 " + item.Made + " 次）");
            yield break;
        }
        // 分解前逐件按 dismantleLevels 强化到目标档位
        var upgradedGoals = new List<int>();
        for (int idx = 0; idx < toBreakItems.Count; idx++)
        {
            var targetItem = FindEquip(toBreakItems[idx].InvenIndex) ?? toBreakItems[idx];
            var targetTable = toBreakTables[idx];
            int goal = CraftDismantleGoal(targetTable);
            if (goal <= 0 || targetItem.BaseInfo.Level >= goal) continue;
            craftMessage = "分解前强化 " + item.Name + "（" + (idx + 1) + " / " + toBreakItems.Count + " → +" + goal + "）";
            var upRes = new CraftResult();
            yield return CraftUpgradeForBreak(ctx, targetItem, targetTable, goal, upRes);
            if (!upRes.Ok)
            {
                outRes.Ok = false;
                outRes.GlobalStop = true;
                outRes.Why = upRes.Why;
                yield break;
            }
            if (!upgradedGoals.Contains(goal)) upgradedGoals.Add(goal);
        }
        var toBreak = toBreakItems.Select(g => g.InvenIndex).ToList();
        int brokeTotal = 0;
        for (int offset = 0; offset < toBreak.Count; offset += 100)
        {
            if (!gameReady) { outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = NetWhy(); yield break; }
            if (craftStopAsked) { outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = "已停止（玩家点了停止）"; yield break; }
            if (ConfirmPopup() != null) { outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = "自动分解前游戏里有提示窗，先看一眼关掉"; yield break; }
            var batch = toBreak.Skip(offset).Take(100).ToList();
            lock (craftNotices) craftNotices.Clear();
            craftPaidPopup = false;
            craftWatch = true;
            try
            {
                var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
                meltSelfSend = true;
                try { OpsMethod(mgr, "ὨὨὡὪὠὩὮὢὠὡὣ", 1).Invoke(null, new object[] { batch }); }
                finally { meltSelfSend = false; }
            }
            catch (Exception error)
            {
                craftWatch = false;
                outRes.Ok = false;
                outRes.Why = "发出自动分解请求失败：" + (error.InnerException ?? error).Message;
                yield break;
            }
            var waitSet = new HashSet<long>(batch);
            float start = Time.realtimeSinceStartup;
            bool cleared = false;
            while (Time.realtimeSinceStartup - start < 15f)
            {
                if (!gameReady) { craftWatch = false; outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = NetWhy(); yield break; }
                if (craftStopAsked) { craftWatch = false; outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = "已停止（玩家点了停止）"; yield break; }
                if (craftPaidPopup) { craftWatch = false; outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = "自动分解时弹出了带钻石 / 付费货币的确认窗，立即停下"; yield break; }
                if (ConfirmPopup() != null) { craftWatch = false; outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = "自动分解时游戏弹了提示窗：" + (CraftNoticeText() == "" ? "请看游戏界面" : CraftNoticeText()); yield break; }
                if (CraftErrorPopupSeen()) { craftWatch = false; outRes.Ok = false; outRes.GlobalStop = true; outRes.Why = "自动分解时游戏弹了错误窗：" + CraftNoticeText(); yield break; }
                var still = AllGear().Any(g => g != null && waitSet.Contains(g.InvenIndex));
                if (!still) { cleared = true; break; }
                yield return new WaitForSecondsRealtime(0.15f);
            }
            craftWatch = false;
            if (!cleared)
            {
                string notice = CraftNoticeText();
                outRes.Ok = false;
                outRes.Why = "自动分解等待超时（15 秒），还有新搓装备没消失" + (notice == "" ? "" : "：" + notice);
                yield break;
            }
            brokeTotal += batch.Count;
            yield return new WaitForSecondsRealtime(0.2f);
        }
        string upText = upgradedGoals.Count > 0 ? "强化到 " + string.Join("/", upgradedGoals.Select(lv => "+" + lv).ToArray()) + " 后" : "";
        CraftSay(ctx, item.Name + " 本批新增 " + added.Count + " 件：保留 " + keptNow + " 件，" + upText + "自动分解 " + brokeTotal + " 件，累计达标 " + item.Kept + " / " + item.Want + "（已搓 " + item.Made + " 次）");
    }

    IEnumerator CraftPlanDriver()
    {
        TalentSkillTable skill;
        var who = CraftChar(out skill);
        var ctx = new CraftCtx { Char = who };
        int limit = CraftBatchLimit(skill);
        string stop = "";
        bool codex = CraftCodex;
        int level = 0, total = 0, found = 0, skipped = 0;
        yield return CraftOpenSelect(ctx);
        if (ctx.Fail != "") { yield return CraftCloseAll(ctx); CraftEnd("没开始：" + ctx.Fail, 2); yield break; }
        if (ctx.Char != null && who != null && ctx.Char.InvenIndex != who.InvenIndex) CraftLog("游戏选的锻造角色和助手算的不同，按游戏的（天赋 " + ctx.Char.TalentLevel + " 级）");
        who = ctx.Char ?? who;
        foreach (var item in craftItems.ToList())
        {
            if (CraftDone(item)) continue;
            var recipe = CraftRecipe(item.RecipeId);
            string name = item.Name != "" || recipe == null ? item.Name : CraftName(recipe);
            string bad = recipe == null ? "游戏里找不到配方 " + item.RecipeId : CraftPaid(recipe) ? "这个配方要钻石 / 付费货币，不做" : "";
            int badLevel = 2;
            if (bad == "" && who != null && who.TalentLevel < recipe.TalentLevel) { bad = "锻造天赋等级不够（要" + TradeTalent.LevelName(recipe.TalentLevel) + "，现在" + TradeTalent.LevelName(who.TalentLevel) + "）"; badLevel = 1; }
            if (bad != "")
            {
                // 补图鉴或锻造天赋等级不够：跳过做下一个；配方找不到或要付费货币时照旧停下
                if (codex || badLevel == 1) { CraftSkip(item, name, bad); skipped++; continue; }
                stop = "停在 " + name + "：" + bad; level = badLevel; break;
            }
            int catalyst = CraftCatalyst(skill, recipe);
            while (!CraftDone(item))
            {
                if (craftStopAsked) { stop = "已停止（玩家点了停止）"; level = 0; break; }
                string block = CraftOtherBlock();
                if (block == "") { block = CraftFieldBlock(); }
                if (block != "") { stop = "停在 " + name + "：" + block; level = 1; break; }
                long potion = TradeCrystal();
                if (catalyst > 0 && potion >= 0 && potion < catalyst) { stop = "停在 " + name + "：天赋神药不够（每件要 " + catalyst + "，现在 " + potion + "）"; level = 1; break; }
                int free = CraftFreeSlots();
                if (free < 1) { stop = "停在 " + name + "：背包装备格满了"; level = 1; break; }
                var missing = codex ? CraftMissing(item, true) : null;
                // 图鉴读不出来（空的）就没法知道集没集齐，不接着做：每个账号都收录过装备，不会真的是 0 件
                if (codex && CraftBook(false).Count == 0) { stop = "停在 " + name + "：读不到装备图鉴，没法判断集齐没有"; level = 2; break; }
                int batchCap = craftBatchSize > 0 ? Math.Min(limit, craftBatchSize) : limit;
                int wantBatch;
                if (craftKeepQuality >= 0 && !codex) wantBatch = Math.Min(batchCap, free);
                else wantBatch = Math.Min(Math.Min(item.Want - item.Made, batchCap), free);
                if (catalyst > 0 && potion >= 0) wantBatch = (int)Math.Min(wantBatch, potion / catalyst);
                if (codex) wantBatch = Math.Min(wantBatch, CraftCodexStep(missing));
                string lack;
                int byMaterial = CraftByMaterials(recipe, wantBatch, out lack);
                int count = Math.Min(wantBatch, byMaterial);
                if (byMaterial < wantBatch)
                {
                    if (craftAutoAlchemyReady)
                    {
                        craftMessage = "正在检查自动炼金：" + name + "（目标 " + wantBatch + " 件）";
                        yield return CraftOpenRecipe(ctx, recipe);
                        if (ctx.Fail != "") { stop = "停在 " + name + "：" + ctx.Fail; level = 2; break; }
                        var makingUi = CraftUi<EquipmentMakingUI>(true);
                        var alRes = new CraftResult();
                        yield return CraftTryAutoAlchemy(ctx, makingUi, recipe, wantBatch, catalyst, alRes);
                        if (alRes.GlobalStop) { stop = "停在 " + name + "：" + alRes.Why; level = 1; break; }
                        if (alRes.Ok)
                        {
                            count = wantBatch;
                        }
                        else if (wantBatch > 1 && byMaterial < 1)
                        {
                            var alOne = new CraftResult();
                            yield return CraftTryAutoAlchemy(ctx, makingUi, recipe, 1, catalyst, alOne);
                            if (alOne.GlobalStop) { stop = "停在 " + name + "：" + alOne.Why; level = 1; break; }
                            if (alOne.Ok) count = 1;
                            else
                            {
                                CraftSkip(item, name, alOne.Why != "" ? alOne.Why : "缺 " + lack);
                                skipped++;
                                break;
                            }
                        }
                        else if (byMaterial < 1)
                        {
                            CraftSkip(item, name, alRes.Why != "" ? alRes.Why : "缺 " + lack);
                            skipped++;
                            break;
                        }
                        else
                        {
                            // 现成材料够做 byMaterial 件但自动炼金补不满 wantBatch 件：先把现成能做的做了，下一轮再试 1 件炼金
                            count = byMaterial;
                            CraftLog(name + " 自动炼金补不满 " + wantBatch + " 件（" + alRes.Why + "），先做现成 " + count + " 件");
                        }
                    }
                    else if (byMaterial < 1)
                    {
                        CraftSkip(item, name, "缺 " + lack);
                        skipped++;
                        break;
                    }
                }
                craftMessage = "正在做 " + name + "（" + (codex ? "已做 " + item.Made + "，最多 " + item.Want + "，还缺 " + CraftNames(missing) : craftKeepQuality >= 0 ? "达标 " + item.Kept + " / " + item.Want + "，已搓 " + item.Made + " 次" : item.Made + " / " + item.Want) + "，这次 " + count + " 件）";
                yield return CraftOpenRecipe(ctx, recipe);
                if (ctx.Fail != "") { stop = "停在 " + name + "：" + ctx.Fail; level = 2; break; }
                var beforeGear = new HashSet<long>(AllGear().Where(g => g != null).Select(g => g.InvenIndex));
                var res = new CraftResult();
                var row = item;
                ctx.OnMade = n => { row.Made += n; if (craftKeepQuality < 0 || codex) row.Kept = row.Made; WriteCraftStatus(); };   // 拿到件数就记已做数并写盘（CraftOnce 里、清在途之前），重开游戏接着做
                yield return CraftOnce(ctx, recipe, count, res);
                ctx.OnMade = null;
                total += res.Made;
                if (codex)
                {
                    var got = missing.Except(CraftMissing(item, true)).ToList();
                    found += got.Count;
                    if (got.Count > 0) CraftLog("图鉴新收录：" + CraftNames(got));
                }
                if (!res.Ok) { stop = "停在 " + name + "：" + res.Why + (res.Pending ? "（已标「待核对」）" : ""); level = res.Pending ? 2 : ctx.Level; ctx.Level = 2; break; }
                if ((craftKeepQuality >= 0 || craftKeepUpgrade || craftKeepRefineTo > 0) && !codex && res.Made > 0 && !res.Stuck && !res.Pending)
                {
                    var filterRes = new CraftResult();
                    yield return CraftFilterAndBreak(ctx, item, beforeGear, filterRes);
                    if (!filterRes.Ok) { stop = "停在 " + name + "：" + filterRes.Why; level = filterRes.GlobalStop && (filterRes.Why.StartsWith("缺") || filterRes.Why.StartsWith("已停止")) ? 1 : 2; break; }
                }
            }
            if (stop != "") break;
            if (item.Note != "") continue;   // 跳过的上面已经记了原因
            if (codex)
            {
                var left = CraftMissing(item, true);
                item.Note = left.Count == 0 ? "集齐了，做了 " + item.Made + " 件" : "做到上限 " + item.Want + " 件，还缺 " + CraftNames(left);
                CraftLog(name + "：" + item.Note);
            }
            else if (craftKeepQuality >= 0) CraftLog(name + " 达标完成：保留 " + item.Kept + " / " + item.Want + " 件（共搓 " + item.Made + " 次）");
            else CraftLog(name + " 做完了：" + item.Made + " / " + item.Want);
        }
        yield return CraftCloseAll(ctx);
        if (total > 0) AccountSnapshot.RefreshAsked = true;   // 让采集器重新出一份快照，终端的珍藏集进度和库存跟着更新
        string closeNote = ctx.CloseNote == "" ? "" : "；" + ctx.CloseNote;
        string sum = total > 0 ? "（这次做了 " + total + " 件" + (codex ? "，新收录 " + found + " 件" : "") + "）" : "";
        if (stop != "") CraftEnd(stop + sum + closeNote, level);
        else if (codex) CraftEnd((skipped > 0 ? "能做的都做了，" + skipped + " 个配方跳过（原因见下面每一行）" : "图鉴清单做完了") + sum + closeNote, skipped > 0 ? 1 : 0);
        else CraftEnd((skipped > 0 ? "能做的都做了，" + skipped + " 个配方跳过（原因见下面每一行）" : "锻造清单做完了") + sum + closeNote, skipped > 0 ? 1 : 0);
    }

    static string CraftNames(List<CraftTarget> list) { return string.Join("、", list.Select(t => t.Name).ToArray()); }

    void CraftSkip(CraftItem item, string name, string why)
    {
        item.Note = "跳过：" + why;
        CraftLog(name + " 跳过：" + why);
    }

    // ================= F10「养成」页卡片 =================

    void DrawCraftCard()
    {
        EnsureCraftTicker();
        Card(craftRunning ? sFocus : craftLevel >= 2 || craftPending != "" ? sAlert : sCard, "按锻造清单制作", DrawCraftPlan);
    }

    void DrawCraftPlan()
    {
        Heading(CraftCodex ? "补装备图鉴" : "按锻造清单制作");
        if (CraftCodex) GUILayout.Label("按终端「珍藏集 → 补装备图鉴」同步来的计划，从便宜的开始一件件做，缺的几种都收录了就停、换下一个；现成材料不够时，若基础原料和天赋神药充足会自动炼金补齐，仍缺材料或天赋不够的跳过。只花材料和天赋神药，不花钻石，不会自动分解。要在大厅 / 野外地图上开始。", Colored(Color.white, false));
        else GUILayout.Label("按终端「装备分析 → 装备制作」同步来的计划，调游戏制作界面自己的「制作」按钮逐批做，只花材料和游戏制作 / 自动炼金要的天赋神药（免费资源），不花钻石 / 付费货币。现成材料不够时，若基础原料与天赋神药充足会自动炼金补齐；仍缺材料或天赋不够的配方会跳过继续做下一个。要在大厅 / 野外地图上开始。", Colored(Color.white, false));
        if (craftPending != "")
        {
            // 待核对：做没做成说不准，玩家看过游戏后手动清掉
            GUILayout.Label("待核对：" + craftPending, Colored(CBad, true));
            GUILayout.Label("请在游戏里看一眼背包和制作界面（卡住时要重启游戏），确认后点下面的按钮；已做数照记录的，有出入就在终端重新同步清单。", Colored(CWarn, false));
            GUI.enabled = !craftRunning;
            if (GUILayout.Button("已核对，继续")) CraftPendingClear();
            GUI.enabled = true;
        }
        if (craftPlanError != "") GUILayout.Label(craftPlanError, Colored(CWarn, false));
        if (craftItems.Count == 0)
        {
            if (craftPlanError == "") GUILayout.Label("还没有装备制作计划：在格鲁菲终端「装备分析 → 装备制作」或「珍藏集 → 补装备图鉴」点「同步给 F10 助手」。", Colored(CMuted, false));
            return;
        }
        bool keepMode = craftKeepQuality >= 0 && !CraftCodex;
        int want = craftItems.Sum(i => i.Want), made = craftItems.Sum(i => keepMode ? i.Made : Math.Min(i.Made, i.Want));
        int kept = craftItems.Sum(i => Math.Min(i.Kept, i.Want));
        int rest = craftItems.Where(i => !CraftDone(i)).Sum(i => keepMode ? Math.Max(0, i.Want - i.Kept) : Math.Max(0, i.Want - i.Made));
        string dSummary = CraftDismantleSummary();
        string keepProc = craftKeepUpgrade ? (craftKeepRefineTo > 0 ? "强化满 + 精炼到 " + craftKeepRefineTo + " 分" + (craftKeepRefineMaxClicks > 0 ? "，单件上限 " + craftKeepRefineMaxClicks + " 次" : "") : "强化满") : "不强化";
        string ruleText = "单次：" + (craftBatchSize > 0 ? craftBatchSize + " 个一批" : "不限") + " · 保留装备：" + keepProc + " · 保留门槛：" + (keepMode ? CraftQualityName(craftKeepQuality) + "及以上（低于" + (dSummary != "" ? "按当前档位 " + dSummary + " 先强化再分解" : "自动分解") + "）" : "全部保留");
        GUILayout.Label("计划同步于 " + CraftWhen(craftPlanCreatedAt) + "：" + craftItems.Count + " 个配方，"
            + (keepMode ? "已达标 " + kept + " / " + want + " 件（已搓 " + made + " 次）" : "已做 " + made + (CraftCodex ? " 件，最多做 " + want + " 件；集齐就停" : " / " + want + " 次")), Colored(CMuted, false));
        if (!CraftCodex) GUILayout.Label(ruleText, Colored(keepMode ? CWarn : CMuted, false));
        if (Time.realtimeSinceStartup >= nextCraftBlock) { nextCraftBlock = Time.realtimeSinceStartup + 1f; try { craftBlockCache = craftRunning ? "" : CraftStartBlock(); } catch (Exception error) { craftBlockCache = error.Message; } }
        GUILayout.BeginHorizontal();
        if (!craftRunning)
        {
            GUI.enabled = craftBlockCache == "";
            if (!craftConfirm) { if (GUILayout.Button("开始制作", PrimaryButton())) craftConfirm = true; }
            else
            {
                string confirmText = keepMode
                    ? "确认：达标 " + rest + " 件停，低于「" + CraftQualityName(craftKeepQuality) + "」品质的新搓装备" + (dSummary != "" ? "先强化（" + dSummary + "）再分解" : "自动分解") + "（不可逆）"
                    : "确认：" + (CraftCodex ? "最多" : "") + "做 " + rest + " 件，材料用掉退不回来";
                if (GUILayout.Button(confirmText, keepMode ? DangerButton() : PrimaryButton())) CraftPlanStart();
                GUI.enabled = true;
                if (GUILayout.Button("取消", GUILayout.ExpandWidth(false))) craftConfirm = false;
            }
        }
        else
        {
            GUI.enabled = !craftStopAsked;
            if (GUILayout.Button(craftStopAsked ? "正在停止…" : "停止")) CraftPlanStop();
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        if (!craftRunning && craftBlockCache != "") GUILayout.Label("现在不能开始：" + craftBlockCache, Colored(CWarn, false));
        if (craftMessage != "") GUILayout.Label(craftMessage, Colored(craftRunning ? CGood : craftLevel >= 2 ? CBad : craftLevel == 1 ? CWarn : Color.white, true));
        foreach (var item in craftItems)
        {
            bool done = CraftDone(item);
            string state = item.Targets != null
                ? "已做 " + item.Made + "，最多 " + item.Want + (done ? "" : "，还缺 " + CraftNames(CraftMissing(item, false)))
                : keepMode
                    ? "达标 " + item.Kept + " / " + item.Want + "（已搓 " + item.Made + " 次）"
                    : item.Made + " / " + item.Want;
            GUILayout.Label((done ? "✔ " : "· ") + item.Name + "　" + state + (item.Note == "" ? "" : "　" + item.Note), Colored(done ? CGood : item.Note != "" ? CWarn : Color.white, false));
        }
        foreach (var line in craftRecent.Skip(Math.Max(0, craftRecent.Count - 5))) GUILayout.Label(line, Colored(CMuted, false));
    }
}
