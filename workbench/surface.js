import {profile} from "./geometry.js";
const $=s=>document.querySelector(s),canvas=$("canvas"),ctx=canvas.getContext("2d");
const fields=[...document.querySelectorAll('input[type="number"]')],select=$("#vessel"),shape=$("#shape");
let yaw=-.36,pitch=.22,zoom=1,faces=[],scale;
const cross=([x,y,z],[u,v,w])=>[y*w-z*v,z*u-x*w,x*v-y*u];
const diff=(a,b)=>a.map((v,i)=>v-b[i]);
function normal([a,b,c]){
    const n=cross(diff(b,a),diff(c,a));return n.map(x=>x/Math.hypot(...n));
}
function rotate([x,y,z]){
    const a=x*Math.cos(yaw)+z*Math.sin(yaw),b=z*Math.cos(yaw)-x*Math.sin(yaw);
    return [a*Math.cos(pitch)-y*Math.sin(pitch),y*Math.cos(pitch)+a*Math.sin(pitch),b];
}
function draw(){
    ctx.clearRect(0,0,canvas.width,canvas.height);
    const tris=faces.map(f=>f.map(rotate)),depth=f=>f.reduce((s,v)=>s+v[2],0);
    for(const tri of tris.sort((a,b)=>depth(a)-depth(b))){
        const n=normal(tri);
        ctx.fillStyle=ctx.strokeStyle="hsl(175 56% "+(n[2]<0?23:48-25*n[1]+8*n[2])+"%)";
        ctx.beginPath();
        for(const [x,y] of tri)ctx.lineTo(625+x*scale*zoom,360+y*scale*zoom);
        ctx.closePath();ctx.fill();ctx.stroke();
    }
}
function update(){
    faces=[];$("button").disabled=true;
    try{
        const [L,dp,dd,c,w,d]=fields.map(e=>e.valueAsNumber);
        const points=profile({L,Rp:dp/2,Rd:dd/2},shape.value,c,w,d);
        const max=Math.max(...points.map(p=>p[1]));
        if(Math.min(L,dp,dd)<1e-5||Math.max(L,max)>1e5)throw Error("请检查毫米单位和输入范围");
        scale=Math.min(1040/L,264/max);
        function ring([x,r],i){const a=2*Math.PI*(i%96)/96;return [(x-.5)*L,r*Math.cos(a),r*Math.sin(a)];}
        for(let j=1;j<points.length;j++)for(let i=0;i<96;i++){
            const a=ring(points[j-1],i),b=ring(points[j-1],i+1),c=ring(points[j],i+1),d=ring(points[j],i);
            faces.push([a,b,c],[a,c,d]);
        }
        $("#note").textContent=faces.length+" 个三角面　·　最小直径 "+(2*Math.min(...points.map(p=>p[1]))).toFixed(3)+" mm";
        $("button").disabled=false;
    }catch(e){$("#note").textContent=e.message;}
    draw();
}
$("form").onsubmit=e=>e.preventDefault();
for(const field of [...fields,shape])field.oninput=update;
canvas.onpointerdown=e=>canvas.setPointerCapture(e.pointerId);
canvas.onpointermove=e=>{if(canvas.hasPointerCapture(e.pointerId)){yaw+=e.movementX*.01;pitch+=e.movementY*.01;draw();}};
canvas.onwheel=e=>{e.preventDefault();zoom=Math.max(.2,Math.min(8,zoom*Math.exp(-e.deltaY*.001)));draw();};
canvas.ondblclick=()=>{yaw=-.36;pitch=.22;zoom=1;draw();};
$("button").onclick=()=>{
    const data=new DataView(new ArrayBuffer(84+50*faces.length));data.setUint32(80,faces.length,true);
    faces.forEach((f,i)=>[normal(f),...f].flat().forEach((x,j)=>data.setFloat32(84+50*i+4*j,x,true)));
    const link=document.createElement("a");link.download="artery-mm.stl";link.href=URL.createObjectURL(new Blob([data]));link.click();
    setTimeout(()=>URL.revokeObjectURL(link.href),30000);
};
$('input[type="file"]').onchange=async e=>{
    try{
        const file=e.target.files[0];if(!file)return;
        if(file.size>1048576)throw Error("工程超过 1 MiB");
        const doc=JSON.parse(await file.text()),vessels=[];
        if(doc.version!==2||!Array.isArray(doc.nodes))throw Error("请选择 .eon v2 工程");
        for(const n of doc.nodes){
            if(n.type==="Network1D")for(const p of n.params.config.network){
                if(!p.vesselType)vessels.push([n.id+" / "+p.label,p]);
            }else if(["Vessel1D","TaperedVessel1D"].includes(n.type))vessels.push([n.id,n.params]);
        }
        if(!vessels.length||vessels.length>256)throw Error("请选择含 1–256 段动脉的工程");
        select.replaceChildren(...vessels.map(([id])=>new Option(id)));
        select.onchange=()=>{
            const p=vessels[select.selectedIndex][1];
            [p.L*1000,(p.R0??p.Rp)*2000,(p.R0??p.Rd)*2000].forEach((v,i)=>fields[i].value=v);
            shape.value="normal";update();
        };
        select.onchange();
    }catch(err){$("#note").textContent=err.message;faces=[];$("button").disabled=true;draw();}
};
update();
