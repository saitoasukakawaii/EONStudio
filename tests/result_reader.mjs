import assert from "node:assert/strict";
import {resultReader,vesselRows} from "../workbench/result_reader.js";
import {envelope,fieldIndex,probeSeries} from "../workbench/result_index.js";
import {forecast} from "../workbench/workbench_feedback.js";
import {convert} from "../workbench/unit_system.js";

const original=Array.from({length:5001},(_,i)=>[i,i===17?800:i===3219?-40:10]);
const sample=envelope(original);
assert.ok(sample.length<=3000);
assert.equal(original.length,5001);
assert.deepEqual(sample[0],original[0]);
assert.deepEqual(sample.at(-1),original.at(-1));
assert.ok(sample.includes(original[17])&&sample.includes(original[3219]));
assert.ok(sample.slice(1).every(([x],i)=>x>sample[i][0]));
const g={settings:{duration_s:2,macro_dt_s:.0004,field_stride:1},nodes:[{type:"Vessel1D",params:{M:20}}]};
assert.equal(forecast(g).rows,100020);
g.settings.field_stride=3;
assert.equal(forecast(g).frames,1668);
g.nodes.push({type:"Network1D",params:{config:{network:[{M:500},{M:80}]}}});
const f=forecast(g);
assert.ok(f.suggested>3);
g.settings.field_stride=f.suggested;
assert.ok(forecast(g).bytes<=32*1024**2);
g.settings.periodic={};
assert.equal(forecast(g),null);
assert.equal(convert(1,"Pa","dyn/cm²"),10);
assert.throws(()=>convert(1,"Pa","m³/s"));

const text="time_s,vessel,cell,p\r\n0,主动脉,0,3\r\n0,主动脉,1,\r\n1,主动脉,0,10";
const data=new TextEncoder().encode(text);
const old=globalThis.fetch;
try{
    // Force UTF-8, CRLF and tokens across byte boundaries. No network access.
    globalThis.fetch=async()=>new Response(new ReadableStream({start(c){
        for(const byte of data)c.enqueue(Uint8Array.of(byte));
        c.close();
    }}));
    const info={files:{a:"local"},summary:{native_file_inventory:{a:{bytes:data.length}}}};
    const rows=await resultReader(info,null,()=>{})("a");
    const cached=csv=>resultReader({}, {csv:()=>csv},()=>{})("a");
    assert.deepEqual(await cached(text),rows);
    assert.equal(rows[1].p,"");
    assert.equal(rows.length,3);
    const selected=vesselRows(rows,"主动脉",r=>r.vessel);
    assert.equal(fieldIndex(selected).byTime.get("0").length,2);
    assert.equal(probeSeries(selected,"0，1,00").length,2);
    assert.equal(probeSeries(selected,"0")[0].rows[1],rows[2]);
    assert.throws(()=>probeSeries(selected,"0,9"),/无效探针/);
    await assert.rejects(cached("a,b\n1\n"),/列数/);
    await assert.rejects(cached("a,a\n1,2\n"),/表头/);
    info.summary.native_file_inventory.a.bytes++;
    await assert.rejects(resultReader(info,null,()=>{})("a"),/不完整/);
}finally{globalThis.fetch=old;}
console.log("PASS: streamed and verified result paths, field estimates, extrema, units and probe selection");
