using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SoulDecide;

// 战斗引擎：每 0.01 秒一步，按固定顺序结算出手、触发、增减益和疲劳；随机数的用量和次序也算准，同一种子结果唯一。每个线程一个实例
public sealed class Fight
{
    const int NB = 24; // 增益编号：101..108→0..7，201..203→8..10，1001..1007→11..17，2001..2004→18..21，10→22，其他→23
    const int CritRes = 0,
        StunRes = 2,
        StamRegen = 3,
        DmgRed = 4,
        HealAmp = 5,
        FireDmg = 6,
        RemRes = 7,
        HealRed = 8,
        IncDmg = 9,
        Block = 10,
        Regen = 11,
        Overheat = 12,
        Drain = 13,
        Focus = 14,
        SP = 15,
        Strength = 16,
        Counter = 17,
        Poison = 18,
        Cold = 19,
        Dark = 20,
        Bleed = 21;

    static int BI(int id) =>
        id >= 101 && id <= 108 ? id - 101
        : id >= 201 && id <= 203 ? id - 193
        : id >= 1001 && id <= 1007 ? id - 990
        : id >= 2001 && id <= 2004 ? id - 1983
        : id == 10 ? 22
        : 23;

    sealed class BL
    {
        public float[] a = new float[16],
            e = new float[16];
        public int n;

        public void Add(float x, float ex)
        {
            if (ex < 0 && n > 0 && e[n - 1] < 0)
            {
                a[n - 1] += x;
                return;
            }
            if (n == a.Length)
            {
                Array.Resize(ref a, n * 2);
                Array.Resize(ref e, n * 2);
            }
            a[n] = x;
            e[n++] = ex;
        }

        public void Del(int i)
        {
            n--;
            for (int j = i; j < n; j++)
            {
                a[j] = a[j + 1];
                e[j] = e[j + 1];
            }
        }
    }

    struct TA
    {
        public float at,
            a;
        public int kind,
            u,
            i;
    }

    sealed class P
    {
        public int hp,
            max,
            guard,
            flat,
            reduce;
        public float st,
            stInc,
            pct,
            crit,
            invUntil,
            stunUntil,
            next;
        public bool inv,
            stun,
            dirty;
        public float[] b = new float[NB];
        public BL[] l = new BL[NB];
        public int[] bonus = new int[NB];
        public int totGain,
            totDeb,
            totRem;
        public int[] gain = new int[NB],
            deb = new int[NB],
            rem = new int[NB];
        public TA[] ta = new TA[32];
        public int nta;
        public uint has;
        public Team s;
        public int nu;
        public float[] prog = new float[64],
            nextp = new float[64],
            rate = new float[64],
            haste = new float[64],
            cost = new float[64],
            dmg = new float[64],
            fin = new float[64],
            cc = new float[64],
            hr = new float[64];
        public int[] c1 = new int[64 * 4],
            c2 = new int[64 * 4]; // 连携次数 / 连携命中次数
        public int[] actN = new int[128],
            hitN = new int[128];
        public int[] cnt = new int[512],
            before = new int[513],
            used = new int[512 * 4];

        public P()
        {
            for (int i = 0; i < NB; i++)
                l[i] = new BL();
        }

        public void Reset(Team x, int h)
        {
            s = x;
            nu = x.nu;
            hp = max = h;
            guard = flat = reduce = 0;
            st = Cap;
            pct = crit = 0;
            inv = stun = false;
            invUntil = stunUntil = -1f;
            next = float.MaxValue;
            Array.Clear(b, 0, NB);
            for (int i = 0; i < NB; i++)
                l[i].n = 0;
            has = 0;
            Array.Clear(bonus, 0, NB);
            totGain = totDeb = totRem = 0;
            Array.Clear(gain, 0, NB);
            Array.Clear(deb, 0, NB);
            Array.Clear(rem, 0, NB);
            nta = 0;
            stInc = Reg / 100f * (1f + 0f);
            Array.Clear(prog, 0, 64);
            Array.Clear(nextp, 0, 64);
            Array.Clear(rate, 0, 64);
            Array.Clear(haste, 0, nu);
            Array.Copy(x.cost, cost, nu);
            Array.Clear(dmg, 0, nu);
            Array.Clear(fin, 0, nu);
            Array.Clear(cc, 0, nu);
            Array.Clear(hr, 0, nu);
            Array.Clear(c1, 0, nu * 4);
            Array.Clear(c2, 0, nu * 4);
            Array.Clear(actN, 0, x.ni);
            Array.Clear(hitN, 0, x.ni);
            int ne = x.ne;
            Array.Clear(cnt, 0, ne);
            Array.Clear(used, 0, ne * 4);
            for (int i = 0; i <= ne; i++)
                before[i] = i;
            dirty = true;
        }
    }

    readonly P[] p = { new P(), new P() };
    RandomStream rs;
    ulong[] rv;
    ushort[] rk;
    int cur;
    float now;
    bool live,
        gStack,
        gStun,
        gExtra;

    // 耐力统计（不影响结果）：出手次数、耐力不够作废的次数、应付耐力、没付得起的耐力
    public readonly int[] tryN = new int[2],
        missN = new int[2];
    public readonly float[] owe = new float[2],
        lack = new float[2];
    public int hpB,
        hpR,
        maxB,
        maxR,
        ticks;
    public bool win,
        timeout;
    public int RngUsed => cur;

    // 时间、疲劳、每秒结算这三样和战斗内容无关，预先按单精度逐步累加算好
    static readonly float[] time = new float[60002];
    static readonly int[] fat = new int[60002];
    static readonly bool[] pulse = new bool[60002],
        special = new bool[60002];
    static readonly float Cap = (float)Tables.Stamina * 0.001f,
        Reg = (float)Tables.StaminaRegen * 0.001f; // 50000*0.001f 不是整 50，要照单精度算

    static Fight()
    {
        float t = 0,
            acc = 0,
            next = 0,
            dm = 0;
        bool on = false;
        float start = (float)Tables.FatigueStart * 0.01f,
            iv = (float)Tables.FatigueInterval * 0.01f;
        for (int i = 1; i <= 60001; i++)
        {
            t += 0.01f;
            time[i] = t;
            if (!on && t >= start)
            {
                on = true;
                dm = Tables.FatigueDamage;
                next = t + iv;
            }
            if (on && t >= next)
            {
                double c = Math.Ceiling((double)dm);
                fat[i] = c > 1e9 ? 1000000000 : (int)c;
                dm *= 1f + (float)Tables.FatigueGrowth / 100f;
                next += iv;
            }
            acc += 0.01f;
            if (acc >= 1f)
            {
                acc -= 1f;
                pulse[i] = true;
            }
            special[i] = pulse[i] || fat[i] > 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Rnd(float f) => (int)Math.Round((double)f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    float F01() => (float)(uint)rv[cur++] / 4.2949673E+09f;

    int Range(int n) => n <= 0 ? 0 : (int)(rv[cur++] % (ulong)n);

    // 每一步开始前保证后面还有足够的随机数；随机阵容实测一步最多用九千个
    void Need()
    {
        if (cur + StepReserve > rk.Length)
        {
            rs.Grow(cur + StepReserve + 6000);
            rk = rs.k;
            rv = rs.v;
        }
    }

    const int StepReserve = 16000;

    public bool Run(Team blue, Team red, int hb, int hr, RandomStream stream)
    {
        rs = stream;
        rk = rs.k;
        rv = rs.v;
        cur = 0; // 先读 k 再读 v：增长时先写 v，这样 v 不会比 k 短
        for (int i = 0; i < 2; i++)
        {
            tryN[i] = missN[i] = 0;
            owe[i] = lack[i] = 0;
        }
        now = 0;
        live = gStack = gStun = gExtra = false;
        var a = p[0];
        var b = p[1];
        a.Reset(blue, hb);
        b.Reset(red, hr);
        Need();
        Constant(0);
        Constant(1);
        live = true;
        Fire(0, 5);
        Fire(1, 5);
        int t;
        timeout = true;
        for (t = 1; t <= 60000; t++)
        {
            if (a.nu <= 16 && b.nu <= 16 && a.hp > 0 && b.hp > 0)
                t = Idle(a, b, t);
            now = time[t];
            int f = fat[t];
            if (f > 0)
            {
                Hurt(a, f, false);
                Hurt(b, f, false);
                if (a.hp <= 0 || b.hp <= 0)
                {
                    timeout = false;
                    break;
                }
            }
            bool pl = pulse[t];
            TickSide(0, pl);
            TickSide(1, pl);
            if (a.hp <= 0 || b.hp <= 0)
            {
                timeout = false;
                break;
            }
        }
        if (t > 60000)
            t = 60000;
        ticks = t;
        hpB = a.hp;
        hpR = b.hp;
        maxB = a.max;
        maxR = b.max;
        win = !timeout && b.hp <= 0;
        return win;
    }

    // 没有任何事件的步一口气走完（只有出手进度和耐力在涨，逐步累加，浮点结果不变）；返回下一个有事发生的步
    static int Idle(P a, P b, int t)
    {
        if (a.dirty)
            Recalc(a);
        if (b.dirty)
            Recalc(b);
        float nx = Math.Min(a.next, b.next);
        ref float tm = ref MemoryMarshal.GetArrayDataReference(time);
        ref bool sp = ref MemoryMarshal.GetArrayDataReference(special);
        ref var pa = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetArrayDataReference(a.prog));
        ref var pb = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetArrayDataReference(b.prog));
        ref var ra = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetArrayDataReference(a.rate));
        ref var rb = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetArrayDataReference(b.rate));
        var z = Vector256<float>.Zero;
        var a0 = pa;
        var a1 = Unsafe.Add(ref pa, 1);
        var b0 = pb;
        var b1 = Unsafe.Add(ref pb, 1);
        var A0 = a.stun ? z : ra;
        var A1 = a.stun ? z : Unsafe.Add(ref ra, 1);
        var B0 = b.stun ? z : rb;
        var B1 = b.stun ? z : Unsafe.Add(ref rb, 1);
        var one = Vector256.Create(1f);
        var st = Vector128.Create(a.st, b.st, 0f, 0f);
        var inc = Vector128.Create(a.stInc, b.stInc, 0f, 0f);
        var cap = Vector128.Create(Cap);
        while (t < 60000 && !Unsafe.Add(ref sp, t) && Unsafe.Add(ref tm, t) < nx)
        {
            var x0 = a0 + A0;
            var x1 = a1 + A1;
            var y0 = b0 + B0;
            var y1 = b1 + B1;
            if (
                Vector256.GreaterThanOrEqual(Vector256.Max(Vector256.Max(x0, x1), Vector256.Max(y0, y1)), one).ExtractMostSignificantBits()
                != 0
            )
                break;
            a0 = x0;
            a1 = x1;
            b0 = y0;
            b1 = y1;
            st = Vector128.Min(st + inc, cap);
            t++;
        }
        pa = a0;
        Unsafe.Add(ref pa, 1) = a1;
        pb = b0;
        Unsafe.Add(ref pb, 1) = b1;
        a.st = st.GetElement(0);
        b.st = st.GetElement(1);
        return t;
    }

    void Constant(int s)
    {
        foreach (var (c, r) in p[s].s.cons)
            Effects(s, c, r);
    }

    static void Recalc(P q)
    {
        q.dirty = false;
        float h = (q.b[Overheat] - q.b[Cold]) * 0.02f;
        var cd = q.s.cd;
        for (int i = 0; i < q.nu; i++)
        {
            float c = cd[i];
            if (c <= 0f)
                continue;
            float n3 = h + q.haste[i];
            float n2 = !(n3 > 0f) ? c * (1f - n3) : c / (1f + n3);
            float n4 = c * 0.1f;
            if (n2 < n4)
                n2 = n4;
            q.rate[i] = 0.01f / n2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void TickSide(int s, bool pl)
    {
        var q = p[s];
        if (!q.stun)
        {
            if (q.dirty)
                Recalc(q);
            ref float pr = ref MemoryMarshal.GetArrayDataReference(q.prog);
            ref float ra = ref MemoryMarshal.GetArrayDataReference(q.rate);
            ref float nx = ref MemoryMarshal.GetArrayDataReference(q.nextp);
            var one = Vector256.Create(1f);
            uint m = 0;
            for (int i = 0; i < q.nu; i += 8)
            {
                var v =
                    Unsafe.As<float, Vector256<float>>(ref Unsafe.Add(ref pr, i))
                    + Unsafe.As<float, Vector256<float>>(ref Unsafe.Add(ref ra, i));
                Unsafe.As<float, Vector256<float>>(ref Unsafe.Add(ref nx, i)) = v;
                m |= Vector256.GreaterThanOrEqual(v, one).ExtractMostSignificantBits();
            }
            if (m == 0)
            {
                var z = q.prog;
                q.prog = q.nextp;
                q.nextp = z;
            }
            else
                Slow(s, q);
        }
        if (now >= q.next)
            Expire(q);
        if (pl)
        {
            float g = q.b[Regen];
            if (g > 0f)
                Heal(s, Rnd(g));
            g = q.b[Poison];
            if (g > 0f)
                Hurt(q, Rnd(g), false);
        }
        float x = q.st + q.stInc;
        q.st = x < Cap ? x : Cap;
    }

    void Slow(int s, P q)
    {
        Need();
        var cd = q.s.cd;
        for (int i = 0; i < q.nu; i++)
        {
            if (cd[i] <= 0f || q.stun)
                continue;
            if (q.dirty)
                Recalc(q);
            float x = q.prog[i] + q.rate[i];
            q.prog[i] = x;
            if (x < 1f)
                continue;
            float need = q.cost[i] * (1f + q.b[Bleed] * 0.02f);
            tryN[s]++;
            owe[s] += need;
            if (q.st >= need)
            {
                q.st -= need;
                Activate(s, i);
            }
            else
            {
                missN[s]++;
                lack[s] += need;
            }
            q.prog[i] -= 1f;
        }
    }

    void Activate(int s, int u)
    {
        var q = p[s];
        var sd = q.s;
        FireItem(s, sd.uItem[u], 1);
        foreach (int e in sd.uEquip[u])
            FireItem(s, e, 13);
        foreach (int t in sd.uTile[u])
            FireItem(s, t, 12);
        foreach (int t in sd.uSyn[u])
            FireItem(s, t, 7);
        bool hit = Attack(s, u);
        foreach (var (k, t) in sd.uBack[u])
        {
            q.c1[k * 4 + t]++;
            if (hit)
                q.c2[k * 4 + t]++;
            FireItem(s, sd.uItem[k], 7);
        }
    }

    bool Attack(int s, int u)
    {
        var q = p[s];
        var o = p[1 - s];
        var sd = q.s;
        if (sd.min[u] == 0f || sd.max[u] == 0f)
            return false;
        bool me = sd.melee[u];
        int it = sd.uItem[u];
        FireItem(s, it, 10);
        FireItem(s, it, me ? 8 : 9);
        float lo = sd.min[u];
        float n = lo + F01() * (sd.max[u] - lo) + q.dmg[u];
        bool cr = F01() < q.cc[u] + q.crit;
        float n2 = cr ? 1.5f : 1f,
            n3 = 1f + q.fin[u];
        int d = Rnd(n * n2 * n3 * 1f);
        d += Rnd(q.b[Strength]);
        d += q.flat;
        if (q.pct != 0f)
            d = Rnd((float)d * (1f + q.pct));
        float h = sd.hit[u] + q.hr[u] + (q.b[Focus] - q.b[Dark]) * 0.05f;
        h =
            h < 0f ? 0f
            : h > 1f ? 1f
            : h;
        bool hit = !(sd.max[u] > 0f) || F01() < h;
        if (!hit)
            return false;
        if (cr)
        {
            float r = o.b[CritRes] / 100f;
            if (r > 0f && F01() < r)
                d = Rnd((float)d / 1.5f);
        }
        FireItem(s, it, 11);
        Defend(1 - s, me);
        d = Hurt(o, d, false);
        q.hitN[it]++;
        Fire(0, 3);
        Fire(1, 3);
        FireItem(s, it, 2);
        foreach (int e in sd.uEquip[u])
            FireItem(s, e, 14);
        if (me)
        {
            float v = q.b[Drain];
            if (v > 0f)
                Heal(s, Rnd(v < d ? v : d));
            v = o.b[Counter];
            if (v > 0f)
                Hurt(q, Rnd(v < d ? v : d), false);
        }
        return true;
    }

    int Hurt(P q, int d, bool raw)
    {
        if (q.inv && (q.invUntil < 0f || now < q.invUntil))
            return 0;
        float a = q.b[DmgRed];
        if (a != 0f)
            d = Rnd((float)d * (1f - a / 100f));
        else if (d > 0xffffff)
            d = Rnd((float)d);
        a = q.b[IncDmg];
        if (a != 0f)
            d = Rnd((float)d * (1f + a / 100f));
        if (q.reduce > 0)
        {
            d = Math.Max(0, d - q.reduce);
            q.reduce = 0;
        }
        int r = d;
        if (q.guard > 0 && !raw)
        {
            int g = Math.Min(q.guard, d);
            q.guard -= g;
            d -= g;
        }
        q.hp -= d;
        return r;
    }

    void Heal(int s, int v)
    {
        var q = p[s];
        float a = q.b[HealAmp] / 100f,
            r = q.b[HealRed] / 100f;
        v = Rnd((float)v * (1f + a - r));
        q.hp = Math.Min(q.hp + v, q.max);
        if ((q.has >> FireDmg & 1) != 0)
            Hurt(p[1 - s], Rnd((float)v * q.b[FireDmg] / 100f), false);
    }

    // ---- 技能触发 ----
    void Fire(int s, int timing)
    {
        var q = p[s];
        var sd = q.s;
        var m = sd.match[timing];
        var bf = q.before;
        int pos = 0;
        var ef = sd.eff;
        for (int j = 0; j < m.Length; j++)
        {
            int e = m[j];
            cur += bf[e] - bf[pos];
            pos = e + 1;
            var c = ef[e];
            if (c.limit > 0 && q.cnt[e] >= c.limit)
                continue;
            int roll = rk[cur++];
            if (c.ratio > 0 && roll >= c.ratio)
                continue;
            Exec(s, e, c);
        }
        cur += bf[sd.ne] - bf[pos];
    }

    void Defend(int s, bool me)
    {
        var q = p[s];
        var sd = q.s;
        var m = me ? sd.defMelee : sd.defRanged;
        var bf = q.before;
        var ie = sd.itemE;
        var ef = sd.eff;
        int pi = 0,
            pp = 0,
            pe = 0;
        for (int j = 0; j < m.Length; j++)
        {
            int e = m[j] >> 1,
                ps = m[j] & 1,
                i = sd.effItem[e];
            cur += bf[ie[i]] + ps * (bf[ie[i + 1]] - bf[ie[i]]) + bf[e] - (bf[ie[pi]] + pp * (bf[ie[pi + 1]] - bf[ie[pi]]) + bf[pe]);
            pi = i;
            pp = ps;
            pe = e + 1;
            var c = ef[e];
            if (c.limit > 0 && q.cnt[e] >= c.limit)
                continue;
            int roll = rk[cur++];
            if (c.ratio > 0 && roll >= c.ratio)
                continue;
            Exec(s, e, c);
        }
        if (m.Length == 0)
        {
            cur += 2 * bf[sd.ne];
            return;
        }
        cur += 2 * bf[sd.ne] - (bf[ie[pi]] + pp * (bf[ie[pi + 1]] - bf[ie[pi]]) + bf[pe]);
    }

    void FireItem(int s, int it, int timing)
    {
        var q = p[s];
        var sd = q.s;
        int a = sd.itemE[it],
            b = sd.itemE[it + 1];
        if (a == b)
            return;
        var bf = q.before;
        if ((sd.itemMask[it] >> timing & 1) == 0)
        {
            cur += bf[b] - bf[a];
            return;
        }
        for (int e = a; e < b; e++)
        {
            var c = sd.eff[e];
            if (c.limit > 0 && q.cnt[e] >= c.limit)
                continue;
            int roll = rk[cur++];
            if (!c.ok || (c.timing != 0 && c.timing != timing))
                continue;
            if (c.ratio > 0 && roll >= c.ratio)
                continue;
            Exec(s, e, c);
        }
    }

    void Exec(int s, int e, Skill c)
    {
        var q = p[s];
        int n = c.ct.Length == 0 ? 1 : Cond(s, e, c);
        if (n <= 0)
            return;
        if (c.limit > 0)
        {
            int left = c.limit - q.cnt[e];
            if (left <= 0)
                return;
            if (n > left)
                n = left;
        }
        int it = q.s.effItem[e];
        var r = q.s.effRow[e];
        for (int i = 0; i < n; i++)
        {
            Effects(s, c, r);
            if (++q.cnt[e] == c.limit)
                for (int x = e + 1; x <= q.s.ne; x++)
                    q.before[x]--;
            q.actN[it]++;
        }
        if (c.ct.Length > 0)
            After(s, e, c, n);
    }

    int Total(P q, int type, int id)
    {
        int i;
        switch (type)
        {
            case 30:
                if (id == 1000 || id == 2000)
                    return q.totRem;
                i = BI(id);
                return i == 23 ? 0 : q.rem[i];
            case 31:
                if (id == 1000 || id == 2000)
                    return q.totDeb;
                i = BI(id);
                return i == 23 ? 0 : q.deb[i];
            default:
                if (id == 1000 || id == 2000)
                    return q.totGain;
                i = BI(id);
                return i == 23 ? 0 : q.gain[i];
        }
    }

    int Cond(int s, int e, Skill c)
    {
        var q = p[s];
        bool and = c.and,
            ok = and,
            hasC = false;
        int num = and ? int.MaxValue : 0;
        for (int i = 0; i < c.ct.Length; i++)
        {
            int t = c.ct[i],
                a = c.c1[i],
                b = c.c2[i];
            if (t >= 30 && t <= 32)
            {
                hasC = true;
                int n2 = 0;
                if (b > 0)
                {
                    int left = Total(q, t, a) - q.used[e * 4 + c.cs[i]];
                    n2 = left < b ? 0 : left / b;
                }
                bool y = n2 >= 1;
                if (and)
                {
                    ok = ok && y;
                    if (!ok)
                        return 0;
                    if (n2 < num)
                        num = n2;
                }
                else
                {
                    ok = ok || y;
                    if (y && n2 > num)
                        num = n2;
                }
                continue;
            }
            bool z = Test(s, e, t, a, b);
            if (and)
            {
                ok = ok && z;
                if (!ok)
                    return 0;
            }
            else
            {
                ok = ok || z;
                if (z && num < 1)
                    num = 1;
            }
        }
        if (!ok)
            return 0;
        if (!hasC)
            return 1;
        int r =
            !and ? num
            : num == int.MaxValue ? 1
            : num;
        return r >= 1 ? r : 0;
    }

    static float MaxHeld(P q, bool deb)
    {
        float n = 0;
        int a = deb ? 18 : 11,
            b = deb ? 21 : 17;
        for (int i = a; i <= b; i++)
            if (q.b[i] > n)
                n = q.b[i];
        return n;
    }

    static int SumHeld(P q, bool deb)
    {
        int n = 0;
        int a = deb ? 18 : 11,
            b = deb ? 21 : 17;
        for (int i = a; i <= b; i++)
            n += (int)q.b[i];
        return n;
    }

    static float Held(P q, int id) =>
        id == 1000 ? SumHeld(q, false)
        : id == 2000 ? SumHeld(q, true)
        : id == 10000 ? MaxHeld(q, false)
        : id == 20000 ? MaxHeld(q, true)
        : q.b[BI(id)];

    bool Test(int s, int e, int t, int a, int b)
    {
        var q = p[s];
        var o = p[1 - s];
        int it = q.s.effItem[e],
            u = it - q.s.nt;
        bool un = u >= 0 && u < q.nu;
        switch (t)
        {
            case 0:
                return true;
            case 1:
                return Held(q, a) >= (float)b;
            case 2:
                return Held(o, a) >= (float)b;
            case 3:
                return a > 0 && q.totGain >= a;
            case 4:
                return a > 0 && o.totGain >= a;
            case 5:
                return q.max > 0 && q.hp * 10000 / q.max >= a;
            case 6:
                return o.max > 0 && o.hp * 10000 / o.max >= a;
            case 7:
                return q.max <= 0 || q.hp * 10000 / q.max <= a;
            case 8:
                return o.max <= 0 || o.hp * 10000 / o.max <= a;
            case 10:
                return q.actN[it] >= a;
            case 11:
            case 12:
            case 13:
                return un && q.c1[u * 4 + t - 10] >= a;
            case 20:
                return q.hitN[it] >= a;
            case 21:
            case 22:
            case 23:
                return un && q.c2[u * 4 + t - 20] >= a;
            case 25:
            case 26:
            case 27:
                return un && q.s.act[u * 5 + t - 24] >= a;
            case 29:
                return un && q.s.act[u * 5 + 1] + q.s.act[u * 5 + 2] + q.s.act[u * 5 + 3] + q.s.act[u * 5 + 4] >= a;
            default:
                return true;
        }
    }

    void After(int s, int e, Skill c, int n)
    {
        var q = p[s];
        int it = q.s.effItem[e],
            u = it - q.s.nt;
        bool un = u >= 0 && u < q.nu;
        for (int i = 0; i < c.ct.Length; i++)
        {
            int t = c.ct[i],
                a = c.c1[i],
                b = c.c2[i];
            switch (t)
            {
                case 10:
                    if (a > 0 && q.actN[it] >= a)
                        q.actN[it] = 0;
                    break;
                case 20:
                    if (a > 0 && q.hitN[it] >= a)
                        q.hitN[it] = 0;
                    break;
                case 11:
                case 12:
                case 13:
                    if (un && a > 0 && q.c1[u * 4 + t - 10] >= a)
                        q.c1[u * 4 + t - 10] = 0;
                    break;
                case 21:
                case 22:
                case 23:
                    if (un && a > 0 && q.c2[u * 4 + t - 20] >= a)
                        q.c2[u * 4 + t - 20] = 0;
                    break;
                case 30:
                case 31:
                case 32:
                    if (b > 0)
                    {
                        int k = e * 4 + c.cs[i];
                        int have = q.used[k],
                            m = (Total(q, t, a) - have) / b;
                        if (m > n)
                            m = n;
                        if (m > 0)
                            q.used[k] = have + m * b;
                    }
                    break;
            }
        }
    }

    void Effects(int s, Skill c, Target[] r)
    {
        if (c.rows.Length == 0)
            return;
        if (c.pick == 0)
        {
            for (int i = 0; i < r.Length; i++)
                Row(s, c.rows[i], ref r[i]);
        }
        else
        {
            int i = Range(r.Length);
            Row(s, c.rows[i], ref r[i]);
        }
    }

    int Count(int s, int c)
    {
        P q = p[s];
        switch (c)
        {
            case 1000:
                return SumHeld(q, false);
            case 2000:
                return SumHeld(q, true);
            case 3000:
                return SumHeld(p[1 - s], false);
            case 4000:
                return SumHeld(p[1 - s], true);
            case 3003:
                return (int)p[1 - s].b[Focus];
        }
        if (c > 3000)
        {
            q = p[1 - s];
            c -= 2000;
        }
        return (int)q.b[BI(c)];
    }

    void Row(int s, EffectLine w, ref Target t)
    {
        int n = t.fix >= 0 ? t.fix : Count(s, w.cnt);
        if (n <= 0)
            return;
        switch (t.kind)
        {
            case 0:
                ToPlayer(s, w, s, n);
                break;
            case 1:
                ToPlayer(s, w, 1 - s, n);
                break;
            case 2:
                foreach (int u in t.list)
                    ToUnit(s, w, s, u, n);
                break;
            default:
                foreach (int u in p[1 - s].s.tagUnits[t.list[0]])
                    ToUnit(s, w, 1 - s, u, n);
                break;
        }
    }

    static float Amt(int sub, int v) => sub == 0 || sub == 1 ? (float)v * 0.1f : (float)sub * 0.1f;

    void Later(P q, int v2, int kind, int u, float a, int i)
    {
        float d = (float)v2 * 0.01f;
        if (d <= 0f)
            return;
        if (q.nta == q.ta.Length)
            Array.Resize(ref q.ta, q.nta * 2);
        float at = now + d;
        q.ta[q.nta++] = new TA
        {
            at = at,
            kind = kind,
            u = u,
            a = a,
            i = i,
        };
        if (at < q.next)
            q.next = at;
    }

    void ToUnit(int s, EffectLine w, int us, int u, int n)
    {
        var q = p[us];
        int num = w.val * n,
            v2 = w.val2;
        switch (w.type)
        {
            case 1:
            case 22:
            case 23:
            {
                float x = Amt(w.sub, w.val) * (float)n;
                if (w.sub == 1)
                    q.dmg[u] = x;
                else
                    q.dmg[u] += x;
                if (w.type == 1 && v2 > 0)
                    Later(q, v2, 0, u, x, 0);
                break;
            }
            case 2:
            {
                float x = (float)num / 100f;
                if (w.sub == 1)
                    q.haste[u] = 0f - x;
                else
                    q.haste[u] -= x;
                q.dirty = true;
                if (v2 > 0)
                    Later(q, v2, 1, u, x, 0);
                break;
            }
            case 3:
            {
                float x = (float)num / 100f;
                if (w.sub == 1)
                    q.haste[u] = x;
                else
                    q.haste[u] += x;
                q.dirty = true;
                if (v2 > 0)
                    Later(q, v2, 2, u, x, 0);
                break;
            }
            case 9:
                for (int i = 0; i < n; i++)
                {
                    if (gExtra)
                        continue;
                    gExtra = true;
                    Attack(us, u);
                    gExtra = false;
                }
                break;
            case 10:
                q.cost[u] += (float)num / 1000f;
                break;
            case 11:
            {
                float x = q.cost[u] - (float)num / 1000f;
                q.cost[u] = 0f > x ? 0f : x;
                break;
            }
            case 26:
                q.fin[u] += (float)num / 100f;
                break;
            case 27:
            {
                float x = (float)num / 100f;
                q.cc[u] += x;
                if (v2 > 0)
                    Later(q, v2, 3, u, x, 0);
                break;
            }
            case 29:
            {
                float x = (float)num / 100f;
                q.hr[u] += x;
                if (v2 > 0)
                    Later(q, v2, 4, u, x, 0);
                break;
            }
            default:
                ToPlayer(s, w, us, n);
                break;
        }
    }

    void Set(P q, int i, float v)
    {
        q.b[i] = v;
        if (i == Overheat || i == Cold)
            q.dirty = true;
        else if (i == StamRegen)
            q.stInc = Reg / 100f * (1f + v / 100f);
    }

    void AddBuff(int ps, int i, float v, float dur)
    {
        var q = p[ps];
        if ((q.has >> Block & 1) != 0)
        {
            float c = q.b[Block] / 100f;
            if (F01() < c)
                return;
        }
        float ex = dur > 0f ? now + dur : -1f;
        var l = q.l[i];
        q.has |= 1u << i;
        if (i >= 11 && i <= 21)
        {
            l.Add(v, ex);
            Set(q, i, q.b[i] + v);
        }
        else
        {
            l.n = 0;
            l.Add(v, ex);
            Set(q, i, v);
        }
        if (ex > 0f && ex < q.next)
            q.next = ex;
        if (i >= 11 && i <= 21)
            StackChange();
    }

    float TakeBuff(int ps, int i, float amt)
    {
        var q = p[ps];
        if ((q.has >> RemRes & 1) != 0)
        {
            float c = q.b[RemRes] / 100f;
            if (F01() < c)
                return 0f;
        }
        if ((q.has >> i & 1) == 0)
            return 0f;
        float r;
        var l = q.l[i];
        bool stack = i >= 11 && i <= 21;
        if (stack && amt > 0f)
        {
            float left = amt,
                v = q.b[i];
            while (left > 0f && l.n > 0)
            {
                float a = l.a[0];
                if (a <= left)
                {
                    left -= a;
                    v -= a;
                    l.Del(0);
                }
                else
                {
                    l.a[0] = a - left;
                    v -= left;
                    left = 0f;
                }
            }
            r = amt - left;
            if (l.n == 0)
            {
                q.has &= ~(1u << i);
                v = 0f;
            }
            else if (v < 0f)
                v = 0f;
            Set(q, i, v);
        }
        else
        {
            r = Math.Max(q.b[i], amt);
            l.n = 0;
            q.has &= ~(1u << i);
            Set(q, i, 0f);
        }
        if (stack)
            StackChange();
        return r;
    }

    void StackChange()
    {
        if (!live || gStack)
            return;
        gStack = true;
        Fire(0, 4);
        Fire(1, 4);
        gStack = false;
    }

    void Expire(P q)
    {
        float nx = float.MaxValue;
        uint h = q.has;
        for (int i = 0; h != 0; i++, h >>= 1)
        {
            if ((h & 1) == 0)
                continue;
            var l = q.l[i];
            bool ch = false;
            float v = q.b[i];
            for (int k = l.n - 1; k >= 0; k--)
                if (l.e[k] > 0f)
                {
                    if (now >= l.e[k])
                    {
                        v -= l.a[k];
                        l.Del(k);
                        ch = true;
                    }
                    else if (l.e[k] < nx)
                        nx = l.e[k];
                }
            if (l.n == 0)
            {
                q.has &= ~(1u << i);
                Set(q, i, 0f);
            }
            else if (ch)
                Set(q, i, v < 0f ? 0f : v);
        }
        for (int k = q.nta - 1; k >= 0; k--)
        {
            var t = q.ta[k];
            if (now >= t.at)
            {
                switch (t.kind)
                {
                    case 0:
                        q.dmg[t.u] -= t.a;
                        break;
                    case 1:
                        q.haste[t.u] += t.a;
                        q.dirty = true;
                        break;
                    case 2:
                        q.haste[t.u] -= t.a;
                        q.dirty = true;
                        break;
                    case 3:
                        q.cc[t.u] -= t.a;
                        break;
                    case 4:
                        q.hr[t.u] -= t.a;
                        break;
                    case 5:
                        q.flat -= t.i;
                        break;
                    case 6:
                        q.crit -= t.a;
                        break;
                    case 7:
                        q.bonus[t.u] -= t.i;
                        break;
                }
                q.nta--;
                for (int j = k; j < q.nta; j++)
                    q.ta[j] = q.ta[j + 1];
            }
            else if (t.at < nx)
                nx = t.at;
        }
        if (q.inv && q.invUntil > 0f)
        {
            if (now >= q.invUntil)
            {
                q.inv = false;
                q.invUntil = -1f;
            }
            else if (q.invUntil < nx)
                nx = q.invUntil;
        }
        if (q.stun && q.stunUntil > 0f)
        {
            if (now >= q.stunUntil)
                q.stun = false;
            else if (q.stunUntil < nx)
                nx = q.stunUntil;
        }
        q.next = nx;
    }

    // 选出受影响的增益；返回个数，写进 res 的 off 起
    readonly int[] res = new int[4096];
    int rp;

    int Pick(P q, int sub, bool deb, bool add)
    {
        int o = rp,
            a = deb ? 18 : 11,
            b = deb ? 21 : 17;
        switch (sub)
        {
            case 1000:
            case 2000:
                if (add)
                {
                    res[rp++] = a + Range(b - a + 1);
                    break;
                }
                for (int i = a; i <= b; i++)
                    if (q.b[i] > 0f)
                        res[rp++] = i;
                if (rp > o)
                {
                    int k = res[o + Range(rp - o)];
                    rp = o;
                    res[rp++] = k;
                }
                break;
            case 10000:
            case 20000:
            {
                float m = 0f;
                for (int i = a; i <= b; i++)
                {
                    float v = q.b[i];
                    if (v <= 0f)
                        continue;
                    if (v > m)
                    {
                        m = v;
                        rp = o;
                        res[rp++] = i;
                    }
                    else if (v == m)
                        res[rp++] = i;
                }
                if (rp == o)
                    res[rp++] = a + Range(b - a + 1);
                else if (rp > o + 1)
                {
                    int k = res[o + Range(rp - o)];
                    rp = o;
                    res[rp++] = k;
                }
                break;
            }
            case 100000:
            case 200000:
                for (int i = a; i <= b; i++)
                    if (add || q.b[i] > 0f)
                        res[rp++] = i;
                break;
            default:
                res[rp++] = BI(sub);
                break;
        }
        return rp - o;
    }

    void ToPlayer(int s, EffectLine w, int ts, int n)
    {
        var me = p[s];
        var q = p[ts];
        int num = w.val * n,
            v2 = w.val2,
            sub = w.sub;
        float dur = v2 > 0 ? (float)v2 * 0.01f : -1f;
        int o = rp;
        switch (w.type)
        {
            case 1:
            case 22:
            case 23:
            {
                float f = Amt(sub, w.val) * (float)n;
                int x = Rnd(f);
                if (sub == 1)
                    me.flat = x;
                else
                    me.flat += x;
                if (w.type == 1 && v2 > 0)
                    Later(me, v2, 5, 0, 0, x);
                break;
            }
            case 4:
            {
                int k = Pick(q, sub, false, true);
                for (int i = 0; i < k; i++)
                {
                    int id = res[o + i];
                    int g = ts == s ? me.bonus[id] : 0;
                    int x = num + num * g;
                    AddBuff(ts, id, x, dur);
                    if (ts == s && x != 0)
                    {
                        me.totGain += x;
                        me.gain[id] += x;
                    }
                }
                break;
            }
            case 5:
            {
                int k = Pick(q, sub, false, false);
                for (int i = 0; i < k; i++)
                {
                    int id = res[o + i];
                    int x = Math.Min(num, Rnd(TakeBuff(ts, id, num)));
                    if (x > 0 && ts != s)
                    {
                        me.totRem += x;
                        me.rem[id] += x;
                    }
                }
                break;
            }
            case 6:
            {
                int k = Pick(q, sub, true, true);
                for (int i = 0; i < k; i++)
                {
                    int id = res[o + i];
                    AddBuff(ts, id, num, dur);
                    if (num != 0)
                    {
                        me.totDeb += num;
                        me.deb[id] += num;
                    }
                }
                break;
            }
            case 7:
            {
                int k = Pick(q, sub, true, false);
                for (int i = 0; i < k; i++)
                    TakeBuff(ts, res[o + i], num);
                break;
            }
            case 12:
                Hurt(q, Rnd((float)num * 0.1f), true);
                break;
            case 13:
            {
                float x = q.st - (float)num / 1000f;
                q.st = 0f > x ? 0f : x;
                break;
            }
            case 14:
            {
                float x = q.st + (float)num / 1000f;
                q.st = x < Cap ? x : Cap;
                break;
            }
            case 15:
                Heal(ts, num);
                break;
            case 16:
            {
                int k = Pick(q, sub, false, false);
                for (int i = 0; i < k; i++)
                {
                    int id = res[o + i];
                    int x = Math.Min(num, Rnd(TakeBuff(ts, id, num)));
                    if (x > 0)
                    {
                        if (ts != s)
                        {
                            me.totRem += x;
                            me.rem[id] += x;
                        }
                        int y = x + x * me.bonus[id];
                        AddBuff(s, id, y, dur);
                        if (y != 0)
                        {
                            me.totGain += y;
                            me.gain[id] += y;
                        }
                    }
                }
                break;
            }
            case 17:
                q.max += num;
                q.hp = Math.Min(q.hp + num, q.max);
                break;
            case 18:
                q.guard += sub == 1 ? Rnd((float)(q.max * num) / 100f) : num;
                break;
            case 19:
                q.guard = Math.Max(0, q.guard - (sub == 1 ? Rnd((float)(q.max * num) / 100f) : num));
                break;
            case 21:
                q.reduce += num;
                break;
            case 24:
            {
                float d = (float)num * 0.01f,
                    r = q.b[StunRes] / 100f;
                if (r > 0f && F01() < r)
                    break;
                q.stun = true;
                q.stunUntil = d > 0f ? now + d : -1f;
                if (q.stunUntil > 0f && q.stunUntil < q.next)
                    q.next = q.stunUntil;
                if (live && !gStun)
                {
                    gStun = true;
                    Fire(1 - ts, 15);
                    gStun = false;
                }
                break;
            }
            case 25:
            {
                int k = Pick(q, sub, false, false);
                for (int i = 0; i < k; i++)
                    if (!(q.b[res[o + i]] <= 0f))
                        TakeBuff(ts, res[o + i], num);
                break;
            }
            case 26:
                me.pct += (float)num / 100f;
                break;
            case 27:
            {
                float x = (float)num / 100f;
                me.crit += x;
                if (v2 > 0)
                    Later(me, v2, 6, 0, x, 0);
                break;
            }
            case 28:
                AddBuff(ts, BI(sub), (float)num / 100f, dur);
                break;
            case 30:
            {
                int id = BI(sub);
                me.bonus[id] += num;
                if (v2 > 0)
                    Later(me, v2, 7, id, 0, num);
                break;
            }
            case 31:
                q.guard += (int)Math.Floor((double)((float)(q.max * num) / 100f));
                break;
            case 32:
            {
                float d = (float)num * 0.01f;
                q.inv = true;
                q.invUntil = d > 0f ? now + d : -1f;
                if (q.invUntil > 0f && q.invUntil < q.next)
                    q.next = q.invUntil;
                break;
            }
        }
        rp = o;
    }
}
