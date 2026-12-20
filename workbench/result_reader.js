// Native output uses unquoted scalar columns. Keep original strings so exact
// time keys, channel identifiers and the conservation audit are unchanged.
export const resultBudget=64*1024*1024;
const block=128*1024;
export function resultReader(info,loaded,progress){
    let bytes=0,cells=0;
    async function* chunks(name){
        if(loaded){
            // Already authenticated by the ZIP verifier, including aggregate size.
            const text=await loaded.csv(name);
            for(let i=0;i<text.length;i+=block)yield text.slice(i,i+block);
            return;
        }
        const url=info.files[name];
        if(!url)throw Error("缺少结果 "+name);
        const response=await fetch(url);
        if(!response.ok||!response.body)throw Error("无法读取 "+name+"，请检查任务是否仍保留");
        const reader=response.body.getReader(),decoder=new TextDecoder("utf-8",{fatal:true});
        const expected=info.summary?.native_file_inventory?.[name]?.bytes;
        let count=0,done=false;
        try{
            while(true){
                const chunk=await reader.read();
                if(chunk.done)break;
                count+=chunk.value.byteLength;bytes+=chunk.value.byteLength;
                if(bytes>resultBudget||count>expected)throw Error("原生数据超出文件清单或 64 MiB 总量限制");
                for(let i=0;i<chunk.value.length;i+=block)
                    yield decoder.decode(chunk.value.subarray(i,i+block),{stream:true});
            }
            done=true;
            if(expected!=null&&count!==expected)throw Error(name+" 传输不完整");
            yield decoder.decode();
        }finally{
            if(!done)reader.cancel().catch(()=>{});
            reader.releaseLock();
        }
    }
    return async name=>{
        const rows=[];
        let columns,tail="",tick=performance.now();
        function parse(line){
            if(line.endsWith("\r"))line=line.slice(0,-1);
            if(!line)return;
            if(line.length>4*1024*1024)throw Error(name+" 单行过长");
            const values=line.split(",");
            if(!columns){
                if(new Set(values).size!==values.length||values.some(k=>!k||k==="__proto__"))throw Error(name+" 表头无效");
                columns=values;return;
            }
            if(values.length!==columns.length)throw Error(name+" 第 "+(rows.length+2)+" 行列数不符");
            cells+=values.length;
            if(cells>12000000||rows.length>=1500000)throw Error("交互数据量过大，建议增大场输出间隔 field_stride 或缩短输出时段");
            const row={};
            for(let i=0;i<columns.length;i++)row[columns[i]]=values[i];
            rows.push(row);
        }
        for await(const chunk of chunks(name)){
            const text=tail+chunk;
            let i=0,j;
            while((j=text.indexOf("\n",i))!==-1){parse(text.slice(i,j));i=j+1;}
            tail=text.slice(i);
            if(tail.length>4*1024*1024)throw Error(name+" 单行过长");
            if(performance.now()-tick>35){
                progress(name,rows.length);
                await new Promise(resolve=>setTimeout(resolve,0));
                tick=performance.now();
            }
        }
        parse(tail);
        if(!columns)throw Error(name+" 缺少表头");
        return rows;
    };
}

// Index one array of references per vessel, not a second copy of the fields.
const indices=new WeakMap();
export function vesselRows(rows,key,keyOf){
    let byVessel=indices.get(rows);
    if(!byVessel){
        byVessel=new Map();indices.set(rows,byVessel);
        for(const row of rows){
            const id=keyOf(row);
            if(!byVessel.has(id))byVessel.set(id,[]);
            byVessel.get(id).push(row);
        }
    }
    return byVessel.get(key)??[];
}
