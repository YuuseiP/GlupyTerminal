using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SoulDecide;

// 「预演 + 贪心」打法：每样买得起的东西都试着放进阵容，各打几场，挑性价比最高的。不需要网络文件
public static partial class Game
{
    public static long battles;
    const int StreamCache = 400; // 随机数流最多缓存几条，一条约 160 KB
    static readonly ConcurrentDictionary<int, RandomStream> strm = new ConcurrentDictionary<int, RandomStream>();

    // 打一场，返回 0～1 的得分：赢了 0.6，其余看双方剩余血量
    static double One(Build b, int g, int s, int seed, out bool win)
    {
        if (!strm.TryGetValue(seed, out var q))
        {
            if (strm.Count > StreamCache)
                strm.Clear();
            q = strm.GetOrAdd(seed, z => new RandomStream(z));
        }
        var t = envF.Value;
        t.Run(Comp(b), Brain.foe[g][s], Brain.hb[g][s], Brain.hr[g][s], q);
        Interlocked.Increment(ref battles);
        win = t.win && !t.timeout;
        double mm = (double)Math.Max(0, t.hpB) / Math.Max(1, t.maxB) - (double)Math.Max(0, t.hpR) / Math.Max(1, t.maxR);
        return (win ? 0.6 : 0) + 0.4 * (0.5 + 0.5 * mm);
    }

    // 局面价值：当前关 + 两关后 + 五关后
    static double V(Build b, int g, int s, int n, int max, int sd)
    {
        double v = 0;
        int[] st = { s, Math.Min(max, s + 2), Math.Min(max, s + 5) };
        double[] w = { 0.5, 0.3, 0.2 };
        bool q;
        for (int k = 0; k < 3; k++)
        for (int i = 0; i < n; i++)
            v += w[k] / n * One(b, g, st[k], sd + i * 977 + k * 31, out q);
        return v;
    }

    static List<Build> With(Build b, int id, int lv, int cap, Random rng)
    {
        bool tile = Tables.Items[id].ItemType == 0;
        var ps = Places(b, id, lv);
        var r = new List<(double, Build)>();
        foreach (var p in ps)
        {
            var n = b.C();
            if (tile)
            {
                n.tiles.Add(p);
                double near = 0;
                foreach (var c in Cells(p.id, p.pos, p.rot))
                {
                    near -= Math.Abs(c % 7 - 3) + Math.Abs(c / 7 - 3);
                }
                r.Add((near + rng.NextDouble(), n));
            }
            else
            {
                n.units.Add(p);
                double a = n.units.Sum(x => (double)Act(n, x));
                r.Add((a + rng.NextDouble(), n));
            }
        }
        return r.OrderByDescending(x => x.Item1).Take(cap).Select(x => x.Item2).ToList();
    }

    static (Build, double) Best(List<Build> c, int g, int s, int max, int sd, int n1 = 2, int n2 = 8, int keep = 4)
    {
        if (c.Count == 0)
            return (null, -1);
        var v = new double[c.Count];
        Parallel.For(0, c.Count, Par, i => v[i] = V(c[i], g, s, n1, max, sd));
        var top = Enumerable.Range(0, c.Count).OrderByDescending(i => v[i]).Take(keep).ToArray();
        var w = new double[top.Length];
        Parallel.For(0, top.Length, Par, i => w[i] = V(c[top[i]], g, s, n2, max, sd + 5));
        int k = Array.IndexOf(w, w.Max());
        return (c[top[k]], w[k]);
    }

    // 只看面板的粗略强度
    static double Formula(int id, int lv)
    {
        var i = Tables.Items[id];
        var u = Tables.Units[(id, lv + 1)];
        double d = 0;
        if (u.CoolTime > 0)
        {
            d = (u.MinDamage + u.MaxDamage) / 2.0 * Math.Min(100, u.HitRate) / 100.0 / (u.CoolTime / 1000.0);
            double st = u.UseStamina / 1000.0 / (u.CoolTime / 1000.0);
            d = Math.Max(0, d - st * 0.15);
            d += u.MaxDamage == 0 ? 3.0 / (u.CoolTime / 1000.0) * (1 + i.ItemGrade * 0.6) : 0;
        }
        else
            d = 1 + i.ItemGrade * 0.8;
        return d * (1 + 0.12 * u.Effects.Length) * (1 + 0.1 * lv) / Math.Sqrt(i.X.Length);
    }

    static Plan PolicySim(State g0)
    {
        var g = g0.C();
        var rng = new Random(Mix(g.seed, g.s, g.tries, g.rolls, 5));
        int sd = 1000 + Mix(g.seed) % 100000 + g.s * 100,
            max = g.max;
        var pl = new Plan();
        var b = g.b;
        var shop = g.shop;
        int coin = g.coin;
        double cur = V(b, g.g, g.s, 8, max, sd);
        while (true)
        {
            double bg = 0;
            Action act = null;
            foreach (var o in shop)
            {
                if (o.sold || o.price > coin)
                    continue;
                var it = Tables.Items[o.id];
                double gain;
                Build nb;
                var gone = new List<Piece>();
                if (it.ItemType == 0)
                {
                    var c = With(b, o.id, 0, 10, rng);
                    if (c.Count == 0)
                        continue;
                    var r = Best(c, g.g, g.s, max, sd, 2, 6, 2);
                    int cells = it.X.Length;
                    gain = r.Item2 - cur + 0.012 * cells * Math.Max(0.15, 1 - Free(b) / 6.0);
                    nb = r.Item1;
                }
                else if (it.ItemType == 1)
                {
                    var c = With(b, o.id, 0, 28, rng);
                    var rm = new Dictionary<Build, Piece>();
                    foreach (var x in b.units.OrderBy(x => Formula(x.id, x.lv)).Take(c.Count == 0 ? 5 : 2))
                    {
                        var n = b.C();
                        n.units.RemoveAt(b.units.IndexOf(x));
                        foreach (var y in With(n, o.id, 0, 6, rng))
                        {
                            c.Add(y);
                            rm[y] = x;
                        }
                    }
                    if (c.Count == 0)
                        continue;
                    var r = Best(c, g.g, g.s, max, sd);
                    gain = r.Item2 - cur;
                    nb = r.Item1;
                    if (rm.TryGetValue(nb, out var z))
                        gone.Add(z);
                }
                else
                {
                    var c = new List<Build>();
                    for (int i = 0; i < b.units.Count; i++)
                    {
                        if (b.units[i].eq.Count >= Socks(b.units[i].id))
                            continue;
                        var n = b.C();
                        n.units[i].eq.Add(o.id);
                        c.Add(n);
                    }
                    if (c.Count == 0)
                        continue;
                    var r = Best(c, g.g, g.s, max, sd);
                    gain = r.Item2 - cur;
                    nb = r.Item1;
                }
                double rate = gain / Math.Pow(o.price, 0.5);
                if (gain > 0.012 && rate > bg)
                {
                    bg = rate;
                    var oo = o;
                    var bb = nb;
                    act = () =>
                    {
                        b = bb;
                        pl.ops.Add(
                            new Op(BUY)
                            {
                                slot = oo.slot,
                                id = oo.id,
                                coin = oo.price,
                            }
                        );
                        coin -= oo.price;
                        oo.sold = true;
                        foreach (var z in gone)
                        {
                            pl.ops.Add(
                                new Op(SELL)
                                {
                                    id = z.id,
                                    lv = z.lv,
                                    coin = SellPrice(z.id),
                                }
                            );
                            coin += SellPrice(z.id);
                        }
                    };
                }
            }
            {
                var c = new List<Build>();
                var ix = new List<int>();
                for (int i = 0; i < b.units.Count; i++)
                {
                    var x = b.units[i];
                    if (x.lv >= Math.Min(5, g.cfg.Own(x.id)))
                        continue;
                    if (UpPrice(x.id, x.lv) > coin)
                        continue;
                    var n = b.C();
                    n.units[i].lv++;
                    c.Add(n);
                    ix.Add(i);
                }
                if (c.Count > 0)
                {
                    var v = new double[c.Count];
                    Parallel.For(0, c.Count, Par, i => v[i] = V(c[i], g.g, g.s, 8, max, sd));
                    for (int i = 0; i < c.Count; i++)
                    {
                        var x = b.units[ix[i]];
                        int p = UpPrice(x.id, x.lv);
                        double gain = v[i] - cur,
                            rate = gain / Math.Pow(p, 0.5);
                        if (gain > 0.010 && rate > bg)
                        {
                            bg = rate;
                            var bb = c[i];
                            act = () =>
                            {
                                b = bb;
                                coin -= p;
                                pl.ops.Add(
                                    new Op(UPGRADE)
                                    {
                                        id = x.id,
                                        lv = x.lv,
                                        coin = p,
                                    }
                                );
                            };
                        }
                    }
                }
            }
            if (act == null)
                break;
            act();
            cur = V(b, g.g, g.s, 8, max, sd);
        }
        if (g.rolls < 25 && coin >= g.RefreshCost + 3)
        {
            pl.b = b;
            pl.value = cur;
            return pl;
        }
        for (int it = 0; it < 12; it++)
        {
            var c = new List<Build>();
            for (int k = 0; k < 32; k++)
            {
                var n = b.C();
                if (n.units.Count == 0)
                    break;
                int i = rng.Next(n.units.Count);
                var x = n.units[i];
                n.units.RemoveAt(i);
                Piece y = null;
                if (n.units.Count > 0 && rng.Next(2) == 0)
                {
                    int j = rng.Next(n.units.Count);
                    y = n.units[j];
                    n.units.RemoveAt(j);
                }
                var p = Places(n, x.id, x.lv);
                if (p.Count == 0)
                    continue;
                var q = p[rng.Next(p.Count)];
                q.eq = x.eq;
                n.units.Add(q);
                if (y != null)
                {
                    p = Places(n, y.id, y.lv);
                    if (p.Count == 0)
                        continue;
                    q = p[rng.Next(p.Count)];
                    q.eq = y.eq;
                    n.units.Add(q);
                }
                c.Add(n);
            }
            var r = Best(c, g.g, g.s, max, sd + it, 2, 8, 4);
            double cc = V(b, g.g, g.s, 8, max, sd + it + 5);
            if (r.Item1 != null && r.Item2 > cc + 0.004)
                b = r.Item1;
        }
        pl.b = b;
        pl.battle = true;
        pl.value = V(b, g.g, g.s, 8, max, sd + 50);
        return pl;
    }
}
