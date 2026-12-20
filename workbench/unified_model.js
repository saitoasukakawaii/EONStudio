// The canvas is the single source of nodes, physical ports and settings.
// Adapters below build disposable solver input without changing the scene.
import {layout as layoutZero} from "./layout.js";
import {schema} from "./reflected.js";
import {makeModule,toConfig,fromConfig,isStorage} from "./model.js";
import {slots,mechanical} from "./channels.js";
import {labels} from "./icons.js";
import {zeroFields} from "./parameter_model.js";
import {bc,isVesselStudy,vesselGraph,requireComplete,coupledGraph} from "./canvas_boundary.js";
import {zeroDriver,scalar,checkState} from "./boundary_editor.js";
import {units} from "./boundary.js";
import {lowerPorts} from "./zero_ports.js";

export const solverNames={zero:"0D 集总",tree:"1D 血管网络",mixed:"0D–1D 耦合"};
const combined=t=>["RC","RCL","RLC"].includes(t);
const fixed=n=>n.type==="BC_pressure"&&Object.hasOwn(n.params,"constant");
export const extra=t=>t!=="Ground"&&!Object.hasOwn(schema.mixed,t)&&!t.startsWith("BC_");
const own=(o,k)=>Object.hasOwn(o,k);
const plain=o=>o&&typeof o==="object"&&!Array.isArray(o);
const signal=n=>["BC_pressure","BC_flow"].includes(n.type);

export function glyphFor(type){
    if(type==="Ground")return "Pressure";
    if(type.startsWith("BC_")){
        const kind=type.slice(3);
        return ({pressure:"Pressure",flow:"Junction",velocity:"Vessel1D",R:"R",RC:"C",RCR:"RCR",
            singleTree:"Network1D",pairedTree:"Network1D",reflection:"TaperedVessel1D"})[kind]??"RCR";
    }
    if(["Orifice","MynardValve","Leaflet"].includes(type))return "Valve";
    if(["Heart","Diaphragm","MynardHeart"].includes(type))return "Chamber";
    if(["RC","RCL","RLC","CoronaryLayer","Bed"].includes(type))return "RCR";
    return type;
}
export function solverFields(type,values){
    return type==="Chamber"||extra(type)?zeroFields({type,...values}):schema.mixed[type]?.fields??{};
}

export function installZero(catalog){
    catalog.C.ports=["p","ref"];
    catalog.Ground={title:"接地 · 0 mmHg",dimension:"0d",ports:["p"],defaults:{},fields:{}};
    // The mixed compiler supports two activation laws. The 0D parser has
    // additional branches, each with its own reflected fields and defaults.
    const chamber=catalog.Chamber;
    chamber.validate=p=>{
        const activation=p?.activation??chamber.defaults.activation;
        const fields=zeroFields({type:"Chamber",activation});
        if(!Object.keys(fields).length||!plain(p)||Object.entries(p).some(([k,v])=>
            k!=="activation"&&(!own(fields,k)||fields[k].type==="text"||!Number.isFinite(v))))
            throw Error("无效的心腔激活函数或参数");
        return activation.startsWith("liang_")?{...chamber.defaults,...p}:structuredClone(p);
    };
    for(const type of new Set(Object.keys(schema.zero).map(t=>t.split("/")[0]))){
        if(own(catalog,type))continue;
        const {name,type:_,from,...defaults}=makeModule(type);
        const ports=mechanical(type)?slots(type):combined(type)?["p","out"]:["in","out"];
        catalog[type]={dimension:"0d",title:labels[type]??type,ports,defaults,fields:zeroFields({type,...defaults}),
            validate(p){
                const fields=zeroFields({type,...p});
                if(!plain(p)||Object.entries(p).some(([k,v])=>!own(fields,k)||
                    (fields[k].type==="text"?typeof v!=="string":!Number.isFinite(v))||["type","name","to","from",...slots(type)].includes(k)))
                    throw Error(type+" 参数无效");
                return structuredClone(p);
            }};
    }
}

export function route(g,pick="auto"){
    const vessels=vesselGraph(g).nodes.length;
    const terminal=g.nodes.some(n=>bc(n)&&!signal(n));
    const hasCircuit=g.nodes.some(n=>!bc(n)&&!n.type.endsWith("1D"));
    const detected=!g.nodes.length?"":!vessels?(terminal?"tree":"zero"):isVesselStudy(g)?"tree":"mixed";
    const selected=pick==="auto"?detected:pick;
    let issue="";
    if(!g.nodes.length)issue="从左侧添加模块，或载入算例";
    else if(selected==="zero"&&(vessels||terminal))issue="0D 不能接收血管、速度或 1D 末端负载";
    else if(selected==="tree"&&!vessels)issue="请添加 1D 血管或血管树";
    else if(selected==="tree"&&!isVesselStudy(g))issue="存在独立 0D 回路或未接全的末端，1D 不能省略这些元件";
    else if(selected==="mixed"&&(!vessels||!hasCircuit))issue="耦合求解需要 1D 血管和 0D 回路";
    else if(selected==="mixed"){
        const unsupported=g.nodes.find(n=>extra(n.type)||n.type==="Chamber"&&!n.params.activation?.startsWith("liang_")||n.type==="BC_flow"||n.type==="BC_velocity"||
            n.type==="BC_pressure"&&!fixed(n)||bc(n)&&!signal(n)&&!["BC_R","BC_RCR"].includes(n.type));
        if(unsupported)issue=unsupported.id+" 尚无对应的原生耦合接口，请检查连线或选择兼容的求解器";
        else if(!g.edges.some(({a,b})=>[a,b].filter(e=>g.nodes.find(n=>n.id===e.node)?.type.endsWith("1D")).length===1))
            issue="请连接 0D 与 1D 的物理端口";
    }
    if(!issue&&selected==="tree"){
        const incomplete=g.nodes.find(n=>n.type==="RCR"&&!g.edges.some(({a,b})=>
            [a,b].some(e=>e.node===n.id&&e.port==="out")));
        if(incomplete)issue=incomplete.id+".out 需连接下游参考压力";
    }
    const reason=!detected?"等待模型":detected==="zero"?"仅含集总元件和边界":
        detected==="tree"?"血管与独立端口条件":"含 1D 血管及外部集总回路";
    return {detected,selected,issue,reason};
}
export function assertRoute(g,pick){
    const r=route(g,pick);
    if(r.issue)throw Error(r.issue);
    requireComplete(g);
    return r.selected;
}

export function nativeCoupling(g){
    assertRoute(g,"mixed");
    const {graph}=lowerPorts(g,true);
    for(const n of graph.nodes){
        if(fixed(n)){
            n.params={P:n.params.constant*units[n.params.unit][1]/units.mmHg[1]};
            n.type="Pressure";
        }
    }
    return coupledGraph(graph);
}

function zeroModule(n,hr){
    if(signal(n))return zeroDriver({type:n.type==="BC_pressure"?"Pressure":"Junction",name:n.id},n.params,hr);
    if(n.type==="Junction")return {type:"Junction",name:n.id};
    if(n.type==="Pressure")return {type:"Pressure",name:n.id,P:n.params.P};
    const data={type:n.type,name:n.id,...n.params};
    if(combined(n.type))data.from=n.id;
    return data;
}
export function zeroConfig(source,options={}){
    assertRoute(source,"zero");
    const {graph:g,drivers}=lowerPorts(source);
    const settings={...options,hr:g.settings.hr,integrator:g.settings.integrator};
    for(const k of Object.keys(schema.global))if(own(g.settings,k))settings[k]=g.settings[k];
    const nodes=g.nodes.map((n,i)=>({id:i+1,data:zeroModule(n,settings.hr)}));
    const by=new Map(g.nodes.map((n,i)=>[n.id,nodes[i]]));
    const edges=g.edges.map(({a,b})=>{
        function directed(x,y){
            const left=by.get(x.node),right=by.get(y.node),l=left.data.type,r=right.data.type;
            if(mechanical(r)){
                const j=slots(r).indexOf(y.port);
                if(j>=0&&l==="Chamber"&&x.port==="p")return {from:left.id,to:right.id,port:j+1};
            }else if((x.port==="p"&&isStorage(l)&&y.port==="in")||
                (x.port==="out"&&y.port==="p"&&isStorage(r)))return {from:left.id,to:right.id,port:1};
        }
        const link=directed(a,b)??directed(b,a);
        if(!link)throw Error(a.node+"."+a.port+" ↔ "+b.node+"."+b.port+" 之间需要压力节点或阻力支路");
        return link;
    });
    const cfg=toConfig({nodes,edges,settings});
    for(const m of cfg.modules)if(drivers.has(m.name))Object.assign(m,drivers.get(m.name));
    return cfg;
}

// Read native 0D JSON or the earlier .eon canvas. Reject unsupported feedback
// rather than calculating a different open-loop network.
export function importZero(doc){
    const z=doc.version===1?doc.graph:fromConfig(doc);
    if(!plain(z.settings)||!Array.isArray(z.nodes)||!Array.isArray(z.edges)||z.feedback?.length)
        throw Error("请在兼容编辑器中检查旧工程的反馈控制器或工程结构");
    if(doc.version===1&&Object.keys(z).some(k=>!["settings","nodes","edges","feedback"].includes(k)))
        throw Error("旧工程包含未知数据，请先检查文件格式");
    const {hr=75,integrator="backward_euler",...zero}=z.settings;
    const settings={hr,integrator};
    for(const k of Object.keys(schema.shared))if(own(zero,k)){settings[k]=zero[k];delete zero[k];}
    if(doc.version!==1)layoutZero(z);
    const ids=new Map(),used=new Set();
    const nodes=z.nodes.map(({id:source,data,x,y},i)=>{
        const {name,type,studioBoundary,from,...params}=data;
        if(ids.has(source)||typeof name!=="string")throw Error("0D 工程标识不正确");
        let id=name.replace(/[^A-Za-z0-9_]/g,"_").slice(0,55);
        if(!/^[A-Za-z]/.test(id)||id.startsWith("EON_"))id="Z"+id;
        while(used.has(id))id+="_"+i;
        ids.set(source,id);used.add(id);
        const at={id,x:doc.version===1?Math.max(8,x):30+x,y:doc.version===1?Math.max(8,y):40+y};
        if(type==="Pressure"||type==="Junction"&&(studioBoundary||params.Qsource)){
            const kind=type==="Pressure"?"pressure":"flow";
            const input=studioBoundary?.input??(studioBoundary?
                {unit:type==="Pressure"?"mmHg":"mL/s",method:"linear",harmonics:1,repeat:true,
                    text:studioBoundary.samples.map(p=>p.join(",")).join("\n")}:
                scalar(kind,type==="Pressure"?params.P:params.Qsource));
            if(studioBoundary&&studioBoundary.kind!==kind)throw Error("0D 边界的物理量不匹配");
            return {...at,type:"BC_"+kind,params:checkState(kind,input)};
        }
        if(type==="Junction")delete params.Qsource;
        if(!own(schema.zero,type+(type==="Chamber"?"/"+params.activation:"")))throw Error("未知 0D 模块 "+type);
        return {...at,type,params};
    });
    const originals=new Map(z.nodes.map(n=>[n.id,n.data]));
    const edges=z.edges.map(({from,to,port})=>{
        const l=originals.get(from).type,r=originals.get(to).type;
        return {a:{node:ids.get(from),port:isStorage(l)&&(!combined(l)||r==="CoronaryLayer")?"p":"out"},
            b:{node:ids.get(to),port:mechanical(r)?slots(r)[port-1]:isStorage(r)?"p":"in"}};
    });
    return {graph:{version:2,nodes,edges,settings},zero};
}

export function zeroDemo(){
    return {hr:60,steps_per_cycle:200,max_cycles:6,modules:[
        {type:"Pressure",name:"Source",P:90},{type:"R",name:"R1",R:1,from:"Source",to:"Sink"},
        {type:"Pressure",name:"Sink",P:5}]};
}
