using System;
using System.Collections.Generic;

// 一键日常里与游戏「每日结算」界面（DailySettlementUI，「一键进行」按钮）对齐的各行共用的小工具。
// 每行做法见 docs/planner/auto-daily.md §7；混淆名对应客户端 1F4C8DDE…（tools/snapshot.ps1 锁定的版本）。
public sealed partial class GearAssistant
{
    // 游戏领奖回调给的奖励清单（类 ὢὭὪὪὦὠὪὧὨὪὠ：ὡὣὮὪὣὤὡὦὢὭὭ = 编号，ὡὨὭὡὨὡὢὥὧὭὩ = 类型（ὥὢὩὬὬὣὦὮὢὫὪ 的整数值），
    // ὫὬὤὯὨὮὮὪὪὢὫ = 数量）拼成「道具名×数量」，同一道具合并、按第一次出现的顺序；名字查不到写「道具 类型-编号」。
    // 清单为空或 null 返回空串；出错返回已拼好的部分。
    static string SettleRewardText(IEnumerable<ὢὭὪὪὦὠὪὧὨὪὠ> rewards)
    {
        if (rewards == null) return "";
        var order = new List<string>();
        var counts = new Dictionary<string, long>();
        var names = new Dictionary<string, string>();
        try
        {
            foreach (var reward in rewards)
            {
                if (reward == null) continue;
                int type = reward.ὡὨὭὡὨὡὢὥὧὭὩ, id = reward.ὡὣὮὪὣὤὡὦὢὭὭ;
                string key = type + ":" + id;
                if (!counts.ContainsKey(key))
                {
                    order.Add(key);
                    counts[key] = 0;
                    string name = SettleItemLabel(AccountSnapshot.ItemName(type, id));
                    names[key] = name != "" ? name : "道具 " + type + "-" + id;
                }
                // 招募抽到的装备 / 服装在回应里数量是 0（一件一条），按 1 件计
                counts[key] += Math.Max(1L, (long)reward.ὫὬὤὯὨὮὮὪὪὢὫ);
            }
        }
        catch { }
        var parts = new List<string>();
        foreach (string key in order) parts.Add(names[key] + "×" + counts[key]);
        return string.Join("、", parts.ToArray());
    }

    // 有的道具名文本里带说明（如抽抽乐兑换券后面跟着换行和「概率信息…」），只取第一行
    static string SettleItemLabel(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        int cut = name.IndexOfAny(new[] { '\r', '\n' });
        return (cut >= 0 ? name.Substring(0, cut) : name).Trim();
    }

    // 奖励文字太长时截断（结果栏和日志都用），保留开头并注明一共几样
    static string SettleShort(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max) return text ?? "";
        int kinds = text.Split('、').Length;
        return text.Substring(0, max) + "…（共 " + kinds + " 样）";
    }
}
