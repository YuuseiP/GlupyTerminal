#if !RELEASE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

// 开发版测试用（发布版不编译）：在跑商 / 跑图途中造出断网和弹窗，看助手怎么应付。命令写在 trade-run.json：
//   { "action": "test", "steps": [ { "when": "日志里的一段字", "do": "...", "delay": 秒 } ], "map": 图号, "reset": true }
// when：助手日志里出现这段字时做（每条只做一次）；"take" = 正要和物件互动的那一刻；不写 = 马上做。
// do：
// - drop / restore：断网 / 恢复。断网 = 把游戏发给服务器的请求（PUT）改投到本机一个只接不回的端口，等到游戏自己超时；
//   请求到不了服务器，所以这段时间里什么都不会真的发生。不碰系统网络，180 秒后或回到标题自动恢复
// - cancel / price / tip / act：用游戏自己的函数弹窗：有「取消」的、标价格的、只有「确定」的、只有「确定」且按下去还有后续的。按钮的后续只写日志
// - kick：直接弹断线窗（「用户连接信息过期」那种），不用等游戏超时；助手应当全部停下、不按
// - press：按掉游戏的错误窗（= 玩家点「确认」）；back：按钓鱼码头左上角的返回
// map：这一轮跑图只跑这一张
public sealed partial class GearAssistant
{
    sealed class TestStep { public string When = "", Do = ""; public float Delay, At = -1f; }

    static readonly List<TestStep> testSteps = new List<TestStep>();
    static int testMap;
    static bool testDrop, testPatched, testSaying;
    static float testDropAt;
    static int testDropped;
    static string testUrl = "", testErrorShown = "";
    static TcpListener testHole;
    float testNext;

    void TestCommand(JObject data)
    {
        if (data["reset"] != null) { testSteps.Clear(); testMap = 0; TestRestore("测试命令"); }
        if (data["map"] != null) testMap = (int)data["map"];
        var steps = data["steps"] as JArray;
        if (steps != null)
            foreach (var s in steps)
            {
                var step = new TestStep { When = (string)s["when"] ?? "", Do = (string)s["do"] ?? "", Delay = s["delay"] == null ? 0f : (float)s["delay"] };
                if (step.When == "") step.At = Time.realtimeSinceStartup + step.Delay;
                testSteps.Add(step);
            }
        TestSay("收到 " + testSteps.Count + " 步" + (testMap > 0 ? "，只跑 " + testMap + " 号图" : "") + "：" + string.Join("、", testSteps.Select(s => (s.When == "" ? "马上" : "「" + s.When + "」") + " → " + s.Do).ToArray()));
    }

    void TestSay(string text)
    {
        testSaying = true;
        try { TradeSay("【测试】" + text); } finally { testSaying = false; }
    }

    // TradeSay 每写一行、MapTakeOne 互动前各调一次
    void TestSee(string text)
    {
        if (testSaying) return;
        var step = testSteps.FirstOrDefault(s => s.At < 0f && s.When != "" && text.Contains(s.When));
        if (step == null) return;
        if (step.Delay <= 0f) { testSteps.Remove(step); TestDo(step.Do); }   // 不延迟的当场做：断网要赶在这一步发请求之前
        else step.At = Time.realtimeSinceStartup + step.Delay;
    }

    void TickTest()
    {
        float now = Time.realtimeSinceStartup;
        if (now < testNext) return;
        testNext = now + 0.2f;
        foreach (var step in testSteps.Where(s => s.At >= 0f && now >= s.At).ToList()) { testSteps.Remove(step); TestDo(step.Do); }
        if (testDrop && now - testDropAt > 180f) TestRestore("满 180 秒");
        if (testDrop && !GameDataReady()) TestRestore("已回到标题");
        var error = LostPopup();
        string text = error == null ? "" : TradePopupText(error);
        if (text == testErrorShown) return;
        TestSay(text != "" ? "游戏弹出错误窗（" + text + "）；助手" + (NetLost() ? "认出是断线" : "没当成断线") : "错误窗关了");
        testErrorShown = text;
    }

    void TestDo(string what)
    {
        try
        {
            Action<bool, MessagePopupUI> pressed = (ok, ui) => TestSay("测试窗「" + what + "」被按了「" + (ok ? "确定" : "取消") + "」");
            switch (what)
            {
                case "drop": TestDropStart(); return;
                case "kick":
                    if (!gameReady) { TestSay("不在游戏里，不弹断线窗"); return; }
                    TestSay("直接弹出断线窗");
                    typeof(BDNetwork.NetworkManager).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                        .First(m => m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(ὪὠὩὢὨὨὧὬὭὪὯ) && m.GetParameters()[2].ParameterType == typeof(bool))
                        .Invoke(ὥὠὧὣὧὬὮὢὨὢὭ.ὪὪὭὪὪὭὨὫὬὨὮ, new object[] { ὪὠὩὢὨὨὧὬὭὪὯ.SESSION_DST, ὢὦὢὥὣὭὤὩὯὬὨ.ὭὭὨὢὩὤὩὭὮὯὨ((int)ὪὠὩὢὨὨὧὬὭὪὯ.SESSION_DST), true });
                    return;
                case "restore": TestRestore("测试命令"); return;
                case "back":
                    var harbor = UnityEngine.Object.FindObjectOfType<AvatarFishingHarborUI>();
                    TestSay(harbor == null ? "不在码头" : "按码头的返回");
                    if (harbor != null) harbor.OnClickBackButton();
                    return;
                case "press":
                    var error = LostPopup();
                    if (error == null) { TestSay("没有错误窗可按"); return; }
                    TestSay("替玩家按错误窗的「确认」");
                    error.OnClickUI((TradeField(error, "_buttonOK") as UnityEngine.UI.Button).gameObject);
                    return;
                case "cancel":
                    TestSay("弹出有「取消」的确认窗");
                    ὫὨὨὣὠὥὢὠὪὮὣ.ὥὢὠὠὨὨὡὭὪὧὧ("测试：要继续吗？", "测试", "", pressed, true, MessagePopupUI.ὣὢὩὫὩὯὠὡὮὪὮ.OK_CANCEL);
                    return;
                case "price":
                    TestSay("弹出标着钻石价格的确认窗（按钮不连任何购买）");
                    ὫὨὨὣὠὥὢὠὪὮὣ.ὥὢὠὠὨὨὡὭὪὧὧ("测试：要花钻石吗？", ὬὢὩὮὠὫὨὨὦὦὥ.Cash, 100, "测试", "", pressed, true);
                    return;
                case "tip":
                    TestSay("弹出只有「确定」的提示");
                    ὫὨὨὣὠὥὢὠὪὮὣ.ὧὣὮὦὤὦὦὭὩὠὯ("测试：只是提示一声。", "测试", "", null, true, null);
                    return;
                case "act":
                    TestSay("弹出只有「确定」、按下去还有后续的通知");
                    ὫὨὨὣὠὥὢὠὪὮὣ.ὧὣὮὦὤὦὦὭὩὠὯ("测试：按下去游戏会做别的事。", "测试", "", pressed, true, null);
                    return;
                default: TestSay("不认识的动作 " + what); return;
            }
        }
        catch (Exception error) { TestSay(what + " 出错：" + error.Message); }
    }

    void TestDropStart()
    {
        if (testDrop) return;
        if (!testPatched)
        {
            var type = AccessTools.TypeByName("UnityEngine.Networking.UnityWebRequest");
            new Harmony("local.browndust.test").Patch(AccessTools.Method(type, "SendWebRequest"), new HarmonyMethod(typeof(GearAssistant).GetMethod("TestSend", BindingFlags.Static | BindingFlags.NonPublic)));
            testPatched = true;
        }
        testHole = new TcpListener(IPAddress.Loopback, 0);
        testHole.Start(200);   // 系统替它接下连接，这里从不读也从不回
        testUrl = "https://127.0.0.1:" + ((IPEndPoint)testHole.LocalEndpoint).Port + "/";
        testDropped = 0;
        testDropAt = Time.realtimeSinceStartup;
        testDrop = true;
        TestSay("断网开始");
    }

    void TestRestore(string why)
    {
        if (!testDrop) return;
        testDrop = false;
        try { testHole.Stop(); } catch { }
        TestSay("断网结束（" + why + "），前后 " + (Time.realtimeSinceStartup - testDropAt).ToString("0") + " 秒，拦下请求 " + testDropped + " 次");
    }

    static void TestSend(object __instance)
    {
        if (!testDrop) return;
        try
        {
            var type = __instance.GetType();
            if ((string)type.GetProperty("method").GetValue(__instance, null) != "PUT") return;   // 游戏发给服务器的请求都是 PUT；资源下载和统计不拦
            var url = type.GetProperty("url");
            string path = new Uri((string)url.GetValue(__instance, null)).AbsolutePath;
            url.SetValue(__instance, testUrl, null);
            testDropped++;
            var self = instance;
            if (self != null) self.TestSay("拦下请求 " + path);
        }
        catch (Exception error) { if (instance != null) instance.TestSay("拦请求出错：" + error.Message); }
    }
}
#endif
