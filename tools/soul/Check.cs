using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace SoulDecide;

// 自查：核对战斗引擎、走整局
public static class Check
{
    class Fake
    {
        public long next = 1;
        public List<long[]> items = new List<long[]>();
        public List<long[]> deck = new List<long[]>();
    }

    static JsonObject StateJson(Game.State g, Fake f, bool withOwn)
    {
        var shop = new JsonArray();
        foreach (var o in g.shop)
            shop.Add(
                (JsonNode)
                    Game.Arr(
                        o.slot + 1,
                        Game.Type(o.id),
                        o.id,
                        o.price,
                        Tables.Items[o.id].ItemPrice,
                        o.price < Tables.Items[o.id].ItemPrice ? 1 : 0,
                        o.locked ? 1 : 0,
                        o.sold ? 1 : 0
                    )
            );
        var it = new JsonArray();
        foreach (var x in f.items)
            it.Add((JsonNode)Game.Arr(x));
        var dk = new JsonArray();
        foreach (var x in f.deck)
            dk.Add((JsonNode)Game.Arr(x));
        var j = new JsonObject
        {
            ["v"] = 1,
            ["play"] = new JsonObject
            {
                ["d"] = g.g,
                ["s"] = g.s,
                ["life"] = g.life,
                ["coin"] = g.coin,
                ["reload"] = g.rolls,
                ["entered"] = false,
            },
            ["canGiveup"] = false,
            ["shop"] = shop,
            ["items"] = it,
            ["deck"] = dk,
        };
        if (withOwn)
        {
            var ow = new JsonObject();
            foreach (var id in Game.unitIds)
                ow[Tables.Items[id].BaseTypeItemId.ToString()] = g.cfg.own[id];
            j["own"] = ow;
        }
        return j;
    }

    static void CheckDeck(Fake f, List<long[]> d)
    {
        var t = new bool[49];
        var u = new long[49];
        var by = f.items.ToDictionary(x => x[0]);
        if (d.Select(x => x[0]).Distinct().Count() != d.Count)
            throw new Exception("阵容里同一件出现两次");
        foreach (var ty in new[] { 0, 1, 2 })
        foreach (var x in d)
        {
            if (!by.TryGetValue(x[0], out var m))
                throw new Exception("阵容用了没有的物品 " + x[0]);
            if (m[1] != ty)
                continue;
            if (ty == 2)
            {
                long host = u[x[1]];
                if (host == 0)
                    throw new Exception("装备没落在角色上");
                continue;
            }
            foreach (var c in Game.Cells((int)m[2], (int)x[1], (int)x[2]) ?? throw new Exception("出界"))
            {
                if (ty == 0)
                {
                    if (t[c])
                        throw new Exception("地块重叠");
                    t[c] = true;
                }
                else
                {
                    if (!t[c] || u[c] != 0)
                        throw new Exception("角色站不下");
                    u[c] = m[0];
                }
            }
        }
    }

    // 整局都通过 JSON 进出：这里扮演游戏，按背包编号执行返回的操作，每一步都查合法性
    public static int Play(int grp, int seed, string dump)
    {
        if (dump != null)
            Directory.CreateDirectory(dump);
        var g = Game.NewGame(grp, seed, new Game.Rules { own = Game.ownBase });
        var f = new Fake();
        foreach (var x in g.b.tiles)
        {
            f.items.Add(new long[] { f.next, 0, x.id, 0 });
            f.deck.Add(new long[] { f.next++, x.pos, x.rot });
        }
        foreach (var x in g.b.units)
        {
            f.items.Add(new long[] { f.next, 1, x.id, 0 });
            f.deck.Add(new long[] { f.next++, x.pos, x.rot });
        }
        int step = 0;
        while (!g.Over)
        {
            var inp = Game.Text(StateJson(g, f, true));
            var rs = Game.DecideOne(inp);
            if (dump != null)
            {
                File.WriteAllText(dump + "/state-" + step + ".json", inp);
                File.WriteAllText(dump + "/reply-" + step + ".json", rs);
            }
            step++;
            var r = JsonNode.Parse(rs);
            if (!(bool)r["ok"])
                throw new Exception(rs);
            var real = new Dictionary<long, long>();
            long R(long x) => x < 0 ? real[x] : x;
            bool end = false;
            foreach (var o in r["actions"].AsArray())
            {
                if (end)
                    throw new Exception("刷新 / 开战后面还有操作");
                switch ((string)o["op"])
                {
                    case "buy":
                    {
                        var s = g.shop[(int)o["slot"] - 1];
                        if (s.sold || s.id != (int)o["id"] || s.price > g.coin)
                            throw new Exception("买错了");
                        s.sold = true;
                        s.locked = false;
                        g.coin -= s.price;
                        real[(long)o["as"]] = f.next;
                        f.items.Add(new long[] { f.next++, Game.Type(s.id), s.id, 0 });
                        break;
                    }
                    case "sell":
                    {
                        long id = R((long)o["inven"]);
                        if (f.deck.Any(x => x[0] == id))
                            throw new Exception("卖的还在阵上");
                        var m = f.items.First(x => x[0] == id);
                        f.items.Remove(m);
                        g.coin += Game.SellPrice((int)m[2]);
                        break;
                    }
                    case "upgrade":
                    {
                        var m = f.items.First(x => x[0] == R((long)o["inven"]));
                        int c = Game.UpPrice((int)m[2], (int)m[3]);
                        if (c != (int)o["price"] || c > g.coin || m[3] >= g.cfg.Own((int)m[2]))
                            throw new Exception("强化不合法");
                        g.coin -= c;
                        m[3]++;
                        break;
                    }
                    case "lock":
                        g.shop[(int)o["slot"] - 1].locked = (bool)o["on"];
                        break;
                    case "deck":
                        f.deck = o["deck"].AsArray().Select(x => new long[] { R((long)x[0]), (long)x[1], (long)x[2] }).ToList();
                        CheckDeck(f, f.deck);
                        break;
                    case "refresh":
                    case "battle":
                    case "giveup":
                        end = true;
                        break;
                    default:
                        throw new Exception("没见过的操作");
                }
                if (o["coin"] != null && (string)o["op"] != "refresh" && (int)o["coin"] != g.coin)
                    throw new Exception("金币对不上 " + Game.Text(o) + " 实际 " + g.coin);
            }
            if (!end)
                throw new Exception("没有以刷新或开战结尾");
            var b = new Game.Build();
            var by = f.items.ToDictionary(x => x[0]);
            foreach (var x in f.deck)
                if (by[x[0]][1] == 0)
                    b.tiles.Add(
                        new Game.Piece
                        {
                            id = (int)by[x[0]][2],
                            pos = (int)x[1],
                            rot = (int)x[2],
                        }
                    );
            foreach (var x in f.deck)
                if (by[x[0]][1] == 1)
                    b.units.Add(
                        new Game.Piece
                        {
                            id = (int)by[x[0]][2],
                            lv = (int)by[x[0]][3],
                            pos = (int)x[1],
                            rot = (int)x[2],
                        }
                    );
            foreach (var x in f.deck)
                if (by[x[0]][1] == 2)
                    b.units.First(u => Game.Cells(u.id, u.pos, u.rot).Contains((int)x[1])).eq.Add((int)by[x[0]][2]);
            if ((string)r["next"] == "giveup")
            {
                Console.WriteLine(
                    "第{0}关 放弃重开，通关率 {1}，预计还要 {2} 秒；共 {3} 步，全部合法",
                    g.s,
                    r["info"]["value"],
                    r["info"]["left"],
                    step
                );
                return 0;
            }
            g.b = b;
            int s0 = g.s,
                l0 = g.life;
            bool bt = (string)r["next"] == "battle";
            Game.Advance(g, new Game.Plan { battle = bt, b = b });
            if (bt)
                Console.WriteLine(
                    "第{0}关 {1} 剩命{2} 角色{3} 金币{4} 预计胜率{5} 用时{6}ms",
                    s0,
                    g.life < l0 ? "败" : "胜",
                    g.life,
                    b.units.Count,
                    g.coin,
                    r["info"]["win"],
                    r["info"]["ms"]
                );
        }
        Console.WriteLine("共 {0} 步，{1}，全部合法", step, g.life > 0 ? "通关" : "止步第" + g.s + "关");
        return 0;
    }

    // 文件每行一场：大关,关,种子|我方物品（类型:id:强化:格子:旋转:所在角色序号 用空格隔开）|胜负 时长 我方血量 我方上限 敌方血量 敌方上限 随机数用量 超时
    public static int Verify(string file)
    {
        var lines = File.ReadAllLines(file);
        int bad = 0;
        var per = new SortedDictionary<int, int[]>();
        var lk = new object();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(
            0,
            lines.Length,
            Game.Par,
            () => new Fight(),
            (i, _, f) =>
            {
                var p = lines[i].Split('|');
                var h = p[0].Split(',').Select(int.Parse).ToArray();
                var tl = new List<Compiler.PT>();
                var un = new List<Compiler.PU>();
                var eq = new List<Compiler.PE>();
                foreach (var q in p[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var z = q.Split(':').Select(int.Parse).ToArray();
                    if (z[0] == 0)
                        tl.Add(
                            new Compiler.PT
                            {
                                id = z[1],
                                pos = z[3],
                                rot = z[4],
                            }
                        );
                    else if (z[0] == 1)
                        un.Add(
                            new Compiler.PU
                            {
                                id = z[1],
                                lv = z[2],
                                pos = z[3],
                                rot = z[4],
                            }
                        );
                    else
                        eq.Add(
                            new Compiler.PE
                            {
                                id = z[1],
                                host = z[5],
                                pos = z[3],
                            }
                        );
                }
                f.Run(
                    Compiler.Compile(tl.ToArray(), un.ToArray(), eq.ToArray()),
                    Brain.foe[h[0]][h[1]],
                    Brain.hb[h[0]][h[1]],
                    Brain.hr[h[0]][h[1]],
                    new RandomStream(h[2])
                );
                string r = string.Join(" ", f.win ? 1 : 0, f.ticks, f.hpB, f.maxB, f.hpR, f.maxR, f.RngUsed, f.timeout ? 1 : 0);
                lock (lk)
                {
                    if (!per.TryGetValue(h[0], out var c))
                        per[h[0]] = c = new int[2];
                    c[0]++;
                    if (r != p[2])
                    {
                        c[1]++;
                        if (++bad <= 5)
                            Console.WriteLine("第 " + (i + 1) + " 行不一致：应为 " + p[2] + "，算出 " + r);
                    }
                }
                return f;
            },
            _ => { }
        );
        foreach (var x in per)
            Console.WriteLine("第 " + x.Key + " 组：" + x.Value[0] + " 场，不一致 " + x.Value[1]);
        Console.WriteLine("共 " + lines.Length + " 场，不一致 " + bad + "，" + sw.ElapsedMilliseconds + " 毫秒");
        return bad == 0 ? 0 : 1;
    }
}
