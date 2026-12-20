import {mountResults,settingsFeedback} from "./workbench_feedback.js";
import {mountUnits} from "./unit_system.js";
import {extra,zeroDemo,solverNames,route,assertRoute,importZero} from "./unified_model.js";
import {setupZero} from "./unified_zero.js";
import {renderInspector} from "./inspector.js";
import {addModule} from "./project.js";
import {labels} from "./icons.js";
import {slotName,mechanical} from "./channels.js";
import {modules} from "./tree_model.js";
import {globalFields} from "./parameter_model.js";

const $=id=>document.getElementById(id);
const initial=()=>({solver:"auto",zero:{}});
export const workspace={options:initial(),running:null};
const format="eon-studio-workspace";
const choices={auto:"自动选择",...solverNames};
export function importDocument(doc){
    const options=initial();
    if(doc?.format===format){
        if(doc.version!==1||!Object.hasOwn(choices,doc.solver)||!doc.zero||Array.isArray(doc.zero)||
            typeof doc.zero!=="object"||Object.entries(doc.zero).some(([k,v])=>!Object.hasOwn(globalFields,k)&&
            !["title","steps_per_cycle","min_cycles","max_cycles","tol","cycle_norm","stable_cycles","leaflet_contact"].includes(k)||
            !Number.isFinite(v)&&typeof v!=="string"))throw Error("工作台版本、求解器或工况无效");
        return {canvas:doc.canvas,options:{solver:doc.solver,zero:doc.zero}};
    }
    if(doc?.version===1&&doc.graph||Array.isArray(doc?.modules)){
        const {graph,zero}=importZero(doc);
        return {canvas:graph,options:{...options,zero}};
    }
    return {canvas:doc,options};
}
export function studioFile(json){
    const raw=JSON.stringify({format,version:1,...workspace.options,canvas:JSON.parse(json)});
    if(new Blob([raw]).size>1048576)throw Error("工程超过 1 MiB，请减少波形采样点");
    return raw;
}

export function insertHeart(g,x,y){
    const z={nodes:[],edges:[],settings:{hr:g.settings.hr}};
    addModule(z,"Heart",{x:x+327,y:y+74});
    const used=new Set(g.nodes.map(n=>n.id));
    for(const n of z.nodes){
        const label=n.data.name;
        let i=1;
        while(used.has(n.data.name))n.data.name=label+(++i);
    }
    const heart=importZero({version:1,graph:z}).graph;
    return {...g,nodes:[...g.nodes,...heart.nodes],edges:[...g.edges,...heart.edges]};
}
export function portStyle(n,p,i,button,el,catalog){
    if(n.type==="C"){
        const ref=p==="ref";
        button.classList.add(ref?"out":"in");
        button.title=ref?"参考压力 · 接地或压力边界，留空时为 0 mmHg":"储血端 · 接支路或流量注入";
        el.querySelector("small").textContent="血流  C  参考压";
        el.classList.add("compliance-node");
    }
    if(n.type==="Ground"){
        el.querySelector("small").textContent="接地 · 0 mmHg";
        button.title="零表压参考，可连接多个端口";
        el.classList.add("ground-node");
    }
    if(!extra(n.type))return;
    el.querySelector("small").textContent=labels[n.type]??n.type;
    if(!mechanical(n.type)){
        if(p==="p")button.classList.add("in");
        return;
    }
    el.style.minHeight=(54+25*catalog[n.type].ports.length)+"px";
    const tag=document.createElement("span");
    tag.className="studio-slot";
    tag.textContent=slotName(i+1,n.type);tag.style.top=button.style.top=(48+i*25)+"px";
    button.classList.add("in");button.title=n.id+" · "+tag.textContent;el.append(tag);
}
function dataOf(n){return {name:n.id,type:n.type,...n.params,...(["RC","RCL","RLC"].includes(n.type)?{from:n.id}:{})};}
function editPanel(box,g,node,commit,locked){
    const nodes=g.nodes.map((n,i)=>({id:i+1,data:dataOf(n)}));
    const settings={...workspace.options.zero,hr:g.settings.hr,integrator:g.settings.integrator};
    for(const key of Object.keys(globalFields))if(Object.hasOwn(g.settings,key))settings[key]=g.settings[key];
    const z={nodes,settings,edges:[]};
    const id=node?g.nodes.indexOf(node)+1:null;
    box.classList.add("unified-fields");
    renderInspector(box,z,id,(next,redraw)=>{
        if(locked())return;
        if(node){
            const {type,name,from,...params}=next;
            node.params=params;
        }else{
            const rest={...next};
            for(const key of Object.keys(next))if(Object.hasOwn(g.settings,key)){
                g.settings[key]=rest[key];delete rest[key];
            }
            workspace.options.zero=rest;
        }
        commit();
    });
    for(const e of box.querySelectorAll("input,select")){
        if(e.name)e.dataset.setting=e.name;
        if(["name","from"].includes(e.name))e.readOnly=true;
        e.disabled=locked();
    }
}
export function zeroPanel(n,box,g,locked,commit){
    box.classList.remove("unified-fields");
    if(n?.type==="Ground"){
        box.textContent="接地固定为 0 mmHg 表压。可接支路端口、连接节点或顺应性 C 的参考端。";
        return true;
    }
    if(!n||!extra(n.type)&&!(n.type==="Chamber"&&route(g,workspace.options.solver).selected==="zero"))return false;
    editPanel(box,g,n,commit,locked);return true;
}

function library(){
    const palette=$("palette"),items=[...palette.querySelectorAll(".palette-item")];
    const bar=document.createElement("div");
    bar.className="palette-search";
    bar.innerHTML='<input id="module-search" type="search" placeholder="搜索模块或名称" aria-label="搜索模块"><select id="module-filter" aria-label="模块分类"><option value="all">全部模块</option><option value="zero">0D 集总元件</option><option value="tree">1D 血管与节点</option><option value="conditions">边界与末端</option></select>';
    palette.before(bar);
    const note=bar.previousElementSibling;
    if(note?.tagName==="P")note.textContent="拖入或点击添加，依次点击两个端口连线。";
    const groups=[
        ["conditions","边界条件",["BC_pressure","BC_flow","BC_velocity"]],
        ["zero","0D · 集总元件",["R","C","Ground","RL","RC","RCL","RLC","RCR","Junction","Pressure"]],
        ["zero","0D · 心脏与瓣膜",["Heart","Chamber","Valve","Orifice","Leaflet","MynardValve","MynardHeart","Diaphragm"]],
        ["zero","0D · 微循环",["Bed","CoronaryLayer"]],
        ["tree","1D · 血管与节点",["Vessel1D","TaperedVessel1D","Vein1D","Branch","Merge","CustomNM"]],
        ["tree","1D · 血管树",Object.keys(modules)],
        ["conditions","1D · 末端负载",items.filter(b=>b.dataset.type.startsWith("BC_")).map(b=>b.dataset.type)]
    ];
    palette.replaceChildren();
    const remaining=new Map(items.map(b=>[b.dataset.type,b]));
    const sections=[];
    for(const [kind,title,keys] of [...groups,["zero","其他元件",remaining.keys()]]){
        const section=document.createElement("section"),head=document.createElement("h3");
        head.textContent=title;section.dataset.kind=kind;section.append(head);
        for(const k of keys){
            const b=remaining.get(k);if(!b)continue;
            remaining.delete(k);
            if(["RC","RCL","RLC"].includes(k))b.append(" "+k);
            if(k==="C")b.title="顺应性 C · 左端接血流，右端接地或压力边界";
            if(k==="Ground"){
                b.classList.add("ground-node");b.title="Ground · 接地 · 0 mmHg 表压";
            }
            if(k==="BC_velocity")b.append(" · 仅 1D");
            if(k==="BC_pressure"||k==="BC_flow"){
                b.title="0D / 1D · 定值或时变波形";
                b.append(" · 0D / 1D");
            }
            if(k==="Pressure")b.title="耦合回路的固定参考压力，时变输入请用压力边界";
            section.append(b);
        }
        if(section.children.length>1){palette.append(section);sections.push(section);}
    }
    const search=$("module-search"),filter=$("module-filter");
    const empty=document.createElement("div");
    empty.id="palette-empty";empty.hidden=true;
    empty.innerHTML='<span role="status">没有匹配的模块</span><button type="button">清除搜索和筛选</button>';
    palette.append(empty);
    empty.querySelector("button").onclick=()=>{search.value="";filter.value="all";update();search.focus();};
    const update=()=>{
        bar.parentElement.scrollTop=0;
        for(const section of sections){
            let count=0;
            for(const b of section.querySelectorAll("button")){
                const shared=["BC_pressure","BC_flow"].includes(b.dataset.type);
                const allowed=filter.value==="all"||section.dataset.kind===filter.value||
                    shared&&["zero","tree"].includes(filter.value)||
                    filter.value==="tree"&&b.dataset.type==="BC_velocity";
                b.hidden=!allowed||!(b.textContent+" "+b.dataset.type+" "+b.title).toLowerCase().includes(search.value.toLowerCase().trim());
                if(!b.hidden)count++;
            }
            section.hidden=!count;
        }
        empty.hidden=sections.some(s=>!s.hidden);
    };
    search.oninput=filter.onchange=update;
}
export function mountWorkbench(ctx,trial){
    const {getGraph,restore,inspect,status,update,locked,canRun=()=>true,canCheck=()=>true}=ctx;
    document.title="统一建模工作台";
    document.querySelector(".workbench-brand").textContent="统一建模工作台";
    document.querySelector('header a[href="/"]')?.remove();
    document.body.classList.add("studio-unified");
    const bar=document.createElement("div");
    bar.id="solver-bar";
    bar.innerHTML='<label>求解器 <select id="solver-mode" aria-label="求解器选择"></select></label>'+
        '<span id="solver-route" role="status" aria-live="polite"></span><button id="solve-tree">边界条件与求解工况</button>'+
        '<button id="zero-plots" hidden>0D 结果</button>';
    document.querySelector("header").after(bar);
    const marker=$("mixed-group").previousElementSibling.previousElementSibling;
    for(let el=marker;el&&el!==$("flow-overlay");el=el.nextElementSibling)el.classList.add("interface-field");
    $("settings").previousElementSibling.textContent="求解设置";
    const mode=$("solver-mode"),info=$("solver-route"),run=$("run"),check=$("check"),cancel=$("cancel");
    const nativeRun=run.onclick,nativeCheck=check.onclick,nativeCancel=cancel.onclick;
    const warning=document.createElement("button");warning.id="output-warning";
    warning.hidden=true;warning.textContent="检查输出量";warning.title="定位到右侧工况和预估输出量";
    bar.append(warning);
    mountUnits(bar,inspect);
    bar.append(check,run,cancel,$("model-tools"));
    const extras=document.createElement("details");extras.id="project-tools";
    extras.innerHTML="<summary>更多工具</summary><div></div>";
    document.querySelector("header").append(extras);
    for(const id of ["version-open","batch-open","plan-open","campaign-open","run-archive-open","offline-evidence-open","save"]){
        extras.lastElementChild.append($(id));
    }
    extras.addEventListener("click",e=>{if(e.target.closest("button"))extras.open=false;});
    document.addEventListener("pointerdown",e=>{if(!extras.contains(e.target))extras.open=false;});
    for(const [k,v] of Object.entries(choices))mode.add(new Option(v,k));
    $("save-workspace").textContent="保存工程";$("save-workspace").title="保存当前画布、端口草稿、求解器选择及设置";
    $("save").textContent="导出拓扑";$("save").title="仅导出 v2 拓扑，未含独立端口草稿与求解器偏好";
    const row=document.createElement("div");
    row.id="studio-examples";
    row.innerHTML='<button id="zero-example">载入 0D 算例</button>';
    $("preset").before(row);row.append($("preset"),$("example"));
    $("example").textContent="载入耦合算例";
    $("zero-example").onclick=()=>{if(!locked())restore(zeroDemo(),"0D 阻力算例");};
    library();
    const zero=setupZero(ctx,workspace);
    mountResults(ctx.stopPlayback);
    document.addEventListener("keydown",e=>{
        if(e.defaultPrevented||e.altKey||!(e.ctrlKey||e.metaKey)||e.shiftKey||
            document.querySelector("dialog[open]")||e.isComposing)return;
        if(e.key.toLowerCase()==="s"){
            e.preventDefault();
            if(e.repeat||$("save-workspace").disabled)return;
            if(e.target.matches("input,textarea,select"))e.target.blur();
            $("save-workspace").click();
        }
    });
    $("save-workspace").title+=" · Ctrl+S";
    const current=()=>route(getGraph(),workspace.options.solver);
    const safe=fn=>async()=>{
        try{
            if(locked())return;
            await fn(assertRoute(getGraph(),workspace.options.solver));
        }catch(e){status(e.message);}
    };
    workspace.changed=()=>{zero.clear();workspace.sync();};
    workspace.sync=()=>{
        const {detected,selected,issue,reason}=current();
        mode.value=workspace.options.solver;
        mode.disabled=locked();
        const name=solverNames[selected];
        info.textContent=(mode.value==="auto"?"自动":"手动")+" · "+(name||"未选择")+"　"+(issue||reason);
        info.classList.toggle("warning",!!issue&&!!detected);
        $("cancel").hidden=!locked();
        info.title=issue||reason;
        run.textContent=selected?"运行 "+(selected==="mixed"?"耦合":selected==="zero"?"0D":"1D"):"运行求解";
        run.disabled=locked()||!!issue||selected==="mixed"&&!canRun();
        run.title=issue||"按当前求解器运行";
        check.disabled=locked()||!!issue||selected==="mixed"&&!canCheck();
        $("solve-tree").hidden=selected!=="tree";$("solve-tree").disabled=locked()||!!issue;
        $("zero-plots").hidden=!zero.result.childElementCount;
        $("zero-example").disabled=locked();
        if($("outlet-example"))$("outlet-example").disabled=locked();
        document.body.dataset.solver=selected||"empty";
    };
    workspace.settings=()=>{
        const {selected}=current(),box=$("settings");
        warning.hidden=true;warning.onclick=null;box.onchange=null;
        box.classList.remove("unified-fields");
        if(selected==="mixed")settingsFeedback(box,getGraph,locked);
        if(!selected){
            const note=document.createElement("p");
            note.textContent="添加元件后，这里会显示相应的求解设置。";
            box.replaceChildren(note);
        }
        if(selected==="zero")editPanel(box,getGraph(),null,()=>update("修改 0D 工况"),locked);
        if(selected==="tree"){
            for(const row of [...box.children]){
                const key=row.querySelector("input")?.dataset.setting;
                if(!["hr","rho","mu","cfl"].includes(key))row.remove();
            }
            settingsFeedback(box,getGraph,locked);
            const b=document.createElement("button");b.textContent="设置周期、步长与边界";
            b.disabled=locked();b.onclick=()=>$("solve-tree").click();box.prepend(b);
        }
    };
    mode.onchange=()=>{
        if(locked())return;
        workspace.options.solver=mode.value;
        ctx.checkpoint("切换求解器");
        inspect();workspace.sync();
        status(current().issue||"求解器已切换，模型和端口设置已保留。");
    };
    $("zero-plots").onclick=()=>{zero.result.hidden=false;zero.result.scrollIntoView({block:"nearest"});};
    $("solve-tree").onclick=safe(()=>trial());
    run.onclick=safe(kind=>kind==="zero"?zero.solve():kind==="tree"?trial("run"):nativeRun());
    check.onclick=safe(kind=>{
        if(kind==="mixed")return nativeCheck();
        if(kind==="tree")return trial("check");
        const cfg=zero.read();
        status("0D 拓扑通过 · "+cfg.modules.length+" 个集总元件与边界");
    });
    cancel.onclick=()=>workspace.running?workspace.running.abort():nativeCancel();
    window.studioAnalysis=(key,mixed)=>safe(kind=>{
        if(kind==="zero")return window.studioZeroStudy(key);
        if(kind==="tree")return trial(key);
        return mixed(key);
    })();
    inspect();workspace.sync();
}
