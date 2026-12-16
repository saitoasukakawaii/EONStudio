import {arteries55} from "./arteries55.js";
import {inspectNetwork} from "./network_editor.js";

// External ports follow vessel ends. Keep the user's node numbers so wires,
// exported configurations and the native CSV all use the same names.
export function rebuildTree(node,settings,catalog){
    const next=structuredClone(node),network=next.params.config.network;
    const adjacent=new Map();
    for(const {sn,tn} of network){
        for(const [j,k] of [[sn,tn],[tn,sn]]){
            if(!adjacent.has(j))adjacent.set(j,[]);
            adjacent.get(j).push(k);
        }
    }
    for(const v of network){
        delete v.inlet;delete v.outletType;
        if(adjacent.get(v.sn).length===1)v.inlet="external";
        if(adjacent.get(v.tn).length===1)v.outletType="external";
    }
    inspectNetwork(next,settings,catalog);
    const reached=new Set([network[0].sn]);
    for(const j of reached)for(const k of adjacent.get(j))reached.add(k);
    if(reached.size!==adjacent.size)throw Error("存在未连接的血管，请检查起点与终点。");
    return next;
}
export function arterialTree(id,x,y,settings,catalog){
    const network=arteries55.map(([label,sn,tn,L,Rp,Rd])=>({
        ...catalog.TaperedVessel1D.defaults,label,sn,tn,L,Rp,Rd,
        h0:.05*(Rp+Rd),M:Math.max(8,Math.ceil(L/.005)),wellBalancedArtery:true
    }));
    return rebuildTree({id,x,y,type:"Network1D",params:{config:{
        network,solver:{couplingConservativeJunctions:true}
    }}},settings,catalog);
}
export function terminalList(node,settings,catalog){
    const {vessels,terminals}=inspectNetwork(node,settings,catalog);
    return [...terminals].map(([name,p])=>{
        const v=vessels.find(v=>v.id===p.node);
        return {name,key:v.label+"."+p.port,label:v.label,end:p.port,
            baseline:v.params.Pinit??v.params.Pd};
    });
}
export function labelPort(node,name,button,label){
    const number=Number(name.slice(1));
    const v=node.params.config.network.find(v=>v.sn===number||v.tn===number);
    const inlet=v.sn===number,side=inlet?"inlet":"outlet";
    button.classList.add(side);label.classList.add(side);
    const text=name+(inlet?" 入口 · ":" 出口 · ")+v.label;
    button.title=node.id+" · "+text;label.textContent=text;
}
export function replaceTree(graph,node,next,catalog){
    const oldPorts=new Map(terminalList(node,graph.settings,catalog).map(p=>[p.name,p.key]));
    const names=new Map(terminalList(next,graph.settings,catalog).map(p=>[p.key,p.name]));
    function remap(p){
        if(p.node!==node.id)return p;
        const port=names.get(oldPorts.get(p.port));
        if(!port)throw Error(p.port+" 已在画布连线，请先断开再改为内部节点。");
        return {...p,port};
    }
    return {...graph,nodes:graph.nodes.map(n=>n===node?next:n),
        edges:graph.edges.map(({a,b})=>({a:remap(a),b:remap(b)}))};
}
