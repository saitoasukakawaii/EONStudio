import {configureJunction,junctionNetwork} from "./junction.js";

const W=152,H=48;
const ends=["sn","tn"];
export function compact(network){
    const ids=[...new Set(network.flatMap(v=>[v.sn,v.tn]))].sort((a,b)=>a-b);
    if(ids.some(k=>!Number.isSafeInteger(k)||k<1))throw Error("请先修正表中的节点编号。");
    const map=new Map(ids.map((k,i)=>[k,i+1]));
    return network.map(v=>({...v,sn:map.get(v.sn),tn:map.get(v.tn)}));
}
export function rewire(network,from,to){
    const a=network.find(v=>v.label===from.label);
    const b=to&&network.find(v=>v.label===to.label);
    if(!a||to&&!b)throw Error("端口已不存在");
    const target=b?b[to.end]:1+Math.max(...network.flatMap(v=>[v.sn,v.tn]));
    if(a[from.end==="sn"?"tn":"sn"]===target)throw Error("一段血管的两端不能接在同一节点。");
    const next=network.map(v=>a===v?{...v,[from.end]:target}:v);
    if(to){
        const n=next.filter(v=>v.tn===target).length,m=next.filter(v=>v.sn===target).length;
        if(!n||!m||n+m>4)throw Error("目标节点须同时有进、出端，最多四端。更大节点请用 N 进 M 出模块。");
    }
    return compact(next);
}

// A spanning forest sets positions only. All edges, including collateral loops
// and the second inlet of a confluence, are drawn from the actual node IDs.
export function arrange(network){
    const positions=new Map(),seen=new Set(),columns=[];
    function visit(v,depth){
        if(seen.has(v.label))return;
        seen.add(v.label);
        (columns[depth]??=[]).push(v);
        for(const child of network)if(child.sn===v.tn)visit(child,depth+1);
    }
    for(const v of network)if(!network.some(w=>w.tn===v.sn))visit(v,0);
    for(const v of network)visit(v,0);
    columns.forEach((column,depth)=>column.forEach((v,i)=>{
        positions.set(v.label,{x:depth*228,y:(i-(column.length-1)/2)*70});
    }));
    return positions;
}

export function topology(root,catalog,api,saved){
    root.innerHTML=`<div class="research-row topo-bar">
      <button data-act="add">＋ 血管</button><button data-act="branch">分叉</button><button data-act="merge">汇聚</button>
      <button data-act="custom">N 进 M 出</button><button data-act="unlink">断开端口</button>
      <button data-act="edit">参数与病变</button><button data-act="delete">删除血管</button>
      <button data-act="undo">撤销图编辑</button>
      <button data-act="layout">自动排列</button><button data-act="fit">全图</button>
      <button data-act="focus">定位</button><button data-act="minus" aria-label="缩小">−</button>
      <button data-act="plus" aria-label="放大">＋</button></div>
      <svg class="topo-stage" tabindex="0" aria-label="血管拓扑编辑画布"></svg>
      <div class="topo-note"></div>`;
    const svg=root.querySelector("svg"),note=root.querySelector(".topo-note");
    let data=api.read(),positions=arrange(data),selected=data[0].label,pending=null;
    let zoom=1,x=34,y=42,drag=null;
    const history=[];
    const btn=id=>root.querySelector('[data-act="'+id+'"]');
    const read=()=>{data=api.read();return data;};
    const find=label=>data.find(v=>v.label===label);
    function restore(layout){
        if(!Array.isArray(layout))return;
        for(const p of layout)if(positions.has(p?.label)&&[p.x,p.y].every(v=>Number.isFinite(v)&&Math.abs(v)<1e6))
            positions.set(p.label,{x:p.x,y:p.y});
    }
    restore(saved);
    function world(e){
        const r=svg.getBoundingClientRect();
        return {x:(e.clientX-r.left-x)/zoom,y:(e.clientY-r.top-y)/zoom};
    }
    function el(parent,tag,attrs,text){
        const e=document.createElementNS("http://www.w3.org/2000/svg",tag);
        for(const [key,v] of Object.entries(attrs))e.setAttribute(key,v);
        if(text!=null)e.textContent=text;
        parent.append(e);return e;
    }
    function info(){
        btn("undo").disabled=!history.length;
        btn("unlink").disabled=!pending;
        const v=find(selected);
        note.textContent=pending?"已选 "+pending.label+" · n"+v[pending.end]+"，点另一端口接线或选择「断开端口」。拖线将移动起始端点。":
            selected+"　n"+v.sn+" → n"+v.tn+"　·　拖动血管或空白平移，滚轮缩放。拖端口接线，双击编辑。分叉接在选中段下游，汇聚接在上游。";
    }
    function draw(){
        svg.replaceChildren();
        const plane=el(svg,"g",{transform:"translate("+x+" "+y+") scale("+zoom+")"});
        const groups=new Map();
        for(const v of data){
            const p=positions.get(v.label);
            for(const end of ends){
                const j=v[end];
                if(!groups.has(j))groups.set(j,[]);
                groups.get(j).push({x:p.x+(end==="tn"?W:0),y:p.y+H/2,end,label:v.label});
            }
        }
        for(const [j,ports] of groups){
            if(ports.length<2)continue;
            const ins=ports.filter(p=>p.end==="tn").length,outs=ports.length-ins;
            const bad=!ins||!outs||ports.length>4||!Number.isInteger(j);
            const cx=ports.reduce((a,p)=>a+p.x,0)/ports.length;
            const cy=ports.reduce((a,p)=>a+p.y,0)/ports.length;
            const color=bad?"#c14732":ports.some(p=>p.label===selected)?"#0b887c":"#7594a9";
            for(const p of ports){
                const dx=p.end==="tn"?1:-1;
                el(plane,"path",{d:"M"+p.x+" "+p.y+" C"+(p.x+dx*38)+" "+p.y+" "+(cx-dx*12)+" "+cy+" "+cx+" "+cy,
                    fill:"none",stroke:color,"stroke-width":2});
            }
            const join=el(plane,"circle",{cx,cy,r:ports.length>2?6:3,fill:color});
            el(join,"title",{},"n"+j+" · "+ins+" 进 "+outs+" 出");
            if(ports.length>2)el(plane,"text",{x:cx,y:cy-10,"text-anchor":"middle",fill:color},"n"+j);
        }
        for(const v of data){
            const {x,y}=positions.get(v.label);
            const group=el(plane,"g",{"data-vessel":v.label,transform:"translate("+x+" "+y+")",class:v.label===selected?"chosen":""});
            group.studioNode=()=>v;
            const current=()=>group.isConnected&&!btn("add").disabled&&root.closest("dialog")?.matches(":modal");
            group.studioEdit=()=>{if(current()){selected=v.label;pending=null;api.choose(selected);draw();safely(edit);}};
            if(data.length>1)group.studioRemove=()=>{
                if(!current())return false;
                selected=v.label;pending=null;safely(actions.delete);return true;
            };
            el(group,"title",{},v.label+" · 双击编辑参数与几何");
            el(group,"rect",{width:W,height:H,rx:8});
            el(group,"text",{x:W/2,y:19,"text-anchor":"middle"},v.label.length>20?v.label.slice(0,18)+"…":v.label);
            el(group,"text",{x:W/2,y:36,"text-anchor":"middle",class:"sub"},"n"+v.sn+"   →   n"+v.tn+"  ·  "+ +(v.L*1000).toFixed(2)+" mm");
            for(const end of ends){
                const active=pending?.label===v.label&&pending.end===end;
                const circle=el(group,"circle",{"data-end":end,cx:end==="sn"?0:W,cy:H/2,r:7,
                    fill:active?"#ffb343":groups.get(v[end]).length===1?"white":"#378b97"});
                el(circle,"title",{},(end==="sn"?"起点":"终点")+" n"+v[end]+" · 拖动重接，双击设置外端口条件");
            }
        }
        if(drag?.kind==="wire"){
            const p=positions.get(drag.label);
            el(plane,"line",{x1:p.x+(drag.end==="tn"?W:0),y1:p.y+H/2,x2:drag.to.x,y2:drag.to.y,
                stroke:"#dd791e","stroke-width":3,"pointer-events":"none"});
        }
        info();
    }
    function focus(){
        const p=positions.get(selected);
        zoom=data.length>20?.84:1;
        x=Math.min(65,svg.clientWidth*.1)-p.x*zoom;y=svg.clientHeight/2-(p.y+H/2)*zoom;draw();
    }
    function fit(){
        const ps=[...positions.values()],left=Math.min(...ps.map(p=>p.x)),top=Math.min(...ps.map(p=>p.y));
        const w=Math.max(...ps.map(p=>p.x))+W-left,h=Math.max(...ps.map(p=>p.y))+H-top;
        zoom=Math.min(1.25,(svg.clientWidth-44)/w,(svg.clientHeight-32)/h);
        x=(svg.clientWidth-w*zoom)/2-left*zoom;y=(svg.clientHeight-h*zoom)/2-top*zoom;draw();
    }
    function scale(f,cx=svg.clientWidth/2,cy=svg.clientHeight/2){
        const z=Math.max(.04,Math.min(2.5,zoom*f));
        x=cx-(cx-x)*z/zoom;y=cy-(cy-y)*z/zoom;zoom=z;draw();
    }
    function checkpoint(){
        history.push({positions:structuredClone(positions),data:structuredClone(read()),selected,meta:api.snapshot()});
        if(history.length>40)history.shift();
    }
    function commit(next,label,alias){
        if(next.length>256||!next.length)throw Error("血管数量须为 1 到 256 段。");
        checkpoint();
        const nextPositions=arrange(next);
        for(const v of next)if(positions.has(v.label))nextPositions.set(v.label,positions.get(v.label));
        positions=nextPositions;pending=null;selected=label;data=next;
        api.write(next,label,alias);
        draw();
    }
    function safely(fn){try{fn();}catch(e){api.error(e);}}
    function connect(from,to){
        commit(rewire(read(),from,to),from.label);
    }
    function edit(){
        api.edit(selected,(next,label,alias)=>{
            commit(next,label,alias);
            if(alias){positions=arrange(data);focus();}
        });
    }
    function insert(kind,network){
        const source=read(),v=find(selected),append=kind!=="merge";
        const side=append?"tn":"sn",node=v[side],port=append?"sn":"tn";
        const number=source.filter(w=>w.sn===node||w.tn===node).length;
        const bare=["branch","merge"].includes(kind);
        const attach=number===1&&kind!=="custom";
        if(bare&&!attach)throw Error("请选中自由"+(append?"出口":"入口")+"，或先断开对应端口。");
        const add=network??(bare?junctionNetwork(catalog,append?1:2,append?2:1).filter(w=>w[port]===1):
            [{...catalog.Vessel1D.defaults,label:"Vessel",sn:1,tn:2}]);
        const names=new Set(source.map(w=>w.label)),offset=Math.max(...source.flatMap(w=>[w.sn,w.tn]));
        const extra=add.map(w=>{
            let label=w.label,k=1;
            while(names.has(label))label=w.label+"_"+k++;
            names.add(label);
            const newV={...w,label,sn:w.sn+offset,tn:w.tn+offset};
            if(attach)newV[port]=node;
            return newV;
        });
        const base=positions.get(selected),sub=arrange(extra);
        commit(compact([...source,...extra]),extra[0].label);
        for(const [label,p] of sub)positions.set(label,{x:base.x+(append?228:-228)+p.x,y:base.y+p.y+(attach?0:80)});
        focus();
    }
    const actions={
        add:()=>insert("add"),branch:()=>insert("branch"),merge:()=>insert("merge"),
        custom:()=>configureJunction(catalog,network=>safely(()=>insert("custom",network))),
        edit,unlink:()=>connect(pending,null),
        delete:()=>{const next=read().filter(v=>v.label!==selected);commit(compact(next),next[0]?.label);},
        undo:()=>{
            const prev=history.pop();if(!prev)return;
            ({data,positions,selected}=prev);pending=null;api.restore(prev.meta);api.write(data,selected);focus();
        },
        layout:()=>{checkpoint();positions=arrange(data);focus();},fit,focus,minus:()=>scale(.8),plus:()=>scale(1.25)
    };
    for(const [name,fn] of Object.entries(actions))btn(name).onclick=()=>safely(fn);
    svg.onwheel=e=>{
        e.preventDefault();const r=svg.getBoundingClientRect();
        scale(e.deltaY<0?1.15:1/1.15,e.clientX-r.left,e.clientY-r.top);
    };
    const hit=target=>({label:target.closest("[data-vessel]")?.dataset.vessel,end:target.dataset.end});
    svg.onpointerdown=e=>{
        if(e.button!==0||drag||btn("add").disabled)return;
        const {label,end}=hit(e.target),p=world(e);
        svg.setPointerCapture(e.pointerId);svg.focus({preventScroll:true});
        drag={label,end,kind:end?"wire":label?"move":"pan",to:p,at:p,left:e.clientX,top:e.clientY,x,y,orig:positions.get(label)};
    };
    svg.onpointermove=e=>{
        if(!drag)return;
        const d=drag,dx=e.clientX-d.left,dy=e.clientY-d.top;
        if(!d.moved&&Math.hypot(dx,dy)<4)return;
        if(!d.moved&&d.kind==="move")checkpoint();
        d.moved=true;d.to=world(e);
        if(d.kind==="pan"){x=d.x+dx;y=d.y+dy;}
        if(d.kind==="move")positions.set(d.label,{x:d.orig.x+dx/zoom,y:d.orig.y+dy/zoom});
        draw();
    };
    svg.onpointercancel=()=>{drag=null;draw();};
    let lastClick;
    svg.onpointerup=e=>safely(()=>{
        const d=drag;if(!d)return;
        drag=null;
        const over=hit(document.elementFromPoint(e.clientX,e.clientY)??svg);
        if(d.kind==="wire"){
            const from={label:d.label,end:d.end};
            if(d.moved&&over.end){draw();return connect(from,over);}
            if(!d.moved&&pending&&pending.label!==d.label)return connect(pending,from);
            pending=pending?.label===d.label&&pending.end===d.end?null:from;
        }else pending=null;
        if(d.label){
            selected=d.label;api.choose(selected);
        }
        draw();
        if(d.kind==="wire"&&!d.moved){
            if(lastClick?.label===d.label&&lastClick.end===d.end&&e.timeStamp-lastClick.t<450){
                lastClick=null;pending=null;draw();api.boundary(d.label,d.end);
            }else lastClick={label:d.label,end:d.end,t:e.timeStamp};
        }else if(d.kind==="move"&&!d.moved){
            if(lastClick?.label===d.label&&e.timeStamp-lastClick.t<450){lastClick=null;edit();}
            else lastClick={label:d.label,t:e.timeStamp};
        }else lastClick=null;
    });
    svg.onkeydown=e=>{
        if(e.key==="Delete"&&!btn("delete").disabled){e.preventDefault();e.stopPropagation();safely(actions.delete);}
        if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==="z"&&!btn("undo").disabled){
            e.preventDefault();e.stopPropagation();safely(actions.undo);
        }
    };
    focus();
    return {
        select(label,locate){selected=label;pending=null;read();if(locate)focus();else draw();},
        reset(){read();positions=arrange(data);selected=data[0].label;pending=null;history.length=0;focus();},
        update(network){commit(network,selected);},
        save:()=>[...positions].map(([label,p])=>({label,...p})),
        load(layout){restore(layout);focus();}
    };
}
