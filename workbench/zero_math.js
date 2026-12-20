import {outlets} from "./outlets.js";
import {globalFields,bloodFields,mixedFields,zeroFields,physicalFields,validValue} from "./parameter_model.js";
// The native 0D solver supplies uniform samples of the last complete beat.
export function parameters(config,defaults=[]){
    const specs=config.dimension==="1d"?bloodFields:globalFields;
    const list=physicalFields(config,specs).filter(p=>p.spec.study).map(p=>({...p,name:"全局."+p.key}));
    config.modules.forEach((m,index)=>{
        const fields=m.loadField&&config.dimension==="1d"?outlets[m.type][m.loadField]:
            config.dimension==="1d"?mixedFields(m.type):zeroFields(m);
        for(const item of physicalFields(m,fields)){
            if(!item.spec.study)continue;
            if(item.implicit&&config.dimension!=="1d"&&!defaults[index]?.includes(item.key))continue;
            list.push({name:m.name+"."+item.key,type:m.type,index,loadField:m.loadField,...item});
        }
    });
    return list;
}

export function candidate(config,params,values){
    const copy=structuredClone(config);
    params.forEach(({index,key,initial,low,high,implicit},i)=>{
        const obj=index===undefined?copy:copy.modules[index];
        if((implicit?Object.hasOwn(obj,key):obj[key]!==initial)||!Number.isFinite(values[i])||values[i]<low||values[i]>high)
            throw Error("参数或边界与基线不符");
        if(params[i].spec&&!validValue(params[i].spec,values[i]))throw Error(key+" 取值超过求解器范围");
        if(!implicit||values[i]!==initial)obj[key]=values[i];
    });
    return copy;
}

export function parseWave(text){
    const lines=text.trim().split(/\r?\n/);
    if(/^time_s\s*,\s*value$/i.test(lines[0]))lines.shift();
    if(lines.length<2)throw Error("波形至少需要两个时刻");
    const times=[],values=[];
    for(const line of lines){
        const cells=line.split(",").map(s=>s.trim());
        if(cells.length!==2||cells.some(s=>!s||!Number.isFinite(Number(s))))
            throw Error("波形需要两列数字，首行可写 time_s,value");
        const [t,v]=cells.map(Number);
        if(times.length&&t<=times.at(-1))throw Error("波形时间须严格递增");
        times.push(t);values.push(v);
    }
    return {times,values};
}

function interpolate(t,y,times){
    let j=1;
    return times.map(x=>{
        if(!Number.isFinite(x)||x<t[0]||x>t.at(-1))
            throw Error("目标时刻 "+x+" s 超出当前求解范围 ["+t[0]+", "+t.at(-1)+"] s");
        while(t[j]<x)j++;
        return y[j-1]+(y[j]-y[j-1])*(x-t[j-1])/(t[j]-t[j-1]);
    });
}

export function observe(series,targets){
    const t=series.phase_s;
    if(t.length<2||t.some((x,i)=>!Number.isFinite(x)||(i&&x<=t[i-1])))throw Error("时间网格无效");
    return targets.map(({channel,kind,times})=>{
        const y=series[channel];
        if(!Array.isArray(y)||y.length!==t.length||!y.every(Number.isFinite))throw Error("缺少有效通道 "+channel);
        switch(kind){
        case "mean":return [y.reduce((a,b)=>a+b,0)/y.length];
        case "min":return [y.reduce((a,b)=>Math.min(a,b))];
        case "max":return [y.reduce((a,b)=>Math.max(a,b))];
        case "last":return [y.at(-1)];
        case "point":case "wave":return interpolate(t,y,times);
        case "cycle":return y; // Equal phase fractions, including when varying HR.
        default:throw Error("未知观测类型");
        }
    });
}

const rms=v=>Math.sqrt(v.reduce((s,x)=>s+x*x,0)/v.length);
export function score(predicted,targets){
    let sum=0,total=0;
    const errors=targets.map(({values,weight,scale},i)=>{
        if(!(weight>0&&scale>0)||values.length!==predicted[i].length)throw Error("目标权重、尺度或长度无效");
        const error=rms(values.map((y,j)=>predicted[i][j]-y));
        sum+=weight*(error/scale)**2;total+=weight;
        return error;
    });
    if(!Number.isFinite(sum/total))throw Error("误差超出数值范围，请检查目标值、尺度和权重");
    return {loss:sum/total,errors};
}

export function validate(params){
    if(!params.length)throw Error("请勾选至少一个模型参数");
    for(const {name,initial,low,high,spec} of params)
        if((spec&&(!validValue(spec,low)||!validValue(spec,high)))||!(Number.isFinite(high-low)&&low<high&&low<=initial&&initial<=high))
            throw Error(name+" 需要有限且包含基线的有效区间");
}

// Use a symmetric difference where possible, a one-sided difference at a bound.
export async function sensitivity(params,step,evaluate){
    validate(params);
    if(!(step>0&&step<=0.5))throw Error("扰动应为区间宽度的 0–50%，且大于零");
    const start=params.map(p=>p.initial),base=await evaluate(start),rows=[];
    for(const [i,{name,initial,low,high}] of params.entries()){
        const span=high-low,h=Math.min(span*step,initial-low||Infinity,high-initial||Infinity);
        const a=Math.max(low,initial-h),b=Math.min(high,initial+h);
        if(!(a<b))throw Error(name+" 扰动太小");
        const run=x=>x===initial?base:evaluate(start.with(i,x));
        const left=await run(a),right=await run(b);
        base.forEach((y,j)=>{
            const slopes=y.map((_,k)=>(right[j][k]-left[j][k])/(b-a));
            const derivative=slopes.length===1?slopes[0]:rms(slopes);
            const scale=rms(y),relative=scale?Math.abs(derivative)*span/scale:null;
            if(!Number.isFinite(derivative)||(relative!==null&&!Number.isFinite(relative)))throw Error(name+" 差分溢出");
            rows.push({name,target:j,a,b,derivative,relative});
        });
    }
    return {base,rows:rows.sort((a,b)=>(b.relative??-1)-(a.relative??-1))};
}

// Bounded coordinate pattern search. Each poll compares both directions at
// the same center. Refine the mesh only after a complete unsuccessful sweep.
export async function fit(params,targets,budget,evaluate){
    validate(params);
    if(!Number.isInteger(budget)||budget<1+2*params.length)throw Error("评估预算至少为 "+(1+2*params.length));
    const underdetermined=targets.reduce((n,t)=>n+t.values.length,0)<params.length;
    let evaluations=0;
    async function trial(x){
        const predictions=await evaluate(x);
        evaluations++;
        return {x,predictions,...score(predictions,targets)};
    }
    const base=await trial(params.map(p=>p.initial));
    let best=base,step=.25;
    while(step>=1e-6&&best.loss>0&&evaluations<budget){
        const previous=best;
        for(const [i,{low,high}] of params.entries()){
            const center=best.x;
            for(const sign of [-1,1]){
                const value=Math.max(low,Math.min(high,center[i]+sign*(high-low)*step));
                if(value===center[i]||evaluations>=budget||!best.loss)continue;
                const next=await trial(center.with(i,value));
                if(next.loss<best.loss)best=next;
            }
        }
        if(best===previous)step/=2;
    }
    const reason=!best.loss?"目标误差为零":step<1e-6?"已达到步长阈值":"预算用尽，显示当前最优候选";
    return {base,best,evaluations,reason,underdetermined};
}
