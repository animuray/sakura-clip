import numpy as np,json,cv2,sys,torch,torch.nn as nn,time
o=sys.argv[1]; r=json.load(open(o+"/clips.json",encoding="utf-8")); fold=np.load(o+"/fold.npy"); dev="cuda"; rng=np.random.default_rng(0); torch.manual_seed(0)
z=np.load(o+"/all.npz"); T,C,Y=z["T"],z["C"],z["Y"]; KN={"Kill","2K","3K","4K","Ace","Knife Kill"}
A=[];B=[]; YR=np.full(len(T),-1); YL=np.full(len(T),-1)
for i,x in enumerate(r):
    d=np.load(f"{o}/npz2/{i:03d}.npz"); ix=np.where(C==i)[0]; assert len(d["t"])==len(ix)
    A+= [cv2.resize(q,(96,32),interpolation=cv2.INTER_AREA) for q in d["a"]]; B+=[cv2.resize(q,(60,40),interpolation=cv2.INTER_AREA) for q in d["b"]]
    t=T[ix]; M=x["bookmarks"] or []; D=[b["time"] for b in M if b["name"]=="Death"]; Q=[b["time"] for b in M if b["name"] in KN]
    for q in Q: s=ix[(t>q-6)&(t<q)]; YR[s]=0; YL[s]=0
    for q in D: s=ix[(t>q-10)&(t<q-1)]; YR[s]=0; YL[s]=0
    for q in D: YR[ix[(t>=q+.6)&(t<=q+6)]]=1; YL[ix[(t>=q+3)&(t<=q+8)]]=1
A=np.array(A);B=np.array(B); np.savez(o+"/ab.npz",A=A,B=B)
def b(i,q,s): return [nn.Conv2d(i,q,3,s,1),nn.BatchNorm2d(q),nn.ReLU()]
def net(h,w): return nn.Sequential(*b(3,8,2),*b(8,16,2),*b(16,24,2),nn.Flatten(),nn.Dropout(.3),nn.Linear(24*((h+7)//8)*((w+7)//8),2))
def aug(x):
    n=len(x); x=x*(1+.3*(torch.rand(n,1,1,1,device=dev)-.5))+.12*(torch.rand(n,3,1,1,device=dev)-.5); th=torch.zeros(n,2,3,device=dev); th[:,0,0]=1;th[:,1,1]=1; th[:,:,2]=.06*(torch.rand(n,2,device=dev)-.5)
    return nn.functional.grid_sample(x,nn.functional.affine_grid(th,x.shape,align_corners=False),align_corners=False,padding_mode="border")
def fit(X,y,tr,st=700):
    p=np.where(tr&(y==1))[0];n=np.where(tr&(y==0))[0]; m=net(*X.shape[2:]).to(dev); opt=torch.optim.AdamW(m.parameters(),2e-3,weight_decay=1e-2); sc=torch.optim.lr_scheduler.OneCycleLR(opt,4e-3,total_steps=st)
    for _ in range(st):
        ix=np.concatenate([rng.choice(p,128),rng.choice(n,128)]); l=nn.functional.cross_entropy(m(aug(X[ix])),torch.tensor(y[ix],device=dev),label_smoothing=.05); opt.zero_grad(); l.backward(); opt.step(); sc.step()
    return m.eval()
def pred(m,X):
    with torch.no_grad(): return torch.cat([m(X[k:k+4096]).softmax(1)[:,1] for k in range(0,len(X),4096)]).cpu().numpy()
out={}
for name,X,y in(("R",B,YR),("L",A,YL)):
    X=torch.tensor(X).permute(0,3,1,2).float().to(dev)/255-.5; y=y.copy()
    for it in range(2):
        s=np.zeros(len(T),np.float32)
        for f in range(5): te=fold[C]==f; s[te]=pred(fit(X,y,~te),X[te])
        print(name,"round",it,"found",round((s[y==1]>.5).mean(),4),"false",round((s[y==0]>.5).mean(),4))
        if it==0: y2=y.copy(); y2[(y==1)&(s<.4)]=-1; y2[(y==0)&(s>.6)]=-1; y2[(y<0)&(s>.93)]=1; y2[(y<0)&(s<.07)]=0; y=y2     # подчистка: последний живой, карточки нет
    out[name]=s; np.save(o+f"/y{name}.npy",y)
np.savez(o+"/dead.npz",**out); R,L=out["R"],out["L"]; dead=np.maximum(R,L)>.5
P=np.load(o+"/P.npy"); s=1-P[:,0]; own=(Y>0)&(s>.5); fa=(Y==0)&(s>.8)
print("at own marked kills: says dead",round(dead[own].mean(),4),"| at unmarked badges: dead",round(dead[fa].mean(),4),"frames dead overall",round(dead.mean(),3))
hit=tot=0; lag=[]
for i,x in enumerate(r):
    ix=np.where(C==i)[0]
    for q in [b["time"] for b in x["bookmarks"] or [] if b["name"]=="Death"]:
        if q>T[ix[-1]]-1.5: continue
        tot+=1; w=ix[(T[ix]>q-2)&(T[ix]<q+3)&(R[ix]>.5)]; hit+=len(w)>0; lag+=[T[w[0]]-q] if len(w) else []
print("marked deaths seen",hit,"of",tot,"lag median",np.round(np.percentile(lag,[5,50,95]),2))
