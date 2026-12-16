import {beginRun} from "./run_logs.js";
import {parameterLabels,geometrySummary} from "./network_editor.js";
import {openFigure} from "./research_plot.js";
import {quickPlot} from "./quick_plot.js";
import {download,showSummary} from "./tree_lab.js";
import {rebuildTree,terminalList} from "./tree_model.js";
import {units,quantity,methods,boundary} from "./boundary.js";

const drafts=new WeakMap();
function optionList(select,choices){
    for(const [key,label] of Object.entries(choices))select.add(new Option(label,key));
}
async function readFile(input){
    const f=input.files[0];input.value="";
    if(!f||f.size>1048576)throw Error("文件须小于 1 MiB");
    return f.text();
}
function checkedJSON(data){
    const s=JSON.stringify(data);
    if(new Blob([s]).size>1048576)throw Error("方案超过 1 MiB，请减少采样点");
    return s;
}
export function treeLab(node,settings,catalog,post,apply,editable=true){
    const dlg=document.createElement("dialog");
    dlg.setAttribute("aria-label","血管树与边界波形");
    dlg.className="research-dialog artery-lab studio-tree";
    dlg.innerHTML=`
    <div class="research-row tree-title"><strong></strong><button id="tree-close">关闭</button></div>
    <p role="status" aria-live="polite"></p>
    <div class="research-row"><b>血管与连接</b><input type="search" aria-label="筛选血管" placeholder="查找血管或节点编号">
      <button id="tree-refresh">更新端口</button><button id="tree-reset">恢复原参数</button>
      <button class="research-save" id="tree-commit">应用到画布</button></div>
    <small id="tree-help"></small>
    <div class="artery-grid"><table><thead></thead><tbody></tbody></table></div>
    <div class="artery-description"></div>
    <div class="research-row"><b>独立 1D 试算</b>
      <label>时长 (s) <input id="tree-time" type="number" step="any" min="0" max="60"></label>
      <label>输出区间 <input id="tree-steps" type="number" min="1" max="10000" value="100"></label>
      <button id="tree-save">保存试算方案</button><label>载入方案 <input type="file" accept=".json" id="tree-load"></label>
    </div>
    <small>使用当前表格，暂不连接外部组件。轴向正值为入口流入、出口流出。默认等压，用于检查静息状态。波形请单独保存。</small>
    <section class="boundary-editor">
      <select id="tree-port" aria-label="选择外端口" size="7"></select>
      <div><div class="research-row">
        <select aria-label="波形单位" id="tree-unit"></select><select id="tree-method" aria-label="拟合或插值方法"></select>
        <label hidden>谐波数 <input type="number" id="tree-harmonics" min="1" max="32" value="1"></label>
        <button id="tree-preview">预览波形</button></div>
      <small id="tree-hint"></small>
      <textarea id="tree-data" rows="4" aria-label="波形数据" spellcheck="false"></textarea>
      <label>导入 CSV <input type="file" id="tree-csv" accept=".csv,.txt"></label></div>
    </section>
    <div class="research-row"><button id="tree-solve" class="research-save">运行 1D 试算</button>
      <span id="tree-summary"></span></div><div class="artery-results"></div>`;
    const $=sel=>dlg.querySelector(sel),msg=$("[role=status]"),out=$(".artery-results");
    const port=$("#tree-port"),unit=$("#tree-unit"),method=$("#tree-method"),order=$("#tree-harmonics"),data=$("#tree-data");
    const duration=$("#tree-time"),steps=$("#tree-steps");
    const initial=node.params.config.network;
    $(".tree-title strong").textContent=node.id+"　·　"+initial.length+" 段血管";
    $("#tree-help").textContent=editable?"相同的节点编号表示连通，编号从 1 连续递增。编辑后点「更新端口」检查分叉，点「应用到画布」保留修改。":
        "整张画布联合试算。请在画布连线或双击单个树模块修改拓扑。";
    $("#tree-refresh").hidden=!editable;
    const error=e=>{msg.textContent=e.message;msg.dataset.error="true";msg.scrollIntoView({block:"nearest"});};
    const invalidate=()=>{out.replaceChildren();msg.textContent="";delete msg.dataset.error;};
    const keys=["sn","tn",...Object.keys(parameterLabels).filter(k=>initial.some(v=>Object.hasOwn(v,k)))];
    const head=$("thead").insertRow();
    for(const text of ["血管","起点","终点",...keys.slice(2).map(k=>parameterLabels[k])]){
        const th=document.createElement("th");th.textContent=text;head.append(th);
    }
    const rows=initial.map((v,i)=>{
        const tr=$("tbody").insertRow(),inputs={};
        tr.insertCell().textContent=(i+1)+"  "+v.label;
        for(const key of keys){
            const cell=tr.insertCell();
            if(!Object.hasOwn(v,key)){cell.textContent="—";continue;}
            const e=inputs[key]=document.createElement("input");
            e.type="number";e.step=["sn","tn","M"].includes(key)?"1":"any";
            // Suppress binary roundoff in the table without rounding a saved
            // parameter, including when another row is edited.
            const short=Number(v[key].toPrecision(12));
            const clean=Math.abs(short-v[key])<=2*Number.EPSILON*Math.abs(v[key])?short:v[key];
            e.value=e.defaultValue=clean;e.setAttribute("aria-label",v.label+" "+key);
            if(key==="sn"||key==="tn"){e.readOnly=!editable;e.className="endpoint";}
            cell.append(e);
        }
        const read=()=>Object.fromEntries(Object.entries(inputs).map(([k,e])=>[k,e.value===e.defaultValue?v[k]:e.valueAsNumber]));
        const describe=()=>{
            $("tr.current")?.classList.remove("current");tr.classList.add("current");
            const kind=v.vesselType==="vein"?"Vein1D":"Rp" in v?"TaperedVessel1D":"Vessel1D";
            $(".artery-description").textContent=v.label+" · "+geometrySummary(kind,read());
        };
        tr.onfocusin=tr.oninput=tr.onclick=describe;
        tr.studioNode=()=>({label:v.label,...read()});
        return {tr,read,describe};
    });
    rows[0].describe();
    $("input[type=search]").oninput=e=>{
        e.stopPropagation();
        const q=e.target.value.trim().toLowerCase();
        for(const {tr,read} of rows){
            const {sn,tn}=read();
            tr.hidden=!tr.textContent.toLowerCase().includes(q)&&!["n"+sn,"n"+tn].includes(q);
        }
    };
    function draft(){
        const next=structuredClone(node);
        rows.forEach(({read},i)=>Object.assign(next.params.config.network[i],read()));
        return rebuildTree(next,settings,catalog);
    }
    const cache=drafts.get(node);
    duration.value=cache?.duration??settings.duration_s;
    steps.value=cache?.steps??100;
    let ports=[],states=new Map(cache?.states),active;
    for(const [u,[kind]] of Object.entries(units))unit.add(new Option(quantity[kind]+" · "+u,u));
    optionList(method,methods);
    function remember(){
        if(!active)return;
        const w=states.get(active);
        if(w?.auto&&w.text===data.value&&w.unit===unit.value&&w.method===method.value)return;
        states.set(active,{unit:unit.value,method:method.value,text:data.value,harmonics:order.valueAsNumber});
    }
    function hint(){
        order.parentElement.hidden=method.value!=="fourier";
        $("#tree-hint").textContent="time_s,value · "+unit.value+" · "+(method.value==="fourier"?
            "输入一周期，末点仅确定周期，拟合后循环。":"从 0 s 开始，覆盖全程，不外推。")+
            (unit.value==="cm/s"||unit.value==="m/s"?" 速度按瞬时端面 Q/A 给定。":"");
    }
    function show(){
        active=port.value;
        const w=states.get(active);
        unit.value=w.unit;method.value=w.method;order.value=w.harmonics;data.value=w.text;hint();
    }
    function refresh(next){
        remember();
        ports=terminalList(next,settings,catalog);
        port.replaceChildren();
        for(const p of ports){
            if(!states.has(p.key))states.set(p.key,{unit:"Pa",method:"linear",harmonics:1,
                text:"time_s,value\n0,"+p.baseline+"\n"+duration.value+","+p.baseline,auto:true});
            const w=states.get(p.key);
            if(w.auto)w.text="time_s,value\n0,"+p.baseline+"\n"+duration.value+","+p.baseline;
            port.add(new Option(p.name+" "+(p.end==="in"?"入口":"出口")+" · "+p.label+"  ["+w.unit+"]",p.key));
        }
        port.value=states.has(active)&&ports.some(p=>p.key===active)?active:ports[0].key;
        show();
        $("#tree-summary").textContent=ports.length+" 个外端口 · "+ports.filter(p=>states.get(p.key).auto).length+" 个使用默认压力";
    }
    refresh(node);
    port.oninput=e=>e.stopPropagation();
    port.onchange=()=>{remember();show();};
    dlg.oninput=invalidate;
    unit.onchange=()=>{
        const p=ports.find(p=>p.key===active),old=states.get(active);
        if(old.auto&&data.value===old.text){
            const base=units[unit.value][0]==="pressure"?p.baseline/units[unit.value][1]:0;
            data.value="time_s,value\n0,"+base+"\n"+duration.value+","+base;
        }
        remember();hint();
        port.selectedOptions[0].textContent=port.selectedOptions[0].textContent.replace(/\[.*\]$/,"["+unit.value+"]");
    };
    method.onchange=()=>{remember();hint();};
    data.oninput=()=>remember();
    $("#tree-csv").onchange=async e=>{
        const target=active;
        try{
            const text=await readFile(e.target);
            if(active!==target)throw Error("所选端口已改变，请重新导入");
            data.value=text;remember();invalidate();
        }catch(err){error(err);}
    };
    $("#tree-refresh").onclick=()=>{try{refresh(draft());invalidate();msg.textContent="拓扑检查通过";}catch(e){error(e);}};
    $("#tree-reset").onclick=()=>{
        for(const e of dlg.querySelectorAll("tbody input"))e.value=e.defaultValue;
        rows[0].describe();invalidate();refresh(node);
    };
    function rememberDraft(){
        remember();
        return {states:structuredClone(states),duration:duration.value,steps:steps.value};
    }
    $("#tree-commit").onclick=()=>{
        try{
            const next=draft();refresh(next);
            const saved=apply(next);
            if(saved)drafts.set(saved,rememberDraft());
            dlg.close();
        }catch(e){error(e);}
    };
    function convert(p,w,t,s){
        try{return {node:Number(p.name.slice(1)),...boundary(w,t,s)};}
        catch(e){throw Error(p.name+" · "+p.label+" · "+e.message);}
    }
    $("#tree-preview").onclick=()=>{
        try{
            refresh(draft());
            const p=ports.find(p=>p.key===active),w=convert(p,states.get(active),duration.valueAsNumber,steps.valueAsNumber);
            openFigure({title:p.name+" · "+p.label,xlabel:"时间 (s)",ylabel:unit.value,
                series:[{name:p.name,p:w.samples.map(([t,v])=>[t,v/units[unit.value][1]])}]});
        }catch(e){error(e);}
    };
    function config(next){
        return {blood:{rho:settings.rho,mu:settings.mu,sigma:.5},
            solver:{Period:60/settings.hr,Ccfl:settings.cfl,couplingConservativeJunctions:true},
            network:next.params.config.network};
    }
    function grid(t,s){
        if(!(typeof t==="number"&&t>0&&t<=60&&Number.isInteger(s)&&s>0&&s<=10000&&s*ports.length<=100000))
            throw Error("时长限 0–60 s，区间数 1–10000，最多 10 万个端口采样");
    }
    function request(){
        const next=draft();refresh(next);
        const t=duration.valueAsNumber,s=steps.valueAsNumber;
        grid(t,s);
        const body={config:config(next),duration:t,steps:s,waves:ports.map(p=>convert(p,states.get(p.key),t,s))};
        checkedJSON(body);
        return body;
    }
    $("#tree-save").onclick=()=>{
        try{
            const body=request();
            const inputs=ports.map(p=>({key:p.key,...states.get(p.key)}));
            download(checkedJSON({...body,inputs}),node.id+"-waves.json");
        }catch(e){error(e);}
    };
    $("#tree-load").onchange=async e=>{
        try{
            const a=JSON.parse(await readFile(e.target)),next=draft();refresh(next);grid(a.duration,a.steps);
            if(JSON.stringify(a.config)!==JSON.stringify(config(next))||a.waves.length!==ports.length)
                throw Error("方案与血管、连接或全局设置不一致");
            const loaded=new Map();
            for(const p of ports){
                const w=a.waves.find(x=>"n"+x.node===p.name);
                if(!w||!Object.hasOwn(quantity,w.kind))throw Error("外端口不匹配");
                const input=a.inputs?a.inputs.find(v=>v.key===p.key):{
                    unit:{pressure:"Pa",velocity:"m/s",flow:"m³/s"}[w.kind],method:"linear",
                    harmonics:1,text:w.samples.map(pair=>pair.join(",")).join("\n")};
                const test=convert(p,input,a.duration,a.steps);
                if(test.kind!==w.kind||!Number.isInteger(input.harmonics))throw Error("波形类型或谐波数不匹配");
                loaded.set(p.key,{text:input.text,unit:input.unit,method:input.method,harmonics:input.harmonics});
            }
            duration.value=a.duration;steps.value=a.steps;active=null;states=loaded;
            refresh(next);invalidate();msg.textContent="已载入波形方案";
        }catch(err){error(err);}
    };
    $("#tree-solve").onclick=async()=>{
        invalidate();
        const trace=beginRun("1D 波形",node.id);
        const controls=[...dlg.querySelectorAll("button,input,textarea,select")].filter(e=>e.id!=="tree-close");
        try{
            const body=request();controls.forEach(e=>e.disabled=true);msg.textContent="原生求解中…";
            const {csv,summary}=await post("/api/multiscale/tree-wave",body);
            if(!dlg.open||JSON.stringify(body)!==JSON.stringify(request())){
                trace.finish("草稿已变化或窗口已关闭",true);return;
            }
            if(summary?.intervals!==body.steps||summary.ports?.length!==ports.length)throw Error("端口统计不完整");
            const [header,...lines]=csv.trim().split(/\r?\n/),cols=header.split(","),values=lines.map(s=>s.split(",").map(Number));
            const stride=body.waves.some(w=>w.kind==="velocity")?3:2;
            msg.textContent="完成 "+values.length+" 个区间 · 最大区间容积余差 "+summary.peak_abs_interval_residual_m3.toExponential(3)+" m³";
            trace.finish(msg.textContent);
            const save=document.createElement("button");save.textContent="端口 CSV";save.onclick=()=>download(csv,node.id+"-ports.csv");out.append(save);
            const charts=[];
            ["压力 (Pa)","流量 (m³/s)","速度 (m/s)"].slice(0,stride).forEach((title,i)=>{
                const series=[];
                for(let j=3+i;j<cols.length;j+=stride)series.push({name:cols[j].split("_")[0],p:values.map(r=>[(r[0]+r[1])/2,r[j]])});
                for(let k=0;k<series.length;k+=32){
                    const b=document.createElement("button");b.textContent=title+(series.length>32?" · "+(k/32+1):"");
                    const spec={title:node.id+" · 区间均值",xlabel:"时间 (s)",ylabel:title,series:series.slice(k,k+32)};
                    charts.push(spec);
                    b.onclick=()=>openFigure(spec);out.append(b);
                }
            });
            quickPlot(out,...charts);
            showSummary(out,node.id,body,csv,summary);out.scrollIntoView({block:"nearest"});
        }catch(e){out.replaceChildren();trace.error(e);error(e);}finally{controls.forEach(e=>e.disabled=false);}
    };
    $("#tree-close").onclick=()=>dlg.close();
    dlg.onclose=()=>{drafts.set(node,rememberDraft());dlg.remove();};
    document.body.append(dlg);dlg.showModal();
}
