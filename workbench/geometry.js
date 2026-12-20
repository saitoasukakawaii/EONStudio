import {mixedFields,vesselKind} from "./parameter_model.js";
// Piecewise-linear reference radius. Never add unsupported lesion fields to .eon.
export function profile(p,mode,center,width,change,curve="linear"){
    const a=p.R0??p.Rp,b=p.R0??p.Rd;
    if(![p.L,a,b].every(v=>Number.isFinite(v)&&v>0))throw Error("长度与半径必须为正数");
    if(mode==="normal")return [[0,a],[1,b]];
    if(!["stenosis","aneurysm"].includes(mode)||![center,width,change].every(Number.isFinite)||
        width<=0||center-width/2<=0||center+width/2>=100||change<=0||
        (mode==="stenosis"?change>=100:change>500))throw Error("病变两端须在血管内，缩径须小于 100%，扩径上限 500%。");
    const radius=x=>a+(b-a)*x;
    if(!["linear","quadratic","spline"].includes(curve))throw Error("未知曲线");
    const n=curve==="linear"?1:4;
    const points=[[0,a]];
    for(let i=-n;i<=n;i++){
        const x=(center+width*.5*i/n)/100,t=Math.abs(i)/n;
        // Two clamped cubic Hermite spans with zero slope at the
        // shoulders and at the peak of the relative diameter change.
        const weight=curve==="spline"?1-3*t*t+2*t*t*t:curve==="quadratic"?1-t*t:1-t;
        points.push([x,radius(x)*(1+(mode==="stenosis"?-1:1)*change*weight/100)]);
    }
    return [...points,[1,b]];
}

export function splitArtery(node,label,p,points){
    const count=points.length-1;
    if(count<4||p.Pinit!==undefined||!Number.isInteger(p.M)||p.M<2||
        points.some(([x,r],i)=>!Number.isFinite(x)||!Number.isFinite(r)||r<=0||i>0&&x<=points[i-1][0])||
        points[0][0]!==0||points.at(-1)[0]!==1)throw Error("请检查分段半径、位置及网格。");
    const cells=Math.max(p.M,2*count);
    const next=structuredClone(node);
    if(next.type!=="Network1D"){
        next.type="Network1D";
        next.params={config:{solver:{couplingConservativeJunctions:true},network:[
            {label:"artery",sn:1,tn:2,inlet:"external",outletType:"external"}]}};
        label="artery";
    }
    const network=next.params.config.network;
    const i=network.findIndex(v=>v.label===label),old=network[i];
    if(!old||old.vesselType==="vein"||network.length+count-1>256)throw Error("无法分段，请检查动脉和血管数量。");
    const max=Math.max(...network.flatMap(v=>[v.sn,v.tn]));
    const ids=[old.sn,...Array.from({length:count-1},(_,i)=>max+1+i),old.tn],used=new Set(network.map(v=>v.label));
    let seq=0;
    const name=()=>{let key;do{key="seg"+(++seq);}while(used.has(key));used.add(key);return key;};
    const lengths=points.slice(1).map(([x],j)=>x-points[j][0]);
    const counts=lengths.map(dx=>Math.max(2,Math.floor(dx*cells)));
    let diff=cells-counts.reduce((a,b)=>a+b,0);
    while(diff){
        const sign=Math.sign(diff);
        const scores=counts.map((m,j)=>m===2&&sign<0?-Infinity:sign*(lengths[j]*cells-m));
        counts[scores.indexOf(Math.max(...scores))]+=sign;diff-=sign;
    }
    const parts=lengths.map((dx,j)=>{
        const rp=points[j][1],rd=points[j+1][1];
        const shape=rp===rd?{R0:rp}:{Rp:rp,Rd:rd,wellBalancedArtery:true};
        const extra=Object.fromEntries(Object.entries(mixedFields(vesselKind(p)))
            .filter(([k,f])=>f.optional&&Object.hasOwn(p,k)).map(([k])=>[k,p[k]]));
        if(j!==0)delete extra.R_proximal;
        if(j!==count-1)delete extra.R_distal;
        return {...extra,label:j===0?label:name(),sn:ids[j],tn:ids[j+1],L:p.L*dx,M:counts[j],
            E:p.E,h0:p.h0,Pd:p.Pd,...shape,
            ...(j===0&&old.inlet?{inlet:old.inlet}:{}),
            ...(j===count-1&&old.outletType?{outletType:old.outletType}:{})};
    });
    network.splice(i,1,...parts);
    return {next,focus:parts[1].label,parts};
}
