// Lower imposed references and current sources without adding artificial
// resistors. A C.p port carries fluid. C.ref supplies the exterior pressure.
import {zeroDriver} from "./boundary_editor.js";
const refTypes=new Set(["Pressure","BC_pressure","Ground"]);
const ref=p=>p.port==="ref";
const isFlow=n=>n.type==="BC_flow";
export function checkZeroPort(g,a,b){
    const get=p=>g.nodes.find(n=>n.id===p.node);
    const occupied=(p,fn=()=>true)=>g.edges.some(e=>[e.a,e.b].some(x=>
        x.node===p.node&&x.port===p.port&&fn(get(x===e.a?e.b:e.a))));
    if(ref(a)||ref(b)){
        const [p,q]=ref(a)?[a,b]:[b,a];
        if(get(p).type!=="C"||q.port!=="p"||!refTypes.has(get(q).type))
            throw Error("C.ref 接地或接压力边界。血流支路请接 C.p");
        if(occupied(p))throw Error("该顺应性已有参考压力");
        if(occupied(q,n=>n.type.endsWith("1D")))throw Error("请分别设置 0D 与 1D 的边界");
        return true;
    }
    const [p,q]=["BC_flow","BC_pressure","Ground"].includes(get(a).type)?[a,b]:[b,a];
    const n=get(p),m=get(q);
    if(q.port!=="p"||!["BC_flow","BC_pressure","Ground"].includes(n.type))return false;
    if(m.type==="C"&&!isFlow(n))throw Error("压力参考请接 C.ref。要向 C.p 供压，请通过阻力或阀门连接");
    if(m.type==="Junction"||m.type==="C"){
        if(occupied(q,v=>["BC_flow","BC_pressure","Ground"].includes(v.type)))
            throw Error("该节点已有压力或流量源");
        if(isFlow(n)&&occupied(p))throw Error("直连节点的流量源只能注入一个节点");
        if(occupied(p,v=>v.type.endsWith("1D")))throw Error("请分别设置 0D 与 1D 的边界");
        return true;
    }
    return false;
}
const series=(n,hr,kind)=>{
    const pressure=kind==="reference",field=pressure?"P":"Qsource";
    const m=zeroDriver({name:n.id,type:pressure?"Pressure":"Junction"},n.params,hr);
    return {kind,samples:m.studioBoundary?.samples??[[0,m[field]],[60/hr,m[field]]]};
};
export function lowerPorts(g,mixed=false){
    const graph=structuredClone(g),by=new Map(graph.nodes.map(n=>[n.id,n]));
    const removed=new Set(),alias=new Map(),drivers=new Map();
    const drop=new Set();
    for(const edge of graph.edges){
        for(const [a,b] of [[edge.a,edge.b],[edge.b,edge.a]]){
            const n=by.get(a.node),m=by.get(b.node);
            if(a.port==="ref"){
                if(n.type!=="C"||!refTypes.has(m.type))throw Error("无效的 C.ref 连接");
                if(m.type!=="Ground"){
                    if(mixed){
                        const p=m.type==="Pressure"?m.params.P:zeroDriver({type:"Pressure"},m.params,g.settings.hr).P;
                        if(m.type==="BC_pressure"&&!Object.hasOwn(m.params,"constant"))throw Error("耦合 C.ref 仅支持恒定参考压力");
                        n.params.Pext=(n.params.Pext??0)+p;
                    }else{
                        const T=60/g.settings.hr;
                        const value=m.type==="Pressure"?{kind:"reference",samples:[[0,m.params.P],[T,m.params.P]]}:
                            series(m,g.settings.hr,"reference");
                        drivers.set(n.id,{...drivers.get(n.id),studioReference:value});
                    }
                }
                drop.add(edge);removed.add(m.id);
            }else if(a.port==="p"&&b.port==="p"&&n.type==="C"&&isFlow(m)){
                if(mixed)throw Error("耦合求解尚不支持直接注入流量");
                drivers.set(n.id,{...drivers.get(n.id),studioInjection:series(m,g.settings.hr,"injection")});
                drop.add(edge);removed.add(m.id);
            }else if(a.port==="p"&&b.port==="p"&&n.type==="Junction"&&(isFlow(m)||refTypes.has(m.type))){
                alias.set(n.id,m.id);drop.add(edge);removed.add(n.id);
            }
        }
    }
    graph.edges=graph.edges.filter(e=>!drop.has(e));
    for(const {a,b} of graph.edges)for(const p of [a,b]){
        if(alias.has(p.node))p.node=alias.get(p.node);
        removed.delete(p.node);
    }
    for(const e of drop)for(const p of [e.a,e.b]){
        if(isFlow(by.get(p.node))&&!removed.has(p.node)&&!alias.has(e.a.node)&&!alias.has(e.b.node))
            throw Error("直连 C.p 的流量边界不能同时驱动其他支路");
    }
    graph.nodes=graph.nodes.filter(n=>!removed.has(n.id));
    for(const n of graph.nodes)if(n.type==="Ground"){n.type="Pressure";n.params={P:0};}
    return {graph,drivers};
}
