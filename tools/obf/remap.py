# 游戏更新后重新对齐插件里的混淆名（第 1 步）。用法：
#   ilspycmd -p -o 旧反编译目录 旧Assembly-CSharp.dll；新 DLL 同样反编译
#   python -I tools/obf/remap.py 旧反编译目录 新反编译目录 tools 输出remap.json [每个名字取几份文件，默认6]
# 旧 DLL 要在更新前留底：captures/build/client-<哈希前8位>/Assembly-CSharp.dll
# 输出里 votes < total 的名字是有分歧的，要人工看 others。
# 旧客户端混淆名 → 新客户端混淆名：按反编译源码逐文件对齐（遮掉混淆名后按行 diff，相同的行逐 token 对上），对齐位置上的混淆名投票。
import os, re, sys, io, json, glob, difflib, collections, hashlib
sys.stdout.reconfigure(encoding='utf-8', line_buffering=True)

OLD = sys.argv[1]; NEW = sys.argv[2]; SRC = sys.argv[3]; OUT = sys.argv[4]
PER_NAME = int(sys.argv[5]) if len(sys.argv) > 5 else 6
OB = re.compile(r'[ἀ-῿]{5,}')
TOK = re.compile(r'[A-Za-z_0-9ἀ-῿]+|"(?:\\.|[^"\\\n])*"|\S')

used = set()
for f in glob.glob(os.path.join(SRC, '*.cs')):
    used.update(OB.findall(io.open(f, encoding='utf-8').read()))
print('used names', len(used))

def files(root):
    out = {}
    for d, _, fs in os.walk(root):
        for f in fs:
            if f.endswith('.cs'):
                p = os.path.join(d, f)
                out[os.path.relpath(p, root).replace('\\', '/')] = p
    return out

old_files = files(OLD); new_files = files(NEW)
text = {}
def read(p):
    if p not in text:
        text[p] = io.open(p, encoding='utf-8', errors='replace').read()
    return text[p]
lines_cache = {}
def lines(p):
    if p not in lines_cache:
        ls = []
        for line in read(p).split('\n'):
            t = TOK.findall(line)
            if t:
                ls.append(t)
        lines_cache[p] = ls
    return lines_cache[p]
def mline(t):
    return '\x01'.join(OB.sub('Ω', x) for x in t)
def mhash(p):
    return hashlib.md5('\n'.join(mline(t) for t in lines(p)).encode('utf-8')).hexdigest()

# 每个名字挑几份含它的旧文件：先定义它的文件（文件名就是它），再按文件从小到大
occ = collections.defaultdict(list)
for rel, p in old_files.items():
    s = read(p)
    for n in set(OB.findall(s)) & used:
        occ[n].append(rel)
chosen = set()
for n in used:
    rels = sorted(occ.get(n, []), key=lambda r: (0 if os.path.basename(r) == n + '.cs' else 1, len(read(old_files[r]))))
    chosen.update(rels[:PER_NAME])
print('chosen old files', len(chosen))

new_ob = {rel: p for rel, p in new_files.items() if OB.search(rel)}
new_index = collections.defaultdict(list)
for rel, p in new_ob.items():
    new_index[(os.path.dirname(rel), mhash(p))].append(rel)
readable_new = {}
def readable(p):
    c = collections.Counter()
    for t in lines(p):
        c.update(x for x in t if not OB.search(x))
    return c

pairs, unpaired = {}, []
for rel in sorted(chosen):
    po = old_files[rel]
    if not OB.search(rel):
        if rel in new_files: pairs[rel] = rel
        else: unpaired.append(rel)
        continue
    cand = new_index.get((os.path.dirname(rel), mhash(po)), [])
    if len(cand) == 1: pairs[rel] = cand[0]
    else: unpaired.append(rel)
print('exact/same-path pairs', len(pairs), 'unpaired', len(unpaired))
for rel in list(unpaired):
    if not OB.search(rel):
        print('NO NEW FILE', rel); continue
    po = old_files[rel]; ra = readable(po); la = len(read(po))
    best, bs = None, 0
    for nrel, pn in new_ob.items():
        if os.path.dirname(nrel) != os.path.dirname(rel): continue
        lb = len(read(pn))
        if lb < la * 0.7 or lb > la * 1.4: continue
        if nrel not in readable_new: readable_new[nrel] = readable(pn)
        rb = readable_new[nrel]
        inter = sum((ra & rb).values()); uni = sum((ra | rb).values())
        s = inter / uni if uni else 0
        if s > bs: best, bs = nrel, s
    if best and bs > 0.8:
        pairs[rel] = best; unpaired.remove(rel)
        print('fuzzy', rel, '->', best, round(bs, 3))
    else:
        print('NO PAIR', rel, best, round(bs, 3))

votes = collections.defaultdict(collections.Counter)
where = collections.defaultdict(set)
for rel, nrel in pairs.items():
    a, b = lines(old_files[rel]), lines(new_files[nrel])
    ma, mb = [mline(t) for t in a], [mline(t) for t in b]
    blocks = [(0, 0, len(a))] if ma == mb else difflib.SequenceMatcher(None, ma, mb, autojunk=False).get_matching_blocks()
    for i, j, n in blocks:
        for k in range(n):
            for x, y in zip(a[i + k], b[j + k]):
                xs, ys = OB.findall(x), OB.findall(y)
                if xs and len(xs) == len(ys):
                    for u, v in zip(xs, ys):
                        if u in used:
                            votes[u][v] += 1; where[u].add(rel)

result = {}
for n in sorted(used):
    c = votes.get(n)
    if not c: result[n] = None; continue
    top, k = c.most_common(1)[0]
    result[n] = {'new': top, 'votes': k, 'total': sum(c.values()), 'others': c.most_common(3)[1:], 'files': sorted(where[n])[:4]}
json.dump({'map': result, 'pairs': pairs, 'unpaired': unpaired}, io.open(OUT, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
bad = [n for n, r in result.items() if r is None or r['votes'] < r['total']]
print('mapped', sum(1 for r in result.values() if r), 'of', len(used), 'conflicts/none', len(bad))
for n in bad:
    print(' ', n, result[n], 'old files:', occ.get(n, [])[:5])
