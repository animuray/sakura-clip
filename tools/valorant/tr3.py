import sys; o=sys.argv[1]; sys.path.insert(0,o); import tr1 as M, numpy as np, json, torch, collections
from dec import events
X,T,C,r,fold=M.X,M.T,M.C,M.r,M.fold; P0=np.load(o+"/P.npy"); s=1-P0[:,0]; Y=M.Y.copy(); D=np.load(o+"/dead.npz"); R,L=D["R"],D["L"]
def clean(Y,P):
    s=1-P[:,0]; a=P[:,1:].argmax(1)+1; y=Y.copy()
    q=(Y<=0)&(s>.5); y[q]=np.where(P[q].max(1)>.85,a[q],-1); y[(Y<0)&(s<.05)]=0
    for i in range(len(r)):   # отмеченное убийство, где значка нет ни в одном кадре
        ix=np.where((C==i)&(Y>0))[0]
        for g in np.split(ix,np.where(np.diff(ix)>1)[0]+1):
            if len(g): m=s[g].max(); y[g[s[g]<.1]]=-1 if m>.5 else y[g[s[g]<.1]]
    return y
P=P0
for it in range(2):
    M.Y=clean(Y,P); N=np.zeros_like(P)
    for f in range(5): te=np.where(fold[C]==f)[0]; N[te]=M.pred(M.fit(fold[C]!=f,16),te)
    P=N; print("round",it,np.bincount(M.Y+1))
np.save(o+"/P2.npy",P); np.save(o+"/Yc.npy",M.Y)
