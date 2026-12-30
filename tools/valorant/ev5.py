import sys,json,collections,os,struct; o=sys.argv[1]; import numpy as np
r=json.load(open(o+"/clips.json",encoding="utf-8")); K={"Kill":1,"2K":2,"3K":3,"4K":4,"Ace":5}; L=open(o+"/events.txt",encoding="utf-8").read().split("\n"); print(L[0],L[1]); E=collections.defaultdict(list)
for l in L[2:]:
    if l.strip(): i,t,k=l.split(); E[int(i)].append((float(t),int(k)))
tot=hit=num=dt=dh=0; ex=[];dex=[];miss=[];wrong=[];lag=[]; clips=[int(f[:3]) for f in sorted(os.listdir(o+"/five")) if f.endswith(".bin")]
for i in clips:
    sz=os.path.getsize(f"{o}/five/{i:03d}.bin"); one=8+12288+7200+9216
    with open(f"{o}/five/{i:03d}.bin","rb") as f: f.seek(sz-one); end=struct.unpack("<d",f.read(8))[0]
    own=[e for e in E[i] if e[1]]; used=set(); bm=r[i]["bookmarks"] or []
    for q,k in sorted((b["time"],K[b["name"]]) for b in bm if b["name"] in K):
        if q>end-1: continue
        tot+=1; c=[(abs(e[0]-q-.2),j) for j,e in enumerate(own) if j not in used and -1.2<e[0]-q<2.6]
        if c: j=min(c)[1]; used.add(j); hit+=1; num+=own[j][1]==k; lag.append(own[j][0]-q); wrong+=[(i,q,k,own[j][1])] if own[j][1]!=k else []
        else: miss.append((i,round(q,1),k,[(round(e[0]-q,1),e[1]) for e in own if abs(e[0]-q)<6]))
    ex+=[(i,e[0],e[1]) for j,e in enumerate(own) if j not in used]; dq=[b["time"] for b in bm if b["name"]=="Death" and b["time"]<end-1]; de=[e[0] for e in E[i] if not e[1]]; dt+=len(dq); dh+=sum(any(-1<e-q<2 for e in de) for q in dq); dex+=[(i,e) for e in de if not any(-1<e-q<2 for q in dq)]
print("clips",len(clips),"kills",tot,"found",hit,"number right",num,"lag",np.round(np.percentile(lag,[5,50,95]),2)); print("missed",miss); print("wrong",wrong); print("extra",len(ex),ex); print("deaths",dh,"of",dt,"extra",dex)
json.dump(ex,open(o+"/extra.json","w"))
