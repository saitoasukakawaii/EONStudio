def regulation_interval(p,period):
    manual=p.get("updateCycles",0)
    if manual:return manual
    beats=p.get("tau",300.)/period/10.
    if beats>4294967295:raise ValueError("自动调节间隔过大，请指定更新周期数")
    return max(1,math.floor(beats+8.*math.ulp(1.)*beats))

def check_outlets(waves, vessels, duration, limit, period=1.):
    """Check a complete port assignment before handing it to the native solver."""
    def need(ok,msg):
        if not ok: raise ValueError(msg)
    def fields(obj,specs):
        need(isinstance(obj,dict) and set(obj)==set(specs),"末端参数有缺项或未知项")
        for key,d in specs.items():
            value=obj[key]
            if d["type"]=="boolean":
                need(type(value) is bool,"无效开关 "+key)
            else:
                need(_valid_scalar(d,value) and d.get("min",value)<=value<=d.get("max",value),"无效末端参数 "+key)

    if limit is not None:
        need(type(limit) in (int,float) and math.isfinite(limit) and limit>0 and duration/limit<=6000000,"请检查最大时间步长，内部步数上限为 600 万")
    outlets={v["tn"]:v for v in vessels if "outletType" in v}
    veins={v["sn"] for v in vessels if "inlet" in v and v.get("vesselType")=="vein"}
    adjacent={}
    def connect(a,b):
        adjacent.setdefault(a,set()).add(b)
        adjacent.setdefault(b,set()).add(a)
    for v in vessels:connect(v["sn"],v["tn"])
    reserved={}
    returns={}
    active=0
    for w in waves:
        kind=w["kind"]
        if kind in ("pressure","flow","velocity"):continue
        n=w["node"]
        if kind=="return":
            need(set(w)=={"kind","node","artery"} and type(w["artery"]) is int,"静脉回流端格式无效")
            returns[n]=w["artery"]
            continue
        desc=_inputs["outlets"].get(kind)
        need(desc and n in outlets,"末端负载须选择血管出口")
        paired=desc["paired"]
        need(set(w)==({"node","kind","params","vein"} if paired else {"node","kind","params"}),"负载端口配置错误")
        if paired:
            v=w["vein"]
            need(outlets[n].get("vesselType")!="vein" and type(v) is int and v in veins and v not in reserved,
                 "双端模型须连接未占用的静脉入口")
            reserved[v]=n
            connect(n,v)
        need(isinstance(w["params"],dict),"缺少负载参数")
        p=dict(w["params"])
        regulate=False
        if "regulation" in p:
            q=p.pop("regulation")
            need(kind in ("R","RC","RCR","RCRL","multiWK","pairedMultiWK","singleTree","pairedTree"),
                 "该边界不支持末梢调节")
            need(isinstance(q,dict) and set(q)<={"enabled","tau","gain","updateCycles","referenceFlow","pulsatility","radiusTolerance"}
                 and type(q.get("enabled")) is bool and type(q.get("pulsatility",True)) is bool,"调节开关或参数名无效")
            for key in ("tau","gain","referenceFlow","radiusTolerance"):
                if key in q:
                    need(type(q[key]) in (int,float) and math.isfinite(q[key]),"末梢调节需要有限数值 "+key)
            k=q.get("updateCycles",0)
            need(type(k) is int and 0<=k<=4294967295,"更新周期数应为非负整数")
            need(q.get("tau",300)>0 and 0<=q.get("gain",.2)<=.5 and q.get("referenceFlow",0)>=0
                 and 0<=q.get("radiusTolerance",1.e-6)<1,"末梢调节参数越界")
            regulate=q["enabled"]
            if regulate:
                regulation_interval(q,period)
                active+=1
                need(duration/period<=100000 and active*math.ceil(duration/period)<=100000,"逐拍调节记录不能超过 10 万行")
        if kind=="singleTree":
            need(p.pop("convolution","admittance") in ("admittance","impedance"),"未知的小血管树卷积形式")
            tol=p.pop("tailTolerance",0.)
            need(type(tol) in (int,float) and 0<=tol<=.01,"卷积尾项容差须为 0 至 0.01")
        if desc["section"]:
            sections=p.pop("sections",None)
            need(isinstance(sections,list) and 1<=len(sections)<=64,"每个 multiWK 需要 1 至 64 个支路")
            for s in sections:
                fields(s,desc["section"])
                need(not s.get("parallel") or s["I"]>0,"并联支路惯性必须为正")
            if regulate and kind=="pairedMultiWK":
                need(any(not s["parallel"] and s["wa"]!=s["wv"] for s in sections),
                     "调节需要至少一条动静脉权重不同的非并联支路")
        fields(p,desc["fields"])
        if kind.endswith("Tree"):
            need(p["cutoff"]<=p["root"],"截断半径不能超过根半径")
    need(returns==reserved,"动静脉端口配对不完整")
    seen=set()
    stack=[vessels[0]["sn"]]
    while stack:
        n=stack.pop()
        if n not in seen:
            seen.add(n)
            stack.extend(adjacent[n]-seen)
    need(len(seen)==len(adjacent),"存在孤立的血管，请检查连接或为动静脉配置双端微循环")

def periodic_means(samples,rows):
    """Audit interval means independently of the solver's internal steps."""
    from bisect import bisect_right
    times=[t for t,_ in samples]
    period=times[-1]
    areas=[0.]
    for (a,x),(b,y) in zip(samples,samples[1:]):
        areas.append(areas[-1]+(x+y)*.5*(b-a))
    def area(t):
        if t<=0:return 0.
        if t>=period:return areas[-1]
        j=bisect_right(times,t)
        a,x=samples[j-1]
        b,y=samples[j]
        return areas[j-1]+(t-a)*(x+.5*(y-x)*(t-a)/(b-a))
    for start,end,*_ in rows:
        i,j=math.floor(start/period),math.floor(end/period)
        yield ((j-i)*areas[-1]+area(end-j*period)-area(start-i*period))/(end-start)

def check_regulation(path,waves,period,duration,result):
    """Fail closed on a stale engine, wrong ports, dropped beats or off-clock updates."""
    active={w["node"]:w["params"]["regulation"] for w in waves
            if w.get("params",{}).get("regulation",{}).get("enabled")}
    if not active:return
    if not path.is_file() or path.stat().st_size>48*1024*1024:
        raise ValueError("末梢调节记录缺失或超限，请检查计算引擎版本")
    raw=path.read_text(encoding="ascii")
    lines=raw.splitlines()
    header=("time_s,node,cycle,period_s,tau_s,update_cycles,mean_abs_flow_m3_s,reference_flow_m3_s,"
            "rpsi_per_s,shear_ratio,target_radius_ratio,radius_ratio,applied_radius_ratio,"
            "resistance_Pa_s_m3,updated,updates,initial_resistance_Pa_s_m3")
    beats=math.floor(duration/period*(1.+16.*math.ulp(1.)))
    if len(lines)!=1+beats*len(active) or lines[0]!=header:
        raise ValueError("逐拍调节记录的表头或周期数不正确")
    counts={n:dict(port="n"+str(n),cycles=0,updates=0,update_cycles=regulation_interval(p,period),
                   tau_s=p.get("tau",300.)) for n,p in active.items()}
    for line in lines[1:]:
        cells=line.split(",")
        if len(cells)!=17:raise ValueError("逐拍调节记录缺列")
        values=list(map(float,cells))
        stamp,n,k,t,tau,interval,flow,ref,slope,shear,target,radius,applied,r,changed,total,r0=values
        stats=counts.get(n)
        if (not stats or not all(map(math.isfinite,values)) or k!=stats["cycles"]+1 or
            t!=period or stamp!=k*period or tau!=stats["tau_s"] or interval!=stats["update_cycles"] or
            min(flow,ref,slope,shear)<0 or min(r,r0)<=0 or min(radius,target,applied)<.5 or
            max(radius,target,applied)>1.5 or changed not in (0,1) or total!=stats["updates"]+changed or
            r0!=stats.get("initial_resistance_Pa_s_m3",r0) or
            bool(changed)!=(k%interval==0 and abs(radius-stats.get("applied_radius_ratio",1.))>
                            active[n].get("radiusTolerance",1.e-6)) or
            applied!=(radius if changed else stats.get("applied_radius_ratio",1.)) or
            (not changed and r!=stats.get("resistance_Pa_s_m3",r0))):
            raise ValueError("逐拍调节数据、阻抗更新时刻或端口不符")
        stats.update(cycles=int(k),updates=int(total),applied_radius_ratio=applied,
                     initial_resistance_Pa_s_m3=r0,resistance_Pa_s_m3=r)
    if any(s["cycles"]!=beats for s in counts.values()):raise ValueError("末梢调节记录未覆盖全部出口")
    result["summary"]["regulation"]=list(counts.values())
    result["regulation"]=raw
