using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoulDecide;

// 决策接口：给一个局面 JSON，返回一手操作 JSON。格式见 README.md
public static partial class Game
{
    // 每个大关用哪种打法：程序旁边的 policy.txt，一行「大关 打法」，* 是其他大关；没有这个文件就全用 sim
    static readonly Dictionary<int, (string name, Func<State, Plan> f)> chosen = new Dictionary<int, (string, Func<State, Plan>)>();
    static string policyName = "sim";

    internal static void LoadPolicies()
    {
        chosen.Clear();
        string f = Path.Combine(AppContext.BaseDirectory, "policy.txt");
        var made = new Dictionary<string, Func<State, Plan>>();
        if (File.Exists(f))
            foreach (var l in File.ReadLines(f))
            {
                var z = l.Split('#')[0].Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                if (z.Length < 2)
                    continue;
                int k = z[0] == "*" ? 0 : int.Parse(z[0]);
                string n = z[1].Trim();
                try
                {
                    if (!made.TryGetValue(n, out var p))
                        p = made[n] = Pol(n);
                    chosen[k] = (n.Split('@')[0], p);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine(
                        DateTime.Now.ToString("HH:mm:ss ") + "打法 " + n + " 加载失败，第 " + z[0] + " 组改用 sim：" + e.Message
                    );
                    Console.Error.Flush();
                    chosen[k] = ("sim", PolicySim);
                }
            }
    }

    static (string name, Func<State, Plan> f) PolicyFor(int g) =>
        chosen.TryGetValue(g, out var p) || chosen.TryGetValue(0, out p) ? p : ("sim", PolicySim);

    static bool canGiveup = true; // canGiveup 随每次输入变，只在接口里用（一次只算一个局面）

    class Own1
    {
        public long uid;
        public int id,
            lv,
            pos = -1,
            rot;
        public bool used;
    }

    static int I(JsonNode x, string k, int d = 0) => x[k] == null ? d : x[k].GetValueKindSafe();

    static int GetValueKindSafe(this JsonNode x)
    {
        var e = x.AsValue();
        if (e.TryGetValue<int>(out var i))
            return i;
        if (e.TryGetValue<bool>(out var b))
            return b ? 1 : 0;
        return (int)e.GetValue<double>();
    }

    static long Lng(JsonNode x)
    {
        var e = x.AsValue();
        return e.TryGetValue<long>(out var i) ? i : (long)e.GetValue<double>();
    }

    internal static JsonArray Arr(params long[] v)
    {
        var a = new JsonArray();
        foreach (var x in v)
            a.Push(x);
        return a;
    }

    static string Fail(string why) =>
        Text(
            new JsonObject
            {
                ["v"] = 1,
                ["ok"] = false,
                ["error"] = why,
            }
        );

    static readonly JsonWriterOptions wo = new JsonWriterOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // JsonArray.Add 会选中不支持裁剪的泛型版本，统一走这里
    internal static void Push(this JsonArray a, JsonNode n) => a.Add(n);

    internal static string Text(JsonNode n)
    {
        using var m = new MemoryStream();
        using (var w = new Utf8JsonWriter(m, wo))
            n.WriteTo(w);
        return Encoding.UTF8.GetString(m.GetBuffer(), 0, (int)m.Length);
    }

    internal static string DecideOne(string text)
    {
        var sw = Stopwatch.StartNew();
        long b0 = battles + Brain.fights;
        JsonNode q;
        try
        {
            q = JsonNode.Parse(text);
        }
        catch (Exception e)
        {
            return Fail("读不懂输入：" + e.Message);
        }
        try
        {
            var pl = q["play"];
            if (pl == null || q["shop"] == null || q["items"] == null || q["deck"] == null)
                return Fail("缺 play / shop / items / deck");
            var g = new State
            {
                g = I(pl, "d"),
                s = I(pl, "s"),
                coin = I(pl, "coin"),
                life = I(pl, "life", 5),
                rolls = I(pl, "reload"),
                cfg = new Rules { own = (int[])ownBase.Clone() },
            };
            if (!stages.ContainsKey((g.g, g.s)))
                return Fail("数据表里没有第 " + g.g + " 组第 " + g.s + " 关");
            if (g.life <= 0)
                return Fail("没有剩余命数");
            if (pl["entered"] != null && I(pl, "entered") != 0)
                return Fail("战斗已经开始，不能再改阵容");
            g.max = maxStage[g.g];
            g.tries = I(pl, "tries");
            g.seed = I(q, "seed", Mix(g.g, 20261215));
            if (q["own"] is JsonObject ow)
            {
                foreach (var id in unitIds)
                {
                    var v = ow[Tables.Items[id].BaseTypeItemId.ToString()];
                    g.cfg.own[id] = v == null ? 0 : v.GetValueKindSafe();
                }
            }
            var mine = new List<Own1>();
            foreach (var x in q["items"].AsArray())
                mine.Add(
                    new Own1
                    {
                        uid = Lng(x[0]),
                        id = x[2].GetValueKindSafe(),
                        lv = x[3].GetValueKindSafe(),
                    }
                );
            foreach (var m in mine)
                if (!Tables.Items.ContainsKey(m.id))
                    return Fail("不认识的物品 " + m.id);
            var by = new Dictionary<long, Own1>();
            foreach (var m in mine)
                by[m.uid] = m;
            foreach (var x in q["deck"].AsArray())
            {
                if (!by.TryGetValue(Lng(x[0]), out var m))
                    return Fail("阵容里的 " + Lng(x[0]) + " 不在背包列表里");
                m.pos = x[1].GetValueKindSafe();
                m.rot = x[2].GetValueKindSafe();
            }
            var warn = new List<string>();
            var tl = new bool[49];
            var un = new Piece[49];
            foreach (var m in mine.Where(x => Type(x.id) == 0))
            {
                var c = m.pos < 0 ? null : Cells(m.id, m.pos, m.rot);
                if (c == null || c.Any(z => tl[z]))
                {
                    if (m.pos >= 0)
                        warn.Add("地块 " + m.uid + " 位置不合法，当成在背包");
                    m.pos = -1;
                    g.bag.Add(new Bag(m.id, 0));
                    continue;
                }
                foreach (var z in c)
                    tl[z] = true;
                g.b.tiles.Add(
                    new Piece
                    {
                        id = m.id,
                        pos = m.pos,
                        rot = m.rot,
                    }
                );
            }
            foreach (var m in mine.Where(x => Type(x.id) == 1))
            {
                var c = m.pos < 0 ? null : Cells(m.id, m.pos, m.rot);
                if (c == null || c.Any(z => !tl[z] || un[z] != null))
                {
                    if (m.pos >= 0)
                        warn.Add("角色 " + m.uid + " 位置不合法，当成在背包");
                    m.pos = -1;
                    g.bag.Add(new Bag(m.id, m.lv));
                    continue;
                }
                var u = new Piece
                {
                    id = m.id,
                    lv = m.lv,
                    pos = m.pos,
                    rot = m.rot,
                };
                foreach (var z in c)
                    un[z] = u;
                g.b.units.Add(u);
            }
            foreach (var m in mine.Where(x => Type(x.id) == 2))
            {
                var u = m.pos < 0 || m.pos > 48 ? null : un[m.pos];
                if (u == null || u.eq.Count >= Socks(u.id))
                {
                    if (m.pos >= 0)
                        warn.Add("装备 " + m.uid + " 没插在角色上，当成在背包");
                    m.pos = -1;
                    g.bag.Add(new Bag(m.id, 0));
                }
                else
                    u.eq.Add(m.id);
            }
            g.shop = q["shop"]
                .AsArray()
                .Select(
                    (x, i) =>
                        new Offer
                        {
                            slot = i,
                            id = x[2].GetValueKindSafe(),
                            price = x[3].GetValueKindSafe(),
                            locked = x[6].GetValueKindSafe() != 0,
                            sold = x[7].GetValueKindSafe() != 0,
                            tile = Tables.Items.TryGetValue(x[2].GetValueKindSafe(), out var it)
                                ? it.ItemType == 0
                                : x[1].GetValueKindSafe() == 0,
                        }
                )
                .ToArray();
            var slots = q["shop"].AsArray().Select(x => x[0].GetValueKindSafe()).ToArray();
            foreach (var o in g.shop)
                if (!o.sold && !Tables.Items.ContainsKey(o.id))
                    return Fail("商店里有不认识的物品 " + o.id);
            canGiveup = q["canGiveup"] == null || q["canGiveup"].GetValueKindSafe() != 0;
            var use = PolicyFor(g.g);
            policyName = use.name;
            var p = use.f(g);
            if (p.giveup && canGiveup)
                return Text(
                    new JsonObject
                    {
                        ["v"] = 1,
                        ["ok"] = true,
                        ["next"] = "giveup",
                        ["actions"] = new JsonArray(new JsonObject { ["op"] = "giveup" }),
                        ["info"] = Info(p, sw, b0),
                        ["warn"] = new JsonArray(warn.Select(x => (JsonNode)x).ToArray()),
                    }
                );
            if (p.giveup)
                throw new Exception("打法在不许放弃时返回了放弃");
            var chk = g.C();
            Apply(chk, p); // 先在环境里照做一遍，合法才输出
            var acts = new JsonArray();
            long tmp = 0;
            int coin = g.coin;
            var start = mine.Where(m => m.pos >= 0).ToList();
            // 先在副本上走一遍，定下每一步用的是哪一件（强化会改等级，不能拿开始时的等级去找）
            var picks = new List<long>();
            {
                var left = mine.Select(m => new Own1
                    {
                        uid = m.uid,
                        id = m.id,
                        lv = m.lv,
                        pos = m.pos,
                        rot = m.rot,
                    })
                    .ToList();
                long t = 0;
                foreach (var o in p.ops)
                {
                    if (o.k == BUY)
                    {
                        t--;
                        left.Add(new Own1 { uid = t, id = g.shop[o.slot].id });
                        picks.Add(t);
                        continue;
                    }
                    if (o.k != SELL && o.k != UPGRADE)
                    {
                        picks.Add(0);
                        continue;
                    }
                    bool Keep(Own1 z) => p.b.units.Concat(p.b.tiles).Any(u => u.id == z.id && u.pos == z.pos && u.rot == z.rot);
                    var c = left.Where(z => z.id == o.id && z.lv == o.lv);
                    var m =
                        o.k == SELL
                            ? c.OrderBy(z => Keep(z) ? 1 : 0).ThenBy(z => z.pos >= 0 ? 1 : 0).First()
                            : c.OrderBy(z => Keep(z) ? 0 : 1).ThenBy(z => z.pos >= 0 ? 0 : 1).First();
                    picks.Add(m.uid);
                    if (o.k == SELL)
                        left.Remove(m);
                    else
                        m.lv++;
                }
            }
            // 卖的东西如果还在阵上，先保存一次去掉它们的阵容
            var doomed = mine.Where(m => p.ops.Where((o, i) => o.k == SELL && picks[i] == m.uid).Any()).ToList();
            if (doomed.Any(m => m.pos >= 0))
            {
                var keep = start.Except(doomed).ToList();
                var ft = new HashSet<int>(keep.Where(m => Type(m.id) == 0).SelectMany(m => Cells(m.id, m.pos, m.rot)));
                var us = keep.Where(m => Type(m.id) == 1 && Cells(m.id, m.pos, m.rot).All(ft.Contains)).ToList();
                var fu = new HashSet<int>(us.SelectMany(m => Cells(m.id, m.pos, m.rot)));
                var d = new JsonArray();
                foreach (
                    var m in keep.Where(m => Type(m.id) == 0).Concat(us).Concat(keep.Where(m => Type(m.id) == 2 && fu.Contains(m.pos)))
                )
                    d.Push(Arr(m.uid, m.pos, m.rot));
                acts.Push(new JsonObject { ["op"] = "deck", ["deck"] = d });
            }
            for (int oi = 0; oi < p.ops.Count; oi++)
            {
                var o = p.ops[oi];
                switch (o.k)
                {
                    case BUY:
                    {
                        var f = g.shop[o.slot];
                        tmp--;
                        mine.Add(new Own1 { uid = tmp, id = f.id });
                        coin -= f.price;
                        acts.Push(
                            new JsonObject
                            {
                                ["op"] = "buy",
                                ["slot"] = slots[o.slot],
                                ["id"] = f.id,
                                ["price"] = f.price,
                                ["as"] = tmp,
                                ["coin"] = coin,
                            }
                        );
                        break;
                    }
                    case SELL:
                    {
                        var m = mine.First(z => z.uid == picks[oi]);
                        mine.Remove(m);
                        coin += SellPrice(o.id);
                        acts.Push(
                            new JsonObject
                            {
                                ["op"] = "sell",
                                ["inven"] = m.uid,
                                ["id"] = m.id,
                                ["gain"] = SellPrice(o.id),
                                ["coin"] = coin,
                            }
                        );
                        break;
                    }
                    case UPGRADE:
                    {
                        var m = mine.First(z => z.uid == picks[oi]);
                        int c = UpPrice(o.id, o.lv);
                        coin -= c;
                        m.lv++;
                        acts.Push(
                            new JsonObject
                            {
                                ["op"] = "upgrade",
                                ["inven"] = m.uid,
                                ["id"] = m.id,
                                ["count"] = 1,
                                ["level"] = m.lv,
                                ["price"] = c,
                                ["coin"] = coin,
                            }
                        );
                        break;
                    }
                    case LOCK:
                        if (g.shop[o.slot].locked != o.on)
                            acts.Push(
                                new JsonObject
                                {
                                    ["op"] = "lock",
                                    ["slot"] = slots[o.slot],
                                    ["id"] = g.shop[o.slot].id,
                                    ["on"] = o.on,
                                }
                            );
                        break;
                }
            }
            // 最终阵容：能不动的不动
            var deck = new JsonArray();
            var same = new List<string>();
            void Put(Own1 m, int pos, int rot)
            {
                m.used = true;
                deck.Push(Arr(m.uid, pos, rot));
                same.Add(m.uid + "," + pos + "," + rot);
            }
            foreach (
                var u in p
                    .b.tiles.Concat(p.b.units)
                    .OrderBy(u => mine.Any(m => m.id == u.id && m.lv == u.lv && m.pos == u.pos && m.rot == u.rot) ? 0 : 1)
                    .ThenBy(u => Type(u.id))
                    .ToList()
            )
                Put(
                    mine.Where(m => !m.used && m.id == u.id && m.lv == u.lv)
                        .OrderBy(m => m.pos == u.pos && m.rot == u.rot ? 0 : 1)
                        .ThenBy(m => m.pos >= 0 ? 0 : 1)
                        .First(),
                    u.pos,
                    u.rot
                );
            foreach (var u in p.b.units)
                for (int k = 0; k < u.eq.Count; k++)
                {
                    int c = SockCell(u, k);
                    Put(
                        mine.Where(m => !m.used && m.id == u.eq[k])
                            .OrderBy(m => m.pos == c ? 0 : 1)
                            .ThenBy(m => m.pos >= 0 ? 0 : 1)
                            .First(),
                        c,
                        0
                    );
                }
            if (acts.Count > 0 || !new HashSet<string>(same).SetEquals(start.Select(m => m.uid + "," + m.pos + "," + m.rot)))
                acts.Push(new JsonObject { ["op"] = "deck", ["deck"] = deck });
            if (p.battle)
                acts.Push(new JsonObject { ["op"] = "battle" });
            else
                acts.Push(
                    new JsonObject
                    {
                        ["op"] = "refresh",
                        ["price"] = g.RefreshCost,
                        ["coin"] = coin - g.RefreshCost,
                    }
                );
            int w = 0;
            for (int i = 0; i < 40; i++)
            {
                One(p.b, g.g, g.s, Mix(g.seed, i, 4242), out var q1);
                if (q1)
                    w++;
            }
            var info = Info(p, sw, b0);
            info["win"] = w / 40.0;
            var ws = new JsonArray();
            foreach (var x in warn)
                ws.Push(x);
            return Text(
                new JsonObject
                {
                    ["v"] = 1,
                    ["ok"] = true,
                    ["next"] = p.battle ? "battle" : "refresh",
                    ["actions"] = acts,
                    ["info"] = info,
                    ["warn"] = ws,
                }
            );
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + "决策出错：" + e + "\n局面：" + text);
            Console.Error.Flush();
            return Fail(e.GetType().Name + "：" + e.Message);
        }
    }

    // value 整局通关概率，left 预计还要多少秒（原 sim 打法没有这两项的含义：value 是阵容打分）
    static JsonObject Info(Plan p, Stopwatch sw, long b0)
    {
        var i = new JsonObject
        {
            ["policy"] = policyName,
            ["ms"] = sw.ElapsedMilliseconds,
            ["battles"] = battles + Brain.fights - b0,
        };
        if (p.value >= 0)
            i["value"] = Math.Round(p.value, 4);
        if (p.left >= 0)
            i["left"] = Math.Round(p.left);
        return i;
    }

    // 打法写法：sim；brain:网络文件[@参数=值,参数=值]。网络文件放在程序旁边
    static Func<State, Plan> Pol(string n)
    {
        if (n == "sim")
            return PolicySim;
        if (!n.StartsWith("brain:"))
            throw new Exception("没有这种打法");
        var z = n.Substring(6).Split('@', 2);
        string f = Path.Combine(AppContext.BaseDirectory, z[0]);
        var net = Net.Load(f);
        string opt = z.Length > 1 ? z[1] : "";
        var b = new Brain { net = net, par = true }.Set(opt);
        if (b.pess >= 0)
            net.pess = b.pess;
        return g =>
        {
            b.canQuit = canGiveup;
            b.rng = new Random(Mix(g.seed, g.s, g.tries, g.rolls, g.coin));
            return b.Decide(g);
        };
    }
}
