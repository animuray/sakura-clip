import os,sys,json,time,subprocess
os.environ["OPENCV_LOG_LEVEL"]="ERROR"
import cv2,numpy as np
from multiprocessing import Pool
out=sys.argv[1]; N=int(sys.argv[2]) if len(sys.argv)>2 else 999
def crop(y,W,H,cx,cy,half,size):   # квадрат в долях высоты кадра
    s=int(half*H); x0=int(cx*W)-s; y0=int(cy*H)-s; return cv2.resize(y[max(0,y0):y0+2*s,max(0,x0):x0+2*s],(size,size),interpolation=cv2.INTER_AREA)
def one(a):
    i,p=a; f=os.path.join(out,"npz2",f"{i:03d}.npz")
    if os.path.exists(f): return i,0,0
    t0=time.time(); k=os.path.join(out,"npz2",f"{i:03d}.mp4"); subprocess.run([os.path.join(out,"probe.exe"),"keys",p,k],capture_output=True); c=cv2.VideoCapture(k,cv2.CAP_FFMPEG); A=[];B=[];T=[]
    while True:
        ok=c.grab()
        if not ok: break
        t=c.get(cv2.CAP_PROP_POS_MSEC)/1000; ok,fr=c.retrieve()
        if not ok: break
        H,W=fr.shape[:2]; A.append(cv2.resize(fr[int(.66*H):int(.86*H),0:int(.6*H)],(144,48),interpolation=cv2.INTER_AREA)); B.append(cv2.resize(fr[int(.24*H):int(.66*H),W-int(.6*H):],(96,64),interpolation=cv2.INTER_AREA)); T.append(t)
    np.savez(f,a=np.array(A,np.uint8),b=np.array(B,np.uint8),t=np.array(T),wh=[W,H] if A else [0,0]); c.release(); os.remove(k); return i,len(T),time.time()-t0
if __name__=="__main__":
    r=[x for x in json.load(open(os.environ["MEDAL_ARCHIVE"],encoding="utf-8")) if x["game"]=="VALORANT"]; json.dump(r,open(os.path.join(out,"clips.json"),"w",encoding="utf-8"))
    t=time.time(); 
    with Pool(5) as p:
        for k,(i,n,s) in enumerate(p.imap_unordered(one,[(i,x["new"]) for i,x in enumerate(r)][:N])): 
            if k%15==0 or N<9: print(i,n,round(s,1),"total",round(time.time()-t),flush=True)
