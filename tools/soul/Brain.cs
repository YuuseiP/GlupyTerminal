using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace SoulDecide;

// 学习型打法：用快速引擎把当前阵容和剩下每一关各打几场当特征，打分网络估计最终通关概率，再选让它最高的操作
public sealed class Net
{
    public int[] dim;
    public float[][] w,
        bias;
    public float[] mean,
        std;

    // 文件开头是负数 -k 时，后面连着 k 个网络，一起用：取平均，意见不一致时往低估
    public Net[] all;
    public float pess = 0.5f;

    public static Net Load(string f)
    {
        using var r = new BinaryReader(File.OpenRead(f));
        int L = r.ReadInt32();
        if (L > 0)
            return One(r, L);
        var l = new Net[-L];
        for (int i = 0; i < l.Length; i++)
            l[i] = One(r, r.ReadInt32());
        return new Net { all = l, dim = l[0].dim };
    }

    static Net One(BinaryReader r, int L)
    {
        var n = new Net { dim = new int[L + 1] };
        for (int i = 0; i <= L; i++)
            n.dim[i] = r.ReadInt32();
        float[] R(int k)
        {
            var a = new float[k];
            for (int i = 0; i < k; i++)
                a[i] = r.ReadSingle();
            return a;
        }
        n.mean = R(n.dim[0]);
        n.std = R(n.dim[0]);
        n.w = new float[L][];
        n.bias = new float[L][];
        for (int i = 0; i < L; i++)
        {
            n.w[i] = R(n.dim[i] * n.dim[i + 1]);
            n.bias[i] = R(n.dim[i + 1]);
        }
        return n;
    }

    [ThreadStatic]
    static float[] a,
        b;

    public float Run(float[] x, out float t)
    {
        if (all != null)
        {
            float m = 0,
                q = 0,
                tt = 0;
            foreach (var n in all)
            {
                float z = n.Run(x, out float u);
                m += z;
                q += z * z;
                tt += u;
            }
            m /= all.Length;
            t = tt / all.Length;
            return m - pess * (float)Math.Sqrt(Math.Max(0, q / all.Length - m * m));
        }
        float v = Run(x);
        t = dim[^1] > 2 ? Math.Max(0, a[2]) : 0;
        return v;
    }

    // 输出 logit；隐藏层用 ReLU
    public float Run(float[] x)
    {
        a ??= new float[1024];
        b ??= new float[1024];
        for (int i = 0; i < dim[0]; i++)
            a[i] = (x[i] - mean[i]) / std[i];
        int W = Vector<float>.Count;
        for (int l = 0; l < w.Length; l++)
        {
            int ni = dim[l],
                no = dim[l + 1];
            var ww = w[l];
            for (int o = 0; o < no; o++)
            {
                var v = Vector<float>.Zero;
                int k = 0,
                    off = o * ni;
                for (; k + W <= ni; k += W)
                    v += new Vector<float>(ww, off + k) * new Vector<float>(a, k);
                float s = Vector.Dot(v, Vector<float>.One) + bias[l][o];
                for (; k < ni; k++)
                    s += ww[off + k] * a[k];
                b[o] = l < w.Length - 1 && s < 0 ? 0 : s;
            }
            var z = a;
            a = b;
            b = z;
        }
        return a[0];
    }
}

public sealed class Features
{
    public float[] win = new float[16],
        mar = new float[16],
        tk = new float[16];
    public int s,
        max,
        nu,
        cells,
        free,
        inv,
        lv,
        eq,
        bag;
    public float fit;
    public Team sd;
    public int upN,
        upCost,
        upMin;
    public int grp;
    public float tp,
        ep,
        disc,
        retry;
    public float[] cw = new float[16],
        cm = new float[16];
    public float[] lack = new float[16],
        owe = new float[16];
    public float nom,
        topLack,
        avg,
        some;
} // lack 没付得起的耐力占比，owe 每秒应付耐力，nom 名义消耗（耐力 ÷ 冷却之和），topLack 全升满后末关的 lack

public sealed class Brain
{
    public Net net;

    // 网络输入维度达到 126 才用新布局（第 16～20 组有自己的位置）；更小的旧网络仍按旧布局
    public bool NL => net == null || net.dim[0] >= 126;
    public bool par;
    public Random rng = new Random(1);
    public int near = 4,
        far = 2,
        placeK = 14,
        fullK = 3,
        layIters = 60,
        beam = 1,
        arr = 0,
        sell = 0,
        swap = 0,
        swapTry = 2,
        lanes = 1;
    public float pess = -1; // lanes 站位调整每批同时试几个（多线程时设成线程数；改它会改变结果，所以评测和接口用同一个值）
    public float lockEps = -1,
        lam = 0,
        gu = 0,
        m2 = -9,
        m3 = -9,
        p3 = 1;
    public int cheap = 0,
        keep = 0,
        life3 = 5;
    public bool canQuit = true; // lam 选操作时每秒折多少通关率；gu 放弃的门槛：通关率 < gu × 预计剩余秒数就重开

    // 刷新规则（写在网络外面）：cheap=1 每关先把 1 金币的刷新用完再开战，刷完至少留 keep 金币；2 金币的要比开战高 m2 才刷；3 金币以上的要高 m3、这关胜率不到 p3、剩命不超过 life3 才刷。最后一关不受限
    // beam 同时保留几套候选；arr 按长期价值重排站位的次数；sell 允许单独卖出；swap 每件商品多看几个「卖掉一个旧的、其他人挪开让位」的摆法；lockEps>=0 时考虑锁定
    public Brain Set(string t)
    {
        foreach (var q in t.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var z = q.Split('=');
            SetOne(z[0], float.Parse(z[1], System.Globalization.CultureInfo.InvariantCulture));
        }
        return this;
    }

    void SetOne(string k, float v)
    {
        switch (k)
        {
            case "near":
                near = (int)v;
                break;
            case "far":
                far = (int)v;
                break;
            case "placeK":
                placeK = (int)v;
                break;
            case "fullK":
                fullK = (int)v;
                break;
            case "layIters":
                layIters = (int)v;
                break;
            case "beam":
                beam = (int)v;
                break;
            case "arr":
                arr = (int)v;
                break;
            case "sell":
                sell = (int)v;
                break;
            case "swap":
                swap = (int)v;
                break;
            case "swapTry":
                swapTry = (int)v;
                break;
            case "lanes":
                lanes = (int)v;
                break;
            case "cheap":
                cheap = (int)v;
                break;
            case "keep":
                keep = (int)v;
                break;
            case "life3":
                life3 = (int)v;
                break;
            case "hKeep":
                hKeep = (int)v;
                break;
            case "hRoll":
                hRoll = (int)v;
                break;
            case "pess":
                pess = v;
                break;
            case "lockEps":
                lockEps = v;
                break;
            case "lam":
                lam = v;
                break;
            case "gu":
                gu = v;
                break;
            case "m2":
                m2 = v;
                break;
            case "m3":
                m3 = v;
                break;
            case "p3":
                p3 = v;
                break;
            case "hDecay":
                hDecay = v;
                break;
            case "hLast":
                hLast = v;
                break;
            case "hCoin":
                hCoin = v;
                break;
            default:
                throw new Exception("没有参数 " + k);
        }
    }

    public float hDecay = 0.7f,
        hLast = 0.5f,
        hCoin = 0.002f;
    public int hKeep = 3,
        hRoll = 15;
    public static Team[][] foe;
    public static int[][] hb,
        hr;
    public static RandomStream[] SS;
    public static int[] maxS;
    readonly Fight f0 = new Fight();
    static readonly ThreadLocal<Fight> tf = new ThreadLocal<Fight>(() => new Fight());
    public static long fights;

    public static void Init()
    {
        if (foe != null)
            return;
        Compiler.Init();
        int G = Tables.Stages.Max(x => x.Group) + 1;
        maxS = new int[G];
        foe = new Team[G][];
        hb = new int[G][];
        hr = new int[G][];
        foreach (var g in Tables.Stages.GroupBy(x => x.Group))
        {
            int m = g.Max(x => x.Id);
            maxS[g.Key] = m;
            foe[g.Key] = new Team[m + 1];
            hb[g.Key] = new int[m + 1];
            hr[g.Key] = new int[m + 1];
            foreach (var s in g)
            {
                foe[g.Key][s.Id] = Game.FoeSide(s);
                hb[g.Key][s.Id] = s.Health;
                hr[g.Key][s.Id] = s.EnemyHealth > 0 ? s.EnemyHealth : s.Health;
            }
        }
        SS = Enumerable.Range(0, 256).Select(i => new RandomStream(i * 104729 + 17)).ToArray();
        InitShapes();
    }

    void For(int n, Action<int, Fight> act)
    {
        if (par && n > 1)
            Parallel.For(0, n, Game.Par, i => act(i, tf.Value));
        else
            for (int i = 0; i < n; i++)
                act(i, f0);
    }

    // 一场：返回血量差 -1～1
    public static float One(Fight f, Team b, int g, int s, int sd, out bool win)
    {
        win = f.Run(b, foe[g][s], hb[g][s], hr[g][s], SS[sd & 255]);
        Interlocked.Increment(ref fights);
        return (float)Math.Max(0, f.hpB) / Math.Max(1, f.maxB) - (float)Math.Max(0, f.hpR) / Math.Max(1, f.maxR);
    }

    // ---- 形状 ----
    static ulong[][] shapes;
    static double[] shapeW; // 出售角色的不同形状（每种 4 旋转 × 49 位置的可行掩码）和占比，用来算「空位还能放下多少种角色」

    static void InitShapes()
    {
        var d = new Dictionary<string, (HashSet<ulong>, int)>();
        foreach (int id in Game.unitIds)
        {
            var l = new HashSet<ulong>();
            for (int r = 0; r < 4; r++)
                foreach (var m in Compiler.mask[Compiler.idx[id] * 4 + r])
                    if (m != 0)
                        l.Add(m);
            string k = string.Join(",", l.OrderBy(x => x).Take(3)) + "/" + l.Count;
            d[k] = d.TryGetValue(k, out var v) ? (v.Item1, v.Item2 + 1) : (l, 1);
        }
        shapes = d.Values.Select(x => x.Item1.ToArray()).ToArray();
        shapeW = d.Values.Select(x => (double)x.Item2 / Game.unitIds.Length).ToArray();
    }

    static float Fit(ulong free)
    {
        double r = 0;
        ulong no = ~free;
        for (int i = 0; i < shapes.Length; i++)
        {
            foreach (var m in shapes[i])
                if ((m & no) == 0)
                {
                    r += shapeW[i];
                    break;
                }
        }
        return (float)r;
    }

    public static ulong TM(Game.Build b)
    {
        ulong m = 0;
        foreach (var x in b.tiles)
            m |= Compiler.mask[Compiler.idx[x.id] * 4 + x.rot][x.pos];
        return m;
    }

    public static ulong UM(Game.Build b)
    {
        ulong m = 0;
        foreach (var x in b.units)
            m |= Compiler.mask[Compiler.idx[x.id] * 4 + x.rot][x.pos];
        return m;
    }

    static ulong MK(Game.Piece x) => Compiler.mask[Compiler.idx[x.id] * 4 + x.rot][x.pos];

    static Features Stat(Game.Build b, Game.State g)
    {
        var o = new Features
        {
            grp = g.g,
            s = g.s,
            max = g.max,
            nu = b.units.Count,
        };
        ulong t = TM(b),
            u = UM(b);
        o.cells = BitOperations.PopCount(t);
        o.free = o.cells - BitOperations.PopCount(u);
        o.fit = Fit(t & ~u);
        foreach (var x in b.units)
        {
            o.inv += Tables.Items[x.id].ItemPrice;
            for (int l = 0; l < x.lv; l++)
                o.inv += Game.UpPrice(x.id, l);
            o.lv += x.lv;
            o.eq += x.eq.Count;
        }
        for (int i = 0; i < b.units.Count; i++)
        {
            var q = Tables.Units[(b.units[i].id, b.units[i].lv + 1)];
            if (q.CoolTime > 0)
                o.nom += (float)q.UseStamina / q.CoolTime;
        }
        foreach (var x in g.bag)
            o.bag += Game.SellPrice(x.id);
        o.upMin = 99;
        foreach (var x in b.units)
        {
            int cap = Math.Min(5, g.cfg.Own(x.id));
            if (x.lv < cap)
                o.upMin = Math.Min(o.upMin, Game.UpPrice(x.id, x.lv));
            for (int l = x.lv; l < cap; l++)
            {
                o.upN++;
                o.upCost += Game.UpPrice(x.id, l);
            }
        }
        (o.tp, o.ep) = Game.ShopMix(g);
        o.disc = (float)g.cfg.disc;
        o.retry = g.cfg.retrySame ? 1 : 0;
        (o.avg, o.some) = g.cfg.Depth();
        return o;
    }

    // 一批阵容同时算特征：剩下每一关各打几场
    public Features[] Feat(IList<Game.Build> l, Game.State g)
    {
        var r = new Features[l.Count];
        For(l.Count, (i, f) => r[i] = Feat1(f, l[i], g, near, far, 0));
        return r;
    }

    Features Feat1(Fight f, Game.Build b, Game.State g, int nr, int fr, int sh)
    {
        var o = Stat(b, g);
        o.sd = Game.Comp(b);
        for (int s = g.s; s <= g.max; s++)
        {
            int n = s <= g.s + 1 ? nr : fr;
            float w = 0,
                m = 0,
                t = 0,
                ow = 0,
                la = 0,
                sec = 0;
            for (int k = 0; k < n; k++)
            {
                m += One(f, o.sd, g.g, s, s * 8 + k + sh, out var q);
                if (q)
                    w++;
                t += q ? f.ticks : -f.ticks;
                ow += f.owe[0];
                la += f.lack[0];
                sec += f.ticks * 0.01f;
            }
            o.lack[s] = ow > 0 ? la / ow : 0;
            o.owe[s] = sec > 0 ? ow / sec : 0;
            o.win[s] = w / n;
            o.mar[s] = m / n;
            o.tk[s] = t / n / 3000f;
        }
        // 上限：现有角色全部升满以后能打成什么样
        Team top = o.sd;
        if (o.upN > 0)
        {
            var z = b.C();
            foreach (var x in z.units)
                x.lv = Math.Max(x.lv, Math.Min(5, g.cfg.Own(x.id)));
            top = Game.Comp(z);
        }
        foreach (int k in new[] { 2, 3, 5, 6, 99 })
        {
            int s = Math.Min(g.max, g.s + k);
            if (o.cm[s] != 0 || o.cw[s] != 0)
                continue;
            if (o.upN == 0)
            {
                o.cw[s] = o.win[s];
                o.cm[s] = o.mar[s];
                if (s == g.max)
                    o.topLack = o.lack[s];
                continue;
            }
            for (int j = 0; j < 2; j++)
            {
                o.cm[s] += One(f, top, g.g, s, s * 8 + j + sh, out var q) * 0.5f;
                if (q)
                    o.cw[s] += 0.5f;
                if (s == g.max && f.owe[0] > 0)
                    o.topLack += f.lack[0] / f.owe[0] * 0.5f;
            }
        }
        return o;
    }

    public const int DIM = 126; // 前 80 第一版；80～103 强化潜力、商店、大关；104～115 耐力收支；116～120 第 1～5 组；102、103 账号整体练度；121～125 第 16～20 组（新布局）。网络输入维度小于 126 时按旧布局：第 16～20 组不另设位置

    // nt = 即将看到的商店第 1 格是不是必出地块：1 是、0 不是
    public static float[] X(Features o, int s, int coin, int life, int rolls, float nt, bool nl = true)
    {
        var x = new float[DIM];
        x[Math.Clamp(life, 1, 5) - 1] = 1;
        x[5] = coin / 20f;
        x[6] = Math.Min(coin, 10) / 10f;
        x[7] = (float)Math.Sqrt(Math.Max(0, coin)) / 5f;
        x[8] = rolls / 10f;
        x[9] = (rolls / 5 + 1) / 5f;
        int R = o.max - s;
        x[10] = R / 15f;
        x[11] = s / 15f;
        x[12] = 1f / (R + 1);
        x[13] = o.nu / 15f;
        x[14] = o.cells / 49f;
        x[15] = o.free / 10f;
        x[16] = o.fit;
        x[17] = o.inv / 150f;
        x[18] = o.lv / 30f;
        x[19] = o.eq / 5f;
        x[20] = o.bag / 20f;
        int p = 21;
        for (int k = 0; k < 10; k++)
        {
            int j = s + k;
            if (j <= o.max)
            {
                x[p] = 1;
                x[p + 1] = o.win[j];
                x[p + 2] = o.mar[j];
                x[p + 3] = o.tk[j];
            }
            p += 4;
        }
        foreach (int j in new[] { o.max, Math.Max(s, o.max - 1), Math.Max(s, o.max - 3) })
        {
            x[p++] = o.win[j];
            x[p++] = o.mar[j];
            x[p++] = o.tk[j];
        }
        float mw = 0,
            mm = 0,
            mn = 9;
        for (int j = s; j <= o.max; j++)
        {
            mw += o.win[j];
            mm += o.mar[j];
            mn = Math.Min(mn, o.mar[j]);
        }
        x[p++] = mw / (R + 1);
        x[p++] = mm / (R + 1);
        x[p++] = mn;
        x[p++] = mw / 15f;
        x[80] = o.upN / 30f;
        x[81] = o.upCost / 100f;
        x[82] = o.upMin >= 99 ? 1.5f : o.upMin / 10f;
        p = 83;
        foreach (int k in new[] { 2, 5, 99 })
        {
            int j = Math.Min(o.max, s + k);
            x[p++] = o.cw[j];
            x[p++] = o.cm[j];
        }
        x[89] = o.tp;
        x[90] = o.ep;
        x[91] = o.disc;
        x[92] = o.retry;
        x[93] = o.nu == 0 ? 0 : o.inv / (float)o.nu / 10f;
        x[94] = o.max / 15f;
        x[95] = nt;
        if (nl && o.grp >= 16)
            x[105 + o.grp] = 1;
        else if (o.grp >= 11)
            x[85 + o.grp] = 1;
        else
        {
            x[101] = 1;
            if (o.grp <= 5)
                x[115 + o.grp] = 1;
        }
        x[102] = o.avg;
        x[103] = o.some;
        x[104] = o.nom / 20f;
        x[105] = Math.Max(0, o.nom - 10) / 10f;
        p = 106;
        foreach (int k in new[] { 0, 1, 2, 5, 99 })
            x[p++] = o.lack[Math.Min(o.max, s + k)];
        float ml = 0;
        for (int j = s; j <= o.max; j++)
            ml += o.lack[j];
        x[111] = ml / (R + 1);
        x[112] = o.owe[s] / 20f;
        x[113] = o.owe[o.max] / 20f;
        x[114] = o.owe[s] * (1 - o.lack[s]) / 20f;
        x[115] = o.topLack;
        return x;
    }

    static float Sig(float z) =>
        z > 30 ? 1
        : z < -30 ? 0
        : 1f / (1f + (float)Math.Exp(-z));

    // 进商店前的价值：最终通关概率
    public float V(Features o, int s, int coin, int life, int rolls, float nt = 0.5f)
    {
        if (life <= 0)
            return 0;
        if (s > o.max)
            return 1;
        if (net != null)
        {
            float q = Sig(net.Run(X(o, s, coin, life, rolls, nt, NL), out float tl));
            return lam > 0 ? q - lam * tl * TU : q;
        }
        float a = 0,
            w = 0;
        for (int j = s; j <= o.max; j++)
        {
            float q = 0.6f * o.win[j] + 0.2f * (1 + o.mar[j]);
            float c = (float)Math.Pow(hDecay, j - s) + (j == o.max ? hLast : 0);
            a += c * q;
            w += c;
        }
        return 0.9f * a / w
            + hCoin * Math.Min(coin, 25)
            + 0.004f * life
            + 0.006f * Math.Min(o.free, 6) * (1 - 0.5f * s / o.max)
            + 0.02f * o.fit;
    }

    // 打完当前关的期望价值
    public const float TU = 600f; // 网络里时间的单位（秒）

    float B(Features o, Game.State g, int coin, float p, Game.Rules c)
    {
        float nt = g.NextTile ? 1 : 0,
            a = V(o, g.s + 1, g.s < g.max ? coin + Game.Inc(g.g, g.s + 1) : coin, g.life, 0, nt);
        float b = V(o, g.s, coin + Tables.RetryIncome, g.life - 1, 0, nt);
        return p * a + (1 - p) * b - (lam > 0 ? lam * (Game.Cost.Load + 25f) : 0);
    }

    // 做完购买以后的价值：继续刷新或开战，取高的
    float W(Features o, Game.State g, int coin, out bool battle)
    {
        if (net == null)
        {
            int c0 = g.RefreshCost;
            battle = !(g.rolls < hRoll && coin >= c0 + hKeep);
            return V(o, g.s, coin, g.life, g.rolls);
        }
        float b = B(o, g, coin, o.win[g.s], g.cfg);
        battle = true;
        int c = g.RefreshCost;
        if (coin >= c && g.rolls < 40)
        {
            float r = V(o, g.s, coin - c, g.life, g.rolls + 1, g.NextTile ? 1 : 0) - (lam > 0 ? lam * (Game.Cost.Op + Game.Cost.Ask) : 0);
            if (r > b)
            {
                battle = false;
                return r;
            }
        }
        return b;
    }

    // 买完以后按刷新规则改一次「刷新还是开战」
    void Rule(Game.State g, Cand cur)
    {
        int c = g.RefreshCost;
        if (g.s >= g.max || cur.coin < c)
            return;
        if (c == 1)
        {
            if (cheap > 0 && cur.coin - c >= keep)
                cur.battle = false;
            return;
        }
        if (cur.battle)
            return;
        float up = V(cur.f, g.s, cur.coin - c, g.life, g.rolls + 1, g.NextTile ? 1 : 0) - B(cur.f, g, cur.coin, cur.f.win[g.s], g.cfg);
        if (c == 2 ? up < m2 : up < m3 || cur.f.win[g.s] > p3 || g.life > life3)
            cur.battle = true;
    }

    // ---- 候选 ----
    public static List<Game.Piece> Spots(int id, int lv, ulong ok)
    {
        var l = new List<Game.Piece>();
        int n = Compiler.idx[id] * 4;
        ulong no = ~ok;
        var seen = new HashSet<ulong>();
        bool tile = Tables.Items[id].ItemType == 0;
        for (int r = 0; r < 4; r++)
        {
            var m = Compiler.mask[n + r];
            for (int p = 0; p < 49; p++)
                if (m[p] != 0 && (m[p] & no) == 0)
                {
                    if (tile && !seen.Add(m[p]))
                        continue;
                    l.Add(
                        new Game.Piece
                        {
                            id = id,
                            lv = lv,
                            pos = p,
                            rot = r,
                        }
                    );
                }
        }
        return l;
    }

    static ulong Grow(ulong m)
    {
        const ulong all = (1UL << 49) - 1;
        ulong L = 0,
            R = 0;
        for (int y = 0; y < 7; y++)
        {
            L |= 1UL << (y * 7);
            R |= 1UL << (y * 7 + 6);
        }
        return (m | ((m & ~R) << 1) | ((m & ~L) >> 1) | (m << 7) | (m >> 7)) & all;
    }

    // 粗筛：当前、中段、最后几关各一场
    float Quick(Fight f, Team sd, Game.State g)
    {
        float v = 0;
        int s = g.s,
            m = g.max,
            c = 0;
        Span<int> st = stackalloc int[] { s, Math.Min(m, s + 1), Math.Min(m, s + 3), (s + m + 1) / 2, m };
        for (int i = 0; i < 5; i++)
        {
            bool dup = false;
            for (int j = 0; j < i; j++)
                if (st[j] == st[i])
                    dup = true;
            if (dup)
                continue;
            float q = One(f, sd, g.g, st[i], st[i] * 8 + 3, out var w);
            v += (w ? 0.6f : 0) + 0.2f * (1 + q);
            c++;
        }
        return v / c;
    }

    public sealed class Cand
    {
        public Game.Build b;
        public List<Game.Op> ops = new List<Game.Op>();
        public int coin;
        public float q;
        public Features f;
        public float v;
        public bool battle;
        public uint sold;
    }

    List<Game.Build> Place(Game.Build b, int id, int lv, List<int> eq, Game.State g, int keep, out List<int[]> sold)
    { // 放一个角色：直接放、顶掉 1～2 个
        sold = new List<int[]>();
        ulong t = TM(b),
            u = UM(b);
        var all = Spots(id, lv, t);
        var res = new List<(float, Game.Build, int[])>();
        var mk = b.units.Select(MK).ToArray();
        var val = b.units.Select(x => (float)(Tables.Items[x.id].ItemPrice + 2 * x.lv + 3 * x.eq.Count)).ToArray();
        foreach (var p in all)
        {
            ulong m = MK(p);
            var hit = new List<int>();
            if ((m & u) != 0)
                for (int i = 0; i < mk.Length; i++)
                    if ((mk[i] & m) != 0)
                        hit.Add(i);
            if (hit.Count > 2)
                continue;
            res.Add((-hit.Sum(i => val[i]), b, hit.Count == 0 ? Array.Empty<int>() : hit.ToArray()));
            res[^1] = (
                res[^1].Item1,
                new Game.Build
                {
                    tiles = b.tiles,
                    units = new List<Game.Piece>(1) { p },
                },
                res[^1].Item3
            );
        }
        if (res.Count == 0)
            return new List<Game.Build>();
        var free = res.Where(x => x.Item3.Length == 0).ToList();
        var swap = res.Where(x => x.Item3.Length > 0)
            .OrderByDescending(x => x.Item1 + rng.NextDouble() * 2)
            .Take(free.Count == 0 ? keep * 2 : keep)
            .ToList();
        if (free.Count > keep * 2)
            free = free.OrderBy(x => rng.Next()).Take(keep * 2).ToList();
        var outl = new List<(float, Game.Build, int[])>();
        foreach (var x in free.Concat(swap))
        {
            var n = b.C();
            foreach (int i in x.Item3.OrderByDescending(z => z))
                n.units.RemoveAt(i);
            var p = x.Item2.units[0];
            if (eq != null)
                p.eq = new List<int>(eq);
            n.units.Add(p);
            var sd = Game.Comp(n);
            int a = 0;
            foreach (var z in sd.act)
                a += z;
            outl.Add((a + x.Item1 * 0.25f + (float)rng.NextDouble(), n, x.Item3));
        }
        outl = outl.OrderByDescending(x => x.Item1).Take(keep).ToList();
        sold = outl.Select(x => x.Item3).ToList();
        return outl.Select(x => x.Item2).ToList();
    }

    static Game.Op SellOp(int id, int lv) =>
        new Game.Op(Game.SELL)
        {
            id = id,
            lv = lv,
            coin = Game.SellPrice(id),
        };

    IEnumerable<Cand> Buys(Cand cur, Game.State g, Game.Offer[] shop)
    {
        foreach (var o in shop)
        {
            if (o.sold || (cur.sold >> o.slot & 1) != 0)
                continue;
            uint sm = cur.sold | 1u << o.slot;
            var buy = new Game.Op(Game.BUY)
            {
                slot = o.slot,
                id = o.id,
                coin = o.price,
            };
            int ty = Tables.Items[o.id].ItemType;
            if (ty == 0)
            {
                if (o.price > cur.coin)
                    continue;
                ulong t = TM(cur.b);
                if (BitOperations.PopCount(t) > 44)
                    continue;
                ulong nb = Grow(t);
                var l = Spots(o.id, 0, ~t)
                    .Where(p => (MK(p) & nb) != 0 || t == 0)
                    .Select(p =>
                    {
                        ulong m = MK(p),
                            a = t | m;
                        float q = 0;
                        foreach (int c in Compiler.cells[Compiler.idx[p.id] * 4 + p.rot][p.pos])
                            q -= 0.15f * (Math.Abs(c % 7 - 3) + Math.Abs(c / 7 - 3));
                        q -= 0.25f * BitOperations.PopCount(Grow(a) & ~a);
                        q += 6 * Fit(a & ~UM(cur.b));
                        return (q + (float)rng.NextDouble() * 0.3f, p);
                    })
                    .OrderByDescending(x => x.Item1)
                    .Take(6);
                foreach (var (q, p) in l)
                {
                    var n = cur.b.C();
                    n.tiles.Add(p);
                    yield return new Cand
                    {
                        b = n,
                        ops = new List<Game.Op>(cur.ops) { buy },
                        coin = cur.coin - o.price,
                        sold = sm,
                    };
                }
            }
            else if (ty == 1)
            {
                var l = Place(cur.b, o.id, 0, null, g, placeK, out var sold);
                for (int i = 0; i < l.Count; i++)
                {
                    var c = new Cand
                    {
                        b = l[i],
                        ops = new List<Game.Op>(cur.ops),
                        coin = cur.coin,
                        sold = sm,
                    };
                    foreach (int k in sold[i])
                    {
                        var x = cur.b.units[k];
                        c.ops.Add(SellOp(x.id, x.lv));
                        c.coin += Game.SellPrice(x.id);
                        foreach (int e in x.eq)
                        {
                            c.ops.Add(SellOp(e, 0));
                            c.coin += Game.SellPrice(e);
                        }
                    }
                    if (c.coin < o.price)
                        continue;
                    c.ops.Add(buy);
                    c.coin -= o.price;
                    yield return c;
                }
            }
            else
            {
                if (o.price > cur.coin)
                    continue;
                for (int i = 0; i < cur.b.units.Count; i++)
                {
                    var x = cur.b.units[i];
                    if (x.eq.Count >= Game.Socks(x.id))
                        continue;
                    var n = cur.b.C();
                    n.units[i].eq.Add(o.id);
                    yield return new Cand
                    {
                        b = n,
                        ops = new List<Game.Op>(cur.ops) { buy },
                        coin = cur.coin - o.price,
                        sold = sm,
                    };
                }
            }
        }
    }

    // 换人：卖掉任意一个旧角色（或不卖），拿起几个人重新放，给新角色腾出位置。Buys 只会顶掉位置重叠的，够不着离得远的弱角色
    IEnumerable<Cand> Swaps(Cand cur, Game.State g, Game.Offer[] shop)
    {
        ulong t = TM(cur.b);
        int free = BitOperations.PopCount(t & ~UM(cur.b));
        foreach (var o in shop)
        {
            if (o.sold || (cur.sold >> o.slot & 1) != 0 || Tables.Items[o.id].ItemType != 1)
                continue;
            int size = Tables.Items[o.id].X.Length;
            for (int k = -1; k < cur.b.units.Count; k++)
            {
                var x = k < 0 ? null : cur.b.units[k];
                int coin = cur.coin + (x == null ? 0 : Game.SellPrice(x.id));
                if (free + (x == null ? 0 : Tables.Items[x.id].X.Length) < size)
                    continue;
                var eq = new List<int>();
                var ops = new List<Game.Op>(cur.ops);
                if (x != null)
                {
                    ops.Add(SellOp(x.id, x.lv));
                    foreach (int e in x.eq)
                        if (eq.Count < Game.Socks(o.id))
                            eq.Add(e);
                        else
                        {
                            ops.Add(SellOp(e, 0));
                            coin += Game.SellPrice(e);
                        }
                }
                if (coin < o.price)
                    continue;
                ops.Add(
                    new Game.Op(Game.BUY)
                    {
                        slot = o.slot,
                        id = o.id,
                        coin = o.price,
                    }
                );
                for (int z = k < 0 ? 1 : 0; z < swapTry; z++)
                {
                    var n = cur.b.C();
                    if (k >= 0)
                        n.units.RemoveAt(k);
                    var up = new List<Game.Piece>
                    {
                        new Game.Piece { id = o.id, eq = new List<int>(eq) },
                    };
                    for (int i = 0; i < z * 2 && n.units.Count > 0; i++)
                    {
                        int j = rng.Next(n.units.Count);
                        up.Add(n.units[j]);
                        n.units.RemoveAt(j);
                    }
                    if (Settle(n, up, t))
                        yield return new Cand
                        {
                            b = n,
                            ops = new List<Game.Op>(ops),
                            coin = coin - o.price,
                            sold = cur.sold | 1u << o.slot,
                        };
                }
            }
        }
    }

    // 把一个新角色塞进阵容，挪开别人也行；最多给 n 种放法
    public List<Game.Build> Put(Game.Build b, int id, int n)
    {
        var r = new List<Game.Build>();
        ulong t = TM(b);
        for (int k = 0; k < n * 3 && r.Count < n; k++)
        {
            var q = b.C();
            var up = new List<Game.Piece> { new Game.Piece { id = id } };
            for (int i = 0; i < k % 5 && q.units.Count > 0; i++)
            {
                int j = rng.Next(q.units.Count);
                up.Add(q.units[j]);
                q.units.RemoveAt(j);
            }
            if (Settle(q, up, t))
                r.Add(q);
        }
        return r;
    }

    IEnumerable<Cand> Ups(Cand cur, Game.State g)
    {
        for (int i = 0; i < cur.b.units.Count; i++)
        {
            var x = cur.b.units[i];
            if (x.lv >= Math.Min(5, g.cfg.Own(x.id)))
                continue;
            int c = Game.UpPrice(x.id, x.lv);
            if (c > cur.coin)
                continue;
            var n = cur.b.C();
            n.units[i].lv++;
            yield return new Cand
            {
                b = n,
                ops = new List<Game.Op>(cur.ops)
                {
                    new Game.Op(Game.UPGRADE)
                    {
                        id = x.id,
                        lv = x.lv,
                        coin = c,
                    },
                },
                coin = cur.coin - c,
                sold = cur.sold,
            };
        }
    }

    IEnumerable<Cand> Sells(Cand cur)
    {
        if (cur.b.units.Count < 3)
            yield break;
        for (int i = 0; i < cur.b.units.Count; i++)
        {
            var x = cur.b.units[i];
            var n = cur.b.C();
            n.units.RemoveAt(i);
            var c = new Cand
            {
                b = n,
                ops = new List<Game.Op>(cur.ops) { SellOp(x.id, x.lv) },
                coin = cur.coin + Game.SellPrice(x.id),
                sold = cur.sold,
            };
            foreach (int e in x.eq)
            {
                c.ops.Add(SellOp(e, 0));
                c.coin += Game.SellPrice(e);
            }
            yield return c;
        }
    }

    void Full(List<Cand> l, Game.State g)
    {
        if (l.Count == 0)
            return;
        var f = Feat(l.Select(x => x.b).ToList(), g);
        for (int i = 0; i < l.Count; i++)
        {
            l[i].f = f[i];
            l[i].v = W(f[i], g, l[i].coin, out l[i].battle);
        }
    }

    void Pre(List<Cand> l, Game.State g)
    {
        For(l.Count, (i, f) => l[i].q = Quick(f, Game.Comp(l[i].b), g));
    }

    // 站位调整：随机挪动 / 交换 / 连地块一起挪，爬山加少量回火
    public Game.Build Arrange(Game.Build b, int iters, Func<Fight, Game.Build, float> score, double temp, out float best)
    {
        var cur = b;
        float cv = 0;
        For(1, (i, f) => cv = score(f, b));
        var bb = b;
        best = cv;
        int batch = Math.Max(1, lanes);
        for (int it = 0; it < iters; it += batch)
        {
            var l = new List<Game.Build>();
            for (int k = 0; k < batch; k++)
            {
                var n = Mutate(cur);
                if (n != null)
                    l.Add(n);
            }
            if (l.Count == 0)
                continue;
            var v = new float[l.Count];
            For(l.Count, (i, f) => v[i] = score(f, l[i]));
            int j = 0;
            for (int i = 1; i < v.Length; i++)
                if (v[i] > v[j])
                    j = i;
            double T0 = temp * (1 - (double)it / iters);
            if (v[j] >= cv || (T0 > 0 && rng.NextDouble() < Math.Exp((v[j] - cv) / T0)))
            {
                cur = l[j];
                cv = v[j];
                if (cv > best)
                {
                    best = cv;
                    bb = cur;
                }
            }
        }
        return bb;
    }

    Game.Build Mutate(Game.Build b)
    {
        if (b.units.Count == 0)
            return null;
        var n = b.C();
        int r = rng.Next(10);
        ulong t = TM(n);
        if (r < 2 && n.tiles.Count > 1)
        { // 挪一块地：上面的角色先拿起来，再找地方放
            int k = rng.Next(n.tiles.Count);
            var old = n.tiles[k];
            ulong om = MK(old);
            n.tiles.RemoveAt(k);
            ulong t2 = t & ~om;
            var sp = Spots(old.id, 0, ~t2).Where(p => (MK(p) & Grow(t2)) != 0).ToList();
            if (sp.Count == 0)
                return null;
            n.tiles.Add(sp[rng.Next(sp.Count)]);
            t2 |= MK(n.tiles[^1]);
            var lift = n.units.Where(x => (MK(x) & ~t2) != 0).ToList();
            foreach (var x in lift)
                n.units.Remove(x);
            return Settle(n, lift, t2) ? n : null;
        }
        if (r < 3)
        {
            var e = n.units.Where(x => x.eq.Count > 0).ToList();
            if (e.Count > 0)
            {
                var a = e[rng.Next(e.Count)];
                int q = a.eq[rng.Next(a.eq.Count)];
                var to = n.units.Where(x => x != a && x.eq.Count < Game.Socks(x.id)).ToList();
                if (to.Count > 0)
                {
                    a.eq.Remove(q);
                    to[rng.Next(to.Count)].eq.Add(q);
                    return n;
                }
            }
        }
        int c =
            r < 6 ? 1
            : r < 9 ? 2
            : 3;
        var up = new List<Game.Piece>();
        for (int i = 0; i < c && n.units.Count > 0; i++)
        {
            int k;
            if (i == 0 || rng.Next(2) == 0)
                k = rng.Next(n.units.Count);
            else
            {
                ulong nb = Grow(MK(up[0]));
                var z = Enumerable.Range(0, n.units.Count).Where(q => (MK(n.units[q]) & nb) != 0).ToList();
                k = z.Count > 0 ? z[rng.Next(z.Count)] : rng.Next(n.units.Count);
            }
            up.Add(n.units[k]);
            n.units.RemoveAt(k);
        }
        return Settle(n, up, t) ? n : null;
    }

    bool Settle(Game.Build n, List<Game.Piece> up, ulong t)
    {
        foreach (var x in up.OrderByDescending(x => Tables.Items[x.id].X.Length + rng.NextDouble()))
        {
            var sp = Spots(x.id, x.lv, t & ~UM(n));
            if (sp.Count == 0)
                return false;
            var p = sp[rng.Next(sp.Count)];
            if (sp.Count > 3 && rng.Next(3) > 0)
            {
                int bs = -1;
                for (int k = 0; k < 4; k++)
                {
                    var q = sp[rng.Next(sp.Count)];
                    n.units.Add(q);
                    int a = 0;
                    foreach (var z in Game.Comp(n).act)
                        a += z;
                    n.units.RemoveAt(n.units.Count - 1);
                    if (a > bs)
                    {
                        bs = a;
                        p = q;
                    }
                }
            }
            p.eq = x.eq;
            n.units.Add(p);
        }
        return true;
    }

    // 一步之内的扩展：买 / 卖 / 强化各试一遍，先粗筛再细算
    List<Cand> Expand(Cand cur, Game.State g, Game.Offer[] shop)
    {
        var all = Buys(cur, g, shop).ToList();
        if (all.Count > 0)
            Pre(all, g);
        var pick = new List<Cand>();
        foreach (var gr in all.GroupBy(c => c.ops.Last(o => o.k == Game.BUY).slot))
        {
            bool tile = Tables.Items[gr.First().ops.Last(o => o.k == Game.BUY).id].ItemType == 0;
            pick.AddRange(tile ? gr.Take(2) : gr.OrderByDescending(c => c.q).Take(fullK));
        }
        pick.AddRange(Ups(cur, g));
        if (swap > 0)
        {
            var sl = Swaps(cur, g, shop).ToList();
            Pre(sl, g);
            foreach (var gr in sl.GroupBy(c => c.ops.Last(o => o.k == Game.BUY).slot))
                pick.AddRange(gr.OrderByDescending(c => c.q).Take(swap));
        }
        if (sell > 0)
        {
            var sl = Sells(cur).ToList();
            Pre(sl, g);
            pick.AddRange(sl.OrderByDescending(c => c.q).Take(sell));
        }
        Full(pick, g);
        return pick;
    }

    static string Key(Cand c)
    {
        var k = c.b.units.Select(x => x.id * 10 + x.lv).OrderBy(x => x);
        return c.sold + ":" + c.coin + ":" + string.Join(",", k) + ":" + c.b.tiles.Count;
    }

    Game.Build ArrV(Game.Build b, Game.State g, int coin, int it)
    {
        if (b.units.Count == 0)
            return b;
        float sc(Fight f, Game.Build x) => W(Feat1(f, x, g, near, far, 0), g, coin, out _);
        var n = Arrange(b, it, sc, 0, out float v);
        if (ReferenceEquals(n, b))
            return b;
        float chk(Game.Build x) => W(Feat1(f0, x, g, 8, 4, 96), g, coin, out _);
        return chk(n) > chk(b) ? n : b;
    } // 换一批随机数复核，免得挑到碰巧好的站位

    // 一步一步挑：每步买 / 卖 / 强化里取最好的，没有更好的就停
    Cand Pick(Cand cur, Game.State g, Game.Offer[] shop)
    {
        for (int step = 0; step < 14; step++)
        {
            var pick = Expand(cur, g, shop);
            if (pick.Count == 0)
                break;
            var top = pick.OrderByDescending(c => net == null ? (c.v - cur.v) / Math.Sqrt(Math.Max(1, cur.coin - c.coin)) : c.v).First();
            if (top.v <= cur.v + (net == null ? 0.006f : 0.0005f))
                break;
            cur = top;
        }
        return cur;
    }

    public Game.Plan Decide(Game.State g)
    {
        var b0 = g.b.C();
        if (arr > 0 && g.rolls == 0 && net != null)
            b0 = ArrV(b0, g, g.coin, arr);
        var cur = new Cand { b = b0, coin = g.coin };
        var shop = g.shop;
        cur.f = Feat(new[] { cur.b }, g)[0];
        cur.v = W(cur.f, g, cur.coin, out cur.battle);
        var start = cur;
        if (net == null || beam <= 1)
            cur = Pick(cur, g, shop);
        else
        {
            var front = new List<Cand> { cur };
            var seen = new HashSet<string> { Key(cur) };
            int stale = 0;
            for (int step = 0; step < 14 && stale < 2; step++)
            {
                var nx = new List<Cand>();
                foreach (var c in front)
                    nx.AddRange(Expand(c, g, shop));
                front = nx.OrderByDescending(c => c.v).Where(c => seen.Add(Key(c))).Take(beam).ToList();
                if (front.Count == 0)
                    break;
                if (front[0].v > cur.v + 0.0005f)
                {
                    cur = front[0];
                    stale = 0;
                }
                else
                    stale++;
            }
        }
        if (lockEps >= 0 && net != null && shop.Any(o => o.locked && !o.sold))
            cur = Keep(start, cur, g, shop);
        if (arr > 0 && net != null && cur.ops.Count > 0)
        {
            var nb = ArrV(cur.b, g, cur.coin, arr);
            if (!ReferenceEquals(nb, cur.b))
            {
                cur.b = nb;
                cur.f = Feat(new[] { nb }, g)[0];
                cur.v = W(cur.f, g, cur.coin, out cur.battle);
            }
        }
        if (net != null)
            Rule(g, cur);
        var pl = new Game.Plan
        {
            ops = cur.ops,
            b = cur.b,
            battle = cur.battle,
            value = cur.v,
        };
        if (lockEps >= 0 && net != null)
        {
            Locks(g, cur, shop, pl.ops);
        }
        if (cur.battle)
        {
            int gs = g.s;
            var bb = Arrange(
                cur.b,
                layIters,
                (f, z) =>
                {
                    var sd = Game.Comp(z);
                    float v = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        v += One(f, sd, g.g, gs, 128 + k, out var q) * 0.15f + (q ? 0.25f : 0);
                    }
                    if (gs < g.max)
                        v += 0.04f * One(f, sd, g.g, Math.Min(g.max, gs + 2), 130, out _);
                    return v;
                },
                0.03,
                out _
            );
            var pp = new float[2];
            For(
                2,
                (i, f) =>
                {
                    var sd = Game.Comp(i == 0 ? cur.b : bb);
                    int w = 0;
                    for (int k = 0; k < 24; k++)
                    {
                        One(f, sd, g.g, gs, 160 + k, out var q);
                        if (q)
                            w++;
                    }
                    pp[i] = w / 24f;
                }
            );
            if (pp[1] >= pp[0])
                pl.b = bb;
            pl.win = Math.Max(pp[0], pp[1]);
        }
        // 通关率和预计还要多久；不划算就放弃重开
        if (net != null)
        {
            float l0 = lam;
            lam = 0;
            pl.value = cur.battle ? B(cur.f, g, cur.coin, (float)pl.win, g.cfg) : W(cur.f, g, cur.coin, out _);
            lam = l0;
            int rf = cur.battle ? 0 : g.RefreshCost;
            net.Run(X(cur.f, g.s, cur.coin - rf, g.life, cur.battle ? g.rolls : g.rolls + 1, g.NextTile ? 1 : 0, NL), out float tl);
            pl.left = tl * TU;
            if (gu > 0 && canQuit && !(g.s == 1 && g.rolls == 0 && g.tries == 0) && pl.value < gu * pl.left)
            {
                pl.giveup = true;
                pl.battle = false;
                pl.ops.Clear();
                pl.b = g.b.C();
            }
        }
        return pl;
    }

    // 锁定 = 留着下一关买。只在决定开战的那一手新锁，而且只锁这一手买完以后买不起、下一关拿到收入就买得起、买了明显更好的那一件。
    // 已锁的：准备刷新时，买得起却没买（Keep 里已经优先买过）才解锁；开战时只要下一关买它仍然不亏就留着，有别的明显更好才让位
    void Locks(Game.State g, Cand cur, Game.Offer[] shop, List<Game.Op> ops)
    {
        bool Gone(Game.Offer o) => o.sold || (cur.sold >> o.slot & 1) != 0;
        void Set(Game.Offer o, bool on)
        {
            if (on != o.locked)
                ops.Add(
                    new Game.Op(Game.LOCK)
                    {
                        slot = o.slot,
                        on = on,
                        id = o.id,
                    }
                );
        }
        if (!cur.battle)
        {
            foreach (var o in shop)
                if (o.locked && !Gone(o) && o.price <= cur.coin)
                    Set(o, false);
            return;
        }
        bool wn = cur.f.win[g.s] >= 0.5f;
        if (wn && g.s >= g.max)
            return;
        int coin = cur.coin;
        var h = g.C();
        h.rolls = 0;
        if (wn)
        {
            h.s++;
            coin += Game.Inc(g.g, g.s + 1);
        }
        else
        {
            h.life--;
            coin += Tables.RetryIncome;
            if (h.life <= 0)
                return;
        }
        h.b = cur.b;
        float nt = g.NextTile ? 1 : 0,
            v0 = V(cur.f, h.s, coin, h.life, 0, nt),
            need = lockEps + 0.1f * v0 * (1 - v0);
        var c0 = new Cand
        {
            b = cur.b,
            coin = coin,
            sold = cur.sold,
        };
        var can = shop.Where(o => !Gone(o) && (o.locked || o.price > cur.coin)).ToArray();
        int best = -1;
        float bv = 0;
        foreach (var gr in Buys(c0, h, can).GroupBy(c => c.ops.Last(o => o.k == Game.BUY).slot))
        {
            var l = gr.ToList();
            Pre(l, h);
            l = l.OrderByDescending(c => c.q).Take(2).ToList();
            var f = Feat(l.Select(c => c.b).ToList(), h);
            bool had = shop.First(o => o.slot == gr.Key).locked;
            for (int i = 0; i < l.Count; i++)
            {
                float v = V(f[i], h.s, l[i].coin, h.life, 0, nt) - v0 - (had ? 0 : need);
                if (v >= 0 && (best < 0 || v > bv))
                {
                    bv = v;
                    best = gr.Key;
                }
            }
        }
        foreach (var o in shop)
            if (!Gone(o))
                Set(o, o.slot == best);
    }

    // 上一关锁下来的东西优先买：从它开始重新挑一遍，只要不比原来的选择明显差就照这条走
    Cand Keep(Cand start, Cand cur, Game.State g, Game.Offer[] shop)
    {
        foreach (var o in shop)
        {
            if (!o.locked || o.sold || (cur.sold >> o.slot & 1) != 0)
                continue;
            var l = Buys(start, g, new[] { o }).ToList();
            if (l.Count == 0)
                continue;
            Pre(l, g);
            l = l.OrderByDescending(c => c.q).Take(fullK + 1).ToList();
            Full(l, g);
            var c = Pick(l.OrderByDescending(x => x.v).First(), g, shop);
            if (c.v >= cur.v - lockEps)
                cur = c;
        }
        return cur;
    }
}
