# 第 4 步（编译过后）：核对靠字符串反射的名字挂在对的类型上（编译器查不到这些）。
#   pwsh -File tools/obf/dumpmeta.ps1 -Dll 新Assembly-CSharp.dll -Out meta.tsv
#   python -I tools/obf/checkrefl.py meta.tsv   （在项目根目录跑）
# BAD = Call/Prop 的类型对不上（类型是变量时也会报，人工看）；CHK = GetField 等，列出这个名字在哪些类型上，人工确认。
import re,glob,io,os,sys,collections
sys.stdout.reconfigure(encoding='utf-8')
META=sys.argv[1]
own=collections.defaultdict(list)   # name -> [(kind,type,extra)]
for line in io.open(META,encoding='utf-8'):
    p=line.rstrip('\n').split('\t')
    if len(p)<4: continue
    own[p[2]].append((p[0],p[1],p[3]))
OB='[\u1f00-\u1fff]{6,}'
def args_of(s,i):
    # s[i]=='(' ; return list of top-level args strings and end index
    depth=0; cur=''; out=[]
    j=i
    while j<len(s):
        ch=s[j]
        if ch in '([{': 
            depth+=1
            if depth>1: cur+=ch
        elif ch in ')]}':
            depth-=1
            if depth==0: out.append(cur.strip()); return out
            cur+=ch
        elif ch==',' and depth==1: out.append(cur.strip()); cur=''
        elif ch=='"':
            k=j+1
            while s[k]!='"': k+= 2 if s[k]==chr(92) else 1
            cur+=s[j:k+1]; j=k
        else: cur+=ch
        j+=1
    return out
for f in sorted(glob.glob('tools/*.cs')):
    s=io.open(f,encoding='utf-8').read()
    consts={m.group(1):m.group(2) for m in re.finditer(r'const string (\w+) = "([^"]*)"',s)}
    if 'AccountSnapshot' not in f:
        a=io.open('tools/AccountSnapshot.cs',encoding='utf-8').read()
        for m in re.finditer(r'const string (\w+) = "([^"]*)"',a): consts.setdefault(m.group(1),m.group(2))
    def val(x):
        x=x.strip()
        if x.startswith('"'): return x.strip('"')
        x=x.split('.')[-1]
        return consts.get(x)
    for m in re.finditer(r'\b(Call|Prop|GetType|GetField|GetMethod|GetProperty|OpsMethod|Single|GameLimit|Field)\s*\(',s):
        fn=m.group(1); a=args_of(s,m.end()-1)
        if not any(re.search(OB,x) for x in a): continue
        ln=s.count('\n',0,m.start())+1
        tag=os.path.basename(f)+':'+str(ln)
        lits=[val(x) for x in a]
        if fn in('Call','Prop') and len(a)>=2:
            T,M=lits[0],lits[1]
            kind='method' if fn=='Call' else 'prop'
            hits=[o for o in own.get(M,[]) if o[0]==kind and o[1]==T]
            pc=sorted(set(o[2].split('|')[0] for o in hits))
            status='OK' if hits else 'BAD'
            print(status,tag,fn,T,M,'nargs',len(a)-2,'params',pc, '' if hits else own.get(M,[])[:4])
        elif fn=='GetType':
            T=lits[0]; ok=any(o[0]=='type' for o in own.get(T,[]))
            print('OK' if ok else 'BAD',tag,'GetType',T)
        else:
            names=[x for x in lits if x and re.fullmatch(OB,x)]
            for n in names:
                o=own.get(n,[])
                print('CHK',tag,fn,n,'->',[(k,t) for k,t,_ in o][:5],'|',s.split('\n')[ln-1].strip()[:140])
