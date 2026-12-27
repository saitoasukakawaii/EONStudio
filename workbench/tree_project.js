// A 1D trial has its own boundary conditions. The coupled compiler must
// never receive the trial's prescribed waves, downstream loads or layout.
import {units,methods} from "./boundary.js";
import {terminalList} from "./tree_model.js";
import {boundaries,outlets} from "./outlets.js";
import {inflows,pressures,treeDefaults} from "./tree_data.js";

export const drafts=new WeakMap();
export function carryTrials(before,after){
    if(drafts.has(before))drafts.set(after,drafts.get(before));
    for(const next of after.nodes)if(next.type==="Network1D"){
        const old=before.nodes.find(n=>n.type===next.type&&n.id===next.id);
        if(old&&drafts.has(old))drafts.set(next,drafts.get(old));
    }
    return after;
}
const format="eon-1d-workspace";
export function saveTreeWorkspace(workspace,graph){
    const trials=[];
    function add(key,id){
        const draft=drafts.get(key);
        if(!draft)return;
        const {maxDt,duration,steps,states,layout}=draft;
        trials.push({id,maxDt,duration,steps,layout,states:Array.from(states)});
    }
    add(graph,null);
    for(const node of graph.nodes)if(node.type==="Network1D")add(node,node.id);
    const data=JSON.stringify({format,version:1,workspace,trials},(key,value)=>{
        if(typeof value==="number"&&!Number.isFinite(value))throw Error("请先修正试算参数中的无效数字");
        return value;
    });
    if(new Blob([data]).size>1048576)throw Error("1D 工作台超过 1 MiB，请减少波形采样点");
    return data;
}
export function loadTreeWorkspace(doc,restore,asTree,catalog){
    if(doc?.format!==format)return restore(doc);
    if(doc.version!==1||!Array.isArray(doc.trials))throw Error("未知的 1D 工作台版本");
    const result=restore(doc.workspace),graph=result.graph;
    const entries=new Map();
    for(const trial of doc.trials){
        const {id,states,duration,steps,maxDt,layout}=trial;
        const key=id===null?graph:graph.nodes.find(n=>n.id===id&&n.type==="Network1D");
        if(!key||entries.has(key)||!Array.isArray(states)||!states.every(a=>Array.isArray(a)&&a.length===2&&typeof a[0]==="string"))
            throw Error("1D 试算与工程标识不匹配");
        const node=id===null?asTree(graph,catalog):key;
        const ports=terminalList(node,graph.settings,catalog);
        const map=new Map(states);
        if(map.size!==states.length||!(+duration>0&&+duration<=60&&Number.isInteger(+steps)&&+steps>=1&&+steps<=10000)||
            (maxDt!==""&&!(Number.isFinite(+maxDt)&&+maxDt>0)))throw Error("无效的试算时间或重复的端口");
        for(const p of ports){
            const s=map.get(p.key);
            if(!s||Object.hasOwn(s,"constant")&&!Number.isFinite(s.constant)||(s.repeat!==undefined&&typeof s.repeat!=="boolean")||typeof s.text!=="string"||!Object.hasOwn(units,s.unit)||!Object.hasOwn(methods,s.method)||
               !Number.isInteger(s.harmonics)||s.harmonics<1||s.harmonics>32)
                throw Error("无法恢复 "+p.label+" 的端口条件");
        }
        boundaries(ports,map,()=>null);
        entries.set(key,{states:new Map(ports.map(p=>[p.key,map.get(p.key)])),duration,steps,maxDt,layout,focus:trial.focus});
    }
    for(const [key,value] of entries)drafts.set(key,value);
    return result;
}

// The preset is a private, editable trial. Only the copied graph node owns it.
// Keep user-edited conditions and canvas links out of the shared catalog.
export function presetFor(node){
    const type=node.id.split("_")[0];
    if(!Object.hasOwn(treeDefaults,type))return;
    const spec=treeDefaults[type];
    if(node.params.config.network.some(v=>v.inlet&&v.label===spec.inlet))return spec;
}
function terminalLoad(v,law,rho){
    const {kind,total,...values}=law;
    const params={...outlets[kind].defaults,...values};
    if(kind==="singleTree"){
        params.root=v.Rd;
        params.Pa0=v.Pd;
    }else if(kind==="RCR"){
        params.Pa0=v.Pd;
        if(total!==undefined){
            // Same split rule as initialWK3, evaluated with the workbench wall.
            const beta=v.E*v.h0/((1-.5**2)*v.Rd);
            const c=Math.sqrt(Math.abs(beta-v.Pd)/(2*rho));
            params.Rp=Math.min(.9*total,rho*c/(Math.PI*v.Rd**2));
            params.Rd=total-params.Rp;
        }
    }
    return {kind,params};
}
export function presetTrial(node,spec,rho){
    const {unit,wave,inlet,period:duration}=spec;
    const rows=(unit==="Pa"?pressures:inflows)[wave];
    const states=new Map();
    for(const v of node.params.config.network){
        if(v.inlet){
            if(v.label!==inlet)throw Error("未找到预设入口 "+v.label);
            states.set(v.label+".in",{unit,method:"linear",harmonics:1,repeat:true,
                text:"time_s,value\n"+rows.map(pair=>pair.join(",")).join("\n")});
        }
        if(!v.outletType)continue;
        const law=spec.outlets[v.label];
        if(!law)throw Error("未找到预设出口 "+v.label);
        const load=terminalLoad(v,law,rho);
        let base=v.Pd;
        if(spec.sstReference && law.kind==="singleTree"){
            // Convert the legacy SST pressure datum only at import. Saved
            // trials and edited Pout values are already in the solver frame.
            base=v.Pext+v.Pd;
            load.params.Pa0=base;
            load.params.Pout+=base;
        }
        states.set(v.label+".out",{unit:"Pa",method:"linear",harmonics:1,auto:true,
            text:"time_s,value\n0,"+base+"\n"+duration+","+base,load});
    }
    if(states.size!==1+Object.keys(spec.outlets).length||!states.has(inlet+".in"))
        throw Error("已修改端口，无法匹配原动脉树边界");
    return {states,duration,steps:200,maxDt:"",focus:inlet+".in"};
}
function presetSettings(spec){
    return {...spec.blood,cfl:spec.cfl,hr:60/spec.period};
}
export function treeExample(node){
    const spec=presetFor(node),settings=presetSettings(spec);
    const trial=presetTrial(node,spec,settings.rho);
    return {format,version:1,workspace:{version:2,nodes:[node],edges:[],settings},
        trials:[{id:node.id,...trial,states:[...trial.states]}]};
}
export function addTree(graph,node,restore){
    const spec=presetFor(node);
    const settings=spec&&!graph.nodes.length?{...graph.settings,...presetSettings(spec)}:graph.settings;
    const next=carryTrials(graph,restore({...graph,settings,nodes:[...graph.nodes,node]}));
    if(spec){
        const added=next.nodes.find(n=>n.id===node.id);
        drafts.set(added,presetTrial(added,spec,settings.rho));
    }
    return next;
}
// Legacy topologies may have no local trial. Match physical port names before
// using a packaged preset. Never replace a saved or manually edited condition.
function startingTrial(node,settings){
    const current=drafts.get(node);
    if(current)return current;
    const spec=presetFor(node);
    if(!spec)return;
    const ports=node.params.config.network.filter(v=>v.outletType);
    if(ports.length===Object.keys(spec.outlets).length&&ports.every(v=>Object.hasOwn(spec.outlets,v.label))&&
        node.params.config.network.filter(v=>v.inlet).length===1)return presetTrial(node,spec,settings.rho);
}
export function editorTrial(node,key,settings){
    if(!key.nodes)return startingTrial(node,settings);
    const current=drafts.get(key);
    let result=current&&{...current,states:new Map(current.states)};
    // Preserve still-external module conditions on a connected 1D canvas.
    for(const part of key.nodes){
        if(part.type!=="Network1D")continue;
        const trial=startingTrial(part,settings);
        if(!trial)continue;
        const prefix=part.id+"__";
        for(const v of node.params.config.network){
            if(!v.label.startsWith(prefix))continue;
            for(const end of ["in","out"]){
                if(!(end==="in"?v.inlet:v.outletType))continue;
                const port=v.label+"."+end;
                const state=trial.states.get(port.slice(prefix.length));
                if(!state||result?.states.has(port))continue;
                result??={states:new Map(),duration:trial.duration,steps:trial.steps,maxDt:trial.maxDt};
                const copy=structuredClone(state);
                if(copy.load?.peer)copy.load.peer=prefix+copy.load.peer;
                result.states.set(port,copy);
            }
        }
    }
    return result;
}
export function presetLabel(spec){
    const count=Object.keys(spec.outlets).length;
    const kinds=[...new Set(Object.values(spec.outlets).map(s=>s.kind==="singleTree"?"小血管树":s.kind))];
    return (spec.unit==="Pa"?"压力":"流量")+" + "+count+" 个 "+kinds.join(" / ");
}

// Reconstruct one native sine period in the workbench's axial convention.
// The inlet's signed outflow is the negative of the displayed axial flow.
export function outletExample(kind,catalog){
    const {example:demo,defaults,paired}=outlets[kind];
    const {network,solver,blood,drivers,dt,steps}=demo;
    const duration=dt*steps,states=[];
    const nodes=network.map((v,i)=>{
        const type=v.vesselType==="vein"?"Vein1D":"Vessel1D";
        const params={...catalog[type].defaults};
        for(const key of Object.keys(params))if(Object.hasOwn(v,key))params[key]=v[key];
        for(const end of ["in","out"]){
            const n=end==="in"?v.sn:v.tn;
            const driver=drivers.find(d=>d.node===n);
            const p=params.Pinit??params.Pd;
            const state={unit:"Pa",method:"linear",harmonics:1,auto:true,text:"0,"+p+"\n"+duration+","+p};
            if(driver){
                state.auto=false;state.method="fourier";state.unit="m³/s";
                const sign=end==="in"?-1:1;
                state.text=Array.from({length:33},(_,j)=>{
                    const y=sign*(driver.mean+driver.amplitude*Math.sin(2*Math.PI*j/32));
                    return solver.Period*j/32+","+y;
                }).join("\n");
            }else if(i===0&&end==="out"){
                state.load={kind,params:structuredClone(defaults)};
                if(paired)state.load.peer=network[1].label+".in";
            }
            states.push([v.label+"."+end,state]);
        }
        return {id:v.label,type,params,x:80+i*340,y:130};
    });
    const settings={rho:blood.rho,mu:blood.mu,cfl:solver.Ccfl,hr:60/solver.Period,duration_s:duration};
    return {format,version:1,workspace:{version:2,nodes,edges:[],settings},
        trials:[{id:null,duration,steps,maxDt:dt,states,focus:network[0].label+".out"}]};
}


// The history serializer stores JSON. Preserve the port-state map explicitly.
export function trialSnapshot(graph){
    const saved=[];
    for(const node of [graph,...graph.nodes]){
        const draft=drafts.get(node);
        if(draft)saved.push([node.id??null,{...draft,states:[...draft.states]}]);
    }
    return saved;
}
export function restoreTrials(graph,list){
    for(const [id,trial] of list??[]){
        const node=id===null?graph:graph.nodes.find(n=>n.id===id);
        if(node)drafts.set(node,{...trial,states:new Map(trial.states)});
    }
}
