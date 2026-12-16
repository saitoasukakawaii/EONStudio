import {profile,splitArtery} from "./geometry.js";
import {inspectNetwork,expandNetwork} from "./network_editor.js";
import {treeLab} from "./tree_editor.js";
import {arterialTree,replaceTree} from "./tree_model.js";
import {vesselHelp} from "./model_reference.js";
const $=id=>document.getElementById(id);
const descriptions={
    P:"给定边界压力 (mmHg)",P_pa:"节点初压 (Pa)",C:"顺应性 (mL/mmHg)",Vinit:"初始容积 (mL)",
    V0:"零跨壁压容积 (mL)",Ep:"被动弹性 (mmHg/mL)",Ea:"主动弹性增量 (mmHg/mL)",
    activation:"心房或心室激活函数",R:"流动阻力 (mmHg·s/mL)",L:"惯性 (mmHg·s²/mL)",
    Rp:"近端阻力 (mmHg·s/mL)",Rd:"远端阻力 (mmHg·s/mL)"
};
export function annotateFields(box,n){
    for(const input of box.querySelectorAll(":scope > label > [data-setting]")){
        const k=input.dataset.setting,help=(n.type.endsWith("1D")?vesselHelp:descriptions)[k];
        if(!help)continue;
        input.title=help;
        const note=document.createElement("small");note.style.cssText="display:block;color:#52718a;margin:0 0 6px";
        note.textContent=help;input.parentElement.after(note);
    }
}
export function attachGeometry(form,node,settings,catalog,current,validate,commit,dialog){
    const box=document.createElement("fieldset");
    box.style.cssText="border:1px solid #cbdae5;border-radius:8px;margin:12px 0;padding:12px";
    box.innerHTML='<legend>局部几何 · 参考直径</legend><div class="research-row"><select aria-label="病变类型" id="shape"><option value="normal">原始血管</option><option value="stenosis">狭窄</option><option value="aneurysm">动脉瘤</option></select>'+
        '<label>中心位置 (%) <input type="number" value="50" step="any"></label><label>长度占比 (%) <input type="number" value="40" step="any"></label>'+
        '<label>直径变化幅度 (%) <input type="number" value="40" step="any"></label></div>'+
        '<svg viewBox="0 0 660 94" style="display:block;width:100%;height:100px" aria-label="分段管径预览"><polygon fill="#caece8" stroke="#097d77" stroke-width="2"/><path stroke="#658699" fill="none" stroke-dasharray="5 4"/></svg>'+
        '<div role="status"></div><small>位置从入口起算。中心直径 D = D₀(1 ± 幅度)，面积 A = πD²/4。应用后生成四段线性半径血管，保持总长度、总网格数和端口连接。仅改变参考几何，不含额外压损或壁损伤模型。可撤销。</small>';
    const summary=form.querySelector("p"),apply=form.querySelector('[type="submit"]'),shape=box.querySelector("select");
    summary.before(box);
    const inputs=[...box.querySelectorAll("input")],out=box.querySelector('[role="status"]');
    function preview(){
        const v=current();box.hidden=v.kind==="Vein1D";
        if(box.hidden)return;
        for(const e of inputs)e.disabled=shape.value==="normal";
        const p=validate();
        box.querySelector("polygon").removeAttribute("points");box.querySelector("path").removeAttribute("d");
        out.textContent="";
        if(!p)return;
        try{
            const pts=profile(p,shape.value,...inputs.map(e=>e.valueAsNumber));
            const scale=40/Math.max(...pts.map(q=>q[1]));
            const line=sign=>pts.map(([x,r])=>[12+636*x,47+sign*r*scale].join(","));
            const upper=line(-1),lower=line(1);
            box.querySelector("polygon").setAttribute("points",[...upper,...lower.reverse()].join(" "));
            box.querySelector("path").setAttribute("d","M"+upper[0]+" L"+upper.at(-1)+" M"+lower[0]+" L"+lower.at(-1));
            if(shape.value==="normal")return;
            const result=splitArtery(node,v.label,p,pts);
            inspectNetwork(result.next,settings,catalog);
            out.textContent="中心直径 "+(2000*pts[2][1]).toFixed(3)+" mm　·　截面积 "+(Math.PI*(1000*pts[2][1])**2).toFixed(2)+" mm²　·　各段单元数 "+result.parts.map(s=>s.M).join(" / ");
            apply.disabled=false;
            return result;
        }catch(e){out.textContent=e.message;apply.disabled=true;}
    }
    const selector=form.querySelector("select");
    form.addEventListener("input",preview);
    form.addEventListener("change",e=>{if(e.target===selector)shape.value="normal";preview();});
    form.addEventListener("submit",e=>{
        if(box.hidden||shape.value==="normal")return;
        e.preventDefault();e.stopImmediatePropagation();
        try{const r=preview();if(r){commit(r.next,r.focus);dialog.close();}}
        catch(error){out.textContent=error.message;}
    },true);
    preview();
}

// Convert a connected, pure vessel canvas to the upstream native tree-wave format.
// Keep a reverse mapping so parameter edits go back to the original components.
export function asTree(graph,catalog){
    let flat=structuredClone(graph);
    for(const n of graph.nodes)if(n.type==="Network1D")flat=expandNetwork(flat,n.id,catalog);
    if(!flat.nodes.length||flat.nodes.some(n=>!["Vessel1D","TaperedVessel1D","Vein1D"].includes(n.type)))
        throw Error("独立试算仅接受血管。含 0D 元件时请使用多尺度耦合。");
    const parent=new Map();
    function find(k){if(!parent.has(k))parent.set(k,k);while(parent.get(k)!==k)k=parent.get(k);return k;}
    const port=e=>e.node+"."+e.port;
    for(const {a,b} of flat.edges)parent.set(find(port(a)),find(port(b)));
    const ids=new Map(),degree=new Map();
    function index(k){
        const root=find(k);
        if(!ids.has(root))ids.set(root,ids.size+1);
        const j=ids.get(root);degree.set(j,(degree.get(j)||0)+1);return j;
    }
    const network=flat.nodes.map(n=>({label:n.id,sn:index(n.id+".in"),tn:index(n.id+".out"),...n.params,
        ...(n.type==="Vein1D"?{vesselType:"vein"}:n.type==="TaperedVessel1D"?{wellBalancedArtery:true}:{})}));
    const reached=new Set([network[0].sn]);
    for(const v of network){
        if(degree.get(v.sn)===1)v.inlet="external";
        if(degree.get(v.tn)===1)v.outletType="external";
    }
    for(let k=0;k<network.length;k++)for(const v of network)
        if(reached.has(v.sn)||reached.has(v.tn)){reached.add(v.sn);reached.add(v.tn);}
    if(reached.size!==ids.size)throw Error("请先将血管连接为一个网络。");
    const node={id:"T",type:"Network1D",params:{config:{network,solver:{couplingConservativeJunctions:true}}}};
    inspectNetwork(node,graph.settings,catalog);
    return node;
}
export function updateTree(graph,tree,catalog){
    const values=new Map(inspectNetwork(tree,graph.settings,catalog).vessels.map(v=>[v.label,v.params]));
    const next=structuredClone(graph);
    for(const n of next.nodes){
        if(n.type==="Network1D"){
            for(const v of n.params.config.network)Object.assign(v,values.get(n.id+"__"+v.label));
            inspectNetwork(n,next.settings,catalog);
        }else n.params=values.get(n.id);
    }
    return next;
}
export async function initStudy({loadCase,caseById,restore,fetchJson,status,select,getGraph,catalog,post,locked,apply}){
    const q=new URLSearchParams(location.search),mode=q.get("study");
    const title={tree:"1D 血管网络",inverse:"参数反演",sensitivity:"参数敏感性",mixed:"多尺度耦合"}[mode]||"多尺度耦合";
    document.title=title;
    document.querySelector(".workbench-brand").textContent=title;
    if(q.has("case")){const entry=caseById(q.get("case"));if(entry?.file)await loadCase(entry);return;}
    if(mode==="tree"){
        document.body.classList.add("studio-pure-tree");
        const tree=arterialTree("Tree55_1",160,32,getGraph().settings,catalog);
        restore({version:2,nodes:[tree],edges:[]},"1D 血管树");
        select(tree.id);
        const run=document.createElement("button");
        run.textContent="边界波形与 1D 试算";run.id="solve-tree";run.className="primary";
        $("run").before(run);
        for(const id of ["run","check","manifest","preset","example","case-library-open"])$(id).style.display="none";
        for(const b of $("palette").querySelectorAll(".palette-item:not(.one)"))b.style.display="none";
        run.onclick=()=>{
            if(locked())return;
            try{
                const source=getGraph();
                const packed=source.nodes.length===1&&source.nodes[0].type==="Network1D"?source.nodes[0]:null;
                treeLab(packed||asTree(source,catalog),source.settings,catalog,post,t=>{
                    if(locked()||getGraph()!==source)throw Error("工程已变化，请重新打开");
                    apply(packed?replaceTree(source,packed,t,catalog):updateTree(source,t,catalog));
                    if(packed)return getGraph().nodes[0];
                },!!packed);
            }catch(e){status(e.message);}
        };
        status("双击 55 段动脉树编辑连接和参数。各外端口可给定压力、流量或速度。新建后可拖入其他模块。");
    }else if(["inverse","sensitivity"].includes(mode)){
        const panel=$("study-workbench"),choice=$("study-mode");
        status(title+" · 先编辑或导入模型，运行原生求解获得基线，再选择参数与观测。");
        new MutationObserver(()=>{
            if(panel.hidden)return;
            panel.open=true;
            if(choice.querySelector('[value="'+mode+'"]').disabled){status("研究工具不可用，请检查随包 EONOpt。");return;}
            choice.value=mode;choice.dispatchEvent(new Event("change"));
            panel.scrollIntoView({block:"start"});
        }).observe(panel,{attributes:true,attributeFilter:["hidden"]});
    }
}
