import {quickPlot} from "./quick_plot.js";
import {download} from "./tree_lab.js";
import {run} from "./studio_results.js";

const $=id=>document.getElementById(id);
const node=p=>Number(p.name.slice(1));
const mm=133.322387415;
const names={pulse:"脉搏特征",events:"波事件",waves:"压力与流量分离",velocity_waves:"速度波与增量波强",
    stations:"测点与理论系数",spectrum:"阻抗与反射谱",propagation:"传递与衰减",transit:"路径波速",
    sources:"单次反射候选",windkessel3:"W3 储库",network:"全树频率响应",reflections:"首回波与高阶反射",
    history:"既往心搏校正",valve:"入口有效反射",paths:"路径明细",impulse:"脉冲响应"};
function read(text){
    if(!text)return [];
    const [header,...lines]=text.trim().split(/\r?\n/),keys=header.split(",");
    return lines.map(line=>{
        const fields=line.split(",");
        if(fields.length!==keys.length)throw Error("原生结果列数不一致");
        return Object.fromEntries(fields.map((v,i)=>[keys[i],v===""?null:Number.isFinite(Number(v))?Number(v):v]));
    });
}
function control(id){
    const x=$(id);
    if(x.validity.badInput||!x.checkValidity())throw Error("请检查 "+x.parentElement.textContent.trim());
    return x.value===""?null:x.valueAsNumber;
}
const fmt=x=>x==null?"—":typeof x==="number"?String(+x.toPrecision(5)):String(x);
const scale=(x,m)=>x==null?null:x*m;
function el(parent,tag,text,cls){
    const a=document.createElement(tag);if(text!=null)a.textContent=text;if(cls)a.className=cls;parent.append(a);return a;
}
function cards(parent,items){
    const grid=el(parent,"div",null,"ws-cards");
    for(const [label,value,unit] of items){
        const box=el(grid,"div");
        el(box,"span",label);el(box,"strong",fmt(value));
        if(unit)el(box,"small",unit);
    }
}
function table(parent,caption,rows,fields){
    el(parent,"h3",caption);
    if(!rows.length){el(parent,"p","该时段或测点没有可报告的记录。");return;}
    const box=el(parent,"div",null,"ws-table"),t=el(box,"table");
    const head=el(el(t,"thead"),"tr");
    fields.forEach(([key,label])=>el(head,"th",label??key));
    const body=el(t,"tbody");
    let shown=0;
    function append(){
        const end=Math.min(shown+80,rows.length);
        while(shown<end){
            const r=rows[shown++],tr=el(body,"tr");
            fields.forEach(([key,,fn])=>el(tr,"td",fmt(fn?fn(r[key],r):r[key])));
        }
        more.hidden=shown===rows.length;
        more.textContent="继续显示 · "+shown+" / "+rows.length;
    }
    const more=el(parent,"button");more.onclick=append;append();
}
function curve(title,rows,x,ylabel,fields,xlabel="周期内时间 (s)"){
    const series=fields.map(([name,key,factor=1])=>({name,
        p:rows.filter(r=>Number.isFinite(r[x])&&Number.isFinite(r[key])).map(r=>[r[x],r[key]*factor])})).filter(s=>s.p.length);
    return {title,xlabel,ylabel,series};
}
function charts(parent,...specs){
    const good=specs.filter(s=>s.series.length);
    if(good.length)quickPlot(parent,...good);
    else el(parent,"p","没有足够的有效值绘图。空值未按零处理。");
}

// Retain every bifurcation. A station without a sensor has topology only.
// Each tapered segment is represented by its downstream reference section.
export function networkModel(body,ports,chosen,localSpeed){
    const {network,blood:{rho,sigma}}=body.config;
    const inlets=ports.filter(p=>p.end==="in");
    if(inlets.length!==1||network.some(v=>v.vesselType==="vein"))
        throw Error("全树分析需要单入口动脉树。含汇聚、静脉或多个入口时可使用局部波强。");
    const root=node(inlets[0]),seen=new Set([root]),edges=[...network],labels=new Map();
    const stations=[],loads=[];
    function station(v,start){
        const id=start?v.sn:v.tn,R=v.R0??(start?v.Rp:v.Rd);
        const estimate=Math.sqrt(v.E*v.h0/(2*rho*(1-sigma**2)*R));
        const manual=chosen===id&&Number.isFinite(localSpeed)&&localSpeed!==estimate;
        const speed=manual?localSpeed:estimate;
        if(!(R>0&&speed>0&&Number.isFinite(speed)))throw Error(v.label+" 缺少有效参考半径或波速");
        stations.push({node:id,parent:start?null:v.sn,length:start?0:v.L,area:Math.PI*R*R,speed,manual});
        labels.set("n"+id,"n"+id+" · "+v.label+(start?" 入口":""));
    }
    const first=edges.filter(v=>v.sn===root);
    if(first.length!==1)throw Error("请检查根部的入口连接");
    station(first[0],true);
    while(edges.length){
        const i=edges.findIndex(v=>seen.has(v.sn));
        if(i===-1||seen.has(edges[i].tn))throw Error("当前拓扑包含环路、汇聚或断开的管段，只能使用局部波强。");
        const [v]=edges.splice(i,1);seen.add(v.tn);station(v,false);
    }
    for(const {kind,node,params} of body.waves){
        if(kind==="R"||kind==="RCR")loads.push({node,kind,...params});
    }
    return {rho,stations,loads,labels,root,full:loads.length===ports.length-1};
}
export function cycleData(body,columns,rows,ports,cycle){
    const period=body.config.solver.Period,ratio=period*body.steps/body.duration,n=Math.round(ratio);
    if(!Number.isInteger(cycle)||cycle<1||cycle*n>rows.length)
        throw Error("请选择一个完整周期。多周期结果不能直接拼接为单拍。");
    if(Math.abs(n-ratio)>1e-6||n<16||n>4096)
        throw Error("每周期须有 16–4096 个等长区间。请把总输出区间设为周期数的整数倍。");
    const selected=rows.slice((cycle-1)*n,cycle*n),t0=(selected[0][0]+selected[0][1])/2;
    const time=selected.map(row=>(row[0]+row[1])/2-t0);
    const channels=ports.map(p=>{
        const i=columns.indexOf(p.name+"_Pa"),j=columns.indexOf(p.name+"_m3_s");
        if(i<0||j<0)throw Error(p.name+" 缺少同步压力或流量");
        return {node:node(p),p:selected.map(row=>row[i]),q:selected.map(row=>row[j])};
    });
    return {time,channels,period};
}

const tabs={local:"局部波强",pulse:"脉搏特征",events:"波事件",power:"波分离与功率",transit:"波速与传播",
    spectrum:"阻抗与反射",reservoir:"储库压力",tracking:"多路径追踪",files:"数据表"};
const layout=`
<nav id="ws-tabs" aria-label="波分析方法"></nav>
<section id="ws-native" hidden>
 <details id="ws-options"><summary>分析参数与可选模型</summary>
  <div class="ws-fields">
   <label>谐波上限<input id="ws-bins" type="number" min="1" max="128" value="32" required></label>
   <label>波事件阈值比例<input id="ws-events" type="number" min="0.000001" max="1" value="0.01" step="any" required></label>
   <label>肩峰窗口 (ms)<input id="ws-shoulder" type="number" min="0.01" step="any" value="32" placeholder="关闭"></label>
   <label>同步误差上限 (s)<input id="ws-timing" type="number" min="0" step="any" placeholder="未知"></label>
   <label><input id="ws-smooth" type="checkbox"> 周期三点平滑</label>
  </div>
  <div class="ws-fields">
   <label>额外路径起点<select id="ws-up"></select></label><label>终点<select id="ws-down"></select></label>
   <label>有效路径长度 (m)<input id="ws-distance" type="number" min="0.000001" step="any" placeholder="选填"></label>
   <label>入口反射参考压 (Pa)<input id="ws-valve" type="number" step="any" placeholder="关闭"></label>
  </div>
  <div class="ws-fields">
   <label>历史时间常数 τ (s)<input id="ws-tau" type="number" min="0.000001" step="any" placeholder="关闭"></label>
   <label>流出压力 (Pa)<input id="ws-pout" type="number" step="any" placeholder="τ 启用时必填"></label>
  </div>
  <div class="ws-fields">
   <label>二元储库 R (Pa·s/m³)<input id="ws-rcR" type="number" min="0" step="any" placeholder="关闭"></label>
   <label>C (m³/Pa)<input id="ws-rcC" type="number" min="0" step="any"></label>
   <label>渐近压 (Pa)<input id="ws-rcInf" type="number" step="any"></label>
   <label>初始压 (Pa)<input id="ws-rcInitial" type="number" step="any"></label>
  </div>
  <p>W3 使用路径长度与波速估算时延。单指数历史和二元储库参数需要独立给定。停流分解和匹配末端分解需要额外对照数据，当前单次求解不能提供。</p>
 </details>
 <div id="ws-track" hidden>
  <div class="ws-fields">
   <label>测量血管<select id="ws-probe"></select></label>
   <label>相对位置<input type="number" id="ws-fraction" min="0" max="1" step="any" value="0.5" required></label>
   <label>时窗 (s)<input type="number" id="ws-horizon" min="0.001" max="2" step="any" value="0.25" required></label>
   <label>增益阈值<input type="number" id="ws-floor" min="0.00001" max="1" step="any" value="0.01" required></label>
   <label>途经节点<select id="ws-via"><option value="">不限</option></select></label>
  </div>
  <p>追踪当前拓扑的单位压力脉冲。入口吸收，RCR 仅取高频极限 Rp 估计常数反射，纯阻力按实际值。时窗内最多展开 3 万条路径。频率相关响应请看「阻抗与反射」。</p>
 </div>
 <div class="ws-run"><button id="ws-update">重新分析</button><span id="ws-status" role="status"></span><button id="ws-save" disabled>导出全部分析表</button></div>
 <div id="ws-content"></div>
 <p id="ws-method"></p>
</section>`;

function present(target,view,tables,model,station,period){
    const all=key=>read(tables[key]);
    const by=(key,id=station)=>all(key).filter(r=>r.id===id);
    const name=id=>model.labels.get(id)??id;
    const title=name(station);
    const w=by("waves"),p=by("pulse")[0],first="n"+model.root;
    const mmHg=v=>scale(v,1/mm),ms=v=>scale(v,1000);
    const hz=(list,title,ylabel,fields)=>curve(title,list,"hz",ylabel,fields,"频率 (Hz)");
    const section=(t,rows,fields)=>table(target,t,rows,fields);
    if(view==="pulse"){
        cards(target,[["收缩压",mmHg(p.sbp_pa),"mmHg"],["舒张压",mmHg(p.dbp_pa),"mmHg"],
            ["平均压",mmHg(p.map_pa),"mmHg"],["脉压",mmHg(p.pp_pa),"mmHg"],["最大升压速率",mmHg(p.max_dp_dt_pa_s),"mmHg/s"],
            ["增强指数 AIx",scale(p.aix_ratio,100),"%"]]);
        const v=by("velocity_waves");
        const loop=curve(title+" · PU 环",w.map((r,i)=>({...r,u:v[i]?.u_m_s})),"u","压力 (mmHg)",[["压力–速度","p_pa",1/mm]],"参考速度 (m/s)");
        charts(target,curve(title,w,"t_s","压力 (mmHg)",[["压力","p_pa",1/mm]]),loop,
            curve(title,w,"t_s","流量 (mL/s)",[["流量","q_m3_s",1e6]]));
        section("脉搏时相与肩峰",[p],[["foot_s","波足 ms",ms],["peak_s","峰值 ms",ms],["notch_s","切迹候选 ms",ms],
            ["p1_pa","P1 mmHg",mmHg],["p2_pa","P2 mmHg",mmHg],["ap_pa","增强压 mmHg",mmHg],
            ["candidate_p1_pa","候选 P1 mmHg",mmHg],["candidate_p2_pa","候选 P2 mmHg",mmHg],
            ["candidate_aix_ratio","候选 AIx %",x=>scale(x,100)]]);
        el(target,"p","时间以周期首样本为零。未能分辨的收缩峰留空，候选肩峰单独列出。");
        section("全网测点",all("pulse"),[["id","测点",name],["sbp_pa","收缩压 mmHg",mmHg],["dbp_pa","舒张压 mmHg",mmHg],
            ["map_pa","平均压 mmHg",mmHg],["pp_pa","脉压 mmHg",mmHg],["foot_s","波足 ms",ms],["aix_ratio","AIx %",v=>scale(v,100)]]);
    }else if(view==="events"){
        const events=by("events");
        const labels={FCW:"前向压缩",FEW:"前向膨胀",BCW:"后向压缩",BEW:"后向膨胀"};
        cards(target,Object.entries(labels).map(([key,label])=>[key+" · "+label,events.filter(e=>e.type===key).length,"次"]));
        charts(target,curve(title,w,"t_s","波强 (W/m²/s²)",[["净波强","wi_W_m2_s2"],["前向","wif_W_m2_s2"],["后向","wib_W_m2_s2"]]));
        section("波事件 · 峰值与积分",events,[["type","分类"],["start_s","起始 ms",ms],["end_s","终止 ms",ms],["duration_s","时长 ms",ms],
            ["peak_s","峰时 ms",ms],["delta_p_pa","压差 Pa"],["peak_wi_W_m2_s2","峰值 W/m²/s²"],["integral_wi_W_m2_s","积分 W/m²/s"],["wraps","跨周期",x=>x?"是":"否"]]);
    }else if(view==="power"){
        const s=by("stations")[0];
        cards(target,[["特征阻抗",s.zc_pa_s_m3,"Pa·s/m³"],["反射幅度比",s.reflection_magnitude,""],["反向与正向累计波功率比",s.reflected_power_ratio,""]]);
        charts(target,curve(title,w,"t_s","压力扰动 (Pa)",[["前向","pf_pa"],["后向","pb_pa"]]),
            curve(title,w,"t_s","流量扰动 (mL/s)",[["前向","qf_m3_s",1e6],["后向","qb_m3_s",1e6]]),
            curve(title,w,"t_s","增量波功率 (W)",[["净值","wp_W"],["前向","wpf_W"],["后向","wpb_W"]]),
            curve(title,w,"t_s","水力功率 (W)",[["P·Q","pq_W"]]));
        section("各站点的局部理论系数",all("stations"),[["id","节点",name],["distance_m","距根部 m"],["c_m_s","波速 m/s"],
            ["zc_pa_s_m3","特征阻抗 Pa·s/m³"],["R_pressure","反射"],["T_pressure","透射"],["parent_power_fraction","母支功率份额"]]);
    }else if(view==="transit"){
        cards(target,[["模型或手动波速",p.c_declared_m_s,"m/s"],["PU 环波速",p.c_pu_m_s,"m/s"],["PU 拟合 R²",p.pu_r2,""],["平方和法",p.c_sos_m_s,"m/s"]]);
        const pairs=all("transit");
        section("路径波速 · 互相关的循环时延需小于半周期",pairs,[
            ["up","起点"],["down","终点",name],["distance_source","距离来源",x=>x==="tree"?"拓扑":"自定"],["distance_m","长度 m"],
            ["foot_delay_s","波足时延 ms",ms],["foot_pwv_m_s","波足法 m/s"],["xcorr_delay_s","相关时延 ms",ms],
            ["xcorr_pwv_m_s","相关法 m/s"],["xcorr","相关系数"],["ambiguous","时延歧义",x=>x?"有":"无"],["pp_ratio","脉压比"]]);
        const dest=station===first?pairs[0]?.down:station;
        const rows=all("propagation").filter(r=>r.down===dest);
        if(rows.length){
            el(target,"h3","沿程传播 · "+rows[0].up+" → "+name(dest));
            charts(target,hz(rows,name(dest),"透射幅值",[["透射率","T_abs"]]),
                hz(rows,name(dest),"衰减 (Np/m)",[["原始","attenuation_np_m"],["分叉修正","adjusted_attenuation_np_m"]]),
                hz(rows,name(dest),"相速度 (m/s)",[["相速度","phase_speed_m_s"]]),hz(rows,name(dest),"相位时延 (s)",[["时延","delay_s"]]));
        }
    }else if(view==="spectrum"){
        const obs=by("spectrum"),net=by("network");
        const spectra=obs.map(x=>({...x,model:net.find(r=>r.hz===x.hz)?.z_abs}));
        const specs=[hz(spectra,title,"输入阻抗 (Pa·s/m³)",[["P/Q 谱","zin_abs"],["网络模型","model"]]),
            hz(obs,title,"输入阻抗相位 (rad)",[["相位","zin_rad"]]),hz(obs,title,"反射系数幅值",[["|Γ|","gamma_abs"]]),
            hz(obs,title,"反射相位 (rad)",[["相位","gamma_rad"]])];
        if(tables.reflections)specs.push(hz(all("reflections"),"根部反射","幅值",[["总反射","total_abs"],["首回波","first_abs"],["高阶反射","higher_abs"]]),
            hz(net,title,"模型压力增益与敏感度",[["压力增益","pressure_gain_abs"],["敏感度","sensitivity_abs"]]));
        if(tables.valve)specs.push(curve("根部入口 · 指定参考压",all("valve"),"t","有效反射系数",[["入口反射","rv"]]));
        charts(target,...specs);
        if(!net.length)el(target,"p","存在尚未支持的末端负载，仅显示实测信号频谱。全树频率响应要求所有出口均为 RCR 或纯阻力。");
        section("阻抗与反射谱 · 空值表示分母过弱或不可用",obs,[["hz","频率 Hz"],["zin_re","阻抗实部"],["zin_im","阻抗虚部"],["zin_abs","阻抗模"],["zin_rad","相位 rad"],
            ["gamma_abs","反射幅值"],["gamma_rad","反射相位 rad"],["timing_phase_bound_rad","时序误差界 rad"]]);
        section("根部单次反射候选 · 重叠时不能唯一定位",all("sources"),[["id","节点",name],["round_trip_s","往返 ms",ms],
            ["predicted_gain","预测增益"],["fitted_gain","拟合增益"],["signed_match","带符号匹配度"],["overlaps","重叠"],["outside_record","超窗"]]);
    }else if(view==="reservoir"){
        const w3=by("windkessel3"),hist=by("history"),root=by("waves",first);
        const specs=[curve(title+" · W3",w3.map((r,i)=>({...r,total:w[i]?.p_pa})),"phase_s","压力 (mmHg)",
            [["实测","total",1/mm],["储库","reservoir_pa",1/mm],["超额","excess_pa",1/mm]])];
        if(hist.length)specs.push(curve(title,hist,"phase_s","历史分解 (mmHg)",[["既往心搏","history_pa",1/mm],["本周期","cycle_pa",1/mm],["上一拍","previous_pa",1/mm],["更早","older_pa",1/mm]]),
            curve(title,hist,"phase_s","增量波强 (W/m²)",[["原始","di_W_m2"],["校正","cycle_di_W_m2"]]));
        if(Number.isFinite(root[0]?.reservoir_pa))specs.push(curve("根部二元 Windkessel",root,"t_s","压力 (mmHg)",[["储库","reservoir_pa",1/mm],["超额","excess_pa",1/mm]]));
        charts(target,...specs);
        el(target,"p","W3 按各段 L/c 累加时延，当前测点为 "+fmt(ms(w3[0]?.arrival_s))+" ms。展开分析参数可启用单指数历史分解或二元储库。");
    }else if(view==="tracking"){
        const impulse=all("impulse"),paths=all("paths");
        cards(target,[["到达时刻",impulse.length,"组"],["保留路径",paths.length,"条"],["首次到达",ms(impulse[0]?.delay_s),"ms"]]);
        charts(target,curve("多路径脉冲响应",impulse,"delay_s","压力增益",[["总增益","p_gain"],["前向","pf_gain"],["后向","pb_gain"]],"时延 (s)"),
            curve("途经节点",impulse,"delay_s","途经压力增益",[["前向","via_pf_gain"],["后向","via_pb_gain"]],"时延 (s)"));
        section("到达路径 · 大于号表示顺向，小于号表示逆向，边名使用终点编号",paths,[
            ["delay_s","时延 ms",ms],["direction","方向",x=>x==="forward"?"前向":"后向"],["p_gain","压力增益"],["via","途经"],["edges","路径"]]);
    }else{
        const list=el(target,"select");list.id="ws-table-list";
        for(const name of Object.keys(tables))list.add(new Option(names[name]+" · "+name+".csv",name));
        const save=el(target,"button","导出当前 CSV"),box=el(target,"div");
        save.onclick=()=>download(tables[list.value],list.value+".csv");
        list.onchange=()=>{
            const key=list.value;
            box.replaceChildren();
            section(names[key]+" · 原生 SI 字段",all(key),tables[key].split(/\r?\n/,1)[0].split(",").map(k=>[k]));
        };
        list.onchange();
    }
}

export function waveSuite({id,body,columns,rows,ports}){
    const port=$("wave-port"),cycle=$("wave-cycle"),speed=$("wave-speed");
    document.querySelector(".study-title").insertAdjacentHTML("afterend",layout);
    const nav=$("ws-tabs"),native=$("ws-native"),content=$("ws-content"),status=$("ws-status"),save=$("ws-save");
    const local=[$("wave-figures"),$("wave-note"),$("wave-basis"),$("wave-export"),$("wave-run")];
    const bar=port.closest(".line");
    nav.after(bar);
    for(const p of ports)for(const key of ["ws-up","ws-down"])$(key).add(new Option(p.name+" · "+p.label,node(p)));
    $("ws-down").selectedIndex=Math.min(1,ports.length-1);
    for(const v of body.config.network){
        $("ws-probe").add(new Option(v.label,v.tn));$("ws-via").add(new Option("n"+v.tn+" · "+v.label,v.tn));
    }
    let active="local",epoch=0,cache=null,paths=null;
    function invalidate(){
        epoch++;content.replaceChildren();status.textContent="";save.disabled=true;save.onclick=null;
    }
    async function refresh(force=false){
        invalidate();
        const current=epoch,track=active==="tracking";
        native.hidden=active==="local";
        for(const e of local)e.hidden=!native.hidden;
        for(const b of nav.children)b.setAttribute("aria-pressed",String(b.dataset.view===active));
        $("ws-track").hidden=!track;$("ws-options").hidden=track;
        if(native.hidden)return;
        const p=ports.find(p=>p.key===port.value);
        $("ws-method").textContent=track?"脉冲追踪仅使用线性化拓扑与给定边界。":
            "EONWaveAnalysis · 单周期使用端口 P、Q 区间均值。原生单周期工具以 Q/A₀ 估算速度，局部波强优先采用求解器的速度。管段用末端弹性参考截面近似。未检验周期收敛。";
        try{
            if(!(speed.valueAsNumber>0))throw Error("请填写正的局部波速");
            const model=networkModel(body,ports,node(p),speed.valueAsNumber);
            const {rho,stations,loads}=model;
            const payload={kind:track?"wave-track":"wave-beat",rho,stations,loads};
            if(track){
                if(!model.full)throw Error("多路径追踪需要所有出口均设为 RCR 或纯阻力。");
                Object.assign(payload,{probe:Number($("ws-probe").value),via:Number($("ws-via").value)||null,
                    fraction:control("ws-fraction"),horizon:control("ws-horizon"),floor:control("ws-floor")});
            }else{
                for(const k of ["bins","events","shoulder","timing","valve","tau","pout","rcR","rcC","rcInf","rcInitial","distance"])
                    payload[k]=control("ws-"+k);
                if(payload.tau!=null&&payload.pout==null)throw Error("请填写单指数历史的流出压力");
                if(payload.rcR!=null&&[payload.rcC,payload.rcInf,payload.rcInitial].some(v=>v==null))throw Error("请填全二元储库的 C、渐近压和初始压");
                Object.assign(payload,{up:Number($("ws-up").value),down:Number($("ws-down").value),smooth:$("ws-smooth").checked},
                    cycleData(body,columns,rows,ports,Number(cycle.value)));
            }
            const key=JSON.stringify(payload);
            if(new Blob([key]).size>1048576)throw Error("单周期数据超过 1 MiB，请减少输出区间数后重新求解。");
            let result=track?paths:cache;
            if(force||result?.key!==key){
                status.textContent=track?"正在追踪反射路径…":"正在分析当前动脉树的完整周期…";
                const data=await run(payload);
                if(current!==epoch)return;
                if(!data.tables)throw Error("请在带原生波分析服务的新版工作台中打开当前项目。");
                result={key,tables:data.tables};
                if(track)paths=result;else cache=result;
            }
            const {tables}=result;
            present(content,active,tables,model,p.name);
            status.textContent=track?"eon-track · "+$("ws-probe").selectedOptions[0].textContent:
                "第 "+cycle.value+" 周期 · "+payload.channels.length+" 个测点 · "+payload.time.length+" 个区间";
            save.disabled=false;
            save.onclick=()=>download(JSON.stringify({model:id,cycle:track?null:Number(cycle.value),request:payload,
                labels:Object.fromEntries(model.labels),tables}),id+(track?"-paths":"-beat-"+cycle.value)+".json");
        }catch(e){
            if(current===epoch){status.textContent=e.message;content.replaceChildren();}
        }
    }
    for(const [view,label] of Object.entries(tabs)){
        const b=el(nav,"button",label);b.dataset.view=view;
        b.onclick=()=>{active=view;refresh();};
    }
    for(const box of [$("ws-options"),$("ws-track")]){
        box.oninput=()=>{invalidate();status.textContent="参数已改动，点「重新分析」更新结果。";};
    }
    $("ws-update").onclick=()=>refresh(true);
    for(const field of [port,speed,cycle])field.addEventListener("change",()=>refresh());
    speed.addEventListener("input",invalidate);
    refresh();
}
