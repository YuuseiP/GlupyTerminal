using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Proto.Net;
using UnityEngine;

// 分解拦截（STATE 下一步 7）：玩家在游戏里手动分解时，选中的装备里有受保护的，先拦下这次分解，弹一个居中提示列出是哪几件、为什么受保护；
// 玩家点「仍然分解」才放行这一次（原样重发一次游戏的分解函数），点「取消」就什么都不做，也可以「只分解其余的」。
// 受保护 = 已锁（游戏锁、本地锁 gear-locks.json）或有用（养成页 gear-ops.json 的有用 / 保护名单、配装计划要用、末日之书里穿着），外加角色正穿着。
// 拦两个入口（都是游戏发分解请求前的最后一层）：
//   1. GearMgr.ὫὧὤὨὣὪὮὬὦὭὫ(List<long>)：分解弹窗 EquipmentBreakPopupUI 的「分解」键（单件、背包多选都走这里）
//   2. EquipmentBatchProcessUI.StartEquipmentUpgrade(…, autoBreak, …)：批量强化勾了「强化后自动分解」（之后走 EquipUpgradeToBreakAuto，不经过 1）
// 助手自己的一键分解 / 一键日常每日分解（GearOps.OpsStepMelt）发请求时 meltSelfSend = true，直接放行（它发之前已逐件核对过）。
// 安全：拦截器任何一步出错都放行（宁可不拦也不能卡住游戏的分解）；BepInEx 设置 [Assistant] MeltGuard 关掉后完全不拦。
public sealed partial class GearAssistant
{
    const string MeltCallName = "ὫὧὤὨὣὪὮὬὦὭὫ";
    const int MeltGuardWindowId = 0x47524C48;   // 0x47524C46 = F10 面板，0x47524C47 = 版本守卫

    static bool meltSelfSend;      // GearOps 自己发分解（一键分解 / 一键日常每日分解）期间为 true
    static bool meltGuardPass;     // 玩家点「仍然分解」后助手重发那一次
    static bool meltGuardBroken;   // 拦截提示出过错：之后一律放行
    static MethodInfo meltCall, batchCall;
    static ConfigEntry<bool> meltGuardSetting;   // 绑定之前（插件刚启动的几秒）按默认值「开」算
    bool meltGuardBindFailed;
    string meltGuardHook = "";
    string meltGuardNote = "";

    sealed class MeltHold
    {
        public int Kind;                 // 1 = 分解弹窗，2 = 批量强化后自动分解
        public object Target;            // Kind 2：EquipmentBatchProcessUI 实例
        public object[] Args;            // 原参数（Args[0] 是复制出来的装备列表）
        public int Total;
        public HashSet<long> Guarded = new HashSet<long>();
        public List<string> Lines = new List<string>();
        public bool NoDoom;
    }
    static MeltHold meltHold;
    static int meltDecision;       // 0 = 还没选，1 = 仍然分解全部，2 = 取消，3 = 只分解其余的
    static Vector2 meltGuardScroll;

    void InitMeltGuard()
    {
        var harmony = new Harmony("local.browndust.gearops");
        try
        {
            var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
            meltCall = mgr.GetMethods(Any).Single(m => m.Name == MeltCallName && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(List<long>));
            harmony.Patch(meltCall, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnMeltCall", Any)));
        }
        catch (Exception error)
        {
            meltCall = null;
            meltGuardHook = "分解拦截（分解弹窗）不可用：" + error.Message;
            log.LogWarning(meltGuardHook);
        }
        try
        {
            var ui = AccountSnapshot.Client.GetType("EquipmentBatchProcessUI", true);
            batchCall = ui.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Single(m => m.Name == "StartEquipmentUpgrade" && m.GetParameters().Length == 6 && m.GetParameters()[0].ParameterType == typeof(List<long>) && m.GetParameters()[4].ParameterType == typeof(bool));
            harmony.Patch(batchCall, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnBatchUpgrade", Any)));
        }
        catch (Exception error)
        {
            batchCall = null;
            string text = "分解拦截（批量强化后自动分解）不可用：" + error.Message;
            meltGuardHook = meltGuardHook == "" ? text : meltGuardHook + "；" + text;
            log.LogWarning(text);
        }
    }

    // 设置项挂在 AccountSnapshot 插件自己的配置文件上（F8 窗口、格鲁菲终端 MOD 设置页都读它）。
    // 插件 Awake 期间 Chainloader 还没记下插件实例，所以不在 Init 里绑，由 3 秒轮询补绑
    void BindMeltGuardSetting()
    {
        if (meltGuardSetting != null || meltGuardBindFailed) return;
        try
        {
            BepInEx.PluginInfo info;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("local.browndust.snapshot", out info) || info == null || (object)info.Instance == null) return;
            meltGuardSetting = info.Instance.Config.Bind("Assistant", "MeltGuard", true,
                "玩家在游戏里手动分解时，选中的装备里有受保护的（游戏锁 / 本地锁 / 养成页标为有用 / 配装计划要用 / 末日之书里穿着），先拦下来弹窗列出，点「仍然分解」才分解；助手自己的一键分解不受影响。关掉则完全不拦");
        }
        catch (Exception error)
        {
            meltGuardBindFailed = true;
            log.LogWarning("分解拦截设置项绑定失败（按「开」处理）：" + error.Message);
        }
    }

    static bool MeltGuardOn()
    {
        var setting = meltGuardSetting;
        return setting == null || setting.Value;
    }

    // ---------- Harmony 前缀：返回 false = 这次不分解 ----------
    static bool OnMeltCall(object[] __args)
    {
        try { return MeltGuardAllow(1, null, __args); }
        catch { return true; }
    }

    static bool OnBatchUpgrade(object __instance, object[] __args)
    {
        try
        {
            if (__args == null || __args.Length < 5 || !(__args[4] is bool) || !(bool)__args[4]) return true; // 没勾自动分解：只强化，不管
            return MeltGuardAllow(2, __instance, __args);
        }
        catch { return true; }
    }

    static bool MeltGuardAllow(int kind, object target, object[] args)
    {
        var self = instance;
        if (self == null || meltSelfSend || meltGuardPass || meltGuardBroken || !MeltGuardOn()) return true;
        try
        {
            if (!self.gameReady || args == null || args.Length == 0) return true;
            var list = args[0] as List<long>;
            if (list == null || list.Count == 0) return true;
            var hold = self.MeltGuardCheck(list);
            if (hold == null) return true;
            hold.Kind = kind;
            hold.Target = target;
            hold.Args = (object[])args.Clone();
            hold.Args[0] = new List<long>(list);   // 游戏之后会清空 / 丢掉自己的列表，留一份副本
            if (meltHold != null) self.GuardLog("上一次拦下的分解还没选，按「取消」处理");
            meltHold = hold;
            meltDecision = 0;
            meltGuardScroll = Vector2.zero;
            self.GuardLog("拦下" + (kind == 2 ? "批量强化后自动分解" : "分解") + "：选中 " + hold.Total + " 件，其中 " + hold.Guarded.Count + " 件受保护："
                + string.Join("；", hold.Lines.Take(5).ToArray()) + (hold.Lines.Count > 5 ? " 等" : ""));
            return false;
        }
        catch (Exception error)
        {
            try { self.log.LogWarning("分解拦截出错，已放行这次分解：" + error.Message); } catch { }
            return true;
        }
    }

    // 选中的装备里受保护的那些；一件都没有时返回 null
    MeltHold MeltGuardCheck(List<long> list)
    {
        var gear = new Dictionary<long, EquipDBInfo>();
        foreach (var entry in AllGear()) gear[entry.InvenIndex] = entry;
        var useful = new Dictionary<long, string>();
        foreach (var token in OpsList("useful"))
        {
            long id = Inst(token["inst"]);
            if (id > 0 && !useful.ContainsKey(id)) useful[id] = (string)token["why"] ?? "";
        }
        var keep = Protected();
        var doom = DoomWorn();
        var hold = new MeltHold { Total = list.Count, NoDoom = doom == null };
        foreach (long id in list)
        {
            EquipDBInfo item;
            if (hold.Guarded.Contains(id) || !gear.TryGetValue(id, out item)) continue;
            string why = GuardWhy(item, keep, useful, doom);
            if (why == "") continue;
            hold.Guarded.Add(id);
            hold.Lines.Add(GuardLabel(item) + " —— " + why);
        }
        return hold.Guarded.Count == 0 ? null : hold;
    }

    static string GuardWhy(EquipDBInfo item, HashSet<long> keep, Dictionary<long, string> useful, HashSet<long> doom)
    {
        var why = new List<string>();
        if (item.LockFlag > 0 || item.KeepFlag == 1) why.Add("游戏里上了锁");
        string text;
        if (lockedGear.TryGetValue(item.InvenIndex, out text))
        {
            int cut = (text ?? "").IndexOf(" · ", StringComparison.Ordinal);
            why.Add("本地锁" + (cut >= 0 ? "：" + text.Substring(cut + 3) : ""));
        }
        if (useful.TryGetValue(item.InvenIndex, out text)) why.Add("养成页标为有用" + (string.IsNullOrEmpty(text) ? "" : "（" + text + "）"));
        else if (keep.Contains(item.InvenIndex)) why.Add("有用（保护名单 / 配装计划要用）");
        if (doom != null && doom.Contains(item.InvenIndex)) why.Add("末日之书里穿着");
        if (item.UseChar > 0) why.Add("角色正穿着");
        return string.Join("；", why.ToArray());
    }

    static string GuardLabel(EquipDBInfo item)
    {
        int slot = -1;
        try { slot = SlotOf(item); } catch { }
        int level = item.BaseInfo == null ? 0 : item.BaseInfo.Level;
        return NameOf(item) + " +" + level + " · " + (slot >= 0 && slot < SlotNames.Length ? SlotNames[slot] : "部位未知");
    }

    void GuardLog(string text)
    {
        meltGuardNote = DateTime.Now.ToString("HH:mm:ss") + " " + text;
        log.LogInfo("分解拦截：" + text);
        try { if (opsLogPath != null) File.AppendAllText(opsLogPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " 分解拦截：" + text + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
    }

    // ---------- 执行玩家的选择（在 Update 里做，不在 OnGUI 里调游戏函数） ----------
    void PumpMeltGuard(bool ready)
    {
        var hold = meltHold;
        if (hold == null) return;
        if (!ready) { meltHold = null; meltDecision = 0; GuardLog("游戏断线或回到标题，拦下的分解已取消（没分解）"); return; }
        int decision = meltDecision;
        if (decision == 0) return;
        meltHold = null;
        meltDecision = 0;
        if (decision == 2) { GuardLog("玩家选了取消：这次没分解"); return; }
        var have = new HashSet<long>(AllGear().Select(entry => entry.InvenIndex));
        var items = ((List<long>)hold.Args[0]).Where(id => have.Contains(id) && (decision == 1 || !hold.Guarded.Contains(id))).ToList();
        if (items.Count == 0) { GuardLog("要分解的装备已不在背包，没发请求"); return; }
        var args = (object[])hold.Args.Clone();
        args[0] = items;
        string what = decision == 1 ? "仍然分解全部 " + items.Count + " 件（含受保护的）" : "只分解其余 " + items.Count + " 件（受保护的留下）";
        meltGuardPass = true;
        try
        {
            if (hold.Kind == 1)
            {
                if (meltCall == null) { GuardLog("分解函数不可用，没发请求"); return; }
                meltCall.Invoke(null, args);
            }
            else
            {
                var ui = hold.Target as Component;
                // 批量强化界面已经销毁或所在的界面关了：协程起不来，别半途改它的状态，让玩家在游戏里重新点
                if (ui == null || batchCall == null || (ui.transform.parent != null && !ui.transform.parent.gameObject.activeInHierarchy))
                {
                    GuardLog("批量强化界面已经关了，没法接着做：请在游戏里重新点批量强化");
                    return;
                }
                batchCall.Invoke(ui, args);
            }
            GuardLog("玩家选了" + what);
        }
        catch (Exception error)
        {
            GuardLog("按玩家选择重发分解出错（" + what + "）：" + (error.InnerException ?? error).Message);
        }
        finally { meltGuardPass = false; }
    }

    // 拦截提示自己出错：之后一律放行；这次拦下的按「仍然分解」处理（与「拦截器出错一律放行」一致）
    void MeltGuardBreak(string why)
    {
        if (meltGuardBroken) return;
        meltGuardBroken = true;
        if (meltHold != null) meltDecision = 1;
        try { Unblock(); } catch { }
        GuardLog(why + "；之后不再拦截，这次照原样分解");
    }

    // ---------- 居中提示（AssistantUI.OnGUICore 在画 F10 面板之前调用；画了就返回 true，这一帧不画面板） ----------
    bool DrawMeltGuard()
    {
        if (meltHold == null || meltGuardBroken) return false;
        try
        {
            EnsureTheme();
            float scale = Mathf.Max(0.75f, Screen.height / 1080f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float sw = Screen.width / scale, sh = Screen.height / scale;
            float w = Mathf.Min(640f, sw - 40f), h = Mathf.Min(480f, sh - 40f);
            var rect = new Rect((sw - w) / 2f, (sh - h) / 2f, w, h);
            var before = GUI.skin;
            if (skin != null) GUI.skin = skin;
            GUI.Window(MeltGuardWindowId, rect, DrawMeltGuardWindow, "", sWindow ?? GUI.skin.window);
            GUI.skin = before;
            // 整个屏幕挡住：选之前游戏界面点不动
            if (Event.current.type == EventType.Repaint) Block(new Rect(0f, 0f, Screen.width, Screen.height));
            return true;
        }
        catch (Exception error)
        {
            if (error is ExitGUIException) throw;
            MeltGuardBreak("拦截提示画不出来：" + error.Message);
            return false;
        }
    }

    void DrawMeltGuardWindow(int id)
    {
        try { DrawMeltGuardCore(); }
        catch (Exception error)
        {
            if (error is ExitGUIException) throw;
            MeltGuardBreak("拦截提示画不出来：" + error.Message);
        }
    }

    void DrawMeltGuardCore()
    {
        var hold = meltHold;
        if (hold == null) return;
        GUILayout.BeginVertical(sContent ?? GUIStyle.none);
        try
        {
            Heading("分解前拦了一下：" + hold.Guarded.Count + " 件受保护的装备", CBad);
            GUILayout.Label((hold.Kind == 2 ? "批量强化勾了「强化后自动分解」，" : "这次分解") + "选中的 " + hold.Total + " 件里，下面这些是锁着的或有用的，分解了拿不回来：", Colored(CText, false));
            meltGuardScroll = GUILayout.BeginScrollView(meltGuardScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none, GUILayout.ExpandHeight(true));
            foreach (var line in hold.Lines) GUILayout.Label("· " + line, Colored(CWarn, false));
            GUILayout.EndScrollView();
            if (hold.NoDoom) GUILayout.Label("这次登录还没进过末日之书界面，末日之书里穿着的装备没法核对。", Colored(CMuted, false));
            GUILayout.Label("拦截来自格鲁菲终端助手；不想要这个提醒可在 MOD 设置 →「配装助手」里关掉「分解前拦下受保护装备」。", Colored(CMuted, false));
            int rest = hold.Total - hold.Guarded.Count;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("取消（不分解）", PrimaryButton(), GUILayout.Height(36f))) meltDecision = 2;
            if (rest > 0 && GUILayout.Button(hold.Kind == 2 ? "只处理其余 " + rest + " 件" : "只分解其余 " + rest + " 件", GUILayout.Height(36f))) meltDecision = 3;
            if (GUILayout.Button("仍然分解", DangerButton(), GUILayout.Height(36f))) meltDecision = 1;
            GUILayout.EndHorizontal();
        }
        finally { GUILayout.EndVertical(); }
    }
}
