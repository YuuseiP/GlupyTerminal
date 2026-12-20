using System;
using System.Collections.Generic;
using System.Linq;

namespace SoulDecide;

// 把数据表和阵容编译成战斗引擎直接能用的样子：技能、地形、连携、每件物品在哪些时机触发
public sealed class EffectLine
{
    public int cnt,
        tgt,
        tag,
        type,
        sub,
        val,
        val2;
}

public sealed class Skill
{
    public int id,
        limit,
        ratio,
        pick,
        timing;
    public bool constant,
        ok,
        and,
        hasCount;
    public int[] ct,
        c1,
        c2,
        cs;
    public EffectLine[] rows;
}

// 一条预先算好的随机数流：同一种子反复用，跳过不需要的随机数只要移动下标
public sealed class RandomStream
{
    public volatile ulong[] v;
    public volatile ushort[] k;
    readonly ulong[] s = new ulong[16];
    uint ix;
    readonly object lk = new object();
    public readonly int seed;

    public RandomStream(int seed, int n = 1 << 14)
    {
        this.seed = seed;
        for (int i = 0; i < 16; i++)
            s[i] = (ulong)(uint)seed + (ulong)((long)i * 90L);
        v = Array.Empty<ulong>();
        k = Array.Empty<ushort>();
        Grow(n);
    }

    public void Grow(int n)
    {
        lock (lk)
        {
            int o = v.Length;
            if (o >= n)
                return;
            var a = new ulong[n];
            var b = new ushort[n];
            Array.Copy(v, a, o);
            Array.Copy(k, b, o);
            var q = s;
            uint x = ix;
            for (int i = o; i < n; i++)
            {
                ulong num = q[x],
                    n2 = q[(x + 13) & 15],
                    n3 = num ^ n2 ^ (num << 16) ^ (n2 << 15);
                n2 = q[(x + 9) & 15];
                n2 ^= n2 >> 11;
                num = n3 ^ n2;
                q[x] = num;
                ulong n4 = num ^ ((num << 5) & 0xDA442D24u);
                x = (x + 15) & 15;
                num = q[x];
                num = num ^ n3 ^ n4 ^ (num << 2) ^ (n3 << 18) ^ (n2 << 28);
                q[x] = num;
                a[i] = num;
                b[i] = (ushort)(num % 10000);
            }
            ix = x;
            v = a;
            k = b;
        }
    }
}

// 一方阵容编译后的样子；同一套阵容反复打时只编译一次
public sealed class Team
{
    public int nu,
        ni,
        ne,
        nt; // 角色数、物品总数（地块+角色+装备）、会抽随机数的技能数、地块数
    public int[] itemE; // 每件物品的技能起点，长度 ni+1
    public uint[] itemMask; // 每件物品的技能涉及哪些时机
    public Skill[] eff;
    public int[] effItem;
    public Target[][] effRow; // 会触发的技能
    public List<(Skill c, Target[] r)> cons = new List<(Skill, Target[])>(); // 开场就生效的技能
    public int[][] match = new int[16][]; // 时机 -> 技能下标
    public int[] defMelee,
        defRanged; // 挨打时：编码 = 技能*2+第几轮
    public float[] min,
        max,
        hit,
        cd,
        cost;
    public bool[] melee;
    public int[] uid;
    public int[][] uEquip,
        uTile,
        uSyn;
    public (int u, int t)[][] uBack;
    public int[] uItem; // 角色 -> 物品下标
    public int[][] tagUnits; // 按敌方标签选人时用
    public int[] act; // [角色*5+槽类型] 点亮的槽数
}

public struct Target
{
    public int kind,
        fix;
    public int[] list;
} // kind 0 自己 1 对方 2 己方角色 3 对方角色（按标签）；fix>=0 = 固定次数

public static class Compiler
{
    public static Dictionary<int, Skill> cfg = new Dictionary<int, Skill>();
    public static Dictionary<int, int> tagIx = new Dictionary<int, int>(); // 只收「对方某标签」用到的标签
    public static ulong[][] mask;
    public static int[][][] cells; // [id*4+rot][pos]
    public static (int dx, int dy, int t)[][] slots; // [(id 序号*6+强化)*4+rot]
    public static int[] idx;
    public static Skill[][] itemCfg; // 角色按强化等级
    public static UnitRow[] unit; // [序号*6+强化]
    public static (int type, int[] tags)[][] cond; // 同 unit 的下标；[槽类型]
    public static int NI;

    static (int, int) Rot(int x, int y, int r) =>
        r == 1 ? (-y, x)
        : r == 2 ? (-x, -y)
        : r == 3 ? (y, -x)
        : (x, y);

    public static Skill Cfg(int id)
    {
        if (cfg.TryGetValue(id, out var c))
            return c;
        Tables.Skills.TryGetValue(id, out var t);
        if (t == null)
        {
            cfg[id] = null;
            return null;
        }
        c = new Skill
        {
            id = id,
            constant = t.EffectType == 1,
            ratio = t.ResultRatio,
            pick = t.ResultType,
            limit = t.ResultCount > 0 && t.ResultCount != 999 ? t.ResultCount : 0,
            timing = -1,
        };
        if (t.EffectType != 0 && t.EffectType != 1)
        {
            cfg[id] = null;
            return null;
        }
        c.rows = (Tables.Effects.TryGetValue(t.EffectGroup, out var l) ? l : new List<EffectRow>())
            .Select(e => new EffectLine
            {
                cnt = e.Count,
                tgt = e.TargetType,
                tag = e.TargetTag,
                type = e.Type,
                sub = e.SubType,
                val = e.Value,
                val2 = e.Value2,
            })
            .ToArray();
        Tables.Triggers.TryGetValue(t.Trigger, out var g);
        if (g != null)
        {
            c.ok = true;
            c.timing = g.Timing;
            c.and = g.Logic == 1;
            int n = g.Type.Length;
            c.ct = g.Type.ToArray();
            c.c1 = new int[n];
            c.c2 = new int[n];
            c.cs = new int[n];
            for (int i = 0; i < n; i++)
            {
                c.c1[i] = i < g.Value1.Length ? g.Value1[i] : 0;
                c.c2[i] = i < g.Value2.Length ? g.Value2[i] : 0;
                c.cs[i] = i;
                for (int j = 0; j < i; j++)
                    if (c.ct[j] == c.ct[i] && c.c1[j] == c.c1[i])
                    {
                        c.cs[i] = j;
                        break;
                    }
                if (n > 4)
                    throw new Exception("触发条件超过 4 个");
            }
        }
        cfg[id] = c;
        return c;
    }

    public static void Init()
    {
        foreach (var e in Tables.Effects.Values.SelectMany(x => x))
            if (e.TargetType == 10 && !tagIx.ContainsKey(e.TargetTag))
                tagIx[e.TargetTag] = tagIx.Count;
        int mx = Tables.Items.Keys.Max() + 1;
        idx = new int[mx];
        Array.Fill(idx, -1);
        NI = 0;
        foreach (var id in Tables.Items.Keys.OrderBy(x => x))
            idx[id] = NI++;
        mask = new ulong[NI * 4][];
        cells = new int[NI * 4][][];
        slots = new (int, int, int)[NI * 24][];
        unit = new UnitRow[NI * 6];
        itemCfg = new Skill[NI * 6][];
        cond = new (int, int[])[NI * 6][];
        foreach (var i in Tables.Items.Values)
        {
            int n = idx[i.Id];
            for (int r = 0; r < 4; r++)
            {
                var m = mask[n * 4 + r] = new ulong[49];
                var cc = cells[n * 4 + r] = new int[49][];
                for (int p = 0; p < 49; p++)
                {
                    ulong z = 0;
                    var l = new int[i.X.Length];
                    for (int k = 0; k < l.Length; k++)
                    {
                        var q = Rot(i.X[k], i.Y[k], r);
                        int x = p % 7 + q.Item1,
                            y = p / 7 + q.Item2;
                        if (x < 0 || x > 6 || y < 0 || y > 6)
                        {
                            z = 0;
                            l = null;
                            break;
                        }
                        l[k] = y * 7 + x;
                        z |= 1UL << l[k];
                    }
                    m[p] = z;
                    cc[p] = l;
                }
            }
            if (i.ItemType == 1)
                for (int lv = 0; lv < 6; lv++)
                {
                    Tables.Units.TryGetValue((i.Id, lv + 1), out var u);
                    if (u == null)
                        continue;
                    unit[n * 6 + lv] = u;
                    itemCfg[n * 6 + lv] = u.Effects.Select(Cfg).Where(c => c != null).ToArray();
                    cond[n * 6 + lv] = new (int, int[])[]
                    {
                        (0, null),
                        (u.TagType1, u.Tags1),
                        (u.TagType2, u.Tags2),
                        (u.TagType3, u.Tags3),
                        (0, null),
                    };
                    for (int r = 0; r < 4; r++)
                    {
                        var l = new List<(int, int, int)>();
                        int cn = Math.Min(u.SlotX.Length, Math.Min(u.SlotY.Length, u.SlotType.Length));
                        for (int k = 0; k < cn; k++)
                        {
                            int t = u.SlotType[k];
                            if (t < 1 || t > 4)
                                continue;
                            var q = Rot(u.SlotX[k], u.SlotY[k], r);
                            bool hit = false;
                            for (int j = 0; j < i.X.Length; j++)
                                if (Rot(i.X[j], i.Y[j], r) == q)
                                    hit = true;
                            if (!hit)
                                l.Add((q.Item1, q.Item2, t));
                        }
                        slots[(n * 6 + lv) * 4 + r] = l.ToArray();
                    }
                }
            else if (i.ItemType == 0)
            {
                Tables.Grounds.TryGetValue(i.Id, out var g);
                itemCfg[n * 6] = g == null ? new Skill[0] : g.Select(Cfg).Where(c => c != null).ToArray();
            }
        }
    }

    public static Skill[] EquipCfg(int id, int host)
    {
        if (!Tables.Equips.TryGetValue(id, out var q))
            return new Skill[0];
        IEnumerable<int> l =
            q.MatchEffects.Length > 0 && q.TargetTag > 0 && host > 0
                ? (Tables.Items[host].Tags.Contains(q.TargetTag) ? q.MatchEffects : q.DefaultEffects)
                : q.DefaultEffects;
        return l.Select(Cfg).Where(c => c != null).ToArray();
    }

    public struct PT
    {
        public int id,
            pos,
            rot;
    }

    public struct PU
    {
        public int id,
            lv,
            pos,
            rot;
    }

    public struct PE
    {
        public int id,
            host,
            pos;
    }

    static bool Has(int[] l, int t)
    {
        for (int i = 0; i < l.Length; i++)
            if (l[i] == t)
                return true;
        return false;
    }

    static bool Match((int type, int[] tags) c, int id)
    {
        if (c.tags.Length == 0)
            return true;
        var l = Tables.Items[id].Tags;
        if (l.Length == 0)
            return false;
        if (c.type == 1)
        {
            foreach (var t in c.tags)
                if (!Has(l, t))
                    return false;
            return true;
        }
        if (c.type == 2)
        {
            foreach (var t in c.tags)
                if (Has(l, t))
                    return true;
            return false;
        }
        return false;
    }

    // tiles / units 按保存顺序给；equips 的 host 是 units 的下标
    public static Team Compile(PT[] ti, PU[] un, PE[] eq)
    {
        var s = new Team
        {
            nt = ti.Length,
            nu = un.Length,
            ni = ti.Length + un.Length + eq.Length,
        };
        var tAt = new int[49];
        var uAt = new int[49];
        Array.Fill(tAt, -1);
        Array.Fill(uAt, -1);
        var to = Enumerable.Range(0, ti.Length).ToArray();
        Array.Sort(to, (a, b) => ti[a].pos.CompareTo(ti[b].pos));
        var uo = Enumerable.Range(0, un.Length).ToArray();
        Array.Sort(uo, (a, b) => un[a].pos.CompareTo(un[b].pos));
        var eo = Enumerable.Range(0, eq.Length).ToArray();
        Array.Sort(eo, (a, b) => eq[a].pos.CompareTo(eq[b].pos));
        var uRank = new int[un.Length];
        for (int i = 0; i < uo.Length; i++)
            uRank[uo[i]] = i;
        for (int i = 0; i < to.Length; i++)
        {
            var t = ti[to[i]];
            foreach (var c in cells[idx[t.id] * 4 + t.rot][t.pos])
                tAt[c] = i;
        }
        for (int i = 0; i < uo.Length; i++)
        {
            var u = un[uo[i]];
            foreach (var c in cells[idx[u.id] * 4 + u.rot][u.pos])
                uAt[c] = i;
        }
        int nu = s.nu,
            nt = s.nt;
        s.min = new float[nu];
        s.max = new float[nu];
        s.hit = new float[nu];
        s.cd = new float[nu];
        s.cost = new float[nu];
        s.melee = new bool[nu];
        s.uid = new int[nu];
        s.uEquip = new int[nu][];
        s.uTile = new int[nu][];
        s.uSyn = new int[nu][];
        s.uBack = new (int, int)[nu][];
        s.uItem = new int[nu];
        var tUnits = new List<int>[nt];
        for (int i = 0; i < nt; i++)
            tUnits[i] = new List<int>();
        foreach (int k in Enumerable.Range(0, un.Length))
        {
            int i = uRank[k];
            var u = un[k];
            var l = new List<int>();
            foreach (var c in cells[idx[u.id] * 4 + u.rot][u.pos])
            {
                int t = tAt[c];
                if (!l.Contains(t))
                {
                    l.Add(t);
                    tUnits[t].Add(i);
                }
            }
            s.uTile[i] = l.ToArray();
        }
        var act = new int[nu * 5];
        var tot = new int[5];
        var slotU = new List<int>[5];
        for (int i = 0; i < 5; i++)
            slotU[i] = new List<int>();
        var slotOwn = new List<int>[nu, 5];
        for (int i = 0; i < nu; i++)
            for (int t = 0; t < 5; t++)
                slotOwn[i, t] = new List<int>();
        var back = new List<(int, int)>[nu];
        for (int i = 0; i < nu; i++)
            back[i] = new List<(int, int)>();
        var on = new bool[64];
        var tg = new int[64]; // 目标：>=0 角色，-1 无，<=-2 地块
        for (int i = 0; i < nu; i++)
        {
            var u = un[uo[i]];
            int n = idx[u.id] * 6 + u.lv;
            var tb = unit[n];
            var cd = cond[n];
            var sl = slots[n * 4 + u.rot];
            s.uid[i] = u.id;
            s.uItem[i] = nt + i;
            s.min[i] = tb.MinDamage;
            s.max[i] = tb.MaxDamage;
            s.melee[i] = tb.DamageType != 2;
            s.hit[i] = (float)tb.HitRate / 100f;
            s.cd[i] = tb.CoolTime > 0 ? (float)tb.CoolTime / 1000f : 0f;
            s.cost[i] = tb.UseStamina > 0 ? (float)tb.UseStamina * 0.001f : 0f;
            for (int k = 0; k < sl.Length; k++)
            {
                on[k] = false;
                tg[k] = -1;
                int x = u.pos % 7 + sl[k].dx,
                    y = u.pos / 7 + sl[k].dy;
                if (x < 0 || x > 6 || y < 0 || y > 6)
                    continue;
                int c = y * 7 + x;
                var cc = sl[k].t <= 3 ? cd[sl[k].t] : (0, null);
                if (cc.Item1 != 0 && Array.IndexOf(cc.Item2, 999) >= 0)
                    on[k] = tAt[c] >= 0 && uAt[c] < 0;
                else if (uAt[c] >= 0)
                {
                    tg[k] = uAt[c];
                    on[k] = cc.Item1 == 0 || Match(cc, un[uo[uAt[c]]].id);
                }
                else if (tAt[c] >= 0)
                {
                    tg[k] = -2 - tAt[c];
                    on[k] = cc.Item1 == 0 || Match(cc, ti[to[tAt[c]]].id);
                }
            }
            for (int k = 0; k < sl.Length; k++)
                if (on[k] && tg[k] != -1)
                    for (int j = 0; j < k; j++)
                        if (on[j] && tg[j] == tg[k] && sl[j].t == sl[k].t)
                        {
                            bool less = sl[k].dx != sl[j].dx ? sl[k].dx < sl[j].dx : sl[k].dy < sl[j].dy;
                            if (less)
                                on[j] = false;
                            else
                            {
                                on[k] = false;
                                break;
                            }
                        }
            var syn = new List<int>();
            for (int k = 0; k < sl.Length; k++)
                if (on[k])
                {
                    act[i * 5 + sl[k].t]++;
                    tot[sl[k].t]++;
                    if (tg[k] != -1)
                    {
                        int it = tg[k] >= 0 ? nt + tg[k] : -2 - tg[k];
                        if (!syn.Contains(it))
                            syn.Add(it);
                        if (tg[k] >= 0)
                        {
                            if (!slotU[sl[k].t].Contains(tg[k]))
                                slotU[sl[k].t].Add(tg[k]);
                            if (!slotOwn[i, sl[k].t].Contains(tg[k]))
                                slotOwn[i, sl[k].t].Add(tg[k]);
                            if (!back[tg[k]].Contains((i, sl[k].t)))
                                back[tg[k]].Add((i, sl[k].t));
                        }
                    }
                }
            s.uSyn[i] = syn.ToArray();
        }
        for (int i = 0; i < nu; i++)
            s.uBack[i] = back[i].ToArray();
        var slu = slotU.Select(x => x.ToArray()).ToArray();
        var eqOf = new List<int>[nu];
        for (int i = 0; i < nu; i++)
            eqOf[i] = new List<int>();
        var eRank = new int[eq.Length];
        for (int i = 0; i < eo.Length; i++)
            eRank[eo[i]] = i;
        for (int k = 0; k < eq.Length; k++)
            eqOf[uRank[eq[k].host]].Add(nt + nu + eRank[k]);
        for (int i = 0; i < nu; i++)
            s.uEquip[i] = eqOf[i].ToArray();
        int TagMask(int id, int tag) => Has(Tables.Items[id].Tags, tag) ? 1 : 0;
        s.tagUnits = new int[tagIx.Count][];
        foreach (var t in tagIx)
            s.tagUnits[t.Value] = t.Key <= 0 ? new int[0] : Enumerable.Range(0, nu).Where(i => TagMask(s.uid[i], t.Key) == 1).ToArray();
        var ef = new List<Skill>();
        var ei = new List<int>();
        var er = new List<Target[]>();
        s.itemE = new int[s.ni + 1];
        s.itemMask = new uint[s.ni];
        for (int i = 0; i < s.ni; i++)
        {
            s.itemE[i] = ef.Count;
            int kind =
                i < nt ? 0
                : i < nt + nu ? 1
                : 2;
            int host = kind == 2 ? uRank[eq[eo[i - nt - nu]].host] : -1;
            Skill[] cs =
                kind == 0 ? itemCfg[idx[ti[to[i]].id] * 6]
                : kind == 1 ? itemCfg[idx[un[uo[i - nt]].id] * 6 + un[uo[i - nt]].lv]
                : EquipCfg(eq[eo[i - nt - nu]].id, s.uid[host]);
            foreach (var c in cs)
            {
                var rt = new Target[c.rows.Length];
                for (int k = 0; k < rt.Length; k++)
                {
                    var w = c.rows[k];
                    var q = new Target { kind = 0, fix = -1 };
                    switch (w.tgt)
                    {
                        case 1:
                            break;
                        case 2:
                            q.kind = 1;
                            break;
                        case 3:
                            if (kind == 1)
                            {
                                q.kind = 2;
                                q.list = new[] { i - nt };
                            }
                            break;
                        case 4:
                        case 5:
                        case 6:
                            q.kind = 2;
                            q.list = kind == 1 ? slotOwn[i - nt, w.tgt - 3].ToArray() : new int[0];
                            break;
                        case 8:
                            q.kind = 2;
                            q.list = kind == 0 ? tUnits[i].ToArray() : new int[0];
                            break;
                        case 9:
                            q.kind = 2;
                            q.list = w.tag <= 0 ? new int[0] : Enumerable.Range(0, nu).Where(z => TagMask(s.uid[z], w.tag) == 1).ToArray();
                            break;
                        case 10:
                            q.kind = 3;
                            q.fix = -1;
                            q.list = new[] { tagIx[w.tag] };
                            break;
                        case 11:
                            q.kind = 2;
                            q.list = kind == 0 ? tUnits[i].Where(z => w.tag <= 0 || TagMask(s.uid[z], w.tag) == 1).ToArray() : new int[0];
                            break;
                        case 12:
                            q.kind = 2;
                            q.list = kind == 2 ? new[] { host } : new int[0];
                            break;
                    }
                    switch (w.cnt)
                    {
                        case 0:
                            q.fix = 1;
                            break;
                        case 1:
                        case 2:
                        case 3:
                            q.fix = kind == 1 ? act[(i - nt) * 5 + w.cnt] : tot[w.cnt];
                            break;
                        case 4:
                            q.fix = kind == 0 ? tUnits[i].Count : 0;
                            break;
                        default:
                            if (
                                !(
                                    (w.cnt >= 1000 && w.cnt <= 1007)
                                    || (w.cnt >= 2000 && w.cnt <= 2004)
                                    || (w.cnt >= 3000 && w.cnt <= 3007 && w.cnt != 3004)
                                    || (w.cnt >= 4000 && w.cnt <= 4004)
                                )
                            )
                                q.fix = 1;
                            break;
                    }
                    rt[k] = q;
                }
                if (c.constant)
                    s.cons.Add((c, rt));
                else
                {
                    ef.Add(c);
                    ei.Add(i);
                    er.Add(rt);
                    if (c.ok)
                        s.itemMask[i] |= c.timing == 0 ? 0xffffffffu : 1u << c.timing;
                }
            }
        }
        s.ne = ef.Count;
        s.itemE[s.ni] = s.ne;
        s.eff = ef.ToArray();
        s.effItem = ei.ToArray();
        s.effRow = er.ToArray();
        foreach (int t in new[] { 3, 4, 5, 15 })
            s.match[t] = Enumerable.Range(0, s.ne).Where(e => ef[e].ok && (ef[e].timing == 0 || ef[e].timing == t)).ToArray();
        int[] Def(int t)
        {
            var l = new List<int>();
            for (int i = 0; i < s.ni; i++)
            for (int p = 0; p < 2; p++)
            for (int e = s.itemE[i]; e < s.itemE[i + 1]; e++)
                if (ef[e].ok && (ef[e].timing == 0 || ef[e].timing == (p == 0 ? 10 : t)))
                    l.Add(e * 2 + p);
            return l.ToArray();
        }
        s.defMelee = Def(8);
        s.defRanged = Def(9);
        s.act = act;
        return s;
    }
}
