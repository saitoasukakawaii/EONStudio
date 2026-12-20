// Index only vessels the user has inspected. Reuse native row references.
const selected=new WeakMap();
export function fieldIndex(rows){
    if(selected.has(rows))return selected.get(rows);
    const byTime=new Map(),byCell=new Map();
    for(const r of rows){
        if(!byTime.has(r.time_s))byTime.set(r.time_s,[]);
        if(!byCell.has(r.cell))byCell.set(r.cell,[]);
        byTime.get(r.time_s).push(r);
        byCell.get(r.cell).push(r);
    }
    const result={byTime,byCell,times:[...byTime.keys()].sort((a,b)=>Number(a)-Number(b))};
    selected.set(rows,result);
    return result;
}

// Never silently omit invalid probes. Retain the requested time order in each trace.
export function probeSeries(rows,input){
    const {byCell}=fieldIndex(rows);
    const ids=[...new Set(input.replaceAll("，",",").split(",").map(s=>s.trim()).map(s=>/^\d+$/.test(s)?String(Number(s)):s))];
    const invalid=ids.filter(p=>!byCell.has(p));
    if(invalid.length||ids.length>4){
        const cells=[...byCell.keys()].sort((a,b)=>+a-+b);
        const range=cells.length<=6?cells.join("、"):cells[0]+" 至 "+cells.at(-1);
        throw Error((invalid.length?"无效探针单元 "+invalid.join("、"):"最多同时查看 4 个单元")+"。当前血管单元 "+range+"，请用逗号分隔。");
    }
    return ids.map(p=>({name:"cell "+p,rows:byCell.get(p)}));
}

// Preserve endpoints, local troughs and narrow peaks in a bounded SVG preview.
// Analysis, cursor values, the figure editor and exports use the untouched series.
export function envelope(points,limit=3000){
    if(points.length<=limit)return points;
    const buckets=Math.floor((limit-2)/2);
    if(buckets<1)throw RangeError("预览至少需要 4 个点");
    const step=(points.length-2)/buckets,result=[points[0]];
    for(let k=0;k<buckets;k++){
        const start=1+Math.floor(k*step),end=k===buckets-1?points.length-1:1+Math.floor((k+1)*step);
        let lo=start,hi=start;
        for(let j=start+1;j<end;j++){
            if(points[j][1]<points[lo][1])lo=j;
            if(points[j][1]>points[hi][1])hi=j;
        }
        result.push(points[Math.min(lo,hi)]);
        if(lo!==hi)result.push(points[Math.max(lo,hi)]);
    }
    result.push(points.at(-1));
    return result;
}
