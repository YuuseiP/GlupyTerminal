# 第 2 步：python -I tools/obf/apply.py remap.json tools  —— 按 remap.json 原地替换 tools/*.cs 的混淆名（先备份 tools）
# 按 remap.json 把 tools/*.cs 里的旧混淆名换成新名（整段名字精确替换），打印每个文件换了几处
import io, json, re, sys, glob, os
sys.stdout.reconfigure(encoding='utf-8')
MAP = json.load(io.open(sys.argv[1], encoding='utf-8'))['map']
SRC = sys.argv[2]
OB = re.compile(r'[ἀ-῿]{5,}')
missing = set()
for f in sorted(glob.glob(os.path.join(SRC, '*.cs'))):
    s = io.open(f, encoding='utf-8').read()
    count = [0]
    def sub(m):
        r = MAP.get(m.group(0))
        if not r:
            missing.add(m.group(0)); return m.group(0)
        count[0] += 1
        return r['new']
    t = OB.sub(sub, s)
    if t != s:
        io.open(f, 'w', encoding='utf-8', newline='').write(t)
    print(os.path.basename(f), count[0])
print('unmapped', sorted(missing))
