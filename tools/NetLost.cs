using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

// 断线：游戏连不上服务器时弹「说明：……[确认]」，按下去游戏重启回标题（BDNetwork/NetworkManager.cs，登记名 ErrorMessagePopupUI）。
// 主人 12-23 定：「网络问题直接退出接手, 包括日常和所有插件活动, 交给用户处理」。
// - 认出来：旁观游戏弹这种窗的函数，记下原文；普通的「服务器拒绝，error:编号」不走这个函数，不算断线
// - 窗一开，GearAssistant.UpdateCore 就把 gameReady 当成 false：一键日常、后台战斗、魂之盘、制作、一键升级 / 精炼 / 分解、穿戴、末日之书、
//   跑商跑图都按「断线」当场停下；自动钓鱼是单独的组件，自己看 NetLost()
// - 助手不按「确认」、不登录、不挪动玩家；玩家重新登录后也不自己接着跑，要做什么再点一次开始
public sealed partial class GearAssistant
{
    static string lostText = "";       // 不为空 = 断线窗开着（或刚要打开、刚被按掉还没回到标题）
    static bool lostSeen;              // 窗真的打开过
    static float lostGoneAt;

    internal static bool NetLost() { return lostText != ""; }

    // 停下的原因：断线窗开着就带上原文
    internal static string NetWhy() { return lostText != "" ? "游戏断线了（" + lostText + "）" : "游戏断线或回到标题"; }

    void InitNetLost()
    {
        try
        {
            // 函数名是混淆过的，按参数认：（错误码枚举, 文字, 按下后要不要重启）
            var open = typeof(BDNetwork.NetworkManager).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly).Where(m =>
            {
                var p = m.GetParameters();
                return m.ReturnType == typeof(void) && p.Length == 3 && p[0].ParameterType.IsEnum && Enum.IsDefined(p[0].ParameterType, "CLINET_NET_TIMEOUT") && p[1].ParameterType == typeof(string) && p[2].ParameterType == typeof(bool);
            }).ToList();
            if (open.Count != 1) throw new MissingMethodException("NetworkManager", "弹断线窗的函数（找到 " + open.Count + " 个）");
            new Harmony("local.browndust.gearassist.net").Patch(open[0], new HarmonyMethod(typeof(GearAssistant).GetMethod("OnLostPopup", BindingFlags.Static | BindingFlags.NonPublic)));
        }
        catch (Exception error) { log.LogWarning("认不出断线窗（断线时各流程只能等自己超时停下）：" + error.Message); }
    }

    static void OnLostPopup(object[] __args)
    {
        try
        {
            if (lostText != "") return;   // 窗开着时又报一次：游戏不再弹新的
            string code = __args[0].ToString(), text = CraftPlain(__args[1] as string);
            int tail = text.IndexOf(code, StringComparison.Ordinal);   // 「重新开始游戏 CLIENT_LOGIC_ERROR NET_BATCH_FAILUE」后面的代号不给玩家看
            if (tail >= 0) text = text.Substring(0, tail).Trim();
            lostSeen = false;
            lostGoneAt = 0f;
            lostText = text == "" ? code : text.TrimEnd('。');   // 后面还要接别的话
            if (instance != null) instance.log.LogWarning("游戏断线（" + code + "）：" + lostText + "；助手的自动流程全部停下，断线窗留给玩家处理");
        }
        catch { }
    }

    static MessagePopupUI LostPopup()
    {
        try
        {
            foreach (var ui in ὫὨὨὣὠὥὢὠὪὮὣ.ὪὢὧὤὬὢὢὡὢὬὠ<MessagePopupUI>())
                if (ui.ὬὪὭὠὫὡὩὭὨὤὢ && ui.ὩὮὥὣὫὤὩὩὬὩὥ == "ErrorMessagePopupUI") return ui as MessagePopupUI;
        }
        catch { }
        return null;
    }

    // 每帧（UpdateCore 开头）：窗关掉、游戏回到标题后清掉记录；data = 游戏数据还在
    static void TickNetLost(bool data)
    {
        if (lostText == "") return;
        if (LostPopup() != null) { lostSeen = true; lostGoneAt = 0f; return; }
        if (lostGoneAt <= 0f) lostGoneAt = Time.realtimeSinceStartup;
        if (lostSeen && !data || Time.realtimeSinceStartup - lostGoneAt > 20f) lostText = "";
    }

    // 游戏还有请求没等到服务器回应（断线时它自己会重试二十多秒，再弹断线窗）
    static bool NetPending()
    {
        try { return ὥὠὧὣὧὬὮὢὨὢὭ.ὪὪὭὪὪὭὨὫὬὨὮ.ὫὪὯὫὠὫὮὦὡὧὧ; } catch { return false; }
    }

    // 等服务器回应：20 秒；游戏还在自己重试就再等它出结果（回来了接着做，回不来会弹断线窗、当场停），不丢下它去做下一样
    static bool NetWaiting(float start)
    {
        float t = Time.realtimeSinceStartup - start;
        return t < 20f || t < 60f && NetPending();
    }
}
