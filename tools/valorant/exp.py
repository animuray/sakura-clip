import sys; o=sys.argv[1]; sys.path.insert(0,o); import numpy as np,torch,struct,cv2
import tr4 as A, tr5 as B
def dump(f,m,h,w):
    L=[x for x in m if not isinstance(x,(torch.nn.ReLU,torch.nn.Flatten,torch.nn.Dropout))]; conv=[(L[i],L[i+1]) for i in range(0,len(L)-1,2)]; lin=L[-1]; f.write(struct.pack("<3i",h,w,len(conv)))
    for c,b in conv:
        k=(b.weight/torch.sqrt(b.running_var+b.eps)).detach(); W=(c.weight.detach()*k[:,None,None,None]).cpu().numpy(); q=(b.bias.detach()+(c.bias.detach()-b.running_mean)*k).cpu().numpy(); f.write(struct.pack("<3i",c.in_channels,c.out_channels,c.stride[0])); f.write(W.astype("<f4").tobytes()); f.write(q.astype("<f4").tobytes())
    f.write(struct.pack("<2i",lin.in_features,lin.out_features)); f.write(lin.weight.detach().cpu().numpy().astype("<f4").tobytes()); f.write(lin.bias.detach().cpu().numpy().astype("<f4").tobytes())
Y=np.load(o+"/Y3.npy"); lab=np.load(o+"/ylab.npz"); C=A.C; fold=A.fold; allx=np.ones(len(C),bool)
for name,tr in [(f"f{k}",fold[C]!=k) for k in range(5)]+[("val",allx)]:
    st=1500 if name!="val" else 1900
    m=[A.fit(Y,tr,st),B.fit(B.XR,lab["R"],tr),B.fit(B.XL,lab["L"],tr)]
    with open(f"{o}/{name}.bin","wb") as f: f.write(b"SKV1"); [dump(f,x,h,w) for x,(h,w) in zip(m,((64,64),(40,60),(32,96)))]
    if name=="val":
        ix=np.random.default_rng(1).choice(len(C),200,replace=False); ab=B.ab; q=[A.pred(m[0],ix),B.pred(m[1],B.XR[ix]),B.pred(m[2],B.XL[ix])]
        with open(o+"/ref.bin","wb") as f:
            for j,i in enumerate(ix): f.write(A.X[i].tobytes()+ab["B"][i].tobytes()+ab["A"][i].tobytes()+np.concatenate([z[j] for z in q]).astype("<f4").tobytes())
    print(name,flush=True)
