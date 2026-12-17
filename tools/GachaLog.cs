using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 招募记录（助手 0.5.5）：把游戏「招募 → 招募记录」里服务器给的逐次记录、每个卡池的官方概率 / 保底 / 点数、当期卡池，
// 写成 captures/account/gacha-log.json，终端「抽卡记录」页显示并算欧非（bd2-gacha.js）。混淆名对应客户端 B709BFE5…。
// - 只读：请求就是玩家点「招募记录」按钮时游戏发的那一个（GachaMainUI.cs:3052 → ὨὣὬὡὬὣὤὢὯὥὯ.ὦὭὠὡὢὣὡὨὪὫὣ，GachaLogRequest），
//   参数也一样（游戏已有记录里最新一条的时间 ὧὥὮὠὡὯὫὢὣὫὫ()，没有就 0 = 全部）；回应由游戏自己解析进它的记录列表 ὩὬὧὫὧὥὠὢὤὡὠ()，助手只读这个列表。
//   招募日程没载入时先发游戏刷新日程的请求 ὩὢὡὦὯὧὪὠὩὬὮ（同 MenuUI 推广横幅 / 每日免费招募）。
// - 文件里的记录是累积的：服务器只给最近一段，旧记录留在文件里不删（按时间 + 卡池 + 结果去重）。
// - 概率：卡池奖励表（GachaTable.GachaRewardId → RewardGroupTable；类型 9 = 随机箱，展开到 RandomBoxTable.RewardGroupId）逐层乘比例，
//   与游戏「招募记录 → 概率」页同一算法（ὫὬὬὨὧὭὮὧὧὧὯ.ὢὥὧὯὫὤὬὡὦὩὨ，DropType 1 的组分母为 1）。服装按角色星级分档（c5 / c4 / c3），
//   装备按「角色星级 × 装备品级」分档（e54 = 5★角色 UR，同 GachaProbabilityGroupItem）。
// - 保底：GachaGroupTable.FixedId → GachaFixedTable 各档保底抽数，当前计数 ὨὣὬὡὬὣὤὢὯὥὯ.ὬὨὭὢὮὯὤὦὮὫὩ（同 GachaFixedInfoButton）；
//   记录里 GachaFixedInfos 的 ApplySortId 标出哪一抽是保底给的（同 GachaHistoryObtainedItem.IsFixedGachaItem）。
// - 同秒先后（0.0.3）：每日免费招募一个请求抽完所有卡池，服务器记成同一时刻、先后是乱的；新到的这种批次按招募日程顺序写 seq（MarkFreeGachaOrder），
//   旧记录的 seq 合并时保留。终端按 seq 把保底计数连起来数（bd2-gacha.js orderLogs）。
// - 什么时候同步：登录 30 秒后一次（停在标题画面不发，0.1.9）；离开招募界面 3 秒后；一键日常每轮结束后；之后每 15 分钟（增量，只拿新记录）；F10 手动；终端「手动快照」/ 抽卡页「重新读取」时（0.6.10）。
//   招募界面开着、战斗中、一键日常在跑时不自动发（不和玩家自己点「招募记录」抢游戏的回调）；0.6.11 起手动请求在招募主界面也发，只避开招募记录页和抽卡结果。全部未实机验证。
public sealed partial class GearAssistant
{
    string gachaPath;
    bool gachaDirty, gachaWaiting, gachaScheduleStep, gachaUiSeen, gachaForce;
    float gachaReadyAt, nextGachaSync, gachaWaitStart, gachaHoldUntil;
    int gachaSeq, gachaRepliedSeq;
    string gachaStatus = "", gachaError = "";
    readonly Dictionary<int, JObject> gachaPoolCache = new Dictionary<int, JObject>();
    readonly Dictionary<long, JObject> gachaItemCache = new Dictionary<long, JObject>();

    static readonly string[] GachaFixedKeys = { "c4", "c5", "eSR", "eUR" };   // Define_GachaFixedType 的顺序

    void InitGacha(string folder) { gachaPath = Path.Combine(folder, "gacha-log.json"); }

    void GachaNotReady() { gachaReadyAt = 0f; gachaWaiting = false; gachaScheduleStep = false; }

    static bool GachaScreenOpen()
    {
        try
        {
            return UiOpen(ὨὡὨὩὪὩὦὯὣὩὣ.ὦὠὫὦὫὢὮὬὥὤὭ<GachaMainUI>()) || UiOpen(ὨὡὨὩὪὩὦὯὣὩὣ.ὦὠὫὦὫὢὮὬὥὤὭ<GachaHistoryUI>()) || UiOpen(ὨὡὨὩὪὩὦὯὣὩὣ.ὦὠὫὦὫὢὮὬὥὤὭ<GachaResultUI>());
        }
        catch { return false; }
    }

    // 招募记录页 / 抽卡结果开着：玩家自己可能正要点「招募记录」或在看结果，手动请求也不发
    static bool GachaBusyOpen()
    {
        try
        {
            return UiOpen(ὨὡὨὩὪὩὦὯὣὩὣ.ὦὠὫὦὫὢὮὬὥὤὭ<GachaHistoryUI>()) || UiOpen(ὨὡὨὩὪὩὦὯὣὩὣ.ὦὠὫὦὫὢὮὬὥὤὭ<GachaResultUI>());
        }
        catch { return true; }
    }

    static bool UiOpen(UIBase ui) { return ui != null && ui.gameObject.activeInHierarchy; }

    void TickGacha()
    {
        if (gachaPath == null) return;
        if (!LoggedIn()) { GachaNotReady(); return; }   // 登录后才开始计时；登录前点的「立即同步」留到登录后再发
        float now = Time.realtimeSinceStartup;
        if (gachaWaiting)
        {
            if (gachaRepliedSeq == gachaSeq)
            {
                if (gachaScheduleStep) { gachaScheduleStep = false; SendGachaLog(now); }
                else { gachaWaiting = false; WriteGachaLog(); }
            }
            else if (now - gachaWaitStart > 15f)
            {
                if (gachaScheduleStep) { gachaScheduleStep = false; log.LogWarning("招募记录：刷新招募日程 15 秒没回应，只同步记录"); SendGachaLog(now); }
                else
                {
                    gachaWaiting = false;
                    gachaError = "服务器 15 秒没回应招募记录请求，15 分钟后再试";
                    gachaStatus = gachaError;
                    log.LogWarning("招募记录：" + gachaError);
                }
            }
            return;
        }
        // 0.6.10：终端「手动快照」/「重新读取」顺带同步招募记录（同 F10「立即同步」：不等 15 分钟周期，进游戏不满 30 秒也不再等）
        if (AccountSnapshot.GachaAsked)
        {
            AccountSnapshot.GachaAsked = false;
            AskGachaSync(now);
        }
        // 自动同步避开整个招募界面；0.6.11 起手动请求（gachaForce）在招募主界面也发，只避开招募记录页和抽卡结果——
        // 玩家抽完停在招募界面、切到终端点「重新读取」时，不用先退出招募界面
        if (GachaScreenOpen())
        {
            gachaUiSeen = true;
            if (!gachaForce || GachaBusyOpen()) return;
        }
        else if (gachaUiSeen) { gachaUiSeen = false; gachaDirty = true; gachaHoldUntil = now + 3f; }
        if (inBattle || dailyRunning) return;
        if (gachaReadyAt <= 0f) { gachaReadyAt = now; gachaDirty = true; return; }
        if (now - gachaReadyAt < 30f || now < gachaHoldUntil) return;
        if (!gachaDirty && now < nextGachaSync) return;
        gachaDirty = false;
        gachaForce = false;
        nextGachaSync = now + 900f;
        StartGachaSync(now);
    }

    // 手动请求（终端 / F10「立即同步」）
    void AskGachaSync(float now)
    {
        gachaDirty = true;
        gachaForce = true;
        gachaHoldUntil = 0f;
        if (gachaReadyAt > 0f) gachaReadyAt = Mathf.Min(gachaReadyAt, now - 30f);
    }

    void StartGachaSync(float now)
    {
        try
        {
            if (!ὬὥὥὫὢὣὮὢὡὨὭ.ὣὨὨὮὦὥὪὥὮὢὯ(Define_ContentOpenType.ContentUnlockGacha, 1)) { gachaStatus = "招募功能还没解锁"; return; }
            gachaError = "";
            gachaWaiting = true;
            bool needSchedule = ὨὣὬὡὬὣὤὢὯὥὯ.ὬὧὩὩὬὧὢὨὢὩὡ == null || ὨὣὬὡὬὣὤὢὯὥὯ.ὬὧὩὩὬὧὢὨὢὩὡ.Count <= 0 || ὨὣὬὡὬὣὤὢὯὥὯ.ὮὨὮὤὨὬὢὡὣὮὩ;
            if (needSchedule)
            {
                gachaScheduleStep = true;
                int token = ++gachaSeq;
                gachaWaitStart = now;
                ὨὣὬὡὬὣὤὢὯὥὯ.ὩὢὡὦὯὧὪὠὩὬὮ(() => { gachaRepliedSeq = token; });
                return;
            }
            SendGachaLog(now);
        }
        catch (Exception error)
        {
            gachaWaiting = false;
            gachaScheduleStep = false;
            gachaError = "发招募记录请求出错：" + error.Message;
            gachaStatus = gachaError;
            log.LogWarning("招募记录：" + error);
        }
    }

    void SendGachaLog(float now)
    {
        int token = ++gachaSeq;
        gachaWaitStart = now;
        long last = 0;
        try { last = ὨὣὬὡὬὣὤὢὯὥὯ.ὧὥὮὠὡὯὫὢὣὫὫ(); } catch { }
        try
        {
            ὨὣὬὡὬὣὤὢὯὥὯ.ὦὭὠὡὢὣὡὨὪὫὣ(last, () => { gachaRepliedSeq = token; });
        }
        catch (Exception error)
        {
            gachaWaiting = false;
            gachaError = "发招募记录请求出错：" + error.Message;
            gachaStatus = gachaError;
            log.LogWarning("招募记录：" + error);
        }
    }

    // ---------- 道具：名字、星级（服装 = 角色星级；装备 = 角色星级 + 装备品级 4 UR / 3 SR / 2 R） ----------
    JObject GachaItemInfo(int type, int id)
    {
        long key = (long)type * 100000000L + id;
        JObject info;
        if (gachaItemCache.TryGetValue(key, out info)) return info;
        info = J("name", SettleItemLabel(AccountSnapshot.ItemName(type, id)));
        try
        {
            if (type == 11)
            {
                var costume = ὠὥὪὩὭὪὩὧὧὨὬ.ὣὮὬὪὨὮὣὧὢὪὢ(id);
                if (costume != null)
                {
                    var character = ὫὡὩὤὭὠὦὯὦὤὠ.ὬὯὯὫὭὦὢὦὠὦὥ(costume.UseUniqueCharId);
                    if (character != null) { info["grade"] = character.Grade; info["char"] = SafeLabel(character.CharNameTextId); }
                    if ((string)info["name"] == "") info["name"] = SafeLabel(costume.CostumeNameTextId);
                }
            }
            else if (type == 10)
            {
                var equip = ὬὣὣὩὡὯὧὪὪὤὫ.ὡὫὩὫὪὥὢὩὣὨὮ(id);
                if (equip != null)
                {
                    info["egrade"] = equip.ὪὡὭὥὨὯὦὢὯὫὬ;
                    var character = ὫὡὩὤὭὠὦὯὦὤὠ.ὬὯὯὫὭὦὢὦὠὦὥ(equip.ὧὧὫὢὤὭὤὢὭὭὢ);
                    if (character != null) { info["grade"] = character.Grade; info["char"] = SafeLabel(character.CharNameTextId); }
                }
            }
        }
        catch { }
        gachaItemCache[key] = info;
        return info;
    }

    // 概率分档键：服装 c5 / c4 / c3；装备 e54（5★角色 UR）、e43 等；其他 o
    string GachaGradeKey(int type, int id)
    {
        var info = GachaItemInfo(type, id);
        JToken grade = info["grade"];
        if (type == 11 && grade != null) return "c" + (int)grade;
        if (type == 10 && grade != null && info["egrade"] != null) return "e" + (int)grade + (int)info["egrade"];
        return "o";
    }

    // 与游戏 ὫὬὬὨὧὭὮὧὧὧὯ.ὢὥὧὯὫὤὬὡὦὩὨ 同一算法：类型 9 的随机箱展开到它的奖励组，按比例逐层相乘
    void GachaWalkReward(int rewardId, double weight, int depth, Dictionary<string, double> buckets, int pickupId, double[] pickup)
    {
        if (depth > 8 || weight <= 0) return;
        var group = ὫὬὬὨὧὭὮὧὧὧὯ.ὤὤὯὡὦὮὬὠὣὦὪ(rewardId);
        if (group == null) return;
        double denominator = group.DropType == 1 ? 1.0 : group.Ratio.Sum();
        if (denominator <= 0) return;
        int count = Math.Min(group.ItemType.Count, Math.Min(group.ItemId.Count, group.Ratio.Count));
        for (int i = 0; i < count; i++)
        {
            int type = group.ItemType[i], id = group.ItemId[i];
            double p = weight * group.Ratio[i] / denominator;
            if (p <= 0) continue;
            if (type == 9)
            {
                var box = ὫὬὬὨὧὭὮὧὧὧὯ.ὧὫὢὢὥὯὦὮὥὥὫ(id);
                if (box != null) GachaWalkReward(box.ὣὪὫὩὥὢὪὦὠὥὪ, p, depth + 1, buckets, pickupId, pickup);
                continue;
            }
            string key = GachaGradeKey(type, id);
            double sum;
            buckets.TryGetValue(key, out sum);
            buckets[key] = sum + p;
            if (pickupId > 0 && id == pickupId && (type == 10 || type == 11)) pickup[0] += p;
        }
    }

    // 卡池的静态信息（名字、类型、UP、概率、保底上限）：每个卡池本次游戏只算一次
    JObject GachaPoolStatic(int groupId)
    {
        JObject pool;
        if (gachaPoolCache.TryGetValue(groupId, out pool)) return pool;
        pool = J("id", groupId);
        try
        {
            var group = ὫὣὡὢὬὧὣὥὯὠὠ.ὮὠὣὬὫὢὪὨὯὧὬ(groupId);
            if (group == null) { pool["missing"] = true; gachaPoolCache[groupId] = pool; return pool; }
            pool["name"] = SafeLabel(group.GachaNameTextId);
            pool["type"] = group.GachaType;            // Define_GachaType：0 联合 / 1 服装 / 2 装备
            pool["subType"] = group.GachaSubType;
            pool["ticket"] = group.UseGachaTicketOption == 1;
            pool["pickup"] = group.PickUpItemId;
            pool["pointCount"] = group.PointCount;
            pool["exchange"] = group.IsPickUpExchange != 0 ? group.PickUpExchangeCost : 0;
            pool["fixedId"] = group.FixedId;
            pool["scheduleType"] = group.ScheduleType;
            if (group.PickUpItemId > 0)
            {
                int pickupType = group.GachaType == 2 ? 10 : 11;
                var info = GachaItemInfo(pickupType, group.PickUpItemId);
                pool["pickupType"] = pickupType;
                pool["pickupName"] = info["name"];
                pool["pickupChar"] = info["char"];
                pool["pickupGrade"] = info["grade"];
            }
            var one = group.OneTimeGachaId > 0 ? ὫὣὡὢὬὧὣὥὯὠὠ.ὭὦὣὣὢὤὯὥὢὪὭ(group.OneTimeGachaId) : null;
            var ten = group.TenTimeGachaId > 0 ? ὫὣὡὢὬὧὣὥὯὠὠ.ὭὦὣὣὢὤὯὥὢὪὭ(group.TenTimeGachaId) : null;
            // tickets：这一档能用的招募券（GachaTable.GachaTicketId，道具类型 8；游戏先用券、券不够一次的再扣钻石，同 GachaMainUI 购买确认）
            if (one != null) pool["one"] = J("id", one.Id, "count", one.GachaCount, "priceType", one.PriceType, "priceId", one.PriceId, "price", one.PriceCount, "freeDay", one.FreeCountDay, "tickets", GachaTickets(one));
            if (ten != null) pool["ten"] = J("id", ten.Id, "count", ten.GachaCount, "priceType", ten.PriceType, "priceId", ten.PriceId, "price", ten.PriceCount, "tickets", GachaTickets(ten));
            // 游戏「概率」页用十连的奖励表；没有十连用单抽的
            var rateTable = ten ?? one;
            if (rateTable != null && rateTable.GachaRewardId > 0)
            {
                var buckets = new Dictionary<string, double>();
                var pickup = new double[1];
                GachaWalkReward(rateTable.GachaRewardId, 1.0, 0, buckets, group.PickUpItemId, pickup);
                var rates = new JObject();
                foreach (var pair in buckets.OrderBy(p => p.Key)) rates[pair.Key] = Math.Round(pair.Value, 8);
                pool["rates"] = rates;
                pool["rateUp"] = Math.Round(pickup[0], 8);
                pool["rateSum"] = Math.Round(buckets.Values.Sum(), 6);
                pool["rewardId"] = rateTable.GachaRewardId;
                if (rateTable.FixedGachaRewardId > 0) pool["fixedRewardId"] = rateTable.FixedGachaRewardId;
            }
            if (group.FixedId > 0)
            {
                var fixedTable = ὫὣὡὢὬὧὣὥὯὠὠ.ὩὫὦὮὫὣὮὯὨὩὢ(group.FixedId);
                if (fixedTable != null)
                    pool["pityMax"] = J("c4", fixedTable.G4CostumeFixedCount, "c5", fixedTable.G5CostumeFixedCount, "eSR", fixedTable.G3EquipFixedCount, "eUR", fixedTable.G4EquipFixedCount, "reset", fixedTable.IsResetFixedCount);
            }
        }
        catch (Exception error) { pool["error"] = error.Message; }
        gachaPoolCache[groupId] = pool;
        return pool;
    }

    static JArray GachaTickets(GachaTable table)
    {
        var list = new JArray();
        if (table.GachaTicketId != null) foreach (int id in table.GachaTicketId) if (id > 0) list.Add(id);
        return list;
    }

    // 卡池 + 会变的部分（当前保底计数、攒的点数）
    JObject GachaPool(int groupId)
    {
        var pool = (JObject)GachaPoolStatic(groupId).DeepClone();
        try { pool["points"] = ὨὣὬὡὬὣὤὢὯὥὯ.ὣὦὬὥὣὠὠὧὣὪὤ(groupId); } catch { }
        int fixedId = pool["fixedId"] == null ? 0 : (int)pool["fixedId"];
        var max = pool["pityMax"] as JObject;
        if (fixedId > 0 && max != null)
        {
            var nowCounts = new JObject();
            for (int i = 0; i < GachaFixedKeys.Length; i++)
            {
                if (max[GachaFixedKeys[i]] == null || (int)max[GachaFixedKeys[i]] <= 0) continue;
                try { nowCounts[GachaFixedKeys[i]] = ὨὣὬὡὬὣὤὢὯὥὯ.ὬὨὭὢὮὯὤὦὮὫὩ(fixedId, (Define_GachaFixedType)i); } catch { }
            }
            pool["pityNow"] = nowCounts;
        }
        return pool;
    }

    JObject GachaLogRow(GachaHistoryLogDBInfo entry)
    {
        var fixedBySort = new Dictionary<int, int>();
        if (entry.GachaFixedInfos != null)
            foreach (var info in entry.GachaFixedInfos)
                if (info != null && info.ApplySortId >= 0) fixedBySort[info.ApplySortId] = info.Type;
        var newSorts = entry.NewSort == null ? new HashSet<int>() : new HashSet<int>(entry.NewSort);
        var selected = entry.SelectionSort == null ? new HashSet<int>() : new HashSet<int>(entry.SelectionSort);
        var exchanged = new Dictionary<int, ItemAutoExchangeInfo>();
        if (entry.AutoExchangeItemInfos != null)
            foreach (var info in entry.AutoExchangeItemInfos) if (info != null) exchanged[info.SortId] = info;

        var items = new JArray();
        var keyParts = new List<string>();
        if (entry.ObtainedItems != null)
        {
            foreach (var item in entry.ObtainedItems)
            {
                if (item == null) continue;
                int type = item.ὩὧὣὡὬὡὫὢὤὮὠ, id = item.ὢὩὠὡὭὢὠὤὣὭὯ, sort = item.ὡὭὤὡὣὥὧὭὪὤὣ;
                var info = GachaItemInfo(type, id);
                var row = J("sort", sort, "type", type, "id", id, "count", item.ὥὫὮὦὤὮὯὡὤὡὡ, "name", info["name"]);
                if (info["char"] != null) row["char"] = info["char"];
                if (info["grade"] != null) row["grade"] = info["grade"];
                if (info["egrade"] != null) row["egrade"] = info["egrade"];
                if (entry.PickupItemId > 0 && id == entry.PickupItemId && (type == 10 || type == 11)) row["pickup"] = true;
                if (newSorts.Contains(sort)) row["new"] = true;
                if (selected.Contains(sort)) row["selected"] = true;
                int fixedType;
                if (fixedBySort.TryGetValue(sort, out fixedType) && fixedType >= 0 && fixedType < GachaFixedKeys.Length) row["fixed"] = GachaFixedKeys[fixedType];
                ItemAutoExchangeInfo swap;
                if (exchanged.TryGetValue(sort, out swap))
                    row["exchange"] = J("type", swap.ExchangeItemType, "id", swap.ExchangeItemId, "count", swap.ExchangeItemCount, "name", SettleItemLabel(AccountSnapshot.ItemName(swap.ExchangeItemType, swap.ExchangeItemId)));
                if (item.ὮὯὮὬὥὤὫὧὫὯὡ != item.ὪὬὪὤὫὩὬὭὩὯὬ && (item.ὮὯὮὬὥὤὫὧὫὯὡ > 0 || item.ὪὬὪὤὫὩὬὭὩὯὬ > 0))
                    row["upgrade"] = new JArray(item.ὮὯὮὬὥὤὫὧὫὯὡ, item.ὪὬὪὤὫὩὬὭὩὯὬ);
                items.Add(row);
                keyParts.Add(type + ":" + id);
            }
        }
        var cost = new JArray();
        if (entry.DecreaseItemInfo != null)
            foreach (var spend in entry.DecreaseItemInfo)
                if (spend != null) cost.Add(J("type", spend.Type, "id", spend.Id, "count", spend.Count, "name", SettleItemLabel(AccountSnapshot.ItemName(spend.Type, spend.Id))));
        string key = entry.LogTime + "|" + entry.GachaGroupId + "|" + entry.GachaId + "|" + (int)entry.BuyType + "|" + entry.GachaCount + "|" + string.Join(",", keyParts.ToArray());
        return J("key", key, "t", entry.LogTime, "group", entry.GachaGroupId, "gachaId", entry.GachaId, "gachaType", (int)entry.GachaType,
            "buy", (int)entry.BuyType, "count", entry.GachaCount, "point", entry.GetPoint, "pickup", entry.PickupItemId, "cost", cost, "items", items);
    }

    // 0.0.3：每日免费招募（游戏「每日结算」/ 一键日常）一个请求把所有卡池各抽一次，先服装后装备、各按招募日程顺序
    // （DailySettleClaim.DailyFreeGacha 与游戏 DailySettlementUI 同序）。服务器把这一批记成同一时刻、给回来的先后是乱的，
    // 而保底计数是同类卡池共用的，终端要按真实先后数「隔了几抽」：这里给本次新到的这种批次写 seq（越小越早）。
    // 只给新到的记录写：日程是现在的，刚抽完不久，卡池都还在；批次里有卡池不在当前日程就不写（终端再按别的批次推）。
    static void MarkFreeGachaOrder(List<JObject> fresh, List<ὭὣὨὠὮὦὭὮὢὥὠ> schedules, JObject pools)
    {
        try
        {
            if (fresh == null || fresh.Count < 2 || schedules == null) return;
            var slot = new Dictionary<int, int>();
            int i = 0;
            foreach (var schedule in schedules)
            {
                int groupId;
                try { groupId = schedule.ὫὠὯὠὮὠὪὥὯὧὮ(); } catch { continue; }
                if (!slot.ContainsKey(groupId)) slot[groupId] = i;
                i++;
            }
            foreach (var batch in fresh.GroupBy(row => (long)row["t"]))
            {
                var list = batch.ToList();
                if (list.Count < 2) continue;
                bool ok = true;
                var rank = new Dictionary<JObject, int>();
                foreach (var row in list)
                {
                    int groupId = (int)row["group"], at;
                    var pool = pools[groupId.ToString()] as JObject;
                    var typeToken = pool != null && pool["type"] != null && pool["type"].Type == JTokenType.Integer ? pool["type"] : row["gachaType"];
                    int type = typeToken != null && typeToken.Type == JTokenType.Integer ? (int)typeToken : 1;
                    if ((int)row["buy"] != 0 || row["seq"] != null || !slot.TryGetValue(groupId, out at)) { ok = false; break; }
                    rank[row] = (type == 2 ? 10000 : 0) + at;
                }
                if (!ok) continue;
                int n = 0;
                foreach (var row in list.OrderBy(row => rank[row])) row["seq"] = n++;
            }
        }
        catch (Exception error) { Debug.LogWarning("[Assistant] 招募记录：写免费招募先后出错：" + error.Message); }
    }

    void WriteGachaLog()
    {
        try
        {
            JObject old = null;
            try { if (File.Exists(gachaPath)) old = JObject.Parse(File.ReadAllText(gachaPath)); } catch (Exception error) { log.LogWarning("招募记录：旧文件读不了，重新开始：" + error.Message); }
            var oldKeys = new HashSet<string>();
            var oldSeq = new Dictionary<string, int>();   // 0.0.3：旧记录里的同秒先后（seq）要留着，服务器再给一遍同一条时别冲掉
            var oldLogs = old == null ? null : old["logs"] as JArray;
            if (oldLogs != null)
                foreach (var row in oldLogs)
                {
                    var key = (string)row["key"];
                    if (key == null) continue;
                    oldKeys.Add(key);
                    if (row["seq"] != null && row["seq"].Type == JTokenType.Integer) oldSeq[key] = (int)row["seq"];
                }

            var game = ὨὣὬὡὬὣὤὢὯὥὯ.ὩὬὧὫὧὥὠὢὤὡὠ() ?? new List<GachaHistoryLogDBInfo>();
            var keys = new HashSet<string>();
            var logs = new List<JObject>();
            var fresh = new List<JObject>();
            int added = 0;
            foreach (var entry in game)
            {
                if (entry == null) continue;
                var row = GachaLogRow(entry);
                string key = (string)row["key"];
                if (!keys.Add(key)) continue;
                int seq;
                if (oldSeq.TryGetValue(key, out seq)) row["seq"] = seq;
                if (!oldKeys.Contains(key)) { added++; fresh.Add(row); }
                logs.Add(row);
            }
            if (oldLogs != null)
                foreach (var row in oldLogs.OfType<JObject>())
                {
                    string key = (string)row["key"];
                    if (key != null && keys.Add(key)) logs.Add(row);
                }
            logs = logs.OrderByDescending(row => (long)row["t"]).ToList();

            // 当期卡池（普通 + 阶梯），和记录里出现过的卡池
            var active = new JArray();
            var groupIds = new List<int>();
            var schedules = new List<ὭὣὨὠὮὦὭὮὢὥὠ>();
            try { ὨὣὬὡὬὣὤὢὯὥὯ.ὠὡὠὮὬὨὧὠὢὫὩ(ref schedules); } catch { }
            foreach (var schedule in schedules)
            {
                int groupId = schedule.ὫὠὯὠὮὠὪὥὯὧὮ();
                var db = ὨὣὬὡὬὣὤὢὯὥὯ.ὩὠὪὩὯὭὩὤὮὭὮ(groupId);
                active.Add(J("group", groupId, "start", db == null ? 0 : db.StartTime, "end", db == null ? 0 : db.EndTime));
                if (!groupIds.Contains(groupId)) groupIds.Add(groupId);
            }
            var steps = new List<ὭὣὨὠὮὦὭὮὢὥὠ>();
            try { ὨὣὬὡὬὣὤὢὯὥὯ.ὫὢὫὦὣὮὣὨὧὧὩ(ref steps); } catch { }
            foreach (var schedule in steps)
            {
                int groupId;
                try { groupId = schedule.ὫὠὯὠὮὠὪὥὯὧὮ(); } catch { continue; }
                active.Add(J("group", groupId, "stepUp", true, "start", 0, "end", 0));
                if (!groupIds.Contains(groupId)) groupIds.Add(groupId);
            }
            foreach (var row in logs) { int groupId = (int)row["group"]; if (!groupIds.Contains(groupId)) groupIds.Add(groupId); }
            var pools = new JObject();
            foreach (int groupId in groupIds) pools[groupId.ToString()] = GachaPool(groupId);
            MarkFreeGachaOrder(fresh, schedules, pools);

            var totals = new JArray();
            try
            {
                foreach (var total in ὨὣὬὡὬὣὤὢὯὥὯ.ὪὤὬὮὣὢὢὩὫὦὭ() ?? new List<GachaTotalCountInfo>())
                    totals.Add(J("logType", (int)total.GachaLogType, "c5p", total.Char5PickUpCostume, "c5", total.Char5Costume, "c4", total.Char4Costume, "c3", total.Char3Costume,
                        "e54p", total.Char5PickUpEquip4, "e54", total.Char5Equip4, "e53", total.Char5Equip3, "e44", total.Char4Equip4, "e43", total.Char4Equip3, "e42", total.Char4Equip2,
                        "e34", total.Char3Equip4, "e33", total.Char3Equip3, "e32", total.Char3Equip2));
            }
            catch { }

            long mileage = -1, equipMileage = -1;
            try
            {
                var user = (UserDBInfo)AccountSnapshot.Prop(AccountMgr, "ὮὬὩὠὩὥὫὢὤὡὠ");
                if (user != null) { mileage = user.Mileage; equipMileage = user.EquipMileage; }
            }
            catch { }

            var data = J("kind", "gacha-log", "version", 1, "at", DateTime.UtcNow.ToString("o"), "assistant", AssistantVersion,
                "firstAt", old == null || old["firstAt"] == null ? DateTime.UtcNow.ToString("o") : (string)old["firstAt"],
                "serverLogs", game.Count, "added", added, "now", (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds,
                "mileage", mileage, "equipMileage", equipMileage,
                "active", active, "pools", pools, "totals", totals, "logs", new JArray(logs));
            WriteAtomic(gachaPath, data.ToString(Newtonsoft.Json.Formatting.None));
            gachaStatus = DateTime.Now.ToString("HH:mm") + " 同步：服务器 " + game.Count + " 条、新增 " + added + " 条，文件共 " + logs.Count + " 条；当期卡池 " + active.Count + " 个";
            gachaError = "";
            if (added > 0) log.LogInfo("招募记录：" + gachaStatus);
        }
        catch (Exception error)
        {
            gachaError = "写招募记录失败：" + error.Message;
            gachaStatus = gachaError;
            log.LogWarning("招募记录：" + error);
        }
    }

    // F10「日常」页的小卡片
    void DrawGachaCard()
    {
        Card(sCard, "抽卡记录", () =>
        {
            Heading("抽卡记录（招募记录）");
            if (gachaError != "") GUILayout.Label(gachaError, Colored(CBad, false));
            GUILayout.Label(gachaWaiting ? "正在向服务器要招募记录…" : gachaStatus != "" ? gachaStatus : "进游戏约 30 秒后同步一次；离开招募界面、一键日常跑完后、每 15 分钟再同步新记录", Colored(Color.white, false));
            GUI.enabled = !gachaWaiting && !dailyRunning;
            if (GUILayout.Button("立即同步", GUILayout.Width(120f))) AskGachaSync(Time.realtimeSinceStartup);
            GUI.enabled = true;
            GUILayout.Label("记录、当期卡池和欧非在格鲁菲终端「抽卡记录」页。招募界面开着时不自动同步（关掉后 3 秒自动同步）；点「立即同步」或终端「重新读取」在招募主界面也会同步。", Colored(CMuted, false));
        });
    }
}
