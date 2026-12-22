using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Proto.Net;
using Proto.Design.common;
using UnityEngine;

// 一键升级 / 精炼 / 分解（规划器「装备 → 处理队列」同步的 captures/account/gear-ops.json）
// 1. 强化 + 精炼：按计划顺序逐件发游戏自己的「连续强化」「连续精炼」请求（与装备强化界面的自动强化 / 自动精炼相同），
//    次数按库存算（与游戏自动设置弹窗相同的上限）；缺金币整段停下，缺精炼粉末就不再精炼（强化继续），缺别的专用材料只跳过那一件。
// 2. 分解：玩家在窗口里另点一次「确认分解」才发请求；先强化到分解档位再分解（与游戏「批量处理」相同），
//    发之前逐件再核对：游戏锁、穿戴中、本地锁、保护名单（全部有用装备）、末日之书穿戴、配装计划要用的，任何一条命中都不分解。
// 每步写进 BepInEx 日志和 captures/account/gear-ops.log；服务器回应靠 Harmony 旁观游戏自己的回应处理方法（不改行为）。
public sealed partial class GearAssistant
{
    const string GameLimits = "ὭὣὫὢὬὡὪὫὤὫὤ";
    const string ItemKind = "ὬὢὩὮὠὫὨὨὦὦὥ";

    string opsPath, opsLogPath;
    DateTime opsStamp;
    JObject opsPlan;
    string opsError = "";
    string opsHook = "";
    string opsStatus = "";
    readonly List<string> opsRecent = new List<string>();

    // 确认：强化 + 精炼一次、分解另一次
    bool opsConfirm, meltConfirm;
    List<string> opsLines = new List<string>();
    List<string> meltLines = new List<string>();
    int opsTodo = -1, meltTodo = -1;
    float nextOpsCount;

    // 执行状态：opsMode 1 = 强化 + 精炼，2 = 分解
    // MaxClicks > 0：最多只精炼这么多次，点完就算这件做完（一键日常「每日精炼」对专武「目标 24、次数 1」只点 1 次，凑通行证次数）
    sealed class OpsWork { public long Inst; public string Name; public int UpgradeTo; public int RefineTo; public int RefineClicks; public int MaxClicks; }
    int opsMode;
    List<OpsWork> opsWork;
    int opsCursor, opsItemRequests, opsRefineRequests;
    bool opsNoRefine, opsNoMeltUpgrade;
    List<long> meltReady;
    int opsUpgraded, opsRefined, opsSkipped, opsBroken;
    bool opsWaiting;
    float opsWaitStart;
    string opsWaitKind = "";
    long opsWaitItem;
    List<long> opsWaitBatch;

    sealed class OpsReply { public string Kind; public long Item; public int Error; public Define_EquipUpgradeResultType Result; public int Tries; public List<string> Lack = new List<string>(); public bool LackStop; }
    static OpsReply opsReply;

    void InitOps(string folder)
    {
        opsPath = Path.Combine(folder, "gear-ops.json");
        opsLogPath = Path.Combine(folder, "gear-ops.log");
        try
        {
            var harmony = new Harmony("local.browndust.gearops");
            var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
            harmony.Patch(OpsMethod(mgr, "ὪὨὫὦὥὧὧὠὨὢὠ", 4), null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnOpsUpgrade", Any)));
            harmony.Patch(OpsMethod(mgr, "ὨὦὠὦὢὣὯὠὮὬὧ", 3), null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnOpsSmelt", Any)));
            harmony.Patch(OpsMethod(mgr, "ὣὢὢὯὥὩὮὭὯὢὮ", 3), null, new HarmonyMethod(typeof(GearAssistant).GetMethod("OnOpsBreak", Any)));
        }
        catch (Exception error)
        {
            opsHook = "一键升级 / 精炼 / 分解不可用（游戏更新后要重新核对混淆名）：" + error.Message;
            log.LogWarning(opsHook);
        }
    }

    static MethodInfo OpsMethod(Type type, string name, int count)
    {
        return type.GetMethods(Any).Single(m => m.Name == name && m.GetParameters().Length == count);
    }

    // ---------- Harmony 旁观：只在助手自己等回应时记下结果 ----------
    static void OnOpsUpgrade(object[] __args, bool __result) { OpsCapture("upgrade", __args, __result); }
    static void OnOpsSmelt(object[] __args, bool __result) { OpsCapture("smelt", __args, __result); }
    static void OnOpsBreak(object[] __args, bool __result) { OpsCapture("break", __args, __result); }

    static void OpsCapture(string kind, object[] args, bool result)
    {
        try
        {
            var self = instance;
            if (self == null || !self.opsWaiting || self.opsWaitKind != kind) return;
            var reply = new OpsReply { Kind = kind, Error = (int)args[2] };
            if (!result && reply.Error <= 0) reply.Error = -1;
            if (kind == "upgrade" && reply.Error == 0)
            {
                var response = EquipSequenceUpgradeResponse.Parser.ParseFrom((byte[])args[0]);
                reply.Item = response.EquipInfo == null ? 0 : response.EquipInfo.InvenIndex;
                reply.Result = response.ResultType;
                reply.Tries = response.TryCount;
                foreach (var lack in response.LackItemInfo) OpsLack(reply, lack.Type, lack.Id);
            }
            else if (kind == "smelt" && reply.Error == 0)
            {
                var response = EquipSequenceSmeltingResponse.Parser.ParseFrom((byte[])args[0]);
                reply.Item = response.EquipInfo == null ? 0 : response.EquipInfo.InvenIndex;
                reply.Result = response.ResultType;
                reply.Tries = response.TryCount;
                foreach (var lack in response.LackItemInfo) OpsLack(reply, lack.Type, lack.Id);
            }
            // 别的界面同时发的同类请求（例如玩家自己在强化界面点）不算
            if (kind != "break" && reply.Error == 0 && reply.Item != self.opsWaitItem) return;
            opsReply = reply;
        }
        catch (Exception error) { if (instance != null) instance.log.LogWarning("读取一键升级回应失败：" + error.Message); }
    }

    static void OpsLack(OpsReply reply, int type, int id)
    {
        reply.Lack.Add(StockName(type, id));
        if (IsStopper(type, id)) reply.LackStop = true;
    }

    // 缺金币、精炼粉末时整段停下；缺别的专用材料只跳过那一件
    static bool IsStopper(int type, int id) { return (type == 4 && id == 0) || (type == 8 && id == 10); }

    static string StockName(int type, int id)
    {
        if (type == 4 && id == 0) return "金币";
        string name = AccountSnapshot.ItemName(type, id);
        return String.IsNullOrEmpty(name) ? "道具 " + type + ":" + id : name;
    }

    static long Stock(int type, int id)
    {
        var kind = Enum.ToObject(AccountSnapshot.Client.GetType(ItemKind, true), type);
        return Convert.ToInt64(AccountSnapshot.Call(AccountMgr, "ὥὪὪὣὫὪὫὯὢὢὫ", kind, id, true));
    }

    static int GameLimit(string name, int fallback)
    {
        try
        {
            var property = AccountSnapshot.Client.GetType(GameLimits, true).GetProperty(name, Any);
            int value = (int)property.GetValue(null, null);
            return value > 0 ? value : fallback;
        }
        catch { return fallback; }
    }

    static EquipmentTable TableOf(EquipDBInfo item)
    {
        return (EquipmentTable)AccountSnapshot.Call(GearData, "ὮὯὣὤὥὧὧὡὩὣὮ", item.BaseInfo.Id);
    }

    // 这一级还能试几次：与游戏批量处理相同，按当前等级的单次消耗和库存算；不够时 lack 填缺的那样
    static int UpgradeTries(EquipDBInfo item, EquipmentTable table, out string lack, out bool stop)
    {
        lack = ""; stop = false;
        var growth = (EquipmentGrowthTable)AccountSnapshot.Call(GearData, "ὪὡὬὭὧὦὢὩὧὨὢ", table.GrowthGroupId, item.BaseInfo.Level);
        if (growth == null) { lack = "成长表"; return 0; }
        long tries = GameLimit("ὠὯὨὣὡὥὤὮὡὡὩ", 100);
        for (int i = 0; i < growth.UpgradeItemType.Count; i++)
        {
            int count = growth.UpgradeItemCount[i];
            if (count <= 0) continue;
            long can = Stock(growth.UpgradeItemType[i], growth.UpgradeItemId[i]) / count;
            if (can < tries) tries = can;
            if (can <= 0 && lack == "") { lack = StockName(growth.UpgradeItemType[i], growth.UpgradeItemId[i]); stop = IsStopper(growth.UpgradeItemType[i], growth.UpgradeItemId[i]); }
        }
        return (int)Math.Max(0, tries);
    }

    // 精炼还能点几次：与游戏自动精炼弹窗相同（连续精炼上限、库存），单次请求最多 1000 次
    static int SmeltTries(EquipmentTable table, out string lack)
    {
        lack = "";
        var grade = (EquipmentGradeTable)AccountSnapshot.Call(GearData, "ὤὫὣὩὭὠὦὯὡὧὦ", table.Grade);
        if (grade == null) { lack = "精炼表"; return 0; }
        long tries = Math.Min(1000, GameLimit("ὮὪὮὮὪὪὫὢὩὧὬ", 1000));
        for (int i = 0; i < grade.RankSmeltItemType.Count; i++)
        {
            int count = grade.RankSmeltItemCount[i];
            if (count <= 0) continue;
            long can = Stock(grade.RankSmeltItemType[i], grade.RankSmeltItemId[i]) / count;
            if (can < tries) tries = can;
            if (can <= 0 && lack == "") lack = StockName(grade.RankSmeltItemType[i], grade.RankSmeltItemId[i]);
        }
        return (int)Math.Max(0, tries);
    }

    // ---------- 计划文件 ----------
    void PollOps()
    {
        try
        {
            if (!File.Exists(opsPath)) return;
            var stamp = File.GetLastWriteTimeUtc(opsPath);
            if (stamp == opsStamp) return;
            var data = JObject.Parse(File.ReadAllText(opsPath));
            if ((string)data["kind"] != "gear-ops") throw new Exception("不是一键升级计划");
            opsPlan = data;
            opsStamp = stamp;
            opsError = "";
            if (opsMode == 0) { opsConfirm = false; meltConfirm = false; }
            nextOpsCount = 0f;
        }
        catch (Exception error) { opsError = "一键升级计划读取失败：" + error.Message; }
    }

    IEnumerable<JToken> OpsList(string key)
    {
        return opsPlan == null ? Enumerable.Empty<JToken>() : (opsPlan[key] as JArray ?? new JArray());
    }

    static long Inst(JToken token)
    {
        long value;
        return token != null && long.TryParse(token.ToString(), out value) ? value : 0;
    }

    // 绝不分解：保护名单（规划器认定有用的全部装备）+ 配装计划和末日之书正在用的
    HashSet<long> Protected()
    {
        var keep = new HashSet<long>();
        foreach (var token in OpsList("protect")) { long id = Inst(token); if (id > 0) keep.Add(id); }
        foreach (var token in OpsList("useful")) { long id = Inst(token["inst"]); if (id > 0) keep.Add(id); }
        try
        {
            if (plan != null)
                foreach (var team in (plan["teams"] as JArray ?? new JArray()))
                    foreach (var member in (team["members"] as JArray ?? new JArray()))
                        foreach (var slot in (member["slots"] as JArray ?? new JArray())) { long id = Inst(slot); if (id > 0) keep.Add(id); }
        }
        catch { }
        return keep;
    }

    // 末日之书里穿着的装备；客户端还没有末日之书数据（这次登录没进过末日界面）或读不到时返回 null，调用方必须停手：
    // 12-01 那次分解时缓存是空的，末日里穿着的装备没被拦住
    HashSet<long> DoomWorn()
    {
        try
        {
            var cache = DoomCache();
            if (cache == null || cache.Count == 0) return null;
            var worn = new HashSet<long>();
            foreach (var pair in cache)
                foreach (var equip in pair.Value.EquipInfo)
                    if (equip.EquipInvenIndex > 0) worn.Add(equip.EquipInvenIndex);
            return worn;
        }
        catch { return null; }
    }

    const string NoDoomText = "没读到末日之书数据：先进一次游戏「末日之书」界面再分解（要先知道末日之书里穿着哪些装备，免得分掉）";
    bool meltNoDoom;

    // 不能分解的原因；空串 = 可以
    string MeltBlock(EquipDBInfo item, HashSet<long> keep, HashSet<long> doom)
    {
        if (item.LockFlag > 0 || item.KeepFlag == 1) return "游戏锁";
        if (item.UseChar > 0) return "穿戴中";
        if (lockedGear.ContainsKey(item.InvenIndex)) return "本地锁";
        if (keep.Contains(item.InvenIndex)) return "有用（保护名单 / 配装计划）";
        if (doom.Contains(item.InvenIndex)) return "末日之书穿戴中";
        return "";
    }

    // 预览：强化 + 精炼还剩几件要做（lines != null 时列出明细）
    int OpsPreview(List<string> lines)
    {
        var gear = new Dictionary<long, EquipDBInfo>();
        foreach (var entry in AllGear()) gear[entry.InvenIndex] = entry;
        int todo = 0;
        foreach (var token in OpsList("useful"))
        {
            EquipDBInfo item;
            if (!gear.TryGetValue(Inst(token["inst"]), out item)) continue;
            var table = TableOf(item);
            int up = Math.Min((int?)token["upgradeTo"] ?? 0, table == null ? 9 : table.MaxLevel);
            int refine = table != null && table.IsMonsterHunt != 0 ? 0 : (int?)token["refineTo"] ?? 0;
            int score = RefineScore(item);
            bool needUp = item.BaseInfo.Level < up, needRefine = refine > 0 && score < refine;
            if (!needUp && !needRefine) continue;
            todo++;
            if (lines != null)
                lines.Add(NameOf(item) + "（" + (string)token["why"] + "）："
                    + (needUp ? "+" + item.BaseInfo.Level + " → +" + up : "")
                    + (needUp && needRefine ? "，" : "")
                    + (needRefine ? "精炼 " + score + " → " + refine + " 分" : ""));
        }
        return todo;
    }

    int MeltPreview(List<string> lines)
    {
        var gear = new Dictionary<long, EquipDBInfo>();
        foreach (var entry in AllGear()) gear[entry.InvenIndex] = entry;
        var keep = Protected();
        var doom = DoomWorn();
        meltNoDoom = doom == null && OpsList("dismantle").Any();
        if (doom == null)
        {
            if (lines != null && meltNoDoom) lines.Add(NoDoomText);
            return 0;
        }
        int todo = 0;
        var blocked = new List<string>();
        foreach (var token in OpsList("dismantle"))
        {
            EquipDBInfo item;
            if (!gear.TryGetValue(Inst(token["inst"]), out item)) continue;
            string why = MeltBlock(item, keep, doom);
            int to = (int?)token["to"] ?? 0;
            if (why != "") { blocked.Add(NameOf(item) + "：" + why + "，不分解"); continue; }
            todo++;
            if (lines != null) lines.Add(NameOf(item) + "：" + (item.BaseInfo.Level < to ? "+" + item.BaseInfo.Level + " 强化到 +" + to + " 再分解" : "+" + item.BaseInfo.Level + " 直接分解"));
        }
        if (lines != null) lines.InsertRange(0, blocked);
        return todo;
    }

    // ---------- 执行 ----------
    void StartOps(int mode)
    {
        if (tradeRunning) { opsStatus = "没开始：跑商正在进行"; opsLevel = 1; return; }
        if (craftRunning) { opsStatus = "没开始：" + CraftPlanBlockText; opsLevel = 1; return; }   // F10「按锻造清单制作」在跑（DailyCraft.cs）
        StartOpsWith(mode, PlanWorks(mode), mode == 1 ? "玩家确认「强化 + 精炼」" : "玩家确认「分解」");
    }

    // 计划文件里的清单：mode 1 = 有用的（强化 + 精炼），2 = 分解
    List<OpsWork> PlanWorks(int mode)
    {
        var works = new List<OpsWork>();
        string key = mode == 1 ? "useful" : "dismantle";
        foreach (var token in OpsList(key))
        {
            long inst = Inst(token["inst"]);
            if (inst <= 0) continue;
            works.Add(new OpsWork
            {
                Inst = inst, Name = (string)token["name"] ?? ("#" + inst),
                UpgradeTo = mode == 1 ? (int?)token["upgradeTo"] ?? 0 : (int?)token["to"] ?? 0,
                RefineTo = mode == 1 ? (int?)token["refineTo"] ?? 0 : 0,
                RefineClicks = (int?)token["refineClicks"] ?? 0,
            });
        }
        return works;
    }

    // who：日志里写是谁发起的（窗口确认 / 一键日常）
    void StartOpsWith(int mode, List<OpsWork> works, string who)
    {
        opsMode = mode;
        opsWork = works;
        opsCursor = 0; opsItemRequests = 0; opsRefineRequests = 0;
        opsNoRefine = false; opsNoMeltUpgrade = false;
        meltReady = new List<long>();
        opsUpgraded = 0; opsRefined = 0; opsSkipped = 0; opsBroken = 0;
        opsWaiting = false; opsReply = null;
        opsRecent.Clear();
        opsAnySent = false;
        opsCheckKeep = null;
        if (mode == 2)
        {
            var have = GearByIndex();
            opsCheckKeep = new HashSet<long>(Protected().Where(id => have.ContainsKey(id)));
        }
        OpsLog(who + "，计划 " + opsWork.Count + " 件");
        opsStatus = mode == 1 ? "正在强化 / 精炼…" : "正在分解…";
    }

    void OpsLog(string text)
    {
        log.LogInfo("一键升级：" + text);
        opsRecent.Add(text);
        if (opsRecent.Count > 12) opsRecent.RemoveAt(0);
        try { File.AppendAllText(opsLogPath, DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + text + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
    }

    // 结束（做完 / 停止 / 缺资源 / 出错）都登记一次回读核对：面板上的件数按服务器读回来的数据重数，不按执行时的计数
    void OpsFinish(string message)
    {
        OpsLog(message);
        opsStatus = message;
        opsLevel = message.StartsWith("服务器拒绝") || message.StartsWith("出错") ? 2 : 1;
        // 一键日常发起的不回读：每个强化 / 精炼 / 分解请求的回应已是服务器确认的结果；
        // 12-03 19:28 两次回读（EquipInfoRequest）都 15 秒没回应，白白拖慢日常
        if (!dailyGearBusy) QueueOpsCheck(opsMode, opsWork, message);
        opsMode = 0;
        opsWork = null;
        opsWaiting = false;
        opsReply = null;
        meltReady = null;
        nextOpsCount = 0f;
    }

    void OpsNext() { opsCursor++; opsItemRequests = 0; opsRefineRequests = 0; }

    void PumpOps()
    {
        if (opsMode == 0) return;
        if (opsWaiting)
        {
            var reply = opsReply;
            if (reply != null) { opsReply = null; opsWaiting = false; OpsHandle(reply); return; }
            if (Time.realtimeSinceStartup - opsWaitStart > 20f) OpsFinish("服务器 20 秒没有回应，已停止；请在装备界面确认实际状态后再点");
            return;
        }
        if (inBattle) { OpsFinish("进入战斗，已暂停；回到大厅后再点一次会接着做"); return; }
        if (sendQueue != null || doomQueue != null) return; // 等别的一键穿戴做完
        try { if (opsMode == 1) OpsStepWork(); else OpsStepMelt(); }
        catch (Exception error)
        {
            OpsFinish("出错已停止：" + (error.InnerException ?? error).Message);
            log.LogError(error);
        }
    }

    void OpsHandle(OpsReply reply)
    {
        var work = opsWork != null && opsCursor < opsWork.Count ? opsWork[opsCursor] : null;
        if (reply.Error != 0) { OpsFinish("服务器拒绝了" + (reply.Kind == "break" ? "分解" : reply.Kind == "smelt" ? "精炼" : "强化") + "请求（错误 " + reply.Error + "），已停止"); return; }
        if (reply.Kind == "break")
        {
            int count = opsWaitBatch == null ? 0 : opsWaitBatch.Count;
            opsBroken += count;
            OpsLog("分解 " + count + " 件完成（累计 " + opsBroken + " 件）");
            if (opsWaitBatch != null) meltReady.RemoveAll(id => opsWaitBatch.Contains(id));
            opsWaitBatch = null;
            return;
        }
        var item = FindEquip(reply.Item);
        string name = item == null ? (work == null ? "#" + reply.Item : work.Name) : NameOf(item);
        if (reply.Kind == "upgrade")
        {
            OpsLog("强化「" + name + "」：试 " + reply.Tries + " 次 → +" + (item == null ? -1 : item.BaseInfo.Level) + "（" + reply.Result + "）");
            if (opsMode == 1 && work != null && item != null && item.BaseInfo.Level >= work.UpgradeTo) opsUpgraded++;
            if (reply.Result == Define_EquipUpgradeResultType.UpgradeStopNotEnough)
            {
                string lack = reply.Lack.Count > 0 ? string.Join("、", reply.Lack.ToArray()) : "材料";
                if (reply.LackStop && opsMode == 1) { OpsFinish("缺" + lack + "，已停止（后面的强化 / 精炼没做）"); return; }
                if (reply.LackStop) { opsNoMeltUpgrade = true; OpsLog("缺" + lack + "：后面要先强化的分解件不再强化，也不分解"); }
                else OpsLog("「" + name + "」缺" + lack + "，跳过这件");
                opsSkipped++;
                OpsNext();
            }
            return;
        }
        // 精炼
        int score = item == null ? 0 : RefineScore(item);
        OpsLog("精炼「" + name + "」：点 " + reply.Tries + " 次 → " + score + " 分（" + reply.Result + "）");
        if (work != null && (score >= work.RefineTo || (work.MaxClicks > 0 && reply.Tries > 0))) { opsRefined++; OpsNext(); return; }
        if (reply.Result == Define_EquipUpgradeResultType.UpgradeStopNotEnough)
        {
            opsNoRefine = true;
            OpsLog("缺" + (reply.Lack.Count > 0 ? string.Join("、", reply.Lack.ToArray()) : "精炼材料") + "：后面的精炼都停下（强化继续）");
            opsSkipped++;
            OpsNext();
        }
    }

    void OpsSend(string kind, long item)
    {
        opsWaitKind = kind;
        opsWaitItem = item;
        opsWaiting = true;
        opsWaitStart = Time.realtimeSinceStartup;
        opsReply = null;
        opsAnySent = true;
    }

    void SendUpgrade(EquipDBInfo item, int target, int tries)
    {
        OpsSend("upgrade", item.InvenIndex);
        opsItemRequests++;
        var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
        // 与装备强化界面的自动强化相同：不走批量序号、不限金币
        OpsMethod(mgr, "ὤὧὪὮὩὧὡὨὣὦὣ", 8).Invoke(null, new object[] { item.InvenIndex, target, tries, false, 0, true, null, true });
    }

    // 目标分必须高于当前分：12-03 发过目标 = 当前分（18）的请求，服务器回 RPE_REQUEST_MISSING_PARAM 并断线
    void SendSmelt(EquipDBInfo item, int clicks, int target)
    {
        if (target <= RefineScore(item) || target > 24) throw new Exception("精炼目标 " + target + " 分不高于当前 " + RefineScore(item) + " 分（或超过 24），不发请求（服务器会断线）");
        OpsSend("smelt", item.InvenIndex);
        opsItemRequests++;
        opsRefineRequests++;
        var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
        OpsMethod(mgr, "ὮὪὨὯὮὭὡὠὮὯὮ", 3).Invoke(null, new object[] { item.InvenIndex, clicks, target });
    }

    // 强化 + 精炼：逐件 先强化到目标（满级）→ 再精炼到目标分
    void OpsStepWork()
    {
        while (opsCursor < opsWork.Count)
        {
            var work = opsWork[opsCursor];
            var item = FindEquip(work.Inst);
            if (item == null) { OpsLog("「" + work.Name + "」已不存在，跳过"); opsSkipped++; OpsNext(); continue; }
            if (opsItemRequests >= 40) { OpsLog("「" + work.Name + "」请求次数过多，跳过"); opsSkipped++; OpsNext(); continue; }
            var table = TableOf(item);
            if (table == null) { OpsLog("「" + work.Name + "」读不到装备表，跳过"); opsSkipped++; OpsNext(); continue; }
            int max = table.MaxLevel > 0 ? table.MaxLevel : 9;
            int goal = Math.Min(work.UpgradeTo, max);
            if (item.BaseInfo.Level < goal)
            {
                string lack; bool stop;
                int tries = UpgradeTries(item, table, out lack, out stop);
                if (tries <= 0)
                {
                    if (stop) { OpsFinish("缺" + lack + "，已停止（从「" + work.Name + "」起后面的没做）"); return; }
                    OpsLog("「" + work.Name + "」缺" + lack + "，跳过"); opsSkipped++; OpsNext(); continue;
                }
                SendUpgrade(item, goal, tries);
                return;
            }
            int score = RefineScore(item);
            if (work.RefineTo > 0 && score < work.RefineTo && table.IsMonsterHunt == 0 && item.BaseInfo.Level >= max)
            {
                if (opsNoRefine) { OpsNext(); continue; }
                string lack;
                int clicks = SmeltTries(table, out lack);
                if (work.MaxClicks > 0) clicks = Math.Min(clicks, work.MaxClicks);
                if (clicks <= 0) { opsNoRefine = true; OpsLog("缺" + lack + "：从「" + work.Name + "」起不再精炼（强化继续）"); opsSkipped++; OpsNext(); continue; }
                // 已经精炼过的装备：库存只够期望次数的两倍以下就不动它（当初按「精炼每次全部重随、半途没材料会比原来差」写的；
                // 用户 12-03 确认精炼不会掉分，这条保护其实不需要，行为暂未改）
                long budget = SmeltBudget(table);
                if (score > 0 && opsRefineRequests == 0 && work.RefineClicks > 0 && budget < work.RefineClicks * 2L)
                {
                    OpsLog("「" + work.Name + "」现在 " + score + " 分，库存只够点约 " + budget + " 次、期望要 " + work.RefineClicks + " 次：先不精炼，免得越洗越差");
                    opsSkipped++; OpsNext(); continue;
                }
                SendSmelt(item, clicks, work.RefineTo);
                return;
            }
            OpsNext();
        }
        OpsFinish("强化 / 精炼完成：强化到位 " + opsUpgraded + " 件、精炼达标 " + opsRefined + " 件、跳过 " + opsSkipped + " 件（明细见 captures/account/gear-ops.log）");
    }

    // 库存一共能点几次精炼（单次请求的次数被 1000 截断了，要单独算）
    static long SmeltBudget(EquipmentTable table)
    {
        var grade = (EquipmentGradeTable)AccountSnapshot.Call(GearData, "ὤὫὣὩὭὠὦὯὡὧὦ", table.Grade);
        if (grade == null) return 0;
        long tries = long.MaxValue;
        for (int i = 0; i < grade.RankSmeltItemType.Count; i++)
        {
            int count = grade.RankSmeltItemCount[i];
            if (count > 0) tries = Math.Min(tries, Stock(grade.RankSmeltItemType[i], grade.RankSmeltItemId[i]) / count);
        }
        return tries == long.MaxValue ? 0 : tries;
    }

    // 分解：逐件强化到档位（够不着就不分解），攒够一批（≤100）就发一次分解；每次发之前再核对一遍不能分解的原因
    void OpsStepMelt()
    {
        var keep = Protected();
        var doom = DoomWorn();
        if (doom == null) { OpsFinish(NoDoomText); return; }
        int batchMax = Math.Max(1, Math.Min(100, GameLimit("ὡὣὦὤὧὡὦὡὬὫὬ", 100)));
        while (opsCursor < opsWork.Count && meltReady.Count < batchMax)
        {
            var work = opsWork[opsCursor];
            var item = FindEquip(work.Inst);
            if (item == null) { OpsNext(); continue; }
            string why = MeltBlock(item, keep, doom);
            if (why != "") { OpsLog("「" + work.Name + "」" + why + "，不分解"); opsSkipped++; OpsNext(); continue; }
            var table = TableOf(item);
            int goal = Math.Min(work.UpgradeTo, table == null || table.MaxLevel <= 0 ? 9 : table.MaxLevel);
            if (item.BaseInfo.Level < goal)
            {
                if (opsNoMeltUpgrade || opsItemRequests >= 20 || table == null) { OpsLog("「" + work.Name + "」没强化到 +" + goal + "，这次不分解"); opsSkipped++; OpsNext(); continue; }
                string lack; bool stop;
                int tries = UpgradeTries(item, table, out lack, out stop);
                if (tries <= 0)
                {
                    if (stop) { opsNoMeltUpgrade = true; OpsLog("缺" + lack + "：后面要先强化的不再强化，也不分解"); }
                    else OpsLog("「" + work.Name + "」缺" + lack + "，没强化，这次不分解");
                    opsSkipped++; OpsNext(); continue;
                }
                SendUpgrade(item, goal, tries);
                return;
            }
            meltReady.Add(item.InvenIndex);
            OpsNext();
        }
        if (meltReady.Count > 0)
        {
            var batch = new List<long>();
            var gear = new Dictionary<long, EquipDBInfo>();
            foreach (var entry in AllGear()) gear[entry.InvenIndex] = entry;
            foreach (long id in meltReady.ToList())
            {
                EquipDBInfo item;
                if (!gear.TryGetValue(id, out item)) { meltReady.Remove(id); continue; }
                string why = MeltBlock(item, keep, doom);
                if (why != "") { OpsLog(NameOf(item) + "：" + why + "，不分解"); meltReady.Remove(id); continue; }
                if (batch.Count < batchMax) batch.Add(id);
            }
            if (batch.Count == 0) return;
            OpsLog("发出分解请求 " + batch.Count + " 件：" + string.Join("、", batch.Take(8).Select(id => NameOf(gear[id])).ToArray()) + (batch.Count > 8 ? " 等" : ""));
            OpsSend("break", 0);
            opsWaitBatch = batch;
            var mgr = AccountSnapshot.Client.GetType(GearMgr, true);
            // 助手自己发的分解（一键分解 / 一键日常每日分解）：上面已逐件核对过，分解拦截（GearMeltGuard.cs）直接放行
            meltSelfSend = true;
            try { OpsMethod(mgr, "ὨὨὡὪὠὩὮὢὠὡὣ", 1).Invoke(null, new object[] { batch }); }
            finally { meltSelfSend = false; }
            return;
        }
        if (opsCursor >= opsWork.Count) OpsFinish("分解完成：分解 " + opsBroken + " 件、跳过 " + opsSkipped + " 件（明细见 captures/account/gear-ops.log）");
    }

    // ---------- 窗口：放在最上面；确认键在变更清单前面 ----------
    void RefreshOpsCounts()
    {
        if (opsPlan == null || opsMode != 0 || !visible || Time.realtimeSinceStartup < nextOpsCount) return;
        nextOpsCount = Time.realtimeSinceStartup + 3f;
        try { opsTodo = OpsPreview(null); meltTodo = MeltPreview(null); }
        catch (Exception error) { opsTodo = -1; meltTodo = -1; opsError = "读取装备失败：" + error.Message; }
    }

    void DrawOps(Color good, Color warn, Color bad, Color muted)
    {
        if (opsPlan == null && opsError == "") return;
        Heading("一键升级 / 精炼 / 分解");
        if (inBattle && opsMode == 0) { GUILayout.Label("战斗中不显示，回大厅再用。", Colored(muted, false)); return; }
        if (opsHook != "") GUILayout.Label(opsHook, Colored(bad, false));
        if (opsPlan != null && opsHook == "")
        {
            bool busy = opsMode != 0 || sendQueue != null || doomQueue != null || VerifyBusy();
            if (opsConfirm && opsMode == 0)
            {
                GUILayout.Label("确认按计划强化 / 精炼 " + opsLines.Count + " 件？资源不够会自动停下。", Colored(warn, true));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("确认强化 + 精炼", PrimaryButton())) { opsConfirm = false; StartOps(1); }
                if (GUILayout.Button("取消")) opsConfirm = false;
                GUILayout.EndHorizontal();
                DrawLines(opsLines, 30, Color.white);
            }
            else if (meltConfirm && opsMode == 0)
            {
                GUILayout.Label("⚠ 分解不可逆：确认分解下面 " + meltTodo + " 件？（需要先强化的会先强化到档位）", Colored(bad, true));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("确认分解（不可逆）", DangerButton())) { meltConfirm = false; StartOps(2); }
                if (GUILayout.Button("取消")) meltConfirm = false;
                GUILayout.EndHorizontal();
                DrawLines(meltLines, 30, Color.white);
            }
            else
            {
                GUILayout.BeginHorizontal();
                GUI.enabled = !busy && opsTodo > 0;
                if (GUILayout.Button(opsMode == 1 ? "强化 / 精炼中…" : opsTodo < 0 ? "强化 + 精炼（读取中）" : opsTodo == 0 ? "有用的都已到位" : "强化 + 精炼 " + opsTodo + " 件", PrimaryButton()))
                {
                    opsLines = new List<string>();
                    opsTodo = OpsPreview(opsLines);
                    if (opsTodo > 0) opsConfirm = true;
                }
                GUI.enabled = !busy && meltTodo > 0;
                if (GUILayout.Button(opsMode == 2 ? "分解中…" : meltTodo < 0 ? "分解（读取中）" : meltTodo == 0 ? (meltNoDoom ? "分解（先进一次末日之书界面）" : "没有要分解的") : "分解 " + meltTodo + " 件…"))
                {
                    meltLines = new List<string>();
                    meltTodo = MeltPreview(meltLines);
                    if (meltTodo > 0) meltConfirm = true;
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
                if (opsMode != 0 && GUILayout.Button("停止", DangerButton())) OpsFinish("玩家点了停止");
            }
        }
        if (opsStatus != "") GUILayout.Label(opsStatus, Colored(opsMode != 0 ? warn : Level(opsLevel, good, warn, bad), false));
        if (opsError != "") GUILayout.Label(opsError, Colored(bad, false));
        // 分解拦截（GearMeltGuard.cs）：游戏里手动分解被拦下 / 玩家怎么选的
        if (meltGuardHook != "") GUILayout.Label(meltGuardHook, Colored(warn, false));
        if (meltGuardNote != "") GUILayout.Label("分解拦截：" + meltGuardNote, Colored(muted, false));
        if (!opsConfirm && !meltConfirm)
        {
            for (int i = Math.Max(0, opsRecent.Count - 6); i < opsRecent.Count; i++) GUILayout.Label("· " + opsRecent[i], Colored(muted, false));
            if (opsPlan != null)
            {
                DateTime created;
                string line = "计划 " + (DateTime.TryParse((string)opsPlan["createdAt"], out created) ? created.ToLocalTime().ToString("MM-dd HH:mm") : "?");
                var tier = opsPlan["tier"] as JObject;
                if (tier != null && tier["why"] != null) line += " · 分解档位：" + (string)tier["why"];
                GUILayout.Label(line + "。按游戏里的实际状态逐件做，可以随时停；补够资源后再点会接着做。分解前要在这里另点一次确认，游戏锁 / 本地锁 / 穿戴中 / 有用的绝不分解。", Colored(muted, false));
            }
        }
    }
}
