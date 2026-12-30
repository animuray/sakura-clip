import numpy as np,json,cv2,sys,torch,torch.nn as nn,time,re,os
o=sys.argv[1]; r=json.load(open(o+"/clips.json",encoding="utf-8")); K={"Kill":1,"2K":2,"3K":3,"4K":4,"Ace":5}
dev="cuda" if torch.cuda.is_available() else "cpu"; print(dev); torch.manual_seed(0); rng=np.random.default_rng(0)
X=[];T=[];C=[];Y=[]   # Y: 0 none, 1..5 count, -1 unsure
for i,x in enumerate(r):
    d=np.load(f"{o}/npz/{i:03d}.npz"); a=d["a"]; t=d["t"]; m=sorted((b["time"],K[b["name"]]) for b in x["bookmarks"] or [] if b["name"] in K); kn=[b["time"] for b in x["bookmarks"] or [] if b["name"]=="Knife Kill"]
    y=np.zeros(len(t),int)
    if not x["bookmarks"]: y[:]=-1
    for q in [z[0] for z in m]+kn: y[(t>q-1.5)&(t<q+6)]=-1
    for j,(q,k) in enumerate(m):
        e=min(q+2.0,m[j+1][0]-.3 if j+1<len(m) else 1e9); y[(t>=q+.8)&(t<=e)]=k
    X.append(a);T.append(t);C.append(np.full(len(t),i));Y.append(y)
X=np.concatenate(X);T=np.concatenate(T);C=np.concatenate(C);Y=np.concatenate(Y); print(X.shape,np.bincount(Y+1))
X=np.stack([cv2.resize(z,(48,48),interpolation=cv2.INTER_AREA) for z in X]); np.savez(o+"/all.npz",X=X,T=T,C=C,Y=Y)
# группа = день записи: клипы одного матча не попадают и в обучение, и в проверку
day=[re.search(r"\d{4}-\d\d-\d\d",os.path.basename(x["new"])).group() for x in r]; u=sorted(set(day)); perm=rng.permutation(len(u)); fold=np.array([perm[u.index(z)]%5 for z in day]); np.save(o+"/fold.npy",fold); print("days",len(u),"clips per fold",np.bincount(fold))
def net(): 
    def b(i,q,s): return [nn.Conv2d(i,q,3,s,1),nn.BatchNorm2d(q),nn.ReLU()]
    return nn.Sequential(*b(3,12,2),*b(12,24,2),*b(24,32,1),*b(32,48,2),nn.Flatten(),nn.Dropout(.3),nn.Linear(48*36,6))
def aug(x):
    n=len(x); x=x*(1+.3*(torch.rand(n,1,1,1,device=dev)-.5))+.12*(torch.rand(n,3,1,1,device=dev)-.5)
    s=1+.08*(torch.rand(n,device=dev)-.5); th=torch.zeros(n,2,3,device=dev); th[:,0,0]=s;th[:,1,1]=s*(1+.06*(torch.rand(n,device=dev)-.5));th[:,:,2]=.08*(torch.rand(n,2,device=dev)-.5)
    return nn.functional.grid_sample(x,nn.functional.affine_grid(th,x.shape,align_corners=False),align_corners=False,padding_mode="border")
XT=torch.tensor(X).permute(0,3,1,2).float().to(dev)/255-.5
P=np.zeros((len(X),6),np.float32)
def fit(tr,ep=14):
    pos=np.where(tr&(Y>0))[0]; neg=np.where(tr&(Y==0))[0]; m=net().to(dev); opt=torch.optim.AdamW(m.parameters(),2e-3,weight_decay=1e-2); steps=ep*len(pos)*4//256; sc=torch.optim.lr_scheduler.OneCycleLR(opt,4e-3,total_steps=steps)
    w=1/np.maximum(1,np.bincount(Y[pos],minlength=6))**.5; pw=w[Y[pos]]; pw/=pw.sum(); m.train()
    for _ in range(steps):
        ix=np.concatenate([rng.choice(pos,96,p=pw),rng.choice(neg,160)]); l=nn.functional.cross_entropy(m(aug(XT[ix])),torch.tensor(Y[ix],device=dev),label_smoothing=.02); opt.zero_grad(); l.backward(); opt.step(); sc.step()
    m.eval(); return m
def pred(m,ix):
    with torch.no_grad(): return torch.cat([m(XT[ix[k:k+4096]]).softmax(1) for k in range(0,len(ix),4096)]).cpu().numpy()
if __name__=="__main__":
    t0=time.time()
    for f in range(5):
        te=np.where(fold[C]==f)[0]; P[te]=pred(fit(fold[C]!=f),te); print("fold",f,round(time.time()-t0),flush=True)
    np.save(o+"/P.npy",P); s=1-P[:,0]
    for th in (.5,.8,.9): print(th,"badge found",round((s[Y>0]>th).mean(),4),"false frames",int((s[Y==0]>th).sum()),"of",int((Y==0).sum()))
    ok=(Y>0)&(s>.5); print("count right",round((P[ok,1:].argmax(1)+1==Y[ok]).mean(),4))
    # самые уверенные «ложные» и самые неуверенные «пропуски»
    def sheet(ix,name):
        im=[]
        for k in ix[:60]:
            z=cv2.resize(X[k],(96,96)); cv2.putText(z,f"{C[k]} {T[k]:.0f} {P[k].argmax()}",(2,12),0,.38,(0,255,255),1); im.append(z)
        while len(im)<60: im.append(np.zeros((96,96,3),np.uint8))
        cv2.imwrite(o+"/"+name,np.vstack([np.hstack(im[q:q+10]) for q in range(0,60,10)]))
    n=np.where((Y==0)&(s>.5))[0]; n=n[np.r_[True,(np.diff(n)>12)]] if len(n) else n; print("separate false places",len(n)); sheet(n[np.argsort(-s[n])],"fp.png"); q=np.where((Y>0)&(s<.5))[0]; sheet(q[np.argsort(s[q])],"fn.png")
