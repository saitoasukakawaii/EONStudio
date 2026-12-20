import {parameters,candidate,parseWave,observe,fit,sensitivity} from "./zero_math.js";
import {fields} from "./inspector.js";
import {unit as zeroUnit} from "./results.js";
import {rangeFor} from "./parameter_model.js";
import {parameterLabels} from "./network_editor.js";
import {quickPlot} from "./quick_plot.js";

const $=id=>document.getElementById(id);
const fmt=v=>v===null?"—":String(+v.toPrecision(7));
const kinds={mean:"全拍均值",min:"最小值",max:"最大值",last:"末采样值",point:"指定时刻",wave:"时变波形",cycle:"整拍波形"};
function options(select,entries){
    for(const [key,label] of entries)select.add(new Option(label,key));
}
function row(table,values){
    const tr=table.insertRow();
    for(const value of values)tr.insertCell().textContent=value;
    return tr;
}
function table(headers){
    const el=document.createElement("table");
    const tr=el.createTHead().insertRow();
    for(const text of headers)tr.appendChild(document.createElement("th")).textContent=text;
    $("result").append(el);
    return el.createTBody();
}
function input(container,type,value,title){
    const el=document.createElement("input");
    el.type=type;el.setAttribute("aria-label",title);
    if(type==="number"){el.step="any";el.value=value;}
    container.append(el);
    return el;
}

export async function zeroStudy(mode,bridge){
    const inverse=mode==="inverse",tree=bridge.dimension==="1d";
    const unit=tree?k=>k.endsWith("_Pa")?"Pa":k.endsWith("_m3_s")?"m³/s":"m/s":zeroUnit;
    if(tree){kinds.mean="区间均值";kinds.cycle="全程波形";}
    document.title=(inverse?"参数反演":"参数敏感性")+(tree?" · 1D 血管网络":" · 0D 集总模型");
    document.body.innerHTML=`<div class="study-title"><h1></h1><span id="source"></span><button id="reload">重新读取画布</button><button id="exit">关闭</button></div>
    <section id="bar"><button id="start" disabled></button><button id="stop" disabled>停止</button><span id="state" role="status"></span></section>
    <fieldset disabled id="study-inputs"><section>
    <div class="line"><h2>模型参数</h2><span id="count"></span><input type="search" id="filter" placeholder="搜索组件、参数或单位"><button id="all">勾选可见项</button><button id="none">清空</button></div>
    <div class="list"><table><thead><tr><th>选取</th><th>组件 · 参数</th><th>基线</th><th>下界</th><th>上界</th></tr></thead><tbody id="params"></tbody></table></div>
    <small>列出全局物理量、组件数值和求解器默认项。范围预设为基线 ±30%，零值按约束取 [0, 1] 或 [−1, 1]。请按实际单位调整。</small>
    </section><section><div class="line"><h2 id="target-title"></h2><button id="add">＋ 添加目标</button></div>
    <p id="domain"></p><div id="targets"></div><div id="settings"></div></section></fieldset>
    <section id="report" hidden><div class="line"><h2>分析结果</h2><button id="save">保存分析 JSON</button><button id="apply" hidden>将候选参数应用到画布</button></div>
    <div id="result"></div></section>`;
    if(tree){
        document.querySelector("#study-inputs small").textContent="逐段选择连续物理参数。单位为 SI，使用当前草稿的端口波形。网格和连接不参与拟合。";
        $("apply").textContent="将候选参数写回树草稿";
    }
    document.querySelector("h1").textContent=document.title;
    $("start").textContent=inverse?"开始反演":"计算敏感性";
    $("target-title").textContent=inverse?"反演目标":"响应量";
    $("settings").innerHTML=inverse?
        '<label>评估预算 <input id="budget" type="number" min="3" value="60"></label><p>有界坐标搜索。每个目标的均方误差除以尺度²后，按权重取加权平均。尺度与通道同单位，可填测量标准差。波形按各观测时刻线性插值，超出时段将停止。多参数拟合可能存在多个解。</p>':
        '<label>扰动占区间宽度 (%) <input id="step" type="number" step="any" min="0" max="50" value="1"></label><p>局部中心差分，边界处用单侧差分。'+(tree?'全程波形按各区间中点比较':'整拍波形按相同心动相位比较')+'，显示导数均方根。归一化值为导数绝对值 × 区间宽度 / 基线响应均方根。零响应仅报告原始导数。</p>';
    let config,channels,time,resultDefaults,rows=[],busy=false,cancelled=false;
    function state(text,error=false){
        $("state").textContent=text;$("state").classList.toggle("bad",error);
    }
    function lock(v){
        busy=v;$("study-inputs").disabled=$("start").disabled=v||!channels;
        $("stop").disabled=!v;$("reload").disabled=v;
    }
    function invalidate(){
        $("report").hidden=true;$("apply").onclick=$("save").onclick=null;
        $("result").replaceChildren();
    }
    function update(){
        $("count").textContent=rows.filter(r=>r.check.checked).length+" / "+rows.length+" 项";
    }
    function select(value){
        for(const r of rows)if(!value||!r.tr.hidden)r.check.checked=value;
        update();invalidate();
    }
    $("all").onclick=()=>select(true);$("none").onclick=()=>select(false);
    $("filter").oninput=()=>{
        for(const r of rows)r.tr.hidden=!r.tr.textContent.toLowerCase().includes($("filter").value.trim().toLowerCase());
    };
    $("study-inputs").oninput=e=>{if(e.target.id!=="filter"){invalidate();update();}};
    $("exit").onclick=()=>window.close();
    $("stop").onclick=()=>{cancelled=true;state("当前原生计算结束后停止…");};
    window.addEventListener("pagehide",()=>{cancelled=true;});
    function check(){
        if(cancelled)throw Error("分析已停止");
        if(!bridge.current(config))throw Error("模型已变化，请重新读取画布");
    }
    async function solve(model,selected){
        check();
        if(tree){const result=await bridge.solve(model);check();return result;}
        const r=await fetch("/api/run",{method:"POST",headers:{"Content-Type":"application/json"},
            body:JSON.stringify({config:model,study_channels:selected})});
        const data=await r.json();
        check();
        if(!r.ok)throw Error(data.error||"原生求解失败");
        if(!data.summary.converged)throw Error("0D 求解未收敛，请检查模型、参数边界和周期设置");
        return data;
    }
    function addTarget(){
        invalidate();
        const item=document.createElement("div");
        item.className="target";
        item.innerHTML=`<div class="line"><select aria-label="物理量" class="channel"></select><select aria-label="目标类型" class="kind"></select>
            <label>时间 (s) <input class="time" type="number" step="any"></label><label>目标值 <input class="value" type="number" step="any"></label>
            <label>权重 <input class="weight" type="number" min="0" step="any" value="1"></label>
            <label>尺度 <input class="scale" type="number" min="0" step="any" value="1"></label>
            <button>移除</button></div>
            <div class="wave"><label>观测 CSV · 时间 (s), 通道值 <input type="file" accept=".csv,.txt"></label>
            <textarea rows="4" aria-label="观测波形" placeholder="time_s,value"></textarea></div>`;
        const find=q=>item.querySelector(q);
        options(find(".channel"),channels.map(k=>[k,k+" "+unit(k)]));
        const kind=find(".kind");
        options(kind,Object.entries(kinds).filter(([k])=>k!==(inverse?"cycle":"wave")));
        find(".time").value=time[0];
        kind.onchange=()=>{
            find(".time").parentElement.hidden=kind.value!=="point";
            find(".wave").hidden=kind.value!=="wave";
            find(".value").parentElement.hidden=!inverse||kind.value==="wave";
            for(const s of [".weight",".scale"])find(s).parentElement.hidden=!inverse;
        };
        kind.onchange();
        find("button").onclick=()=>{item.remove();invalidate();};
        find('[type="file"]').onchange=async e=>{
            const file=e.target.files[0];if(!file)return;
            try{
                const text=await file.text();parseWave(text);
                if(busy)throw Error("请在停止分析后重新选择波形");
                find("textarea").value=text;invalidate();state("已导入 "+file.name);
            }catch(error){find("textarea").value="";state(error.message,true);}
        };
        $("targets").append(item);
    }
    $("add").onclick=addTarget;
    function readTargets(){
        const targets=[...$("targets").children].map(item=>{
            const value=q=>item.querySelector(q).value;
            const number=q=>item.querySelector(q).valueAsNumber;
            const kind=value(".kind"),channel=value(".channel");
            const t={channel,kind,label:channel+" · "+kinds[kind]+" "+unit(channel)};
            if(kind==="point"){
                t.times=[number(".time")];t.label+=" @ "+t.times[0]+" s";
                if(!Number.isFinite(t.times[0]))throw Error("请填写目标时刻");
            }
            if(inverse){
                if(kind==="wave")Object.assign(t,parseWave(value("textarea")));
                else t.values=[number(".value")];
                t.weight=number(".weight");t.scale=number(".scale");
                if(!t.values.every(Number.isFinite)||!(t.weight>0&&t.scale>0))throw Error("请填写目标值，并设置正权重和尺度");
            }
            return t;
        });
        if(!targets.length)throw Error("请至少添加一个目标");
        return targets;
    }
    async function reload(){
        channels=null;cancelled=false;lock(true);invalidate();
        $("params").replaceChildren();$("targets").replaceChildren();$("filter").value="";
        $("count").textContent=$("domain").textContent=$("source").textContent="";
        try{
            config=bridge.read();state("正在运行当前画布的原生基线…");
            const result=await solve(config,[]);
            const empty=new Set(config.modules.filter(m=>["Pressure","Junction"].includes(m.type)).map(m=>"V_"+m.name));
            channels=result.channels.filter(k=>!empty.has(k));time=result.series.phase_s;
            $("source").textContent=(config.title||"未命名模型")+" · "+config.modules.length+" 个组件";
            $("domain").textContent=(tree?"端口区间均值 · 中点时刻 ":"最后一拍 · ")+time[0]+" 至 "+time.at(-1)+" s · 原生 "+time.length+" 点";
            resultDefaults=result.defaults;
            rows=parameters(config,resultDefaults).map(p=>{
                const [name,u]=tree?[p.loadField?p.spec.label:parameterLabels[p.key]??p.spec.label??p.key,p.spec.unit]:
                    p.key==="Kf"&&p.type==="Diaphragm"?["阻尼系数","N·s/m"]:fields[p.key]||[p.key,p.spec.unit];
                const label=name.startsWith(p.key+" · ")?name.slice(p.key.length+3):name;
                const suffix=u&&u!=="1"&&!label.endsWith("("+u+")")?" ("+u+")":"";
                const tr=row($("params"),["",p.name+(label===p.key?"":" · "+label)+suffix,(p.implicit?"默认 ":"")+fmt(p.initial),"",""]);
                tr.cells[2].title=String(p.initial);
                const [min,max]=rangeFor(p);
                const check=input(tr.cells[0],"checkbox",null,p.name);
                const low=input(tr.cells[3],"number",min,p.name+" 下界");
                const high=input(tr.cells[4],"number",max,p.name+" 上界");
                return {tr,check,p,low,high};
            });
            update();addTarget();state("基线计算完成。请选择参数和观测通道。");
        }catch(error){channels=null;state(error.message,true);}
        finally{lock(false);}
    }
    $("reload").onclick=reload;
    $("start").onclick=async()=>{
        cancelled=false;invalidate();lock(true);
        let n=0;
        try{
            const params=rows.filter(r=>r.check.checked).map(({p,low,high})=>({...p,low:low.valueAsNumber,high:high.valueAsNumber}));
            const targets=readTargets();
            const selected=[...new Set(targets.map(t=>t.channel))];
            const limit=inverse?$("budget").valueAsNumber:1+2*params.length;
            const step=inverse?null:$("step").valueAsNumber/100;
            const evaluate=async x=>{
                state("原生评估 "+(++n)+" / "+limit);
                const {series}=await solve(candidate(config,params,x),selected);
                return observe(series,targets);
            };
            const result=inverse?await fit(params,targets,limit,evaluate):await sensitivity(params,step,evaluate);
            check();
            $("apply").hidden=!inverse;
            if(inverse){
                const {base,best,reason}=result;
                state(reason+" · "+n+" 次评估 · 目标函数 "+fmt(base.loss)+" → "+fmt(best.loss)+
                    (result.underdetermined?" · 观测数少于参数数，解可能不唯一":""),result.underdetermined);
                const p=table(["参数","原值","拟合值","下界","上界"]);
                params.forEach((v,i)=>row(p,[v.name,v.initial,fmt(best.x[i]),v.low,v.high]));
                const t=table(["目标","观测","预测","权重","基线 RMSE","拟合 RMSE"]);
                targets.forEach((v,i)=>{
                    const wave=v.kind==="wave";
                    row(t,[v.label,wave?v.values.length+" 点":v.values[0],wave?"见下图":fmt(best.predictions[i][0]),v.weight,fmt(base.errors[i]),fmt(best.errors[i])]);
                    if(wave)quickPlot($("result"),{title:v.channel+" · 时变波形",xlabel:"时间 (s)",ylabel:unit(v.channel),
                        series:[["观测",v.values],["基线",base.predictions[i]],["拟合",best.predictions[i]]].map(([name,y])=>({name,p:v.times.map((x,j)=>[x,y[j]])}))});
                });
                $("apply").disabled=best.loss>=base.loss;
                $("apply").onclick=()=>{
                    if(!confirm(tree?"将表中的候选参数写回当前 1D 试算草稿？":"将表中的候选参数写回当前画布？可在原窗口撤销。"))return;
                    try{bridge.commit(config,params,best.x,resultDefaults);$("apply").disabled=$("start").disabled=true;state(tree?"已写回草稿，点击应用到画布保留更改。":"已写回。请复算或重新读取画布。");}
                    catch(error){state(error.message,true);}
                };
            }else{
                state(n+" 次原生评估完成 · 按归一化敏感性降序排列");
                const tableBody=table(["参数","响应量","差分下点","差分上点","导数 / 波形 RMS","归一化"]);
                for(const r of result.rows)row(tableBody,[r.name,targets[r.target].label,fmt(r.a),fmt(r.b),fmt(r.derivative),fmt(r.relative)]);
            }
            $("save").onclick=()=>{
                const a=document.createElement("a");
                a.download=(tree?"1D-":"0D-")+mode+".json";
                a.href=URL.createObjectURL(new Blob([JSON.stringify({mode,config,params,targets,step,limit,result})],{type:"application/json"}));
                a.click();setTimeout(()=>URL.revokeObjectURL(a.href),30000);
            };
            $("report").hidden=false;$("report").scrollIntoView({block:"nearest"});
        }catch(error){state((n?"第 "+n+" 次评估 · ":"")+error.message,true);}
        finally{lock(false);}
    };
    await reload();
}
