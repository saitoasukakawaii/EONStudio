// Piecewise-linear reference radius. Never add unsupported lesion fields to .eon.
export function profile(p,mode,center,width,change){
    const a=p.R0??p.Rp,b=p.R0??p.Rd;
    if(![p.L,a,b].every(v=>Number.isFinite(v)&&v>0))throw Error("长度与半径必须为正数");
    if(mode==="normal")return [[0,a],[1,b]];
    if(!["stenosis","aneurysm"].includes(mode)||![center,width,change].every(Number.isFinite)||
        width<=0||center-width/2<=0||center+width/2>=100||change<=0||
        (mode==="stenosis"?change>=100:change>500))throw Error("病变两端须在血管内，缩径须小于 100%，扩径上限 500%。");
    const radius=x=>a+(b-a)*x;
    return [0,center-width/2,center,center+width/2,100].map((v,i)=>{
        const x=v/100;
        return [x,radius(x)*(i===2?1+(mode==="stenosis"?-1:1)*change/100:1)];
    });
}

export function splitArtery(node,label,p,points){
    if(points.length!==5||p.Pinit!==undefined||!Number.isInteger(p.M)||p.M<8)
        throw Error("分段动脉至少需要 8 个网格单元，每段至少 2 个。");
    const next=structuredClone(node);
    if(next.type!=="Network1D"){
        next.type="Network1D";
        next.params={config:{solver:{couplingConservativeJunctions:true},network:[
            {label:"artery",sn:1,tn:2,inlet:"external",outletType:"external"}]}};
        label="artery";
    }
    const network=next.params.config.network;
    const i=network.findIndex(v=>v.label===label),old=network[i];
    if(!old||old.vesselType==="vein"||network.length+3>256)throw Error("无法分段，请检查动脉和血管数量。");
    const max=Math.max(...network.flatMap(v=>[v.sn,v.tn]));
    const ids=[old.sn,max+1,max+2,max+3,old.tn],used=new Set(network.map(v=>v.label));
    let seq=0;
    const name=()=>{let key;do{key="seg"+(++seq);}while(used.has(key));used.add(key);return key;};
    const lengths=points.slice(1).map(([x],j)=>x-points[j][0]);
    const counts=lengths.map(dx=>Math.max(2,Math.floor(dx*p.M)));
    let diff=p.M-counts.reduce((a,b)=>a+b,0);
    while(diff){
        const sign=Math.sign(diff);
        const scores=counts.map((m,j)=>m===2&&sign<0?-Infinity:sign*(lengths[j]*p.M-m));
        counts[scores.indexOf(Math.max(...scores))]+=sign;diff-=sign;
    }
    const parts=lengths.map((dx,j)=>{
        const rp=points[j][1],rd=points[j+1][1];
        const shape=rp===rd?{R0:rp}:{Rp:rp,Rd:rd,wellBalancedArtery:true};
        return {label:j===0?label:name(),sn:ids[j],tn:ids[j+1],L:p.L*dx,M:counts[j],
            E:p.E,h0:p.h0,Pd:p.Pd,...shape,
            ...(j===0&&old.inlet?{inlet:old.inlet}:{}),
            ...(j===3&&old.outletType?{outletType:old.outletType}:{})};
    });
    network.splice(i,1,...parts);
    return {next,focus:parts[1].label,parts};
}
