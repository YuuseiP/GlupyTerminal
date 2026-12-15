using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SoulDecide;

// 魂之盘数据表。全部来自数据表目录里的 ib.json（由插件从玩家自己的游戏里导出），程序本身不带任何数据。
// 字段名不分大小写；缺的数字当 0，缺的数组当空。
public sealed class ItemRow
{
    public int Id,
        ItemType,
        ItemGrade,
        ItemPrice,
        SellType,
        BaseTypeItemId; // ItemType：0 地块 / 1 角色 / 2 装备
    public int[] Tags,
        X,
        Y; // 占的格子，相对锚点
}

public sealed class UnitRow
{
    public int CoolTime,
        UseStamina,
        MinDamage,
        MaxDamage,
        HitRate,
        DamageType,
        UpgradePrice;
    public int[] Effects,
        SlotX,
        SlotY,
        SlotType,
        Tags1,
        Tags2,
        Tags3,
        SocketX,
        SocketY;
    public int TagType1,
        TagType2,
        TagType3;
}

public sealed class EquipRow
{
    public int[] DefaultEffects,
        MatchEffects;
    public int TargetTag;
}

public sealed class SkillRow
{
    public int Id,
        EffectType,
        ResultRatio,
        ResultType,
        ResultCount,
        EffectGroup,
        Trigger;
}

public sealed class TriggerRow
{
    public int Timing,
        Logic;
    public int[] Type,
        Value1,
        Value2;
}

public sealed class EffectRow
{
    public int Count,
        TargetType,
        TargetTag,
        Type,
        SubType,
        Value,
        Value2;
}

public sealed class DeckRow
{
    public int[] Item,
        Position,
        Rotate;
}

public sealed class StageRow
{
    public int Group,
        Id,
        Health,
        EnemyHealth,
        EnemyDeck,
        Income;
    public int[] GradeWeight; // 商店里七档稀有度的权重
}

public static class Tables
{
    public static readonly Dictionary<int, ItemRow> Items = new();
    public static readonly Dictionary<(int id, int level), UnitRow> Units = new(); // level 从 1 起，1 = 没强化
    public static readonly Dictionary<int, int[]> Grounds = new(); // 地块 -> 技能
    public static readonly Dictionary<int, EquipRow> Equips = new();
    public static readonly Dictionary<int, SkillRow> Skills = new();
    public static readonly Dictionary<int, TriggerRow> Triggers = new();
    public static readonly Dictionary<int, List<EffectRow>> Effects = new();
    public static readonly Dictionary<int, DeckRow> Decks = new();
    public static readonly List<StageRow> Stages = new();

    public static int Stamina,
        StaminaRegen,
        FatigueStart,
        FatigueInterval,
        FatigueDamage,
        FatigueGrowth;
    public static int DiscountRate,
        RefreshStep,
        RetryIncome,
        StartDeck;

    public static void Load(string folder)
    {
        string path = Path.Combine(folder, "ib.json");
        if (!File.Exists(path))
            throw new FileNotFoundException("找不到数据表 " + path);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { AllowTrailingCommas = true });

        foreach (var r in Rows(doc, "IBItemTable"))
            Items[r.Int("id")] = new ItemRow
            {
                Id = r.Int("id"),
                ItemType = r.Int("itemType"),
                ItemGrade = r.Int("itemGrade"),
                ItemPrice = r.Int("itemPrice"),
                SellType = r.Int("sellType"),
                BaseTypeItemId = r.Int("baseTypeItemId"),
                Tags = r.Ints("itemTag"),
                X = r.Ints("slotPositionX"),
                Y = r.Ints("slotPositionY"),
            };
        foreach (var r in Rows(doc, "IBUnitItemTable"))
            Units[(r.Int("groupId"), r.Int("id"))] = new UnitRow
            {
                CoolTime = r.Int("coolTime"),
                UseStamina = r.Int("useStamina"),
                MinDamage = r.Int("minDamage"),
                MaxDamage = r.Int("maxDamage"),
                HitRate = r.Int("hitRate"),
                DamageType = r.Int("damageType"),
                UpgradePrice = r.Int("upgradePrice"),
                Effects = r.Ints("itemEffectId"),
                SlotX = r.Ints("slotPositionX"),
                SlotY = r.Ints("slotPositionY"),
                SlotType = r.Ints("slotType"),
                TagType1 = r.Int("slotType1ActiveTagType"),
                TagType2 = r.Int("slotType2ActiveTagType"),
                TagType3 = r.Int("slotType3ActiveTagType"),
                Tags1 = r.Ints("slotType1ActiveTag"),
                Tags2 = r.Ints("slotType2ActiveTag"),
                Tags3 = r.Ints("slotType3ActiveTag"),
                SocketX = r.Ints("socketSlotPositionX"),
                SocketY = r.Ints("socketSlotPositionY"),
            };
        foreach (var r in Rows(doc, "IBGroundItemTable"))
            Grounds[r.Int("id")] = r.Ints("itemEffectId");
        foreach (var r in Rows(doc, "IBEquipItemTable"))
            if (r.Int("id") == 1)
                Equips[r.Int("groupId")] = new EquipRow
                {
                    DefaultEffects = r.Ints("defaultEffectId"),
                    MatchEffects = r.Ints("matchEffectId"),
                    TargetTag = r.Int("targetTagId"),
                };
        foreach (var r in Rows(doc, "IBEffectConfigTable"))
            Skills[r.Int("id")] = new SkillRow
            {
                Id = r.Int("id"),
                EffectType = r.Int("effectType"),
                ResultRatio = r.Int("resultRatio"),
                ResultType = r.Int("resultType"),
                ResultCount = r.Int("resultCount"),
                EffectGroup = r.Int("effectGroupId"),
                Trigger = r.Int("triggerId"),
            };
        foreach (var r in Rows(doc, "IBTriggerTable"))
            Triggers[r.Int("id")] = new TriggerRow
            {
                Timing = r.Int("triggerTimingType"),
                Logic = r.Int("triggerLogicalType"),
                Type = r.Ints("triggerType"),
                Value1 = r.Ints("triggerValue1"),
                Value2 = r.Ints("triggerValue2"),
            };
        foreach (var r in Rows(doc, "IBEffectTable"))
        {
            int group = r.Int("groupId");
            if (!Effects.TryGetValue(group, out var list))
                Effects[group] = list = new List<EffectRow>();
            list.Add(
                new EffectRow
                {
                    Count = r.Int("effectCount"),
                    TargetType = r.Int("effectTargetType"),
                    TargetTag = r.Int("effectTargetTagId"),
                    Type = r.Int("effectType"),
                    SubType = r.Int("effectSubType"),
                    Value = r.Int("effectValue"),
                    Value2 = r.Int("effectValue2"),
                }
            );
        }
        foreach (var r in Rows(doc, "IBDeckTable"))
            Decks[r.Int("id")] = new DeckRow
            {
                Item = r.Ints("useItemId"),
                Position = r.Ints("invenPosition"),
                Rotate = r.Ints("itemRotate"),
            };
        foreach (var r in Rows(doc, "IBStageTable"))
            Stages.Add(
                new StageRow
                {
                    Group = r.Int("groupId"),
                    Id = r.Int("id"),
                    Health = r.Int("healthPoint"),
                    EnemyHealth = r.Int("enemyHP"),
                    EnemyDeck = r.Int("enemyDeckId"),
                    Income = r.Int("entryGainCredit"),
                    GradeWeight = new[]
                    {
                        r.Int("normalRatio"),
                        r.Int("rareRatio"),
                        r.Int("ancientRatio"),
                        r.Int("heroicRatio"),
                        r.Int("legendaryRatio"),
                        r.Int("mythicRatio"),
                        r.Int("uniqueRatio"),
                    },
                }
            );

        var d = Rows(doc, "IBDefaultTable").First();
        Stamina = d.Int("defaultStamina");
        StaminaRegen = d.Int("defaultStaminaRecovery");
        FatigueStart = d.Int("fatigueStartTime");
        FatigueInterval = d.Int("fatigueIntervalTime");
        FatigueDamage = d.Int("fatigueStartDamage");
        FatigueGrowth = d.Int("fatigueIntervalAddDamage");
        DiscountRate = d.Int("shopDiscountRate");
        RefreshStep = Math.Max(1, d.Int("shopRefreshPriceup"));
        RetryIncome = d.Int("retryGainCredit");
        StartDeck = d.Int("startDeckId");
    }

    static IEnumerable<Row> Rows(JsonDocument doc, string table)
    {
        foreach (var p in doc.RootElement.EnumerateObject())
            if (string.Equals(p.Name, table, StringComparison.OrdinalIgnoreCase))
                return p.Value.EnumerateArray().Select(x => new Row(x));
        throw new InvalidDataException("ib.json 里没有 " + table);
    }

    readonly struct Row
    {
        readonly Dictionary<string, JsonElement> fields;

        public Row(JsonElement e)
        {
            fields = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in e.EnumerateObject())
                fields[p.Name] = p.Value;
        }

        public int Int(string name) => fields.TryGetValue(name, out var v) ? Number(v) : 0;

        public int[] Ints(string name) =>
            fields.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Select(Number).ToArray()
                : Array.Empty<int>();

        static int Number(JsonElement v) =>
            v.ValueKind switch
            {
                JsonValueKind.Number => v.TryGetInt32(out int i) ? i : (int)v.GetDouble(),
                JsonValueKind.String => int.TryParse(v.GetString(), out int s) ? s : 0,
                JsonValueKind.True => 1,
                _ => 0,
            };
    }
}
