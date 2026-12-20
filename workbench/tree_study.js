import {outlets} from "./outlets.js";
import {popout} from "./popout.js";
import {bloodFields,mixedFields,vesselKind} from "./parameter_model.js";
import {candidate,parameters} from "./zero_math.js";

export function treeModel(body,id){
    const modules=body.config.network.map(v=>{
        const type=vesselKind(v);
        return {name:v.label,type,...Object.fromEntries(Object.keys(mixedFields(type))
            .filter(k=>Object.hasOwn(v,k)).map(k=>[k,v[k]]))};
    });
    for(const [port,w] of (body.waves??[]).entries()){
        if(!Object.hasOwn(outlets,w.kind))continue;
        const v=body.config.network.find(v=>v.tn===w.node);
        const name=v.label+"."+w.kind;
        const {sections,...values}=w.params;
        modules.push({type:w.kind,name,loadField:"fields",port,...values});
        sections?.forEach((s,j)=>modules.push({type:w.kind,name:name+".支路"+(j+1),loadField:"section",port,j,...s}));
    }
    return {title:id,dimension:"1d",body,...body.config.blood,modules};
}
function materialize(model){
    const body=structuredClone(model.body);
    for(const k of Object.keys(bloodFields))if(Object.hasOwn(model,k))body.config.blood[k]=model[k];
    model.modules.forEach(({type,name,loadField,port,j,...params},i)=>{
        if(loadField){
            const w=body.waves[port];
            if(w.kind!==type)throw Error("负载端口已变化");
            Object.assign(loadField==="section"?w.params.sections[j]:w.params,params);
            return;
        }
        const v=body.config.network[i],fields=mixedFields(vesselKind(v));
        if(name!==v.label||type!==vesselKind(v)||Object.keys(params).some(k=>!Object.hasOwn(fields,k)))
            throw Error("血管标识或参数已变化");
        Object.assign(v,params);
    });
    return body;
}

export function portSeries(csv){
    const [head,...data]=csv.trim().split(/\r?\n/),keys=head.split(",");
    const channels=keys.slice(3),series={phase_s:[]};
    for(const k of channels)series[k]=[];
    for(const line of data){
        const row=line.split(",").map(Number);
        if(row.length!==keys.length||!row.every(Number.isFinite))throw Error("端口数据无效");
        series.phase_s.push((row[0]+row[1])/2);
        channels.forEach((k,i)=>series[k].push(row[i+3]));
    }
    return {channels,series};
}
export function openTreeStudy(mode,id,post,read,write){
    const snapshot=()=>treeModel(read(),id);
    const current=config=>{
        try{return JSON.stringify(read())===JSON.stringify(config.body);}catch{return false;}
    };
    popout(mode,()=>({
        dimension:"1d",read:snapshot,current,
        async solve(model){
            const {csv}=await post("/api/multiscale/tree-wave",materialize(model));
            return portSeries(csv);
        },
        commit(config,selected,x){
            if(!current(config))throw Error("当前草稿已变化，请重新读取");
            const fields=parameters(config);
            const checked=selected.map(p=>{
                const q=fields.find(f=>f.index===p.index&&f.key===p.key);
                if(!q)throw Error("所选血管参数已失效");
                return {...q,low:p.low,high:p.high};
            });
            const {config:cfg,waves}=materialize(candidate(config,checked,x));
            write(cfg.network,cfg.blood,waves);
        }
    }));
}