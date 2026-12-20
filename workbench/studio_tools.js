import {mountResearch} from "./research.js";
import {popout} from "./popout.js";

const $=id=>document.getElementById(id);
const mode=location.pathname.endsWith("multiscale.html")?"mixed":"zero";
const examples={
    zero:[["zero","袖带加压"],["fit","RC 联合反演"]],
    tree:[["one","袖带加压"],["branch","下游分叉响应"],["micro","配对微循环"],["wave","三点波形 CSV"]],
    mixed:[["one","1D 袖带 · 血管本构"],["heart-loss","心脏与狭窄闭环"],["periodic","病变与直管对照 · RCR"],["wave","三点波形 CSV"]]
};
const menu=document.createElement("dialog");
menu.id="studio-tools";
menu.innerHTML=`<div class="tool-head"><strong></strong><button type="button">关闭</button></div>
    <section><h3>当前工程</h3><div class="tool-actions"></div><p role="status"></p></section>
    <section><h3>独立算例</h3><p>使用内置网络或导入的数据，保留当前画布和计算结果。</p>
    <div class="tool-actions"></div></section>`;
menu.querySelector("strong").textContent={zero:"0D 集总模型",tree:"1D 血管网络",mixed:"建模工作台"}[mode]+" · 模型工具";
menu.querySelector("button").onclick=()=>menu.close();
document.body.append(menu);
const [actions,other]=menu.querySelectorAll(".tool-actions"),message=menu.querySelector("p");
function button(parent,label,action){
    const b=document.createElement("button");b.type="button";b.textContent=label;b.onclick=action;parent.append(b);
}
function mixedStudy(){
    const panel=$("study-workbench"),dock=$("study-dock"),choice=$("study-mode");
    const waves=$("wave-panels"),waveDock=$("wave-dock"),wave=$("wave-workbench");
    let active;
    const nodes=new Map([panel,...panel.querySelectorAll("[id]")].map(e=>[e.id,e]));
    window.studioStudyElement=id=>nodes.get(id)??waves.querySelector("#"+CSS.escape(id));
    let waveWindow;
    function openWaves(three){
        const select=()=>{
            const lesion=waves.querySelector("#lesion-workbench");
            if(lesion)lesion.open=three;
            waveWindow.document.getElementById("note").textContent=wave.hidden?"请在原画布完成原生求解并输出血管探针。":
                three&&!lesion?"三点分析需要至少三个带压力和流量的 1D 测点。":"双击预览曲线打开后处理绘图。";
        };
        if(waveWindow&&!waveWindow.closed){waveWindow.three=three;select();waveWindow.focus();return;}
        popout("mixed",child=>()=>{
            waveWindow=child;child.three=three;
            const doc=child.document;
            doc.title="波分析 · 1D 原生探针";
            doc.body.innerHTML='<div class="study-title"><h1>波分析</h1><p id="note"></p><button>关闭</button></div>';
            doc.querySelector("button").onclick=()=>child.close();
            doc.body.append(waves);
            const observer=new MutationObserver(()=>{three=child.three;select();});
            observer.observe(wave,{attributes:true,attributeFilter:["hidden"]});
            observer.observe(waves,{childList:true});
            child.addEventListener("pagehide",()=>{observer.disconnect();waveDock.append(waves);waveWindow=null;},{once:true});
            select();
        });
    }
    window.studioOpenWaveAnalysis=()=>openWaves(false);
    for(const [label,three] of [["前后向波与波强",false],["三点波分析",true]])
        button(actions,label,()=>{menu.close();openWaves(three);});
    function show(child,mode){
        const doc=child.document,note=doc.getElementById("note");
        const available=!choice.querySelector('[value="'+mode+'"]').disabled;
        doc.title=(mode==="inverse"?"参数反演":"参数敏感性")+" · 0D–1D";
        doc.querySelector("h1").textContent=doc.title;
        note.textContent=panel.hidden?"请在原画布运行基线。求解完成后将自动载入参数与观测通道。":
            !available?"当前求解器缺少 EONOpt，无法运行所选分析。":"结果可与原画布联动。编辑模型后需重算基线。";
        if(available&&choice.value!==mode){
            choice.value=mode;choice.dispatchEvent(new Event("change"));
        }
    }
    return mode=>{
        if(active&&!active.closed){active.requested=mode;show(active,mode);active.focus();return;}
        popout("mixed",child=>()=>{
            active=child;child.requested=mode;
            const doc=child.document;
            doc.body.innerHTML='<div class="study-title"><h1></h1><p id="note"></p><button>关闭</button></div><div id="guide" hidden></div>';
            doc.querySelector("button").onclick=()=>child.close();
            doc.body.append(panel);
            const guide=doc.getElementById("guide");
            for(const step of window.studioStudyGuide.steps){
                const p=doc.createElement("p");p.textContent=step.title+" · "+step.description;guide.append(p);
            }
            nodes.get("study-guide").onclick=()=>{guide.hidden=!guide.hidden;};
            const sync=()=>show(child,child.requested);
            const selected=()=>{
                child.requested=choice.value;
                doc.querySelector("h1").textContent=doc.title=(choice.value==="inverse"?"参数反演":"参数敏感性")+" · 0D–1D";
            };
            choice.addEventListener("change",selected);
            const observer=new MutationObserver(sync);
            observer.observe(panel,{attributes:true,attributeFilter:["hidden"]});
            child.addEventListener("pagehide",()=>{
                observer.disconnect();choice.removeEventListener("change",selected);
                dock.append(panel);active=null;
            },{once:true});
            sync();
        });
    };
}
if(mode!=="tree"){
    const open=mode==="zero"?kind=>window.studioZeroStudy(kind):mixedStudy();
    for(const [key,label] of [["sensitivity","参数敏感性"],["inverse","参数反演"]]){
        button(actions,label,()=>{menu.close();if(window.studioAnalysis)window.studioAnalysis(key,open);else open(key);});
    }
}
if(mode==="zero"){
    message.textContent="在画布连接心腔、瓣膜和外周负载，运行后可查看波形和压力–容积环。";
    button(actions,"查看选中组件",()=>{menu.close();$("fields").scrollIntoView({block:"nearest"});});
}else if(mode==="tree"){
    message.textContent="在试算窗口选择周期数并运行，然后点「波分析」处理当前端口结果。";
    button(actions,"边界条件与求解工况",()=>{menu.close();$("solve-tree")?.click();});
}
if(mode!=="zero"){
    const a=document.createElement("a");a.href="surface.html";a.target="_blank";
    a.textContent="3D 几何与 STL · 导入工程 ↗";other.append(a);
}
const available=mode==="mixed"?[...new Map([...examples.zero,...examples.tree,...examples.mixed])]:examples[mode];
for(const [key,label] of available){
    let dialog;
    button(other,label,()=>{
        if(!dialog){
            dialog=document.createElement("dialog");
            dialog.className="studio-example";
            const root=dialog.appendChild(document.createElement("div")).attachShadow({mode:"open"});
            root.innerHTML=`<link rel="stylesheet" href="studio.css"><link rel="stylesheet" href="research.css">
                <div class="row"><h1 id="title"></h1><button type="button">返回模型工具</button></div>
                <p>独立算例 · 不读取或修改当前画布。关闭后可在本工作页再次打开。</p>
                <div class="desk"><form id="study"><fieldset id="inputs"></fieldset><button id="submit">运行分析</button></form>
                <div id="output"><p role="status" id="status">核对输入后运行。</p><div id="results"></div></div></div>`;
            root.querySelector("button").onclick=()=>dialog.close();
            document.body.append(dialog);mountResearch(root,key);
        }
        dialog.showModal();
    });
}
$("model-tools").onclick=()=>{
    if(mode==="mixed")message.textContent=$("solver-route")?.textContent??"根据拓扑选择参数分析方法";
    for(const b of actions.querySelectorAll("button")){
        if(b.textContent.includes("波分析")||b.textContent.includes("波强"))b.hidden=mode==="mixed"&&document.body.dataset.solver!=="mixed";
    }
    menu.showModal();
};

// WebView2 supplies its own native menu. In a standalone local browser the
// same target-bound action must run before Drawflow handles the event.
if(!window.studioSelected){
    const popup=document.createElement("div");
    popup.id="module-menu";popup.popover="auto";popup.setAttribute("role","menu");
    document.body.append(popup);
    window.addEventListener("contextmenu",event=>{
        popup.hidePopover();
        const el=event.target.closest?.(".drawflow-node,.node[data-node-id],.topo-stage [data-vessel]");
        const group=window.studioBatchFor?.(event.target,event.clientX,event.clientY);
        if(!el&&!group)return;
        const remove=group?.remove??el?.studioRemove??(el&&!el.dataset.vessel?window.studioDeleteFor?.(el):null);
        if(!group&&!remove&&!el?.studioEdit)return;
        event.preventDefault();event.stopImmediatePropagation();popup.replaceChildren();
        function item(title,fn){
            button(popup,title,()=>{popup.hidePopover();fn();});
            popup.lastElementChild.setAttribute("role","menuitem");
        }
        const suffix=group?.count>1?" "+group.count+" 个模块":"模块";
        if(el?.studioEdit&&!(group?.count>1))item("编辑血管几何",el.studioEdit);
        if(group?.copy)item("复制"+suffix,group.copy);
        if(group?.cut)item("剪切"+suffix,group.cut);
        if(group?.paste)item("粘贴模块",group.paste);
        if(remove)item("删除"+suffix,remove);
        (el?.closest("dialog")??document.body).append(popup);
        popup.showPopover();
        popup.style.left=Math.max(0,Math.min(event.clientX,innerWidth-popup.offsetWidth))+"px";
        popup.style.top=Math.max(0,Math.min(event.clientY,innerHeight-popup.offsetHeight))+"px";
        popup.firstElementChild.focus();
    },true);
}
