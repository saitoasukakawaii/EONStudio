import {unitView} from "./unit_system.js";
import {outlets} from "./outlets.js";
import {quantity,units} from "./boundary.js";
import {editBoundary,checkState,scalar} from "./boundary_editor.js";
import {mixedFields} from "./parameter_model.js";

import {checkZeroPort} from "./zero_ports.js";
const mm=133.322387415;
const definitions={};
function buildDefinitions(){
    for(const kind of [...Object.keys(quantity),...Object.keys(outlets).filter(k=>k!=="constant")]){
        const load=outlets[kind],title=load?.title??quantity[kind]+"边界";
        definitions["BC_"+kind]={kind,title,dimension:"boundary",ports:load?.paired?["in","out"]:["p"],
            defaults:load?.defaults??scalar(kind),validate:state=>checkState(kind,state)};
    }
}
export const bc=n=>n&&Object.hasOwn(definitions,n.type)?definitions[n.type]:null;
export function installBoundaries(catalog){buildDefinitions();Object.assign(catalog,definitions);}
export const hasBoundaries=graph=>graph.nodes.some(bc);
const vessel=n=>["Network1D","TaperedVessel1D","Vessel1D","Vein1D"].includes(n.type);
const same=(a,b)=>a.node===b.node&&a.port===b.port;
const others=(g,p)=>g.edges.flatMap(({a,b})=>same(a,p)?[b]:same(b,p)?[a]:[]);
function endpoint(n,p,whole){
    if(n.type!=="Network1D")return {key:n.id+"."+p,end:p,vein:n.type==="Vein1D"};
    const id=Number(p.slice(1)),v=n.params.config.network.find(v=>v.sn===id||v.tn===id);
    if(!v)throw Error("外端口不存在 "+p);
    const end=v.sn===id?"in":"out";
    return {key:(whole?n.id+"__":"")+v.label+"."+end,end,vein:v.vesselType==="vein"};
}
export function checkConnection(g,a,b){
    const by=id=>g.nodes.find(n=>n.id===id),A=by(a.node),B=by(b.node);
    if(checkZeroPort(g,a,b))return;
    if(!bc(A)&&!bc(B)){
        if([a,b].some(p=>p.port!=="p"&&others(g,p).some(o=>bc(by(o.node)))))throw Error("该端口已设边界，请先断开边界模块");
        return;
    }
    const [x,y,m,v]=bc(A)?[a,b,A,B]:[b,a,B,A],kind=bc(m).kind;
    if(!vessel(v)&&!bc(v)&&["pressure","flow"].includes(kind)){
        if(!["in","out"].includes(y.port))throw Error("请将压力或流量边界连接到 0D 支路端口");
        if(kind==="flow"&&others(g,x).some(o=>o.port==="p"&&by(o.node)?.type==="C"))throw Error("流量源已注入 C.p，请将支路连接到 C.p");
        if(others(g,y).length)throw Error("该支路端口已有连接");
        if(others(g,x).some(o=>vessel(by(o.node))))throw Error("请分别设置 0D 与 1D 的边界");
        return;
    }
    if(!vessel(v))throw Error((kind==="velocity"?"速度边界":"1D 边界")+"只能连接 1D 血管外端口");
    if(others(g,x).length||others(g,y).length)throw Error("该端口已有连接，请先断开");
    const target=endpoint(v,y.port,false);
    if(outlets[kind]?.paired){
        if(x.port==="in"?target.vein||target.end!=="out":!target.vein||target.end!=="in")
            throw Error("配对边界左端接动脉出口，右端接静脉入口");
    }else if(outlets[kind]&&target.end!=="out")throw Error("末端负载只能连接血管出口");
}
export function validateEdges(graph){
    if(!hasBoundaries(graph)&&!graph.nodes.some(n=>n.type==="C"||n.type==="Ground"))return;
    const checked={...graph,edges:[]};
    for(const edge of graph.edges){checkConnection(checked,edge.a,edge.b);checked.edges.push(edge);}
}
export function editModule(n,post,current,commit,settings,zero=false){
    const d=bc(n);
    if(!d||!current())return;
    editBoundary(d.kind,n.params,n.id,60/settings.hr,post,state=>{
        if(!current())throw Error("工程发生变化，请重新打开模块");
        n.params=state;commit();
    },zero);
}
function add(root,tag,text){
    const el=document.createElement(tag);if(text!=null)el.textContent=text;root.append(el);return el;
}
function describe(root,n){
    const d=bc(n);
    if(d&&!outlets[d.kind]){
        const s=n.params,view=unitView(s.unit);
        add(root,"p",Object.hasOwn(s,"constant")?"定值 · "+view.to(s.constant)+" "+view.unit:"时变波形 · "+view.unit+" · "+s.method);
        return;
    }
    const fields=d?outlets[d.kind]?.fields:mixedFields(n.type);
    const units0={Rp:"mmHg·s/mL",Rd:"mmHg·s/mL",R:"mmHg·s/mL",C:"mL/mmHg",Vinit:"mL",V0:"mL",Pext:"mmHg",P:"mmHg"};
    const show=(obj,specs,prefix="")=>{
        for(const [k,v] of Object.entries(obj)){
            if(typeof v!=="number"&&typeof v!=="boolean")continue;
            const unit=specs?.[k]?.unit??(!d?units0[k]:"")??"";
            const view=unitView(unit),label=add(root,"label",prefix+k+" "+view.unit);
            const field=add(label,"input");field.value=String(view.to(v));field.readOnly=true;field.dataset.linkedKey=k;
        }
    };
    const grid=add(root,"div");grid.className="load-fields";
    root=grid;
    show(n.params,fields);
    if(d)n.params.sections?.forEach((s,i)=>show(s,outlets[d.kind].section,"支路"+(i+1)+" · "));
}
export function modulePanel(box,n,edit){
    add(box,"strong",bc(n).title);
    const b=add(box,"button","编辑边界条件");b.id="edit-bc";b.onclick=edit;
    describe(box,n);
    if(outlets[bc(n).kind]?.paired)add(box,"p","左端接动脉出口，右端接静脉入口。");
}
export function vesselGraph(graph){
    const nodes=graph.nodes.filter(vessel),ids=new Set(nodes.map(n=>n.id));
    return {...graph,nodes,edges:graph.edges.filter(e=>ids.has(e.a.node)&&ids.has(e.b.node))};
}
function reference(n){
    if(n?.type==="Ground")return 0;
    if(n?.type==="Pressure")return n.params.P*mm;
    if(n?.type==="BC_pressure"&&Object.hasOwn(n.params,"constant"))return n.params.constant*units[n.params.unit][1];
}
export function canvasLinks(graph,packed){
    const by=id=>graph.nodes.find(n=>n.id===id),map=new Map(),whole=!packed;
    const peer=(n,port)=>others(graph,{node:n.id,port})[0];
    for(const {a,b} of graph.edges)for(const [p,q] of [[a,b],[b,a]]){
        const n=by(p.node),other=by(q.node),d=bc(other);
        if(!vessel(n)||packed&&n.id!==packed.id||whole&&vessel(other))continue;
        const here=endpoint(n,p.port,whole);
        const title=other.id+"."+q.port+" · "+(d?.title??other.type);
        const link={title,port:p.port,end:here.end,other,kind:d?.kind??other.type,reason:"",state:null};
        if(map.has(here.key)){
            const prior=map.get(here.key);prior.title+=" / "+title;prior.state=null;
            prior.reason="多支连线由耦合求解器联立计算";continue;
        }
        map.set(here.key,link);
        if(d){
            if(!outlets[d.kind])link.state=other.params;
            else{
                const load={kind:d.kind,params:other.params};
                if(outlets[d.kind].paired){
                    const pair=peer(other,q.port==="in"?"out":"in");
                    if(!pair||packed&&pair.node!==packed.id){
                        link.reason="需接全动静脉端口，并从工作台运行整网试算";continue;
                    }
                    if(q.port==="in")load.peer=endpoint(by(pair.node),pair.port,whole).key;
                    else{link.state=scalar("pressure",0);link.return=true;continue;}
                }
                link.state={load};
            }
        }else if(other.type==="Pressure"||other.type==="Ground")link.state=scalar("pressure",other.params.P??0);
        else if(other.type==="RCR"&&q.port==="in"&&here.end==="out"){
            const sinks=others(graph,{node:other.id,port:"out"});
            if(sinks.length!==1||reference(by(sinks[0].node))===undefined){
                link.reason=sinks.length?"下游含动态元件，请在耦合工作台求解":"RCR.out 未接下游，请连接压力边界或下游网络";
                continue;
            }
            const {Rp,Rd,C,Vinit,V0=0,Pext=0}=other.params;
            const Pout=reference(by(sinks[0].node));
            if(!(C>0&&Rd>0&&Rp>0)){
                link.reason="请检查 RCR 的阻力和顺应性";continue;
            }
            const Pc=(Pext+(Vinit-V0)/C)*mm;
            link.state={load:{kind:"RCR",params:{Rp:Rp*mm*1e6,Rd:Rd*mm*1e6,C:C*1e-6/mm,
                Pout,Pa0:Pout+(Pc-Pout)*(Rp+Rd)/Rd}}};
            link.title+=" → "+sinks[0].node;
        }else link.reason=vessel(other)?"已接其他血管，请运行整网试算":"该端由外部元件控制，请在耦合工作台求解";
    }
    return map;
}
export function showLink($,link){
    const host=$("#load-controls"),box=$("#load-body");
    host.replaceChildren();box.replaceChildren();delete box.dataset.outlet;delete box.studioNode;
    $("#wave-controls").hidden=true;
    const choice=add(host,"select");choice.id="tree-condition";choice.disabled=true;
    choice.add(new Option("画布连接 · "+link.title,link.kind));
    add(box,"strong",link.port+(link.end==="in"?" 入口":" 出口")+" · 由主画布提供 · "+link.title);
    describe(box,link.other);
    add(box,"p",link.reason||"双击主画布上的边界模块修改，断线后恢复原独立条件。");
    box.studioNode=()=>link.other;
}
export function requireComplete(g){
    for(const n of g.nodes)if(bc(n)){
        for(const port of bc(n).ports)if(!others(g,{node:n.id,port}).length)throw Error(n.id+"."+port+" 未连接");
    }
}

// A 0D RCR with a fixed downstream pressure has a single-port 1D
// equivalent. Reject every other external circuit in standalone mode.
export function isVesselStudy(g){
    const by=id=>g.nodes.find(n=>n.id===id);
    const peers=(n,port)=>others(g,{node:n.id,port});
    const terminal=n=>{
        const upstream=peers(n,"in"),downstream=peers(n,"out");
        return n.type==="RCR"&&upstream.length===1&&vessel(by(upstream[0].node))&&
            (downstream.length===0||downstream.length===1&&reference(by(downstream[0].node))!==undefined);
    };
    return g.nodes.every(n=>{
        if(vessel(n)||bc(n)||terminal(n))return true;
        if(n.type!=="Pressure"&&n.type!=="Ground")return false;
        const ports=peers(n,"p");
        return ports.length>0&&ports.every(p=>vessel(by(p.node))||p.port==="out"&&terminal(by(p.node)));
    });
}

// Compile passive single-port resistance / Windkessel loads with their own
// reference reservoirs. Keep the editable canvas and its SI inputs intact.
export function coupledGraph(graph){
    if(!hasBoundaries(graph))return graph;
    requireComplete(graph);
    const g=structuredClone(graph),names=new Set(g.nodes.map(n=>n.id));
    for(const n of g.nodes.filter(bc)){
        const kind=bc(n).kind,p=n.params;
        if(!["R","RCR"].includes(kind))throw Error(n.id+" 需在 1D 边界与试算中运行，当前耦合求解器尚不支持此类独立边界。");
        let i=0,id;
        do{id="Reference"+(++i);}while(names.has(id));names.add(id);
        for(const {a,b} of g.edges)for(const end of [a,b])if(end.node===n.id)end.port="in";
        g.nodes.push({id,type:"Pressure",params:{P:p.Pout/mm},x:n.x,y:n.y});
        g.edges.push({a:{node:n.id,port:"out"},b:{node:id,port:"p"}});
        n.type=kind;
        const factor=mm*1e6;
        if(kind==="R")n.params={R:p.R/factor,K:0};
        else{
            const pc=p.Pout+(p.Pa0-p.Pout)*p.Rd/(p.Rp+p.Rd);
            n.params={Rp:p.Rp/factor,Rd:p.Rd/factor,C:p.C*factor,V0:0,Pext:0,Vinit:pc*p.C*1e6};
        }
    }
    return g;
}
