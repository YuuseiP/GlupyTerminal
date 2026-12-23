using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 跑商（助手 0.1.21 起，trade-daily-plan.md §3）：流程、设置、状态、日志、F10「跑商」页、一键日常「跑商」项。
// 设置 captures/account/trade-plan.json（终端跑商页写，经 /api/trade-plan）；开始 / 停止 trade-run.json（nonce 区分）；
// 助手写 trade-status.json（状态 + 今天的出售预览）和 trade.log。
// 一轮的顺序：砍价 + 买东西（助手挑货、接管收藏、补天赋神药）→ 吸收 → 料理（缺素材先买，做今天能高价卖的菜）→ 卖（出售日）→ 偷窃 → 循环砍价（偷窃 / 砍价失败会降声望，放在出售后面）；做完关掉打开的界面，回奇幻广场。
// 某一步条件不满足（没开放、没角色、天赋神药低于下限）只跳过这一步；出错（界面找不到、核对不上）整轮停下。
public sealed partial class GearAssistant
{
    string tradePlanPath, tradeRunPath, tradeStatusPath, tradeLogPath;
    DateTime tradePlanStamp, tradeRunStamp;
    string tradeNonce = "";
    JObject tradePlan = new JObject();
    bool tradeRunning, tradeStopAsked, tradeFinishing;
    bool tradeForceStop;          // 收尾中又点了一次停止，或断线：连收尾也不做了
    string tradeNetWhy = "";      // 这一轮因断线停下的原因（TradeAbort）
    internal static bool TradeBusy;   // 给别的组件看（自动钓鱼）：跑商 / 跑图正在跑
    bool tradeOnlyRun;            // 这一轮是指定步骤单跑（trade-run.json 的 only），不是按设置跑整轮
    string tradeStep = "", tradeResult = "", tradeSource = "";
    int tradeLevel;
    DateTime tradeDay;
    long tradeCrystalFloor, tradeGoldFloor;
    readonly Dictionary<string, long> tradeTotals = new Dictionary<string, long>();
    readonly List<string> tradeLines = new List<string>();
    readonly List<string> tradeSteps = new List<string>();   // 这一轮各步的结果
    string tradeStepNote = "";                               // 这一步没事可做（或没做满）的原因，写进结果；空 = 正常做完
    readonly List<string> tradeIdle = new List<string>();    // 没事可做的步骤和原因：整轮什么都没做时直接列出来
    float tradeNextPoll, tradeNextStatus, tradeNextPreview;
    JArray tradePreview = new JArray();
    string tradePreviewNote = "";
    DailyTask tradeTask;   // 在一键日常里跑时 = 那一项
    float tradeDrainStart;   // 一键日常被挡住、等跑商收尾的起点（DailyRunner.cs）

    static readonly string[] TradeSellDefaultOn = { "dish", "ingredient" };
    static readonly string[] TradeStepIds = { "buy", "absorb", "cook", "sell", "steal", "loop", "map" };
    static readonly string[] TradeStepNames = { "砍价 + 买东西", "吸收", "料理（缺素材先买）", "出售", "偷窃", "循环砍价", "跑图" };

    long TradeTotal(string key) { long v; return tradeTotals.TryGetValue(key, out v) ? v : 0; }

    // ---------- 每天的进账（trade-income.json） ----------
    // 每个动作（卖一种、做一道菜、买一次、偷一次、跑一张图、升一次星）做完，把金币、背包、天赋神药的实际变化记到服务器当天；
    // 一轮的合计（tradeTotals）下一轮就清掉，页面的「今天已进账」「今天收益」要靠这份。
    // got / spent = 按步骤的合计（留 60 天）；acts = 一条条动作（留 7 天）：{ t 毫秒, k 种类, name, n 数量, gold, cost, potion 花的天赋神药, items { "类型:编号": 增减 } … }。
    // 进账 = 金币变化 + 这段时间花掉的（买东西、天赋升级）；对不上的负数算花掉。换了账号（角色编号对不上）就重新记
    long tradeBookGold = -1, tradeBookSpent, tradeBookPotion = -1;
    string tradeBookStep = "";
    Dictionary<string, int> tradeBookBag;

    static JObject TradeAct(string kind, string name, long n = 0)
    {
        var act = new JObject { { "k", kind }, { "name", name } };
        if (n != 0) act["n"] = n;
        return act;
    }

    // 出售表里的食物和材料现在各有多少（装备、角色不看）
    static Dictionary<string, int> TradeBookBag()
    {
        var bag = new Dictionary<string, int>();
        foreach (var row in TradeData.Rows<SellItemTable>("SellItemTable"))
            if (row.ElementType == 5 || row.ElementType == 8) bag[row.ElementType + ":" + row.ElementId] = TradeBag(row.ElementType, row.ElementId);
        return bag;
    }

    void TradeBook(string next, JObject act = null)
    {
        try
        {
            bool live = TradeCanRead();
            long gold = live ? TradeGold() : tradeLastGold;   // 断线后读不到：用最后一次读到的
            long potion = live ? TradeCrystal() : -1;
            var bag = live ? TradeBookBag() : null;
            long spent = TradeTotal("spent") + TradeTotal("upGold");
            if (gold >= 0 && tradeBookGold >= 0)
            {
                long cost = spent - tradeBookSpent, got = gold - tradeBookGold + cost;
                if (got < 0) { cost -= got; got = 0; }
                var items = new JObject();
                bool gained = false;
                if (bag != null && tradeBookBag != null)
                    foreach (var pair in bag)
                    {
                        int was;
                        if (pair.Value < 0 || !tradeBookBag.TryGetValue(pair.Key, out was) || was < 0 || was == pair.Value) continue;
                        items[pair.Key] = pair.Value - was;
                        gained |= pair.Value > was;
                    }
                string step = tradeBookStep == "" ? "other" : tradeBookStep;
                // 没有对应动作的变化（奖励来晚了、动作中途断掉）也留一条，合计才对得上
                if (act == null && (got > 0 || cost > 0 || gained)) act = TradeAct(step, "");
                if (act != null)
                {
                    act["t"] = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
                    if (got > 0) act["gold"] = got;
                    if (cost > 0) act["cost"] = cost;
                    if (potion >= 0 && tradeBookPotion > potion) act["potion"] = tradeBookPotion - potion;
                    if (items.Count > 0) act["items"] = items;
                    TradeBookWrite(step, got, cost, act);
                }
            }
            if (gold >= 0) tradeBookGold = gold;
            if (potion >= 0) tradeBookPotion = potion;
            if (bag != null) tradeBookBag = bag;
            tradeBookSpent = spent;
        }
        catch (Exception error) { log.LogWarning("进账没记上：" + error.Message); }
        tradeBookStep = next;
    }

    void TradeBookWrite(string step, long got, long cost, JObject act)
    {
        string file = Path.Combine(Path.GetDirectoryName(tradeStatusPath), "trade-income.json");
        var chars = ὪὮὣὫὮὮὣὩὥὯὠ.ὣὥὫὤὦὡὨὢὮὩὧ;
        string account = chars == null || chars.Count == 0 ? "" : chars.Min(c => c.InvenIndex).ToString();
        JObject book = null;
        try { if (File.Exists(file)) book = JObject.Parse(File.ReadAllText(file)); } catch { }
        if (book != null && account == "") account = (string)book["account"] ?? "";
        if (book == null || (string)book["account"] != account || !(book["days"] is JObject)) book = new JObject { { "kind", "trade-income" }, { "account", account }, { "days", new JObject() } };
        var days = (JObject)book["days"];
        string key = TradeCanRead() ? TradeServerNow().ToString("yyyy-MM-dd") : tradeLastServerDay;
        if (key == "") return;
        var day = days[key] as JObject;
        if (day == null) days[key] = day = new JObject { { "got", new JObject() }, { "spent", 0 } };
        var gots = (JObject)day["got"];
        if (got > 0) gots[step] = ((long?)gots[step] ?? 0) + got;
        day["spent"] = ((long?)day["spent"] ?? 0) + cost;
        var acts = day["acts"] as JArray;
        if (acts == null) day["acts"] = acts = new JArray();
        acts.Add(act);
        var names = days.Properties().Select(p => p.Name).OrderByDescending(n => n, StringComparer.Ordinal).ToList();
        foreach (var old in names.Skip(7).Take(53)) ((JObject)days[old]).Remove("acts");
        foreach (var old in names.Skip(60)) days.Remove(old);
        book["at"] = DateTime.UtcNow.ToString("o");
        WriteAtomic(file, book.ToString(Newtonsoft.Json.Formatting.None));
    }

    void InitTrade(string folder)
    {
        tradePlanPath = Path.Combine(folder, "trade-plan.json");
        tradeRunPath = Path.Combine(folder, "trade-run.json");
        tradeStatusPath = Path.Combine(folder, "trade-status.json");
        tradeLogPath = Path.Combine(folder, "trade.log");
        // 启动时已有的 trade-run.json 只记编号不执行（重开游戏不把旧的「开始」再跑一遍），1 分钟内写的除外
        try
        {
            if (File.Exists(tradeRunPath))
            {
                var run = JObject.Parse(File.ReadAllText(tradeRunPath));
                tradeRunStamp = File.GetLastWriteTimeUtc(tradeRunPath);
                DateTime at = DateTime.MinValue;
                var atNode = run["at"];
                bool parsed = atNode != null && (atNode.Type == JTokenType.Date ? (at = (DateTime)atNode) != DateTime.MinValue
                    : DateTime.TryParse((string)atNode, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out at));
                bool fresh = parsed && Math.Abs((DateTime.UtcNow - at.ToUniversalTime()).TotalSeconds) < 60;
                if (!fresh) tradeNonce = (string)run["nonce"] ?? "";
                else tradeRunStamp = DateTime.MinValue;
            }
        }
        catch { }
    }

#if !RELEASE
    // 开发版录演示用（trade-run.json action = "panel"）：打开 F10 窗口、切到某一页、挪位置、翻到魂之盘卡片，改游戏画面大小。
    // 只动助手自己的窗口和画面尺寸，不碰游戏里的东西；改画面大小前把原来的写进 trade.log，录完照着改回去
    static bool demoSoulFocus;
    void DemoPanel(JObject data)
    {
        visible = true;
        string to = (string)data["tab"] ?? "";
        int index = to == "daily" || to == "soul" ? TabDaily : to == "trade" ? TabTrade : to == "fish" ? TabFish : to == "home" ? TabHome : -1;
        demoNoUid = data["uid"] == null || !(bool)data["uid"];
        DemoUidHook();
        if (index >= 0) { SetTab(index, true); scroll = Vector2.zero; }
        demoSoulFocus = to == "soul";
        if (data["y"] != null) scroll.y = (float)data["y"];
        var box = data["box"] as JArray;   // [x, y, 宽, 高]，按 1080 高的画面算
        if (box != null && box.Count == 4) window = new Rect((float)box[0], (float)box[1], (float)box[2], (float)box[3]);
        var size = data["size"] as JArray;   // [宽, 高, 0 窗口 / 1 全屏]
        if (size != null && size.Count == 3)
        {
            TradeSay("录演示：游戏画面 " + Screen.width + " " + Screen.height + " " + (Screen.fullScreen ? 1 : 0) + " → " + (int)size[0] + " " + (int)size[1] + " " + (int)size[2]);
            Screen.SetResolution((int)size[0], (int)size[1], (int)size[2] != 0 ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed);
        }
    }

    // 录演示时不露 UID：游戏里只有「个人信息」面板显示自己的 UID（UserInfoPanel.UpdateUID，2026-12-23 反编译核对），写上去之后马上藏掉那一行。
    // 只藏画面上的字；录完 action = "panel" 带 "uid": true 恢复
    static bool demoNoUid, demoUidHooked;
    void DemoUidHook()
    {
        if (demoUidHooked || !demoNoUid) return;
        try
        {
            new HarmonyLib.Harmony("local.browndust.demo").Patch(typeof(UserInfoPanel).GetMethod("UpdateUID"),
                null, new HarmonyLib.HarmonyMethod(typeof(GearAssistant).GetMethod("DemoNoUid", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
            demoUidHooked = true;
            TradeSay("录演示：已藏掉个人信息里的 UID");
        }
        catch (Exception error) { TradeSay("录演示：UID 没藏成（" + error.Message + "）"); }
    }

    static void DemoNoUid(UserInfoPanel __instance)
    {
        if (!demoNoUid) return;
        var text = TradeField(__instance, "_textUID") as Component;
        if (text != null) text.gameObject.SetActive(false);
    }

    // 录演示的钓鱼段：能不能开始在这里查，怎么钓在 FishingAssistant.DemoRun
    void DemoFish(float seconds)
    {
        var fish = FishingAssistant.Current;
        if (fish == null) { TradeSay("录演示：自动钓鱼没有加载"); return; }
        if (fish.DemoRunning) return;
        string why = tradeRunning || dailyRunning ? "别的自动流程还在跑" : inBattle ? "正在战斗" : !fish.InScene && !TradeCanRead() ? "还没进到游戏里" : TradeConfirmUp() ? "游戏开着确认窗" : "";
        if (why != "") { fish.DemoText = "没开始：" + why; TradeSay("录演示钓鱼没开始：" + why); return; }
        SetTab(TabFish, true);
        StartCoroutine(fish.DemoRun(Mathf.Clamp(seconds, 20f, 900f)));
    }

    // 开发版测试用（trade-run.json action = "title"）：游戏已经自动登录、标题显示「TOUCH TO START」且没有任何弹窗时，点一下开始。
    // 只点这一下（IntroUI.OnClickUI = 玩家点标题画面）；条款、登录、更新这些弹窗一律不碰
    float tradeTitleUntil, tradeTitleNext;
    void TradeTitleStart()
    {
        try
        {
            if (TradeCanRead()) { tradeTitleUntil = 0; return; }
            if (TradeConfirmUp() || NetLost() || UnityEngine.Object.FindObjectOfType<AgreementPopupUI>() != null) return;
            var intro = UnityEngine.Object.FindObjectOfType<IntroUI>();
            if (intro == null || !intro.gameObject.activeInHierarchy) return;
            var enter = TradeField(intro, "_objEnter") as GameObject;
            if (enter == null || !enter.activeInHierarchy) return;
            // 上次停在剧情还没开始的卡带（12-22 首测误入火晶片）：登录会直接播它的开场剧情，改成进镜中之战
            var user = ὪὮὣὫὮὮὣὩὥὯὠ.ὪὨὪὩὮὨὧὮὩὦὧ;
            var last = user == null ? null : ὪὮὣὫὮὮὣὩὥὯὠ.ὧὥὯὨὯὫὯὠὥὣὤ(user.LastPlayPackId);
            if (last != null && TradePackStory(last.Id) == 2 && ὪὮὣὫὮὮὣὩὥὯὠ.ὧὥὯὨὯὫὯὠὥὣὤ(3001) != null)
            {
                log.LogInfo("跑商测试：上次停在剧情没开始的卡带 " + last.Id + "，改进 3001");
                user.LastPlayPackId = 3001;
            }
            log.LogInfo("跑商测试：标题画面点一下开始");
            intro.OnClickUI();
        }
        catch (Exception error) { log.LogWarning("标题开始没点成：" + error.Message); }
    }
#endif

    void TradeSay(string text)
    {
        string line = DateTime.Now.ToString("HH:mm:ss") + " " + text;
        tradeStep = text;
        tradeLines.Add(line);
        if (tradeLines.Count > 60) tradeLines.RemoveAt(0);
        log.LogInfo("跑商：" + text);
        if (tradeTask != null) DailyLog("跑商：" + text);
        try { File.AppendAllText(tradeLogPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + text + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
#if !RELEASE
        TestSee(text);
#endif
    }

    // ---------- 设置 ----------
    bool TradeOn(string step)
    {
        var node = tradePlan[step];
        if (node == null) return step == "sell";   // 只有出售默认开
        if (node.Type == JTokenType.Boolean) return (bool)node;
        var on = node["on"];
        return on != null && on.Type == JTokenType.Boolean && (bool)on;
    }

    long TradeNum(string path, long fallback)
    {
        try { var v = tradePlan.SelectToken(path); return v == null || v.Type == JTokenType.Null ? fallback : (long)v; } catch { return fallback; }
    }

    List<int> TradeInts(string path)
    {
        var list = new List<int>();
        try { var arr = tradePlan.SelectToken(path) as JArray; if (arr != null) foreach (var x in arr) list.Add((int)x); } catch { }
        return list;
    }

    // 「允许出售多余原材料」（sellRaw，默认关，12-20 主人：「最好是不要卖原材料」）：关着时只卖做好的料理成品（dish），
    // 料理素材、吸收 / 买来的、史莱姆等原材料一律不卖；打开才按出售分类开关、做满后卖剩余。招募契约书开着也不卖
    bool TradeSellRaw() { return TradeNum("sellRaw", 0) != 0; }

    bool TradeSellCat(string cat)
    {
        if (cat == "contract") return false;   // 招募契约书是招募用的，永远不卖（12-22 主人）
        if (cat != "dish" && !TradeSellRaw()) return false;
        var cats = tradePlan["sellCats"] as JObject;
        JToken v;
        if (cats != null && cats.TryGetValue(cat, out v) && v.Type == JTokenType.Boolean) return (bool)v;
        return Array.IndexOf(TradeSellDefaultOn, cat) >= 0;
    }

    long? TradeKeep(int type, int id)
    {
        var keep = tradePlan["keep"] as JObject;
        JToken v;
        if (keep == null || !keep.TryGetValue(type + ":" + id, out v) || v.Type == JTokenType.Null) return null;
        try { return (long)v; } catch { return null; }
    }

    // ---------- 每帧：读终端文件（3 秒一次），写状态（跑的时候 1 秒，平时 5 秒） ----------
    void TickTrade()
    {
        float now = Time.realtimeSinceStartup;
        if (tradeRunning && tradeTask != null && dailyStopAsked && !tradeStopAsked) TradeStop("一键日常");   // 冷审 M1
        TradePopupTick();
        if (now >= tradeNextPoll)
        {
            tradeNextPoll = now + 3f;
            try
            {
                if (!tradeRunning && File.Exists(tradePlanPath))   // 跑的时候不换设置（冷审第三轮），停了再读新的
                {
                    var stamp = File.GetLastWriteTimeUtc(tradePlanPath);
                    if (stamp != tradePlanStamp) { tradePlan = JObject.Parse(File.ReadAllText(tradePlanPath)); tradePlanStamp = stamp; tradeNextPreview = 0; }
                }
            }
            catch (Exception error) { tradeResult = "跑商设置读取失败：" + error.Message; tradeLevel = 1; }
            try
            {
                if (File.Exists(tradeRunPath))
                {
                    var stamp = File.GetLastWriteTimeUtc(tradeRunPath);
                    if (stamp != tradeRunStamp)
                    {
                        tradeRunStamp = stamp;
                        var data = JObject.Parse(File.ReadAllText(tradeRunPath));
                        string nonce = (string)data["nonce"] ?? "";
                        if ((string)data["kind"] == "trade-run" && nonce != "" && nonce != tradeNonce)
                        {
                            tradeNonce = nonce;
                            if ((string)data["action"] == "stop")
                            {
                                TradeStop("格鲁菲终端");
#if !RELEASE
                                if (FishingAssistant.Current != null) FishingAssistant.Current.DemoStop = true;
#endif
                            }
#if !RELEASE
                            else if ((string)data["action"] == "fish") DemoFish(data["seconds"] == null ? 180f : (float)data["seconds"]);
                            else if ((string)data["action"] == "title") tradeTitleUntil = now + 180f;
                            else if ((string)data["action"] == "panel") DemoPanel(data);
                            else if ((string)data["action"] == "test") TestCommand(data);
#endif
                            else
                            {
                                var only = data["only"] as JArray;
                                StartTrade(only == null ? null : new HashSet<string>(only.Select(x => (string)x)), "格鲁菲终端");
                            }
                        }
                    }
                }
            }
            catch (Exception error) { tradeResult = "跑商开始指令读取失败：" + error.Message; tradeLevel = 1; }
        }
#if !RELEASE
        TickTest();
        if (now < tradeTitleUntil && now >= tradeTitleNext) { tradeTitleNext = now + 5f; TradeTitleStart(); }
#endif
        if (!TradeEnabled) { }   // 发布版没开放跑商：不做预览、不扫卡带
        else if (!tradeRunning && TradeCanRead() && now >= tradeNextPreview)
        {
            tradeNextPreview = now + 30f;
            try { TradePreview(); } catch (Exception error) { tradePreviewNote = "预览出错：" + error.Message; }
            try { MapPreview(); } catch (Exception error) { mapStatus = new JObject { { "error", "跑图进度出错：" + error.Message } }; }
        }
        if (TradeEnabled) try { MapPackTick(); } catch { }   // 没进过的卡带：每秒临时读一张的跑图进度
        if (now >= tradeNextStatus)
        {
            tradeNextStatus = now + (tradeRunning ? 1f : 5f);
            TradeWriteStatus();
        }
    }

    long tradeLastCrystal = -1, tradeLastGold = -1;
    string tradeLastServerDay = "";

    bool tradeStatusSeeded;

    // 启动后第一次写状态前，接上上一次文件里的好数据（预览、跑图进度、天赋神药 / 金币 / 服务器日），没读到新值之前不用空值覆盖
    void TradeSeedStatus()
    {
        tradeStatusSeeded = true;
        try
        {
            if (!File.Exists(tradeStatusPath)) return;
            var old = JObject.Parse(File.ReadAllText(tradeStatusPath));
            if (tradePreview.Count == 0 && old["preview"] is JArray) { tradePreview = (JArray)old["preview"]; tradePreviewNote = ((string)old["previewNote"] ?? "") + "（上次进游戏时算的）"; }
            var oldMap = old["map"] as JObject;
            if (mapStatus.Count == 0 && oldMap != null && ((string)oldMap["week"] ?? "") != "" && !((string)oldMap["week"]).StartsWith("1970")) mapStatus = oldMap;
            if (tradeLastCrystal < 0) tradeLastCrystal = (long?)old["crystal"] ?? -1;
            if (tradeLastGold < 0) tradeLastGold = (long?)old["gold"] ?? -1;
            if (tradeLastServerDay == "") tradeLastServerDay = (string)old["serverDay"] ?? "";
        }
        catch { }
    }

    void TradeWriteStatus()
    {
        if (!tradeStatusSeeded) TradeSeedStatus();
        try
        {
            // 读不了游戏数据时（标题 / 断线 / 加载中）沿用上一次读到的值，不用 -1 / 空值覆盖好数据
            if (TradeCanRead())
            {
                long c = TradeCrystal(), g = TradeGold();
                if (c >= 0) tradeLastCrystal = c;
                if (g >= 0) tradeLastGold = g;
                var sd = TradeServerNow();
                if (sd.Year >= 2020) tradeLastServerDay = sd.ToString("yyyy-MM-dd");
            }
            var o = J("kind", "trade-status", "canRead", TradeCanRead(), "version", AssistantVersion, "at", DateTime.UtcNow.ToString("o"), "running", tradeRunning,
                "step", tradeStep, "result", tradeResult, "level", tradeLevel, "source", tradeSource,
                "crystal", tradeLastCrystal, "gold", tradeLastGold,
                "totals", JObject.FromObject(tradeTotals), "steps", new JArray(tradeSteps.ToArray()), "lines", new JArray(tradeLines.Skip(Math.Max(0, tradeLines.Count - 30)).ToArray()),
                "preview", tradePreview, "previewNote", tradePreviewNote, "sellRaw", TradeSellRaw(), "sellRawAt", (string)tradePlan.SelectToken("sellRawAt") ?? "",
                "map", mapStatus, "mapOn", TradeOn("map"), "mapAt", (string)tradePlan.SelectToken("mapAt") ?? "", "serverDay", tradeLastServerDay);
            Directory.CreateDirectory(Path.GetDirectoryName(tradeStatusPath));
            WriteAtomic(tradeStatusPath, o.ToString(Newtonsoft.Json.Formatting.None));
        }
        catch { }
    }

    // ---------- 开始 / 停止 ----------
    void TradeBlocked(string from)
    {
        tradeResult = "跑商还没开放";
        tradeLevel = 1;
        TradeSay("跑商还没开放" + (string.IsNullOrEmpty(from) ? "" : "（" + from + "）"));
        TradeWriteStatus();
    }

    string TradeBlock()
    {
        if (!TradeEnabled) return "跑商还没开放";
        if (tradeRunning) return "跑商已经在跑";
        if (!LoggedIn()) return "还没登录";
        var fish = FishingAssistant.Current;
        if (fish != null && fish.Running) return "自动钓鱼正在进行";
        if (dailyRunning) return "一键日常正在跑（可以在一键日常里打开「跑商」一项）";
        string block = DailyBlock();
        if (block != "") return block;
        return "";
    }

    public void ToggleTrade()
    {
        if (!TradeEnabled) { TradeBlocked("F10"); return; }
        if (tradeRunning) TradeStop("F10");
        else StartTrade(null, "F10");
    }

    void TradeStop(string from)
    {
        if (!tradeRunning) return;
        if (tradeStopAsked) { tradeForceStop = true; TradeSay(from + "：再次要求停止，收尾也不做了"); return; }
        tradeStopAsked = true;
        TradeSay(from + "：要求停止，做完当前这一下就停（再点一次连收尾也跳过）");
    }

    // 断线 / 回到标题（GearAssistant.UpdateCore）：立刻停，不收尾
    void TradeAbort(string why)
    {
        if (!tradeRunning) return;
        tradeNetWhy = why;
        tradeStopAsked = tradeForceStop = true;
        MapStopWalk();
        TradeSay(why + "，跑商停下");
    }

    void StartTrade(HashSet<string> only, string from)
    {
        if (!TradeEnabled) { TradeBlocked(from); return; }
        string block = TradeBlock();
        if (block != "") { tradeResult = "没开始：" + block; tradeLevel = 1; TradeSay(tradeResult); return; }
        StartCoroutine(TradeDriver(only, from, null, null));
    }

    sealed class TradeOutcome { public string Text = ""; public int Level; public int Done; }

    IEnumerator TradeDriver(HashSet<string> only, string from, DailyTask task, TradeOutcome outcome)
    {
        if (!TradeEnabled)
        {
            TradeBlocked(from);
            if (outcome != null) { outcome.Text = "跑商还没开放"; outcome.Level = 1; }
            yield break;
        }
        tradeRunning = TradeBusy = true;
        TradePopupReset();
        tradeStopAsked = tradeForceStop = tradeFinishing = false;
        tradeNetWhy = "";
        tradeOnlyRun = only != null;
        tradeTask = task;
        tradeSource = from;
        tradeTotals.Clear();
        tradeBookGold = tradeBookPotion = -1;
        tradeBookBag = null;
        tradeBookSpent = 0;
        tradeBookStep = "";
        tradeSteps.Clear();
        tradeIdle.Clear();
        tradeStepNote = "";
        tradeLevel = 0;
        tradeResult = "";
        var result = outcome ?? new TradeOutcome();
        try
        {
            TradeSay("开始一轮跑商（" + from + "）");
            var fail = new TradeBox();
            yield return TradeRunStack(TradeMain(only, result), fail);
            if (fail.Why != "") { result.Text = fail.Why; result.Level = (int)fail.Value; }
            craftWatch = false;
            // 收尾：关界面、回奇幻广场（出错也做；收尾本身出错只记下）
            var tail = new TradeBox();
            yield return TradeRunStack(TradeFinish(), tail);
            if (tail.Why != "") TradeSay("收尾没做完：" + tail.Why);
            if (tradeNetWhy != "" && !result.Text.Contains("断线"))
            {
                // 断线时停在哪一步没说出来（或写成了「玩家点了停止」）：补上真正的原因
                bool stopped = result.Text != "" && result.Level == 0;
                result.Text = result.Text == "" ? "收尾时" + tradeNetWhy : stopped ? tradeNetWhy : result.Text + "；收尾时" + tradeNetWhy;
                result.Level = Math.Max(result.Level, stopped ? 2 : 1);
            }
            string summary = TradeSummary();
            if (summary == TradeNothing && result.Text == "" && tradeIdle.Count > 0) summary = "今天没有要做的事";   // 每一步的原因在 tradeSteps 里，紧跟着显示
            tradeResult = (result.Text != "" ? result.Text + "；" : "") + summary;
            tradeLevel = result.Level;
            TradeSay("结束：" + tradeResult);
        }
        finally
        {
            // 不管怎么结束（包括一键日常丢下它）都复位，不留「还在跑」
            TradeBook("");
            tradeRunning = TradeBusy = false;
            tradeStopAsked = tradeForceStop = tradeFinishing = false;
            tradeTask = null;
            craftWatch = false;
            tradeNextPreview = 0;
        }
        TradeWriteStatus();
    }

    string TradeSummary()
    {
        var parts = new List<string>();
        if (TradeTotal("sold") > 0) parts.Add("卖了 " + TradeTotal("sold") + " 件，进账 " + TradeTotal("income") + " 金币");
        if (TradeTotal("cooked") > 0) parts.Add("做了 " + TradeTotal("cooked") + " 份料理");
        if (TradeTotal("absorb") > 0) parts.Add("吸收 " + TradeTotal("absorb") + " 次");
        if (TradeTotal("steal") > 0) parts.Add("偷窃 " + TradeTotal("steal") + " 次" + (TradeTotal("stealGold") > 0 ? "，得 " + TradeTotal("stealGold") + " 金币" : ""));
        if (TradeTotal("bought") > 0) parts.Add("一键买了 " + TradeTotal("bought") + " 种");
        if (TradeTotal("potion") > 0) parts.Add("买天赋神药 " + TradeTotal("potion") + " 个");
        if (TradeTotal("matBought") > 0) parts.Add("买素材 " + TradeTotal("matBought") + " 个");
        if (TradeTotal("spent") > 0) parts.Add("买东西花 " + TradeTotal("spent") + " 金币");
        if (TradeTotal("discount") > 0) parts.Add("砍价 " + TradeTotal("discount") + " 次");
        if (TradeTotal("maps") > 0) parts.Add("跑图 " + TradeTotal("maps") + " 张");
        if (TradeTotal("summon") > 0) parts.Add("召集 " + TradeTotal("summon") + " 次");
        if (TradeTotal("overwhelm") > 0) parts.Add("压制 " + TradeTotal("overwhelm") + " 次");
        if (TradeTotal("picked") > 0) parts.Add("走过去拿了 " + TradeTotal("picked") + " 个");
        if (TradeTotal("speed") > 0) parts.Add("加速跑 " + TradeTotal("speed") + " 次");
        if (TradeTotal("hide") > 0) parts.Add("隐身 " + TradeTotal("hide") + " 次");
        if (TradeTotal("talentUp") > 0) parts.Add("天赋升级 " + TradeTotal("talentUp") + " 次");
        if (TradeTotal("crystal") > 0) parts.Add("共花天赋神药 " + TradeTotal("crystal"));
        return parts.Count == 0 ? TradeNothing : string.Join("，", parts.ToArray());
    }
    const string TradeNothing = "没有做任何事";

    // 这一步没事可做：写一行日志，并把原因留给结果（F10 / 终端显示「偷窃：都偷过了，12-28 09:00 起恢复」，不再只写「完成」）
    void TradeIdleSay(string why) { tradeStepNote = why; TradeSay(why); }

    // 展开嵌套协程；出错不往外抛，写进 box（Why = 原因，Value = 级别）。
    // 里层抛异常时外层的 finally 不会自己执行（外层停在 yield 上）：结束时逐层 Dispose，走路的「停住角色」才会真的做
    IEnumerator TradeRunStack(IEnumerator body, TradeBox box)
    {
        var stack = new Stack<IEnumerator>();
        stack.Push(body);
        try
        {
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                bool more;
                try { more = top.MoveNext(); }
                catch (Exception error)
                {
                    var inner = error is TradeFail ? error : (error.InnerException ?? error);
                    var tf = inner as TradeFail;
                    box.Why = inner.Message;
                    box.Value = tf != null ? tf.Level : 2;
                    if (tf == null) log.LogError(inner);
                    yield break;
                }
                if (!more) { stack.Pop(); continue; }
                var nested = top.Current as IEnumerator;
                if (nested != null) { stack.Push(nested); continue; }
                yield return top.Current;
            }
        }
        finally
        {
            while (stack.Count > 0)
            {
                var d = stack.Pop() as IDisposable;
                if (d != null) try { d.Dispose(); } catch { }
            }
        }
    }

    const int TradeHomePack = 3009;   // 跑完停在奇幻广场，不回开始时的卡带（主人 12-23 定）
    bool tradeGoHome;                // 这一轮真的开始了；没开始成的不挪动玩家

    IEnumerator TradeMain(HashSet<string> only, TradeOutcome result)
    {
        tradeGoHome = false;
        tradeDay = TradeServerNow().Date;
        tradeUpFailed.Clear();
        tradeBattleLost = false;
        tradeDiscountMine = false;
        tradeDiscountPct = 0;   // 上一轮的实际折扣不沿用（天赋可能升级了）
        tradeCrystalFloor = Math.Max(0, TradeNum("crystalFloor", 0));   // 主人 12-18：天赋神药 / 粉尘是免费的，默认不限
        tradeGoldFloor = Math.Max(0, TradeNum("goldFloor", 0));
        TradeSay("服务器日期 " + tradeDay.ToString("yyyy-MM-dd") + "，天赋神药 " + TradeCrystal() + "（保留 " + tradeCrystalFloor + "），金币 " + TradeGold() + "（保留 " + tradeGoldFloor + "）");
        if (!TradeFieldIdle()) throw new TradeFail("不在能走动的地图上，或者开着别的界面（" + TradeTopName() + "）：回到地图再开始", 1);
        tradeGoHome = true;
        TradeBook("");   // 从这里开始记
        TradeTalentCheckup();
        yield return TradeTalentUpgrades();
        for (int i = 0; i < TradeStepIds.Length; i++)
        {
            string id = TradeStepIds[i];
            if (only != null && !only.Contains(id)) continue;
            if (only == null && !TradeOn(id)) continue;
            if (!gameReady) throw new TradeFail(TradeStepNames[i] + "前" + NetWhy(), 2);
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            TradeNewDay();
            string blocked = TradeTalentBlock(id);
            if (blocked != "") { tradeIdle.Add(TradeStepNames[i] + "：" + blocked); tradeSteps.Add(TradeStepNames[i] + "：跳过（" + blocked + "）"); TradeSay("—— " + TradeStepNames[i] + " —— 跳过：" + blocked); continue; }
            TradeSay("—— " + TradeStepNames[i] + " ——");
            TradeBook(id);
            var box = new TradeBox();
            tradeStepNote = "";
            yield return TradeRunStack(TradeStepBody(id), box);
            if (box.Why == "")
            {
                if (tradeStepNote != "") tradeIdle.Add(TradeStepNames[i] + "：" + tradeStepNote);
                tradeSteps.Add(TradeStepNames[i] + "：" + (tradeStepNote != "" ? tradeStepNote : "完成"));
                result.Done++;
                yield return TradeTalentUpgrades();
                continue;
            }
            if (box.Value == 1) tradeIdle.Add(TradeStepNames[i] + "：" + box.Why);
            tradeSteps.Add(TradeStepNames[i] + "：" + box.Why);
            if (box.Value == 0) throw new TradeFail("玩家点了停止", 0);
            if (box.Value >= 2) throw new TradeFail(TradeStepNames[i] + "出错：" + box.Why, 2);
            TradeSay(TradeStepNames[i] + "跳过：" + box.Why);
            yield return TradeCloseAll();
        }
    }

    // 跑到一半服务器换天（北京 23:00）：按新的一天接着做，次数和出售日都重读
    bool TradeNewDay()
    {
        var today = TradeServerNow().Date;
        if (today == tradeDay) return false;
        TradeSay("服务器换天了（" + tradeDay.ToString("MM-dd") + " → " + today.ToString("MM-dd") + "），后面按新的一天做");
        tradeDay = today;
        mapTalentOut.Clear();
        mapRevealOut = mapSpeedOut = mapHideOut = false;
        mapSpeedMiss = mapHideMiss = mapHideMap = 0;
        try { tradeTalents = TradeTalent.Check(); } catch { }
        return true;
    }

    // 按今天算好的清单做到一半换天：这一步停下，不按昨天的清单接着买 / 做
    void TradeSameDay()
    {
        if (TradeServerNow().Date != tradeDay) throw new TradeFail("服务器换天了，今天的清单作废，这一步停下", 1);
    }

    // ---------- 熟练度满了自动升级（主人 12-22：「下次熟练度满了自动升星」；设置 talentUp，默认开）----------
    // 走游戏自己的按钮：天赋菜单那一项的「升级」→ 升级窗口的「升级」→ 跳过动画 → 返回。
    // 材料只认金币和天赋技能书（资源类），表里出现别的（尤其钻石）一律不升；失败只记日志，不影响后面的步骤。
    readonly HashSet<int> tradeUpFailed = new HashSet<int>();   // 这一轮升不上去的角色，不反复试

    // 对着 NPC 用的天赋（偷窃、砍价、魅惑）不在自己的天赋菜单里，要在 NPC 菜单里升（TradeOpenNpc）
    static bool TradeNpcTalent(int classType) { return classType == TalentSteal || classType == TalentDiscount || classType == 19; }

    List<TradeTalent.Holder> TradeUpgradable(bool npc)
    {
        try
        {
            return TradeTalent.Check().Values.SelectMany(e => e.Holders.Select(h => new { e.ClassType, h }))
                .Where(x => TradeNpcTalent(x.ClassType) == npc && x.h.Owned && x.h.Usable && x.h.ExpFull && x.h.MatsOk && !tradeUpFailed.Contains(x.h.CharId))
                .OrderBy(x => Array.IndexOf(TradeTalent.Relevant, x.ClassType) < 0 ? 99 : Array.IndexOf(TradeTalent.Relevant, x.ClassType)).ThenByDescending(x => x.h.Level)
                .Select(x => x.h).ToList();
        }
        catch { return new List<TradeTalent.Holder>(); }
    }

    IEnumerator TradeTalentUpgrades()
    {
        if (TradeNum("talentUp", 1) == 0) yield break;
        for (int guard = 0; guard < 30 && !tradeStopAsked; guard++)
        {
            var next = TradeUpgradable(false).FirstOrDefault();
            if (next == null) break;
            yield return TradeTalentUpgradeSafe(next, false);
        }
        if (CraftUi<TalentUpgradeUI>(false) != null || CraftUi<QuickMenuUI>(false) != null) { yield return TradeCloseTalentUp(); yield return TradeCloseAll(); }
        try { tradeTalents = TradeTalent.Check(); } catch { }   // 等级变了：次数上限、最高级的人跟着换
    }

    // 升不上去只记日志、这一轮不再试；玩家停止、确认窗关不掉照样往上报
    IEnumerator TradeTalentUpgradeSafe(TradeTalent.Holder next, bool npc)
    {
        var box = new TradeBox();
        yield return TradeRunStack(TradeTalentUpgrade(next, npc), box);
        if (box.Why == "") yield break;
        if (box.Value == 0) throw new TradeFail(box.Why, 0);
        tradeUpFailed.Add(next.CharId);
        TradeSay(next.Name + " 的天赋没升成：" + box.Why);
        yield return TradePopupWait();
        if (TradeConfirmUp()) throw new TradeFail(box.Why, 2);
        yield return TradeCloseTalentUp();
    }

    IEnumerator TradeCloseTalentUp()
    {
        for (int i = 0; i < 4; i++)
        {
            yield return TradePopupWait();
            if (TradeConfirmUp()) yield break;
            var effect = CraftUi<TalentUpgradeEffectUI>(true);
            var up = CraftUi<TalentUpgradeUI>(true);
            UIBase ui = effect != null ? (UIBase)effect : up;
            if (ui == null) yield break;
            yield return TradeUntil(4f, () => ui.CanCloseUI());
            CraftCloseUi(ui);
            yield return TradeUntil(3f, () => !ui || !ui.gameObject.activeInHierarchy);
        }
    }

    IEnumerator TradeTalentUpgrade(TradeTalent.Holder h, bool npc)
    {
        var db = ὪὮὣὫὮὮὣὩὥὯὠ.ὦὬὣὢὤὥὯὣὬὦὪ(h.InvenIndex);
        if (db == null) throw new TradeFail("读不到这个角色", 1);
        int from = db.TalentLevel;
        var growth = ὭὦὯὡὫὭὩὨὡὧὨ.ὯὨὢὮὯὨὨὦὫὬὣ(h.TalentId, from);
        if (growth == null) throw new TradeFail("读不到升级要什么材料", 1);
        long gold = 0;
        var cost = new List<string>();
        for (int i = 0; i < growth.GrowthItemType.Count; i++)
        {
            var type = (ὬὢὩὮὠὫὨὨὦὦὥ)growth.GrowthItemType[i];
            if (type != ὬὢὩὮὠὫὨὨὦὦὥ.Gold && type != ὬὢὩὮὠὫὨὨὦὦὥ.Resource) throw new TradeFail("升级要金币和技能书以外的东西（" + type + "），不自动升", 1);
            if (type == ὬὢὩὮὠὫὨὨὦὦὥ.Gold) gold += growth.GrowthItemCount[i];
            string name = "";
            try { name = AccountSnapshot.ItemName(growth.GrowthItemType[i], growth.GrowthItemId[i]); } catch { }
            cost.Add((type == ὬὢὩὮὠὫὨὨὦὦὥ.Gold ? "金币" : String.IsNullOrEmpty(name) ? "资源 " + growth.GrowthItemId[i] : name) + " " + growth.GrowthItemCount[i]);
        }
        if (TradeGold() - gold < tradeGoldFloor) throw new TradeFail("金币会低于保留的 " + tradeGoldFloor, 1);
        if (!npc) yield return TradeOpenSelfMenu();   // npc：NPC 菜单已经开着
        var item = TradeTalentItemOf(h.InvenIndex);
        if (item == null)
        {
            var menu = CraftUi<QuickMenuUI>(true);
            int index = menu == null || menu.TalentSkills == null ? -1 : menu.TalentSkills.FindIndex(x => x != null && x.ὬὬὩὫὧὩὧὪὣὥὣ == h.InvenIndex);
            var list = menu == null ? null : TradeField(menu, "_talentSkillScroll") as TheraBytes.BetterUi.gamfs.BetterLoopScrollRect;
            if (index < 0 || list == null) throw new TradeFail("天赋菜单里没有这个角色", 1);
            list.FocusToIndex(index);
            yield return TradeUntil(3f, () => TradeTalentItemOf(h.InvenIndex) != null);
            yield return new WaitForSecondsRealtime(0.3f);
            item = TradeTalentItemOf(h.InvenIndex);
        }
        var button = item == null ? null : TradeField(item, "_goRankUpButton") as GameObject;
        if (button == null || !button.activeInHierarchy) throw new TradeFail("天赋菜单里没出现「升级」按钮", 1);
        TradeGuard("点天赋「升级」");
        item.OnClickUI(button);
        yield return TradeWait("打开天赋升级窗口", 10f, () => CraftUi<TalentUpgradeUI>(true) != null, 1);
        yield return new WaitForSecondsRealtime(0.8f);
        var ui = CraftUi<TalentUpgradeUI>(true);
        var shown = TradeField(ui, "ὨὨὩὯὣὧὩὪὥὧὫ") as CharDBInfo;
        var ok = TradeField(ui, "_objUpgradeEnable") as GameObject;
        var up = TradeField(ui, "_objUpgradeButton") as GameObject;
        if (shown == null || shown.InvenIndex != h.InvenIndex) throw new TradeFail("升级窗口显示的不是这个角色", 1);
        if (ok == null || !ok.activeInHierarchy || up == null) throw new TradeFail("升级按钮是灰的", 1);
        TradeGuard("点「升级」");
        ui.OnClickUI(up);
        yield return TradeWait("等天赋升级", 20f, () => db.TalentLevel > from, 1);
        tradeTotals["talentUp"] = TradeTotal("talentUp") + 1;
        tradeTotals["upGold"] = TradeTotal("upGold") + gold;
        var act = TradeAct("up", h.Name);
        act["from"] = h.LevelName;
        act["to"] = TradeTalent.LevelName(db.TalentLevel);
        TradeBook(tradeBookStep, act);
        TradeSay("天赋升级：" + h.Name + " " + h.LevelName + " → " + TradeTalent.LevelName(db.TalentLevel) + "（花 " + string.Join("、", cost.ToArray()) + "）");
        // 动画：等「跳过」亮起来按一下，再关
        yield return TradeUntil(8f, () => CraftUi<TalentUpgradeEffectUI>(true) != null);
        var effect = CraftUi<TalentUpgradeEffectUI>(true);
        if (effect != null)
        {
            yield return TradeUntil(8f, () => { var s = TradeField(effect, "_objSkipButton") as GameObject; return s == null || s.activeInHierarchy; });
            yield return new WaitForSecondsRealtime(0.5f);
            try { effect.OnClickSkip(); } catch { }
            yield return new WaitForSecondsRealtime(0.5f);
        }
        yield return TradeCloseTalentUp();
        yield return new WaitForSecondsRealtime(0.5f);
    }

    static QuickMenuTalentSkillLoopScrollItem TradeTalentItemOf(long inven)
    {
        foreach (var item in UnityEngine.Object.FindObjectsOfType<QuickMenuTalentSkillLoopScrollItem>())
            try { if (item.gameObject.activeInHierarchy && (long)TradeField(item, "ὦὬὮὥὪὥὫὤὣὤὩ") == inven) return item; } catch { }
        return null;
    }

    // ---------- 天赋体检（TradeTalent.cs）：一轮开始前查一次，没有能用的天赋就跳过对应那步，不等走到 NPC 面前才失败 ----------
    Dictionary<int, TradeTalent.Entry> tradeTalents = new Dictionary<int, TradeTalent.Entry>();
    bool tradeNoBargain;

    void TradeTalentCheckup()
    {
        tradeNoBargain = false;
        try { tradeTalents = TradeTalent.Check(); }
        catch (Exception error) { tradeTalents = new Dictionary<int, TradeTalent.Entry>(); TradeSay("天赋体检出错（" + error.Message + "），按没体检跑"); return; }
        var parts = new List<string>();
        foreach (int type in TradeTalent.Relevant)
        {
            TradeTalent.Entry e;
            if (!tradeTalents.TryGetValue(type, out e)) continue;
            string label = TradeTalentLabel(type);
            if (e.Best == null) { parts.Add(label + " 没有能用的"); continue; }
            parts.Add(label + " " + e.Best.Name + " " + e.Best.LevelName + (e.DailyLimit > 0 && e.UsedToday >= 0 ? "（今天 " + e.UsedToday + "/" + e.DailyLimit + "）" : ""));
            foreach (var h in e.Holders.Where(h => h.Owned && h.ExpFull))
                TradeSay(h.Name + " 的" + label + "天赋熟练度满了，" + (!h.MatsOk ? "但升级材料不够，没法升" : TradeNum("talentUp", 1) == 0 ? "自动升级关着，要在角色天赋页手动升" : TradeNpcTalent(type) ? "下次打开 NPC 菜单时自动升级" : "这就自动升级"));
        }
        TradeSay("天赋体检：" + (parts.Count == 0 ? "没读到天赋" : string.Join("；", parts.ToArray())));
        if (TradeNum("buy.discount", 0) != 0 && TradeTalentWhy(16) != "") { tradeNoBargain = true; TradeSay(TradeTalentWhy(16) + "，买东西不砍价"); }
    }

    static string TradeTalentLabel(int type)
    {
        switch (type) { case 16: return "砍价"; case 1: return "偷窃"; case 4: return "吸收"; case 20: return "召集"; case 3: return "压制"; case 7: return "料理"; case 2: return "疾跑"; case 15: return "传送"; case 6: return "调查"; }
        return "天赋 " + type;
    }

    // 某种天赋用不了的原因；能用返回 ""（体检没读到天赋时不拦）
    string TradeTalentWhy(int type)
    {
        if (tradeTalents == null || tradeTalents.Count == 0) return "";
        TradeTalent.Entry e;
        string label = TradeTalentLabel(type);
        if (!tradeTalents.TryGetValue(type, out e) || e.Holders.Count == 0) return "游戏里没有带" + label + "天赋的角色";
        if (e.Best != null) return "";
        var mine = e.Holders.Where(h => h.Owned).ToList();
        if (mine.Count == 0) return "没有" + string.Join(" / ", e.Holders.Take(3).Select(h => h.Name).ToArray()) + "（带" + label + "天赋的角色）";
        return string.Join(" / ", mine.Select(h => h.Name).ToArray()) + " 体力为 0，" + label + "天赋用不了";
    }

    // 会这种天赋的角色今天合计还能用几次；没有每天次数的、没体检过的返回 -1
    int TradeTalentLeft(int type)
    {
        TradeTalent.Entry e;
        if (tradeTalents == null || !tradeTalents.TryGetValue(type, out e) || e.Counted.Count == 0) return -1;
        return e.Left;
    }

    string TradeTalentBlock(string step)
    {
        string why;
        switch (step)
        {
            case "absorb":
                why = TradeTalentWhy(4);
                if (why != "") return why + "，不吸收";
                TradeTalent.Entry e;
                if (tradeTalents.TryGetValue(4, out e) && e.DailyLimit > 0 && e.UsedToday >= e.DailyLimit) return "今天吸收次数已用完（" + e.UsedToday + "/" + e.DailyLimit + "）";
                return "";
            case "steal": why = TradeTalentWhy(1); return why == "" ? "" : why + "，不偷窃";
            case "cook": why = TradeTalentWhy(7); return why == "" ? "" : why + "，不做料理";
            case "loop": why = TradeTalentWhy(16); return why == "" ? "" : why + "，不循环砍价";
        }
        return "";
    }

    IEnumerator TradeStepBody(string id)
    {
        switch (id)
        {
            case "cook": return TradeCookStep();
            case "absorb": return TradeAbsorbStep();
            case "steal": return TradeStealStep();
            case "sell": return TradeSellStep();
            case "buy": return TradeBuyStep();
            case "loop": return TradeLoopStep();
            case "map": return MapRunStep();
        }
        return null;
    }

    IEnumerator TradeFinish()
    {
        tradeFinishing = true;   // 收尾不因「玩家点了停止」中断（再点一次才中断；战斗 / 剧情最多等 30 秒）
        try
        {
            MapStopWalk();   // 跑图途中停下：角色别接着走
            if (tradeForceStop || !gameReady) yield break;
            yield return TradeCloseAll();
            if (tradeForceStop || !gameReady || NetLost()) yield break;   // 关界面的那几帧里断线了
            if (tradeGoHome && TradePackNow() != TradeHomePack && !TradeSwitching() && !TradeConfirmUp())
            {
                if (!TradePackMovable(TradeHomePack)) { TradeSay("奇幻广场还没开放，停在现在的卡带"); yield break; }
                TradeSay("跑完了，回奇幻广场");
                yield return TradeEnterPack(TradeHomePack);
            }
        }
        finally { tradeFinishing = false; }
    }

    // ================= 出售 =================
    sealed class TradeSellLine { public SellItemTable Row; public int Shop, Count, Rate; public long Income; public string Category, Name, Note = "", KeepFor = ""; public long Owned, Keep; }

    // ================= 料理分配：做满（主人 12-19 经主控：「做料理用的都是对应吸收的或者购买的素材, 也算是免费的, 因为卖掉成品菜赚的更多」）=================
    // 出售前留素材、出售日做菜、买素材、买天赋神药都用这一份分配（终端 bd2-trade.js cookAlloc 同一套）：
    // ① 候选：学会了（料理天赋最高等级 ≥ 配方等级）、成品在出售表里且那一类开着出售（cook.list 写了就只看清单里的）；
    // ② 每份利润 = 成品出售日价 × 产出数 − 素材出售日价 × 用量之和（做成菜就不能当生料卖）；≤ 0 不做；天赋神药存货（减保留下限）够的份数按免费，
    //    超出存货、要拿金币补买药的份数每份再减 CatalystValue × 药价，不赚就停在存货够的份数；
    // ③ 按每份利润从高到低分素材（同一种素材几道菜共用时先满足利润高的）：先用背包里的；料理开了「素材不够先买」时，
    //    能在商人那买到的素材把今天还能买的量（限购剩余，不限购算无限）算进可得量，补买的部分按商人最贵可能价算，补买后每份仍赚才算；
    // ④ 份数 = 被最紧缺的素材卡住的份数；cook.max > 0 时每道最多做这么多份（默认 0 不限）；全部素材都能无限买时按单次上限（料理天赋 ValueList[1]）封顶。
    // 出售前留的量 = 分配里用背包的那部分（只卖多出来的）；出售日当天只做成品今天是出售日的那几道，份数就是分配的份数。
    sealed class TradeReserve { public long Count; public List<string> Dishes = new List<string>(); }
    sealed class TradeAlloc { public CookingTable Row; public SellItemTable Dish; public string Name, Limit = ""; public int Portions; public double Profit, Value; public Dictionary<int, long> FromBag = new Dictionary<int, long>(), FromBuy = new Dictionary<int, long>(), Caps = new Dictionary<int, long>(); }
    int tradeCookLevel = -1, tradeCookCatalyst, tradeCookOnceMax;
    float tradeCookLevelAt = -999f;

    // -1 = 读不到（异常、一个有的角色都没有），调用方按「算不出来」处理；只看有没有角色，不看体力（体力暂时 0 不该把素材卖掉）
    int TradeCookLevel()
    {
        float now = Time.realtimeSinceStartup;
        if (tradeCookLevel >= 0 && now - tradeCookLevelAt < 60f) return tradeCookLevel;
        int level = -1, catalyst = 0, once = 0;
        try
        {
            var all = tradeTalents != null && tradeTalents.Count > 0 && tradeRunning ? tradeTalents : TradeTalent.Check();
            int owned = 0;
            foreach (var x in all.Values) foreach (var h in x.Holders) if (h.Owned) owned++;
            if (owned > 0)
            {
                level = 0;
                TradeTalent.Entry e;
                if (all.TryGetValue(7, out e))
                    foreach (var h in e.Holders)
                        if (h.Owned && h.Level >= level && h.Skill != null)
                        {
                            level = h.Level;
                            catalyst = h.Skill.CatalystValue;
                            once = h.Skill.ValueList.Count > 1 ? (int)h.Skill.ValueList[1] : 0;   // 料理界面一次最多做几份（CookingUI.SetUI :159）
                        }
            }
        }
        catch { level = -1; }
        tradeCookLevel = level;
        tradeCookCatalyst = catalyst;
        tradeCookOnceMax = once;
        tradeCookLevelAt = now;
        return level;
    }

    // 出售日一个的价（同 bd2-trade.js highPrice：整包价先取整，再除以一包几个）
    static double TradeSellHigh(SellItemTable r) { return Math.Floor((double)r.PriceCount * (100 + r.HighPremiumRate) / 100.0) / Math.Max(1, r.ElementCount); }

    // cook.list：手写的料理清单，份数缺省 / 0 / null 都按 1 份（同 bd2-trade.js）
    Dictionary<int, int> TradeCookList()
    {
        var listed = new Dictionary<int, int>();
        var listNode = tradePlan.SelectToken("cook.list") as JArray;
        if (listNode != null)
            foreach (var x in listNode)
            {
                try
                {
                    int id = (int)x["id"];
                    var c = x["count"];
                    int n = c == null || c.Type == JTokenType.Null ? 1 : Math.Max(1, (int)c);
                    listed[id] = n;
                }
                catch { }
            }
        return listed;
    }

    // 天赋神药一个多少金币（商店界面里最便宜的金币天赋神药；找不到按 0）
    double TradePotionUnit()
    {
        try { var p = TradePotionProduct(); return p == null ? 0 : (double)p.PriceCount / Math.Max(1, p.ElementCount); }
        catch { return 0; }
    }

    // 今天每种素材还能在商人那买多少（能去的金币店，限购的减去已买，不限购算无限）
    const long TradeUnlimited = 1L << 40;
    // 每种素材能去的金币店（地图上有商人、卡带开放），按商人最贵可能单价从低到高；Left = 今天还能买几个（限购减已买，不限购算无限）
    sealed class TradeMatOffer { public ProductTable Product; public long UnitMax, Left, Cap; }
    Dictionary<int, List<TradeMatOffer>> TradeMatOffers()
    {
        var result = new Dictionary<int, List<TradeMatOffer>>();
        var shops = TradeData.Table<ShopTable>("ShopTable", r => r.Id);
        foreach (var p in TradeData.Products().Values)
        {
            if (p.ElementType != 5 || p.PriceType != (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold || p.PriceCount <= 0 || !shops.ContainsKey(p.GroupId) || !TradeShopReachable(shops[p.GroupId])) continue;
            long n;
            if (p.BuyMaxCount <= 0) n = TradeUnlimited;
            else
            {
                long bought = 0;
                try { var db = ὠὭὪὣὠὣὭὭὭὨὭ.ὫὯὬὥὢὣὡὮὮὭὩ(p.GroupId, p.Id); if (db != null) bought = db.BuyCount; } catch { }
                n = Math.Max(0, p.BuyMaxCount - bought) * (long)Math.Max(1, p.ElementCount);
            }
            if (n <= 0) continue;
            List<TradeMatOffer> list;
            if (!result.TryGetValue(p.ElementId, out list)) result[p.ElementId] = list = new List<TradeMatOffer>();
            list.Add(new TradeMatOffer { Product = p, UnitMax = (long)Math.Ceiling(p.PriceCount * (100 + p.PremiumRate) / 100.0 / Math.Max(1, p.ElementCount)), Left = n });
        }
        foreach (var list in result.Values) list.Sort((x, y) => x.UnitMax != y.UnitMax ? x.UnitMax.CompareTo(y.UnitMax) : x.Product.GroupId.CompareTo(y.Product.GroupId));
        return result;
    }

    Dictionary<int, long> TradeMatLeft()
    {
        var left = new Dictionary<int, long>();
        foreach (var pair in TradeMatOffers()) left[pair.Key] = Math.Min(TradeUnlimited, pair.Value.Sum(o => o.Left));
        return left;
    }

    readonly HashSet<int> tradeCookGapIds = new HashSet<int>();

    // forReserve：算出售前要留多少素材时，天赋神药一时不够不算数（药会再有，素材卖掉就没了）
    List<TradeAlloc> TradeCookAlloc(List<SellItemTable> sellRows, bool forReserve = false)
    {
        var result = new List<TradeAlloc>();
        tradeCookGapIds.Clear();
        int level = TradeCookLevel();
        if (level < 0) throw new InvalidOperationException("读不到料理天赋等级");
        if (level == 0) return result;   // 确实没有料理天赋的角色：做不了菜
        var sellBy = new Dictionary<long, SellItemTable>();
        foreach (var r in sellRows) { long k = (long)r.ElementType << 32 | (uint)r.ElementId; if (!sellBy.ContainsKey(k)) sellBy[k] = r; }
        Func<int, double> unitHigh = id => { SellItemTable r; return sellBy.TryGetValue((long)5 << 32 | (uint)id, out r) ? TradeSellHigh(r) : 0; };
        var listed = TradeCookList();
        long cap = Math.Max(0, TradeNum("cook.max", 0));
        // 0.1.25 以前终端写的 trade-plan.json 默认带 cook.max = 10（那时还没有 cook.reserve）：旧格式按「不限」，免得从 F10 / 一键日常直接开跑被卡在 10 份
        if (cap == 10 && tradePlan.SelectToken("cook.reserve") == null) cap = 0;
        bool buyOn = TradeOn("cook") && TradeNum("cook.buy", 1) != 0;
        var shopsBuy = buyOn ? TradeMatShops() : new Dictionary<int, TradeMatBuy>();
        var buyLeft = buyOn ? TradeMatLeft() : new Dictionary<int, long>();
        // 天赋神药：存货（减保留下限）够的份数按免费算（主人：砍价 / 偷窃 / 料理用的都算免费资源）；超出存货要拿金币补买的份数按金币价算
        double potion = TradePotionUnit() * tradeCookCatalyst;
        long crystal = TradeCrystal();
        long floor = Math.Max(tradeCrystalFloor, Math.Max(0, TradeNum("crystalFloor", 0)));   // 没开跑时（预览）也按设置里的保留下限算（冷审低 9）
        long stockPortions = forReserve || tradeCookCatalyst <= 0 || crystal < 0 ? long.MaxValue : Math.Max(0, crystal - floor) / tradeCookCatalyst;   // 读不到当够用，同终端（冷审低 7）
        var bag = new Dictionary<int, long>();
        Func<int, long> own = id => { long v; if (!bag.TryGetValue(id, out v)) bag[id] = v = Math.Max(0, TradeBag(5, id)); return v; };
        var cands = new List<TradeAlloc>();
        foreach (var row in TradeData.Rows<CookingTable>("CookingTable"))
        {
            if (row.TalentLevel > level || row.MaterialItemId.Count == 0) continue;
            if (listed.Count > 0 && !listed.ContainsKey(row.Id)) continue;
            if (TradeData.RecipeLearned(row.Id) == false) continue;   // 没学会的做不了，不给它留素材、不为它跑图
            SellItemTable dish;
            if (!sellBy.TryGetValue((long)5 << 32 | (uint)row.ResultItemId, out dish) || !TradeSellCat(TradeData.Category(dish))) continue;
            double value = unitHigh(row.ResultItemId) * Math.Max(1, row.ResultItemCount);
            double mat = 0;
            for (int i = 0; i < row.MaterialItemId.Count; i++) mat += unitHigh(row.MaterialItemId[i]) * (i < row.MaterialItemCount.Count ? row.MaterialItemCount[i] : 0);
            double profit = value - mat;
            if (profit <= 0) continue;
            cands.Add(new TradeAlloc { Row = row, Dish = dish, Name = TradeItemName(5, row.ResultItemId), Profit = profit, Value = value });
        }
        // 每份利润（取整）相同的，先给用的素材里背包存量最多的那道（12-19 主控：白糖先给了编号小的桑格利亚酒，哈密瓜雪酪一份做不成，哈密瓜只能卖生的）
        Func<TradeAlloc, long> stockMax = x => { long m = 0; foreach (int id in x.Row.MaterialItemId) m = Math.Max(m, own(id)); return m; };
        foreach (var a in cands.OrderByDescending(x => Math.Round(x.Profit)).ThenByDescending(stockMax).ThenBy(x => x.Row.Id).ToList())
        {
            var row = a.Row;
            int n = row.MaterialItemId.Count;
            var ids = new int[n]; var cnt = new long[n];
            for (int i = 0; i < n; i++) { ids[i] = row.MaterialItemId[i]; cnt[i] = Math.Max(1, i < row.MaterialItemCount.Count ? row.MaterialItemCount[i] : 1); }
            long kOwn = long.MaxValue, kAll = long.MaxValue;
            string limOwn = "", limAll = "";
            int limIdOwn = 0, limIdAll = 0;
            for (int i = 0; i < n; i++)
            {
                long o = own(ids[i]);
                long b = 0; if (shopsBuy.ContainsKey(ids[i])) buyLeft.TryGetValue(ids[i], out b);
                long ko = o / cnt[i], ka = Math.Min(TradeUnlimited, o + b) / cnt[i];
                if (ko < kOwn) { kOwn = ko; limOwn = TradeItemName(5, ids[i]); limIdOwn = ids[i]; }
                if (ka < kAll) { kAll = ka; limAll = TradeItemName(5, ids[i]); limIdAll = ids[i]; }
            }
            // 份数封顶（单次上限 / 清单 / cook.max）先套上，再拿封顶后的份数判断补买划不划算（12-19 冷审低 5）
            Func<long, string, KeyValuePair<long, string>> capped = (kk, lim) =>
            {
                if (kk >= TradeUnlimited / 2) { kk = tradeCookOnceMax > 0 ? tradeCookOnceMax : 10000; lim = "单次上限（素材都能无限买）"; }
                if (listed.Count > 0 && kk > listed[row.Id]) { kk = listed[row.Id]; lim = "料理清单的份数"; }
                if (cap > 0 && kk > cap) { kk = cap; lim = "份数上限 cook.max"; }
                return new KeyValuePair<long, string>(kk, lim);
            };
            var pick = capped(kOwn, limOwn);
            long k = pick.Key;
            string limit = pick.Value;
            double unitProfit = a.Profit, margin = -1;
            var tryAll = capped(kAll, limAll);
            if (tryAll.Key > k)
            {
                // 补买：背包够这么多份的素材按出售日价，不够的按商人最贵可能价，补买后每份还赚才补
                double cost = 0;
                for (int i = 0; i < n; i++)
                {
                    bool enough = own(ids[i]) >= tryAll.Key * cnt[i];
                    TradeMatBuy m;
                    cost += cnt[i] * (enough || !shopsBuy.TryGetValue(ids[i], out m) ? unitHigh(ids[i]) : Math.Max(unitHigh(ids[i]), m.UnitMax));
                }
                if (a.Value - cost > 0) { k = tryAll.Key; limit = tryAll.Value; unitProfit = margin = a.Value - cost; }
            }
            // 超出天赋神药存货的份数要拿金币买药：按补买素材后的每份利润再减药钱，不赚就停在存货够的份数（冷审低 6）
            if (k > stockPortions && unitProfit - potion <= 0) { k = stockPortions; limit = "天赋神药存货（再做要拿金币买药，就不赚了）"; }
            // 跑图排序用：卡住份数的素材（料理缺口），先跑出这种素材的图
            if (limit == limAll && limIdAll > 0) tradeCookGapIds.Add(limIdAll); else if (limit == limOwn && limIdOwn > 0) tradeCookGapIds.Add(limIdOwn);
            if (k <= 0) continue;
            stockPortions = stockPortions == long.MaxValue ? stockPortions : Math.Max(0, stockPortions - k);
            a.Portions = (int)Math.Min(int.MaxValue, k);
            a.Limit = limit;
            for (int i = 0; i < n; i++)
            {
                long use = k * cnt[i];
                long fromBag = Math.Min(own(ids[i]), use);
                bag[ids[i]] = own(ids[i]) - fromBag;
                long fb; a.FromBag.TryGetValue(ids[i], out fb); a.FromBag[ids[i]] = fb + fromBag;
                if (use > fromBag)
                {
                    long fy; a.FromBuy.TryGetValue(ids[i], out fy); a.FromBuy[ids[i]] = fy + use - fromBag;
                    long b; if (buyLeft.TryGetValue(ids[i], out b) && b < TradeUnlimited) buyLeft[ids[i]] = Math.Max(0, b - (use - fromBag));
                }
            }
            // 每个素材最多肯花多少（保本价）：最便宜那家的最贵可能价 + 这份菜剩下的利润摊到要补买的素材上；再贵的店就不买
            long boughtPer = 0;
            for (int i = 0; i < n; i++) if (a.FromBuy.ContainsKey(ids[i])) boughtPer += cnt[i];
            foreach (int id in a.FromBuy.Keys)
            {
                TradeMatBuy m;
                if (shopsBuy.TryGetValue(id, out m)) a.Caps[id] = m.UnitMax + (margin > 0 && boughtPer > 0 ? (long)Math.Floor(margin / boughtPer) : 0);
            }
            result.Add(a);
        }
        return result;
    }

    // 出售前留的素材：分配里用背包的那部分；「留给」写哪道菜、几份、卡在哪种素材上
    Dictionary<long, TradeReserve> TradeCookReserve(List<SellItemTable> sellRows)
    {
        var result = new Dictionary<long, TradeReserve>();
        if (TradeNum("cook.reserve", 1) == 0) return result;
        foreach (var a in TradeCookAlloc(sellRows, true))
            foreach (var pair in a.FromBag)
            {
                if (pair.Value <= 0) continue;
                long k = (long)5 << 32 | (uint)pair.Key;
                TradeReserve x;
                if (!result.TryGetValue(k, out x)) result[k] = x = new TradeReserve();
                x.Count += pair.Value;
                x.Dishes.Add(a.Name + " " + a.Portions + " 份（" + a.Dish.HighPremiumDay + " 号卖，卡在" + a.Limit + "）");
            }
        return result;
    }

    // 和终端 bd2-trade.js today() 同一套：出售日 = 今天的行，按分类开关、保留量、史莱姆没设保留量不卖、招募契约书永远不卖
    List<TradeSellLine> TradeSellPlan(int day, bool withSkipped)
    {
        var rows = TradeData.Table<SellItemTable>("SellItemTable", r => r.Id).Values.Where(r => r.PremiumPriceType == 1 && r.ElementType != 10).ToList();
        Dictionary<long, TradeReserve> reserve;
        string reserveError = "";
        try { reserve = TradeCookReserve(rows); }
        catch (Exception error) { reserve = new Dictionary<long, TradeReserve>(); reserveError = error.Message; }
        var list = new List<TradeSellLine>();
        foreach (var r in rows.Where(r => r.HighPremiumDay == day))
        {
            var line = new TradeSellLine { Row = r, Shop = r.HighPremiumshopId, Rate = 100 + r.HighPremiumRate, Category = TradeData.Category(r), Name = TradeItemName(r.ElementType, r.ElementId) };
            if (line.Category == "contract") continue;
            if (line.Category != "dish" && !TradeSellRaw()) continue;   // 原材料不进出售候选（「允许出售多余原材料」关着）
            line.Owned = Math.Max(0, TradeBag(r.ElementType, r.ElementId));
            if (line.Owned <= 0) continue;
            long? keep = TradeKeep(r.ElementType, r.ElementId);
            line.Keep = keep ?? 0;
            if (line.Category == "slime" && keep == null) { line.Keep = line.Owned; line.Note = "史莱姆没设保留量，不卖"; }
            TradeReserve res;
            if (reserve.TryGetValue((long)r.ElementType << 32 | (uint)r.ElementId, out res))
            {
                if (res.Count > line.Keep) line.Keep = res.Count;
                line.KeepFor = string.Join("、", res.Dishes.ToArray());
            }
            else if (reserveError != "" && line.Category != "slime" && (r.ElementType == 5 || r.ElementType == 8))
            {
                line.Keep = line.Owned;   // 算不出该留多少就先不卖，免得把做菜的素材当生料卖掉
                line.Note = "算料理要留的素材出错（" + reserveError + "），这次不卖";
            }
            int unit = Math.Max(1, r.ElementCount);
            bool on = TradeSellCat(line.Category);
            if (!on) line.Note = line.Category != "dish" && !TradeSellRaw() ? "原材料不卖（「允许出售多余原材料」关着）" : "这一类没打开出售";
            line.Count = on ? (int)Math.Max(0, (line.Owned - line.Keep) / unit * unit) : 0;
            if (unit > 1) { line.Count = 0; line.Note = "整包出售（一包 " + unit + " 个）的数量规则没核实，不自动卖"; }   // 12-22 的出售表里没有这种行
            line.Income = (long)(line.Count / unit) * r.PriceCount * line.Rate / 100;
            if (line.Count > 0 || withSkipped) list.Add(line);
        }
        return list.OrderBy(l => l.Shop).ThenByDescending(l => l.Income).ToList();
    }

    void TradePreview()
    {
        var day = TradeServerNow();
        var arr = new JArray();
        foreach (var l in TradeSellPlan(day.Day, true))
            arr.Add(J("id", l.Row.Id, "type", l.Row.ElementType, "itemId", l.Row.ElementId, "name", l.Name, "category", l.Category, "shop", l.Shop, "rate", l.Rate,
                "owned", l.Owned, "keep", l.Keep, "keepFor", l.KeepFor, "sell", l.Count, "income", l.Income, "note", l.Note));
        tradePreview = arr;
        tradePreviewNote = "服务器 " + day.ToString("MM-dd HH:mm") + " 按当前设置算的（助手每 30 秒算一次）" + (TradeSellRaw() ? "；允许出售多余原材料" : "；只卖料理成品，原材料不卖");
    }

    IEnumerator TradeSellStep()
    {
        var plan = TradeSellPlan(tradeDay.Day, false);
        if (plan.Count == 0) { TradeIdleSay("今天是出售日的东西手上没有（或都留着）"); yield break; }
        TradeSay("今天要卖 " + plan.Count + " 种，分 " + plan.Select(l => l.Shop).Distinct().Count() + " 家店，预计 " + plan.Sum(l => l.Income) + " 金币");
        foreach (var group in plan.GroupBy(l => l.Shop))
        {
            var open = new TradeBox();
            yield return TradeRunStack(TradeOpenShop(group.Key, false), open);
            if (open.Why != "")
            {
                if (open.Value != 1) throw new TradeFail(open.Why, (int)open.Value);
                TradeSay("商店 " + group.Key + " 打不开，这家店的不卖：" + open.Why);   // 一家店打不开只跳过这一家
                yield return TradeCloseAll();
                continue;
            }
            foreach (var line in group)
            {
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                // 卖前再读一次背包和保留量（料理 / 吸收可能刚改了数量）
                long owned = Math.Max(0, TradeBag(line.Row.ElementType, line.Row.ElementId));
                int unit = Math.Max(1, line.Row.ElementCount);
                int count = (int)Math.Min(line.Count, Math.Max(0, (owned - line.Keep) / unit * unit));
                if (count <= 0) continue;
                var got = new TradeBox();
                var box = new TradeBox();
                yield return TradeRunStack(TradeSellOne(group.Key, line.Row, count, line.Rate, got), box);
                tradeTotals["sold"] = TradeTotal("sold") + got.Count;
                tradeTotals["income"] = TradeTotal("income") + got.Value;
                if (got.Count > 0)
                {
                    var act = TradeAct("sell", line.Name, got.Count);
                    act["id"] = line.Row.ElementType + ":" + line.Row.ElementId;
                    act["cat"] = line.Category;
                    act["rate"] = line.Rate;
                    TradeBook("sell", act);
                }
                if (box.Why != "")
                {
                    if (box.Value != 1) throw new TradeFail(box.Why, (int)box.Value);
                    TradeSay(line.Name + " 跳过：" + box.Why);   // 一件卖不了（倍率不对、按钮灰）只跳过这一件
                    if (box.Why.Contains("页签")) break;
                    continue;
                }
                if (got.Why != "") TradeSay(line.Name + "：" + got.Why);
            }
            yield return TradeCloseAll();
        }
    }

    // ================= 砍价 + 买东西 =================
    // 主人 12-19：「去任意商店砍价一次就可以一次性买完所有我想买的东西, 那么就只买最合适的」；
    // 「每天价格最低的商品是会变的,所以说应该重新做购买逻辑」。
    // 价格（ShopUI.cs:1123-1150）：不砍价 = 表价 × 当天倍率（种子算，每家店每天不同）× 声望折扣；
    // 砍过价 = 表价 × (100 − 砍价折扣)%，替换掉当天倍率，对商店界面里所有卡带店都生效，「不可砍价」的不进一键购买。
    // 做法：拿到当天种子 → 「砍价」「不砍价」两套各算一张采购单（每种素材按今天价格从低到高挑店，每家买到限购，
    // 不够换下一家，贵到不赚钱就停）→ 挑净收益高的那套 → 整家买光的设成游戏收藏（只设这一份，原收藏记下、买完恢复）→
    // 一键购买一次 → 只买一部分的（料理差几个）在单件购买窗按数量买 → 核对背包和已买数。
    // 天赋神药（buy.potion 默认开）：这一轮吸收 / 偷窃 / 砍价要用的不够，就在单件购买窗按缺口买（金币买的算免费资源）。
    sealed class TradeNeed { public int Item; public long Cook, CookCap, SellUnit; public string Name; }
    sealed class TradeOffer { public ProductTable Row; public int Shop, Unit, Left, Rate; public bool Unlimited; }
    sealed class TradeLot { public TradeOffer Offer; public int Packs, Units, Rank; public long PackPrice, Cost, Benefit; public bool Whole; public string Name, Why; }
    sealed class TradeSheet { public List<TradeLot> Lots = new List<TradeLot>(); public int Pct; public long Cost, Score; }

    // 一家店一包的价格：pct = 0 不砍价（表价 × 当天倍率），> 0 砍过价（表价 × (100 − pct)%）；和 ShopUI.cs:1132-1137 同样取整
    static long TradePackPrice(TradeOffer o, int pct)
    {
        if (pct > 0) return (int)((float)o.Row.PriceCount * ((float)(100 - pct) / 100f));
        return (int)((float)(o.Row.PriceCount * o.Rate) / 100f);
    }

    // 采购单核心（终端 bd2-trade.js procure() 是同一套，改一边要改另一边）：
    // 每种要买的东西，按今天每个的单价从低到高挑店；先补料理缺的（单价不超过料理利润按的上限），再补今天直接高价卖的（单价低于今天卖价）；
    // 每家最多买到限购剩余；能整家买光的走收藏，料理只差几个的买一部分；最后按金币预算从净收益高的往下留
    static TradeSheet TradeProcure(List<TradeNeed> needs, List<TradeOffer> offers, int pct, long budget)
    {
        var sheet = new TradeSheet { Pct = pct };
        var lots = new List<TradeLot>();
        foreach (var need in needs)
        {
            var cands = offers.Where(o => o.Row.ElementId == need.Item && o.Left > 0 && (pct == 0 || o.Row.NoBargain != 1))
                .Select(o => new { o, pack = TradePackPrice(o, pct) })
                .OrderBy(x => (double)x.pack / x.o.Unit).ThenBy(x => x.o.Shop).ThenBy(x => x.o.Row.Id).ToList();
            long cook = need.Cook;
            int rank = 0;
            foreach (var c in cands)
            {
                double each = (double)c.pack / c.o.Unit;
                bool cookOk = cook > 0 && each <= need.CookCap;
                bool sellOk = need.SellUnit > 0 && each < need.SellUnit && !c.o.Unlimited;
                if (!cookOk && !sellOk) { if (c.o.Unlimited) continue; break; }   // 后面的只会更贵（不限购的只是不能拿来卖，跳过它看下一家）
                int packs = sellOk ? c.o.Left : (int)Math.Min(c.o.Left, (cook + c.o.Unit - 1) / c.o.Unit);
                if (packs <= 0) continue;
                int units = packs * c.o.Unit;
                long cookUnits = Math.Min(units, Math.Max(0, cook));
                var lot = new TradeLot { Offer = c.o, Packs = packs, Units = units, PackPrice = c.pack, Cost = c.pack * packs, Whole = packs == c.o.Left && !c.o.Unlimited, Name = need.Name, Rank = rank };
                lot.Benefit = cookUnits * need.CookCap + (units - cookUnits) * (sellOk ? need.SellUnit : 0);
                lot.Why = (rank == 0 ? "今天最低价" : "前 " + rank + " 家限购买满了，换下一家") + "；" + (cookUnits > 0 ? "料理缺 " + cookUnits : "") + (cookUnits > 0 && units > cookUnits ? "，" : "") + (units > cookUnits ? (sellOk ? "今天卖 " + need.SellUnit + "/个" : "整包多出 " + (units - cookUnits)) : "");
                lots.Add(lot);
                cook -= units;
                rank++;
                if (!sellOk && cook <= 0) break;
            }
        }
        long left = Math.Max(0, budget);
        foreach (var lot in lots.OrderByDescending(l => l.Benefit - l.Cost).ThenBy(l => l.Rank))
        {
            if (lot.Cost > left) continue;
            left -= lot.Cost;
            sheet.Lots.Add(lot);
            sheet.Cost += lot.Cost;
            sheet.Score += lot.Benefit - lot.Cost;
        }
        sheet.Lots = sheet.Lots.OrderBy(l => l.Name).ThenBy(l => l.Rank).ToList();
        return sheet;
    }

    // 要买什么：① 料理缺的素材（cook.max > 0 才买）② 今天出售日能高价卖的食材
    List<TradeNeed> TradeNeeds(HashSet<int> cookReady)
    {
        var map = new Dictionary<int, TradeNeed>();
        Func<int, TradeNeed> get = id => { TradeNeed n; if (!map.TryGetValue(id, out n)) map[id] = n = new TradeNeed { Item = id, Name = TradeItemName(5, id) }; return n; };
        int day = tradeDay == default(DateTime) ? TradeServerNow().Day : tradeDay.Day;
        if (cookReady != null)
        {
            // 料理要补买的 = 分配（做满）里今天出售日那几道的 FromBuy；不再拿整个背包去比（背包里有留给别的菜的，冷审高 1）
            var caps = TradeMatShops();
            var want = new Dictionary<int, long>();
            var capBy = new Dictionary<int, long>();
            foreach (var line in TradeCookPlan().Where(l => cookReady.Contains(l.Row.Id)))
                foreach (var pair in line.FromBuy)
                {
                    long w, c, c0;
                    want.TryGetValue(pair.Key, out w); want[pair.Key] = w + pair.Value;
                    if (line.Caps.TryGetValue(pair.Key, out c)) capBy[pair.Key] = capBy.TryGetValue(pair.Key, out c0) ? Math.Min(c0, c) : c;   // 几道菜都要的按最低的保本价
                }
            foreach (var pair in want)
            {
                TradeMatBuy cap;
                if (pair.Value <= 0 || !caps.TryGetValue(pair.Key, out cap)) continue;
                var n = get(pair.Key);
                n.Cook = pair.Value;
                long most;
                n.CookCap = capBy.TryGetValue(pair.Key, out most) ? most : cap.UnitMax;
            }
        }
#if !RELEASE
        // 录演示用（trade-plan.json demoBuy = [{id, count}]，页面上没有）：指定买几个素材，一样最多 50 个，不管今天划不划算
        var demoBuy = tradePlan.SelectToken("demoBuy") as JArray;
        if (demoBuy != null)
        {
            var demoShops = TradeMatShops();
            foreach (var x in demoBuy)
            {
                TradeMatBuy shop;
                int id = (int?)x["id"] ?? 0, count = Math.Min(50, (int?)x["count"] ?? 0);
                if (count <= 0 || !demoShops.TryGetValue(id, out shop)) continue;
                var n = get(id);
                n.Cook = Math.Max(n.Cook, count);
                n.CookCap = Math.Max(n.CookCap, shop.UnitMax);
            }
        }
#endif
        if (TradeOn("sell"))
            foreach (var r in TradeData.Table<SellItemTable>("SellItemTable", r => r.Id).Values)
                if (r.PremiumPriceType == 1 && r.ElementType == 5 && r.HighPremiumDay == day && TradeSellCat(TradeData.Category(r)) && TradeKeep(5, r.ElementId) == null)
                    get(r.ElementId).SellUnit = (long)r.PriceCount * (100 + r.HighPremiumRate) / 100 / Math.Max(1, r.ElementCount);
        return map.Values.Where(n => n.Cook > 0 || n.SellUnit > 0).ToList();
    }

    // 今天各店的金币食材（商店界面里列得出来的店；钻石 / 抽卡的不碰）
    List<TradeOffer> TradeOffers()
    {
        int seed = TradeData.ShopSeed();
        var result = new List<TradeOffer>();
        var shops = TradeData.Table<ShopTable>("ShopTable", r => r.Id);
        foreach (var p in TradeData.Products().Values)
        {
            if (p.ElementType != 5 || p.PriceType != (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold || p.PriceCount <= 0) continue;
            ShopTable shop;
            if (!shops.TryGetValue(p.GroupId, out shop) || !TradeShopInUi(shop)) continue;
            if (TradePaidWhy(p.PriceType, p.PriceId, p.ElementType, p.ElementId) != "") continue;
            if (p.ReputationType > 0 && !TradeRepGood(shop.PackId)) continue;   // 声望没到「好」游戏会把购买按钮置灰（ShopPopupUI.cs:1771-1781）
            bool unlimited = p.BuyMaxCount <= 0;
            int left = 9999;
            if (!unlimited)
            {
                ProductDBInfo db = null;
                try { db = ὠὭὪὣὠὣὭὭὭὨὭ.ὫὯὬὥὢὣὡὮὮὭὩ(p.GroupId, p.Id); } catch { }
                left = p.BuyMaxCount - (db == null ? 0 : db.BuyCount);
            }
            result.Add(new TradeOffer { Row = p, Shop = p.GroupId, Unit = Math.Max(1, p.ElementCount), Left = left, Unlimited = unlimited, Rate = TradeData.BuyRate(p, seed) });
        }
        return result;
    }

    static bool TradeRepGood(int packId)
    {
        try
        {
            int mapGroupId = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ.ὮὮὧὧὩὤὯὥὢὦὤ.MapGroupId;
            return ὮὨὢὥὤὫὯὮὭὤὣ.ὯὥὣὭὮὡὯὠὨὭὦ.ὩὥὩὯὧὤὩὯὨὨὪ(mapGroupId, packId) == Define_ReputationState.ReputationStateGood;
        }
        catch { return false; }
    }

    // 砍价折扣（%）：砍过价后读商店界面里的折扣；没砍过用上次记下的，再没有就按砍价天赋表里最小的一档（偏保守）
    int tradeDiscountPct;
    int TradeDiscountGuess()
    {
        if (tradeDiscountPct > 0) return tradeDiscountPct;
        TradeTalent.Entry talent;   // 体检读到的砍价天赋这一级的折扣（ValueList[1]）
        if (tradeTalents != null && tradeTalents.TryGetValue(16, out talent) && talent.Best != null && talent.Best.Skill != null && talent.Best.Skill.ValueList.Count > 1)
        {
            int pct = (int)Math.Round(talent.Best.Skill.ValueList[1]);
            if (pct > 0 && pct < 100) return pct;
        }
        var rows = TradeData.Rows<TalentSkillTable>("TalentSkillTable").Where(r => r.ClassType == TalentDiscount && r.ValueList.Count > 1).Select(r => (int)Math.Round(r.ValueList[1])).Where(v => v > 0 && v < 100).ToList();
        return rows.Count == 0 ? 0 : rows.Min();
    }

    static bool TradeShopDiscounted() { try { return ὠὭὪὣὠὣὭὭὭὨὭ.ὥὣὪὢὤὣὨὨὯὭὬ; } catch { return false; } }

    void TradeSayPlan(TradeSheet sheet)
    {
        var shops = TradeData.Table<ShopTable>("ShopTable", r => r.Id);
        TradeSay("今天的采购单（" + (sheet.Pct > 0 ? "砍价 " + sheet.Pct + "%" : "不砍价，按今天各店价") + "，共 " + sheet.Cost + " 金币，预计净赚 " + sheet.Score + "）：");
        foreach (var l in sheet.Lots)
        {
            ShopTable s; shops.TryGetValue(l.Offer.Shop, out s);
            TradeSay("  " + l.Name + " ×" + l.Units + " @ " + (s == null ? "商店 " + l.Offer.Shop : TradePackName(s.PackId) + "（店 " + l.Offer.Shop + "）") + "，每个 " + Math.Round((double)l.PackPrice / l.Offer.Unit, 1) + "，" + (l.Whole ? "收藏一键买" : "单件买") + "；" + l.Why);
        }
    }

    IEnumerator TradeBuyStep()
    {
        bool takeover = TradeNum("buy.takeover", 1) != 0, discount = TradeNum("buy.discount", 0) != 0 && !tradeNoBargain;
        Dictionary<int, HashSet<int>> mine = null;
        try { mine = ὠὭὪὣὠὣὭὭὭὨὭ.ὯὯὮὭὪὠὩὠὪὣὨ(); } catch { }
        var original = new Dictionary<int, HashSet<int>>();
        if (mine != null) foreach (var pair in mine) if (pair.Value != null && pair.Value.Count > 0) original[pair.Key] = new HashSet<int>(pair.Value);
        // 上一轮接管后没恢复成（停止、出错）：玩家原来的收藏以备份为准，不拿现在这份覆盖它
        var pendingBackup = TradeReadBackup();
        if (pendingBackup != null) { original = pendingBackup; TradeSay("上一轮的收藏还没恢复，按备份里原来的 " + original.Sum(x => x.Value.Count) + " 件恢复"); }
        long potion = TradePotionNeed(discount);
        var potionRow = potion > 0 ? TradePotionProduct() : null;
        if (potion > 0 && potionRow == null) TradeSay("天赋神药差 " + potion + " 个，但商店里没找到用金币买的天赋神药");
        // 料理缺的素材只算学会了、天赋等级够的配方（和料理那步一样，打开料理界面读）
        HashSet<int> cookReady = null;
        if (takeover && TradeOn("cook") && TradeNum("cook.buy", 1) != 0 && TradeCookPlan().Count > 0)
        {
            var openCook = new TradeBox();
            yield return TradeOpenCooking(openCook);
            if (openCook.Ok) cookReady = TradeCookReady(CraftUi<CookingSelectUI>(false));
            else TradeSay("料理界面没打开（" + openCook.Why + "），采购单不算料理素材");
            yield return TradeCloseAll();
        }
        var needs = takeover ? TradeNeeds(cookReady) : new List<TradeNeed>();
        string favWhy = takeover ? "" : TradeFavCheck(original);
        if (!takeover && favWhy != "") TradeIdleSay("不买收藏：" + favWhy);
        if (takeover && needs.Count == 0) TradeIdleSay("今天没有要买的（没有赚钱料理缺素材，也没有今天能高价卖的食材）");
        bool work = takeover ? needs.Count > 0 : favWhy == "";
        if (!work && potionRow == null && pendingBackup == null) yield break;
        int anchor = TradeAnchorShop();
        if (anchor <= 0) throw new TradeFail("没有走得到的商人可以开商店", 1);
        // 当天种子：开店时游戏向服务器要（ShopInfoResponse）；跨过换日没开过店的话手上的可能还是昨天的，所以先按原价开一次
        if (takeover && needs.Count > 0)
        {
            yield return TradeOpenShop(anchor, false);
            if (TradeData.ShopSeed() == 0) throw new TradeFail("开过商店还是没读到今天的种子，算不了价格", 1);
        }
        TradeSheet sheet = null;
        bool bargain = discount;
        if (takeover && needs.Count > 0)
        {
            long budget = Math.Max(0, TradeGold() - tradeGoldFloor);
            var offers = TradeOffers();
            var plain = TradeProcure(needs, offers, 0, budget);
            int pct = discount ? TradeDiscountGuess() : 0;
            var cut = pct > 0 ? TradeProcure(needs, offers, pct, budget) : null;
            bargain = cut != null && cut.Score > plain.Score;
            TradeSay("采购单：不砍价净赚 " + plain.Score + (cut != null ? "，砍价（按 " + pct + "% 估）净赚 " + cut.Score : "") + " → " + (bargain ? "砍价" : "不砍价"));
            sheet = bargain ? cut : plain;
            work = sheet.Lots.Count > 0;
            if (!work) TradeIdleSay("要买的食材今天买满了，或各店的价格都不划算，不买");
        }
        if (!work && potionRow == null)
        {
            if (pendingBackup != null) { yield return TradeOpenShop(anchor, false); yield return TradeRestorePending(original); }
            yield return TradeCloseAll();
            yield break;
        }
        if (bargain && work) { yield return TradeCloseAll(); yield return TradeOpenShop(anchor, true); }   // 砍价要对着商人重新开店
        else yield return TradeOpenShop(anchor, false);
        if (work && takeover)
        {
            // 砍价结果：没砍成就按不砍价重算；砍成了按游戏里的实际折扣重算
            var shopUi = CraftUi<ShopUI>(true);
            int real = 0;
            if (TradeShopDiscounted()) try { real = Convert.ToInt32(TradeField(shopUi, "ὧὡὥὡὬὤὪὬὡὣὮ")); } catch { }
            if (real > 0) tradeDiscountPct = real;
            if (real != sheet.Pct)
            {
                TradeSay(real > 0 ? "实际砍价折扣 " + real + "%，按它重算采购单" : (bargain ? "没砍成价，按今天各店价重算采购单" : "商店还带着砍价状态（" + real + "），按它重算"));
                sheet = TradeProcure(needs, TradeOffers(), real, Math.Max(0, TradeGold() - tradeGoldFloor));
            }
            TradeSayPlan(sheet);
            TradeWriteSheet(sheet);
        }
        var box = new TradeBox();
        bool restoredDone = false;
        Dictionary<int, HashSet<int>> expect = null;
        TradeSameDay();
        if (work)
        {
            if (takeover)
            {
                expect = new Dictionary<int, HashSet<int>>();
                foreach (var l in sheet.Lots.Where(l => l.Whole)) { HashSet<int> set; if (!expect.TryGetValue(l.Offer.Shop, out set)) expect[l.Offer.Shop] = set = new HashSet<int>(); set.Add(l.Offer.Row.Id); }
            }
            if (!takeover || expect.Count > 0)
            {
                if (takeover)
                {
                    if (pendingBackup == null) TradeBackupFavorites(original);
                    yield return TradeRunStack(TradeApplyFavorites(TradeFavNow(), expect), box);   // 从游戏里现在的收藏改起
                }
                var got = new TradeBox();
                if (box.Why == "") yield return TradeRunStack(TradeBuyFavorites(expect, got), box);
                if (got.Ok) { tradeTotals["bought"] = TradeTotal("bought") + got.Count; tradeTotals["spent"] = TradeTotal("spent") + got.Value; TradeBook(tradeBookStep, TradeAct("buy", "收藏一键买")); }
                else if (got.Why != "") TradeSay("没买：" + got.Why);
                if (takeover)
                {
                    // 不管买没买成、玩家点没点停止都恢复（停止只等这一段做完）；确认窗开着就不动，留给下一轮按备份恢复
                    var back = new TradeBox();
                    bool finishing = tradeFinishing;
                    tradeFinishing = true;
                    yield return TradeRunStack(TradeApplyFavorites(TradeFavNow(), original), back);
                    tradeFinishing = finishing;
                    restoredDone = true;
                    if (back.Why != "") TradeSay("收藏没恢复完（" + back.Why + "）：原来的收藏记在 trade-favorites-backup.json，下一轮先按它恢复");
                    else { TradeMarkRestored(); TradeSay("收藏已恢复成原来的"); }
                }
                if (box.Why != "") throw new TradeFail(box.Why, (int)box.Value);
                // 核对：收藏一键买的那些今天应该都买满了
                if (got.Ok)
                    foreach (var l in sheet == null ? new List<TradeLot>() : sheet.Lots.Where(l => l.Whole))
                    {
                        ProductDBInfo db = null;
                        try { db = ὠὭὪὣὠὣὭὭὭὨὭ.ὫὯὬὥὢὣὡὮὮὭὩ(l.Offer.Shop, l.Offer.Row.Id); } catch { }
                        if (db == null || db.BuyCount < l.Offer.Row.BuyMaxCount) TradeSay("核对：" + l.Name + "（店 " + l.Offer.Shop + "）已买 " + (db == null ? 0 : db.BuyCount) + "/" + l.Offer.Row.BuyMaxCount + "，没买满");
                    }
            }
            // 只买一部分的（料理差几个）：在那家店的单件购买窗按数量买
            if (sheet != null)
                foreach (var l in sheet.Lots.Where(l => !l.Whole))
                {
                    TradeSameDay();
                    yield return TradeShopTab(l.Offer.Shop);
                    var one = new TradeBox();
                    yield return TradeBuyOne(l.Offer.Shop, l.Offer.Row, l.Packs, (long)Math.Ceiling((double)l.PackPrice / l.Offer.Unit), one);
                    if (one.Ok) { tradeTotals["bought"] = TradeTotal("bought") + 1; tradeTotals["spent"] = TradeTotal("spent") + one.Value; TradeBook(tradeBookStep, TradeAct("buy", l.Name, one.Count)); }
                    else TradeSay("没买 " + l.Name + "：" + one.Why);
                }
        }
        if (pendingBackup != null && !restoredDone)
        {
            if (CraftUi<ShopUI>(true) == null) yield return TradeOpenShop(anchor, false);
            yield return TradeRestorePending(original);
        }
        if (potionRow != null)
        {
            yield return TradeShopTab(potionRow.GroupId);
            int unit = Math.Max(1, potionRow.ElementCount);
            var got = new TradeBox();
            long maxUnit = (long)Math.Ceiling(potionRow.PriceCount * (100 + potionRow.PremiumRate) / 100.0 / unit);
            yield return TradeBuyOne(potionRow.GroupId, potionRow, (int)Math.Min(99999, (potion + unit - 1) / unit), maxUnit, got);
            if (got.Ok) { tradeTotals["potion"] = TradeTotal("potion") + got.Count; tradeTotals["spent"] = TradeTotal("spent") + got.Value; TradeBook(tradeBookStep, TradeAct("buy", "天赋神药", got.Count)); }
            else TradeSay("天赋神药没买：" + got.Why);
        }
        yield return TradeCloseAll();
    }

    // 采购单写给终端（trade-buy-sheet.json，跑商页「今天的采购单」显示插件实际用的这一份）
    void TradeWriteSheet(TradeSheet sheet)
    {
        try
        {
            var shops = TradeData.Table<ShopTable>("ShopTable", r => r.Id);
            var arr = new JArray();
            foreach (var l in sheet.Lots)
            {
                ShopTable s; shops.TryGetValue(l.Offer.Shop, out s);
                arr.Add(J("item", l.Offer.Row.ElementId, "name", l.Name, "shop", l.Offer.Shop, "pack", s == null ? "" : TradePackName(s.PackId), "product", l.Offer.Row.Id,
                    "units", l.Units, "packs", l.Packs, "each", Math.Round((double)l.PackPrice / l.Offer.Unit, 1), "cost", l.Cost, "whole", l.Whole, "rank", l.Rank, "why", l.Why));
            }
            WriteAtomic(Path.Combine(Path.GetDirectoryName(tradeLogPath), "trade-buy-sheet.json"),
                J("kind", "trade-buy-sheet", "at", DateTime.UtcNow.ToString("o"), "day", (tradeDay == default(DateTime) ? TradeServerNow() : tradeDay).ToString("yyyy-MM-dd"), "pct", sheet.Pct, "cost", sheet.Cost, "score", sheet.Score, "lots", arr).ToString());
        }
        catch (Exception error) { TradeSay("采购单没写出：" + error.Message); }
    }

    // 把收藏从 from 改成 to：先取消多的，再收藏缺的；一件出错记下来接着做下一件，最后汇总（冷审：恢复时一件出错后面全不恢复）
    IEnumerator TradeApplyFavorites(Dictionary<int, HashSet<int>> from, Dictionary<int, HashSet<int>> to)
    {
        var steps = new List<KeyValuePair<KeyValuePair<int, int>, bool>>();
        foreach (var pair in from)
            foreach (int id in pair.Value)
            {
                HashSet<int> keep;
                if (!to.TryGetValue(pair.Key, out keep) || !keep.Contains(id)) steps.Add(new KeyValuePair<KeyValuePair<int, int>, bool>(new KeyValuePair<int, int>(pair.Key, id), false));
            }
        foreach (var pair in to)
            foreach (int id in pair.Value) steps.Add(new KeyValuePair<KeyValuePair<int, int>, bool>(new KeyValuePair<int, int>(pair.Key, id), true));
        var failed = new List<string>();
        int level = 1;
        foreach (var step in steps)
        {
            var box = new TradeBox();
            yield return TradeRunStack(TradeSetFavorite(step.Key.Key, step.Key.Value, step.Value), box);
            if (box.Why == "") continue;
            failed.Add("店 " + step.Key.Key + " 商品 " + step.Key.Value + "：" + box.Why);
            level = Math.Max(level, (int)box.Value);
            if (box.Value >= 2 && TradeConfirmUp()) break;   // 确认窗开着：什么都不再动
        }
        if (failed.Count > 0) throw new TradeFail(string.Join("；", failed.ToArray()), level);
    }

    static Dictionary<int, HashSet<int>> TradeFavNow()
    {
        var result = new Dictionary<int, HashSet<int>>();
        try
        {
            var now = ὠὭὪὣὠὣὭὭὭὨὭ.ὯὯὮὭὪὠὩὠὪὣὨ();
            if (now != null) foreach (var pair in now) if (pair.Value != null && pair.Value.Count > 0) result[pair.Key] = new HashSet<int>(pair.Value);
        }
        catch { }
        return result;
    }

    // 没恢复成的备份：这一轮不买也先恢复（商店要开着）
    IEnumerator TradeRestorePending(Dictionary<int, HashSet<int>> original)
    {
        var back = new TradeBox();
        bool finishing = tradeFinishing;
        tradeFinishing = true;
        yield return TradeRunStack(TradeApplyFavorites(TradeFavNow(), original), back);
        tradeFinishing = finishing;
        if (back.Why != "") TradeSay("上一轮的收藏还是没恢复完（" + back.Why + "），备份留着");
        else { TradeMarkRestored(); TradeSay("上一轮的收藏已恢复"); }
    }

    string TradeBackupPath() { return Path.Combine(Path.GetDirectoryName(tradeLogPath), "trade-favorites-backup.json"); }

    // 没恢复成的备份（restored != true）：返回里面原来的收藏；没有就 null
    Dictionary<int, HashSet<int>> TradeReadBackup()
    {
        try
        {
            if (!File.Exists(TradeBackupPath())) return null;
            var o = JObject.Parse(File.ReadAllText(TradeBackupPath()));
            if ((bool?)o["restored"] == true) return null;
            var result = new Dictionary<int, HashSet<int>>();
            var fav = o["favorites"] as JObject;
            if (fav != null) foreach (var p in fav.Properties()) result[int.Parse(p.Name)] = new HashSet<int>(((JArray)p.Value).Select(x => (int)x));
            return result;
        }
        catch (Exception error) { TradeSay("收藏备份读不了（" + error.Message + "），按游戏里现在的收藏算"); return null; }
    }

    void TradeMarkRestored()
    {
        try
        {
            var o = JObject.Parse(File.ReadAllText(TradeBackupPath()));
            o["restored"] = true;
            o["restoredAt"] = DateTime.UtcNow.ToString("o");
            WriteAtomic(TradeBackupPath(), o.ToString());
        }
        catch (Exception error) { TradeSay("收藏备份没标成已恢复：" + error.Message); }
    }

    void TradeBackupFavorites(Dictionary<int, HashSet<int>> original)
    {
        try
        {
            var o = new JObject();
            foreach (var pair in original) o[pair.Key.ToString()] = new JArray(pair.Value.OrderBy(x => x).ToArray());
            WriteAtomic(TradeBackupPath(), J("kind", "trade-favorites-backup", "at", DateTime.UtcNow.ToString("o"), "restored", false, "favorites", o).ToString());
            TradeSay("记下玩家原来的收藏：" + original.Sum(p => p.Value.Count) + " 件");
        }
        catch (Exception error) { throw new TradeFail("记原来的收藏出错：" + error.Message, 2); }
    }

    // 商店界面里列得出来的店（ShopUI.cs:722：卡带开放、不是活动 / 特殊卡带）
    static bool TradeShopInUi(ShopTable shop)
    {
        try
        {
            PackTable pack;
            if (!ὯὦὢὠὮὩὥὩὪὭὭ.ὦὯὦὫὦὨὠὪὩὦὥ(shop, out pack) || pack == null) return false;
            return pack.PackType != 5 && pack.PackType != 11 && !ὤὪὬὫὩὤὬὮὦὧὠ.ὤὢὡὪὪὮὢὥὨὠὮ(pack.PackType);
        }
        catch { return false; }
    }

    int TradeAnchorShop()
    {
        var shops = TradeData.Table<ShopTable>("ShopTable", r => r.Id).Values.Where(s => TradeShopInUi(s) && TradeShopReachable(s)).OrderBy(s => s.Id).ToList();
        int now = TradePackNow();
        var here = shops.FirstOrDefault(s => s.PackId == now);
        if (here != null) return here.Id;
        return shops.Count > 0 ? shops[0].Id : 0;
    }

    // 天赋神药这一轮还要多少：吸收剩的次数、偷窃上限、砍价（买东西 1 次 + 循环砍价），按各天赋最贵的一档算；减去现有的
    long TradePotionNeed(bool discount)
    {
        if (TradeNum("buy.potion", 1) == 0) return 0;
        var skills = TradeData.Rows<TalentSkillTable>("TalentSkillTable").ToList();
        Func<int, long> cost = c => skills.Where(r => r.ClassType == c).Select(r => (long)r.CatalystValue).DefaultIfEmpty(0).Max();
        long need = 0;
        if (TradeOn("absorb"))
        {
            var rows = skills.Where(r => r.ClassType == TalentAbsorb).ToList();
            int limit = rows.Select(r => r.ValueList.Count > 0 ? (int)r.ValueList[0] : 0).DefaultIfEmpty(0).Max();
            int used = 0;
            foreach (int g in rows.Select(r => r.GroupId).Distinct()) try { used = Math.Max(used, ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(g)); } catch { }
            need += Math.Max(0, limit - used) * cost(TalentAbsorb);
        }
        if (TradeOn("steal")) need += Math.Min(Math.Max(0, TradeNum("steal.max", 50)), TradeStealLeft()) * cost(TalentSteal);
        if (discount) need += cost(TalentDiscount);
        // 料理做满：今天出售日要做的份数 × 每份天赋神药（料理天赋当前等级的 CatalystValue）
        if (TradeOn("cook"))
            try { TradeCookLevel(); need += TradeCookPlan().Sum(l => (long)l.Count) * tradeCookCatalyst; }
            catch (Exception error) { TradeSay("算料理要的天赋神药出错（" + error.Message + "），不按料理补买"); }
        if (TradeOn("loop")) need += Math.Min(200, Math.Max(0, TradeNum("loop.count", 0))) * cost(TalentDiscount);
        long have = TradeCrystal();
        return have < 0 ? 0 : Math.Max(0, need + tradeCrystalFloor - have);
    }

    // 在天赋神药那家店按缺口买（料理分批时用；买东西那步的补药在 TradeBuyStep 里）
    IEnumerator TradeBuyPotionAt(ProductTable potionRow, long lack)
    {
        yield return TradeOpenShop(potionRow.GroupId, false);
        int unit = Math.Max(1, potionRow.ElementCount);
        var got = new TradeBox();
        long maxUnit = (long)Math.Ceiling(potionRow.PriceCount * (100 + potionRow.PremiumRate) / 100.0 / unit);
        yield return TradeBuyOne(potionRow.GroupId, potionRow, (int)Math.Min(99999, (lack + unit - 1) / unit), maxUnit, got);
        if (got.Ok) { tradeTotals["potion"] = TradeTotal("potion") + got.Count; tradeTotals["spent"] = TradeTotal("spent") + got.Value; TradeBook(tradeBookStep, TradeAct("buy", "天赋神药", got.Count)); }
        else throw new TradeFail(got.Why, 1);
    }

    // 用金币买的天赋神药（类型 12）：商店界面里列得出来的店里最便宜的
    ProductTable TradePotionProduct()
    {
        var shops = TradeData.Table<ShopTable>("ShopTable", r => r.Id);
        return TradeData.Products().Values
            .Where(p => p.ElementType == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Catalyst && p.PriceType == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold && shops.ContainsKey(p.GroupId) && TradeShopInUi(shops[p.GroupId]))
            .OrderBy(p => (double)p.PriceCount / Math.Max(1, p.ElementCount)).FirstOrDefault();
    }

    // 不接管收藏时：玩家自己的收藏能不能按（钻石 / 抽卡的不碰，不是金币的不按，都买完了就不去）
    string TradeFavCheck(Dictionary<int, HashSet<int>> favorites)
    {
        if (favorites.Count == 0) return "游戏里没有收藏的商品";
        var products = TradeData.Products();
        int left = 0;
        foreach (var pair in favorites)
            foreach (int id in pair.Value)
            {
                ProductTable row;
                if (!products.TryGetValue(TradeData.ProductKey(pair.Key, id), out row)) return "收藏的商品 " + id + " 在商品表里找不到";
                string paid = TradePaidWhy(row.PriceType, row.PriceId, row.ElementType, row.ElementId);
                if (paid != "") return "收藏里的 " + TradeItemName(row.ElementType, row.ElementId) + " " + paid;
                if (row.PriceType != (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold) return "收藏里的 " + TradeItemName(row.ElementType, row.ElementId) + " 不是用金币买的";
                if (row.BuyMaxCount <= 0 || row.ElementType == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Catalyst) return "收藏里的 " + TradeItemName(row.ElementType, row.ElementId) + " 不限购，一键购买会买到上限";
                ProductDBInfo db = null;
                try { db = ὠὭὪὣὠὣὭὭὭὨὭ.ὫὯὬὥὢὣὡὮὮὭὩ(pair.Key, id); } catch { }
                if (db == null || db.BuyCount < row.BuyMaxCount) left++;
            }
        return left == 0 ? "收藏的今天都买完了" : "";
    }

    // ================= 循环砍价（刷砍价天赋经验：找商人 → 砍价 → 关店，重复） =================
    IEnumerator TradeLoopStep()
    {
        int shop = (int)TradeNum("loop.shop", 0);
        int times = (int)Math.Min(200, Math.Max(0, TradeNum("loop.count", 0)));
        if (shop <= 0 || times <= 0) throw new TradeFail("循环砍价没设商店或次数", 1);
        ShopTable table = null;
        try { table = ὯὦὢὠὮὩὥὩὪὭὭ.ὭὢὩὩὮὫὭὬὦὮὭ(shop); } catch { }
        if (table == null) throw new TradeFail("商店表里没有 " + shop, 1);
        int npc = PackCache.ShopNpc(table.PackId, shop);
        if (npc <= 0) throw new TradeFail("没找到开商店 " + shop + " 的商人（或这张卡带还没扫完）", 1);
        for (int i = 1; i <= times; i++)
        {
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            yield return TradeOpenNpc(table.PackId, npc);
            var got = new TradeBox();
            yield return TradeDiscount(got);
            if (!got.Ok) { TradeSay("循环砍价第 " + i + " 次停下：" + got.Why); break; }
            TradeSay("循环砍价 " + i + " / " + times + "（" + (got.Count > 0 ? "成功" : "没砍成") + "），天赋神药剩 " + TradeCrystal());
            yield return TradeCloseAll();
            yield return new WaitForSecondsRealtime(1f);
        }
    }

    // ================= 料理 =================
    // 份数、利润、谁先用素材都按 TradeCookAlloc（做满）；背包素材不够就去买差的（cook.buy，默认开），买完再做；
    // 料理界面一次最多做料理天赋 ValueList[1] 份（实机 10000），TradeCookOne 按这个封顶，这里循环分批。
    sealed class TradeCookLine { public CookingTable Row; public int Count; public long Profit, Value; public string Name, Limit = ""; public Dictionary<int, long> FromBag = new Dictionary<int, long>(), FromBuy = new Dictionary<int, long>(), Caps = new Dictionary<int, long>(); }
    sealed class TradeMatBuy { public ProductTable Product; public long UnitMax; }

    // 今天没有要做的料理：说出今天是谁的出售日、缺哪样素材
    string TradeCookIdleWhy()
    {
        try
        {
            int day = tradeDay.Day;
            var level = TradeCookLevel();
            var parts = new List<string>();
            var due = new HashSet<int>(TradeData.Rows<SellItemTable>("SellItemTable").Where(x => x.ElementType == 5 && x.PremiumPriceType == 1 && x.HighPremiumDay == day).Select(x => x.ElementId));
            foreach (var row in TradeData.Rows<CookingTable>("CookingTable"))
            {
                if (row.TalentLevel > level || !due.Contains(row.ResultItemId) || TradeData.RecipeLearned(row.Id) == false) continue;
                var lack = new List<string>();
                for (int i = 0; i < row.MaterialItemId.Count; i++)
                {
                    int need = i < row.MaterialItemCount.Count ? row.MaterialItemCount[i] : 1;
                    if (TradeBag(5, row.MaterialItemId[i]) < need) lack.Add(TradeItemName(5, row.MaterialItemId[i]));
                }
                parts.Add(TradeItemName(5, row.ResultItemId) + (lack.Count > 0 ? "缺" + string.Join("、", lack.ToArray()) : "的素材留给更赚的菜了"));
            }
            return parts.Count == 0 ? "今天没有会做的料理是出售日" : "今天出售日的" + string.Join("；", parts.ToArray());
        }
        catch { return "今天没有划算的料理（成品今天不是出售日，或素材不够）"; }
    }

    IEnumerator TradeCookStep()
    {
        var lines = TradeCookPlan();
        if (lines.Count == 0) { TradeIdleSay(TradeCookIdleWhy()); yield break; }
        // 先打开料理界面读游戏列出的配方（只列学会的，再看天赋等级够不够），做不了的不买素材（冷审第二轮）
        var open = new TradeBox();
        yield return TradeOpenCooking(open);
        if (!open.Ok) { TradeIdleSay(open.Why); yield break; }
        var ready = TradeCookReady(CraftUi<CookingSelectUI>(false));
        var cannot = lines.Where(l => !ready.Contains(l.Row.Id)).Select(l => l.Name).ToList();
        if (cannot.Count > 0) TradeSay("没学会或天赋等级不够，不做：" + string.Join("、", cannot.ToArray()));
        lines = lines.Where(l => ready.Contains(l.Row.Id)).ToList();
        if (lines.Count == 0) { tradeStepNote = "今天能卖的料理都没学会或天赋等级不够"; yield return TradeCloseAll(); yield break; }
        TradeSay("今天要做：" + string.Join("、", lines.Select(l => l.Name + "×" + l.Count + "（每份约赚 " + l.Profit + "，卡在" + l.Limit + "）").ToArray()));
        if (TradeNum("cook.buy", 1) != 0) { yield return TradeCloseAll(); yield return TradeBuyMaterials(lines); }
        foreach (var line in lines)
        {
            int left = Math.Min(line.Count, TradeCookMax(line.Row));
            int rounds = 0;
            while (left > 0 && rounds++ < 30)
            {
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                TradeSameDay();
                // 天赋神药：这一批按存货（减保留下限）能做的份数做；不够就先拿金币补（buy.potion 和 cook.buy 都开时），补不上就按存货缩份数（冷审中 3）
                TradeCookLevel();
                int cat = Math.Max(0, tradeCookCatalyst);
                int once = tradeCookOnceMax > 0 ? tradeCookOnceMax : 10000;
                int batch = Math.Min(left, once);
                if (cat > 0)
                {
                    long spare = Math.Max(0, TradeCrystal() - tradeCrystalFloor);
                    long lack = (long)batch * cat - spare;
                    if (lack > 0 && TradeNum("buy.potion", 1) != 0 && TradeNum("cook.buy", 1) != 0)
                    {
                        var potionRow = TradePotionProduct();
                        if (potionRow != null)
                        {
                            yield return TradeCloseAll();
                            var pbox = new TradeBox();
                            yield return TradeRunStack(TradeBuyPotionAt(potionRow, lack), pbox);
                            if (pbox.Why != "") { if (pbox.Value >= 2) throw new TradeFail(pbox.Why, (int)pbox.Value); TradeSay("料理补天赋神药没成：" + pbox.Why); }
                            yield return TradeCloseAll();
                            spare = Math.Max(0, TradeCrystal() - tradeCrystalFloor);
                        }
                    }
                    batch = (int)Math.Min(batch, spare / cat);
                    if (batch <= 0) { TradeSay(line.Name + "：天赋神药不够（每份 " + cat + " 个，保留下限 " + tradeCrystalFloor + "），停做"); break; }
                }
                var got = new TradeBox();
                var box = new TradeBox();
                yield return TradeRunStack(TradeCookOne(line.Row.Id, batch, got), box);
                if (box.Why != "") { if (box.Value >= 2) throw new TradeFail(box.Why, (int)box.Value); TradeSay(line.Name + " 跳过：" + box.Why); break; }
                if (!got.Ok) { TradeSay(line.Name + "：" + got.Why); break; }
                tradeTotals["cooked"] = TradeTotal("cooked") + got.Count;
                TradeBook(tradeBookStep, TradeAct("cook", line.Name, got.Count));
                left -= Math.Max(1, got.Count / Math.Max(1, line.Row.ResultItemCount));
                left = Math.Min(left, TradeCookMax(line.Row));
            }
        }
        yield return TradeCloseAll();
    }

    // 走得到的店：卡带能进、卡带设计缓存里有这家店的商人（不调游戏的查商人函数，也不永久记结果：卡带可能刚解锁、刚扫完）
    internal static bool TradeShopReachable(ShopTable shop)
    {
        try { return TradePackEnterable(shop.PackId) && PackCache.ShopNpc(shop.PackId, shop.Id) > 0; } catch { return false; }
    }

    // 每种素材最便宜的金币商品（商店要在 ShopTable 里）
    Dictionary<int, TradeMatBuy> TradeMatShops()
    {
        var result = new Dictionary<int, TradeMatBuy>();
        var shops = TradeData.Table<ShopTable>("ShopTable", r => r.Id);
        foreach (var p in TradeData.Products().Values)
        {
            if (p.ElementType != 5 || p.PriceType != (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold || !shops.ContainsKey(p.GroupId)) continue;
            if (!TradeShopReachable(shops[p.GroupId])) continue;   // 只挑地图上有商人、卡带开放的店（冷审第三轮）
            long unitMax = (long)Math.Ceiling(p.PriceCount * (100 + p.PremiumRate) / 100.0 / Math.Max(1, p.ElementCount));
            TradeMatBuy cur;
            if (!result.TryGetValue(p.ElementId, out cur) || unitMax < cur.UnitMax) result[p.ElementId] = new TradeMatBuy { Product = p, UnitMax = unitMax };
        }
        return result;
    }

    // 出售日做菜：分配（TradeCookAlloc）里成品今天是出售日的那几道，份数 = 分配的份数（做满）
    List<TradeCookLine> TradeCookPlan()
    {
        var result = new List<TradeCookLine>();
        if (!TradeOn("sell")) return result;   // 出售没开就不做（做了卖不掉）
        int day = tradeDay == default(DateTime) ? TradeServerNow().Day : tradeDay.Day;
        var rows = TradeData.Table<SellItemTable>("SellItemTable", r => r.Id).Values.Where(r => r.PremiumPriceType == 1 && r.ElementType != 10).ToList();
        foreach (var a in TradeCookAlloc(rows))
            if (a.Dish.HighPremiumDay == day)
                result.Add(new TradeCookLine { Row = a.Row, Profit = (long)a.Profit, Value = (long)a.Value, Count = a.Portions, Name = a.Name, Limit = a.Limit, FromBag = a.FromBag, FromBuy = a.FromBuy, Caps = a.Caps });
        return result.OrderByDescending(l => l.Profit).ToList();
    }

    // 买素材：只买分配里的 FromBuy（今天出售日这几道要补的），每种素材从最便宜的店买起、买到限购再换下一家（冷审中 2）；
    // 买完按实际买到的量重算每道的份数：份数 = 各素材（分配给它的背包量 + 实际补到的）÷ 用量，不去动留给别的菜的素材（冷审高 1）
    IEnumerator TradeBuyMaterials(List<TradeCookLine> lines)
    {
        var want = new Dictionary<int, long>();
        foreach (var line in lines) foreach (var pair in line.FromBuy) { long w; want.TryGetValue(pair.Key, out w); want[pair.Key] = w + pair.Value; }
        want = want.Where(p => p.Value > 0).ToDictionary(p => p.Key, p => p.Value);
        if (want.Count == 0) { TradeSay("素材背包里都够，不用买"); yield break; }
        var before = want.Keys.ToDictionary(id => id, id => (long)Math.Max(0, TradeBag(5, id)));
        // 每个最多花多少（保本价，几道菜都要的取最低）；知道今天种子就按今天的价比，不知道按最贵可能价
        var caps = new Dictionary<int, long>();
        foreach (var line in lines) foreach (var pair in line.Caps) { long c0; caps[pair.Key] = caps.TryGetValue(pair.Key, out c0) ? Math.Min(c0, pair.Value) : pair.Value; }
        int seed = TradeData.ShopSeed();
        Func<TradeMatOffer, long> priceOf = o => seed == 0 ? o.UnitMax : (long)Math.Ceiling(o.Product.PriceCount * TradeData.BuyRate(o.Product, seed) / 100.0 / Math.Max(1, o.Product.ElementCount));
        var offers = TradeMatOffers();
        var byShop = new Dictionary<int, List<KeyValuePair<TradeMatOffer, long>>>();
        foreach (var pair in want)
        {
            long rest = pair.Value;
            List<TradeMatOffer> list;
            if (!offers.TryGetValue(pair.Key, out list)) continue;
            long most; if (!caps.TryGetValue(pair.Key, out most)) most = 0;
            foreach (var o in list.OrderBy(priceOf).ThenBy(o => o.Product.GroupId))
            {
                if (rest <= 0) break;
                if (most > 0 && priceOf(o) > most) break;   // 后面的只会更贵：买了做菜就亏
                o.Cap = most > 0 ? most : o.UnitMax;
                long take = Math.Min(rest, o.Left);
                if (take <= 0) continue;
                List<KeyValuePair<TradeMatOffer, long>> at;
                if (!byShop.TryGetValue(o.Product.GroupId, out at)) byShop[o.Product.GroupId] = at = new List<KeyValuePair<TradeMatOffer, long>>();
                at.Add(new KeyValuePair<TradeMatOffer, long>(o, take));
                rest -= take;
            }
        }
        bool discount = TradeNum("buy.discount", 0) != 0 && !tradeNoBargain;
        foreach (var group in byShop)
        {
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            TradeSameDay();
            var box = new TradeBox();
            yield return TradeRunStack(TradeBuyMatsAt(group.Key, group.Value, discount), box);
            if (box.Why != "") { if (box.Value != 1) throw new TradeFail(box.Why, (int)box.Value); TradeSay("商店 " + group.Key + " 买素材跳过：" + box.Why); }
            yield return TradeCloseAll();
        }
        var gotLeft = want.Keys.ToDictionary(id => id, id => Math.Max(0, (long)Math.Max(0, TradeBag(5, id)) - before[id]));
        foreach (var line in lines)
        {
            long k = line.Count;
            for (int i = 0; i < line.Row.MaterialItemId.Count; i++)
            {
                int id = line.Row.MaterialItemId[i];
                long per = Math.Max(1, i < line.Row.MaterialItemCount.Count ? line.Row.MaterialItemCount[i] : 1);
                long fb, fy, g;
                line.FromBag.TryGetValue(id, out fb); line.FromBuy.TryGetValue(id, out fy); gotLeft.TryGetValue(id, out g);
                k = Math.Min(k, (fb + Math.Min(fy, g)) / per);
            }
            for (int i = 0; i < line.Row.MaterialItemId.Count; i++)
            {
                int id = line.Row.MaterialItemId[i];
                long per = Math.Max(1, i < line.Row.MaterialItemCount.Count ? line.Row.MaterialItemCount[i] : 1);
                long fb, g;
                line.FromBag.TryGetValue(id, out fb);
                if (gotLeft.TryGetValue(id, out g)) gotLeft[id] = Math.Max(0, g - Math.Max(0, k * per - fb));
            }
            if (k < line.Count) TradeSay(line.Name + "：素材没买齐，从 " + line.Count + " 份降到 " + k + " 份");
            line.Count = (int)k;
        }
    }

    IEnumerator TradeBuyMatsAt(int shop, List<KeyValuePair<TradeMatOffer, long>> items, bool discount)
    {
        yield return TradeOpenShop(shop, discount);
        foreach (var it in items)
        {
            var m = it.Key;
            int unit = Math.Max(1, m.Product.ElementCount);
            long packs = (it.Value + unit - 1) / unit;
            if (m.Left < TradeUnlimited) packs = Math.Min(packs, m.Left / unit);
            int times = (int)Math.Min(9999, packs);
            if (times <= 0) continue;
            var got = new TradeBox();
            yield return TradeBuyOne(shop, m.Product, times, m.Cap > 0 ? m.Cap : m.UnitMax, got);
            if (got.Ok) { tradeTotals["matBought"] = TradeTotal("matBought") + got.Count; tradeTotals["spent"] = TradeTotal("spent") + got.Value; TradeBook(tradeBookStep, TradeAct("buy", TradeItemName(m.Product.ElementType, m.Product.ElementId), got.Count)); }
            else TradeSay(got.Why);
        }
    }

    // 背包素材够做几份（不留保留量）
    int TradeCookMax(CookingTable row)
    {
        int can = int.MaxValue;
        for (int i = 0; i < row.MaterialItemId.Count; i++)
        {
            int per = Math.Max(1, row.MaterialItemCount[i]);
            can = (int)Math.Min(can, Math.Max(0, TradeBag(5, row.MaterialItemId[i])) / per);
        }
        return can == int.MaxValue ? 0 : can;
    }

    // ================= 吸收 =================
    // 吸收一次收走当前那张图上全部普通 / 隐藏宝箱，每天次数有限：按「这张图没开的宝箱值多少钱」从高到低挨张去（MapOrder，和跑图同一套顺序）。
    // absorb.packs 勾了就只去勾的卡带，都不勾 = 全部已解锁的。跑图也开着时不单独做，次数留给跑图（跑图同样先跑最值钱的图）
    IEnumerator TradeAbsorbStep()
    {
        if (!tradeOnlyRun && TradeOn("map") && TradeNum("map.talents", 1) != 0) throw new TradeFail("跑图也开着，吸收并到跑图里做", 1);
        var packs = TradeInts("absorb.packs");
        var all = MapTargets();
        MapMarkGaps(all);
        var order = MapOrder(all.Where(t => MapScore(t) > 0 && MapPackOpen(t.Pack) && (packs.Count == 0 || packs.Contains(t.Pack))).ToList());
        if (order.Count == 0) throw new TradeFail(packs.Count > 0 ? "勾选的卡带里没有还能吸收的图" : "没有还能吸收的图", 1);
        int failed = 0;
        foreach (var t in order)
        {
            if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
            var got = new TradeBox();
            var box = new TradeBox();
            yield return TradeRunStack(TradeAbsorbMap(t, got), box);
            if (box.Why != "")
            {
                if (box.Value != 1) throw new TradeFail(box.Why, (int)box.Value);
                TradeSay(t.PackName + " · " + t.Name + " 跳过：" + box.Why);
                if (++failed >= 5) throw new TradeFail("连续 5 张图都去不了，吸收停下", 1);
                continue;
            }
            failed = 0;
            if (got.Ok) { tradeTotals["absorb"] = TradeTotal("absorb") + got.Count; TradeSay(t.PackName + " · " + t.Name + " 吸收：" + got.Why); var act = TradeAct("map", t.Name); act["pack"] = t.PackName; act["absorb"] = got.Count; TradeBook("absorb", act); if (got.Value > 0) break; continue; }
            TradeSay(t.PackName + " · " + t.Name + "：" + got.Why);
            if (got.Stop) { if (TradeTotal("absorb") == 0) tradeStepNote = got.Why; break; }
        }
    }

    IEnumerator TradeAbsorbMap(MapTarget t, TradeBox got)
    {
        yield return TradeEnterPack(t.Pack);
        MapRefreshPack(t.Pack);
        if (MapLeft(t.Pack, t.Map) == 0) { got.Why = "本周已经拿完"; yield break; }
        yield return MapGo(t);
        yield return TradeAbsorbHere(got);
        yield return TradeCloseAll();
        MapRefreshPack(t.Pack);
    }

    // ================= 偷窃 =================
    // 每个能偷的 NPC 每周一次：按卡带枚举 FieldNpcTable 里带偷窃天赋组的 NPC，进卡带后看 NPC 天赋到期时间，本周偷过的跳过
    IEnumerator TradeStealStep()
    {
        var groups = TradeStealGroups();
        if (groups.Count == 0) throw new TradeFail("天赋表里没有偷窃", 2);
        var packs = TradeInts("steal.packs");
        if (packs.Count == 0) packs = TradeStealPacks(groups).Keys.OrderBy(x => x).ToList();
        int cap = (int)Math.Max(1, TradeNum("steal.max", 50));
        int done = 0, failed = 0;
        var mine = TradeStealMine(groups);
        if (TradeStealLeft() == 0) { TradeIdleSay("能偷的都偷过了" + TradeStealNext(groups, packs, mine)); yield break; }
        foreach (int pack in packs)
        {
            Dictionary<int, List<int>> npcs;
            if (!TradeStealPacks(groups).TryGetValue(pack, out npcs)) continue;
            // 只看自己有的偷窃角色能偷的；同一个 NPC 每个偷窃角色各算各的冷却
            npcs = npcs.Select(n => new { n.Key, Value = n.Value.Where(mine.Contains).ToList() }).Where(n => n.Value.Count > 0).ToDictionary(n => n.Key, n => n.Value);
            if (npcs.Count == 0) continue;
            if (npcs.All(n => n.Value.All(g => TradeStolen(n.Key, g)))) continue;   // 这张卡带的都偷过了，不进（冷审 M6）
            bool opened = false;
            opened = TradePackEnterable(pack);
            if (!opened) continue;
            var enter = new TradeBox();
            yield return TradeRunStack(TradeEnterPack(pack), enter);
            if (enter.Why != "") { if (enter.Value != 1) throw new TradeFail(enter.Why, (int)enter.Value); TradeSay(TradePackName(pack) + " 跳过：" + enter.Why); continue; }
            foreach (var pair in npcs)
            {
                int npc = pair.Key;
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                if (done >= cap) { TradeSay("偷窃到上限 " + cap + " 次，停"); yield break; }
                // 会偷窃的角色对同一个 NPC 各算各的冷却：每人偷一次
                for (int n = 0; n < pair.Value.Count && done < cap && !pair.Value.All(g => TradeStolen(npc, g)); n++)
                {
                    if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                    var got = new TradeBox();
                    var box = new TradeBox();
                    yield return TradeRunStack(TradeStealOne(pack, npc, got), box);
                    yield return TradeCloseAll();
                    if (box.Why != "") { if (box.Value != 1) throw new TradeFail(box.Why, (int)box.Value); TradeSay(box.Why); if (++failed >= 5) throw new TradeFail("连续 5 个 NPC 都没偷成，偷窃停下", 1); break; }
                    failed = 0;
                    if (got.Ok) { done++; tradeTotals["steal"] = TradeTotal("steal") + 1; tradeTotals["stealGold"] = TradeTotal("stealGold") + (long)got.Value; var act = TradeAct("steal", TradeNpcName(npc, pack)); act["pack"] = TradePackName(pack); TradeBook("steal", act); continue; }
                    if (got.Why != "") { TradeSay(got.Why); if (got.Stop) { if (done == 0) tradeStepNote = got.Why; yield break; } }
                    break;
                }
            }
        }
    }

    // 最早什么时候又能偷（冷却到期的最早时刻，按服务器时间）；读不到就不写
    string TradeStealNext(List<int> groups, List<int> packs, HashSet<int> mine)
    {
        try
        {
            var all = TradeStealPacks(groups);
            long first = 0;
            foreach (int pack in packs)
            {
                Dictionary<int, List<int>> npcs;
                if (!all.TryGetValue(pack, out npcs)) continue;
                foreach (var x in npcs)
                    foreach (int g in x.Value.Where(mine.Contains))
                    {
                        long end = StealEnd(x.Key, g, ὮὪὯὧὬὠὠὣὠὧὠ.ὥὨὢὦὯὠὢὥὠὥὦ(x.Key, g));
                        if (end > 0 && (first == 0 || end < first)) first = end;
                    }
            }
            // 记的是 UTC 毫秒（TimerManager.UnixTimeStampToDateTime 加 9 小时才是服务器时间）；玩家看的是本机时间
            return first == 0 ? "" : "，" + new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(first).ToLocalTime().ToString("MM-dd HH:mm") + " 起恢复";
        }
        catch { return ""; }
    }

    // 这一轮还能偷几次：所选卡带里本周还没偷过的 NPC 数（和偷窃那步同一套筛选）
    int TradeStealLeft()
    {
        try
        {
            var groups = TradeStealGroups();
            if (groups.Count == 0) return 0;
            var all = TradeStealPacks(groups);
            var packs = TradeInts("steal.packs");
            if (packs.Count == 0) packs = all.Keys.ToList();
            var mine = TradeStealMine(groups);
            int n = 0;
            foreach (int pack in packs)
            {
                Dictionary<int, List<int>> npcs;
                if (all.TryGetValue(pack, out npcs)) n += npcs.Count(x => x.Value.Any(g => mine.Contains(g) && !TradeStolen(x.Key, g)));
            }
            return n;
        }
        catch { return 0; }
    }

    // 冷却到期时间只有进过那张卡带游戏才有（12-22 实机：重新登录后全偷过了还把 8 张卡带都进一遍），所以读到过的记进 steal-log.json，没读到时用记的。
    // 换了账号（角色编号对不上）就作废
    static Dictionary<string, long> stealLog;
    static string stealLogAccount = "";

    static long StealEnd(int npc, int group, long end)
    {
        try
        {
            var chars = ὪὮὣὫὮὮὣὩὥὯὠ.ὣὥὫὤὦὡὨὢὮὩὧ;
            if (chars == null || chars.Count == 0 || String.IsNullOrEmpty(PackCache.Dir)) return end;
            string account = chars.Min(c => c.InvenIndex).ToString(), file = Path.Combine(Path.GetDirectoryName(PackCache.Dir), "steal-log.json");
            if (stealLog == null || stealLogAccount != account)
            {
                stealLog = new Dictionary<string, long>();
                stealLogAccount = account;
                try
                {
                    var saved = File.Exists(file) ? JObject.Parse(File.ReadAllText(file)) : null;
                    if (saved != null && (string)saved["account"] == account) foreach (var p in ((JObject)saved["ends"]).Properties()) stealLog[p.Name] = (long)p.Value;
                }
                catch { }
            }
            string key = npc + ":" + group;
            long old;
            stealLog.TryGetValue(key, out old);
            if (end <= 0) return old;
            if (end == old) return end;
            stealLog[key] = end;
            WriteAtomic(file, new JObject { { "account", account }, { "ends", JObject.FromObject(stealLog) } }.ToString());
            return end;
        }
        catch { return end; }
    }

    static bool TradeStolen(int npc, int group)
    {
        try
        {
            long end = ὮὪὯὧὬὠὠὣὠὧὠ.ὥὨὢὦὯὠὢὥὠὥὦ(npc, group);
            end = StealEnd(npc, group, end);
            return end > 0 && ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.UnixTimeStampToDateTime(end) > TradeServerNow();
        }
        catch { return false; }
    }

    // 自己有、能用的偷窃角色的天赋组；没体检到时按全部算
    HashSet<int> TradeStealMine(List<int> groups)
    {
        TradeTalent.Entry e;
        var mine = new HashSet<int>();
        if (tradeTalents != null && tradeTalents.TryGetValue(TalentSteal, out e)) foreach (var h in e.Holders) if (h.Usable && h.Skill != null) mine.Add(h.Skill.GroupId);
        return mine.Count > 0 ? mine : new HashSet<int>(groups);
    }

    static List<int> TradeStealGroups()
    {
        return TradeData.Rows<TalentSkillTable>("TalentSkillTable").Where(r => r.ClassType == TalentSteal).Select(r => r.GroupId).Distinct().ToList();
    }

    // 卡带 → (NPC → 它自己的偷窃天赋组)
    static Dictionary<int, Dictionary<int, List<int>>> tradeStealCache;
    static int tradeStealAt = -1;
    static Dictionary<int, Dictionary<int, List<int>>> TradeStealPacks(List<int> groups)
    {
        if (tradeStealCache != null && tradeStealAt == PackCache.Changes) return tradeStealCache;
        tradeStealAt = PackCache.Changes;
        var result = new Dictionary<int, Dictionary<int, List<int>>>();
        bool skipped = false;
        foreach (var pack in ὤὪὬὫὩὤὬὮὦὧὠ.ὫὫὭὥὧὢὧὫὩὭὫ)
        {
            if (pack == null || result.ContainsKey(pack.Id)) continue;
            int pid = pack.Id;
            if (!PackCache.Unlocked(pid)) continue;   // 未解锁的卡带不扫、不去
            try
            {
                // 卡带设计缓存（0.1.31）：有缓存直接用，没缓存就扫一次（先确认文件在、同一帧读完关上）
                string why;
                var e = PackCache.Get(pid, null, out why);
                if (e == null) { skipped = true; continue; }
                var map = new Dictionary<int, List<int>>();
                foreach (var block in (JArray)e["steal"])
                    foreach (var n in (JArray)block["npcs"])
                    {
                        int id = (int)n["id"];
                        if (map.ContainsKey(id)) continue;
                        var own = ((JArray)n["groups"] ?? new JArray()).Select(x => (int)x).Where(groups.Contains).Distinct().ToList();
                        if (own.Count > 0) map[id] = own;
                    }
                if (map.Count > 0) result[pid] = map;
            }
            catch { skipped = true; }
        }
        if (!skipped) tradeStealCache = result;   // 有卡带没读到就不缓存，下次再试
        return result;
    }

    // ================= 一键日常「跑商」项 =================
    IEnumerator DailyTrade(DailyTask t)
    {
        if (!TradeEnabled) { TradeBlocked("一键日常"); t.State = "skip"; t.Result = "跑商还没开放"; yield break; }
        if (tradeRunning) { t.State = "fail"; t.Result = "跑商已经在跑（F10 或终端开的）"; yield break; }
        var outcome = new TradeOutcome();
        yield return TradeDriver(null, "一键日常", t, outcome);
        if (outcome.Level >= 2 || outcome.Level == 0 && outcome.Text != "") { t.State = "fail"; t.Result = tradeResult; yield break; }
        if (TradeSummary() == TradeNothing) { t.State = outcome.Text != "" ? "fail" : "none"; t.Result = tradeResult + (outcome.Text == "" && tradeIdle.Count > 0 ? "（" + string.Join("；", tradeIdle.ToArray()) + "）" : ""); yield break; }
        t.State = "done";
        Got(t, tradeResult);
    }

    // ================= F10「跑商」页 =================
    // F10 拨开关：写回 trade-plan.json（同终端那份，只改这一项和它的修改时间 atKey），终端读状态里的修改时间比自己新就跟着改
    void TradeSetSellRaw(bool on) { TradeSetPlan("sellRaw", on ? 1 : 0, "sellRawAt", "出售多余原材料"); }

    void TradeSetPlan(string path, JToken value, string atKey, string label)
    {
        try
        {
            JObject plan = null;
            try { if (File.Exists(tradePlanPath)) plan = JObject.Parse(File.ReadAllText(tradePlanPath)); } catch { }
            if (plan == null || (string)plan["kind"] != "trade-plan") plan = tradePlan.DeepClone() as JObject ?? new JObject();
            plan["kind"] = "trade-plan";
            var parts = path.Split('.');
            JObject node = plan;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var child = node[parts[i]] as JObject;
                if (child == null) node[parts[i]] = child = new JObject();
                node = child;
            }
            node[parts[parts.Length - 1]] = value;
            plan[atKey] = DateTime.UtcNow.ToString("o");
            Directory.CreateDirectory(Path.GetDirectoryName(tradePlanPath));
            WriteAtomic(tradePlanPath, plan.ToString(Newtonsoft.Json.Formatting.Indented));
            tradePlan = plan;
            tradePlanStamp = File.GetLastWriteTimeUtc(tradePlanPath);
            tradeNextPreview = 0;
            TradeSay(label + "：" + value + "（F10 改的）");
            TradeWriteStatus();
        }
        catch (Exception error) { TradeSay("改「" + label + "」没写成：" + error.Message); }
    }

    void DrawTradeTab()
    {
        if (!TradeEnabled) return;
        Card(tradeRunning ? sFocus : sCard, "跑商", () =>
        {
            Heading("跑商（测试中）");
            GUILayout.Label("跑商和跑图还在测试：第一次请在旁边看着跑完一轮，不对就点停止，再到终端「问题反馈」告诉作者。", Colored(CMuted, false));
            string block = tradeRunning ? "" : TradeBlock();
            GUI.enabled = tradeRunning || block == "";
            if (GUILayout.Button(tradeRunning ? (tradeStopAsked ? "正在停止…" : "停止跑商") : "开始跑商（按终端跑商页的设置）", tradeRunning ? GUI.skin.button : PrimaryButton())) ToggleTrade();
            GUI.enabled = true;
            if (block != "") GUILayout.Label("现在不能开始：" + block, Colored(CMuted, false));
            var on = new List<string>();
            for (int i = 0; i < TradeStepIds.Length; i++) if (TradeOn(TradeStepIds[i])) on.Add(TradeStepNames[i]);
            GUILayout.Label("这一轮会做：" + (on.Count == 0 ? "（都没打开）" : string.Join("、", on.ToArray())) + "；天赋神药保留 " + TradeNum("crystalFloor", 0) + "，金币保留 " + TradeNum("goldFloor", 0) + "（0 = 不限）", Colored(Color.white, false));
            GUI.enabled = !tradeRunning;
            bool raw = TradeSellRaw();
            bool rawNew = GUILayout.Toggle(raw, " 允许出售多余原材料（关着时只卖做好的料理；终端跑商页同一个开关）");
            GUI.enabled = true;
            if (rawNew != raw && !tradeRunning) TradeSetSellRaw(rawNew);
            if (tradeRunning) GUILayout.Label("正在：" + tradeStep, Colored(CGood, true));
            else if (tradeResult != "") GUILayout.Label("上一轮：" + tradeResult, Colored(tradeLevel >= 2 ? CBad : tradeLevel == 1 ? CWarn : CGood, false));
            foreach (var s in tradeSteps) GUILayout.Label("· " + s, Colored(CMuted, false));
            GUILayout.Label("只调游戏界面自己的按钮：卖、买、砍价、料理、偷窃前都会核对；钻石和抽卡相关的不碰；路上弹出确认窗就按「取消」、跳过那一样接着跑，绝不替您付钱。设置在终端跑商页改，日志写 trade.log。", Colored(CMuted, false));
        });
        Card(sCard, "今天的出售", () =>
        {
            Heading("今天的出售（出售日）");
            if (tradePreview.Count == 0) { GUILayout.Label("今天出售日没有背包里有的东西。" + tradePreviewNote, Colored(CMuted, false)); return; }
            foreach (var x in tradePreview.Take(15))
            {
                int sell = (int)x["sell"];
                GUILayout.Label((string)x["name"] + "  有 " + x["owned"] + "，留 " + x["keep"] + (sell > 0 ? "，卖 " + sell + "（" + x["rate"] + "%，约 " + x["income"] + " 金币）" : "，不卖：" + x["note"]), Colored(sell > 0 ? Color.white : CMuted, false));
            }
            GUILayout.Label(tradePreviewNote, Colored(CMuted, false));
        });
        DrawMapCard();
        Card(sCard, "跑商日志", () =>
        {
            Heading("最近的日志");
            foreach (var line in tradeLines.Skip(Math.Max(0, tradeLines.Count - 12))) GUILayout.Label(line, Colored(CMuted, false));
        });
    }
}
