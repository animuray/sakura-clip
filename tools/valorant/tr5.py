import sys; o=sys.argv[1]; sys.path.insert(0,o); import numpy as np,json,torch,torch.nn as nn
dev="cuda"; rng=np.random.default_rng(0); torch.manual_seed(0); r=json.load(open(o+"/clips.json",encoding="utf-8")); fold=np.load(o+"/fold.npy"); z=np.load(o+"/all.npz"); T,C=z["T"],z["C"]; ab=np.load(o+"/ab.npz"); D=np.load(o+"/dead.npz"); R,L=D["R"],D["L"]
def b(i,q,s): return [nn.Conv2d(i,q,3,s,1),nn.BatchNorm2d(q),nn.ReLU()]
def net(h,w): return nn.Sequential(*b(3,8,2),*b(8,16,2),*b(16,24,2),nn.Flatten(),nn.Dropout(.3),nn.Linear(24*((h+7)//8)*((w+7)//8),3))
def aug(x):
    n=len(x); x=x*(1+.3*(torch.rand(n,1,1,1,device=dev)-.5))+.12*(torch.rand(n,3,1,1,device=dev)-.5); th=torch.zeros(n,2,3,device=dev); th[:,0,0]=1;th[:,1,1]=1; th[:,:,2]=.06*(torch.rand(n,2,device=dev)-.5)
    return nn.functional.grid_sample(x,nn.functional.affine_grid(th,x.shape,align_corners=False),align_corners=False,padding_mode="border")
def fit(X,y,tr,st=900):
    g=[np.where(tr&(y==k))[0] for k in range(3)]; m=net(*X.shape[2:]).to(dev); opt=torch.optim.AdamW(m.parameters(),2e-3,weight_decay=1e-2); sc=torch.optim.lr_scheduler.OneCycleLR(opt,4e-3,total_steps=st)
    for _ in range(st):
        ix=np.concatenate([rng.choice(g[0],128),rng.choice(g[1],96),rng.choice(g[2],48)]); l=nn.functional.cross_entropy(m(aug(X[torch.as_tensor(ix,device=dev)].float()/255-.5)),torch.tensor(y[ix],device=dev),label_smoothing=.03); opt.zero_grad(); l.backward(); opt.step(); sc.step()
    return m.eval()
def pred(m,X):
    with torch.no_grad(): return torch.cat([m(X[k:k+4096].float()/255-.5).softmax(1) for k in range(0,len(X),4096)]).cpu().numpy()
XR=torch.tensor(ab["B"]).permute(0,3,1,2).to(dev); XL=torch.tensor(ab["A"]).permute(0,3,1,2).to(dev)
def seed():
    y=np.full(len(T),-1); on=R>.5
    for i,x in enumerate(r):
        ix=np.where(C==i)[0]; dq=[b["time"] for b in x["bookmarks"] or [] if b["name"]=="Death"]
        for k in range(3,len(ix)-8):
            if on[ix[k]] and not on[ix[k-1]] and on[ix[k:k+6]].all() and not any(-1.5<T[ix[k]]-q<2.5 for q in dq):
                w=ix[max(0,k-3):k]; y[w[(R[w]<.5)]]=2
    return y
if __name__=="__main__":
    s=seed(); lab={}; out={}
    for n,X in(("R",XR),("L",XL)):
        y=np.load(o+f"/y{n}.npy").copy(); y[s==2]=2; 
        for it in range(3):
            Q=np.zeros((len(T),3),np.float32)
            for f in range(5): te=fold[C]==f; Q[te]=pred(fit(X,y,~te),X[te])
            print(n,it,np.bincount(y+1),"menu frames",int((Q[:,2]>.5).sum()),"agree",[round((Q[y==k].argmax(1)==k).mean(),4) for k in range(3)],flush=True)
            if it<2: c=Q.max(1); a=Q.argmax(1); y[(y>=0)&(a!=y)&(c>.7)]=-1; y[(y==2)&(a!=2)]=-1; q=c>.95; y[q]=a[q]
        lab[n]=y; out[n]=Q
    np.savez(o+"/dead3.npz",R=out["R"],L=out["L"]); np.savez(o+"/ylab.npz",**lab)
