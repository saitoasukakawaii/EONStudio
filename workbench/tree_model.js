import {arteries55} from "./arteries55.js";
import {trees,treeDefaults} from "./tree_data.js";
import {inspectNetwork} from "./network_editor.js";

// External ports follow vessel ends. Keep the user's node numbers so wires,
// exported configurations and the native CSV all use the same names.
// Imported networks may repeat the global material properties. Preserve
// missing entries so opening the editor does not expand an existing project.
export function withBlood(graph,blood={}){
    const result=structuredClone(graph);
    for(const [key,value] of Object.entries(blood)){
        if(result.settings[key]===value)continue;
        result.settings[key]=value;
        for(const n of result.nodes){
            const material=n.type==="Network1D"&&n.params.config.blood;
            if(material&&Object.hasOwn(material,key))material[key]=value;
        }
    }
    return result;
}
export function rebuildTree(node,settings,catalog,allowPaired=false){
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
    if(!allowPaired&&reached.size!==adjacent.size)throw Error("存在未连接的血管，请检查起点与终点。");
    return next;
}
export const modules={
    Tree55:"55 段动脉树",Branch:"分叉 · 1 进 2 出",Merge:"汇聚 · 2 进 1 出",CustomNM:"自定义节点 · N 进 M 出",
    Matthys37:"Matthys · 37 段",ADAN77:"ADAN · 77 段",Willis33:"Willis 环 · 33 段",
    ADAN17:"ADAN · 17 段",JCJ9:"JCJ · 9 段",JCJ58:"JCJ · 58 段",Wrist7:"腕部 · 7 段",Arm5:"上肢 · 5 段"
};
export function treeNote(id){
    const type=id.split("_")[0];
    if(["Branch","Merge","CustomNM"].includes(type))
        return "各端口含可编辑的弹性血管。节点采用流量守恒与总压连续。Link 为有限长度连接段。";
    if(!Object.hasOwn(modules,type))return "";
    if(type==="JCJ58")return "保留原始结构树的外压与出口压力参考。工作台采用瞬态卷积，原算例采用周期卷积。";
    return (["Matthys37","ADAN77"].includes(type)?"原算例有 v11 周期性与守恒核验记录。":"")+
        "已预置独立试算边界，画布连接优先。采用可编辑弹性壁，未迁移原算例的外压、袖带协议和验证结论。";
}
export function arterialTree(id,x,y,settings,catalog,type="Tree55",junction){
    const data=type==="Tree55"?arteries55:trees[type];
    const wall=treeDefaults[type]?.wall;
    const network=junction??data.map(([label,sn,tn,L,Rp,Rd,E,h0,hR])=>{
        const r=(Rp+Rd)/2;
        const ratio=hR??(type.startsWith("ADAN")?.2802*Math.exp(-505.3*r)+.1324*Math.exp(-11.14*r):.1);
        return {...catalog.TaperedVessel1D.defaults,label,sn,tn,L,Rp,Rd,E:E??700000,
            h0:h0??r*ratio,...treeDefaults[type]?.sstReference,...wall?.[label],M:Math.max(type==="JCJ58"?4:8,Math.ceil(L/.005)),wellBalancedArtery:true};
    });
    return rebuildTree({id,x,y,type:"Network1D",params:{config:{
        network,solver:{couplingConservativeJunctions:true}
    }}},settings,catalog);
}
export function terminalList(node,settings,catalog){
    const {vessels,terminals}=inspectNetwork(node,settings,catalog);
    return [...terminals].map(([name,p])=>{
        const v=vessels.find(v=>v.id===p.node);
        return {name,key:v.label+"."+p.port,label:v.label,end:p.port,
            vein:v.kind==="Vein1D",baseline:v.params.Pinit??v.params.Pd};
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
export function replaceTree(graph,node,next,catalog,aliases=new Map()){
    const oldPorts=new Map(terminalList(node,graph.settings,catalog).map(p=>[p.name,p.key]));
    const names=new Map(terminalList(next,graph.settings,catalog).map(p=>[p.key,p.name]));
    function remap(p){
        if(p.node!==node.id)return p;
        const key=oldPorts.get(p.port),port=names.get(aliases.get(key)??key);
        if(!port)throw Error(p.port+" 已在画布连线，请先断开再改为内部节点。");
        return {...p,port};
    }
    return {...graph,nodes:graph.nodes.map(n=>n===node?next:n),
        edges:graph.edges.map(({a,b})=>({a:remap(a),b:remap(b)}))};
}
