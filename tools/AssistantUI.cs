using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

// 文件版本 = 助手版本：终端读 dll 的文件属性比新旧（tools/app/Updater.cs 的 InstallPlugin），不比的话手动覆盖终端后插件换不上
[assembly: System.Reflection.AssemblyFileVersion(GearAssistant.AssistantVersion)]
[assembly: System.Reflection.AssemblyInformationalVersion(GearAssistant.AssistantVersion)]

// 「格鲁菲终端」游戏内 F10 面板：一个窗口分标签（总览 / 养成 / 穿戴 / 编队 / 战斗 / 钓鱼），按场景自动切页，深色主题。
// 各功能区块（DrawOps / DrawEquip / DrawDoom / DrawBattle / DrawPvp / DrawLockAlert）在 GearAssistant.cs、GearOps.cs；
// 这里只管窗口、主题、标签栏、自动切页，以及「洗练判断 / 按计划上阵 / 培养进度」三块。
// 自动切页只在「场景变化那一刻」切一次，之后玩家手动点的标签保持；离开那个场景回到大厅时，玩家没动过标签就回到切过来之前那一页。
// 安全：所有回调都 try/catch（游戏的 CrashReporter 见到未捕获异常会退出游戏）；防点穿挡板跟着窗口实际尺寸走；绝不碰 EventSystem。
public sealed partial class GearAssistant
{
    // 跑商（含跑图）功能总开关：管 F10「跑商」页签、一键日常「跑商」项及全部跑商 / 跑图启动路径。
    // 0.3.0 起发布版也开放（主人 12-23 定），F10 和终端都标「测试中」；要再藏回去：这里和 ui/app.js 的 TRADE_ENABLED 一起改成 false。
    internal const bool TradeEnabled = true;
    const int TabHome = 0, TabDaily = 1, TabGrow = 2, TabWear = 3, TabTeam = 4, TabBattle = 5, TabFish = 6, TabTrade = 7;
    static readonly string[] TabNames = BuildTabNames();
    static string[] BuildTabNames()
    {
        var names = new List<string> { "总览", "日常", "养成", "穿戴", "编队", "战斗", "钓鱼" };
        if (TradeEnabled) names.Add("跑商");
        return names.ToArray();
    }
    const int WindowId = 0x47524C46;
    internal const string AssistantVersion = "0.1.38";   // 页脚、心跳、版本守卫弹窗都用这个（0.0.1 = 首个公开版，内部开发版号到 0.6.12 为止）
    const float TitleHeight = 38f, FooterHeight = 18f, MinWidth = 420f, MinHeight = 320f;

    int tab = TabHome;
    readonly Vector2[] tabScroll = new Vector2[8];
    string scene = "";
    int autoTab = -1, returnTab = TabHome;
    static int requestTab = -1;     // Harmony 回调（洗练）要求切页：下一次 TrackScene 时切
    float nextScene;
    DateTime verdictSeen;
    string drawError = "", shownDrawError = "";
    float drawErrorAt;
    Vector2 resizeFrom, resizeSize;

    // F10 面板正开在「钓鱼」页时，FishingAssistant 不再画顶部浮条（同样的内容在页里）
    public static bool FishingTabShown;

    // ---------- 主题 ----------
    static Color Rgb(int hex) { return Rgb(hex, 1f); }
    static Color Rgb(int hex, float alpha) { return new Color(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f, alpha); }

    static readonly Color CBg = Rgb(0x15171c), CCard = Rgb(0x1e2129), CLine = Rgb(0x2b3039), CTitleBg = Rgb(0x101216), CTabBar = Rgb(0x181b21);
    static readonly Color CAmber = Rgb(0xe0a458), CText = Rgb(0xe4e6ea), CMuted = Rgb(0xa0a6b0);
    static readonly Color CAlert = Rgb(0xff6ad5);   // 特别提醒（免费招募出彩 / UR）：粉紫，和成功绿、警告黄、失败红都分得开
    static readonly Color CGood = Rgb(0x5cc27c), CWarn = Rgb(0xe6b450), CBad = Rgb(0xef7a6f);
    const string HexGood = "#5cc27c", HexWarn = "#e6b450", HexBad = "#ef7a6f";

    static GUISkin skin;
    static Texture2D probe;
    static bool themeBroken;
    static readonly List<Texture2D> themeTextures = new List<Texture2D>();
    static GUIStyle sWindow, sTitleBar, sTitle, sTitleHint, sClose, sTabBar, sTab, sTabOn, sContent, sCard, sFocus, sAlert;
    static GUIStyle sHeading, sBody, sSmall, sRowName, sPrimary, sDanger, sLink, sGrip, sFooter, sBar;
    // 列表项（日常页每一项）：浅底圆角行、进行中 / 失败 / 特别提醒三种描边、胶囊开关、小号幽灵按钮、单行名字、分组标题
    static GUIStyle sItem, sItemRun, sItemBad, sItemAlert, sSwitch, sMini, sItemName, sSection, sPill;
    static readonly Dictionary<long, GUIStyle> chipCache = new Dictionary<long, GUIStyle>();
    static readonly Dictionary<long, GUIStyle> colorCache = new Dictionary<long, GUIStyle>();
    static readonly Dictionary<long, GUIStyle> headingCache = new Dictionary<long, GUIStyle>();

    // 纹理用代码生成；切场景时若被销毁（Unity 判空为 true）就整套重建
    static void EnsureTheme()
    {
        if (themeBroken) { if (sBody == null) FallbackTheme(); return; }
        if (skin != null && probe != null) return;
        try { BuildTheme(); }
        catch (Exception error)
        {
            themeBroken = true;
            if (instance != null) instance.log.LogWarning("格鲁菲终端：界面主题创建失败，退回默认样式：" + error.Message);
            DropTheme();
            FallbackTheme();
        }
    }

    static void DropTheme()
    {
        foreach (var old in themeTextures) { try { if (old != null) UnityEngine.Object.Destroy(old); } catch { } }
        themeTextures.Clear();
        try { if (skin != null) UnityEngine.Object.Destroy(skin); } catch { }
        skin = null;
        probe = null;
        colorCache.Clear();
        headingCache.Clear();
        chipCache.Clear();
    }

    // 圆角矩形（带 1 像素描边、抗锯齿），按 9 宫格拉伸；topOnly = 只圆上面两个角（标题栏）
    static Texture2D Tex(Color fill, Color edge, int radius) { return Tex(fill, edge, radius, false); }
    static Texture2D Tex(Color fill, Color edge, int radius, bool topOnly)
    {
        int size = radius * 2 + 6;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        var pixels = new Color32[size * size];
        float half = size / 2f, inner = half - radius;
        bool outline = edge != fill;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float qx = Mathf.Abs(x + 0.5f - half) - inner;
                float qy = Mathf.Abs(y + 0.5f - half) - inner;
                if (topOnly && y + 0.5f < half) qy = -radius; // 贴图 y = 0 在底部：下半部分不圆角
                float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
                float dist = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius; // < 0 在形状里
                Color c = outline ? Color.Lerp(fill, edge, Mathf.Clamp01(dist + 1.5f)) : fill;
                c.a *= Mathf.Clamp01(0.5f - dist);
                pixels[y * size + x] = c;
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply();
        themeTextures.Add(tex);
        return tex;
    }

    static void Look(GUIStyle style, Texture2D normal, Texture2D hover, Texture2D active, int border)
    {
        style.normal.background = normal;
        style.hover.background = hover ?? normal;
        style.active.background = active ?? hover ?? normal;
        style.focused.background = normal;
        style.onNormal.background = normal;
        style.onHover.background = hover ?? normal;
        style.onActive.background = active ?? hover ?? normal;
        style.onFocused.background = normal;
        style.border = new RectOffset(border, border, border, border);
    }

    static void TextColor(GUIStyle style, Color color)
    {
        style.normal.textColor = color; style.hover.textColor = color; style.active.textColor = color; style.focused.textColor = color;
        style.onNormal.textColor = color; style.onHover.textColor = color; style.onActive.textColor = color; style.onFocused.textColor = color;
    }

    static GUIStyle Plain(GUIStyle from, int size, Color color, bool bold)
    {
        var style = new GUIStyle(from);
        style.fontSize = size;
        style.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        style.wordWrap = true;
        style.richText = true;
        TextColor(style, color);
        return style;
    }

    static GUIStyle Group(Texture2D background, int border, RectOffset padding)
    {
        var style = new GUIStyle();
        if (background != null) Look(style, background, null, null, border);
        style.padding = padding;
        style.margin = new RectOffset(0, 0, 0, 0);
        return style;
    }

    static void BuildTheme()
    {
        DropTheme();
        var made = UnityEngine.Object.Instantiate(GUI.skin);
        if (made == null) throw new InvalidOperationException("复制默认皮肤失败");
        made.hideFlags = HideFlags.HideAndDontSave;
        made.name = "GruffyTerminalSkin";
        const int r = 6;

        var winTex = Tex(CBg, CLine, 8);
        var titleTex = Tex(CTitleBg, CTitleBg, 7, true);
        var tabBarTex = Tex(CTabBar, CTabBar, 0);
        var cardTex = Tex(CCard, CLine, r);
        var focusTex = Tex(CCard, CAmber, r);
        var alertTex = Tex(Rgb(0x2a1d1f), CBad, r);
        var btnTex = Tex(Rgb(0x2a2e37), Rgb(0x363b46), r);
        var btnHover = Tex(Rgb(0x343945), Rgb(0x454b58), r);
        var btnDown = Tex(Rgb(0x3d4350), Rgb(0x4d5462), r);
        var primTex = Tex(CAmber, CAmber, r);
        var primHover = Tex(Rgb(0xecb46c), Rgb(0xecb46c), r);
        var primDown = Tex(Rgb(0xc98f45), Rgb(0xc98f45), r);
        var dangerTex = Tex(Rgb(0xc0443a), Rgb(0xc0443a), r);
        var dangerHover = Tex(Rgb(0xd0503f), Rgb(0xd0503f), r);
        var dangerDown = Tex(Rgb(0xa83a31), Rgb(0xa83a31), r);
        var tabTex = Tex(CTabBar, CTabBar, 5);
        var tabHover = Tex(Rgb(0x262a33), Rgb(0x262a33), 5);
        var tabOnTex = Tex(Rgb(0x33281a), CAmber, 5);
        var linkHover = Tex(Rgb(0x2a2418), Rgb(0x2a2418), 4);
        var closeHover = Tex(Rgb(0x3a2324), Rgb(0x3a2324), 4);
        var trackTex = Tex(CTitleBg, CTitleBg, 3);
        var thumbTex = Tex(Rgb(0x3a3f4a), Rgb(0x3a3f4a), 3);
        var thumbHover = Tex(Rgb(0x4a505c), Rgb(0x4a505c), 3);
        var thumbDown = Tex(Rgb(0x565d6a), Rgb(0x565d6a), 3);
        var barTex = Tex(Rgb(0x15171c, 0.94f), Rgb(0xe0a458, 0.55f), r);

        // 皮肤自带控件：已有代码里不带样式的 GUILayout.Button / Label 也跟着换肤
        var label = made.label;
        label.fontSize = 14; label.wordWrap = true; label.richText = true;
        TextColor(label, CText);
        label.padding = new RectOffset(2, 2, 2, 2);
        label.margin = new RectOffset(2, 2, 2, 2);

        var button = made.button;
        Look(button, btnTex, btnHover, btnDown, r + 2);
        button.fontSize = 14; button.wordWrap = true; button.richText = false;
        TextColor(button, CText);
        button.hover.textColor = Color.white; button.active.textColor = Color.white;
        button.padding = new RectOffset(10, 10, 6, 6);
        button.margin = new RectOffset(3, 3, 3, 3);
        button.alignment = TextAnchor.MiddleCenter;

        Look(made.box, cardTex, null, null, r + 2);
        TextColor(made.box, CText);

        var win = made.window;
        Look(win, winTex, null, null, 10);
        win.padding = new RectOffset(1, 1, 1, 1);
        win.margin = new RectOffset(0, 0, 0, 0);
        win.contentOffset = Vector2.zero;
        TextColor(win, CText);

        var track = made.verticalScrollbar;
        Look(track, trackTex, null, null, 5);
        track.fixedWidth = 10f;
        track.margin = new RectOffset(2, 2, 2, 2);
        track.padding = new RectOffset(0, 0, 0, 0);
        var thumb = made.verticalScrollbarThumb;
        Look(thumb, thumbTex, thumbHover, thumbDown, 5);
        thumb.fixedWidth = 10f;

        sWindow = win;
        sTitleBar = Group(titleTex, 9, new RectOffset(14, 6, 0, 0));
        sTitleBar.fixedHeight = TitleHeight;
        sTitle = Plain(label, 17, CAmber, true);
        sTitle.wordWrap = false; sTitle.alignment = TextAnchor.MiddleLeft; sTitle.fixedHeight = TitleHeight;
        sTitle.margin = new RectOffset(0, 0, 0, 0); sTitle.padding = new RectOffset(0, 6, 0, 0);
        sTitleHint = Plain(label, 12, CMuted, false);
        sTitleHint.wordWrap = false; sTitleHint.alignment = TextAnchor.MiddleLeft; sTitleHint.fixedHeight = TitleHeight;
        sTitleHint.margin = new RectOffset(0, 0, 0, 0);
        sClose = Plain(label, 16, CMuted, true);
        Look(sClose, null, closeHover, closeHover, 6);
        sClose.hover.textColor = CBad; sClose.active.textColor = CBad;
        sClose.wordWrap = false; sClose.alignment = TextAnchor.MiddleCenter;
        sClose.fixedWidth = 30f; sClose.fixedHeight = 26f;
        sClose.margin = new RectOffset(0, 4, 6, 0); sClose.padding = new RectOffset(0, 0, 0, 0);

        sTabBar = Group(tabBarTex, 1, new RectOffset(8, 8, 6, 6));
        sTab = Plain(button, 14, CMuted, false);
        Look(sTab, tabTex, tabHover, tabHover, 7);
        sTab.hover.textColor = CText; sTab.active.textColor = CText;
        sTab.wordWrap = false; sTab.padding = new RectOffset(4, 4, 6, 6); sTab.margin = new RectOffset(2, 2, 0, 0);
        sTabOn = Plain(button, 14, CAmber, true);
        Look(sTabOn, tabOnTex, tabOnTex, tabOnTex, 7);
        sTabOn.wordWrap = false; sTabOn.padding = sTab.padding; sTabOn.margin = sTab.margin;

        sContent = Group(null, 0, new RectOffset(12, 8, 10, 4));
        sCard = Group(cardTex, r + 2, new RectOffset(12, 12, 10, 10));
        sFocus = Group(focusTex, r + 2, new RectOffset(12, 12, 10, 10));
        sAlert = Group(alertTex, r + 2, new RectOffset(12, 12, 10, 10));

        sHeading = Plain(label, 15, CAmber, true);
        sHeading.margin = new RectOffset(2, 2, 0, 6);
        sBody = Plain(label, 14, CText, false);
        sSmall = Plain(label, 12, CMuted, false);
        sRowName = Plain(label, 14, CText, true);
        sRowName.wordWrap = false;

        sPrimary = Plain(button, 14, Rgb(0x1a120a), true);
        Look(sPrimary, primTex, primHover, primDown, r + 2);
        sDanger = Plain(button, 14, Color.white, true);
        Look(sDanger, dangerTex, dangerHover, dangerDown, r + 2);
        sLink = Plain(button, 13, CAmber, false);
        Look(sLink, null, linkHover, linkHover, 6);
        sLink.hover.textColor = Rgb(0xf0c080);
        sLink.wordWrap = false; sLink.padding = new RectOffset(6, 6, 3, 3);

        sGrip = Plain(label, 12, CMuted, false);
        sGrip.wordWrap = false; sGrip.alignment = TextAnchor.LowerRight; sGrip.padding = new RectOffset(0, 0, 0, 0);
        sFooter = Plain(label, 11, Rgb(0x6c727c), false);
        sFooter.wordWrap = false; sFooter.clipping = TextClipping.Clip; sFooter.fixedHeight = FooterHeight;
        sFooter.padding = new RectOffset(12, 24, 1, 2); sFooter.margin = new RectOffset(0, 0, 0, 0);

        sBar = Plain(made.box, 14, CText, false);
        Look(sBar, barTex, null, null, r + 2);
        sBar.alignment = TextAnchor.MiddleCenter; sBar.richText = false;
        sBar.padding = new RectOffset(12, 12, 6, 6);

        // ---- 列表项 ----
        var itemPad = new RectOffset(10, 10, 7, 7);
        sItem = Group(Tex(Rgb(0x23262e), Rgb(0x2c313a), 5), 7, itemPad);
        sItemRun = Group(Tex(Rgb(0x2a2419), CAmber, 5), 7, itemPad);
        sItemBad = Group(Tex(Rgb(0x2a1e20), Rgb(0x8a4440), 5), 7, itemPad);
        sItemAlert = Group(Tex(Rgb(0x2b1d29), CAlert, 5), 7, itemPad);

        // 胶囊开关：关 = 灰底灰字，开 = 琥珀描边琥珀字
        sSwitch = Plain(button, 12, CMuted, true);
        sSwitch.wordWrap = false; sSwitch.alignment = TextAnchor.MiddleCenter;
        sSwitch.fixedWidth = 38f; sSwitch.fixedHeight = 22f;
        sSwitch.padding = new RectOffset(0, 0, 0, 0); sSwitch.margin = new RectOffset(0, 8, 0, 0);
        var offTex = Tex(Rgb(0x2a2e37), Rgb(0x3a3f4a), 9);
        var offHover = Tex(Rgb(0x323743), Rgb(0x4a505c), 9);
        var onTex = Tex(Rgb(0x3a2d19), CAmber, 9);
        var onHover = Tex(Rgb(0x46361d), Rgb(0xecb46c), 9);
        sSwitch.normal.background = offTex; sSwitch.hover.background = offHover; sSwitch.active.background = offHover; sSwitch.focused.background = offTex;
        sSwitch.onNormal.background = onTex; sSwitch.onHover.background = onHover; sSwitch.onActive.background = onHover; sSwitch.onFocused.background = onTex;
        sSwitch.border = new RectOffset(11, 11, 11, 11);
        sSwitch.hover.textColor = CText; sSwitch.active.textColor = CText;
        sSwitch.onNormal.textColor = CAmber; sSwitch.onHover.textColor = Rgb(0xf0c080); sSwitch.onActive.textColor = Rgb(0xf0c080); sSwitch.onFocused.textColor = CAmber;

        // 小号幽灵按钮（执行）：平时细描边，悬停变琥珀
        sMini = Plain(button, 12, CText, false);
        Look(sMini, Tex(Rgb(0x1e2129), Rgb(0x464c58), 5), Tex(Rgb(0x33281a), CAmber, 5), Tex(Rgb(0x40321c), CAmber, 5), 7);
        sMini.hover.textColor = CAmber; sMini.active.textColor = CAmber;
        sMini.wordWrap = false; sMini.alignment = TextAnchor.MiddleCenter;
        sMini.fixedWidth = 52f; sMini.fixedHeight = 22f;
        sMini.padding = new RectOffset(0, 0, 0, 0); sMini.margin = new RectOffset(8, 0, 0, 0);

        sItemName = Plain(label, 14, CText, true);
        sItemName.wordWrap = false; sItemName.clipping = TextClipping.Clip; sItemName.alignment = TextAnchor.MiddleLeft;
        sItemName.fixedHeight = 22f; sItemName.padding = new RectOffset(0, 0, 0, 0); sItemName.margin = new RectOffset(0, 0, 0, 0);

        sSection = Plain(label, 13, CAmber, true);
        sSection.wordWrap = false; sSection.margin = new RectOffset(2, 2, 8, 6);

        // 奖励小标签：「名字 ×数量」，数量琥珀色（富文本），一行排不下自动换行（DrawPills）
        sPill = Plain(label, 12, CText, false);
        Look(sPill, Tex(Rgb(0x2b3039), Rgb(0x373d48), 4), null, null, 6);
        sPill.wordWrap = false; sPill.clipping = TextClipping.Clip; sPill.alignment = TextAnchor.MiddleCenter;
        sPill.fixedHeight = 20f; sPill.padding = new RectOffset(7, 7, 1, 1); sPill.margin = new RectOffset(0, 5, 0, 5);

        skin = made;
        probe = cardTex;
    }

    // 主题建不出来时退回默认皮肤（只换字色，不画纹理），功能照常
    static void FallbackTheme()
    {
        var b = GUI.skin;
        sWindow = new GUIStyle(b.window);
        sTitleBar = Group(null, 0, new RectOffset(10, 4, 0, 0));
        sTitle = Plain(b.label, 16, CAmber, true); sTitle.wordWrap = false; sTitle.alignment = TextAnchor.MiddleLeft; sTitle.fixedHeight = TitleHeight;
        sTitleHint = Plain(b.label, 12, CMuted, false); sTitleHint.wordWrap = false; sTitleHint.alignment = TextAnchor.MiddleLeft; sTitleHint.fixedHeight = TitleHeight;
        sClose = new GUIStyle(b.button);
        sTabBar = Group(null, 0, new RectOffset(6, 6, 4, 4));
        sTab = new GUIStyle(b.button); sTab.richText = true; sTab.wordWrap = false;
        sTabOn = Plain(b.button, 14, CAmber, true); sTabOn.wordWrap = false;
        sContent = Group(null, 0, new RectOffset(8, 8, 6, 4));
        sCard = new GUIStyle(b.box); sFocus = sCard; sAlert = sCard;
        sHeading = Plain(b.label, 15, CAmber, true);
        sBody = Plain(b.label, 14, CText, false);
        sSmall = Plain(b.label, 12, CMuted, false);
        sRowName = Plain(b.label, 14, CText, true); sRowName.wordWrap = false;
        sPrimary = new GUIStyle(b.button); sPrimary.wordWrap = true;
        sDanger = new GUIStyle(b.button); sDanger.wordWrap = true;
        sLink = new GUIStyle(b.button);
        sGrip = Plain(b.label, 12, CMuted, false); sGrip.alignment = TextAnchor.LowerRight;
        sFooter = Plain(b.label, 11, CMuted, false); sFooter.wordWrap = false; sFooter.fixedHeight = FooterHeight;
        sBar = new GUIStyle(b.box); sBar.alignment = TextAnchor.MiddleCenter; sBar.wordWrap = true;
        sItem = new GUIStyle(b.box); sItemRun = sItem; sItemBad = sItem; sItemAlert = sItem;
        sSwitch = new GUIStyle(b.button); sSwitch.fixedWidth = 38f; sSwitch.fixedHeight = 22f; sSwitch.wordWrap = false;
        sMini = new GUIStyle(b.button); sMini.fixedWidth = 52f; sMini.fixedHeight = 22f; sMini.wordWrap = false;
        sItemName = Plain(b.label, 14, CText, true); sItemName.wordWrap = false; sItemName.clipping = TextClipping.Clip; sItemName.fixedHeight = 22f;
        sSection = Plain(b.label, 13, CAmber, true); sSection.wordWrap = false;
        sPill = new GUIStyle(b.box); sPill.richText = true; sPill.wordWrap = false; sPill.fixedHeight = 20f; sPill.margin = new RectOffset(0, 5, 0, 5);
    }

    // 列表项右侧的状态小字（单行、右对齐、固定宽），按颜色缓存
    static GUIStyle Chip(Color color)
    {
        long key = ColorKey(color);
        GUIStyle style;
        if (chipCache.TryGetValue(key, out style)) return style;
        style = sSmall != null ? new GUIStyle(sSmall) : new GUIStyle(GUI.skin.label);
        style.wordWrap = false; style.richText = true; style.clipping = TextClipping.Clip;
        style.alignment = TextAnchor.MiddleRight; style.fixedHeight = 22f;
        style.padding = new RectOffset(0, 0, 0, 0); style.margin = new RectOffset(4, 0, 0, 0);
        style.normal.textColor = color;
        if (sSmall != null) chipCache[key] = style;
        return style;
    }

    static long ColorKey(Color color)
    {
        Color32 c = color;
        return ((long)c.r << 24) | ((long)c.g << 16) | ((long)c.b << 8) | c.a;
    }

    // 已有代码通用的「带颜色的说明文字」：Color.white 当正文色；次要色（muted）自动用小一号字
    static GUIStyle Colored(Color color, bool bold)
    {
        if (color == Color.white) color = CText;
        long key = (ColorKey(color) << 1) | (bold ? 1L : 0L);
        GUIStyle style;
        if (colorCache.TryGetValue(key, out style)) return style;
        var from = color == CMuted ? sSmall : sBody;
        style = from != null ? new GUIStyle(from) : new GUIStyle(GUI.skin.label);
        style.wordWrap = true;
        style.richText = true;
        style.normal.textColor = color;
        style.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        if (from != null) colorCache[key] = style;
        return style;
    }

    // 分区标题
    static void Heading(string text) { GUILayout.Label(text, sHeading ?? Colored(CAmber, true)); }
    static void Heading(string text, Color color)
    {
        long key = ColorKey(color);
        GUIStyle style;
        if (!headingCache.TryGetValue(key, out style))
        {
            style = sHeading != null ? new GUIStyle(sHeading) : new GUIStyle(GUI.skin.label);
            style.normal.textColor = color;
            style.fontStyle = FontStyle.Bold;
            style.wordWrap = true;
            if (sHeading != null) headingCache[key] = style;
        }
        GUILayout.Label(text, style);
    }

    static GUIStyle PrimaryButton() { return sPrimary ?? GUI.skin.button; }
    static GUIStyle DangerButton() { return sDanger ?? GUI.skin.button; }

    // 给 FishingAssistant 的顶部浮条用同一套配色；出错返回 null（浮条退回它自己的默认样式）
    internal static GUIStyle BarStyle()
    {
        try { EnsureTheme(); return sBar; }
        catch { return null; }
    }

    // ---------- 窗口 ----------
    void OnGUI() { try { OnGUICore(); } catch (Exception error) { Guard("OnGUI", error); } }
    void OnGUICore()
    {
        var e = Event.current;
        if (e.type == EventType.KeyDown && e.keyCode == Hotkey) { visible = !visible; e.Use(); }
        if (e.type == EventType.KeyDown && e.keyCode == DailyHotkey) { ToggleDaily(); e.Use(); }
        FishingTabShown = visible && tab == TabFish;
        // 分解拦截的居中提示（GearMeltGuard.cs）：不管 F10 面板开没开都要弹，弹着时只画它、整屏挡住
        if (meltHold != null && DrawMeltGuard()) return;
        if (!visible) { Unblock(); return; }
        EnsureTheme();
        float scale = Mathf.Max(0.75f, Screen.height / 1080f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        float sw = Screen.width / scale, sh = Screen.height / scale;
        window.width = Mathf.Clamp(window.width, MinWidth, Mathf.Max(MinWidth, sw - 20f));
        window.height = Mathf.Clamp(window.height, MinHeight, Mathf.Max(MinHeight, sh - 20f));
        window.x = Mathf.Clamp(window.x, 0f, Mathf.Max(0f, sw - window.width));
        window.y = Mathf.Clamp(window.y, 0f, Mathf.Max(0f, sh - window.height));
        var before = GUI.skin;
        if (skin != null) GUI.skin = skin; // 只影响本插件这次 OnGUI（每次 OnGUI 开始 Unity 都会重置皮肤）
        window = GUI.Window(WindowId, window, DrawWindow, "", sWindow ?? GUI.skin.window);
        GUI.skin = before;
        if (e.type == EventType.Repaint)
        {
            hover = window.Contains(e.mousePosition);
            // 挡板按窗口当前的实际位置和尺寸（拖动、缩放后都跟着变）
            Block(new Rect(window.x * scale, window.y * scale, window.width * scale, window.height * scale));
        }
    }

    void DrawWindow(int id) { try { DrawWindowCore(); } catch (Exception error) { Guard("DrawWindow", error); } }
    void DrawWindowCore()
    {
        if (Event.current.type == EventType.Layout) shownDrawError = drawError != "" && Time.realtimeSinceStartup - drawErrorAt < 30f ? drawError : "";
        DrawTitleBar();
        DrawTabBar();
        DrawBanner();
        scroll = GUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
        GUILayout.BeginVertical(sContent ?? GUIStyle.none);
        try
        {
            if (shownDrawError != "") GUILayout.Label("有一块界面出错（已拦截，详情见 BepInEx 日志）：" + shownDrawError, Colored(CBad, false));
            if (!TradeEnabled && tab == TabTrade) tab = TabHome;
            if (!gameReady) Card(sAlert, "暂停", DrawPaused);
            if (gameReady || tab == TabFish)
            {
                switch (tab)
                {
                    case TabHome: DrawHomeTab(); break;
                    case TabDaily: DrawDailyTab(); break;
                    case TabGrow: DrawGrowTab(); break;
                    case TabWear: DrawWearTab(); break;
                    case TabTeam: DrawTeamTab(); break;
                    case TabBattle: DrawBattleTab(); break;
                    case TabFish: DrawFishTab(); break;
                    case TabTrade: if (TradeEnabled) DrawTradeTab(); break;
                }
            }
        }
        finally
        {
            GUI.enabled = true;
            GUILayout.EndVertical();
            GUILayout.EndScrollView();
        }
        GUILayout.Label("格鲁菲终端 · 助手 " + AssistantVersion + " · 拖标题栏移动 · 右下角拖动调大小", sFooter ?? GUI.skin.label, GUILayout.Height(FooterHeight));
        try { DrawGrip(); } catch (Exception error) { Guard("DrawGrip", error); }
        GUI.DragWindow(new Rect(0f, 0f, 10000f, TitleHeight));
    }

    void DrawTitleBar()
    {
        GUILayout.BeginHorizontal(sTitleBar ?? GUIStyle.none, GUILayout.Height(TitleHeight));
        GUILayout.Label("格鲁菲终端", sTitle ?? GUI.skin.label);
        GUILayout.Label("· " + Hotkey + " 隐藏", sTitleHint ?? GUI.skin.label);
        GUILayout.FlexibleSpace();
        if (!gameReady) GUILayout.Label("已暂停", sTitleHint ?? GUI.skin.label);
        if (GUILayout.Button("×", sClose ?? GUI.skin.button)) visible = false;
        GUILayout.EndHorizontal();
    }

    void DrawTabBar()
    {
        GUILayout.BeginHorizontal(sTabBar ?? GUIStyle.none);
        float width = Mathf.Floor((window.width - 2f - 16f - 4f * TabNames.Length - 4f) / TabNames.Length);
        for (int i = 0; i < TabNames.Length; i++)
        {
            string badge = "";
            try { badge = Badge(i); } catch { }
            string text = TabNames[i] + (badge == "" ? "" : " " + badge);
            if (GUILayout.Button(text, i == tab ? (sTabOn ?? GUI.skin.button) : (sTab ?? GUI.skin.button), GUILayout.Width(width))) SetTab(i, true);
        }
        GUILayout.EndHorizontal();
    }

    // 标签上的醒目标记：红 = 危险 / 要马上看，黄 = 有待确认或正在执行，绿 = 在运行
    static string Dot(string hex) { return skin != null ? "<color=" + hex + ">●</color>" : "●"; }
    string Badge(int t)
    {
        switch (t)
        {
            case TabDaily:
                if (dailyRunning || BgAny()) return Dot(HexGood);
                if (dailyLevel >= 2) return Dot(HexBad);
                return "";
            case TabGrow:
                if (LockAlertActive() || meltConfirm) return Dot(HexBad);
                if (opsConfirm || opsMode != 0 || VerdictUnseen()) return Dot(HexWarn);
                return "";
            case TabWear:
                if (confirmTeam >= 0 || doomConfirm || sendQueue != null || doomQueue != null || verifyKind != 0) return Dot(HexWarn);
                return "";
            case TabTeam:
                if ((TeamScreen && teamEditing && lineupChanges > 0) || (pvpMode && pvpDeck && pvpChanges > 0)) return Dot(HexWarn);
                return "";
            case TabBattle:
                if (inBattle && !pvpMode && guideTeam >= 0 && guideRounds.Count > 0) return Dot(HexWarn);
                return "";
            case TabFish:
                var fish = FishingAssistant.Current;
                if (fish != null && fish.Running) return Dot(HexGood);
                return "";
        }
        return "";
    }

    // 不在养成页时，洗已锁装备的提醒也要看得见
    void DrawBanner()
    {
        if (tab == TabGrow || !LockAlertActive()) return;
        GUILayout.BeginHorizontal(sAlert ?? GUIStyle.none);
        if (GUILayout.Button("去养成页 →", DangerButton(), GUILayout.Width(110f))) SetTab(TabGrow, true);
        GUILayout.Label("⚠ 正在洗一件已锁定（完美适配）的装备：结果出来后请选「保留原词条」", Colored(CBad, true), GUILayout.Width(Mathf.Max(120f, window.width - 160f)));
        GUILayout.EndHorizontal();
    }

    void DrawGrip()
    {
        var rect = new Rect(window.width - 18f, window.height - 18f, 16f, 16f);
        int id = GUIUtility.GetControlID(FocusType.Passive);
        var e = Event.current;
        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown:
                if (e.button == 0 && rect.Contains(e.mousePosition))
                {
                    GUIUtility.hotControl = id;
                    resizeFrom = e.mousePosition;
                    resizeSize = new Vector2(window.width, window.height);
                    e.Use();
                }
                break;
            case EventType.MouseDrag:
                if (GUIUtility.hotControl == id)
                {
                    // 缩放时窗口左上角不动，窗口内坐标可以直接相减
                    window.width = Mathf.Max(MinWidth, resizeSize.x + e.mousePosition.x - resizeFrom.x);
                    window.height = Mathf.Max(MinHeight, resizeSize.y + e.mousePosition.y - resizeFrom.y);
                    e.Use();
                }
                break;
            case EventType.MouseUp:
                if (GUIUtility.hotControl == id) { GUIUtility.hotControl = 0; e.Use(); }
                break;
            case EventType.Repaint:
                (sGrip ?? GUI.skin.label).Draw(rect, new GUIContent("◢"), false, false, false, false);
                break;
        }
    }

    // 一张卡片：出错只拦下这一块（写日志、顶部提示），不影响别的卡片和游戏
    void Card(GUIStyle style, string where, Action body)
    {
        GUILayout.BeginVertical(style ?? GUIStyle.none);
        try { body(); }
        catch (Exception error)
        {
            if (error is ExitGUIException) throw;
            drawError = where + "：" + error.Message;
            drawErrorAt = Time.realtimeSinceStartup;
            Guard("界面·" + where, error);
        }
        finally
        {
            GUI.enabled = true;
            GUILayout.EndVertical();
        }
        GUILayout.Space(8f);
    }

    // ---------- 标签与自动切页 ----------
    void SetTab(int t, bool manual)
    {
        if (!TradeEnabled && t == TabTrade)
        {
            if (tab == TabTrade) t = TabHome;
            else return;
        }
        if (t < 0 || t >= TabNames.Length) return;
        if (t != tab) { tabScroll[tab] = scroll; tab = t; scroll = tabScroll[t]; }
        if (manual) autoTab = -1;
    }

    // 自动切过去：记下切之前那一页，离开这个场景时（玩家没手动换过）再切回来
    void Auto(int t)
    {
        if (!TradeEnabled && t == TabTrade) return;
        if (autoTab < 0 || tab != autoTab) returnTab = tab;
        SetTab(t, false);
        autoTab = t;
    }

    static int TabFor(string where)
    {
        switch (where)
        {
            case "battle": case "pvp": return TabBattle;
            case "team": case "guild": case "pvpdeck": return TabTeam;
            case "fish": return TabFish;
            case "trade": return TradeEnabled ? TabTrade : -1;
        }
        return -1;
    }

    // 当前场景：只用 Update 里已经刷新好的状态和便宜的判断，每 0.5 秒一次
    string SceneNow()
    {
        var fish = FishingAssistant.Current;
        if (fish != null && fish.InScene) return "fish";
        var bpm = Bpm();
        if (bpm != null)
        {
            bool pvp = false;
            try { pvp = bpm.IsPVPMode(); } catch { }
            if (pvp) return pvpDeck ? "pvpdeck" : "pvp";
            return "battle";
        }
        if (guildUI != null) return "guild";
        if (teamUI != null) return "team";
        return "lobby";
    }

    static string SceneLabel(string where, bool editing)
    {
        switch (where)
        {
            case "fish": return "钓鱼";
            case "battle": return "战斗中";
            case "pvp": return "镜中之战（战斗）";
            case "pvpdeck": return "镜中之战 · 阵形编辑";
            case "team": return editing ? "编辑队伍（编辑模式）" : "编辑队伍";
            case "guild": return editing ? "公会战编队（编辑模式）" : "公会战编队";
            case "lobby": return "大厅 / 其他界面";
        }
        return "—";
    }

    // 只在场景变化那一刻切一次；之后玩家手动点的标签保持，不每帧抢回去
    void TrackScene()
    {
        if (!TradeEnabled && returnTab == TabTrade) returnTab = TabHome;
        if (!TradeEnabled && tab == TabTrade) tab = TabHome;
        if (requestTab >= 0) { int wanted = requestTab; requestTab = -1; Auto(wanted); }
        string now = SceneNow();
        if (now == scene) return;
        scene = now;
        int target = TabFor(now);
        if (target >= 0) Auto(target);
        else
        {
            if (autoTab >= 0 && tab == autoTab) SetTab(returnTab, false);
            autoTab = -1;
        }
    }

    bool VerdictActive() { return verdictEquip > 0 && (DateTime.Now - verdictAt).TotalMinutes <= 30; }
    bool VerdictUnseen() { return VerdictActive() && verdictSeen != verdictAt; }

    void GoRow(string name, string text, Color color, int target)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(name, sRowName ?? GUI.skin.label, GUILayout.Width(44f));
        GUILayout.Label(text, Colored(color, false), GUILayout.Width(Mathf.Max(120f, window.width - 230f)));
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("去看 →", sLink ?? GUI.skin.button, GUILayout.Width(70f))) SetTab(target, true);
        GUILayout.EndHorizontal();
    }

    static string CountText(int n) { return n < 0 ? "读取中" : n + " 件"; }

    // ---------- 各标签 ----------
    void DrawPaused()
    {
        Heading("助手已暂停", CWarn);
        GUILayout.Label(NetLost() ? NetWhy() + "。自动流程都停下了：请按游戏里的「确认」重新登录；登录后不会自己接着跑，要做什么再点一次开始。"
            : "游戏数据未载入（标题界面 / 断线中），助手已暂停；重新登录后可以接着用，停下的自动流程要再点一次开始。", Colored(Color.white, false));
        if (doomStatus != "") GUILayout.Label(doomStatus, Colored(CMuted, false));
        if (opsStatus != "") GUILayout.Label(opsStatus, Colored(CMuted, false));
    }

    void DrawHomeTab()
    {
        Card(sCard, "状态", () =>
        {
            Heading("状态");
            bool signedIn = gameReady && LoggedIn();
            GUILayout.Label("游戏数据：" + (!gameReady ? "未载入（助手暂停）" : signedIn ? "已载入" : TradeEnabled ? "已载入，还没登录（标题界面，跑商 / 跑图不读数据）" : "已载入，还没登录（标题界面）"), Colored(signedIn ? CGood : CWarn, false));
            GUILayout.Label("当前场景：" + SceneLabel(scene, teamEditing), Colored(Color.white, false));
            if (plan == null)
                GUILayout.Label("还没有配装计划：打开「格鲁菲终端.exe」，在「配队」页选一条轴同步过来，计划会自动出现在这里。", Colored(CWarn, false));
            else
            {
                DateTime created;
                bool parsed = DateTime.TryParse((string)plan["createdAt"], out created);
                GUILayout.Label("配装计划：" + (parsed ? created.ToLocalTime().ToString("MM-dd HH:mm") : "?") + " 同步", Colored(Color.white, false));
                if (parsed)
                {
                    double minutes = (DateTime.Now - created.ToLocalTime()).TotalMinutes;
                    if (minutes > 10) GUILayout.Label("计划已 " + (int)minutes + " 分钟前同步。若终端里改了队伍这里没变，请确认「格鲁菲终端」开着（顶部状态栏能看到计划同步时间）。", Colored(CWarn, false));
                }
            }
            if (planError != "") GUILayout.Label(planError, Colored(CBad, false));
            if (viewError != "") GUILayout.Label(viewError, Colored(CBad, false));
            if (rerollHook != "") GUILayout.Label(rerollHook, Colored(CBad, false));
            if (!battleHook && battleHookError != "") GUILayout.Label(battleHookError, Colored(CWarn, false));
        });

        Card(sCard, "各模块", () =>
        {
            Heading("各模块");

            string daily = dailyRunning ? "一键日常进行中：" + (dailyCurrent == null ? "" : dailyCurrent.Name)
                : BgAny() ? "后台战斗进行中：" + BgBriefAll()
                : dailyStatus != "" ? dailyStatus : "一键日常：按 " + DailyHotkey + " 开始";
            GoRow("日常", daily, dailyRunning || BgAny() ? CGood : dailyLevel >= 2 ? CBad : dailyLevel == 1 ? CWarn : Color.white, TabDaily);

            string grow; Color growColor = Color.white;
            if (LockAlertActive()) { grow = "⚠ 正在洗一件已锁定的装备"; growColor = CBad; }
            else if (opsMode != 0) { grow = "一键升级执行中" + (opsStatus != "" ? "：" + opsStatus : ""); growColor = CWarn; }
            else if (meltConfirm) { grow = "分解等你确认（不可逆）"; growColor = CBad; }
            else if (opsConfirm) { grow = "强化 + 精炼等你确认"; growColor = CWarn; }
            else if (opsPlan == null) { grow = "没有一键升级计划（终端「养成」页同步）"; growColor = CMuted; }
            else grow = "一键升级：强化 / 精炼 " + CountText(opsTodo) + "，分解 " + CountText(meltTodo);
            if (taskRows.Count > 0) grow += " · 培养 " + taskRows.Count(row => row.Done) + "/" + taskRows.Count;
            if (VerdictUnseen()) { grow += " · 有新洗练结果"; if (growColor == Color.white || growColor == CMuted) growColor = CWarn; }
            GoRow("养成", grow, growColor, TabGrow);

            string wear; Color wearColor = Color.white;
            if (sendQueue != null) { wear = "队伍穿戴中…"; wearColor = CWarn; }
            else if (doomQueue != null) { wear = "末日之书穿戴中…"; wearColor = CWarn; }
            else if (verifyKind != 0) { wear = "正在向服务器回读核对…"; wearColor = CWarn; }
            else if (confirmTeam >= 0 || doomConfirm) { wear = "穿戴等你确认"; wearColor = CWarn; }
            else
            {
                int teams = Teams().Count, need = teamCounts.Sum();
                string a = teams == 0 ? "没有队伍穿戴计划" : teams + " 队计划" + (need > 0 ? "，需换 " + need + " 件" : "，已穿好");
                string b = doomPlan == null ? "没有末日计划"
                    : doomChanges < 0 ? "末日：先进一次末日之书界面"
                    : doomChanges == 0 ? (doomTrusted ? "末日：已穿好" : "末日：未经服务器核对")
                    : "末日：需换 " + doomChanges + " 件";
                wear = a + " · " + b;
                if (teams == 0 && doomPlan == null) wearColor = CMuted;
            }
            GoRow("穿戴", wear, wearColor, TabWear);

            string team; Color teamColor = Color.white;
            if (pvpMode && pvpDeck) { team = "镜中之战" + (pvpDefense ? "防守" : "进攻") + "阵形编辑中" + (pvpChanges > 0 ? "，和攻略差 " + pvpChanges + " 处" : ""); if (pvpChanges > 0) teamColor = CWarn; }
            else if (TeamScreen) { string where = guildUI != null ? "公会战编队" : "编辑队伍"; team = !teamEditing ? where + "界面已打开（先进编辑模式）" : lineupChanges > 0 ? where + "：和计划差 " + lineupChanges + " 处" : where + "：和计划一致"; if (teamEditing && lineupChanges > 0) teamColor = CWarn; }
            else if (Lineups().Count > 0) team = "计划 " + Lineups().Count + " 队阵容，打开编辑队伍或公会战「角色编队」界面即可一键放入";
            else { team = "计划里没有阵容"; teamColor = CMuted; }
            GoRow("编队", team, teamColor, TabTeam);

            string hook = battleHook ? (battleReleased ? "战斗钩子：已退出战斗" : "战斗钩子：战斗中") : "战斗钩子：未装上（大厅可能被当成战斗）";
            var guide = GuidePlan();
            string guideText = inBattle && activeGuide != null ? "在用：" + (string)activeGuide["title"]
                : guide != null ? "攻略轴：" + (string)guide["title"] : "没有攻略轴";
            if (tactic != null) guideText += " · 战术教材 " + ((tactic["stages"] as JArray) ?? new JArray()).Count + " 关";
            GoRow("战斗", hook + " · " + guideText, battleHook ? Color.white : CWarn, TabBattle);

            var fish = FishingAssistant.Current;
            string fishText = fish == null ? "自动钓鱼没有加载"
                : fish.Running ? "自动钓鱼：开 · 钓到 " + fish.Catches + " 条"
                : fish.InScene ? "在钓鱼场景，自动钓鱼关（" + FishingAssistant.Hotkey + " 开）"
                : "自动钓鱼：关 · 不在钓鱼场景";
            GoRow("钓鱼", fishText, fish != null && fish.Running ? CGood : Color.white, TabFish);
        });
    }

    void DrawGrowTab()
    {
        bool alert = LockAlertActive();
        if (alert || lockStatus != "") Card(alert ? sAlert : sCard, "洗练提醒", () => DrawLockAlert(CBad, CMuted));
        if (VerdictActive())
        {
            if (Event.current.type == EventType.Repaint) verdictSeen = verdictAt;
            Card(sFocus, "洗练判断", DrawVerdict);
        }
        if (opsPlan != null || opsError != "") Card(meltConfirm ? sAlert : opsConfirm ? sFocus : sCard, "一键升级", () => DrawOps(CGood, CWarn, CBad, CMuted));
        else Card(sCard, "一键升级", () =>
        {
            Heading("一键升级 / 精炼 / 分解");
            GUILayout.Label("还没有一键升级计划：在格鲁菲终端「养成」页同步过来。", Colored(CMuted, false));
        });
        DrawCraftCard();   // 按锻造清单制作（DailyCraft.cs）
        Card(sCard, "培养进度", DrawProgress);
    }

    // 最新洗练结果：按配装计划判断「达标停手 / 更接近采用 / 保留原词条」
    void DrawVerdict()
    {
        var task = Tasks().FirstOrDefault(entry => (string)entry["equip"] == verdictEquip.ToString());
        var item = FindEquip(verdictEquip);
        string name = item == null ? "#" + verdictEquip : NameOf(item);
        Heading("最新洗练结果 · " + name);
        GUILayout.Label("新词条：" + string.Join(" / ", verdictSubs.Select(OptionName).ToArray()), Colored(Color.white, false));
        if (lockedGear.ContainsKey(verdictEquip) && !releasedLocks.Contains(verdictEquip))
            GUILayout.Label("✘ 这件已本地锁定（完美适配）：请选「保留原词条」", Colored(CBad, true));
        if (task == null) GUILayout.Label("这件不在当前配装计划里，无法判断。", Colored(CMuted, false));
        else
        {
            var want = ((JArray)task["targetSubs"]).Select(token => (int)token).ToList();
            var now = item == null ? new int[0] : item.BaseInfo.SubOption.Select(option => option == null || option.GroupId == 0 ? 0 : option.Id).ToArray();
            int newHit = Matched(verdictSubs, want), oldHit = Matched(now, want);
            GUILayout.Label("目标：" + string.Join(" / ", want.Select(OptionName).ToArray()) + "（" + (string)task["who"] + "）", Colored(CMuted, false));
            if (want.Count == 0) GUILayout.Label("计划里这件不需要洗练。", Colored(CMuted, false));
            else if (newHit >= want.Count) GUILayout.Label("✔ 达标：采用新词条，然后停手！", Colored(CGood, true));
            else if (newHit > oldHit) GUILayout.Label("▲ 比原来更接近（" + newHit + "/" + want.Count + " 对比原 " + oldHit + "/" + want.Count + "）：采用新词条，然后锁住命中的继续洗", Colored(CWarn, true));
            else GUILayout.Label("✘ 未达标（" + newHit + "/" + want.Count + "，原 " + oldHit + "/" + want.Count + "）：保留原词条，继续洗", Colored(CBad, true));
            var lockSlots = ((JArray)task["lockSlots"]).Select(token => (int)token).ToList();
            var used = Enumerable.Range(0, pendingLocks.Length).Where(i => pendingLocks[i]).ToList();
            if (lockSlots.Count > 0 && !lockSlots.OrderBy(x => x).SequenceEqual(used.OrderBy(x => x)))
                GUILayout.Label("提示：计划建议锁第 " + string.Join("、", lockSlots.Select(s => (s + 1).ToString()).ToArray()) + " 条（" + (string)task["lockLabel"] + "），本次锁的是 "
                    + (used.Count == 0 ? "无" : "第 " + string.Join("、", used.Select(s => (s + 1).ToString()).ToArray()) + " 条"), Colored(CWarn, false));
        }
        if (confirmNote != "") GUILayout.Label(confirmNote, Colored(CMuted, false));
    }

    void DrawProgress()
    {
        Heading("培养进度（实时读取客户端）");
        if (plan == null) { GUILayout.Label("还没有配装计划：打开「格鲁菲终端.exe」，在「配队」页选一条轴同步过来。", Colored(CMuted, false)); return; }
        foreach (var row in taskRows) GUILayout.Label(row.Text, Colored(row.Done ? CGood : Color.white, false));
        if (Tasks().Count == 0) GUILayout.Label("计划里没有需要强化 / 精炼 / 洗练的装备。", Colored(CMuted, false));
    }

    void DrawWearTab()
    {
        if (Teams().Count > 0) Card(confirmTeam >= 0 ? sFocus : sCard, "队伍穿戴", () => DrawEquip(CGood, CWarn, CBad, CMuted));
        else Card(sCard, "队伍穿戴", () =>
        {
            Heading("队伍一键穿戴");
            GUILayout.Label("还没有队伍穿戴计划：在格鲁菲终端「配队」页选轴同步过来。", Colored(CMuted, false));
        });
        if (doomPlan != null || doomError != "") Card(doomConfirm ? sFocus : sCard, "末日之书", () => DrawDoom(CGood, CWarn, CBad, CMuted));
        else Card(sCard, "末日之书", () =>
        {
            Heading("末日之书 · 一键穿戴");
            GUILayout.Label("还没有末日之书计划：在格鲁菲终端「末日之书」页同步过来。", Colored(CMuted, false));
        });
    }

    void DrawTeamTab()
    {
        bool deck = pvpMode && pvpDeck;
        if (deck) Card(pvpChanges > 0 ? sFocus : sCard, "镜中之战", () => DrawPvp(CGood, CWarn, CBad, CMuted));
        if (TeamScreen) Card(teamEditing && lineupChanges > 0 ? sFocus : sCard, "按计划上阵", DrawLineup);
        else if (!deck) Card(sCard, "按计划上阵", DrawLineupIdle);
    }

    // 按计划上阵：游戏「编辑队伍」界面开着时
    void DrawLineup()
    {
        Heading(guildUI != null ? "按计划上阵（公会战角色编队）" : "按计划上阵（编辑队伍界面）");
        if (guildUI != null)
        {
            // 公会战只有一支队：计划里有多支队时选用哪一支
            var teams = GuildTeams();
            if (teams.Count > 1)
            {
                int now = GuildTeamNow();
                GUILayout.BeginHorizontal();
                GUILayout.Label("用计划里的", Colored(Color.white, false), GUILayout.ExpandWidth(false));
                foreach (int team in teams)
                {
                    GUI.enabled = team != now;
                    if (GUILayout.Button("队伍 " + team, GUILayout.ExpandWidth(false))) { guildPlanTeam = team; lineupStatus = ""; nextView = 0f; }
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }
        }
        GUI.enabled = teamEditing && lineupChanges > 0;
        if (GUILayout.Button(lineupChanges > 0 ? "按计划放入角色（不保存，需点游戏「确认」）" : "阵容已与计划一致", PrimaryButton())) ApplyLineup();
        GUI.enabled = true;
        if (lineupStatus != "") GUILayout.Label(lineupStatus, Colored(CGood, false));
        if (!teamEditing) GUILayout.Label("先进入队伍编辑模式（出现「恢复 / 取消 / 确认」按钮）再放入。", Colored(CWarn, false));
        if (plan == null) GUILayout.Label("还没有配装计划：打开「格鲁菲终端.exe」，在「配队」页选一条轴同步过来。", Colored(CWarn, false));
        else if (Lineups().Count == 0) GUILayout.Label("计划里没有阵容：在格鲁菲终端「配队」页重新同步一次。", Colored(CWarn, false));
        foreach (var line in lineupLines) GUILayout.Label("· " + line, Colored(Color.white, false));
        GUILayout.Label("保存阵容后，到「穿戴」页一键换装备。", Colored(CMuted, false));
    }

    // 不在编辑队伍界面：说明怎么用，并列出计划阵容
    void DrawLineupIdle()
    {
        Heading("按计划上阵");
        GUILayout.Label("打开游戏的「编辑队伍」界面（魔兽讨伐）或公会战的「角色编队」界面并进入编辑模式，这里会自动切过来，出现「按计划放入角色」按钮（不保存，需点游戏「确认」）。公会战只有一支队，默认用计划里的第一队，可在这一页切换。", Colored(Color.white, false));
        if (plan == null) { GUILayout.Label("还没有配装计划：打开「格鲁菲终端.exe」，在「配队」页选一条轴同步过来。", Colored(CMuted, false)); return; }
        var lineups = Lineups();
        if (lineups.Count == 0) GUILayout.Label("计划里没有阵容：在格鲁菲终端「配队」页重新同步一次。", Colored(CMuted, false));
        foreach (var token in lineups)
        {
            var lineup = token as JObject;
            if (lineup == null) continue;
            var chars = lineup["chars"] as JArray;
            var names = chars == null ? new List<string>() : chars.Select(entry => entry is JObject ? (string)entry["name"] : null).Where(n => !string.IsNullOrEmpty(n)).ToList();
            GUILayout.Label("队伍 " + IntOr(lineup["team"], 0) + "：" + (names.Count == 0 ? "（空）" : string.Join("、", names.ToArray())), Colored(CMuted, false));
        }
        if (PvpSide("attack") != null || PvpSide("defense") != null)
            GUILayout.Label("镜中之战：进入「进攻 / 防守阵形」编辑时会自动切到这一页，出现「按攻略摆好阵形」。", Colored(CMuted, false));
    }

    void DrawBattleTab()
    {
        if (pvpMode && !pvpDeck) Card(sCard, "镜中之战", () => DrawPvp(CGood, CWarn, CBad, CMuted));
        else if (inBattle) Card(sCard, "按攻略排轴", () => DrawBattle(CGood, CWarn, CBad, CMuted));
        else Card(sCard, "战斗", DrawBattleIdle);
    }

    void DrawBattleIdle()
    {
        Heading("战斗");
        if (scene == "battle")
            GUILayout.Label("战斗中，但还没有攻略轴或战术教材可用。", Colored(CWarn, false));
        else
            GUILayout.Label("不在战斗中。进入战斗后会自动切到这一页：认出战术教材关卡，按攻略轴逐回合调整站位 / 技能服装 / 行动顺序。", Colored(Color.white, false));
        var guide = GuidePlan();
        GUILayout.Label(guide != null ? "攻略轴：" + (string)guide["title"] : "还没有攻略轴：在格鲁菲终端「配队」页选一条轴同步过来。", Colored(guide != null ? Color.white : CMuted, false));
        GUILayout.Label(tactic != null ? "战术教材：已载入 " + ((tactic["stages"] as JArray) ?? new JArray()).Count + " 关" : "还没有战术教材：在格鲁菲终端「配队 → 战术教材」同步。", Colored(tactic != null ? Color.white : CMuted, false));
        if (tacticError != "") GUILayout.Label(tacticError, Colored(CBad, false));
        if (!battleHook && battleHookError != "") GUILayout.Label(battleHookError, Colored(CWarn, false));
        if (PvpSide("attack") != null || PvpSide("defense") != null)
            GUILayout.Label("镜中之战：阵形编辑在「编队」页，战斗中这里显示攻略阵容。", Colored(CMuted, false));
    }

    void DrawFishTab()
    {
        var fish = FishingAssistant.Current;
        Card(fish != null && fish.Running ? sFocus : sCard, "自动钓鱼", () =>
        {
            Heading("自动钓鱼");
            if (fish == null) { GUILayout.Label("自动钓鱼没有加载（见 BepInEx 日志）。", Colored(CWarn, false)); return; }
            GUI.enabled = fish.InScene || fish.Running;
            if (GUILayout.Button(fish.Running ? "关闭自动钓鱼（" + FishingAssistant.Hotkey + "）" : "开启自动钓鱼（" + FishingAssistant.Hotkey + "）", fish.Running ? GUI.skin.button : PrimaryButton())) fish.Toggle();
            GUI.enabled = true;
            if (fish.GoingBack) GUILayout.Label("钓点时间到，正在自动回原钓点（这时关闭就停在码头）。", Colored(CMuted, false));
            else if (!fish.InScene) GUILayout.Label("不在钓鱼场景：进入钓鱼后按钮可用（也可以直接按 " + FishingAssistant.Hotkey + "），进入时会自动切到这一页。", Colored(CMuted, false));
            GUI.enabled = fish.CanPurge;
            if (GUILayout.Button(fish.Purging ? "正在整理鱼箱…" : "一键整理鱼箱（" + FishingAssistant.KeepRuleText() + "，其余卖掉）")) fish.PurgeNow();
            GUI.enabled = true;
            if (fish.InScene && !fish.Running && !fish.CanPurge && !fish.Purging) GUILayout.Label("正在抛竿 / 搏斗，钓完这一竿再整理。", Colored(CMuted, false));
            List<string> lines;
            try { lines = fish.ReportLines(); }
            catch (Exception error) { lines = new List<string> { "读取钓鱼状态失败：" + error.Message }; }
            for (int i = 0; i < lines.Count; i++)
                GUILayout.Label(lines[i], i == 0 ? Colored(fish.Running ? CGood : Color.white, true) : Colored(Color.white, false));
        });
        Card(sCard, "钓鱼设置", () =>
        {
            Heading("钓鱼设置");
            GUILayout.Label("连续抛竿：" + (FishingAssistant.LoopCasting ? "开" : "关（每次只钓一竿）"), Colored(Color.white, false));
            GUILayout.Label("鱼箱满了自动整理：" + (FishingAssistant.AutoSell ? "开（留品阶 ≥" + FishingAssistant.KeepGrade + (FishingAssistant.KeepExtremeOnly ? " 且带 MAX / MIN 尺寸，每种各一条" : "") + (FishingAssistant.UnlockBelowKeep ? "，其余先解锁再卖" : "，已上锁的不卖") + "）" : "关（满了就停）"), Colored(Color.white, false));
            GUILayout.Label("自动用饵团：" + (FishingAssistant.UseBait ? "开" + (FishingAssistant.BuyBait > 0 ? "，用完用钓鱼币买 " + FishingAssistant.BuyBait + " 个（只用钓鱼币）" : "，用完不买") : "关"), Colored(Color.white, false));
            GUILayout.Label("钓点时间到（被送回码头）：" + (FishingAssistant.ReturnOnTimeUp ? "自动回原钓点接着钓" : "停手"), Colored(Color.white, false));
            GUILayout.Label("改设置：F8 窗口改立即生效；格鲁菲终端「MOD」页改要下次启动游戏生效。", Colored(CMuted, false));
        });
    }
}
