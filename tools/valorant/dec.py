# Разбор событий. Классы: 0 нет, 1..5 номер убийства, 6 начало анимации (номер ещё не виден)
import numpy as np
ON=.5; SET=.55
def events(t,P,dead,panel,menu,need=2):
    ev=[]; run=None; dn=False; dt=-99; clear=0; prev=0; hold=0; pt=-99; dc=0; mt=-99
    def number(a,prev):
        q=np.log(a+1e-3) if a.sum()>0 else np.zeros(5); pr=np.full(5,-1.5); pr[0]=0
        if prev==0: pr[:]=0
        elif prev<5: pr[prev]=0
        return int((q+pr).argmax())+1
    def close():
        nonlocal run,prev,pt
        if run and run["n"]>=need and run["sum"]/run["n"]>.6:
            if run["own"]:
                run["num"]=number(run["a"],prev if run["t"]-pt<100 else 0); prev=run["num"]; pt=run["t"]
            ev.append((run["t"],"Kill",run.get("num",0),run["own"],run["c"]))
        run=None
    for k in range(len(t)):
        if menu[k]>.5: mt=t[k]
        dc=dc+1 if dead[k]>.5 else 0; clear=0 if dead[k]>.5 else clear+(menu[k]<=.5)
        if dc>=2 and not dn:
            dn=True; dt=t[k-1]
            if panel[k]>.5 and k-1>1 and dt-mt>1.6: ev.append((dt,"Death",0,True,1)); prev=0
        elif dn and clear>=3: dn=False
        p=P[k]; s=1-p[0]
        if s>ON:
            c=p[1:6]/max(1e-6,p[1:6].sum()); intro=p[6]>.5; age=t[k]-run["t"] if run else 0
            restart=run and age>.55 and intro and run["last"]!="i"
            jump=False
            if run and not intro and age>1.0 and run["a"].sum()>.8:
                m=int(run["a"].argmax()); n=int(c.argmax()); hold=hold+1 if n==m+1 and c[n]>.7 else 0; jump=hold>=3 and run['a'][m]/run['a'].sum()>.75
            if run is None or restart or jump or t[k]-run["seen"]>1.0:
                close(); hold=0; run=dict(t=t[k] if not jump else t[k-1],n=0,sum=0,a=np.zeros(5),own=not dn or t[k]-dt<1.2,seen=t[k],last="",c=0)
            run["n"]+=1; run["sum"]+=s; run["c"]=max(run["c"],s); run["seen"]=t[k]; run["last"]="i" if intro else "n"
            if not intro and t[k]-run["t"]>=SET-.25: run["a"]+=c*(1-p[6])
        elif run and t[k]-run["seen"]>1.0: close()
    close(); return sorted(ev)
