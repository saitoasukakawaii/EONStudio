import {unitView,unitLabel,setNumber,plotView} from "./unit_system.js";
import {displayWave,changeWaveUnit} from "./boundary.js";
import {beginRun} from "./run_logs.js";
import {parameterLabels,geometrySummary} from "./network_editor.js";
import {openFigure} from "./research_plot.js";
import {quickPlot} from "./quick_plot.js";
import {openTreeWaves} from "./tree_waves.js";
import {download,showSummary,samples} from "./tree_lab.js";
import {rebuildTree,terminalList,treeNote} from "./tree_model.js";
import {bloodFields,mixedFields,vesselKind,validValue} from "./parameter_model.js";
import {topology} from "./topology.js";
import {vesselDetails} from "./vessel_details.js";
import {openTreeStudy} from "./tree_study.js";
import {boundaries,describePort,renderOutlet,restoreLoads} from "./outlets.js";
import {waveLibrary} from "./wave_library.js";
import {units,quantity,methods,boundary} from "./boundary.js";

import {showLink} from "./canvas_boundary.js";
import {asWave} from "./boundary_editor.js";
import {drafts,presetFor,presetTrial,presetLabel,editorTrial} from "./tree_project.js";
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
export function treeLab(node,settings,catalog,post,apply,editable=true,draftKey=node,section="model",links=new Map(),checkpoint=()=>{}){
    const dlg=document.createElement("dialog");
    dlg.setAttribute("aria-label","血管树与边界波形");
    dlg.className="research-dialog artery-lab studio-tree";
    dlg.innerHTML=`
    <div class="research-row tree-title"><strong></strong>
      <div class="research-row"><button id="tree-to-model">血管与连接</button><button id="tree-to-settings">求解工况</button>
      <button id="tree-to-boundary">边界条件</button><button id="tree-wave-result" class="research-save" hidden>波分析</button>
      <button id="tree-close">关闭</button></div></div>
    <p role="status" aria-live="polite"></p>
    <section class="topology"></section>
    <small class="source-note"></small>
    <div class="research-row"><b>血管与连接</b><input type="search" aria-label="筛选血管" placeholder="查找血管或节点编号">
      <button id="tree-refresh">更新端口</button><button id="tree-reset">恢复原参数</button>
      <button class="research-save" id="tree-commit">应用到画布</button></div>
    <small id="tree-help"></small>
    <div class="artery-grid"><table><thead></thead><tbody></tbody></table></div>
    <div class="artery-description"></div>
    <div class="research-row" id="tree-blood"><b>全局血液参数</b></div>
    <div class="research-row" id="tree-simulation"><b>求解工况</b>
      <label>计算周期数 <input id="tree-cycles" type="number" step="1" min="1" placeholder="按时长"></label>
      <span id="tree-period"></span><button id="tree-ten" hidden></button><button id="tree-defaults" hidden>恢复预设边界</button>
      <label>时长 (s) <input id="tree-time" type="number" step="any" min="0" max="60"></label>
      <label>总输出区间 <input id="tree-steps" type="number" min="1" max="10000" value="100"></label>
      <label id="load-step" hidden>最大步长 (s) <input id="tree-dt" type="number" step="any" min="0" placeholder="自动"></label>
      <button id="tree-save">保存试算方案</button><label>载入方案 <input type="file" accept=".json" id="tree-load"></label>
    </div>
    <small>周期数按首个循环入口或全局心率换算，也可直接改总时长。独立试算按固定时长运行，不判定周期收敛。选择端口可修改波形或负载。</small>
    <small id="tree-preset-info"></small>
    <section class="boundary-editor">
      <select id="tree-port" aria-label="选择外端口" size="7"></select>
      <div><div id="load-controls" class="research-row"></div><div id="load-body"></div>
      <div id="wave-controls"><div class="research-row">
        <label>给定方式 <select id="tree-mode"><option value="wave">时变波形</option><option value="constant">定值</option></select></label>
        <label hidden>边界值 <input type="number" step="any" id="tree-value" required></label></div><div class="wave-library"></div><div class="research-row">
        <select aria-label="波形单位" id="tree-unit"></select><select id="tree-method" aria-label="拟合或插值方法"></select>
        <label><input type="checkbox" id="tree-repeat">单周期循环</label>
        <label hidden>谐波数 <input type="number" id="tree-harmonics" min="1" max="32" value="1"></label>
        <button id="tree-preview">预览波形</button></div>
      <small id="tree-hint"></small>
      <textarea id="tree-data" rows="4" aria-label="波形数据" spellcheck="false"></textarea>
      <label>导入 CSV <input type="file" id="tree-csv" accept=".csv,.txt"></label></div></div>
    </section>
    <div class="research-row"><button id="tree-solve" class="research-save">运行 1D 试算</button>
      <button id="tree-cancel" hidden>停止求解</button><span id="tree-progress" role="timer"></span>
      <button id="tree-sensitivity">参数敏感性分析</button>
      <button id="tree-inverse">参数反演</button>
      <span id="tree-summary"></span></div><div class="artery-results"></div>`;
    const $=sel=>dlg.querySelector(sel),msg=$("[role=status]"),out=$(".artery-results");
    const port=$("#tree-port"),unit=$("#tree-unit"),method=$("#tree-method"),order=$("#tree-harmonics"),data=$("#tree-data");
    const duration=$("#tree-time"),steps=$("#tree-steps");
    const initial=node.params.config.network;
    $(".source-note").textContent=treeNote(node.id);
    $("#tree-help").textContent=editable?"相同的节点编号表示连通，编号从 1 连续递增。编辑后点「更新端口」检查分叉，点「应用到画布」保留修改。":
        "整张画布联合试算。请在画布连线或双击单个树模块修改拓扑。";
    $("#tree-refresh").hidden=!editable;
    const error=e=>{msg.textContent=e.message;msg.dataset.error="true";msg.scrollIntoView({block:"nearest"});};
    let running;
    const stop=$("#tree-cancel"),progress=$("#tree-progress");
    const invalidate=()=>{if(!running)progress.textContent="";waveResult.hidden=true;waveResult.launch=null;out.replaceChildren();msg.textContent="";delete msg.dataset.error;};
    const controls=new Map();
    for(const [key,spec] of Object.entries(bloodFields)){
        const input=document.createElement("input"),label=document.createElement("label");
        input.type="number";input.step="any";input.id="tree-"+key;
        input.setAttribute("aria-label","全局."+key);
        input.oninput=invalidate;
        label.append(key+(spec.unit?" ("+unitView(spec.unit).unit+") ":" "),input);
        $("#tree-blood").append(label);
        controls.set(key,input);
    }
    function setBlood(values){
        for(const [key,input] of controls)setNumber(input,values[key]??bloodFields[key].default,bloodFields[key].unit);
    }
    function blood(){
        const result={};
        for(const [key,input] of controls){
            if(!validValue(bloodFields[key],input.nativeValue()))throw Error("无效血液参数 "+key);
            result[key]=input.nativeValue();
        }
        return result;
    }
    setBlood(settings);
    let rows,diagram,aliases=new Map();
    function populate(network){
        network=network.map(v=>{
            const values={...v};
            for(const [k,s] of Object.entries(mixedFields(vesselKind(v))))
                if(s.optional&&!Object.hasOwn(v,k))values[k]=s.default;
            return values;
        });
        $("thead").replaceChildren();$("tbody").replaceChildren();
        $("input[type=search]").value="";
        $(".tree-title strong").textContent=node.id+"　·　"+network.length+" 段血管";
        const keys=["sn","tn",...Object.keys(parameterLabels).filter(k=>network.some(v=>Object.hasOwn(v,k)))];
        const head=$("thead").insertRow();
        const unitFor=(k,v)=>mixedFields(vesselKind(v))[k]?.unit;
        for(const text of ["血管","起点","终点",...keys.slice(2).map(k=>unitLabel(parameterLabels[k],unitFor(k,network.find(v=>Object.hasOwn(v,k)))))]){
            const th=document.createElement("th");th.textContent=text;head.append(th);
        }
        rows=network.map((v,i)=>{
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
                const view=setNumber(e,v[key],unitFor(key,v));
                if(view.same)e.value=e.defaultValue=clean;e.setAttribute("aria-label",v.label+" "+key);
                if(key==="sn"||key==="tn"){e.readOnly=!editable;e.className="endpoint";}
                cell.append(e);
            }
            const read=()=>Object.fromEntries(Object.entries(inputs).map(([k,e])=>[k,e.nativeValue()]));
            const describe=()=>{
                $("tr.current")?.classList.remove("current");tr.classList.add("current");
                const kind=v.vesselType==="vein"?"Vein1D":"Rp" in v?"TaperedVessel1D":"Vessel1D";
                $(".artery-description").textContent=v.label+" · "+geometrySummary(kind,read());
            };
            tr.onfocusin=tr.oninput=tr.onclick=e=>{describe();diagram?.select(v.label,e.type!=="input");};
            tr.studioNode=()=>({label:v.label,...read()});
            return {tr,read,describe,v};
        });
    }
    const readNetwork=()=>rows.map(({read,v})=>({...v,...read()}));
    function choose(label){
        const current=rows.find(r=>r.v.label===label);
        const grid=$(".artery-grid");
        current.tr.hidden=false;current.describe();
        const r=current.tr.getBoundingClientRect(),g=grid.getBoundingClientRect();
        if(r.top<g.top+34||r.bottom>g.bottom)grid.scrollTop+=r.top-g.top-55;
    }
    populate(initial);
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
        const original=new Map(initial.map(v=>[v.label,v]));
        next.params.config.network=readNetwork().map(v=>{
            const before=original.get(v.label);
            for(const [k,spec] of Object.entries(mixedFields(vesselKind(v))))
                if(before&&spec.optional&&!Object.hasOwn(before,k)&&v[k]===spec.default)delete v[k];
            return v;
        });
        return rebuildTree(next,settings,catalog,!editable);
    }
    const spec=presetFor(node),cache=editorTrial(node,draftKey,settings),dt=$("#tree-dt");
    dt.value=cache?.maxDt??"";
    duration.value=cache?.duration??settings.duration_s;
    steps.value=cache?.steps??100;
    let ports=[],states=structuredClone(cache?.states??new Map()),active;
    const repeat=$("#tree-repeat"),cycles=$("#tree-cycles"),waveResult=$("#tree-wave-result");
    // Linked conditions overlay (and never replace) the local draft.
    function effective(p,source=states){
        const w=p.link?.state??source.get(p.key);
        return Object.hasOwn(w,"constant")?asWave(w,duration.value):w;
    }
    function resolved(source=states){
        return new Map(ports.map(p=>[p.key,effective(p,source)]));
    }
    function period(){
        // A prescribed periodic inlet determines the simulation clock.
        for(const p of ports){
            const w=effective(p);
            if(p.link?.reason||p.end!=="in"||!w||w.load||!(w.method==="fourier"||w.repeat))continue;
            return {seconds:samples(w.text,0,1).at(-1)[0],source:p.name+" 入口波形"};
        }
        return {seconds:60/settings.hr,source:"全局心率"};
    }
    function syncTime(){
        try{
            const {seconds,source}=period();
            const n=duration.valueAsNumber/seconds;
            const whole=Math.round(n);
            cycles.value=whole>0&&Math.abs(n-whole)<1e-8?whole:"";
            $("#tree-period").textContent=source+" · 每周期 "+(+seconds.toPrecision(7))+" s";
        }catch{
            cycles.value="";$("#tree-period").textContent="请检查入口的时间采样";
        }
    }
    cycles.oninput=()=>{
        try{
            const n=cycles.valueAsNumber;
            if(!Number.isInteger(n)||n<1)return;
            const t=period().seconds;
            const previous=duration.valueAsNumber/t;
            if(Number.isFinite(previous)&&previous>=1&&Number.isInteger(steps.valueAsNumber))
                steps.value=n*Math.max(1,Math.round(steps.valueAsNumber/previous));
            duration.value=n*t;
        }catch(e){error(e);}
    };
    cycles.onchange=syncTime;
    if(spec){
        const longRun=$("#tree-ten"),defaults=$("#tree-defaults");
        // Full-history structured-tree kernels have a quadratic cost.
        longRun.hidden=Object.values(spec.outlets).some(o=>o.kind==="singleTree");
        longRun.textContent="原算例 "+spec.cycles+" 周期";
        longRun.onclick=()=>{
            cycles.value=spec.cycles;cycles.dispatchEvent(new Event("input",{bubbles:true}));syncTime();
        };
        defaults.hidden=false;
        defaults.title="恢复本地入口波形、出口负载及单周期工况，保留血管参数与画布连线";
        defaults.onclick=()=>{
            try{
                const next=draft(),trial=presetTrial(next,spec,blood().rho);
                if(!window.confirm("恢复预设入口、出口和单周期工况？本地边界修改将被替换。画布连线及血管参数保留。"))return;
                active=null;states=trial.states;
                dt.value=trial.maxDt;duration.value=trial.duration;steps.value=trial.steps;
                refresh(next);port.value=trial.focus;show();invalidate();
                msg.textContent="已恢复预设，已连线端口仍由画布控制。";
            }catch(e){error(e);}
        };
    }
    duration.oninput=syncTime;
    repeat.onchange=()=>{remember();hint();syncTime();};
    $("#tree-to-settings").onclick=()=>$("#tree-simulation").scrollIntoView({block:"start"});
    $("#tree-to-model").onclick=()=>dlg.scrollTo(0,0);
    $("#tree-to-boundary").onclick=()=>$(".boundary-editor").scrollIntoView({block:"center"});
    waveResult.onclick=()=>waveResult.launch?.();
    for(const [u,[kind]] of Object.entries(units))unit.add(new Option(quantity[kind]+" · "+u,u));
    optionList(method,methods);
    const inputMode=$("#tree-mode"),single=$("#tree-value");
    function switchInput(){
        const fixed=inputMode.value==="constant";
        single.parentElement.hidden=!fixed;
        for(const e of [$(".wave-library"),method,data,$("#tree-csv").parentElement,$("#tree-hint")])e.hidden=fixed;
        if(fixed){order.parentElement.hidden=repeat.parentElement.hidden=true;}
        else hint();
    }
    inputMode.onchange=()=>{
        if(inputMode.value==="constant"){
            try{single.value=samples(data.value,0,1)[0][1];}catch{single.value=0;}
        }else if(Number.isFinite(single.valueAsNumber)){
            method.value="linear";repeat.checked=false;
            data.value=asWave({constant:single.valueAsNumber},duration.value).text;
        }
        switchInput();remember();syncTime();
    };
    single.oninput=()=>{if(Number.isFinite(single.valueAsNumber))remember();};
    let shown,untouched;
    function snapshot(){return [active,inputMode.value,unit.value,single.value,data.value,method.value,order.value,repeat.checked].join("\0");}
    function remember(){
        if(untouched===snapshot())return;
        untouched=null;
        if(!active||ports.find(p=>p.key===active)?.link)return;
        const w=states.get(active);
        if(w?.load)return;
        if(inputMode.value==="constant"){
            if(!Number.isFinite(single.valueAsNumber)){single.reportValidity();return;}
            const s=asWave({constant:single.valueAsNumber,unit:unit.value,harmonics:1},duration.value);
            data.value=s.text;
            states.set(active,s);
            return;
        }
        if(w?.auto&&!repeat.checked&&w.text===data.value&&w.unit===unit.value&&w.method===method.value)return;
        states.set(active,{unit:unit.value,method:method.value,text:data.value,harmonics:order.valueAsNumber,repeat:repeat.checked});
    }
    function hint(){
        order.parentElement.hidden=method.value!=="fourier";
        repeat.parentElement.hidden=method.value==="fourier";
        $("#tree-hint").textContent="time_s,value · "+unit.value+" · "+(method.value==="fourier"?
            "输入一周期，末点仅确定周期，拟合后循环。":repeat.checked?"单周期首末值需相同，按末点时间循环。":"从 0 s 开始，覆盖全程，不外推。")+
            (unit.value==="cm/s"||unit.value==="m/s"?" 速度按瞬时端面 Q/A 给定。":"");
    }
    function jump(key){
        remember();port.value=key;show();
        $("#load-controls").scrollIntoView({block:"center"});
        $("#tree-condition")?.focus({preventScroll:true});
    }
    function describeBoundaries(){
        const current=resolved();
        const loads=ports.filter(p=>!p.link?.reason&&current.get(p.key).load);
        $("#load-step").hidden=!loads.length;
        for(const [i,p] of ports.entries())port.options[i].textContent=p.link?
            p.name+(p.end==="in"?" 入口":" 出口")+" · "+p.label+"  [画布 · "+p.link.title+"]":describePort(p,ports,current);
        const info=$("#tree-preset-info");
        if(spec){
            const extra=spec.wave==="JCJ55"?"Morbiducci 入口 · ":
                spec.wave==="Willis33"?"按时间排序 · ":"";
            info.textContent="模块预设 · "+extra+presetLabel(spec)+" · 每周期 "+spec.period+
                " s。已连线端口由画布控制，当前条件见端口列表。"+
                (spec.file.includes("jcjST58")?"小血管树保留全时程，建议先算 1 周期。":"");
            info.title="EONCardio1D · input/"+spec.file;
        }
        $("#tree-summary").textContent=ports.length+" 个外端口 · "+loads.length+" 个负载 · "+
            loads.filter(p=>current.get(p.key).load.peer).length+" 个配对回流";
    }
    function show(){
        active=port.value;
        const link=ports.find(p=>p.key===active)?.link;
        if(link){showLink($,link);syncTime();return;}
        const w=displayWave(effective(ports.find(p=>p.key===active)));
        shown=w.unit;
        inputMode.value=Object.hasOwn(w,"constant")?"constant":"wave";single.value=w.constant??0;
        unit.value=w.unit;method.value=w.method;order.value=w.harmonics;data.value=w.text;repeat.checked=!!w.repeat;untouched=snapshot();switchInput();syncTime();
        renderOutlet($,ports.find(p=>p.key===active),ports,states,()=>{
            invalidate();describeBoundaries();show();
        },jump,error);
    }
    function refresh(next){
        remember();
        ports=terminalList(next,settings,catalog);
        for(const [key,link] of links){
            const p=ports.find(p=>p.key===(aliases.get(key)??key));
            if(!p)throw Error("已接主画布的端口 "+key+" 不可删除或改为内部节点，请先断开连线");
            p.link=link;
        }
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
        describeBoundaries();
    }
    refresh(node);
    const linked=ports.find(p=>p.link?.reason)??ports.find(p=>p.link);
    if(linked){
        port.value=linked.key;show();
        if(section==="model")requestAnimationFrame(()=>$("#load-controls").scrollIntoView({block:"center"}));
    }else if(cache?.focus&&states.has(cache.focus)){
        port.value=cache.focus;show();
        requestAnimationFrame(()=>$("#load-controls").scrollIntoView({block:"center"}));
    }
    waveLibrary($(".wave-library"),post,
        ()=>({active,wave:{unit:unit.value,method:method.value,harmonics:order.valueAsNumber,text:data.value}}),
        w=>{
            states.set(active,structuredClone(w));show();invalidate();
            port.selectedOptions[0].textContent=port.selectedOptions[0].textContent.replace(/\[.*\]$/,"["+unit.value+"]");
        });
    port.oninput=e=>e.stopPropagation();
    port.onchange=()=>{remember();show();};
    dlg.oninput=invalidate;
    unit.onchange=()=>{
        const p=ports.find(p=>p.key===active);
        if(units[shown][0]===units[unit.value][0]){
            try{changeWaveUnit(single,data,shown,unit.value);}
            catch(e){unit.value=shown;error(e);return;}
        }else{
            const base=units[unit.value][0]==="pressure"?p.baseline/units[unit.value][1]:0;
            single.value=base;
            data.value="time_s,value\n0,"+base+"\n"+duration.value+","+base;
            msg.textContent="已更换物理量，请重新设置边界值或载入对应波形。";
        }
        shown=unit.value;remember();switchInput();syncTime();
        port.selectedOptions[0].textContent=port.selectedOptions[0].textContent.replace(/\[.*\]$/,"["+unit.value+"]");
    };
    method.onchange=()=>{remember();hint();syncTime();};
    data.oninput=()=>{remember();syncTime();};
    $("#tree-csv").onchange=async e=>{
        const target=active;
        try{
            const text=await readFile(e.target);
            if(active!==target)throw Error("所选端口已改变，请重新导入");
            data.value=text;remember();syncTime();invalidate();
        }catch(err){error(err);}
    };
    $("#tree-refresh").onclick=()=>{try{refresh(draft());invalidate();msg.textContent="拓扑检查通过";}catch(e){error(e);}};
    $("#tree-reset").onclick=()=>{
        active=null;states=structuredClone(cache?.states??new Map());dt.value=cache?.maxDt??"";
        duration.value=cache?.duration??settings.duration_s;steps.value=cache?.steps??100;
        populate(initial);aliases.clear();diagram?.reset();setBlood(settings);
        rows[0].describe();invalidate();refresh(node);
    };
    function rememberDraft(){
        remember();
        return {states:structuredClone(states),maxDt:dt.value,duration:duration.value,steps:steps.value,layout:diagram?.save()};
    }
    let original,initialModel;
    function modelSnapshot(){
        return JSON.stringify([readNetwork(),[...controls.values()].map(e=>e.value)]);
    }
    function snapshotDraft(){
        return JSON.stringify(rememberDraft(),(k,v)=>v instanceof Map?[...v]:v);
    }
    function validateDraft(){
        const t=duration.valueAsNumber,s=steps.valueAsNumber;
        if(!(t>0&&t<=60&&Number.isInteger(s)&&s>0&&s<=10000))throw Error("请检查时长和总输出区间，再保留工况。");
        if(dt.validity.badInput||dt.value&&!(dt.valueAsNumber>0))throw Error("最大步长须为正数或留空");
        if(!$("#wave-controls").hidden&&inputMode.value==="constant"&&!Number.isFinite(single.valueAsNumber))
            throw Error("请填写有效的定值边界");
        for(const p of ports){
            const w=states.get(p.key);
            if(!Number.isInteger(w.harmonics)||w.harmonics<1||w.harmonics>32)
                throw Error(p.name+" 的谐波数须为 1 到 32 的整数");
        }
        if(ports.some(p=>states.get(p.key).load))boundaries(ports,states,()=>null);
    }
    $("#tree-commit").onclick=()=>{
        try{
            const next=draft();refresh(next);
            validateDraft();
            const trial=rememberDraft();
            const saved=apply(next,aliases,blood(),trial);
            if(saved)drafts.set(saved,trial);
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
            const p=ports.find(p=>p.key===active),w=convert(p,effective(p),duration.valueAsNumber,steps.valueAsNumber);
            openFigure({title:p.name+" · "+p.label,xlabel:"时间 (s)",ylabel:unit.value,
                series:[{name:p.name,p:w.samples.map(([t,v])=>[t,v/units[unit.value][1]])}]});
        }catch(e){error(e);}
    };
    function config(next,seconds=period().seconds){
        return {blood:{...blood(),sigma:.5},
            solver:{Period:seconds,Ccfl:settings.cfl,couplingConservativeJunctions:true},
            network:next.params.config.network};
    }
    function grid(t,s){
        if(!(typeof t==="number"&&t>0&&t<=60&&Number.isInteger(s)&&s>0&&s<=10000&&s*ports.length<=100000))
            throw Error("时长限 0–60 s，区间数 1–10000，最多 10 万个端口采样");
    }
    function boundaryList(t,s,source=states){
        for(const p of ports)if(p.link?.reason)throw Error(p.name+" · "+p.link.title+" · "+p.link.reason);
        return boundaries(ports,resolved(source),(p,w)=>convert(p,w,t,s));
    }
    function request(){
        if(!$("#wave-controls").hidden&&inputMode.value==="constant"&&!Number.isFinite(single.valueAsNumber))
            throw Error("请填写有效边界值");
        const next=draft();refresh(next);
        const t=duration.valueAsNumber,s=steps.valueAsNumber;
        grid(t,s);
        const body={config:config(next),duration:t,steps:s,waves:boundaryList(t,s)};
        if(!$("#load-step").hidden){
            if(dt.validity.badInput||dt.value&&!(dt.valueAsNumber>0))throw Error("最大步长须为正数或留空");
            if(dt.value)body.maxDt=dt.valueAsNumber;
        }
        checkedJSON(body);
        return body;
    }
    for(const mode of ["sensitivity","inverse"])$("#tree-"+mode).onclick=()=>{
        try{
            const read=()=>{
                if(!dlg.open||$("#tree-solve").disabled)throw Error("请先打开空闲的血管树编辑器");
                const body=request();
                if(body.steps<2)throw Error("参数研究至少需要两个输出区间");
                return body;
            };
            read();
            openTreeStudy(mode,node.id,post,read,(network,values,waves)=>{
                const now=request();
                for(const p of ports.filter(p=>p.link)){
                    const row=a=>a.find(w=>"n"+w.node===p.name);
                    if(JSON.stringify(row(waves)?.params)!==JSON.stringify(row(now.waves)?.params))
                        throw Error(p.name+" 由主画布控制，请在对应模块应用反演参数");
                }
                const next=structuredClone(node);next.params.config.network=network;
                const checked=rebuildTree(next,settings,catalog,!editable);
                if(diagram)diagram.update(checked.params.config.network);
                else{populate(checked.params.config.network);rows[0].describe();invalidate();refresh(checked);}
                setBlood(values);
                const local=structuredClone(states);
                restoreLoads(ports,local,waves);
                for(const p of ports)if(!p.link)states.set(p.key,local.get(p.key));show();describeBoundaries();
                msg.textContent="已写入反演结果，点击「应用到画布」保存。";
            });
        }catch(e){error(e);}
    };
    $("#tree-save").onclick=()=>{
        try{
            const body=request();
            const inputs=ports.map(p=>{
                const {load,...wave}=effective(p);
                return {key:p.key,...wave};
            });
            download(checkedJSON({...body,inputs,layout:diagram?.save()}),node.id+"-waves.json");
        }catch(e){error(e);}
    };
    $("#tree-load").onchange=async e=>{
        try{
            if(links.size)throw Error("请先断开画布连接，避免试算方案覆盖外部条件");
            const a=JSON.parse(await readFile(e.target)),next=draft();refresh(next);grid(a.duration,a.steps);
            if(!(Number.isFinite(a.config?.solver?.Period)&&a.config.solver.Period>0)||JSON.stringify(a.config)!==JSON.stringify(config(next,a.config.solver.Period))||a.waves.length!==ports.length)
                throw Error("方案与血管、连接或全局设置不一致");
            const loaded=new Map();
            for(const p of ports){
                const w=a.waves.find(x=>"n"+x.node===p.name);
                if(!w)throw Error("外端口不匹配");
                if(!Object.hasOwn(quantity,w.kind)){
                    const prior=a.inputs?.find(v=>v.key===p.key);
                    loaded.set(p.key,{unit:"Pa",method:"linear",text:"0,"+p.baseline+"\n"+a.duration+","+p.baseline,harmonics:1,auto:true});
                    if(prior&&Object.hasOwn(units,prior.unit)&&Object.hasOwn(methods,prior.method)&&typeof prior.text==="string")
                        loaded.set(p.key,{text:prior.text,method:prior.method,harmonics:prior.harmonics,unit:prior.unit,auto:prior.auto===true,repeat:prior.repeat===true});
                    continue;
                }
                const input=a.inputs?a.inputs.find(v=>v.key===p.key):{
                    unit:{pressure:"Pa",velocity:"m/s",flow:"m³/s"}[w.kind],method:"linear",
                    harmonics:1,text:w.samples.map(pair=>pair.join(",")).join("\n")};
                const test=convert(p,input,a.duration,a.steps);
                if(test.kind!==w.kind||!Number.isInteger(input.harmonics))throw Error("波形类型或谐波数不匹配");
                loaded.set(p.key,{text:input.text,unit:input.unit,method:input.method,harmonics:input.harmonics,repeat:input.repeat===true,...(Number.isFinite(input.constant)?{constant:input.constant}:{})});
            }
            restoreLoads(ports,loaded,a.waves);
            for(const row of boundaryList(a.duration,a.steps,loaded)){
                const original=a.waves.find(w=>w.node===row.node);
                if(row.kind!==original.kind||row.artery!==original.artery||row.vein!==original.vein)throw Error("端口配对不一致");
            }
            if(a.maxDt!==undefined&&!(Number.isFinite(a.maxDt)&&a.maxDt>0))throw Error("无效的时间步长");
            dt.value=a.maxDt??"";
            const selected=active;
            duration.value=a.duration;steps.value=a.steps;active=null;states=loaded;
            diagram?.load(a.layout);
            refresh(next);port.value=selected;show();invalidate();msg.textContent="已载入端口与负载方案";
        }catch(err){error(err);}
    };
    stop.onclick=()=>running?.abort();
    $("#tree-solve").onclick=async()=>{
        invalidate();
        const trace=beginRun("1D 波形",node.id);
        let controls=[];
        try{
            const body=request();
            controls=[...dlg.querySelectorAll("button,input,textarea,select")].filter(e=>e.id!=="tree-close"&&!e.disabled);
            controls.forEach(e=>e.disabled=true);msg.textContent="原生求解中…";
            const controller=running=new AbortController(),start=performance.now();
            stop.hidden=false;stop.disabled=false;
            const elapsed=()=>{progress.textContent="求解中 · "+Math.floor((performance.now()-start)/1000)+" s";};
            elapsed();
            const timer=setInterval(elapsed,500);
            let result;
            try{
                result=await post("/api/multiscale/tree-wave",body,controller.signal);
            }finally{
                clearInterval(timer);stop.hidden=true;running=null;progress.textContent="";
            }
            const {csv,summary}=result;
            if(!dlg.open||JSON.stringify(body)!==JSON.stringify(request())){
                trace.finish("草稿已变化或窗口已关闭",true);return;
            }
            if(summary?.intervals!==body.steps||summary.ports?.length!==ports.length)throw Error("端口统计不完整");
            const [header,...lines]=csv.trim().split(/\r?\n/),cols=header.split(","),values=lines.map(s=>s.split(",").map(Number));
            const stride=cols[5]?.endsWith("_m_s")?3:2;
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
                    b.textContent=b.textContent.replace(title,plotView({...spec,series:[]}).ylabel);
                    b.onclick=()=>openFigure(plotView(spec));out.append(b);
                }
            });
            waveResult.launch=()=>openTreeWaves(node.id,body,cols,values,ports,active);
            waveResult.hidden=false;
            const waves=document.createElement("button");waves.textContent="波分析 · 脉搏、分波、传播与反射";
            waves.className="research-save";waves.onclick=waveResult.launch;out.prepend(waves);
            quickPlot(out,...charts);
            showSummary(out,node.id,body,csv,summary);out.scrollIntoView({block:"nearest"});
        }catch(e){
            out.replaceChildren();
            if(e.name==="AbortError"){
                trace.finish("已停止 1D 求解",true);
                progress.textContent=msg.textContent="已停止求解";
            }else {trace.error(e);error(e);}
        }finally{controls.forEach(e=>e.disabled=false);}
    };
    // Close keeps an independent trial. Geometry is only committed by Apply.
    function closeDraft(){
        try{
            if(initialModel!==modelSnapshot()){
                if(confirm("血管、连线或血液参数尚未应用。放弃本次窗口中的全部修改并关闭？选择取消可返回编辑并点「应用到画布」。"))dlg.close();
                return;
            }
            if(original!==snapshotDraft()){
                validateDraft();
                drafts.set(draftKey,rememberDraft());
                checkpoint("修改 1D 边界与工况");
            }
            dlg.close();
        }catch(e){
            error(e);
            if(confirm(e.message+"\n放弃本次草稿并关闭？"))dlg.close();
        }
    }
    $("#tree-close").title="保留试算边界和工况。血管参数与连线需点「应用到画布」。";
    $("#tree-close").onclick=closeDraft;
    dlg.oncancel=e=>{e.preventDefault();closeDraft();};
    dlg.onclose=()=>{running?.abort();dlg.remove();};
    document.body.append(dlg);dlg.showModal();
    if(section==="simulation"&&!cache?.focus)requestAnimationFrame(()=>$("#tree-simulation").scrollIntoView({block:"start"}));
    if(editable)diagram=topology($(".topology"),catalog,{
        read:readNetwork,choose,error,
        boundary(label,end){
            refresh(draft());
            const key=label+(end==="sn"?".in":".out");
            if(!ports.some(p=>p.key===key))throw Error("内部连接点不能重复设置外部条件");
            jump(key);
        },
        snapshot(){remember();return structuredClone({aliases,states,active,values:blood()});},
        restore(meta){({aliases,states,active}=meta);setBlood(meta.values);showRestored();},
        edit(label,commit){
            const before=draft(),old=before.params.config.network;
            vesselDetails(before,settings,catalog,label,false,(next,focus)=>{
                const network=next.params.config.network;
                const added=network.length-old.length;
                const start=added?network.findIndex(v=>v.label===focus)-1:0;
                const alias=added?[old[start].label+".out",network[start+added].label+".out"]:null;
                commit(network,focus,alias);
            });
        },
        write(network,label,alias){
            remember();invalidate();
            if(alias){
                const [from,to]=alias;
                for(const [key,value] of aliases)if(value===from)aliases.set(key,to);
                aliases.set(from,to);
                if(states.has(from))states.set(to,structuredClone(states.get(from)));
                if(active===from)active=to;
            }
            populate(network);choose(label);
            try{refresh(draft());}catch(e){
                msg.textContent="拓扑草稿 · "+e.message+" 可继续连线修正。";
            }
        }
    },cache?.layout);
    original=snapshotDraft();initialModel=modelSnapshot();
    return {
        check(){
            try{
                const body=request();
                msg.textContent="拓扑与端口检查通过 · "+body.config.network.length+" 段血管 · "+body.waves.length+" 个边界条件。尚未运行求解。";
            }catch(e){error(e);}
        }
    };
    function showRestored(){
        if(states.has(active)){port.value=active;if(port.value)show();else active=null;}
    }
}
