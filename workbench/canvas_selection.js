import {translatedPositions,pruneLayout,validateLayout,addLayoutGroup} from "./workspace_layout.js";
import {drafts} from "./tree_project.js";

const $=id=>document.getElementById(id);
const pointBox=(a,b)=>({left:Math.min(a.x,b.x),top:Math.min(a.y,b.y),right:Math.max(a.x,b.x),bottom:Math.max(a.y,b.y)});
const inside=(r,b)=>r.right>b.left&&r.left<b.right&&r.bottom>b.top&&r.top<b.bottom;
const equal=(a,b)=>a.size===b.size&&[...a].every(id=>b.has(id));
const additive=e=>e.ctrlKey||e.metaKey||e.shiftKey;
const input=e=>e.target?.closest?.("input,textarea,select,[contenteditable=true],[role=textbox]");
const clone=value=>structuredClone(value);

function namesFor(nodes,existing,cut){
    const used=new Set(existing.map(n=>n.id)),rename=new Map();
    for(const n of nodes){
        let name=n.id;
        if(!cut||used.has(name)){
            const base=name.replace(/\d+$/,"").slice(0,60);
            let i=1;
            do{name=base+(++i);}while(used.has(name)||name===n.id||nodes.some(v=>v.id===name));
        }
        used.add(name);rename.set(n.id,name);
    }
    return rename;
}
// The independent whole-canvas trial uses expanded vessel IDs. An individual
// Network1D trial uses local vessel labels and can be deep-copied as-is.
function portMapper(nodes,rename){
    const ids=new Map();
    for(const {id,type,params} of nodes){
        const next=rename.get(id);
        if(type==="Network1D"){
            for(const v of params.config.network)ids.set(id+"__"+v.label,next+"__"+v.label);
        }else if(type.endsWith("1D"))ids.set(id,next);
    }
    return key=>{
        if(!key)return;
        const i=key.lastIndexOf("."),label=ids.get(key.slice(0,i));
        if(label)return label+key.slice(i);
    };
}
function subset(trial,nodes,rename){
    if(!trial)return;
    const map=portMapper(nodes,rename),states=new Map();
    for(const [k,value] of trial.states){
        const key=map(k);if(!key)continue;
        const state=clone(value);
        if(state.load?.peer){
            const peer=map(state.load.peer);
            if(peer)state.load.peer=peer;
            else delete state.load;
        }
        states.set(key,state);
    }
    if(states.size)return {...trial,states,focus:map(trial.focus),layout:undefined};
}
function snapshot(graph,layout,ids,cut){
    const nodes=graph.nodes.filter(n=>ids.has(n.id));
    const edges=graph.edges.filter(({a,b})=>ids.has(a.node)&&ids.has(b.node));
    const groups=layout.groups.filter(g=>g.members.every(id=>ids.has(id)));
    const trials=new Map(nodes.filter(n=>drafts.has(n)).map(n=>[n.id,drafts.get(n)]));
    const whole=subset(drafts.get(graph),nodes,new Map(nodes.map(n=>[n.id,n.id])));
    return clone({nodes,edges,groups,trials,whole,cut,serial:0});
}

export function mountSelection(api){
    const viewport=$("workspace"),surface=$("stage"),layer=$("nodes");
    const box=document.createElement("div");box.id="canvas-marquee";box.hidden=true;surface.append(box);
    const count=document.createElement("span");count.id="canvas-selection";count.setAttribute("aria-live","polite");
    count.title="空白处左键拖框，按 Ctrl 或 Shift 加选。拖动已选模块一起移动。右键可复制、剪切、粘贴或删除。";
    $("canvas-map").before(count);
    viewport.tabIndex=0;
    let ids=new Set(),clip=null,drag=null;
    const graph=api.graph,layout=api.layout;
    const blocked=()=>api.locked()||document.querySelector("dialog[open]")||drag;
    const members=key=>key.startsWith("@")?layout().groups.find(g=>g.id===key.slice(1))?.members??[]:[key];
    const chosen=(key,set=ids)=>members(key).every(id=>set.has(id));
    function paint(set=ids){
        for(const el of layer.querySelectorAll(".node[data-node-id]")){
            const on=chosen(el.dataset.nodeId,set);
            el.classList.toggle("batch-selected",on);
            el.classList.toggle("selected",on);
        }
        count.textContent=set.size?"已选 "+set.size+" 个模块":"左键拖框多选";
        count.classList.toggle("active",!!set.size);
    }
    function select(set){
        ids=new Set(set);
        api.pick(ids.values().next().value??null);
        paint();
    }
    function refresh(selected){
        const valid=new Set(graph().nodes.map(n=>n.id));
        if(!selected||!ids.has(selected))ids=new Set(selected?[selected]:[]);
        ids=new Set([...ids].filter(id=>valid.has(id)));
        paint();
    }
    function clear(){ids.clear();paint();}
    function hit(key,e){
        const group=members(key);
        if(e.button===0&&additive(e)){
            const next=new Set(ids),remove=chosen(key);
            for(const id of group)remove?next.delete(id):next.add(id);
            select(next);return false;
        }
        if(!chosen(key))ids=new Set(group);
        return true;
    }
    function targets(key,fallback){
        return chosen(key)&&ids.size>1?graph().nodes.filter(n=>ids.has(n.id)):fallback;
    }
    function pointer(e){return api.point(e.clientX,e.clientY);}
    function update(e){
        const end=pointer(e),r=pointBox(drag.start,end);
        if(!drag.moved&&Math.hypot(e.clientX-drag.x,e.clientY-drag.y)<4)return;
        drag.moved=true;
        Object.assign(box.style,{left:r.left+"px",top:r.top+"px",width:(r.right-r.left)+"px",height:(r.bottom-r.top)+"px"});
        box.hidden=false;
        const next=new Set(drag.keep);
        for(const rect of drag.cards)if(inside(rect,r))for(const id of members(rect.id))next.add(id);
        drag.next=next;paint(next);
    }
    function end(e,cancel=false){
        if(!drag||e&&drag.id!==e.pointerId)return;
        if(!cancel)update(e);
        const current=drag;drag=null;box.hidden=true;
        if(viewport.hasPointerCapture(current.id))viewport.releasePointerCapture(current.id);
        api.dragging(false);
        if(cancel)paint();
        else select(current.next);
    }
    viewport.addEventListener("pointerdown",e=>{
        if(e.button!==0||!e.isPrimary||blocked()||$("canvas-pan").checked||input(e)||
            e.target.closest(".node,button,a,#wires path,#wires line")||e.clientX>=viewport.getBoundingClientRect().left+viewport.clientWidth||
            e.clientY>=viewport.getBoundingClientRect().top+viewport.clientHeight)return;
        e.preventDefault();
        viewport.focus({preventScroll:true});
        const keep=additive(e)?new Set(ids):new Set();
        drag={id:e.pointerId,x:e.clientX,y:e.clientY,start:pointer(e),cards:api.rectangles(),keep,next:keep};
        viewport.setPointerCapture(e.pointerId);api.dragging(true);
    });
    viewport.addEventListener("pointermove",e=>{if(drag?.id===e.pointerId)update(e);});
    viewport.addEventListener("pointerup",e=>end(e));
    for(const type of ["pointercancel","lostpointercapture"])viewport.addEventListener(type,e=>end(e,true));
    window.addEventListener("blur",()=>end(null,true));

    function remove(cut){
        const g=graph(),nodes=g.nodes.filter(n=>!ids.has(n.id)),edges=g.edges.filter(({a,b})=>!ids.has(a.node)&&!ids.has(b.node));
        const next={...g,nodes,edges},removed=g.nodes.filter(n=>ids.has(n.id));
        const trial=subset(drafts.get(g),nodes,new Map(nodes.map(n=>[n.id,n.id])));
        const title=(cut?"剪切":"删除")+" "+removed.length+" 个模块";
        api.commit(next,pruneLayout(layout(),next),new Set(),title,trial);
        api.status("已"+title+"，移除 "+(g.edges.length-edges.length)+" 条相关连线，可按 Ctrl+Z 撤销");
    }
    function paste(at){
        const data=clone(clip),g=graph();
        if(g.nodes.length+data.nodes.length>256||g.edges.length+data.edges.length>1024)
            throw Error("粘贴将超过 256 个模块或 1024 条连线的工程上限");
        const rename=namesFor(data.nodes,g.nodes,data.cut);
        const dx=at?at.x-Math.min(...data.nodes.map(n=>n.x)):40*(data.serial+1);
        const dy=at?at.y-Math.min(...data.nodes.map(n=>n.y)):40*(data.serial+1);
        const xy=translatedPositions(data.nodes,dx,dy);
        const added=data.nodes.map((n,i)=>{
            const {x,y}=xy[i],copy={...n,id:rename.get(n.id),x,y};
            if(copy.type==="CoronaryLayer"&&rename.has(copy.params.heart))copy.params.heart=rename.get(copy.params.heart);
            if(data.trials.has(n.id))drafts.set(copy,data.trials.get(n.id));
            return copy;
        });
        const link=p=>({...p,node:rename.get(p.node)});
        const next={...g,nodes:[...g.nodes,...added],edges:[...g.edges,...data.edges.map(({a,b})=>({a:link(a),b:link(b)}))]};
        let view=layout();
        for(const group of data.groups){
            const result=addLayoutGroup(view,next,group.name,group.members.map(id=>rename.get(id)));
            view=result.layout;
            if(group.collapsed)view.groups.find(g=>g.id===result.id).collapsed=true;
        }
        const incoming=subset(data.whole,data.nodes,rename),prior=drafts.get(g);
        const trial=incoming&&prior?{...prior,states:new Map([...prior.states,...incoming.states])}:incoming??prior;
        const title="粘贴 "+added.length+" 个模块";
        api.commit(next,validateLayout(view,next),new Set(rename.values()),title,trial);
        clip.cut=false;clip.serial++;
        api.status("已"+title+" 和 "+data.edges.length+" 条内部连线，可按 Ctrl+Z 撤销");
    }
    function execute(command,at){
        if(blocked()||command==="paste"&&!clip||command!=="paste"&&!ids.size)return false;
        try{
            if(command==="paste")paste(at);
            else if(command==="remove")remove(false);
            else{
                const part=snapshot(graph(),layout(),ids,command==="cut");
                if(command==="cut")remove(true);
                else api.status("已复制 "+part.nodes.length+" 个模块和 "+part.edges.length+" 条内部连线，右键空白处粘贴");
                clip=part;
            }
        }catch(e){api.status(e.message);}
        return true;
    }
    function context(target,x,y){
        if(!viewport.contains(target)||blocked()||target.closest("button:not(.port),input,select,textarea"))return null;
        const el=target.closest(".node[data-node-id]");
        if(el&&!chosen(el.dataset.nodeId))select(members(el.dataset.nodeId));
        if(!el&&(!clip||target.closest("#wires path,#wires line")))return null;
        const doc=graph(),keys=new Set(ids),at=api.point(x,y),before=JSON.stringify([doc,layout()]);
        const guarded=key=>()=>doc===graph()&&equal(keys,ids)&&(!el||el.isConnected)&&
            before===JSON.stringify([graph(),layout()])&&execute(key,at);
        const actions={count:el?ids.size:0};
        if(el&&ids.size)for(const k of ["copy","cut","remove"])actions[k]=guarded(k);
        if(clip)actions.paste=guarded("paste");
        return actions;
    }
    window.studioBatchFor=context;
    window.addEventListener("keydown",e=>{
        if(e.key==="Escape"&&drag){e.preventDefault();end(null,true);return;}
        if(blocked()||input(e)||e.altKey||e.defaultPrevented||document.querySelector("#module-menu:popover-open"))return;
        const mod=e.ctrlKey||e.metaKey,k=e.key.toLowerCase();
        if(mod&&window.getSelection()?.toString().trim())return;
        if(mod&&k==="a"){e.preventDefault();select(graph().nodes.map(n=>n.id));return;}
        if(!mod&&k==="escape"&&ids.size){select([]);return;}
        const action=mod?({c:"copy",x:"cut",v:"paste"})[k]:k==="delete"?"remove":null;
        if(action&&(!e.repeat||action==="paste")&&execute(action))e.preventDefault();
    });
    return {hit,paint,refresh,clear,targets,replace(set){ids=new Set(set);},remove:()=>execute("remove"),size:()=>ids.size};
}
