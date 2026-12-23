using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 跑商（助手 0.1.21 起，trade-daily-plan.md §3）：操作游戏界面的一层。
// 规矩：只调游戏界面自己的处理函数（玩家点按钮时游戏调的那个），不自造请求、不绕过按钮；花的只有金币、天赋神药（场景货币）和材料，
// 路上弹出的确认窗由 TradePopupTick 处理掉（能取消的按「取消」、绝不替玩家付钱），不让它卡住整轮；任何一步找不到界面处理就停下写清原因。逆向依据（客户端 2.41.13）：
// - 进卡带：PackManager.EnterPack(ὤὪὬὫὩὤὬὮὦὧὠ.ὧὥὯὨὯὫὯὠὥὣὤ(卡带))（和游戏「内容捷径」同一个函数，SoulAuto.cs 同样用）
// - 找商人：FieldNpcTable 里交互类型 Shop、InteractionValue 是这家店的 NPC，从卡带设计缓存查（PackCache.ShopNpc；游戏自己的查商人函数查别的卡带会弹错误窗，0.1.37 起不用）
// - 走过去：GameFieldManager.MoveAutoMoveTarget(npcId, NPC, true)（GameFieldManager.cs:9795，小地图「自动移动」）：游戏自己判断这个 NPC
//   能不能传送（MapUiObjectTable.QuikAutoMove == 1 才传送，否则寻路走过去，跨图自动走到门），不直接调传送函数（冷审 H3）
// - 打开快捷菜单：NPCController.InteractionFieldObject()（玩家在 NPC 旁按交互键）→ QuickMenuUI
// - 商店：快捷菜单「商店」按钮 QuickMenuCommonButton.OnClickUI（:1053 → :777 Shop 分支 → ὠὭὪὣὠὣὭὭὭὨὭ.ὦὧὮὨὡὨὫὯὧὪὩ 打开 ShopUI）
// - 出售：ShopUI「出售」页签 OnClickUI(_sellButton.root)；单件出售照 ShopLoopScrollItem.OnClick（:423）打开 ShopPopupUI.SetShopPopup，
//   数量滑条 SliderSelectCount.SetCountByMinMax，再 ShopPopupUI.OnClickUI(_objSellButton)（:1909，游戏自己校验后调出售函数并关弹窗）
// - 砍价 / 偷窃 / 料理 / 吸收：快捷菜单天赋项 QuickMenuTalentSkillLoopScrollItem.OnClick()（:596，玩家点天赋图标），
//   砍价 → DiscountPopupUI.OnClickUI(_objButtonOk)（:113）；偷窃 → StealInfoPopupUI.OnClickUI(_objButtonOk)（:190）；
//   料理 → CookingSelectUI.OnCookingUI(配方) → CookingUI.OnClickUI(_craftButton.objButtonRoot)（:337）
// - 一键买收藏：ShopUI.OnClickUI(_buttonFavorite)（:1779 → ὢὯὭὦὧὬὦὯὧὣὫ :1571）→ BuyFavoritePopupUI.OnClickUI(_buttonBuy)（:205）。
//   注意：游戏的一键购买买的是**所有卡带所有店**的收藏（ShopUI.cs:722 / :1503），一轮只按一次，按前核对店号（冷审 H2）
// - 自己的天赋菜单：GameFieldDefaultUI.OnClickUI(_buttonFieldSkill)（:6023，游戏先查能不能用天赋、手里有没有场景道具）
public sealed partial class GearAssistant
{
    const BindingFlags TradeInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    const int TalentSteal = 1, TalentAbsorb = 4, TalentCooking = 7, TalentDiscount = 16, TalentSpeed = 13;

    sealed class TradeFail : Exception
    {
        public readonly int Level;   // 0 = 玩家停止，1 = 条件不满足、跳过这一步，2 = 出错、整轮停
        public TradeFail(string message, int level) : base(message) { Level = level; }
    }

    static object TradeField(object target, string name)
    {
        if (target == null) return null;
        var f = target.GetType().GetField(name, TradeInst);
        if (f == null) throw new TradeFail("游戏更新后界面字段 " + target.GetType().Name + "." + name + " 找不到了（要重新核对）", 2);
        return f.GetValue(target);
    }

    static object TradeCall(object target, string name, params object[] args)
    {
        var m = target.GetType().GetMethods(TradeInst).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == args.Length);
        if (m == null) throw new TradeFail("游戏更新后界面函数 " + target.GetType().Name + "." + name + " 找不到了（要重新核对）", 2);
        try { return m.Invoke(target, args); }
        catch (TargetInvocationException error) { throw new TradeFail("游戏界面函数出错：" + (error.InnerException ?? error).Message, 2); }
    }

    static DateTime TradeServerNow() { return ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.Now(); }
    static long TradeCrystal() { try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(ὬὢὩὮὠὫὨὨὦὦὥ.Catalyst); } catch { return -1; } }
    static long TradeGold() { try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(ὬὢὩὮὠὫὨὨὦὦὥ.Gold); } catch { return -1; } }
    static int TradeBag(int type, int id) { try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὥὯὯὧὪὤὥὥὯὪὬ((ὬὢὩὮὠὫὨὨὦὦὥ)type, id, ὬὧὮὧὪὡὫὩὪὨὢ.Inven); } catch { return -1; } }

    // 这张卡带能不能去：当前卡带，或账号已拥有的卡带。
    // 不用游戏的 GetPackState（ὭὯὧὪὠὡὪὠὣὢὥ）：没拥有的卡带它会去查「能不能买」→ ContentOpen 检查断言 UserInfo，
    // 没登录（标题界面）时弹「Data not found exception. (UserInfo, id:0)」错误窗（12-19 实机）；当前卡带它还返回 CurPack 而不是 MovablePack
    static bool TradePackMovable(int pack)
    {
        if (pack <= 0) return false;
        try { return pack == TradePackNow() || ὪὮὣὫὮὮὣὩὥὯὠ.ὫὡὬὥὮὪὤὮὮὡὪ(pack); } catch { return false; }
    }

    // 剧情打到哪：0 打完了 / 这张卡带没有剧情，1 打到一半，2 还没开始，3 正在重玩。
    // 没打完的卡带里通往别的图的门没开（门按剧情任务开放），还没开始的一进去就自动播开场剧情（12-22 实机：火晶片）。剧情留给玩家自己看，助手不推进
    static int TradePackStory(int pack)
    {
        try
        {
            var row = ὤὪὬὫὩὤὬὮὦὧὠ.ὧὥὯὨὯὫὯὠὥὣὤ(pack);
            if (row == null) return 2;
            var type = (Define_PackType)row.PackType;
            if (type != Define_PackType.PackStory && type != Define_PackType.PackChar && type != Define_PackType.PackEvent && type != Define_PackType.PackTutorial
                && type != Define_PackType.PackHidden && type != Define_PackType.PackMasterStory) return 0;
            var info = ὪὮὣὫὮὮὣὩὥὯὠ.ὧὥὯὨὯὫὯὠὥὣὤ(pack);
            if (info == null) return 2;
            if (info.IsPackComplete) return info.IsRetry ? 3 : 0;
            return info.ClearQuestCount > 0 ? 1 : 2;
        }
        catch { return 2; }
    }

    // 助手能进：开放了，剧情至少开始过（或者玩家现在就在里面）
    static bool TradePackEnterable(int pack) { return TradePackMovable(pack) && (pack == TradePackNow() || TradePackStory(pack) != 2); }

    bool tradeStoryStop;   // 正在进一张剧情没打完的卡带：触发剧情就马上停，不等也不点

    // 定时读取（预览、状态文件里的游戏数值）的总开关：数据库已载入 + 已登录 + 在野外 / 大厅（GameFieldManager 在）。
    // 标题界面数据库也是载入的（gameReady 为真），只看 gameReady 会在标题界面读账号数据，游戏弹错误窗
    bool TradeCanRead() { return gameReady && LoggedIn() && TradeData.GameReady(); }

    static int TradePackNow()
    {
        try { var packs = gamfs.Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ; return packs == null ? 0 : packs.ὬὣὧὪὥὡὨὮὣὫὬ; } catch { return 0; }
    }

    static bool TradeSwitching()
    {
        try
        {
            var packs = gamfs.Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
            return packs == null || packs.ὫὫὨὯὪὭὧὩὠὪὠ || CraftUi<LoadingUI>(false) != null;
        }
        catch { return true; }
    }

    static PlayerController TradePlayer()
    {
        try { var field = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ; return field == null ? null : field.ὭὩὩὯὠὪὯὢὯὬὬ; } catch { return null; }
    }

    static bool TradeStory()
    {
        try { var play = ὥὠὧὣὧὬὮὢὨὢὭ.ὦὣὮὡὪὪὫὨὯὩὫ; return play != null && (play.ὯὠὫὪὩὯὥὧὩὤὤ || play.ὣὠὡὫὤὤὥὧὥὤὦ); } catch { return false; }
    }

    // 能走动的地图上、没有别的界面盖着（只允许场景默认界面）
    static bool TradeFieldIdle()
    {
        if (TradeSwitching() || TradePlayer() == null || TradeStory()) return false;
        if (TradeConfirmUp()) return false;   // 确认窗属于弹窗层，「最上层界面」会跳过它（冷审 H1），单独看
        var top = ὫὨὨὣὠὥὢὠὪὮὣ.ὢὢὡὪὯὨὢὦὭὫὯ;
        return top is GameFieldDefaultUI;
    }

    static bool TradeConfirmUp() { return ConfirmPopup() != null; }

    // ---------- 确认窗（主人 12-22：「自动跑商不应该被一个确认窗影响」） ----------
    // 跑商在跑时每帧看一眼（TickTrade），弹出来 0.6 秒后：
    // - 小地图「自动移动 / 传送」确认（AutoMoveConfirmPopupUI，只问要不要过去、没有花费）→ 按「确定」；
    // - 有「取消」的（不管写了什么、带不带价格）→ 按「取消」：绝不替玩家付钱、不替玩家做决定，这一样跳过、接着跑；
    // - 只有「确定」、按下去什么都不会发生的提示 → 按「确定」关掉；标了价格的不按「确定」，直接关窗；
    // - 只有「确定」、按下去游戏还要做别的事（断线、维护、要更新这类通知）→ 不按，写明原文、整轮停；
    // 同一句话一轮里弹到第 6 次、或 10 秒还关不掉，也停。服务器错误窗（ErrorMessagePopupUI）是另一种，照旧停；其中的断线窗见 NetLost.cs。
    static string tradePopupStop = "";      // 不为空 = 这个窗助手处理不了，整轮停
    static float tradePopupAt;              // 最后一次按掉的时间
    float tradePopupSeen, tradePopupNext;
    readonly Dictionary<string, int> tradePopupCounts = new Dictionary<string, int>();

    void TradePopupReset() { tradePopupStop = ""; tradePopupAt = tradePopupSeen = tradePopupNext = 0f; tradePopupCounts.Clear(); }

    static bool TradeShown(object part)
    {
        var c = part as Component;
        var o = c != null ? c.gameObject : part as GameObject;
        return o != null && o.activeInHierarchy;
    }

    static string TradePopupText(MessagePopupUI popup)
    {
        var texts = new List<string>();
        foreach (var name in new[] { "_textTitle", "_textMessage" })
            try
            {
                var t = TradeField(popup, name);   // TMP_Text：插件没引用 TextMeshPro，按属性名取文字
                var p = t == null ? null : t.GetType().GetProperty("text");
                string s = p == null ? "" : CraftPlain(p.GetValue(t, null) as string);
                if (s != "") texts.Add(s);
            }
            catch { }
        return texts.Count == 0 ? "没有文字" : string.Join("：", texts.ToArray());
    }

    void TradePopupTick()
    {
        if (!tradeRunning || tradeStopAsked || tradePopupStop != "") return;   // 玩家要求停止后就不再替玩家按
        float now = Time.realtimeSinceStartup;
        var popup = ConfirmPopup();
        var move = popup == null ? CraftUi<AutoMoveConfirmPopupUI>(true) : null;
        if (popup == null && move == null) { tradePopupSeen = 0f; return; }
        if (tradePopupSeen <= 0f) { tradePopupSeen = now; tradePopupNext = now + 0.6f; return; }
        if (now < tradePopupNext) return;
        tradePopupNext = now + 1.5f;
        string text = popup == null ? "自动移动" : TradePopupText(popup);
        try
        {
            if (now - tradePopupSeen > 10f) { tradePopupStop = "游戏的确认窗关不掉（" + text + "）"; TradeSay(tradePopupStop + "，整轮停下"); return; }
            int times;
            tradePopupCounts.TryGetValue(text, out times);
            tradePopupCounts[text] = ++times;
            if (times > 5) { tradePopupStop = "同一个确认窗反复弹（" + text + "）"; TradeSay(tradePopupStop + "，整轮停下"); return; }
            if (move != null)
            {
                move.OnClickUI((TradeField(move, "_buttonOk") as UnityEngine.UI.Button).gameObject);
                tradePopupAt = now;
                TradeSay("游戏问要不要自动移动过去，已按「确定」");
                return;
            }
            var cancel = TradeField(popup, "_buttonCancel") as UnityEngine.UI.Button;
            if (TradeShown(cancel))
            {
                popup.OnClickUI(cancel.gameObject);
                tradePopupAt = now;
                TradeSay("游戏弹了确认窗（" + text + "），已按「取消」，接着跑");
                return;
            }
            bool priced = TradeShown(TradeField(popup, "_currencyLayout")) || TradeShown(TradeField(popup, "_currencyInfo")) || TradeShown(TradeField(popup, "_largeCurrencyInfo"));
            if (!priced && TradeField(popup, "ὧὤὯὤὨὨὣὫὥὢὤ") != null)
            {
                tradePopupStop = "游戏弹了一个只能按「确定」的通知（" + text + "），按下去游戏会做别的事，助手没按";
                TradeSay(tradePopupStop + "，整轮停下；请看游戏画面");
                return;
            }
            var ok = TradeField(popup, "_buttonOK") as UnityEngine.UI.Button;
            if (priced || !TradeShown(ok)) CraftCloseUi(popup); else popup.OnClickUI(ok.gameObject);
            if (ConfirmPopup() == popup) CraftCloseUi(popup);
            tradePopupAt = now;
            TradeSay("游戏弹了提示（" + text + "），已关掉，接着跑");
        }
        catch (Exception error) { TradeSay("处理确认窗出错：" + error.Message); }
    }

    // 等确认窗被处理掉（最多 12 秒）
    IEnumerator TradePopupWait()
    {
        float start = Time.realtimeSinceStartup;
        while (TradeConfirmUp() && tradePopupStop == "" && !tradeStopAsked && Time.realtimeSinceStartup - start < 12f) yield return null;
    }

    static bool TradeErrorSeen() { lock (craftNotices) return craftNotices.Any(n => n.StartsWith("错误窗")); }
    // 点了按钮之后游戏弹过确认窗（助手按了取消）
    static bool TradeAsked() { lock (craftNotices) return craftNotices.Any(n => n.StartsWith("确认窗")); }
    // 等结果时用：成了、游戏报错，或者弹过确认窗、按掉 5 秒后还没成
    static bool TradeSettled(bool got) { return got || TradeErrorSeen() || (TradeAsked() && !TradeConfirmUp() && Time.realtimeSinceStartup - tradePopupAt > 5f); }

    // 每次调游戏的按钮处理前：确认窗还开着就不在它底下点别的，跳过这一样（窗由 TradePopupTick 按掉）
    static void TradeGuard(string what)
    {
        if (NetLost()) throw new TradeFail(what + "前" + NetWhy() + "，整轮停下", 2);
        if (TradeConfirmUp()) throw new TradeFail(tradePopupStop != "" ? tradePopupStop : what + "前游戏弹了确认窗（" + CraftNoticeText() + "），这一样跳过", tradePopupStop != "" ? 2 : 1);
    }

    // ---------- 等待：每一帧看一眼打断（战斗、剧情、确认窗、玩家停止） ----------
    // 战斗 / 剧情：先等它结束（最多 5 分钟，计入日志）；确认窗：等 TradePopupTick 按掉再接着等；玩家点停止：停下
    IEnumerator TradeWait(string what, float seconds, Func<bool> done) { return TradeWait(what, seconds, done, 2); }

    // ---------- 路上撞进战斗：点游戏自己的「自动」按钮打完，再点结算窗的「离开」（12-22 实机：没开自动战斗时停在布阵，一直没人点）----------
    // 自动战斗原来是关的，打完恢复成关。返回 true = 结算窗还开着
    float tradeBattleAt;
    bool tradeBattleLost, tradeAutoMine;

    // 不在战斗里了：助手点开的自动战斗恢复成关（跑商已经停下时由每秒刷新 RefreshBattle 来恢复）
    void TradeAutoRestore()
    {
        if (!tradeAutoMine) return;
        tradeAutoMine = false;
        try { ὢὦὤὬὠὫὧὫὭὪὥ.ὨὨὫὡὮὫὫὮὬὦὦ = false; } catch { }
    }

    bool TradeBattleTick()
    {
        var result = CraftUi<BattleResultUI>(true);
        if (!inBattle && result == null)
        {
            TradeAutoRestore();
            return false;
        }
        if (Time.realtimeSinceStartup < tradeBattleAt || TradeConfirmUp()) return result != null;
        tradeBattleAt = Time.realtimeSinceStartup + 1.5f;
        try
        {
            if (result != null)
            {
                foreach (var name in new[] { "_objectWinExitButton", "_objectLoseExitButton", "_objectExitButton" })
                {
                    var exit = TradeField(result, name) as GameObject;
                    if (exit == null || !exit.activeInHierarchy) continue;
                    if (name == "_objectLoseExitButton") tradeBattleLost = true;
                    result.OnClickUI(exit);
                    break;
                }
                return true;
            }
            var bpm = Bpm();
            if (bpm == null || bpm.IsAutoBattleMode()) return false;
            var ui = TradeField(bpm, "_battleUI") as BattleUIBase;
            var hud = ui == null ? null : ui.ὦὡὣὭὣὪὣὧὩὨὥ;
            var button = hud == null ? null : TradeField(hud, "_objAutoBattleBtn") as BattleUIButton;
            var area = button == null || !button.gameObject.activeInHierarchy ? null : TradeField(button, "_objClickArea") as GameObject;
            if (area == null) return false;
            ui.OnClickUI(area);
            if (bpm.IsAutoBattleMode()) { tradeAutoMine = true; TradeSay("路上撞进战斗：已点开自动战斗，打完接着跑"); }
        }
        catch (Exception error) { TradeSay("点自动战斗出错：" + error.Message); tradeBattleAt = Time.realtimeSinceStartup + 10f; }
        return result != null;
    }

    // timeoutLevel：超时报的级别（料理按份数放宽等待、超时只跳过这道菜 = 1）
    IEnumerator TradeWait(string what, float seconds, Func<bool> done, int timeoutLevel)
    {
        float start = Time.realtimeSinceStartup, paused = 0f, popupFor = 0f;
        bool noted = false, asked = false;
        while (true)
        {
            if (!gameReady) throw new TradeFail(what + "时" + NetWhy() + "，整轮停下", 2);
            if (tradeStopAsked && (!tradeFinishing || tradeForceStop)) throw new TradeFail("玩家点了停止", 0);
            if (TradeConfirmUp())
            {
                if (tradePopupStop != "") throw new TradeFail(what + "时" + tradePopupStop, 2);
                float step = Math.Min(0.5f, Time.unscaledDeltaTime);
                asked = true;
                popupFor += step;
                paused += step;
                if (tradeStopAsked || popupFor > 20f) throw new TradeFail(what + "时游戏开着确认窗（" + CraftNoticeText() + "），助手没再动，请看游戏画面", 2);
                yield return null;
                continue;
            }
            bool ok;
            try { ok = done(); } catch { ok = false; }
            if (ok) yield break;
            bool result = TradeBattleTick();
            if (tradeBattleLost && !inBattle && !result) { tradeBattleLost = false; throw new TradeFail(what + "时撞上怪打输了，整轮停下（角色可能没血了，请先恢复）", 2); }
            if (inBattle || result || TradeStory())
            {
                if (tradeStoryStop && !inBattle) throw new TradeFail(what + "时游戏开始播剧情（这张卡带的剧情还没打完），助手不点，整轮停下；剧情留给您看", 2);
                if (!noted) { noted = true; TradeSay(what + "：被" + (inBattle ? "战斗" : "剧情") + "打断，等它结束（最多 5 分钟" + (inBattle ? "，没开自动战斗就替您点开" : "") + "）"); }
                paused += Math.Min(0.5f, Time.unscaledDeltaTime);
                // 卡在战斗里后面哪一步都做不了，整轮停；收尾时只等 30 秒
                if (paused > (tradeFinishing ? 30f : 300f)) throw new TradeFail(what + "：战斗 / 剧情 " + (tradeFinishing ? "30 秒" : "5 分钟") + "还没结束", 2);
                yield return null;
                continue;
            }
            if (Time.realtimeSinceStartup - start - paused > seconds) throw new TradeFail(what + "：" + (int)seconds + " 秒没完成" + (CraftNoticeText() == "" ? "" : "（游戏提示：" + CraftNoticeText() + "）"), asked ? Math.Min(1, timeoutLevel) : timeoutLevel);
            yield return null;
        }
    }

    // 关掉跑商打开的界面，回到地图（商店用「返回」，快捷菜单用游戏自己的关闭函数）。每一步前都等确认窗处理掉，处理不掉就不再动
    // 砍过价、店里还有没买的时，游戏会问「放弃折扣？」（DiscountCancelPopupUI）：这一轮助手自己砍的价、正常做完这一步才按「确定」；
    // 玩家点了停止、出错收尾、或折扣不是助手砍的，按「取消」把店留着，由玩家决定
    bool tradeDiscountMine;

    // 获得物品之类的弹窗关掉后，游戏会把底下的快捷菜单再亮出来（12-22 实机：偷窃后菜单留在屏幕上），所以关完再看一眼，还开着就再关
    IEnumerator TradeCloseAll()
    {
        for (int i = 0; i < 4; i++)
        {
            yield return TradeCloseOnce();
            yield return TradePopupWait();
            if (TradeConfirmUp() || NetLost() || TradeFieldIdle()) yield break;
            if (CraftUi<QuickMenuUI>(true) == null && CraftUi<ItemGetPopupUI>(true) == null && CraftUi<StealInfoPopupUI>(true) == null) yield break;
        }
    }

    IEnumerator TradeCloseOnce()
    {
        yield return TradePopupWait();
        if (NetLost()) yield break;   // 断线窗开着：什么界面都不动
        if (TradeConfirmUp()) { TradeSay("游戏的确认窗还开着，助手不动别的界面，请看游戏画面"); yield break; }
        CraftCloseUi(CraftUi<ShopPopupUI>(true));
        CraftCloseUi(CraftUi<BuyFavoritePopupUI>(true));
        CraftCloseUi(CraftUi<DiscountPopupUI>(true));
        CraftCloseUi(CraftUi<StealInfoPopupUI>(true));
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        var cook = CraftUi<CookingUI>(false);
        if (cook != null) CraftCloseUi(cook);
        var cookSelect = CraftUi<CookingSelectUI>(false);
        if (cookSelect != null) CraftCloseUi(cookSelect);
        yield return TradePopupWait();
        if (TradeConfirmUp() || NetLost()) yield break;
        // 商店「返回」、快捷菜单：底下那层界面还在播动画时游戏会不声不响地不让关（UIBase.CanCloseUI，12-22 实机），所以等到能关再按，没关掉就再按
        for (int round = 0; round < 4 && CraftUi<ShopUI>(true) != null; round++)
        {
            var shop = CraftUi<ShopUI>(true);
            yield return TradeUntil(4f, () => shop.CanCloseUI());
            yield return TradePopupWait();
            if (TradeConfirmUp() || NetLost()) yield break;
            if (round == 3) { TradeSay("商店按「返回」关不掉，直接关"); CraftCloseUi(shop); }
            else try { shop.OnClickUI(TradeField(shop, "_objBackButton") as GameObject); } catch { CraftCloseUi(shop); }
            yield return TradeUntil(2.5f, () => CraftUi<ShopUI>(true) == null || CraftUi<DiscountCancelPopupUI>(true) != null);
            if (TradeConfirmUp() || NetLost()) yield break;
            var cancel = CraftUi<DiscountCancelPopupUI>(true);
            if (cancel != null)
            {
                // 「确定」= 商店自己关：商店还在播动画时按了不算，窗口却已经收掉（12-22 实机），所以等它能关再按；真关上了才清掉「助手砍的」
                bool drop = tradeDiscountMine && !tradeStopAsked && !tradeFinishing;
                if (drop) { yield return TradeUntil(4f, () => shop.CanCloseUI() && cancel.CanCloseUI()); yield return new WaitForSecondsRealtime(0.5f); }
                try { cancel.OnClickUI(TradeField(cancel, drop ? "_objButtonOk" : "_objButtonCancel") as GameObject); } catch { CraftCloseUi(cancel); }
                if (!drop) { TradeSay("砍过价、还有能买的，游戏问要不要放弃折扣：助手没替您放弃，商店留着"); yield break; }
                yield return TradeUntil(4f, () => CraftUi<ShopUI>(true) == null);
                if (CraftUi<ShopUI>(true) == null) tradeDiscountMine = false;
            }
        }
        var hidden = CraftUi<ShopUI>(false);
        if (hidden != null) CraftCloseUi(hidden);
        for (int round = 0; round < 4 && CraftUi<QuickMenuUI>(false) != null; round++)
        {
            var menu = CraftUi<QuickMenuUI>(false);
            yield return TradeUntil(4f, () => !menu.ὧὡὬὫὧὭὥὡὧὬὪ && menu.CanCloseUI());
            yield return TradePopupWait();
            if (TradeConfirmUp() || NetLost()) yield break;
            try { if (round >= 2) menu.CloseForce(); else menu.CloseQuickMenu(); } catch { CraftCloseUi(menu); }
            yield return TradeUntil(3f, () => CraftUi<QuickMenuUI>(false) == null || !menu.gameObject.activeInHierarchy);
            if (!menu || !menu.gameObject.activeInHierarchy) break;
        }
        yield return TradeUntil(3f, () => TradeFieldIdle());
        yield return new WaitForSecondsRealtime(0.3f);
    }

    // 最多等这么久，条件满足、出了处理不掉的确认窗就不等了；超时不算错
    static IEnumerator TradeUntil(float seconds, Func<bool> done)
    {
        float start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < seconds && tradePopupStop == "" && !NetLost())
        {
            bool ok;
            try { ok = done(); } catch { ok = true; }
            if (ok) yield break;
            yield return null;
        }
    }

    // ---------- 进卡带 ----------
    IEnumerator TradeEnterPack(int pack)
    {
        if (pack <= 0) throw new TradeFail("卡带编号不对（" + pack + "）", 2);
        if (TradePackNow() == pack && TradeFieldIdle()) yield break;
        try { if (!TradePackMovable(pack)) throw new TradeFail("卡带 " + TradePackName(pack) + " 这个账号还没开放，跳过", 1); }
        catch (TradeFail) { throw; }
        catch (Exception error) { throw new TradeFail("读卡带开放状态出错：" + error.Message, 2); }
        yield return TradeCloseAll();
        if (TradePackNow() == pack && TradeFieldIdle()) yield break;   // 已在这张卡带，只是开着界面：关掉就行，不重新加载（冷审 L1）
        // 玩家自己开着别的界面（升级天赋、看背包）：等玩家关掉再接着跑，不连着跳过一串卡带（12-22 实机）
        if (!TradeFieldIdle() && !TradeConfirmUp() && !tradeFinishing)
        {
            TradeSay("游戏里开着别的界面（" + TradeTopName() + "），等关掉再接着跑（最多 3 分钟）");
            float wait = Time.realtimeSinceStartup;
            for (int i = 1; Time.realtimeSinceStartup - wait < 180f && !TradeFieldIdle() && !TradeConfirmUp();)
            {
                if (tradeStopAsked) throw new TradeFail("玩家点了停止", 0);
                // 快捷菜单多半是助手自己留下的：每 5 秒再关一次，不干等
                if (Time.realtimeSinceStartup - wait > 5f * i) { i++; if (CraftUi<QuickMenuUI>(true) != null) yield return TradeCloseAll(); }
                yield return null;
            }
            yield return new WaitForSecondsRealtime(1f);
        }
        if (!TradeFieldIdle()) throw new TradeFail("游戏里开着别的界面或正在切换，没法进卡带（" + TradeTopName() + "）", TradeConfirmUp() ? 2 : 1);
        int story = TradePackStory(pack);
        if (story == 2 && !tradeFinishing) throw new TradeFail("卡带 " + TradePackName(pack) + " 的剧情还没开始，进去会自动播，跳过", 1);
        if (!gameReady || NetLost()) throw new TradeFail("进卡带前" + NetWhy() + "，整轮停下", 2);   // 断线窗开着不切换（12-23 实机撞上过）
        TradeSay("进卡带 " + TradePackName(pack));
        try { gamfs.Singleton<PackManager>.ὯὥὣὭὮὡὯὠὨὭὦ.EnterPack(ὤὪὬὫὩὤὬὮὦὧὠ.ὧὥὯὨὯὫὯὠὥὣὤ(pack)); }
        catch (Exception error) { throw new TradeFail("进卡带出错：" + error.Message, 2); }
        tradeStoryStop = story != 0;
        try
        {
            yield return TradeWait("进卡带 " + TradePackName(pack), 90f, () => TradePackNow() == pack && TradeFieldIdle());
            yield return new WaitForSecondsRealtime(1.5f);
        }
        finally { tradeStoryStop = false; }
    }

    static string TradeTopName()
    {
        try { var top = ὫὨὨὣὠὥὢὠὪὮὣ.ὢὢὡὪὯὨὢὦὭὫὯ; return top == null ? "无" : top.GetType().Name; } catch { return "?"; }
    }

    static string TradePackName(int pack)
    {
        try
        {
            var row = ὤὪὬὫὩὤὬὮὦὧὠ.ὧὥὯὨὯὫὯὠὥὣὤ(pack);
            string name = row == null ? "" : AccountSnapshot.Label(row.PackNameTextId);
            return String.IsNullOrEmpty(name) ? "#" + pack : name + "（" + pack + "）";
        }
        catch { return "#" + pack; }
    }

    static string TradeNpcName(int npc, int pack)
    {
        try
        {
            var dto = ὬὥὧὠὫὥὦὯὤὠὩ.ὨὨὮὪὦὢὧὨὬὨὬ(pack, npc);
            string name = dto == null ? "" : AccountSnapshot.Label(dto.ὣὫὢὤὬὡὪὢὯὯὠ);
            return String.IsNullOrEmpty(name) ? "NPC " + npc : name;
        }
        catch { return "NPC " + npc; }
    }

    // ---------- 走到 NPC 旁边，打开它的快捷菜单 ----------
    // 打开 NPC 菜单；偷窃、砍价这类对着 NPC 用的天赋只在这里能升级，熟练度满了就顺手升
    IEnumerator TradeOpenNpc(int pack, int npc)
    {
        yield return TradeOpenNpcMenu(pack, npc);
        if (TradeNum("talentUp", 1) == 0) yield break;
        for (int guard = 0; guard < 10 && !tradeStopAsked; guard++)
        {
            var menu = CraftUi<QuickMenuUI>(true);
            var next = menu == null || menu.TalentSkills == null ? null
                : TradeUpgradable(true).FirstOrDefault(h => menu.TalentSkills.Any(x => x != null && x.ὬὬὩὫὧὩὧὪὣὥὣ == h.InvenIndex));
            if (next == null) break;
            yield return TradeTalentUpgradeSafe(next, true);
            if (CraftUi<QuickMenuUI>(true) == null) yield return TradeOpenNpcMenu(pack, npc);
        }
    }

    IEnumerator TradeOpenNpcMenu(int pack, int npc)
    {
        yield return TradeEnterPack(pack);
        string name = TradeNpcName(npc, pack);
        var menu = CraftUi<QuickMenuUI>(true);
        if (menu != null && menu.ὦὬὮὭὬὧὥὤὥὫὮ != null && menu.ὦὬὮὭὬὧὥὤὥὫὮ.ὤὩὦὮὩὭὫὢὪὮὡ != null && menu.ὦὬὮὭὬὧὥὤὥὫὮ.ὤὩὦὮὩὭὫὢὪὮὡ.ὮὯὣὨὬὮὣὨὮὭὩ == npc) yield break;
        yield return TradeCloseAll();
        if (!TradeFieldIdle()) throw new TradeFail("去找" + name + "前游戏开着别的界面（" + TradeTopName() + "）", 1);
        if (!TradeNear(npc, 3.5f))
        {
            bool teleport = false;
            try { teleport = ὢὣὬὢὫὦὮὬὡὨὯ.ὩὢὬὮὠὦὤὭὠὧὭ(npc); } catch { }
            TradeSay((teleport ? "传送到 " : "走到 ") + name + " 旁边");
            lock (craftNotices) craftNotices.Clear();
            craftWatch = true;
            TradeGuard("去找" + name);
            try { GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ.MoveAutoMoveTarget(npc, ὧὩὮὩὩὬὢὬὫὣὢ.NPC, true); }
            catch (Exception error) { throw new TradeFail("去" + name + "旁边出错：" + error.Message, 1); }
            float start = Time.realtimeSinceStartup;
            yield return TradeWait("去 " + name + " 旁边", 150f, () => Time.realtimeSinceStartup - start > 2f && TradeFieldIdle()
                && (TradeNear(npc, 4f) || CraftNoticeText() != "" && !TradeMoving()));
            if (!TradeNear(npc, 6f)) throw new TradeFail("没走到 " + name + " 旁边（" + (CraftNoticeText() == "" ? "游戏没给路" : "游戏提示：" + CraftNoticeText()) + "），跳过", 1);
            yield return new WaitForSecondsRealtime(1f);
        }
        NPCController controller = null;
        try { controller = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ.GetNPCController(npc); } catch { }
        if (controller == null) throw new TradeFail("地图上没找到 " + name + "，跳过", 1);
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeGuard("和" + name + "对话");
        try { controller.InteractionFieldObject(); }
        catch (Exception error) { craftWatch = false; throw new TradeFail("和" + name + "对话出错：" + error.Message, 2); }
        yield return TradeWait("打开 " + name + " 的菜单", 15f, () =>
        {
            var m = CraftUi<QuickMenuUI>(true);
            return m != null && m.ὦὬὮὭὬὧὥὤὥὫὮ == controller && !m.ὧὡὬὫὧὭὥὡὧὬὪ;   // 镜头推近播完，游戏才把「商店」这些按钮显示出来（QuickMenuUI.cs:1091）
        });
        yield return new WaitForSecondsRealtime(0.4f);
    }

    // 游戏的任务导航还在走（QuestNavigationManager 正在导航）
    static bool TradeMoving()
    {
        try { var nav = gamfs.Singleton<QuestNavigationManager>.ὯὥὣὭὮὡὯὠὨὭὦ; return nav != null && nav.ὥὥὤὫὤὤὪὮὮὫὤ; } catch { return false; }
    }

    static bool TradeNear(int npc, float distance)
    {
        try
        {
            var player = TradePlayer();
            var controller = GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ.GetNPCController(npc);
            if (player == null || controller == null || !controller.gameObject.activeInHierarchy) return false;
            return Vector3.Distance(player.transform.position, controller.transform.position) <= distance;
        }
        catch { return false; }
    }

    // ---------- 打开商店（快捷菜单「商店」按钮） ----------
    IEnumerator TradeOpenShop(int shopId, bool discount)
    {
        var shop = CraftUi<ShopUI>(true);
        if (shop != null && shop.ὪὤὦὪὡὭὬὯὡὠὮ == shopId) yield break;
        ShopTable table = null;
        try { table = ὯὦὢὠὮὩὥὩὪὭὭ.ὭὢὩὩὮὫὭὬὦὮὭ(shopId); } catch { }
        if (table == null) throw new TradeFail("商店表里没有 " + shopId, 2);
        int npc = PackCache.ShopNpc(table.PackId, shopId);
        if (npc <= 0) throw new TradeFail("卡带 " + TradePackName(table.PackId) + " 里没找到开商店 " + shopId + " 的商人（或这张卡带还没扫完）", 1);
        yield return TradeOpenNpc(table.PackId, npc);
        if (discount)
        {
            var got = new TradeBox();
            yield return TradeDiscount(got);
            // 砍价成功游戏自己打开这个 NPC 交互列表里的第一家店（TalentSkillManager）；失败（有成功率）只播效果、不开店（冷审 M2）
            var opened = CraftUi<ShopUI>(true);
            if (opened != null && opened.ὪὤὦὪὡὭὬὯὡὠὮ == shopId) { TradeData.SeedOpened(); yield return new WaitForSecondsRealtime(0.8f); yield break; }
            if (opened != null) { TradeSay("砍价后游戏开的是商店 " + opened.ὪὤὦὪὡὭὬὯὡὠὮ + "，不是 " + shopId + "，关掉按原价进"); yield return TradeCloseAll(); }
            if (CraftUi<QuickMenuUI>(true) == null) yield return TradeOpenNpc(table.PackId, npc);
        }
        QuickMenuCommonButton button = null;
        string buttons = "";   // 找不到时写进日志：菜单上实际有哪些按钮（类型:值）
        float look = Time.realtimeSinceStartup;
        while (button == null && Time.realtimeSinceStartup - look < 4f)
        {
            buttons = "";
            foreach (var b in UnityEngine.Object.FindObjectsOfType<QuickMenuCommonButton>())
            {
                try
                {
                    var item = b.ὤὯὮὦὡὪὧὨὤὫὩ;
                    if (!b.gameObject.activeInHierarchy) continue;
                    buttons += " " + item.ὡὫὧὯὤὣὧὭὫὨὩ + ":" + item.ὨὧὮὬὧὨὠὫὫὮὮ;
                    if (item.ὡὫὧὯὤὣὧὭὫὨὩ == ὥὦὮὨὣὩὧὧὭὬὤ.Shop && item.ὨὧὮὬὧὨὠὫὫὮὮ == shopId) { button = b; break; }
                }
                catch { }
            }
            if (button == null) yield return null;
        }
        if (button == null) throw new TradeFail("商人的菜单里没有「商店」按钮（可能声望不够或这家店今天没开；菜单上有：" + (buttons == "" ? "没有按钮" : buttons.Trim()) + "）", 1);
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeGuard("点「商店」");
        try { button.OnClickUI(button.gameObject); }
        catch (Exception error) { throw new TradeFail("点「商店」出错：" + error.Message, 2); }
        yield return TradeWait("打开商店 " + shopId, 20f, () => { var s = CraftUi<ShopUI>(true); return s != null && s.ὪὤὦὪὡὭὬὯὡὠὮ == shopId || CraftNoticeText() != ""; });
        var shown = CraftUi<ShopUI>(true);
        if (shown == null || shown.ὪὤὦὪὡὭὬὯὡὠὮ != shopId) throw new TradeFail("商店 " + shopId + " 没打开（游戏提示：" + CraftNoticeText() + "，可能声望不够）", 1);   // QuickMenuCommonButton.cs:779 声望挡住
        TradeData.SeedOpened();
        yield return new WaitForSecondsRealtime(0.8f);
    }

    sealed class TradeBox { public bool Ok; public int Count; public long Value; public string Why = ""; public bool Stop; }   // Stop = 次数 / 天赋神药 / 角色用尽，后面的也不用试

    // 会同一种天赋的角色可能有几个，每个角色在菜单里各占一项、每天的次数各算各的（次数按天赋组记，12-22 实机：吸收用了 3 次后别的吸收角色仍是 0 次）。
    // 挑谁：先挑还能用的（有每天次数的看剩几次；fit 给额外条件，如偷窃看这个 NPC 冷却没有），再挑等级高的；都不能用时返回等级最高的那个，由调用方说原因
    sealed class TradeTalentPick { public long Inven; public int Index, TalentId; public float Level; public bool Fit; public TalentSkillTable Skill; }

    // 加速跑（飞奔）比的是「加多少速、持续几秒」，不看等级：等级低的角色可能更快或更久
    static float TradeSpeedRank(TalentSkillTable row) { return row.ValueList.Count < 2 ? 0f : row.ValueList[0] * 1000f + row.ValueList[1]; }

    static TradeTalentPick TradeTalentChoose(int classType, Func<TalentSkillTable, bool> fit)
    {
        var menu = CraftUi<QuickMenuUI>(true);
        if (menu == null || menu.TalentSkills == null) return null;
        TradeTalentPick best = null;
        int pack = TradePackNow();
        for (int i = 0; i < menu.TalentSkills.Count; i++)
        {
            try
            {
                var row = menu.TalentSkills[i];
                if (row == null || (int)row.ὧὥὦὥὠὫὫὦὯὡὬ != classType) continue;
                var db = ὪὮὣὫὮὮὣὩὥὯὠ.ὦὬὣὢὤὥὯὣὬὦὪ(row.ὬὬὩὫὧὩὧὪὣὥὣ);
                var talent = ὭὦὯὡὫὭὩὨὡὧὨ.ὣὢὫὤὬὡὡὨὠὪὮ(row.ὭὧὮὣὠὧὮὨὢὨὡ);
                if (db == null || talent == null) continue;
                var skill = ὭὦὯὡὫὭὩὨὡὧὨ.ὥὣὧὫὬὣὠὡὥὫὪ(talent.TalentSkillGroupId, Math.Max(1, db.TalentLevel));
                if (skill == null) continue;
                var pick = new TradeTalentPick { Inven = db.InvenIndex, Index = i, Level = classType == TalentSpeed ? TradeSpeedRank(skill) : classType == TalentStealth && skill.ValueList.Count > 1 ? skill.ValueList[1] : db.TalentLevel, TalentId = talent.Id, Skill = skill };
                pick.Fit = db.Hp > 0 && !talent.BanPackId.Contains(pack) && TradeTalent.LeftOf(skill) != 0 && (fit == null || fit(skill));
                if (best == null || (pick.Fit != best.Fit ? pick.Fit : pick.Level != best.Level ? pick.Level > best.Level : pick.TalentId > best.TalentId)) best = pick;
            }
            catch { }
        }
        return best;
    }

    // 快捷菜单上的天赋项（游戏只给屏幕上看得到的项建对象）：按挑中的角色找；菜单数据读不到时退回按天赋类型找第一个
    static QuickMenuTalentSkillLoopScrollItem TradeTalentItem(int classType, out TalentSkillTable skill, Func<TalentSkillTable, bool> fit = null)
    {
        skill = null;
        var pick = TradeTalentChoose(classType, fit);
        foreach (var item in UnityEngine.Object.FindObjectsOfType<QuickMenuTalentSkillLoopScrollItem>())
        {
            try
            {
                if (!item.gameObject.activeInHierarchy) continue;
                var table = TradeField(item, "ὢὪὠὡὩὦὨὦὪὮὠ") as TalentSkillTable;
                if (table == null || table.ClassType != classType) continue;
                if (pick != null && (long)TradeField(item, "ὦὬὮὥὪὥὫὤὣὤὩ") != pick.Inven) continue;
                skill = table;
                return item;
            }
            catch (TradeFail) { throw; }
            catch { }
        }
        return null;
    }

    // 天赋多的时候列表要滚动才看得到：菜单数据里有、屏幕上没有的，先用游戏列表自己的「滚到第几项」滚过去
    IEnumerator TradeShowTalent(int classType, Func<TalentSkillTable, bool> fit = null)
    {
        TalentSkillTable skill;
        if (TradeTalentItem(classType, out skill, fit) != null) yield break;
        var menu = CraftUi<QuickMenuUI>(true);
        var pick = TradeTalentChoose(classType, fit);
        if (menu == null || pick == null) yield break;
        int index = pick.Index;
        var list = TradeField(menu, "_talentSkillScroll") as TheraBytes.BetterUi.gamfs.BetterLoopScrollRect;
        if (list == null) yield break;
        try { list.FocusToIndex(index); } catch (Exception error) { TradeSay("天赋列表滚动出错：" + error.Message); yield break; }
        float start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < 3f && TradeTalentItem(classType, out skill, fit) == null) yield return null;
        yield return new WaitForSecondsRealtime(0.3f);
    }

    // 点天赋项 = 玩家点天赋图标。快捷菜单处在「设置快捷栏」模式时点它会改玩家的快捷栏，不点
    static void TradeClickTalent(QuickMenuTalentSkillLoopScrollItem item, string what)
    {
        TradeGuard("点" + what);
        var menu = CraftUi<QuickMenuUI>(true);
        if (menu != null && menu.ὠὯὮὤὫὨὢὤὮὣὫ) throw new TradeFail("快捷菜单正处在「设置快捷栏」模式，点" + what + "会改快捷栏，没点", 2);
        try { item.OnClick(); } catch (Exception error) { throw new TradeFail("点" + what + "出错：" + error.Message, 2); }
    }

    // 砍价：快捷菜单（对着商人）里的砍价天赋 → DiscountPopupUI「确定」。只花天赋神药；天赋神药低于下限、弹窗里天赋神药不够就不按
    IEnumerator TradeDiscount(TradeBox got)
    {
        TalentSkillTable skill;
        yield return TradeShowTalent(TalentDiscount);
        var item = TradeTalentItem(TalentDiscount, out skill);
        if (item == null) { got.Why = "菜单里没有砍价天赋（队里没有砍价角色，或技能在冷却）"; TradeSay("没砍价：" + got.Why); yield break; }
        long crystal = TradeCrystal();
        if (crystal < 0 || crystal - skill.CatalystValue < tradeCrystalFloor) { got.Why = "天赋神药 " + crystal + " 个，砍价要 " + skill.CatalystValue + " 个，低于保留下限 " + tradeCrystalFloor; TradeSay("没砍价：" + got.Why); yield break; }
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        craftPaidPopup = false;
        TradeClickTalent(item, "砍价天赋");
        DiscountPopupUI popup = null;
        yield return TradeWait("打开砍价窗", 6f, () => (popup = CraftUi<DiscountPopupUI>(true)) != null || CraftNoticeText() != "");
        if (popup == null) { got.Why = "没弹出砍价窗（" + CraftNoticeText() + "）"; TradeSay("没砍价：" + got.Why); yield break; }
        if (craftPaidPopup) { CraftCloseUi(popup); throw new TradeFail("砍价窗提到了钻石 / 付费货币，没按", 2); }
        var table = TradeField(popup, "ὢὪὠὡὩὦὨὦὪὮὠ") as TalentSkillTable;
        bool enough = (bool)TradeField(popup, "ὣὮὭὠὬὥὣὭὨὬὧ");
        if (table == null || table.ClassType != TalentDiscount || !enough) { CraftCloseUi(popup); got.Why = !enough ? "天赋神药不够" : "弹窗不是砍价"; TradeSay("没砍价：" + got.Why); yield break; }
        var ok = TradeField(popup, "_objButtonOk") as GameObject;
        long before = TradeCrystal();
        TradeSay("砍价：花 " + table.CatalystValue + " 个天赋神药（成功率 " + Mathf.RoundToInt(table.ValueList.Count > 0 ? table.ValueList[0] : 0) + "%，折扣 " + Mathf.RoundToInt(table.ValueList.Count > 1 ? table.ValueList[1] : 0) + "%）");
        TradeGuard("点砍价「确定」");
        try { popup.OnClickUI(ok); } catch (Exception error) { throw new TradeFail("点砍价「确定」出错：" + error.Message, 2); }
        yield return TradeWait("等砍价结果", 25f, () => TradeCrystal() < before || CraftUi<ShopUI>(true) != null);
        // 天赋神药扣了之后再等最多 8 秒看店开没开：开了 = 砍价成功，没开 = 这次没砍成（成功率）
        float settle = Time.realtimeSinceStartup;
        yield return TradeWait("等砍价动画", 15f, () => CraftUi<ShopUI>(true) != null || Time.realtimeSinceStartup - settle > 8f);
        got.Ok = true;
        got.Count = CraftUi<ShopUI>(true) != null ? 1 : 0;
        if (got.Count > 0) tradeDiscountMine = true;
        TradeSay(got.Count > 0 ? "砍价成功，商店打开了" : "这次没砍成（商店没开）");
        got.Value = before - TradeCrystal();
        tradeTotals["crystal"] = TradeTotal("crystal") + got.Value;
        tradeTotals["discount"] = TradeTotal("discount") + 1;
        var act = TradeAct("bargain", TradePackName(TradePackNow()));
        act["ok"] = got.Count > 0;
        TradeBook(tradeBookStep, act);
    }

    // ---------- 出售：商店「出售」页签里一件一件卖 ----------
    // 卖前核对：这一件今天在这家店的倍率 = 出售日倍率（100 + HighPremiumRate），服务器日期没变；卖后核对背包少了这么多
    IEnumerator TradeSellOne(int shopId, SellItemTable row, int count, int expectRate, TradeBox got)
    {
        var shop = CraftUi<ShopUI>(true);
        if (shop == null || shop.ὪὤὦὪὡὭὬὯὡὠὮ != shopId) throw new TradeFail("商店 " + shopId + " 没开着", 2);
        if (shop.ὫὮὯὯὫὪὢὣὨὩὭ != ὤὯὯὢὥὡὣὪὣὦὯ.Sell)
        {
            var sellButton = TradeField(shop, "_sellButton");
            var root = TradeField(sellButton, "root") as GameObject;
            if (root == null || !root.activeInHierarchy) throw new TradeFail("商店 " + shopId + " 没有「出售」页签（玩家点不到），不卖", 1);
            TradeGuard("切到「出售」页");
            try { shop.OnClickUI(root); } catch (Exception error) { throw new TradeFail("切到「出售」页出错：" + error.Message, 2); }
            yield return TradeWait("切到出售页", 5f, () => shop.ὫὮὯὯὫὪὢὣὨὩὭ == ὤὯὯὢὥὡὣὪὣὦὯ.Sell);
            yield return new WaitForSecondsRealtime(0.5f);
        }
        string name = TradeItemName(row.ElementType, row.ElementId);
        int before = TradeBag(row.ElementType, row.ElementId);
        int left = count, rounds = 0;
        while (left > 0)
        {
            if (++rounds > 40) throw new TradeFail(name + " 卖了 40 次还没卖完，停下看看", 1);
            if (TradeServerNow().Date != tradeDay) throw new TradeFail("服务器日期变了（开始时 " + tradeDay.ToString("MM-dd") + "，现在 " + TradeServerNow().ToString("MM-dd HH:mm") + "），出售日不对了，停下", 1);
            List<ὩὦὦὥὠὤὭὢὦὠὧ> list;
            try { list = shop.GetProducts(); } catch (Exception error) { throw new TradeFail("读出售列表出错：" + error.Message, 2); }
            var entry = list == null ? null : list.Where(p => p != null && p.ὯὭὡὨὪὨὣὥὨὪὤ == row.ElementType && p.ὢὨὠὯὪὨὯὣὧὫὦ == row.ElementId && p.ὮὣὥὡὬὪὫὣὥὪὣ != 0 && p.ὨὥὬὦὢὧὯὣὣὡὮ > 0)
                .OrderByDescending(p => p.ὨὥὬὦὢὧὯὣὣὡὮ).FirstOrDefault();
            if (entry == null) { got.Why = "出售列表里没有 " + name; break; }
            if (entry.ὤὤὡὧὢὨὥὮὯὥὤ != expectRate) throw new TradeFail(name + " 在这家店的倍率是 " + entry.ὤὤὡὧὢὨὥὮὯὥὤ + "%，不是出售日的 " + expectRate + "%，没卖", 1);
            int n = Math.Min(left, entry.ὨὥὬὦὢὧὯὣὣὡὮ);
            int unit = Math.Max(1, row.ElementCount);
            n = n / unit * unit;
            if (n <= 0) break;
            yield return TradeNoPopup();
            ShopPopupUI popup = null;
            ὩὦὦὥὠὤὭὢὦὠὧ chosen = entry;
            lock (craftNotices) craftNotices.Clear();
            craftWatch = true;
            craftPaidPopup = false;
            string setup = "";   // 弹窗是异步加载的，回调里的异常抛不到这里，自己接住
            try
            {
                // 照 ShopLoopScrollItem.OnClick：弹窗回调里设好再显示
                ὫὨὨὣὠὥὢὠὪὮὣ.ὨὣὫὦὨὦὣὫὯὥὩ<ShopPopupUI>(ui =>
                {
                    try
                    {
                        ui.ὭὠὪὧὧὠὡὭὢὯὪ = true;
                        ui.SetActionButtonType(ὧὣὮὪὨὪὧὪὠὡὤ.BuyAndSell);
                        ui.SetShopPopup(chosen, chosen.ὨὥὬὦὢὧὯὣὣὡὮ, shopId, ὤὯὯὢὥὡὣὪὣὦὯ.Sell, shop.ὤὡὨὣὠὡὩὦὣὥὧ);
                        ui.SetActiveSlideSelectCount(true);
                        ui.SetActiveCostumeSkillIcon(false);
                    }
                    catch (Exception error) { setup = error.Message; }
                });
            }
            catch (Exception error) { throw new TradeFail("打开出售窗出错：" + error.Message, 2); }
            yield return TradeWait("打开 " + name + " 的出售窗", 6f, () => setup != "" || (popup = CraftUi<ShopPopupUI>(true)) != null);
            yield return new WaitForSecondsRealtime(0.3f);
            if (setup != "") { CraftCloseUi(CraftUi<ShopPopupUI>(false)); throw new TradeFail("设置出售窗出错：" + setup, 2); }
            TradePopupCheck(popup, chosen, shopId, ὤὯὯὢὥὡὣὪὣὦὯ.Sell, name);
            var slider = TradeField(popup, "_sliderCount") as SliderSelectCount;
            if (slider == null) throw new TradeFail("出售窗的数量滑条没找到", 2);
            try { slider.SetCountByMinMax(n); } catch (Exception error) { throw new TradeFail("设数量出错：" + error.Message, 2); }
            yield return null;
            if (slider.ὫὭὢὯὮὥὢὧὭὧὡ != n) { CraftCloseUi(popup); throw new TradeFail(name + " 数量没设上（想卖 " + n + "，窗口里是 " + slider.ὫὭὢὯὮὥὢὧὭὧὡ + "）", 2); }
            var sell = TradeField(popup, "_objSellButton") as GameObject;
            if (sell == null || !sell.activeInHierarchy) { CraftCloseUi(popup); throw new TradeFail(name + " 的出售按钮是灰的（声望不够或不能卖）", 1); }
            int bagBefore = TradeBag(row.ElementType, row.ElementId);
            long goldBefore = TradeGold();
            TradeSay("卖 " + name + " ×" + n + "（倍率 " + entry.ὤὤὡὧὢὨὥὮὯὥὤ + "%，单价约 " + entry.ὨὯὮὡὭὫὭὢὧὫὥ + "）");
            TradePopupCheck(popup, chosen, shopId, ὤὯὯὢὥὡὣὪὣὦὯ.Sell, name);
            TradeGuard("点「出售」");
            try { popup.OnClickUI(sell); } catch (Exception error) { throw new TradeFail("点「出售」出错：" + error.Message, 2); }
            yield return TradeWait("等 " + name + " 卖完", 20f, () => TradeSettled(TradeBag(row.ElementType, row.ElementId) <= bagBefore - n));
            if (TradeErrorSeen()) throw new TradeFail("出售时游戏弹了错误窗：" + CraftNoticeText(), 2);
            yield return new WaitForSecondsRealtime(0.5f);
            int sold = bagBefore - TradeBag(row.ElementType, row.ElementId);
            long income = TradeGold() - goldBefore;
            got.Count += sold;
            got.Value += Math.Max(0, income);
            left -= sold;
            if (sold <= 0 && TradeAsked()) { CraftCloseUi(CraftUi<ShopPopupUI>(true)); throw new TradeFail(name + " 没卖：游戏弹了确认窗，助手按了取消", 1); }
            if (sold <= 0) throw new TradeFail(name + " 点了出售，背包数量没变", 2);
        }
        int after = TradeBag(row.ElementType, row.ElementId);
        if (got.Count > 0 && before - after != got.Count) TradeSay("核对：" + name + " 背包从 " + before + " 变成 " + after + "，助手记的是卖了 " + got.Count);
        got.Ok = got.Count > 0;
    }

    // 开单件弹窗前：上一个弹窗还在（关闭动画里）就先关掉等它消失，免得拿到别的商品的窗（冷审 M4）
    IEnumerator TradeNoPopup()
    {
        var old = CraftUi<ShopPopupUI>(true);
        if (old == null) yield break;
        CraftCloseUi(old);
        yield return TradeWait("等上一个商品窗关掉", 5f, () => CraftUi<ShopPopupUI>(true) == null);
    }

    // 弹窗核对：商品、UID（出售 ≠ 0，购买 = 0；这个按钮 UID 为 0 时走购买）、模式、店、倍率都对得上才按（ShopPopupUI.SetShopPopup :802 / OnClickUI :1907）
    static void TradePopupCheck(ShopPopupUI popup, ὩὦὦὥὠὤὭὢὦὠὧ entry, int shopId, ὤὯὯὢὥὡὣὪὣὦὯ mode, string name)
    {
        if (popup == null) throw new TradeFail(name + " 的商品窗不见了", 2);
        long uid = Convert.ToInt64(TradeField(popup, "ὯὪὦὨὪὦὥὬὫὢὪ"));
        int product = Convert.ToInt32(TradeField(popup, "ὦὯὠὯὮὮὨὡὨὢὢ"));
        int itemType = Convert.ToInt32(TradeField(popup, "ὠὧὡὭὦὥὯὥὦὣὠ")), itemId = Convert.ToInt32(TradeField(popup, "ὦὬὧὪὧὯὭὠὯὡὩ"));
        int shop = Convert.ToInt32(TradeField(popup, "ὤὨὯὫὮὠὯὩὭὬὨ")), rate = Convert.ToInt32(TradeField(popup, "ὦὩὠὦὨὭὩὣὡὤὠ"));
        var kind = TradeField(popup, "ὯὯὨὧὨὠὥὭὨὤὪ");
        var popupKind = TradeField(popup, "ὣὯὮὦὤὧὥὮὫὥὮ");
        string bad = "";
        if (popupKind == null || popupKind.ToString() != "ShopPopup") bad = "不是商店商品窗";
        else if (kind == null || !kind.Equals(mode)) bad = "模式不是" + (mode == ὤὯὯὢὥὡὣὪὣὦὯ.Sell ? "出售" : "购买");
        else if (shop != shopId) bad = "店号是 " + shop;
        else if (product != entry.ὮὯὣὨὬὮὣὨὮὭὩ || itemType != entry.ὯὭὡὨὪὨὣὥὨὪὤ || itemId != entry.ὢὨὠὯὪὨὯὣὧὫὦ) bad = "商品对不上";
        else if (uid != Convert.ToInt64(entry.ὮὣὥὡὬὪὫὣὥὪὣ) || (mode == ὤὯὯὢὥὡὣὪὣὦὯ.Sell) != (uid != 0)) bad = "商品 UID 对不上（" + uid + "）";
        else if (rate != entry.ὤὤὡὧὢὨὥὮὯὥὤ) bad = "倍率是 " + rate + "%";
        if (bad != "") { CraftCloseUi(popup); throw new TradeFail(name + " 的商品窗核对不上：" + bad + "，没按", 2); }
    }

    // 付费边界（主人 12-18 定：「只有钻石和抽卡算是付费的」）：钻石 / 付费货币（Cash 1、Jewelry 2、FreeJewelry 3）和抽卡相关的东西不碰，其余（金币、天赋神药、材料…）按收益用
    static string TradePaidWhy(int priceType, int priceId, int itemType, int itemId)
    {
        if (priceType == 1 || priceType == 2 || priceType == 3) return "要用钻石 / 付费货币买";
        if (TradeGacha(priceType, priceId)) return "要用抽卡相关的道具（" + TradeItemName(priceType, priceId) + "）买";
        if (TradeGacha(itemType, itemId)) return "是抽卡相关的道具";
        return "";
    }

    static bool TradeGacha(int type, int id)
    {
        if (type == 1 || type == 2 || type == 3) return true;
        if (type != 8 && type != 14) return false;
        if (TradeContract(type, id)) return true;
        string name = AccountSnapshot.ItemName(type, id) ?? "";
        return name.Contains("招募") || name.Contains("抽") || name.Contains("召唤");
    }

    // 招募契约书（出售表 5000～5999 那几行）：按表认，不只看中文名
    static HashSet<long> tradeContracts;
    static bool TradeContract(int type, int id)
    {
        try
        {
            if (tradeContracts == null)
                tradeContracts = new HashSet<long>(TradeData.Rows<SellItemTable>("SellItemTable").Where(r => TradeData.Category(r) == "contract").Select(r => (long)r.ElementType << 32 | (uint)r.ElementId));
            return tradeContracts.Contains((long)type << 32 | (uint)id);
        }
        catch { return false; }
    }

    // 背包数量；天赋神药（类型 12 = Catalyst）是货币，按货币数
    static long TradeOwned(int type, int id) { return type == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Catalyst ? TradeCrystal() : TradeBag(type, id); }

    static string TradeItemName(int type, int id)
    {
        string name = AccountSnapshot.ItemName(type, id);
        return String.IsNullOrEmpty(name) ? "#" + type + ":" + id : name;
    }

    // ---------- 买一件（商店「购买」页，照 ShopLoopScrollItem.OnClick 打开购买窗，滑条设次数，点游戏的购买按钮） ----------
    // times = 买几次（每次得 ElementCount 个）；maxUnit = 每个物品最多花多少（超过就不买，防止价格和计划算的不一样）
    IEnumerator TradeBuyOne(int shopId, ProductTable row, int times, long maxUnit, TradeBox got)
    {
        var shop = CraftUi<ShopUI>(true);
        if (shop == null || shop.ὪὤὦὪὡὭὬὯὡὠὮ != shopId) throw new TradeFail("商店 " + shopId + " 没开着", 2);
        if (shop.ὫὮὯὯὫὪὢὣὨὩὭ != ὤὯὯὢὥὡὣὪὣὦὯ.Buy)
        {
            var root = TradeField(TradeField(shop, "_buyButton"), "root") as GameObject;
            if (root == null || !root.activeInHierarchy) throw new TradeFail("商店 " + shopId + " 没有「购买」页签，不买", 1);
            TradeGuard("切到「购买」页");
            try { shop.OnClickUI(root); } catch (Exception error) { throw new TradeFail("切到「购买」页出错：" + error.Message, 2); }
            yield return TradeWait("切到购买页", 5f, () => shop.ὫὮὯὯὫὪὢὣὨὩὭ == ὤὯὯὢὥὡὣὪὣὦὯ.Buy);
            yield return new WaitForSecondsRealtime(0.5f);
        }
        string name = TradeItemName(row.ElementType, row.ElementId);
        List<ὩὦὦὥὠὤὭὢὦὠὧ> list;
        try { list = shop.GetProducts(); } catch (Exception error) { throw new TradeFail("读购买列表出错：" + error.Message, 2); }
        var entry = list == null ? null : list.FirstOrDefault(p => p != null && p.ὮὯὣὨὬὮὣὨὮὭὩ == row.Id && p.ὮὣὥὡὬὪὫὣὥὪὣ == 0);
        if (entry == null) { got.Why = "购买列表里没有 " + name; yield break; }
        string paid = TradePaidWhy(entry.ὯὪὦὠὧὠὢὠὦὥὮ, entry.ὧὩὣὪὥὠὫὭὠὣὥ, entry.ὯὭὡὨὪὨὣὥὨὪὤ, entry.ὢὨὠὯὪὨὯὣὧὫὦ);
        if (paid != "") { got.Why = name + " " + paid + "，不买"; yield break; }
        if (entry.ὯὪὦὠὧὠὢὠὦὥὮ != (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold) { got.Why = name + " 不是用金币买的，不买"; yield break; }
        int unit = Math.Max(1, row.ElementCount);
        long unitPrice = (long)entry.ὨὯὮὡὭὫὭὢὧὫὥ / unit;
        if (maxUnit > 0 && (long)entry.ὨὯὮὡὭὫὭὢὧὫὥ > maxUnit * unit) { got.Why = name + " 现价每个 " + unitPrice + "，超过划算上限 " + maxUnit + "，不买"; yield break; }
        int left;
        if (entry.ὩὫὪὨὯὬὮὠὨὥὡ()) left = ὭὣὫὢὬὡὪὫὤὫὤ.ὦὢὬὩὧὭὥὥὢὥὣ;
        else
        {
            ProductDBInfo db = null;
            try { db = ὠὭὪὣὠὣὭὭὭὨὭ.ὫὯὬὥὢὣὡὮὮὭὩ(shopId, row.Id); } catch { }
            left = db == null ? entry.ὨὥὬὦὢὧὯὣὣὡὮ : entry.ὨὥὬὦὢὧὯὣὣὡὮ - db.BuyCount;
        }
        int n = Math.Min(times, left);
        if (n <= 0) { got.Why = name + " 今天买完了"; yield break; }
        long gold = TradeGold();
        if (entry.ὯὪὦὠὧὠὢὠὦὥὮ == (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold && entry.ὨὯὮὡὭὫὭὢὧὫὥ > 0)
        {
            long afford = (gold - tradeGoldFloor) / entry.ὨὯὮὡὭὫὭὢὧὫὥ;
            n = (int)Math.Min(n, Math.Max(0, afford));
            if (n <= 0) { got.Why = "金币不够买 " + name + (tradeGoldFloor > 0 ? "（保留 " + tradeGoldFloor + "）" : ""); yield break; }
        }
        yield return TradeNoPopup();
        ShopPopupUI popup = null;
        var chosen = entry;
        int max = left;
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        craftPaidPopup = false;
        string setup = "";
        try
        {
            ὫὨὨὣὠὥὢὠὪὮὣ.ὨὣὫὦὨὦὣὫὯὥὩ<ShopPopupUI>(ui =>
            {
                try
                {
                    ui.ὭὠὪὧὧὠὡὭὢὯὪ = true;
                    ui.SetActionButtonType(ὧὣὮὪὨὪὧὪὠὡὤ.BuyAndSell);
                    ui.SetShopPopup(chosen, max, shopId, ὤὯὯὢὥὡὣὪὣὦὯ.Buy, shop.ὤὡὨὣὠὡὩὦὣὥὧ);
                    ui.SetActiveSlideSelectCount(true);
                    ui.SetActiveCostumeSkillIcon(false);
                }
                catch (Exception error) { setup = error.Message; }
            });
        }
        catch (Exception error) { throw new TradeFail("打开购买窗出错：" + error.Message, 2); }
        yield return TradeWait("打开 " + name + " 的购买窗", 6f, () => setup != "" || (popup = CraftUi<ShopPopupUI>(true)) != null);
        yield return new WaitForSecondsRealtime(0.3f);
        if (setup != "") { CraftCloseUi(CraftUi<ShopPopupUI>(false)); throw new TradeFail("设置购买窗出错：" + setup, 2); }
        if (craftPaidPopup) { CraftCloseUi(popup); throw new TradeFail("购买窗提到了钻石 / 付费货币，没按", 2); }
        TradePopupCheck(popup, chosen, shopId, ὤὯὯὢὥὡὣὪὣὦὯ.Buy, name);
        var slider = TradeField(popup, "_sliderCount") as SliderSelectCount;
        if (slider == null) throw new TradeFail("购买窗的数量滑条没找到", 2);
        try { slider.SetCountByMinMax(n); } catch (Exception error) { throw new TradeFail("设数量出错：" + error.Message, 2); }
        yield return null;
        if (slider.ὫὭὢὯὮὥὢὧὭὧὡ != n) { CraftCloseUi(popup); throw new TradeFail(name + " 数量没设上（想买 " + n + "，窗口里是 " + slider.ὫὭὢὯὮὥὢὧὭὧὡ + "）", 2); }
        var buy = TradeField(popup, "_objSellButton") as GameObject;
        if (buy == null || !buy.activeInHierarchy) { CraftCloseUi(popup); got.Why = name + " 的购买按钮是灰的（声望不够或钱不够）"; yield break; }
        long bagBefore = TradeOwned(row.ElementType, row.ElementId);
        TradeSay("买 " + name + " ×" + n * unit + "（每个约 " + unitPrice + "）");
        TradePopupCheck(popup, chosen, shopId, ὤὯὯὢὥὡὣὪὣὦὯ.Buy, name);
        if (craftPaidPopup) { CraftCloseUi(popup); throw new TradeFail("购买窗提到了钻石 / 付费货币，没按", 2); }
        TradeGuard("点「购买」");
        try { popup.OnClickUI(buy); } catch (Exception error) { throw new TradeFail("点「购买」出错：" + error.Message, 2); }
        yield return TradeWait("等 " + name + " 买到", 20f, () => TradeOwned(row.ElementType, row.ElementId) >= bagBefore + (long)n * unit || TradeErrorSeen() || CraftNoticeText() != "");
        if (TradeErrorSeen()) throw new TradeFail("购买时游戏弹了错误窗：" + CraftNoticeText(), 2);
        yield return new WaitForSecondsRealtime(0.5f);
        CraftCloseUi(CraftUi<ShopPopupUI>(true));
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        int gotCount = (int)(TradeOwned(row.ElementType, row.ElementId) - bagBefore);
        if (gotCount <= 0) { got.Why = name + " 点了购买，背包没变（" + CraftNoticeText() + "）"; yield break; }
        got.Ok = true;
        got.Count = gotCount;
        got.Value = Math.Max(0, gold - TradeGold());
    }

    // ---------- 一键买收藏（游戏买的是商店界面里全部卡带店的收藏，每件买剩余库存；砍一次价对全部店生效，见计划 §3.2）----------
    // expect = 助手接管收藏时设好的那一份（店 → 商品）：窗里多出别的就不按；null = 玩家自己的收藏，只拦钻石 / 抽卡
    IEnumerator TradeBuyFavorites(Dictionary<int, HashSet<int>> expect, TradeBox got)
    {
        var shop = CraftUi<ShopUI>(true);
        if (shop == null) throw new TradeFail("商店没开着", 2);
        if (shop.ὫὮὯὯὫὪὢὣὨὩὭ != ὤὯὯὢὥὡὣὪὣὦὯ.Buy)
        {
            var buyButton = TradeField(shop, "_buyButton");
            var root = TradeField(buyButton, "root") as GameObject;
            if (root == null || !root.activeInHierarchy) throw new TradeFail("这家店没有「购买」页签", 1);
            TradeGuard("切到「购买」页");
            try { shop.OnClickUI(root); } catch (Exception error) { throw new TradeFail("切到「购买」页出错：" + error.Message, 2); }
            yield return TradeWait("切到购买页", 5f, () => shop.ὫὮὯὯὫὪὢὣὨὩὭ == ὤὯὯὢὥὡὣὪὣὦὯ.Buy);
            yield return new WaitForSecondsRealtime(0.5f);
        }
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        craftPaidPopup = false;
        var favButton = TradeField(shop, "_buttonFavorite") as ButtonOnOffComponent;
        if (favButton == null || !favButton.IsActiveRootObj()) throw new TradeFail("商店里没有「一键购买收藏」按钮", 1);
        TradeGuard("点「一键购买收藏」");
        try { shop.OnClickUI(favButton.gameObject); } catch (Exception error) { throw new TradeFail("点「一键购买收藏」出错：" + error.Message, 2); }   // = 玩家点这个按钮
        BuyFavoritePopupUI popup = null;
        yield return TradeWait("打开收藏购买窗", 6f, () => (popup = CraftUi<BuyFavoritePopupUI>(true)) != null || CraftNoticeText() != "");
        if (popup == null) { got.Why = "没有要买的收藏（" + CraftNoticeText() + "）"; TradeSay("没买：" + got.Why); yield break; }
        var dict = TradeField(popup, "ὥὠὬὧὤὧὨὥὯὡὬ") as Dictionary<int, List<ὩὦὦὥὠὤὭὢὦὠὧ>>;
        if (dict == null || dict.Count == 0) { CraftCloseUi(popup); got.Why = "收藏购买窗是空的"; yield break; }
        if (expect != null)
            foreach (var pair in dict)
                foreach (var p in pair.Value)
                {
                    HashSet<int> want;
                    if (!expect.TryGetValue(pair.Key, out want) || !want.Contains(p.ὮὯὣὨὬὮὣὨὮὭὩ))
                    {
                        CraftCloseUi(popup);
                        throw new TradeFail("收藏购买窗里有助手没挑的商品（商店 " + pair.Key + " 的 " + TradeItemName(p.ὯὭὡὨὪὨὣὥὨὪὤ, p.ὢὨὠὯὪὨὯὣὧὫὦ) + "），没按", 2);
                    }
                }
        var products = TradeData.Products();
        long cost = 0;
        int lines = 0;
        var names = new List<string>();
        foreach (var pair in dict)
            foreach (var p in pair.Value)
            {
                int priceType = p.ὯὪὦὠὧὠὢὠὦὥὮ;
                string paid = TradePaidWhy(priceType, p.ὧὩὣὪὥὠὫὭὠὣὥ, p.ὯὭὡὨὪὨὣὥὨὪὤ, p.ὢὨὠὯὪὨὯὣὧὫὦ);
                if (paid != "")
                {
                    CraftCloseUi(popup);
                    throw new TradeFail("收藏里的 " + TradeItemName(p.ὯὭὡὨὪὨὣὥὨὪὤ, p.ὢὨὠὯὪὨὯὣὧὫὦ) + " " + paid + "，助手不买，请在游戏里取消收藏或手动买", 1);
                }
                // 一键购买按剩余库存全买：不是金币的、不限购的（会买到上限）都不按
                string why = priceType != (int)ὬὢὩὮὠὫὨὨὦὦὥ.Gold ? "不是用金币买的" : p.ὯὭὡὨὪὨὣὥὨὪὤ == 12 || p.ὩὫὪὨὯὬὮὠὨὥὡ() ? "不限购，一键购买会买到上限" : "";
                if (why != "")
                {
                    CraftCloseUi(popup);
                    throw new TradeFail("收藏里的 " + TradeItemName(p.ὯὭὡὨὪὨὣὥὨὪὤ, p.ὢὨὠὯὪὨὯὣὧὫὦ) + " " + why + "，助手没按", 1);
                }
                ProductDBInfo db = null;
                try { db = ὠὭὪὣὠὣὭὭὭὨὭ.ὫὯὬὥὢὣὡὮὮὭὩ(pair.Key, p.ὮὯὣὨὬὮὣὨὮὭὩ); } catch { }
                int n = db == null || p.ὯὭὡὨὪὨὣὥὨὪὤ == 12 ? p.ὨὥὬὦὢὧὯὣὣὡὮ : p.ὨὥὬὦὢὧὯὣὣὡὮ - db.BuyCount;   // 类型 12 游戏按全量买（BuyFavoritePopupUI.cs:68）
                // 花费按「显示价」和「原价 × 最高上浮」里大的算：砍价后别家店也显示折扣价，服务器按哪个收没核实（冷审 H2）
                long unitCost = p.ὨὯὮὡὭὫὭὢὧὫὥ;
                ProductTable baseRow;
                if (products.TryGetValue(TradeData.ProductKey(pair.Key, p.ὮὯὣὨὬὮὣὨὮὭὩ), out baseRow)) unitCost = Math.Max(unitCost, (long)Math.Ceiling(baseRow.PriceCount * (100 + baseRow.PremiumRate) / 100.0));
                cost += (long)n * unitCost;
                lines++;
                if (names.Count < 8) names.Add(TradeItemName(p.ὯὭὡὨὪὨὣὥὨὪὤ, p.ὢὨὠὯὪὨὯὣὧὫὦ) + "×" + n);
            }
        bool affordable = (bool)TradeField(popup, "ὭὨὬὦὮὫὯὦὮὮὯ");
        long gold = TradeGold();
        if (!affordable || gold - cost < tradeGoldFloor)
        {
            CraftCloseUi(popup);
            got.Why = "金币 " + gold + "，收藏一共要 " + cost + (affordable ? "，买完低于保留下限 " + tradeGoldFloor : "，不够");
            TradeSay("没买：" + got.Why);
            yield break;
        }
        var buy = TradeField(popup, "_buttonBuy") as GameObject;
        TradeSay("一键买收藏：" + lines + " 种（" + string.Join("、", names.ToArray()) + (lines > names.Count ? "…" : "") + "），最多 " + cost + " 金币");
        long before = TradeGold();
        if (craftPaidPopup) { CraftCloseUi(popup); throw new TradeFail("收藏购买窗提到了钻石 / 付费货币，没按", 2); }
        TradeGuard("点收藏「购买」");
        try { popup.OnClickUI(buy); } catch (Exception error) { throw new TradeFail("点「购买」出错：" + error.Message, 2); }
        yield return TradeWait("等购买结果", 20f, () => TradeSettled(TradeGold() < before));
        if (TradeErrorSeen()) throw new TradeFail("购买时游戏弹了错误窗：" + CraftNoticeText(), 2);
        if (TradeGold() >= before && TradeAsked()) { CraftCloseUi(popup); got.Why = "收藏没买：游戏弹了确认窗，助手按了取消"; yield break; }
        got.Ok = true;
        got.Count = lines;
        got.Value = before - TradeGold();
        yield return new WaitForSecondsRealtime(0.8f);
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
    }

    // 读字段或属性（界面里有的是属性）
    static object TradeMember(object target, string name)
    {
        if (target == null) return null;
        var f = target.GetType().GetField(name, TradeInst);
        if (f != null) return f.GetValue(target);
        var pr = target.GetType().GetProperty(name, TradeInst);
        if (pr != null) return pr.GetValue(target, null);
        throw new TradeFail("游戏更新后界面成员 " + target.GetType().Name + "." + name + " 找不到了（要重新核对）", 2);
    }

    // 商店界面已开着时切到另一家店：左边卡带列表滚到那一格，点它（ShopPackLoopScrollItem.OnClickItem :63，切店带着当前折扣）
    IEnumerator TradeShopTab(int shopId)
    {
        var shop = CraftUi<ShopUI>(true);
        if (shop == null) throw new TradeFail("商店没开着", 2);
        if (shop.ὪὤὦὪὡὭὬὯὡὠὮ != shopId)
        {
            var list = TradeMember(shop, "ὮὦὠὧὩὡὭὧὠὧὧ") as List<ShopTable>;
            int index = list == null ? -1 : list.FindIndex(t => t != null && t.Id == shopId);
            if (index < 0) throw new TradeFail("商店 " + shopId + " 不在商店界面的卡带列表里", 1);
            var packScroll = TradeField(shop, "_loopScrollPack") as UnityEngine.UI.LoopScrollRect;
            if (packScroll == null) throw new TradeFail("商店界面的卡带列表没找到", 2);
            try { packScroll.FocusToIndex(index); } catch (Exception error) { throw new TradeFail("滚动卡带列表出错：" + error.Message, 2); }
            ShopPackLoopScrollItem cell = null;
            yield return TradeWait("找商店 " + shopId + " 的卡带格", 6f, () => (cell = UnityEngine.Object.FindObjectsOfType<ShopPackLoopScrollItem>().FirstOrDefault(c => c.gameObject.activeInHierarchy && Convert.ToInt32(TradeField(c, "ὤὨὯὫὮὠὯὩὭὬὨ")) == shopId)) != null);
            if (!(bool)TradeField(cell, "ὪὮὣὢὭὠὪὥὧὬὡ")) throw new TradeFail("商店 " + shopId + " 的卡带还没解锁", 1);
            lock (craftNotices) craftNotices.Clear();
            TradeGuard("切到商店 " + shopId);
            try { cell.OnClickItem(cell.gameObject); } catch (Exception error) { throw new TradeFail("切店出错：" + error.Message, 2); }
            yield return TradeWait("切到商店 " + shopId, 15f, () => { var s = CraftUi<ShopUI>(true); return s != null && s.ὪὤὦὪὡὭὬὯὡὠὮ == shopId; });
            yield return new WaitForSecondsRealtime(0.8f);
            shop = CraftUi<ShopUI>(true);
        }
        if (shop.ὫὮὯὯὫὪὢὣὨὩὭ != ὤὯὯὢὥὡὣὪὣὦὯ.Buy)
        {
            var root = TradeField(TradeField(shop, "_buyButton"), "root") as GameObject;
            if (root == null || !root.activeInHierarchy) throw new TradeFail("商店 " + shopId + " 没有「购买」页签", 1);
            TradeGuard("切到「购买」页");
            try { shop.OnClickUI(root); } catch (Exception error) { throw new TradeFail("切到「购买」页出错：" + error.Message, 2); }
            yield return TradeWait("切到购买页", 5f, () => shop.ὫὮὯὯὫὪὢὣὨὩὭ == ὤὯὯὢὥὡὣὪὣὦὯ.Buy);
            yield return new WaitForSecondsRealtime(0.5f);
        }
    }

    static bool TradeIsFavorite(int shopId, int productId)
    {
        try { return ὠὭὪὣὠὣὭὭὭὨὭ.ὮὢὥὫὥὣὯὡὢὧὬ(shopId, productId); } catch { return false; }
    }

    // 收藏 / 取消收藏一件商品：切到那家店的购买页，商品列表滚到它，点商品格上的星标（ShopLoopScrollItem.OnClickItem :252，游戏自己同步给服务器）
    IEnumerator TradeSetFavorite(int shopId, int productId, bool on)
    {
        if (TradeIsFavorite(shopId, productId) == on) yield break;
        yield return TradeShopTab(shopId);
        var shop = CraftUi<ShopUI>(true);
        var products = shop.GetProducts();
        int index = products == null ? -1 : products.FindIndex(p => p != null && p.ὮὯὣὨὬὮὣὨὮὭὩ == productId && Convert.ToInt64(p.ὮὣὥὡὬὪὫὣὥὪὣ) == 0);
        if (index < 0)
        {
            // 列表里没有（例如砍过价时游戏把「不可砍价」的剔掉了，ShopUI.cs:1103）：取消收藏跳过，要收藏的报错
            if (!on) { TradeSay("店 " + shopId + " 商品 " + productId + " 现在不在购买列表里，这件收藏不动"); yield break; }
            throw new TradeFail("商店 " + shopId + " 的购买列表里没有商品 " + productId, 1);
        }
        var scroll = TradeField(shop, "_loopScrollProduct") as UnityEngine.UI.LoopScrollRect;
        if (scroll == null) throw new TradeFail("商品列表没找到", 2);
        try { scroll.FocusToIndex(index); } catch (Exception error) { throw new TradeFail("滚动商品列表出错：" + error.Message, 2); }
        ShopLoopScrollItem cell = null;
        yield return TradeWait("找商品格", 6f, () => (cell = UnityEngine.Object.FindObjectsOfType<ShopLoopScrollItem>().FirstOrDefault(c => c.gameObject.activeInHierarchy && c.ὩὦὦὥὠὤὭὢὦὠὧ != null && c.ὩὦὦὥὠὤὭὢὦὠὧ.ὮὯὣὨὬὮὣὨὮὭὩ == productId)) != null);
        var star = TradeField(cell, "_buttonFavorite") as ButtonOnOffComponent;
        if (star == null || !star.IsActiveRootObj()) throw new TradeFail("商品格上没有收藏星标", 1);
        string name = TradeItemName(cell.ὩὦὦὥὠὤὭὢὦὠὧ.ὯὭὡὨὪὨὣὥὨὪὤ, cell.ὩὦὦὥὠὤὭὢὦὠὧ.ὢὨὠὯὪὨὯὣὧὫὦ);
        TradeGuard("点收藏星标");
        try { cell.OnClickItem(star.gameObject); } catch (Exception error) { throw new TradeFail("点收藏星标出错：" + error.Message, 2); }   // = 玩家点星标
        yield return TradeWait((on ? "收藏 " : "取消收藏 ") + name, 10f, () => TradeIsFavorite(shopId, productId) == on);
        yield return new WaitForSecondsRealtime(0.3f);
    }

    // ---------- 自己的天赋菜单（料理 / 吸收） ----------
    IEnumerator TradeOpenSelfMenu()
    {
        var menu = CraftUi<QuickMenuUI>(true);
        if (menu != null && menu.ὦὬὮὭὬὧὥὤὥὫὮ == null) yield break;
        // 12-22 实机：吸收 / 压制的获得物品弹窗会晚几秒才出来，盖住刚打开的菜单；刚过门时天赋按钮还没亮。所以等一等、关掉弹窗再试，最多 3 次
        string why = "";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            yield return TradeCloseAll();
            if (!TradeFieldIdle()) yield return TradeUntil(5f, () => TradeFieldIdle());
            if (!TradeFieldIdle()) { why = "游戏开着别的界面（" + TradeTopName() + "），打不开天赋菜单"; continue; }
            GameFieldDefaultUI field = null;
            Component skillButton = null;
            yield return TradeUntil(5f, () =>
            {
                field = ὫὨὨὣὠὥὢὠὪὮὣ.ὩὧὤὦὣὮὬὥὮὯὦ;
                skillButton = field == null ? null : TradeField(field, "_buttonFieldSkill") as Component;
                return skillButton != null && skillButton.gameObject.activeInHierarchy;
            });
            if (skillButton == null || !skillButton.gameObject.activeInHierarchy) { why = "场景里没有天赋按钮（这里不能用天赋）"; continue; }
            if (!TradeFieldIdle()) { why = "游戏开着别的界面（" + TradeTopName() + "），打不开天赋菜单"; continue; }
            lock (craftNotices) craftNotices.Clear();
            craftWatch = true;
            TradeGuard("点天赋按钮");
            try { field.OnClickUI(skillButton.gameObject); }   // = 玩家点场景里的天赋按钮（GameFieldDefaultUI.cs:6023）
            catch (Exception error) { throw new TradeFail("打开天赋菜单出错：" + error.Message, 2); }
            var box = new TradeBox();
            yield return TradeRunStack(TradeWait("打开天赋菜单", 10f, () =>
            {
                var m = CraftUi<QuickMenuUI>(true);
                if (m != null && !m.ὧὡὬὫὧὭὥὡὧὬὪ) return true;
                return m == null && (CraftNoticeText() != "" || CraftUi<ItemGetPopupUI>(true) != null);
            }, 1), box);
            if (box.Why != "" && box.Value != 1) throw new TradeFail(box.Why, (int)box.Value);
            var opened = CraftUi<QuickMenuUI>(true);
            if (opened != null && !opened.ὧὡὬὫὧὭὥὡὧὬὪ) { yield return new WaitForSecondsRealtime(0.8f); yield break; }
            why = box.Why != "" ? box.Why + "（最上层：" + TradeTopName() + "）" : "天赋菜单没打开（游戏提示：" + CraftNoticeText() + "）";
        }
        throw new TradeFail(why, 1);
    }

    // 吸收：在当前地图用一次吸收天赋（游戏自己挑这张图上还亮着的宝箱）。用之前读今天的使用次数，用完核对次数涨了
    IEnumerator TradeAbsorbHere(TradeBox got)
    {
        if (TradeTalentLeft(TalentAbsorb) != 0) yield return MapReveal(false);   // 隐藏宝箱要探查后才显形，不显形的吸收不收
        yield return TradeOpenSelfMenu();
        TalentSkillTable skill;
        yield return TradeShowTalent(TalentAbsorb);
        var item = TradeTalentItem(TalentAbsorb, out skill);
        if (item == null) { got.Stop = true; got.Why = "天赋菜单里没有吸收（队里没有吸收角色）"; yield break; }
        int used = ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(skill.GroupId);
        int limit = skill.ValueList.Count > 0 ? (int)skill.ValueList[0] : 0;
        if (limit > 0 && used >= limit) { got.Stop = true; got.Why = "今天吸收次数用完了（" + used + " / " + limit + "）"; yield break; }
        long crystal = TradeCrystal();
        if (crystal - skill.CatalystValue < tradeCrystalFloor) { got.Stop = true; got.Why = "天赋神药 " + crystal + "，吸收要 " + skill.CatalystValue + "，低于保留下限 " + tradeCrystalFloor; yield break; }
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeClickTalent(item, "吸收");
        yield return TradeWait("等吸收", 30f, () => ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(skill.GroupId) > used || CraftNoticeText() != "", 1);
        int now = ὮὪὯὧὬὠὠὣὠὧὠ.ὧὩὬὥὠὭὫὤὫὣὢ(skill.GroupId);
        if (now <= used) { got.Why = "没吸收（游戏提示：" + CraftNoticeText() + "）"; yield break; }
        got.Ok = true;
        got.Count = now - used;
        got.Why = TradeTalentUsed(TalentAbsorb, now, limit);
        got.Value = limit > 0 && now >= limit && TradeTalentLeft(TalentAbsorb) == 0 ? 1 : 0;   // 1 = 会吸收的角色今天的次数都用满了
        yield return TradeUntil(4f, () => CraftUi<ItemGetPopupUI>(true) != null);
        yield return new WaitForSecondsRealtime(0.8f);
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        yield return TradeUntil(3f, () => CraftUi<ItemGetPopupUI>(true) == null);
    }

    // 偷窃：对着 NPC 的快捷菜单 → 偷窃天赋 → StealInfoPopupUI「确定」。本周偷过的（NPC 天赋到期时间还没到）不偷
    IEnumerator TradeStealOne(int pack, int npc, TradeBox got)
    {
        yield return TradeOpenNpc(pack, npc);
        TalentSkillTable skill;
        Func<TalentSkillTable, bool> fit = row => !TradeStolen(npc, row.GroupId);
        yield return TradeShowTalent(TalentSteal, fit);
        var item = TradeTalentItem(TalentSteal, out skill, fit);
        string name = TradeNpcName(npc, pack);
        if (item == null) { got.Why = name + " 的菜单里没有偷窃（队里没有偷窃角色或这个 NPC 不能偷）"; yield break; }
        long end = ὮὪὯὧὬὠὠὣὠὧὠ.ὥὨὢὦὯὠὢὥὠὥὦ(npc, skill.GroupId);
        if (end > 0 && ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.UnixTimeStampToDateTime(end) > TradeServerNow()) { got.Why = name + " 本周偷过了"; yield break; }
        long crystal = TradeCrystal();
        if (crystal - skill.CatalystValue < tradeCrystalFloor) { got.Stop = true; got.Why = "天赋神药 " + crystal + "，偷窃要 " + skill.CatalystValue + "，低于保留下限 " + tradeCrystalFloor; yield break; }
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        craftPaidPopup = false;
        TradeClickTalent(item, "偷窃");
        StealInfoPopupUI popup = null;
        yield return TradeWait("打开偷窃窗", 6f, () => (popup = CraftUi<StealInfoPopupUI>(true)) != null || CraftNoticeText() != "");
        if (popup == null) { got.Why = name + "：没弹出偷窃窗（" + CraftNoticeText() + "）"; yield break; }
        if (craftPaidPopup) { CraftCloseUi(popup); throw new TradeFail("偷窃窗提到了钻石 / 付费货币，没按", 2); }
        bool enough = (bool)TradeField(popup, "ὣὮὭὠὬὥὣὭὨὬὧ");
        if (!enough) { CraftCloseUi(popup); got.Stop = true; got.Why = "天赋神药不够"; yield break; }
        var ok = TradeField(popup, "_objButtonOk") as GameObject;
        long gold = TradeGold(), before = TradeCrystal();
        TradeSay("偷窃 " + name + "：花 " + skill.CatalystValue + " 个天赋神药");
        TradeGuard("点偷窃「确定」");
        try { popup.OnClickUI(ok); } catch (Exception error) { throw new TradeFail("点偷窃「确定」出错：" + error.Message, 2); }
        yield return TradeWait("等偷窃结果", 25f, () => ὮὪὯὧὬὠὠὣὠὧὠ.ὥὨὢὦὯὠὢὥὠὥὦ(npc, skill.GroupId) != end || TradeCrystal() < before);
        yield return TradeUntil(6f, () => CraftUi<ItemGetPopupUI>(true) != null);
        yield return new WaitForSecondsRealtime(0.8f);
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        yield return TradeUntil(3f, () => CraftUi<ItemGetPopupUI>(true) == null);
        got.Ok = true;
        got.Value = TradeGold() - gold;
        tradeTotals["crystal"] = TradeTotal("crystal") + (before - TradeCrystal());
    }

    // 打开料理选择界面（天赋菜单 → 料理天赋）；已经开着就不动
    IEnumerator TradeOpenCooking(TradeBox got)
    {
        if (CraftUi<CookingSelectUI>(false) != null) { got.Ok = true; yield break; }
        yield return TradeOpenSelfMenu();
        TalentSkillTable skill;
        yield return TradeShowTalent(TalentCooking);
        var item = TradeTalentItem(TalentCooking, out skill);
        if (item == null) { got.Why = "天赋菜单里没有料理（队里没有料理角色）"; yield break; }
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeClickTalent(item, "料理天赋");
        CookingSelectUI select = null;
        yield return TradeWait("打开料理界面", 8f, () => (select = CraftUi<CookingSelectUI>(true)) != null || CraftNoticeText() != "");
        if (select == null) { got.Why = "料理界面没打开（" + CraftNoticeText() + "）"; yield break; }
        yield return new WaitForSecondsRealtime(0.6f);
        got.Ok = true;
    }

    // 游戏列出的配方（CookingSelectUI.SetRecipeList :223 只放学会的）里天赋等级也够的
    static HashSet<int> TradeCookReady(CookingSelectUI select)
    {
        var ids = new HashSet<int>();
        if (select == null) return ids;
        foreach (var d in select.CookingRecipeDatas)
            try { if (d != null && d.ὣὬὯὣὢὢὢὪὤὤὭ) ids.Add(d.ὢὭὥὡὩὢὣὨὭὡὧ); } catch { }
        return ids;
    }

    // 料理：天赋菜单 → 料理天赋 → CookingSelectUI.OnCookingUI(配方) → CookingUI 数量 + 「料理」按钮（游戏自己校验材料、拆单）
    IEnumerator TradeCookOne(int recipeId, int count, TradeBox got)
    {
        var open = new TradeBox();
        yield return TradeOpenCooking(open);
        if (!open.Ok) { got.Why = open.Why; yield break; }
        var select = CraftUi<CookingSelectUI>(false);
        var cook = CraftUi<CookingUI>(true);
        object data = null;
        if (cook == null || CookRecipeOf(cook) != recipeId)
        {
            if (cook != null) { CraftCloseUi(cook); yield return new WaitForSecondsRealtime(0.5f); select = CraftUi<CookingSelectUI>(false); }
            if (select == null) throw new TradeFail("料理选择界面不见了", 2);
            foreach (var d in select.CookingRecipeDatas) if (CookDataRecipe(d) == recipeId) { data = d; break; }
            if (data == null) { got.Why = "料理界面里没有这个配方（没学会或天赋等级不够）"; yield break; }
            TradeGuard("打开配方");
            try { select.OnCookingUI((ὤὬὡὭὯὬὪὤὣὯὥ)data); } catch (Exception error) { throw new TradeFail("打开配方出错：" + error.Message, 2); }
            yield return TradeWait("打开配方", 8f, () => (cook = CraftUi<CookingUI>(true)) != null && CookRecipeOf(cook) == recipeId);
            yield return new WaitForSecondsRealtime(0.5f);
        }
        var material = TradeField(cook, "_craftMaterial");
        var button = TradeField(cook, "_craftButton") as CraftButton;
        int talentMax = (int)TradeField(cook, "ὯὭὯὫὣὬὣὡὡὮὥ");
        if (talentMax > 0) count = Math.Min(count, talentMax);
        TradeCall(material, "ὢὡὣὤὠὤὪὢὯὭὤ", count);
        int set = (int)TradeField(material, "craftCount");
        TradeCall(cook, "ὢὭὩὣὡὥὥὫὭὬὠ", set, false);
        yield return null;
        set = (int)TradeField(material, "craftCount");
        if (set != count) throw new TradeFail("料理数量没设上（想做 " + count + "，界面是 " + set + "）", 2);
        if (button == null || !button.objEnableButton.activeSelf || button.objDisableButton.activeSelf) { got.Why = "「料理」按钮是灰的（材料或天赋等级不够）"; yield break; }
        long crystal = TradeCrystal();
        if (button.UseResourceCount < 0 || crystal - button.UseResourceCount < tradeCrystalFloor) { got.Why = "料理要 " + button.UseResourceCount + " 个天赋神药，现有 " + crystal + "，低于保留下限 " + tradeCrystalFloor; yield break; }
        int result = CookResult(recipeId);
        int before = TradeBag(5, result);
        lock (craftNotices) craftNotices.Clear();
        craftWatch = true;
        TradeSay("料理 " + TradeItemName(5, result) + " ×" + count + (button.UseResourceCount > 0 ? "（天赋神药 " + button.UseResourceCount + "）" : ""));
        TradeGuard("点「料理」");
        try { cook.OnClickUI(button.objButtonRoot); } catch (Exception error) { throw new TradeFail("点「料理」出错：" + error.Message, 2); }
        // 游戏把一次料理按 TalentSkillMakingDevideValue 拆成几次请求依次发（ὮὤὥὭὫὮὨὢὥὨὡ.cs:1104），份数多要等久一点；超时只跳过这道菜（冷审中 4）
        yield return TradeWait("等料理做完", 90f + count * 0.03f, () => TradeBag(5, result) > before && !(bool)TradeField(cook, "ὮὡὭὧὠὪὡὠὬὭὨ") || TradeErrorSeen() || (TradeAsked() && TradeBag(5, result) <= before && TradeSettled(false)), 1);
        if (TradeBag(5, result) <= before && TradeAsked()) throw new TradeFail("没做成：游戏弹了确认窗，助手按了取消", 1);
        if (TradeErrorSeen()) throw new TradeFail("料理时游戏弹了错误窗：" + CraftNoticeText(), 2);
        yield return new WaitForSecondsRealtime(1f);
        CraftCloseUi(CraftUi<ItemGetPopupUI>(true));
        got.Ok = true;
        got.Count = TradeBag(5, result) - before;
        tradeTotals["crystal"] = TradeTotal("crystal") + Math.Max(0, crystal - TradeCrystal());
    }

    static int CookRecipeOf(CookingUI ui)
    {
        try { var data = TradeField(ui, "ὭὧὤὩὢὥὬὫὩὧὤ"); return data == null ? 0 : CookDataRecipe(data); } catch { return 0; }
    }

    static int CookDataRecipe(object data)
    {
        try { return ((ὤὬὡὭὯὬὪὤὣὯὥ)data).ὢὭὥὡὩὢὣὨὭὡὧ; } catch { return 0; }
    }

    static int CookResult(int recipeId)
    {
        try
        {
            foreach (var row in TradeData.Rows<CookingTable>("CookingTable")) if (row.Id == recipeId) return row.ResultItemId;
        }
        catch { }
        return 0;
    }
}
