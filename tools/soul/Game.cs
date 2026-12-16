using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SoulDecide;

// 整局环境：局面、操作、推进。打法和决策接口共用这一份；同一局的商店和战斗种子只由局种子决定，和打法做了什么无关
public static partial class Game
{
    public class Piece
    {
        public int id,
            lv,
            pos,
            rot;
        public List<int> eq = new List<int>();

        public Piece C()
        {
            return new Piece
            {
                id = id,
                lv = lv,
                pos = pos,
                rot = rot,
                eq = new List<int>(eq),
            };
        }
    }

    public class Build
    {
        public List<Piece> tiles = new List<Piece>(),
            units = new List<Piece>();

        public Build C()
        {
            return new Build { tiles = tiles.Select(x => x.C()).ToList(), units = units.Select(x => x.C()).ToList() };
        }
    }

    static readonly Dictionary<(int, int), (int, int)[]> shp = new Dictionary<(int, int), (int, int)[]>();

    static (int, int) Rot(int x, int y, int r) =>
        r == 1 ? (-y, x)
        : r == 2 ? (-x, -y)
        : r == 3 ? (y, -x)
        : (x, y);

    static (int, int)[] Shape(int id, int r) => shp[(id, r)];

    internal static int[] Cells(int id, int pos, int rot)
    {
        int px = pos % 7,
            py = pos / 7;
        var s = Shape(id, rot);
        var c = new int[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            int x = px + s[i].Item1,
                y = py + s[i].Item2;
            if (x < 0 || x > 6 || y < 0 || y > 6)
                return null;
            c[i] = y * 7 + x;
        }
        return c;
    }

    static void Occ(Build b, bool[] t, Piece[] u)
    {
        foreach (var x in b.tiles)
        foreach (var c in Cells(x.id, x.pos, x.rot))
            t[c] = true;
        foreach (var x in b.units)
        foreach (var c in Cells(x.id, x.pos, x.rot))
            u[c] = x;
    }

    static int Free(Build b)
    {
        var t = new bool[49];
        var u = new Piece[49];
        Occ(b, t, u);
        int c = 0;
        for (int i = 0; i < 49; i++)
            if (t[i] && u[i] == null)
                c++;
        return c;
    }

    static int Act(Build b, Piece x)
    {
        var t = new bool[49];
        var u = new Piece[49];
        Occ(b, t, u);
        var tb = Tables.Units[(x.id, x.lv + 1)];
        int n = 0;
        for (int i = 0; i < tb.SlotX.Length; i++)
        {
            int k = tb.SlotType[i];
            var r = Rot(tb.SlotX[i], tb.SlotY[i], x.rot);
            int X = x.pos % 7 + r.Item1,
                Y = x.pos / 7 + r.Item2;
            if (X < 0 || X > 6 || Y < 0 || Y > 6)
                continue;
            var o = u[Y * 7 + X];
            var tg =
                k == 1 ? tb.Tags1
                : k == 2 ? tb.Tags2
                : tb.Tags3;
            if (o != null && o != x && Tables.Items[o.id].Tags.Any(z => tg.Contains(z)))
                n++;
            else if (o == null && t[Y * 7 + X] && tg.Contains(999))
                n++;
        }
        return n;
    }

    static List<Piece> Places(Build b, int id, int lv)
    {
        var t = new bool[49];
        var u = new Piece[49];
        Occ(b, t, u);
        var l = new List<Piece>();
        bool tile = Tables.Items[id].ItemType == 0;
        for (int r = 0; r < 4; r++)
        for (int p = 0; p < 49; p++)
        {
            var c = Cells(id, p, r);
            if (c == null)
                continue;
            bool ok = true,
                adj = b.tiles.Count == 0;
            foreach (var z in c)
            {
                if (tile ? t[z] : (!t[z] || u[z] != null))
                {
                    ok = false;
                    break;
                }
                if (tile)
                {
                    int x = z % 7,
                        y = z / 7;
                    if ((x > 0 && t[z - 1]) || (x < 6 && t[z + 1]) || (y > 0 && t[z - 7]) || (y < 6 && t[z + 7]))
                        adj = true;
                }
            }
            if (ok && (!tile || adj))
                l.Add(
                    new Piece
                    {
                        id = id,
                        lv = lv,
                        pos = p,
                        rot = r,
                    }
                );
        }
        return l;
    }

    public const int BUY = 0,
        SELL = 1,
        UPGRADE = 2,
        LOCK = 3,
        REFRESH = 4,
        BATTLE = 5;

    // 同 id 同强化的物品可以互换，所以操作只写 id / 强化，接口输出时再换成背包编号
    public class Op
    {
        public int k,
            slot,
            id,
            lv,
            coin;
        public bool on;

        public Op(int k)
        {
            this.k = k;
        }
    }

    public class Offer
    {
        public int slot,
            id,
            price;
        public bool sold,
            locked,
            tile;

        public Offer C() => (Offer)MemberwiseClone();
    }

    public class Bag
    {
        public int id,
            lv;

        public Bag(int i, int l)
        {
            id = i;
            lv = l;
        }
    }

    // 商店规则
    public class Rules
    {
        public double tileP = -1,
            equipP = -1; // 地块 / 装备占比；负数 = 同稀有度里按件数等概率（默认假设）
        public double disc = 0.5; // 折后价是原价的几成，有小数进一
        public bool first = true; // 上一批商店里没有地块时，这一批第 1 格必出地块；跨关接着算，开局也必出。第 1 格锁着时挪到第一个没锁的格子。上一批有地块时四格都随机
        public bool retrySame = true; // 输了重打同一关；false = 输了也往下走
        public int[] own; // 服装破度，按物品 id 查

        public int Own(int id) => id < own.Length ? own[id] : 0;

        float avg = -1,
            some;

        // 账号整体练度：平均破度（满级算 1）、能强化的角色占比
        public (float, float) Depth()
        {
            if (avg < 0)
            {
                some = (float)unitIds.Count(i => Own(i) > 0) / unitIds.Length;
                avg = (float)unitIds.Average(i => Math.Min(5, Own(i))) / 5f;
            }
            return (avg, some);
        }
    }

    public static int[] ownBase,
        unitIds;
    static List<int>[] pool,
        poolT,
        poolE,
        poolU;

    // 游戏里大致要花的时间（秒），估计值：自动打每步至少隔 1 秒再加服务器回应，战斗按原速播放
    public static class Cost
    {
        public const float Op = 1.5f,
            Ask = 1f,
            Load = 6f,
            Enter = 5f,
            Quit = 5f,
            Tick = 0.01f;
    }

    public class State
    {
        public int g,
            s,
            max,
            coin,
            life = 5,
            rolls,
            tries,
            seed,
            nops;
        public float time,
            fight;
        public bool quit,
            due;
        public float lack;
        public Offer[] shop;
        public Build b = new Build();
        public List<Bag> bag = new List<Bag>();
        public Rules cfg;
        public StageRow St => stages[(g, s)];
        public int RefreshCost => rolls / Tables.RefreshStep + 1;
        public bool Over => quit || life <= 0 || s > max;

        // due = 眼前这批的第 1 格是不是必出来的地块；NextTile = 下一批（刷新或过关后）会不会必出：这一批里一块地都没有就会，买走的也算有
        public bool NextTile => !shop.Any(x => x.tile);

        public State C()
        {
            var n = (State)MemberwiseClone();
            n.shop = shop.Select(x => x.C()).ToArray();
            n.b = b.C();
            n.bag = bag.Select(x => new Bag(x.id, x.lv)).ToList();
            return n;
        }
    }

    static int Mix(params int[] v)
    {
        uint h = 2166136261;
        foreach (var x in v)
        {
            h = (h ^ (uint)x) * 16777619;
            h ^= h >> 13;
            h *= 0x5bd1e995;
            h ^= h >> 15;
        }
        return (int)(h & 0x7fffffff);
    }

    static int Pick(Random r, int[] w, List<int>[] p)
    {
        int t = 0;
        for (int i = 0; i < 7; i++)
            if (p[i].Count > 0)
                t += w[i];
        if (t == 0)
            return -1;
        int x = r.Next(t);
        for (int i = 0; i < 7; i++)
        {
            if (p[i].Count == 0)
                continue;
            if (x < w[i])
                return p[i][r.Next(p[i].Count)];
            x -= w[i];
        }
        return -1;
    }

    static void RollShop(State g)
    {
        var r = new Random(Mix(g.seed, g.s, g.tries, g.rolls, 77));
        var st = g.St;
        int[] w = st.GradeWeight;
        var old = g.shop;
        g.due = g.cfg.first && (old == null || g.NextTile);
        g.shop = new Offer[4];
        int ds = 0;
        if (old != null)
            while (ds < 4 && old[ds].locked && !old[ds].sold)
                ds++;
        for (int i = 0; i < 4; i++)
        {
            int id = -1;
            double q = r.NextDouble();
            if (i == ds && g.due)
                id = Pick(r, w, poolT);
            else if (g.cfg.tileP >= 0)
            {
                if (q < g.cfg.tileP)
                    id = Pick(r, w, poolT);
                else if (q < g.cfg.tileP + g.cfg.equipP)
                    id = Pick(r, w, poolE);
                if (id < 0)
                    id = Pick(r, w, poolU);
            }
            else
                id = Pick(r, w, pool);
            int p = Tables.Items[id].ItemPrice;
            if (r.Next(10000) < Tables.DiscountRate)
                p = Math.Max(1, (int)Math.Ceiling(p * g.cfg.disc));
            g.shop[i] = new Offer
            {
                slot = i,
                id = id,
                price = p,
                tile = Tables.Items[id].ItemType == 0,
            };
            if (old != null && old[i].locked && !old[i].sold)
                g.shop[i] = old[i];
        }
    }

    // 当前这关的商店里地块 / 装备的实际占比
    public static (float, float) ShopMix(State g)
    {
        if (g.cfg.tileP >= 0)
            return ((float)g.cfg.tileP, (float)g.cfg.equipP);
        return mix.GetOrAdd(
            (g.g, g.s),
            _ =>
            {
                var st = g.St;
                int[] w = st.GradeWeight;
                double a = 0,
                    b = 0,
                    n = 0;
                for (int i = 0; i < 7; i++)
                    if (pool[i].Count > 0)
                    {
                        n += w[i];
                        a += (double)w[i] * poolT[i].Count / pool[i].Count;
                        b += (double)w[i] * poolE[i].Count / pool[i].Count;
                    }
                return ((float)(a / n), (float)(b / n));
            }
        );
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float, float)> mix =
        new System.Collections.Concurrent.ConcurrentDictionary<(int, int), (float, float)>();

    public static State NewGame(int g, int seed, Rules cfg)
    {
        var x = new State
        {
            g = g,
            s = 1,
            seed = seed,
            cfg = cfg,
            max = maxStage[g],
        };
        var sd = Tables.Decks[Tables.StartDeck];
        for (int i = 0; i < sd.Item.Length; i++)
        {
            var u = new Piece
            {
                id = sd.Item[i],
                pos = sd.Position[i],
                rot = sd.Rotate[i],
            };
            if (Tables.Items[u.id].ItemType == 0)
                x.b.tiles.Add(u);
            else
                x.b.units.Add(u);
        }
        x.coin = x.St.Income;
        x.time = Cost.Enter;
        RollShop(x);
        return x;
    }

    public static int SellPrice(int id) => (Tables.Items[id].ItemPrice + 1) / 2; // 原价一半，有小数进一

    public static int UpPrice(int id, int lv) => Tables.Units[(id, lv + 2)].UpgradePrice;

    public static int Inc(int g, int s) => stages[(g, s)].Income;

    public static int Socks(int id) => Tables.Items[id].ItemType == 1 ? Tables.Units[(id, 1)].SocketX.Length : 0;

    internal static int Type(int id) => Tables.Items[id].ItemType;

    // 一手的结果：先按顺序做完 ops（买 / 卖 / 强化 / 锁定），再把阵容摆成 b，没摆上去的留在背包，最后刷新或开战
    public class Plan
    {
        public List<Op> ops = new List<Op>();
        public Build b;
        public bool battle,
            giveup;
        public double win = -1,
            value = -1;
        public float left = -1;
    }

    // 执行一手；不合法就抛错，免得打法悄悄占便宜
    public static void Apply(State g, Plan p)
    {
        var have = new List<Bag>(g.bag);
        foreach (var x in g.b.tiles)
            have.Add(new Bag(x.id, 0));
        foreach (var x in g.b.units)
        {
            have.Add(new Bag(x.id, x.lv));
            foreach (var e in x.eq)
                have.Add(new Bag(e, 0));
        }
        Bag Find(int id, int lv)
        {
            var y = have.Find(z => z.id == id && z.lv == lv);
            if (y == null)
                throw new Exception("手里没有 " + id + "+" + lv);
            return y;
        }
        foreach (var o in p.ops)
        {
            switch (o.k)
            {
                case BUY:
                {
                    var f = g.shop[o.slot];
                    if (f.sold || f.price > g.coin)
                        throw new Exception("买不了 " + f.id + " 价 " + f.price + " 剩 " + g.coin);
                    g.coin -= f.price;
                    f.sold = true;
                    f.locked = false;
                    have.Add(new Bag(f.id, 0));
                    break;
                }
                case SELL:
                    have.Remove(Find(o.id, o.lv));
                    g.coin += SellPrice(o.id);
                    break;
                case UPGRADE:
                {
                    var y = Find(o.id, o.lv);
                    int c = UpPrice(o.id, o.lv);
                    if (c > g.coin || o.lv >= g.cfg.Own(o.id) || o.lv >= 5)
                        throw new Exception("强化不了 " + o.id + "+" + o.lv);
                    g.coin -= c;
                    y.lv++;
                    break;
                }
                case LOCK:
                    g.shop[o.slot].locked = o.on;
                    break;
                default:
                    throw new Exception("操作不对");
            }
        }
        var t = new bool[49];
        var u = new bool[49];
        foreach (var x in p.b.tiles)
        {
            have.Remove(Find(x.id, 0));
            foreach (var c in Cells(x.id, x.pos, x.rot) ?? throw new Exception("出界"))
            {
                if (t[c])
                    throw new Exception("地块重叠");
                t[c] = true;
            }
        }
        foreach (var x in p.b.units)
        {
            have.Remove(Find(x.id, x.lv));
            foreach (var c in Cells(x.id, x.pos, x.rot) ?? throw new Exception("出界"))
            {
                if (!t[c] || u[c])
                    throw new Exception("角色站不下");
                u[c] = true;
            }
            if (x.eq.Count > Socks(x.id))
                throw new Exception("插槽不够");
            foreach (var e in x.eq)
                have.Remove(Find(e, 0));
        }
        int no = p.ops.Count + (p.ops.Any(o => o.k != LOCK) || !Same(g.b, p.b) ? 1 : 0);
        g.nops += no;
        g.time += no * Cost.Op + Cost.Ask;
        g.b = p.b.C();
        g.bag = have;
    }

    static bool Same(Build a, Build b)
    {
        string K(Build z) => string.Join(",", z.tiles.Concat(z.units).Select(x => x.id + "/" + x.pos + "/" + x.rot).OrderBy(x => x));
        return K(a) == K(b);
    }

    // 刷新、开战或放弃；返回 0 刷新 / 1 胜 / 2 败 / 3 放弃
    public static int Advance(State g, Plan p)
    {
        g.nops++;
        if (p.giveup)
        {
            g.quit = true;
            g.time += Cost.Quit;
            return 3;
        }
        if (!p.battle)
        {
            g.time += Cost.Op;
            int c = g.RefreshCost;
            if (c > g.coin)
                throw new Exception("刷新钱不够");
            g.coin -= c;
            g.rolls++;
            RollShop(g);
            return 0;
        }
        bool win;
        int bs = Mix(g.seed, g.s, g.tries, 991);
        {
            var f = envF.Value;
            win = f.Run(Comp(g.b), Brain.foe[g.g][g.s], Brain.hb[g.g][g.s], Brain.hr[g.g][g.s], new RandomStream(bs));
            g.lack = f.owe[0] > 0 ? f.lack[0] / f.owe[0] : 0;
            g.fight += f.ticks * Cost.Tick;
            g.time += Cost.Load + f.ticks * Cost.Tick;
        }
        if (!win)
            g.life--;
        if (win || !g.cfg.retrySame)
        {
            g.s++;
            g.tries = 0;
            if (g.life > 0 && g.s <= g.max)
                g.coin += win ? g.St.Income : Tables.RetryIncome;
        }
        else
        {
            g.tries++;
            g.coin += Tables.RetryIncome;
        }
        g.rolls = 0;
        if (!g.Over)
            RollShop(g);
        return win ? 1 : 2;
    }

    static readonly System.Threading.ThreadLocal<Fight> envF = new System.Threading.ThreadLocal<Fight>(() => new Fight());
    static Dictionary<int, int> maxStage;
    static readonly Dictionary<(int, int), StageRow> stages = new Dictionary<(int, int), StageRow>();

    // 读完数据表以后调一次。ownFile 一行一个「服装 id 破度」；没有这个文件就全按 0 算
    public static void Init(string ownFile)
    {
        foreach (var i in Tables.Items.Values)
            for (int r = 0; r < 4; r++)
                shp[(i.Id, r)] = i.X.Select((x, k) => Rot(x, i.Y[k], r)).ToArray();
        foreach (var s in Tables.Stages)
            stages[(s.Group, s.Id)] = s;
        maxStage = Tables.Stages.GroupBy(x => x.Group).ToDictionary(x => x.Key, x => x.Max(y => y.Id));
        var own =
            ownFile != null && File.Exists(ownFile)
                ? File.ReadLines(ownFile)
                    .Select(l => l.Trim().Split(' '))
                    .Where(x => x.Length == 2)
                    .ToDictionary(x => int.Parse(x[0]), x => int.Parse(x[1]))
                : new Dictionary<int, int>();
        ownBase = new int[Tables.Items.Keys.Max() + 1];
        foreach (var i in Tables.Items.Values)
            if (i.ItemType == 1 && own.TryGetValue(i.BaseTypeItemId, out int l))
                ownBase[i.Id] = l;
        var sell = Tables.Items.Values.Where(x => x.SellType == 0).ToList();
        List<int>[] P(int t) =>
            Enumerable
                .Range(0, 7)
                .Select(g => sell.Where(x => x.ItemGrade == g && (t < 0 || x.ItemType == t)).Select(x => x.Id).ToList())
                .ToArray();
        pool = P(-1);
        poolT = P(0);
        poolU = P(1);
        poolE = P(2);
        unitIds = sell.Where(x => x.ItemType == 1).Select(x => x.Id).OrderBy(x => x).ToArray();
    }

    // 敌方阵容：装备落在哪个角色上，按压着的格子找，没有就找上、下、左、右相邻的
    public static Team FoeSide(StageRow st)
    {
        var d = Tables.Decks[st.EnemyDeck];
        var t = new List<Compiler.PT>();
        var u = new List<Compiler.PU>();
        var e = new List<Compiler.PE>();
        var at = new int[49];
        Array.Fill(at, -1);
        for (int pass = 0; pass < 3; pass++)
        for (int i = 0; i < d.Item.Length; i++)
        {
            int id = d.Item[i],
                pos = d.Position[i],
                rot = i < d.Rotate.Length ? d.Rotate[i] : 0;
            if (!Tables.Items.ContainsKey(id) || Type(id) != pass)
                continue;
            if (pass == 0)
                t.Add(
                    new Compiler.PT
                    {
                        id = id,
                        pos = pos,
                        rot = rot,
                    }
                );
            else if (pass == 1)
            {
                foreach (var c in Cells(id, pos, rot))
                    at[c] = u.Count;
                u.Add(
                    new Compiler.PU
                    {
                        id = id,
                        lv = 0,
                        pos = pos,
                        rot = rot,
                    }
                );
            }
            else
            {
                int h = at[pos],
                    X = pos % 7,
                    Y = pos / 7;
                foreach (var (a, b) in new[] { (0, 1), (0, -1), (-1, 0), (1, 0) })
                    if (h < 0 && X + a >= 0 && X + a < 7 && Y + b >= 0 && Y + b < 7)
                        h = at[(Y + b) * 7 + X + a];
                if (h >= 0)
                    e.Add(
                        new Compiler.PE
                        {
                            id = id,
                            host = h,
                            pos = pos,
                        }
                    );
            }
        }
        return Compiler.Compile(t.ToArray(), u.ToArray(), e.ToArray());
    }

    public static Team Comp(Build b)
    {
        var t = new Compiler.PT[b.tiles.Count];
        for (int i = 0; i < t.Length; i++)
        {
            var x = b.tiles[i];
            t[i] = new Compiler.PT
            {
                id = x.id,
                pos = x.pos,
                rot = x.rot,
            };
        }
        var u = new Compiler.PU[b.units.Count];
        int ne = 0;
        for (int i = 0; i < u.Length; i++)
        {
            var x = b.units[i];
            u[i] = new Compiler.PU
            {
                id = x.id,
                lv = x.lv,
                pos = x.pos,
                rot = x.rot,
            };
            ne += x.eq.Count;
        }
        var e = new Compiler.PE[ne];
        int n = 0;
        if (ne > 0)
            for (int i = 0; i < u.Length; i++)
            {
                var x = b.units[i];
                for (int k = 0; k < x.eq.Count; k++)
                    e[n++] = new Compiler.PE
                    {
                        id = x.eq[k],
                        host = i,
                        pos = SockCell(x, k),
                    };
            }
        return Compiler.Compile(t, u, e);
    }

    // 装备在阵容里存的是插槽那一格
    static int SockCell(Piece u, int k)
    {
        var tb = Tables.Units[(u.id, u.lv + 1)];
        int n = 0;
        for (int i = 0; i < tb.SocketX.Length; i++)
        {
            int x = tb.SocketX[i],
                y = tb.SocketY[i];
            if (x == 0 && y == 0)
                continue;
            if (n++ == k)
            {
                var r = Rot(x, y, u.rot);
                return (u.pos / 7 + r.Item2) * 7 + u.pos % 7 + r.Item1;
            }
        }
        return u.pos;
    }
}
