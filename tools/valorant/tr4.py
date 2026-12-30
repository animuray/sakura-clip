import sys; o=sys.argv[1]; sys.path.insert(0,o); import numpy as np,json,cv2,torch,torch.nn as nn,re
from dec import events
dev="cuda"; rng=np.random.default_rng(0); torch.manual_seed(0); r=json.load(open(o+"/clips.json",encoding="utf-8")); fold=np.load(o+"/fold.npy"); z=np.load(o+"/all.npz"); T,C=z["T"],z["C"]; P=np.load(o+"/P2.npy"); P=np.concatenate([P,np.zeros((len(P),1),np.float32)],1); K={"Kill":1,"2K":2,"3K":3,"4K":4,"Ace":5}; SZ=64
X=np.concatenate([np.stack([cv2.resize(q,(SZ,SZ),interpolation=cv2.INTER_AREA) for q in np.load(f"{o}/npz/{i:03d}.npz")["a"]]) for i in range(len(r))]); XT=torch.tensor(X).permute(0,3,1,2).to(dev)
def F(ix): return XT[torch.as_tensor(ix,device=dev)].float()/255-.5
def labels(P):
    y=np.full(len(T),-1); s=1-P[:,0]; y[s<.15]=0
    for i,x in enumerate(r):
        ix=np.where(C==i)[0]; t=T[ix]; on=s[ix]>.5; M=sorted((b["time"],K[b["name"]]) for b in x["bookmarks"] or [] if b["name"] in K); g=np.split(np.arange(len(ix)),np.where(np.diff(on.astype(int))!=0)[0]+1)
        for j in g:
            if not on[j[0]]: continue
            t0=t[j[0]]; mk=[m for m in M if t0-1.2<m[0]<t[j[-1]]]
            if len(j)==1: y[ix[j]]=0 if not mk and 0<j[0]<len(ix)-1 else -1; continue
            if len(mk)>1:   # серия подряд: номер по последней отметке
                for a,(q,k) in enumerate(mk): e=mk[a+1][0] if a+1<len(mk) else 1e9; w=j[(t[j]>q+.75)&(t[j]<e)]; y[ix[w]]=k
                continue
            late=j[t[j]-t0>.6]; av=P[ix[late],1:6].sum(0) if len(late) else np.zeros(5); n=mk[0][1] if mk else (int(av.argmax())+1 if len(late) and av.max()/max(1e-6,av.sum())>.6 else 0)
            y[ix[late]]=n if n else -1
            if n>=2 and P[ix[j[0]],n]<.4 and (j[0]==0 or t[j[0]]-t[j[0]-1]<.6): y[ix[j[0]]]=6
    return y
def b(i,q,s): return [nn.Conv2d(i,q,3,s,1),nn.BatchNorm2d(q),nn.ReLU()]
def net(): return nn.Sequential(*b(3,12,2),*b(12,24,2),*b(24,32,1),*b(32,48,2),*b(48,48,2),nn.Flatten(),nn.Dropout(.3),nn.Linear(48*16,7))
def aug(x):
    n=len(x); x=x*(1+.4*(torch.rand(n,1,1,1,device=dev)-.5))+.16*(torch.rand(n,3,1,1,device=dev)-.5); g=x.mean(1,keepdim=True); q=torch.rand(n,1,1,1,device=dev)*.5; x=x*(1-q)+g*q
    p=torch.rand(n,device=dev)<.25; x=torch.where(p[:,None,None,None],x[:,torch.randperm(3,device=dev)],x)   # цвета скинов бывают любые
    s=1+.08*(torch.rand(n,device=dev)-.5); th=torch.zeros(n,2,3,device=dev); th[:,0,0]=s;th[:,1,1]=s; th[:,:,2]=.08*(torch.rand(n,2,device=dev)-.5)
    return nn.functional.grid_sample(x,nn.functional.affine_grid(th,x.shape,align_corners=False),align_corners=False,padding_mode="border")+.02*torch.randn_like(x)
def fit(Y,tr,st=1500):
    pos=np.where(tr&(Y>0))[0]; neg=np.where(tr&(Y==0))[0]; m=net().to(dev); opt=torch.optim.AdamW(m.parameters(),2e-3,weight_decay=2e-2); sc=torch.optim.lr_scheduler.OneCycleLR(opt,4e-3,total_steps=st); w=1/np.maximum(1,np.bincount(Y[pos],minlength=7))**.7; pw=w[Y[pos]]; pw/=pw.sum(); hard=neg; m.train()
    for q in range(st):
        if q in(st//3,2*st//3): v=pred(m,neg); hard=neg[np.argsort(v[:,0])[:1500]]; m.train()
        ix=np.concatenate([rng.choice(pos,128,p=pw),rng.choice(neg,128),rng.choice(hard,64)]); l=nn.functional.cross_entropy(m(aug(F(ix))),torch.tensor(Y[ix],device=dev),label_smoothing=.03); opt.zero_grad(); l.backward(); opt.step(); sc.step()
    return m.eval()
def pred(m,ix):
    m.eval()
    with torch.no_grad(): return torch.cat([m(F(ix[k:k+4096])).softmax(1) for k in range(0,len(ix),4096)]).cpu().numpy()
if __name__=="__main__":
    for it in range(3):
        Y=labels(P); N=np.zeros((len(T),7),np.float32); print("round",it,"labels",np.bincount(Y+1),flush=True)
        for f in range(5): te=np.where(fold[C]==f)[0]; N[te]=pred(fit(Y,fold[C]!=f),te)
        P=N
    np.save(o+"/P3.npy",P); np.save(o+"/Y3.npy",labels(P))
