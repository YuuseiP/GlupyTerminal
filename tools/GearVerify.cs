using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Proto.Net;
using Proto.Design.common;
using UnityEngine;

// 严格核对（助手 0.2.3）：一键穿戴 / 末日之书穿戴 / 一键升级做完后，用游戏自己的整份重载请求向服务器重新读一遍，
// 读回来的数据和计划（以及刚发出、服务器回了 ok 的内容）逐件对上了，面板才说「已核对」；读不回来或对不上就明说，不显示「完成」。
// 起因：2026-12-01 末日穿戴每批回 ok 后，助手把自己发的内容写回缓存，面板据此显示「已按计划穿好」，从没向服务器确认过。
//   末日之书：TotalWarDeckInfoRequest（DoomMgr.ὦὫὩὥὦὫὥὢὨὯὭ，游戏进入末日之书区域时调用），回应整份覆盖编队和末日装备缓存。
//             服务器那边没有编队时游戏会自己建默认编队并「保存」，所以客户端编队列表为空时不发。
//   装备：EquipInfoRequest（GearMgr.ὠὬὤὬὢὮὭὧὦὠὫ，游戏登录时调用），回应清空并按服务器数据重建整个装备表。
// 回读期间不发任何别的请求；战斗中不回读。
// 回读没回应的排查（12-03 19:28 新客户端两次「服务器 15 秒没有回应」）：
//   游戏的回应处理 GearMgr.ὪὫὮὩὤὫὩὬὩὮὯ 只在错误码为 0 时才调用回调；NetworkManager 收到错误码 9999 时连回应处理都不调、也不弹提示，
//   错误码 > 0 时弹错误框但同样不调回调。两次超时后网络队列都立刻空出来（后面的强化 / 分解请求马上有回应），
//   说明回读请求已经「有了结果」，只是没走到我们的回调——最可能是服务器回了错误码。原来只等回调，分不出是哪种情况，只能干等 15 秒。
//   现在：① 旁观 NetworkManager 的回应检查，看到这次回读的回应就记下错误码，有错误码立刻报「服务器拒绝回读（错误 N）」；
//         ② 旁观整份装备重载的回应处理，处理成功就算回读到了（回调被游戏自己的同名请求顶掉也不误报）；
//         ③ 发之前等网络空闲（不在批处理里、队列里没有在途请求），最多等 10 秒；
//         ④ 超时放宽到 30 秒（游戏对 HTTP 超时的请求会在 20 秒内退避重试），超时时写明网络层有没有见到回应。
public sealed partial class GearAssistant
{
    const string DoomDecks = "ὨὩὧὢὬὡὩὢὨὮὬ";
    const string DoomReload = "ὦὫὩὥὦὫὥὢὨὯὭ";
    const string GearReload = "ὠὬὤὬὢὮὭὧὦὠὫ";
    const string GearReloaded = "ὪὫὮὩὤὫὩὬὩὮὯ";       // EquipInfoRequest 的回应处理
    const string NetCheck = "ὩὬὣὯὬὣὬὦὩὧὭ";           // NetworkManager 判断回应错误码、决定调不调回应处理的那一步
    const float VerifyTimeout = 30f;

    // 正在回读：0 = 没有，1 = 末日之书，2 = 装备
    int verifyKind;
    float verifyStart, nextVerifyTry;
    static volatile bool verifyArrived;
    static volatile int verifyWatch;     // 网络层正在等哪种回读的回应：0 = 不等，1 = TotalWarDeckInfoRequest，2 = EquipInfoRequest
    static volatile int verifyError;     // 那个回应的错误码
    static volatile bool verifySeen;     // 网络层见到了那个回应
    float verifyIdleSince;               // 开始等网络空闲的时间（0 = 没在等）
    string verifyNetNote = "";           // 发出时的网络状态（写进日志，排查用）
    string verifyDiag = "";              // 诊断补丁装不上的原因

    // 等着回读的事，空闲时（不在战斗、没有别的请求在跑）依次发
    bool doomCheckPending;
    int equipCheckTeam = -1;
    string equipCheckLabel = "";
    int opsCheckMode;              // 1 = 强化 + 精炼，2 = 分解
    List<OpsWork> opsCheckWork;
    HashSet<long> opsCheckKeep;    // 分解开始时还在背包里的保护件：核对时有不见了的就报警
    string opsCheckNote = "";
    bool opsAnySent;               // 这次一键升级发过请求没有：一个都没发就不用回读

    // 末日之书：缓存是不是服务器的数据。游戏自己载入的算；助手按回 ok 的内容自己写进去后就不算，直到回读成功
    bool doomTrusted = true;
    Dictionary<long, long[]> doomExpect;   // 本次服务器回了 ok 的每人最后一次保存内容（类型 0～4 → 装备）
    DateTime doomCheckedAt;
    int doomOffRoster;                     // 计划里角色不在末日之书名单的件数（游戏只给名单里的角色存装备）

    // 面板颜色：0 = 好，1 = 提醒，2 = 坏
    int doomLevel, equipLevel, opsLevel;
    int equipUncheckedTeam = -1;           // 穿完没能回读核对的队伍：按钮上标「未经服务器核对」

    static Color Level(int level, Color good, Color warn, Color bad) { return level >= 2 ? bad : level == 1 ? warn : good; }
    static string Clock(DateTime time) { return time.ToString("HH:mm:ss"); }

    bool VerifyBusy() { return verifyKind != 0 || doomCheckPending || equipCheckTeam >= 0 || opsCheckMode != 0; }

    void PumpVerify()
    {
        if (verifyKind != 0)
        {
            if (verifyArrived)
            {
                verifyArrived = false;
                verifyWatch = 0;
                int kind = verifyKind;
                verifyKind = 0;
                try { if (kind == 1) DoomChecked(); else GearChecked(); }
                catch (Exception error) { VerifyFailed(kind, "核对时出错：" + error.Message); log.LogError(error); }
            }
            else if (verifySeen && verifyError != 0)
            {
                // 服务器回了错误码：游戏不会调回调，不用再等
                int kind = verifyKind, code = verifyError;
                verifyKind = 0;
                verifyWatch = 0;
                VerifyFailed(kind, code == 9999 ? "服务器没有处理这次回读（错误码 9999，游戏不弹提示）" : "服务器拒绝回读（错误码 " + code + "）");
            }
            else if (Time.realtimeSinceStartup - verifyStart > VerifyTimeout)
            {
                int kind = verifyKind;
                verifyKind = 0;
                verifyWatch = 0;
                VerifyFailed(kind, verifySeen
                    ? "服务器回应了，但游戏 " + (int)VerifyTimeout + " 秒内没处理完"
                    : "服务器 " + (int)VerifyTimeout + " 秒没有回应" + (verifyDiag == "" ? "" : "；" + verifyDiag));
            }
            return;
        }
        if (inBattle || sendQueue != null || doomQueue != null || opsMode != 0) { verifyIdleSince = 0f; return; }
        if (Time.realtimeSinceStartup < nextVerifyTry) return;
        nextVerifyTry = Time.realtimeSinceStartup + 1f;
        if (!doomCheckPending && equipCheckTeam < 0 && opsCheckMode == 0) { verifyIdleSince = 0f; return; }
        // 游戏正在批处理或队列里有在途请求：回读会被塞进批处理或排在后面，先等它空下来（最多 10 秒，之后照发）
        string busy = NetBusy();
        if (busy != "")
        {
            if (verifyIdleSince == 0f) verifyIdleSince = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - verifyIdleSince < 10f) return;
            log.LogWarning("核对：网络 10 秒没空下来（" + busy + "），照发回读");
        }
        verifyIdleSince = 0f;
        verifyNetNote = busy;
        if (doomCheckPending) { doomCheckPending = false; StartVerify(1); return; }
        if (equipCheckTeam >= 0 || opsCheckMode != 0) StartVerify(2);
    }

    // 网络忙的原因；空串 = 空闲（读不到也当空闲，不挡回读）
    static string NetBusy()
    {
        try
        {
            if (!gamfs.Singleton<BDNetwork.NetworkManager>.ὢὭὡὫὤὯὦὨὢὫὤ) return "";
            var net = gamfs.Singleton<BDNetwork.NetworkManager>.ὥὤὫὥὫὦὩὮὬὬὬ;
            if (net == null) return "";
            var state = net.ὯὥὧὭὭὫὨὤὭὢὢ;
            if (state != BDNetwork.NetworkManager.ὯὥὭὩὥὯὩὤὦὢὠ.NotWorking) return "游戏批处理中（" + state + "）";
            return net.ὦὡὥὡὦὤὫὣὫὣὢ ? "队列里还有在途请求" : "";
        }
        catch { return ""; }
    }

    // ---------- 回读诊断补丁（只旁观，不改游戏行为） ----------
    void InitVerify()
    {
        try
        {
            var harmony = new Harmony("local.browndust.gearassist");
            var check = typeof(BDNetwork.NetworkManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(m => m.Name == NetCheck && m.GetParameters().Length == 4 && m.GetParameters()[2].ParameterType == typeof(BDNetwork.ResponseData));
            harmony.Patch(check, null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnNetChecked", Any)));
            var handler = AccountSnapshot.Client.GetType(GearMgr, true).GetMethod(GearReloaded, Any, null, new[] { typeof(byte[]), typeof(int), typeof(int) }, null);
            if (handler == null) throw new MissingMethodException(GearMgr, GearReloaded);
            harmony.Patch(handler, null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnGearReloaded", Any)));
        }
        catch (Exception error)
        {
            verifyDiag = "回读诊断不可用：" + error.Message;
            log.LogWarning(verifyDiag + "（回读照常，只是分不出没回应的原因）");
        }
    }

    // 每个回应都经过这里：只在等回读时看一眼是不是那个请求，记下错误码
    static void OnNetChecked(ὪὨὪὣὢὤὫὪὤὡὫ __1, BDNetwork.ResponseData __2)
    {
        try
        {
            int watch = verifyWatch;
            if (watch == 0 || __1 == null || __2 == null) return;
            var message = __1.ὡὨὬὧὩὬὡὩὩὤὮ;
            if (message == null || message.GetType().Name != (watch == 1 ? "TotalWarDeckInfoRequest" : "EquipInfoRequest")) return;
            verifyError = __2.errorType;
            verifySeen = true;
        }
        catch { }
    }

    // 整份装备重载处理成功：游戏已按服务器数据重建装备表，就算回调没被调用（被游戏自己的同名请求顶掉）也算回读到了
    static void OnGearReloaded(bool __result)
    {
        try { if (__result && verifyWatch == 2) verifyArrived = true; }
        catch { }
    }

    void StartVerify(int kind)
    {
        try
        {
            verifyArrived = false;
            verifySeen = false;
            verifyError = 0;
            verifyWatch = kind;
            Action callback = () => { verifyArrived = true; };
            if (kind == 1)
            {
                var type = AccountSnapshot.Client.GetType(DoomMgr, true);
                var decks = type.GetField(DoomDecks, Any).GetValue(null) as IList;
                if (decks == null || decks.Count == 0) throw new Exception("客户端没有末日之书编队数据（进一次末日之书界面再点核对）");
                type.GetMethods(Any).Single(m => m.Name == DoomReload && m.GetParameters().Length == 2).Invoke(null, new object[] { callback, false });
                log.LogInfo("核对：向服务器回读末日之书装备");
            }
            else
            {
                AccountSnapshot.Client.GetType(GearMgr, true).GetMethods(Any).Single(m => m.Name == GearReload && m.GetParameters().Length == 1).Invoke(null, new object[] { callback });
                log.LogInfo("核对：向服务器回读全部装备" + (verifyNetNote == "" ? "" : "（发出时" + verifyNetNote + "）"));
            }
            verifyKind = kind;
            verifyStart = Time.realtimeSinceStartup;
            if (kind == 1) { doomStatus = "正在向服务器回读末日之书装备核对…"; doomLevel = 1; }
            else
            {
                if (equipCheckTeam >= 0) { equipStatus = "正在向服务器回读装备核对…"; equipLevel = 1; }
                if (opsCheckMode != 0) { opsStatus = opsCheckNote + "；正在向服务器回读装备核对…"; opsLevel = 1; }
            }
        }
        catch (Exception error)
        {
            verifyKind = 0;
            verifyWatch = 0;
            VerifyFailed(kind, (error.InnerException ?? error).Message);
        }
    }

    // 读不回来：已经发出的不说成功，也不说失败，只说「未确认」
    void VerifyFailed(int kind, string why)
    {
        log.LogWarning("核对：回读失败（" + why + "）");
        if (kind == 1)
        {
            doomLevel = 1;
            doomStatus = "没能向服务器回读核对（" + why + "）：上面的结果未确认；可点「向服务器核对」重试，或重进末日之书看";
            return;
        }
        if (equipCheckTeam >= 0)
        {
            equipUncheckedTeam = equipCheckTeam;
            equipLevel = 1;
            equipStatus = "「" + equipCheckLabel + "」请求已发完，但没能向服务器回读核对（" + why + "）：结果未确认";
            equipCheckTeam = -1;
        }
        if (opsCheckMode != 0)
        {
            opsLevel = 1;
            opsStatus = opsCheckNote + "；没能向服务器回读核对（" + why + "），以上数字未确认";
            OpsLog(opsStatus);   // 失败也记进 gear-ops.log，方便以后对照
            opsCheckMode = 0;
            opsCheckWork = null;
            opsCheckKeep = null;
        }
    }

    // ---------- 末日之书 ----------
    static long[] DoomSlots(ContentsCharItemInfo info)
    {
        var slots = new long[5];
        foreach (var equip in info.EquipInfo)
            if (equip.EquipType >= 0 && equip.EquipType < 5 && equip.EquipInvenIndex > 0) slots[equip.EquipType] = equip.EquipInvenIndex;
        return slots;
    }

    // 回 ok 的那一批记下来：核对时逐人逐格比
    void DoomExpect(List<ContentsCharItemInfo> batch)
    {
        if (doomExpect == null) doomExpect = new Dictionary<long, long[]>();
        foreach (var info in batch) doomExpect[info.CharInvenIndex] = DoomSlots(info);
    }

    void DoomChecked()
    {
        var cache = DoomCache();
        if (cache == null || cache.Count == 0) { VerifyFailed(1, "回读后客户端没有末日之书数据"); return; }
        doomTrusted = true;
        doomCheckedAt = DateTime.Now;
        int sent = doomExpect == null ? 0 : doomExpect.Count, wrong = 0;
        var samples = new List<string>();
        if (doomExpect != null)
            foreach (var pair in doomExpect)
            {
                ContentsCharItemInfo got;
                string diff = "";
                if (!cache.TryGetValue(pair.Key, out got)) diff = "服务器上没有这个角色的末日装备";
                else
                {
                    var real = DoomSlots(got);
                    for (int i = 0; i < 5; i++)
                        if (real[i] != pair.Value[i]) diff += (diff == "" ? "" : "，") + SlotNames[i] + " 应为 " + DoomItemName(pair.Value[i]) + "、实际 " + DoomItemName(real[i]);
                }
                if (diff == "") continue;
                wrong++;
                log.LogWarning("末日之书核对不一致：" + CharName(pair.Key) + "：" + diff);
                if (samples.Count < 3) samples.Add(CharName(pair.Key) + "（" + diff + "）");
            }
        doomExpect = null;
        var moves = DoomMoves(null);
        doomChanges = moves == null ? -1 : moves.Count;
        doomDangling = moves == null ? 0 : DoomDangling(cache, GearByIndex());
        nextDoomCount = 0f;
        string head = "服务器核对（" + Clock(doomCheckedAt) + "）：";
        string rest = doomChanges == 0 ? "末日之书已按计划穿好" : doomChanges > 0 ? "按计划还差 " + doomChanges + " 件" : "读不到末日之书数据";
        if (wrong > 0)
        {
            doomLevel = 2;
            doomStatus = head + "刚保存的 " + sent + " 人里有 " + wrong + " 人和服务器不一致（如 " + string.Join("；", samples.ToArray()) + "，明细在 BepInEx 日志）；" + rest + "（按服务器数据算）";
        }
        else
        {
            doomLevel = doomChanges == 0 ? 0 : 1;
            doomStatus = head + (sent > 0 ? "刚保存的 " + sent + " 人与服务器一致；" : "") + rest;
        }
        log.LogInfo("末日之书核对：" + doomStatus);
    }

    static string DoomItemName(long index)
    {
        if (index <= 0) return "空";
        var item = FindEquip(index);
        return item == null ? "#" + index : NameOf(item);
    }

    // ---------- 装备（一键穿戴、一键升级共用一次回读） ----------
    void GearChecked()
    {
        if (equipCheckTeam >= 0)
        {
            int team = equipCheckTeam;
            equipCheckTeam = -1;
            equipUncheckedTeam = -1;
            var lines = new List<string>();
            var left = team < Teams().Count ? Moves(team, lines) : new List<Move>();
            string head = "服务器核对（" + Clock(DateTime.Now) + "）：「" + equipCheckLabel + "」";
            if (left.Count == 0) { equipLevel = 0; equipStatus = head + "已按计划穿好，约 1 分钟后格鲁菲终端自动同步"; }
            else
            {
                equipLevel = 2;
                equipStatus = head + "还有 " + left.Count + " 件没穿上（" + string.Join("；", lines.Take(3).ToArray()) + (lines.Count > 3 ? "…" : "") + "）";
                foreach (var line in lines) log.LogWarning("一键穿戴核对：" + line);
            }
            log.LogInfo("一键穿戴核对：" + equipStatus);
            nextView = 0f;
        }
        if (opsCheckMode != 0)
        {
            var byIndex = GearByIndex();
            string head = "服务器核对（" + Clock(DateTime.Now) + "）：";
            if (opsCheckMode == 1)
            {
                int done = 0, upgraded = 0, refined = 0, refineWanted = 0, gone = 0;
                foreach (var work in opsCheckWork)
                {
                    EquipDBInfo item;
                    if (!byIndex.TryGetValue(work.Inst, out item)) { gone++; continue; }
                    var table = TableOf(item);
                    int max = table != null && table.MaxLevel > 0 ? table.MaxLevel : 9;
                    bool up = item.BaseInfo.Level >= Math.Min(work.UpgradeTo, max);
                    bool wantRefine = work.RefineTo > 0 && (table == null || table.IsMonsterHunt == 0);
                    bool fine = !wantRefine || RefineScore(item) >= work.RefineTo;
                    if (up) upgraded++;
                    if (wantRefine) { refineWanted++; if (fine) refined++; }
                    if (up && fine) done++;
                }
                int total = opsCheckWork.Count;
                opsLevel = done == total - gone ? 0 : 1;
                opsStatus = head + "计划 " + total + " 件里 " + done + " 件已全部到位（强化到位 " + upgraded + "、精炼达标 " + refined + " / " + refineWanted + "）"
                    + (total - gone - done > 0 ? "，还差 " + (total - gone - done) + " 件（原因见下面的记录和 gear-ops.log）" : "")
                    + (gone > 0 ? "，" + gone + " 件已不在背包" : "");
            }
            else
            {
                int gone = opsCheckWork.Count(work => !byIndex.ContainsKey(work.Inst));
                var lost = opsCheckKeep == null ? new List<long>() : opsCheckKeep.Where(id => !byIndex.ContainsKey(id)).ToList();
                opsLevel = lost.Count > 0 ? 2 : 0;
                opsStatus = head + "分解清单 " + opsCheckWork.Count + " 件里 " + gone + " 件已不在背包"
                    + (lost.Count > 0 ? "；⚠ 保护名单里有 " + lost.Count + " 件也不在背包了（编号写进 gear-ops.log）" : "；保护名单的装备都还在");
                if (lost.Count > 0) OpsLog("核对：保护名单里不在背包的装备 " + string.Join("、", lost.Select(id => id.ToString()).ToArray()));
            }
            OpsLog(opsStatus);
            opsCheckMode = 0;
            opsCheckWork = null;
            opsCheckKeep = null;
            nextOpsCount = 0f;
        }
    }

    // 一键升级结束（做完 / 停止 / 缺资源）时登记核对；断线时 gameReady 已是 false，不登记
    void QueueOpsCheck(int mode, List<OpsWork> work, string note)
    {
        if (!gameReady || mode == 0 || work == null || !opsAnySent) return;
        opsCheckMode = mode;
        opsCheckWork = work;
        opsCheckNote = note;
        if (mode != 2) opsCheckKeep = null;
        opsLevel = 1;
    }
}
