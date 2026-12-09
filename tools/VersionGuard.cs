using System;
using System.IO;
using BepInEx.Logging;
using Newtonsoft.Json.Linq;
using UnityEngine;

// 客户端版本守卫（助手 0.4.3 起）：插件只在编译时核对过的客户端上运行。
// 游戏更新后客户端 MVID 和 ClientLock（tools/snapshot.ps1 编译时生成）对不上，或功能初始化抛异常时，AccountSnapshot.Awake 不挂快照、F10 助手、F7 一键日常、F11 钓鱼，
// 只挂这个组件：开局居中弹窗说明（像 BDX 那样），之后按 F7 / F10 / F11 再弹；心跳 assistant-status.json 写「未适配」，格鲁菲终端据此显示。
// 规则（2026-12-03）：Awake 的守卫段和 VersionGuard / PluginHost 不得引用含游戏类型字段的类的非 const 成员；
// 所有功能初始化放在 NoInlining 的 StartFeatures 里并被 try/catch 包住，以免 JIT 在进入 Awake 前触发 TypeLoadException。
// 这里不碰任何游戏类型和混淆名，客户端怎么变都能跑；GameNetProxy 是独立插件，不受影响。
// 安全：回调全部 try/catch；防点穿用一块透明 uGUI 挡板（同 GearAssistant.Block），绝不碰 EventSystem。
public sealed class VersionGuard : MonoBehaviour
{
    internal static KeyCode[] Keys = new KeyCode[0];
    const int WindowId = 0x47524C47;
    const float Width = 600f;

    string folder = "", client = "", message = "", failure = "";
    ManualLogSource log;
    bool visible = true;
    Rect window = new Rect(0f, 0f, Width, 10f);
    float nextBeat;
    GUIStyle sWindow, sTitle, sBody, sSmall, sButton;
    Texture2D background;
    GameObject blockerRoot;
    RectTransform blockerRect;

    public void Init(string folder, string client, ManualLogSource log)
    {
        Init(folder, client, log, null);
    }

    public void Init(string folder, string client, ManualLogSource log, string failure)
    {
        this.folder = folder ?? "";
        this.client = client ?? "";
        this.log = log;
        string normalized = string.IsNullOrWhiteSpace(failure) ? "" : failure.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (normalized.Length > 360) normalized = normalized.Substring(0, 360) + "...";
        this.failure = normalized;
        // 注意：GearAssistant.AssistantVersion 定义在 AssistantUI.cs，必须保持为 const string；
        // 编译器会把它直接内联进 IL，运行时不会触发加载 GearAssistant（含游戏类型字段）。
        if (this.failure == "")
        {
            message = "游戏客户端已经更新，格鲁菲终端助手 " + GearAssistant.AssistantVersion + " 还没有适配这个版本。"
                + "为免调错游戏函数，以下功能已自动停用：\n"
                + "  · F7 一键日常\n  · F10 助手面板（洗练、穿戴、编队、战斗、养成）\n  · F11 自动钓鱼\n  · 账号快照采集\n\n"
                + "游戏本身可以正常玩，游戏连接代理（GameNetProxy）也照常工作。\n"
                + "适配新版本后重新安装插件即可恢复（做法见项目文档 docs/planner/game-update.md）。";
        }
        else
        {
            message = "格鲁菲终端助手 " + GearAssistant.AssistantVersion + " 在初始化时出错，以下功能已自动停用：\n"
                + "  · F7 一键日常\n  · F10 助手面板（洗练、穿戴、编队、战斗、养成）\n  · F11 自动钓鱼\n  · 账号快照采集\n\n"
                + "游戏客户端很可能已经更新，导致插件引用的游戏代码对不上。\n"
                + "游戏本身可以正常玩，游戏连接代理（GameNetProxy）也照常工作。\n"
                + "适配新版本后重新安装插件即可恢复（做法见项目文档 docs/planner/game-update.md）。";
        }
        WriteHeartbeat();
    }

    void Update()
    {
        try
        {
            if (Time.realtimeSinceStartup >= nextBeat) { nextBeat = Time.realtimeSinceStartup + 2f; WriteHeartbeat(); }
        }
        catch (Exception error) { Warn("Update", error); }
    }

    // 心跳：格鲁菲终端按 at 判断插件在不在，按 plugin 里的「未适配」显示停用原因
    void WriteHeartbeat()
    {
        try
        {
            if (folder == "") return;
            var beat = new JObject();
            beat["at"] = DateTime.UtcNow.ToString("o");
            // 注意：GearAssistant.AssistantVersion 必须保持 const，运行时才不会加载 GearAssistant 类
            beat["plugin"] = failure == ""
                ? "助手 " + GearAssistant.AssistantVersion + " · 未适配当前客户端，已停用"
                : "助手 " + GearAssistant.AssistantVersion + " · 初始化失败（未适配当前客户端），已停用";
            beat["blocked"] = true;
            beat["client"] = client;
            beat["lockClient"] = ClientLock.Mvid;
            if (failure != "") beat["failure"] = failure;
            beat["gameDir"] = Path.GetDirectoryName(Application.dataPath);
            string path = Path.Combine(folder, "assistant-status.json"), staging = path + ".tmp";
            File.WriteAllText(staging, beat.ToString());
            if (File.Exists(path)) File.Replace(staging, path, null);
            else File.Move(staging, path);
        }
        catch (Exception error) { Warn("心跳", error); }
    }

    void OnGUI()
    {
        try { DrawCore(); }
        catch (Exception error) { visible = false; Unblock(); Warn("OnGUI", error); }
    }

    void DrawCore()
    {
        var e = Event.current;
        if (e.type == EventType.KeyDown && Array.IndexOf(Keys, e.keyCode) >= 0) { visible = true; e.Use(); }
        if (!visible) { Unblock(); return; }
        EnsureStyles();
        float scale = Mathf.Max(0.75f, Screen.height / 1080f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        float sw = Screen.width / scale, sh = Screen.height / scale;
        window.width = Mathf.Min(Width, sw - 20f);
        window.x = (sw - window.width) / 2f;
        window.y = Mathf.Max(10f, (sh - window.height) / 2f);
        window = GUILayout.Window(WindowId, window, DrawWindow, "", sWindow, GUILayout.Width(window.width));
        if (e.type == EventType.Repaint) Block(new Rect(window.x * scale, window.y * scale, window.width * scale, window.height * scale));
    }

    void DrawWindow(int id)
    {
        try
        {
            GUILayout.Label(failure == "" ? "格鲁菲终端 · 未适配当前游戏版本" : "格鲁菲终端 · 初始化失败，已停用", sTitle);
            GUILayout.Space(6f);
            GUILayout.Label(message, sBody);
            GUILayout.Space(6f);
            string detail = "插件适配的客户端：" + ClientLock.Mvid + "\n当前游戏客户端：" + client;
            if (failure != "") detail += "\n失败原因：" + failure;
            GUILayout.Label(detail, sSmall);
            GUILayout.Space(10f);
            if (GUILayout.Button("知道了（按 F7 / F10 / F11 可再次查看）", sButton, GUILayout.Height(36f))) visible = false;
        }
        catch (Exception error) { visible = false; Warn("DrawWindow", error); }
    }

    void EnsureStyles()
    {
        if (sWindow != null) return;
        background = new Texture2D(1, 1);
        background.hideFlags = HideFlags.HideAndDontSave;
        background.SetPixel(0, 0, new Color(0.082f, 0.090f, 0.110f, 0.97f));
        background.Apply();
        sWindow = new GUIStyle(GUI.skin.box);
        sWindow.normal.background = background;
        sWindow.onNormal.background = background;
        sWindow.padding = new RectOffset(20, 20, 16, 16);
        sTitle = Text(19, new Color(0.878f, 0.643f, 0.345f), true);
        sBody = Text(15, new Color(0.894f, 0.902f, 0.918f), false);
        sSmall = Text(12, new Color(0.627f, 0.651f, 0.690f), false);
        sButton = new GUIStyle(GUI.skin.button);
        sButton.fontSize = 15;
    }

    static GUIStyle Text(int size, Color color, bool bold)
    {
        var style = new GUIStyle(GUI.skin.label);
        style.fontSize = size;
        style.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        style.wordWrap = true;
        style.normal.textColor = color;
        return style;
    }

    // 防点穿：弹窗下面放一块透明 uGUI 挡板，点击落在挡板上而不是游戏界面
    void Block(Rect screenRect)
    {
        try
        {
            if (blockerRoot == null)
            {
                blockerRoot = new GameObject("VersionGuardBlocker");
                DontDestroyOnLoad(blockerRoot);
                blockerRoot.layer = 2;
                var canvas = blockerRoot.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32001;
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
            float canvasScale = blockerRoot.transform.lossyScale.x;
            if (canvasScale <= 0f) canvasScale = 1f;
            blockerRect.anchoredPosition = new Vector2(screenRect.x, Screen.height - screenRect.y - screenRect.height) / canvasScale;
            blockerRect.sizeDelta = new Vector2(screenRect.width, screenRect.height) / canvasScale;
        }
        catch (Exception error) { Warn("挡板", error); }
    }

    void Unblock()
    {
        try { if (blockerRoot != null && blockerRoot.activeSelf) blockerRoot.SetActive(false); }
        catch (Exception error) { Warn("挡板", error); }
    }

    float lastWarn;
    void Warn(string where, Exception error)
    {
        if (log == null || Time.realtimeSinceStartup - lastWarn < 10f) return;
        lastWarn = Time.realtimeSinceStartup;
        log.LogWarning("版本守卫 " + where + " 出错（已拦截）：" + error.Message);
    }
}
