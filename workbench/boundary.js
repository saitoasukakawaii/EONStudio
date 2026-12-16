import {samples} from "./tree_lab.js";

export const units={Pa:["pressure",1],mmHg:["pressure",133.322387415],
    "m³/s":["flow",1],"mL/s":["flow",1e-6],"m/s":["velocity",1],"cm/s":["velocity",.01]};
export const quantity={pressure:"压力",flow:"流量",velocity:"速度"};
export const methods={linear:"分段线性",quadratic:"局部二次",spline:"自然三次样条",fourier:"傅里叶级数拟合"};

function secondDerivatives(x,y){
    const n=x.length,c=new Float64Array(n),d=new Float64Array(n);
    for(let i=1;i<n-1;i++){
        const l=x[i]-x[i-1],r=x[i+1]-x[i],pivot=2*(l+r)-l*c[i-1];
        c[i]=r/pivot;
        d[i]=(6*((y[i+1]-y[i])/r-(y[i]-y[i-1])/l)-l*d[i-1])/pivot;
    }
    for(let i=n-2;i>0;i--)d[i]-=c[i]*d[i+1];
    return d;
}

// Least squares on possibly irregular times. Stream rows into a QR factorization
// using Givens rotations. The last sample marks the end of one period.
function periodic(x,y,h){
    const period=x.at(-1),n=2*h+1;
    if(!Number.isInteger(h)||h<1||h>32||n>x.length-1)
        throw Error("谐波数须为 1–32，单周期至少需要 2 × 谐波数 + 2 个点（含周期终点）");
    if(n*n*x.length>12000000)throw Error("拟合计算量过大，请减少谐波或采样点");
    const basis=t=>{
        const row=[1];
        for(let j=1;j<=h;j++){
            const a=2*Math.PI*j*(t%period)/period;
            row.push(Math.cos(a),Math.sin(a));
        }
        return row;
    };
    const r=Array.from({length:n},()=>new Float64Array(n+1));
    for(let k=0;k<x.length-1;k++){
        const row=basis(x[k]);row.push(y[k]);
        for(let i=0;i<n;i++){
            if(!row[i])continue;
            const m=Math.hypot(r[i][i],row[i]),c=r[i][i]/m,s=row[i]/m;
            for(let j=i;j<=n;j++){
                const a=r[i][j],b=row[j];
                r[i][j]=c*a+s*b;row[j]=c*b-s*a;
            }
        }
    }
    const beta=new Float64Array(n);
    for(let i=n-1;i>=0;i--){
        if(Math.abs(r[i][i])<1e-10*Math.sqrt(x.length))throw Error("拟合时间点过于集中，请降低谐波数");
        let v=r[i][n];
        for(let j=i+1;j<n;j++)v-=r[i][j]*beta[j];
        beta[i]=v/r[i][i];
    }
    return t=>basis(t).reduce((sum,a,i)=>sum+a*beta[i],0);
}
export function boundary({text,unit,method,harmonics},duration,steps){
    if(!Object.hasOwn(units,unit)||!Object.hasOwn(methods,method)||typeof text!=="string")throw Error("波形设置无效");
    if(!(duration>0&&duration<=60&&Number.isInteger(steps)&&steps>0&&steps<=10000))throw Error("请检查试算时长和区间数");
    const [kind,scale]=units[unit],repeat=method==="fourier";
    const pts=samples(text,repeat?0:duration,scale);
    if(method==="linear")return {kind,samples:pts};
    if(method==="quadratic"&&pts.length<3)throw Error("二次插值至少需要三个点");
    const x=pts.map(p=>p[0]),y=pts.map(p=>p[1]);
    const fit=repeat?periodic(x,y,harmonics):null;
    const d=method==="spline"?secondDerivatives(x,y):null;
    // Resolve the fitted curve independently of the native output grid.
    const count=Math.max(128,steps,repeat?Math.ceil(32*harmonics*duration/x.at(-1)):0);
    if(count>20000||pts.length>20000)throw Error("采样过密，请缩短时长或减少采样点");
    const times=new Set(Array.from({length:count+1},(_,i)=>duration*(i/count)));
    if(!repeat)for(const t of x)if(t<=duration)times.add(t);
    let i=0;
    function at(t){
        if(fit)return fit(t);
        while(i+2<x.length&&x[i+1]<t)i++;
        if(t===x[i]||t===x[i+1])return y[t===x[i]?i:i+1];
        const h=x[i+1]-x[i],b=(t-x[i])/h,a=1-b;
        if(d)return a*y[i]+b*y[i+1]+((a*a*a-a)*d[i]+(b*b*b-b)*d[i+1])*h*h/6;
        const j=Math.min(i,x.length-3);
        const l=(y[j+1]-y[j])/(x[j+1]-x[j]),r=(y[j+2]-y[j+1])/(x[j+2]-x[j+1]);
        return y[j]+(t-x[j])*(l+(t-x[j+1])*(r-l)/(x[j+2]-x[j]));
    }
    const values=[...times].sort((a,b)=>a-b).map(t=>[t,at(t)]);
    if(values.some(p=>!Number.isFinite(p[1])))throw Error("波形拟合超出数值范围");
    return {kind,samples:values};
}
