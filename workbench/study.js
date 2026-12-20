import {mixedFields,vesselKind} from "./parameter_model.js";
import {profile,splitArtery} from "./geometry.js";
import {inspectNetwork,expandNetwork} from "./network_editor.js";
import {mountWorkbench} from "./unified.js";
import {canvasLinks,vesselGraph,isVesselStudy,requireComplete} from "./canvas_boundary.js";
import {outlets} from "./outlets.js";
import {treeDefaults} from "./tree_data.js";
import {outletExample,treeExample,presetLabel} from "./tree_project.js";
import {treeLab} from "./tree_editor.js";
import {arterialTree,replaceTree,withBlood,modules} from "./tree_model.js";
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
        if(!help||input.dataset.converted)continue;
        input.title=help;
        const note=document.createElement("small");note.style.cssText="display:block;color:#52718a;margin:0 0 6px";
        note.textContent=help;input.parentElement.after(note);
    }
}
export function attachGeometry(form,node,settings,catalog,current,validate,commit,dialog){
    const box=document.createElement("fieldset");
    box.style.cssText="border:1px solid #cbdae5;border-radius:8px;margin:12px 0;padding:12px";
    box.innerHTML='<legend>局部几何 · 参考直径</legend><div class="research-row"><select aria-label="病变类型" id="shape"><option value="normal">原始血管</option><option value="stenosis">狭窄</option><option value="aneurysm">动脉瘤</option></select>'+
        '<select aria-label="管径曲线" id="profile-curve"><option value="linear">线性</option><option value="quadratic">二次曲线</option><option value="spline">三次样条</option></select>'+
        '<label>中心位置 (%) <input type="number" value="50" step="any"></label><label>长度占比 (%) <input type="number" value="40" step="any"></label>'+
        '<label>直径变化幅度 (%) <input type="number" value="40" step="any"></label></div>'+
        '<svg viewBox="0 0 660 166" style="display:block;width:100%;height:166px;touch-action:none" aria-label="分段管径预览"><polygon fill="#caece8" stroke="#097d77" stroke-width="2"/><path stroke="#658699" fill="none" stroke-dasharray="5 4"/><g fill="#ce6e1d" stroke="white" stroke-width="2" cursor="move"><circle r="7" data-handle="start"/><circle r="8" data-handle="peak"/><circle r="7" data-handle="end"/></g></svg>'+
        '<div role="status"></div><small>拖中点改变位置与幅度，拖两侧控制长度。沿基准直径按比例变化，虚线为原管径。应用后按预览采样为线性变径分段，保留总长，每段至少 2 个单元。仅改变参考几何，不含额外压损。</small>';
    const summary=form.querySelector("p"),apply=form.querySelector('[type="submit"]'),shape=box.querySelector("select");
    summary.before(box);
    const inputs=[...box.querySelectorAll("input")],out=box.querySelector('[role="status"]');
    const svg=box.querySelector("svg"),handles=[...svg.querySelectorAll("circle")],curve=box.querySelector("#profile-curve");
    let view,drag;
    svg.onpointerdown=e=>{
        if(!e.target.dataset.handle||!view)return;
        svg.setPointerCapture(e.pointerId);
        drag={handle:e.target.dataset.handle,...view};
    };
    svg.onpointermove=e=>{
        if(!drag)return;
        const p=new DOMPoint(e.clientX,e.clientY).matrixTransform(svg.getScreenCTM().inverse());
        const x=100*(p.x-12)/636;
        const center=inputs[0].valueAsNumber,width=inputs[1].valueAsNumber;
        const limit=(v,a,b)=>Math.round(100*Math.min(b,Math.max(a,v)))/100;
        if(drag.handle==="peak"){
            const cx=limit(x,width/2+.1,99.9-width/2);
            inputs[0].value=cx;
            const r=drag.a+(drag.b-drag.a)*cx/100;
            const delta=((83-p.y)/drag.scale/r-1)*100;
            inputs[2].value=shape.value==="stenosis"?limit(-delta,.1,99.9):limit(delta,.1,500);
        }else{
            inputs[1].value=limit(2*(x-center)*(drag.handle==="end"?1:-1),.2,2*Math.min(center,100-center)-.2);
        }
        preview();
    };
    svg.onpointerup=svg.onpointercancel=()=>{drag=null;preview();};
    function preview(){
        const v=current();box.hidden=v.kind==="Vein1D";
        if(box.hidden)return;
        for(const e of inputs)e.disabled=shape.value==="normal";
        curve.disabled=shape.value==="normal";
        svg.querySelector("g").style.display="none";view=null;
        const p=validate();
        box.querySelector("polygon").removeAttribute("points");box.querySelector("path").removeAttribute("d");
        out.textContent="";
        if(!p)return;
        try{
            const pts=profile(p,shape.value,...inputs.map(e=>e.valueAsNumber),curve.value);
            const scale=drag?.scale??70/Math.max(...pts.map(q=>q[1]));
            const line=sign=>pts.map(([x,r])=>[12+636*x,83+sign*r*scale].join(","));
            const upper=line(-1),lower=line(1);
            box.querySelector("polygon").setAttribute("points",[...upper,...lower.reverse()].join(" "));
            box.querySelector("path").setAttribute("d","M"+upper[0]+" L"+upper.at(-1)+" M"+lower[0]+" L"+lower.at(-1));
            if(shape.value==="normal")return;
            view={a:pts[0][1],b:pts.at(-1)[1],scale};
            const peak=pts[(pts.length-1)/2];
            svg.querySelector("g").style.display="";
            [pts[1],peak,pts.at(-2)].forEach(([x,r],i)=>{
                handles[i].setAttribute("cx",12+636*x);handles[i].setAttribute("cy",83-r*scale);
            });
            const result=splitArtery(node,v.label,p,pts);
            inspectNetwork(result.next,settings,catalog);
            const total=result.parts.reduce((n,s)=>n+s.M,0);
            out.textContent="中心直径 "+(2000*peak[1]).toFixed(3)+" mm · 截面积 "+(Math.PI*(1000*peak[1])**2).toFixed(2)+" mm² · "+result.parts.length+" 段 · 网格 "+p.M+(total>p.M?" → "+total:"")+" · "+result.parts.map(s=>s.M).join(" / ");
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
    graph=vesselGraph(graph);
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
    if(reached.size!==ids.size&&!network.some(v=>v.vesselType==="vein"&&v.inlet))
        throw Error("请先连接血管网络，或加入带有开放入口的静脉以配对微循环。");
    const node={id:"T",type:"Network1D",params:{config:{network,solver:{couplingConservativeJunctions:true}}}};
    inspectNetwork(node,graph.settings,catalog);
    return node;
}
export function updateTree(graph,tree,catalog){
    const values=new Map(inspectNetwork(tree,graph.settings,catalog).vessels.map(v=>[v.label,v.params]));
    const next=structuredClone(graph);
    for(const n of next.nodes){
        if(n.type==="Network1D"){
            for(const v of n.params.config.network){
                const fields=mixedFields(vesselKind(v));
                for(const [k,value] of Object.entries(values.get(n.id+"__"+v.label)))
                    if(Object.hasOwn(v,k)||!fields[k].optional||fields[k].default!==value)v[k]=value;
            }
            inspectNetwork(n,next.settings,catalog);
        }else if(values.has(n.id))n.params=values.get(n.id);
    }
    return next;
}
export async function initStudy(context){
    const {loadCase,caseById,restore,status,select,getGraph,catalog,post,locked,apply,hasProject}=context;
    const q=new URLSearchParams(location.search),mode=q.get("study");
    function runStandalone(action){
        if(locked())return;
        try{
            const source=getGraph();
            if(!isVesselStudy(source))throw Error("工作台含 0D 元件，请使用耦合求解，或双击单个血管树查看外部连接。");
            requireComplete(source);
            const {nodes}=vesselGraph(source);
            const packed=nodes.length===1&&nodes[0].type==="Network1D"?nodes[0]:null;
            const editor=treeLab(packed||asTree(source,catalog),source.settings,catalog,post,(t,aliases,blood,trial)=>{
                if(locked()||getGraph()!==source)throw Error("工程已变化，请重新打开");
                apply(withBlood(packed?replaceTree(source,packed,t,catalog,aliases):updateTree(source,t,catalog),blood),packed?.id,trial);
                return packed?getGraph().nodes.find(n=>n.id===packed.id):getGraph();
            },!!packed,packed||source,"simulation",canvasLinks(source,packed),context.checkpoint);
            if(action==="check")editor.check();
            if(action==="run")$("tree-solve").click();
            if(action==="sensitivity"||action==="inverse")$("tree-"+action).click();
        }catch(e){status(e.message);}
    }
    mountWorkbench(context,runStandalone);
    if(!hasProject&&q.has("case")){
        const entry=caseById(q.get("case"));if(entry?.file)await loadCase(entry);
        return;
    }
    const example=document.createElement("select"),load=document.createElement("button");
    example.setAttribute("aria-label","1D 负载算例");example.id="outlet-preset";
    for(const [type,spec] of Object.entries(treeDefaults))
        example.add(new Option(modules[type]+" · "+presetLabel(spec),type));
    for(const [kind,o] of Object.entries(outlets))if(o.example)example.add(new Option(o.title,kind));
    load.textContent="载入 1D 算例";load.id="outlet-example";
    $("studio-examples").append(example,load);
    load.onclick=()=>{
        if(locked())return;
        try{
            const type=example.value;
            if(Object.hasOwn(treeDefaults,type)){
                const tree=arterialTree(type+"_1",160,32,getGraph().settings,catalog,type);
                restore(treeExample(tree),"载入 "+modules[type]);
                select(tree.id);
                status(modules[type]+" · "+presetLabel(treeDefaults[type])+"，可直接运行或修改工况。");
            }else{
                const kind=example.value;
                restore(outletExample(kind,catalog),"载入 "+outlets[kind].title);
                runStandalone();
            }
        }catch(e){status(e.message);}
    };
    if(hasProject)return;
    if(mode==="tree"){
        load.click();
        if(location.hash==="#simulation")runStandalone();
    }else if(mode==="zero"||q.has("zeroCase")){
        if(q.has("zeroCase")){
            try{
                const r=await context.fetchJson("/api/examples/"+encodeURIComponent(q.get("zeroCase")));
                restore(r.config,"载入 0D 算例");
            }catch(e){status(e.message);}
        }else $("zero-example").click();
    }else if(mode==="sensitivity"||mode==="inverse"){
        const name=mode==="inverse"?"参数反演":"参数敏感性";
        status(name+" · 先运行原生基线，再从「模型工具」打开「"+name+"」窗口。");
    }else if(mode==="unified")status("拖入模块并连线。求解器会根据当前拓扑自动选择。");
}
