import {schema} from "./reflected.js";

export function zeroFields(m){
    const name=m.type+(m.type==="Chamber"?"/"+m.activation:"");
    return Object.hasOwn(schema.zero,name)?schema.zero[name]:{};
}
export const vesselKind=v=>v.vesselType==="vein"?"Vein1D":"Rp" in v||"Rd" in v?"TaperedVessel1D":"Vessel1D";
export const activations=Object.keys(schema.zero).filter(k=>k.startsWith("Chamber/")).map(k=>k.split("/")[1]);
export const globalFields=schema.global,bloodFields=schema.blood;
export const mixedFields=kind=>kind==="@global"?schema.shared:schema.mixed[kind]?.fields??{};
export function validValue(spec,x){
    if(!spec||!Number.isFinite(x)||spec.type==="text")return false;
    if(x<spec.min||x>spec.max)return false;
    if(spec.type==="integer"&&(!Number.isInteger(x)||x<2||x>4000))return false;
    return spec.domain==="positive"?x>0:spec.domain==="nonnegative"?x>=0:true;
}
export function rangeFor({initial,spec},fraction=.3){
    const d=Math.abs(initial)*fraction||1;
    const lower=Number((initial-d).toPrecision(14)),upper=Number((initial+d).toPrecision(14));
    return [Math.max(lower,spec?.min??(spec?.domain==="nonnegative"?0:-Infinity)),Math.min(upper,spec?.max??Infinity)];
}

export function physicalFields(record,fields){
    const entries=[];
    for(const [key,spec] of Object.entries(fields)){
        if(spec.type==="text")continue;
        const implicit=!Object.hasOwn(record,key);
        const initial=implicit&&spec.optional?spec.default:record[key];
        if(Number.isFinite(initial))entries.push({key,spec,implicit,initial});
    }
    return entries;
}

export function bindAssistant(zero,settings=()=>({})){
    window.studioInputs=(node,values)=>{
        const boundary=node.type?.startsWith("BC_");
        const kind=boundary?node.type.slice(3):node.type;
        if(boundary&&!Object.hasOwn(schema.outlets,kind))return Object.hasOwn(values,"constant")?
            [{key:kind,value:values.constant,unit:values.unit,editable:false}]:[];
        if(!zero&&(boundary||!node.id)&&Object.hasOwn(schema.outlets,kind)){
            const model=schema.outlets[kind];
            const describe=(data,defs,prefix="")=>physicalFields(data,defs).map(({key,spec,initial})=>({
                key:prefix+key,value:initial,unit:spec.unit,domain:spec.domain,study:spec.study,editable:false
            }));
            return [...describe(values,model.fields),...(values.sections??[]).flatMap((s,i)=>describe(s,model.section,"支路"+(i+1)+"."))];
        }
        const kind0=!zero&&!values.sn&&(node.type==="Chamber"||!Object.hasOwn(schema.mixed,node.type));
        const specs=zero?zeroFields(node):kind0?zeroFields({type:node.type,...values}):
            mixedFields(node.type==="Network1D"||values.sn?vesselKind(values):node.type);
        const local=physicalFields(values,specs).map(({key,spec,initial,implicit})=>({
            key,value:initial,implicit,type:spec.type,domain:spec.domain,unit:spec.unit,study:spec.study
        }));
        return local.concat(physicalFields(settings(),zero?schema.global:schema.shared).map(({key,spec,initial})=>({
            key:"全局."+key,value:initial,unit:spec.unit,editable:false,study:spec.study
        })));
    };
}
