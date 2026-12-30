import sys,os,json,time,struct,ctypes
os.environ["OPENCV_LOG_LEVEL"]="ERROR"; import cv2,numpy as np
from multiprocessing import Pool
o=sys.argv[1]
def one(a):
    i,p=a; ctypes.windll.kernel32.SetPriorityClass(ctypes.c_void_p(-1),0x4000); cv2.setNumThreads(1); f=f"{o}/five/{i:03d}.bin"
    if os.path.exists(f): return i
    c=cv2.VideoCapture(p,cv2.CAP_FFMPEG,[cv2.CAP_PROP_HW_ACCELERATION,cv2.VIDEO_ACCELERATION_ANY]); nxt=0; out=open(f+".t","wb")
    while c.grab():
        t=c.get(cv2.CAP_PROP_POS_MSEC)/1000
        if t<nxt: continue
        nxt+=.2; ok,fr=c.retrieve()
        if not ok: break
        H,W=fr.shape[:2]; s=int(.16*H); x=int(.5*W)-s; y=int(.8*H)-s; z=lambda q,w,h: cv2.resize(q,(w,h),interpolation=cv2.INTER_AREA).tobytes()
        out.write(struct.pack("<d",t)+z(fr[y:y+2*s,x:x+2*s],64,64)+z(fr[int(.24*H):int(.66*H),W-int(.6*H):],60,40)+z(fr[int(.66*H):int(.86*H),:int(.6*H)],96,32))
    out.close(); os.replace(f+".t",f); return i
if __name__=="__main__":
    os.makedirs(o+"/five",exist_ok=True); r=json.load(open(o+"/clips.json",encoding="utf-8")); fold=np.load(o+"/fold.npy"); K={"Kill","2K","3K","4K","Ace"}; pick=[]
    for f in range(5):
        L=sorted((i for i in range(len(r)) if fold[i]==f and r[i]["bookmarks"]),key=lambda i:-sum(b["name"] in K for b in r[i]["bookmarks"])); pick+=L[::max(1,len(L)//6)][:6]
    t=time.time()
    with Pool(4) as p:
        for i in p.imap_unordered(one,[(i,r[i]["new"]) for i in pick]): print(i,round(time.time()-t),end="; ",flush=True)
