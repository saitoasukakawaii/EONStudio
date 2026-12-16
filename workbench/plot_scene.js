import {stroke,annotations} from "./figure_editor.js";
import {ticks} from "./research_plot.js";

// Segment clipping retains crossings and never connects separate visible pieces
// of a non-monotone pressure-volume loop.
export function clipped(points){
    const inside=([x,y])=>x>=115&&x<=915&&y>=80&&y<=480;
    if(points.every(inside))return [points];
    const paths=[];
    let path;
    for(let i=1;i<points.length;i++){
        const [x,y]=points[i-1],dx=points[i][0]-x,dy=points[i][1]-y;
        let lo=0,hi=1;
        for(const [p,q] of [[-dx,x-115],[dx,915-x],[-dy,y-80],[dy,480-y]]){
            if(p<0)lo=Math.max(lo,q/p);
            else if(p>0)hi=Math.min(hi,q/p);
            else if(q<0)hi=-1;
        }
        if(hi<lo){path=null;continue;}
        if(!path||lo>0){
            path=[[x+lo*dx,y+lo*dy]];
            paths.push(path);
        }
        path.push([x+hi*dx,y+hi*dy]);
        if(hi<1)path=null;
    }
    return paths;
}

export function compose(draft,bounds,coords){
    const {title,xlabel,ylabel,series,marks,font,titleSize,axisSize,tickSize,legendSize,
        nx,ny,xticks,yticks,digits,grid,gridColor,ink,width,legend,columns,limits,labels:edits}=draft;
    const [a,b,c,d]=limits,[x0,x1,y0,y1]=bounds;
    const paths=[],labels=[];
    const pen=(xy,color=ink,size=width)=>{
        if(paths.length>=40000)throw Error("线段过多，请使用实线或减少可见点数");
        paths.push({xy,color,size});
    };
    const ctx=document.createElement("canvas").getContext("2d");
    function label(value,x,y,size=16,anchor="start",space=800,color=ink,key="mark"+labels.length){
        const text=String(value);
        ctx.font=size+"px "+font;
        const fit=Math.min(1,space/Math.max(1,ctx.measureText(text).width));
        labels.push({key,font,text,x,y,size:size*fit,color,anchor,...edits[key]});
    }
    label(title,115,34,titleSize,"start",800,ink,"title");
    label(ylabel,115,65,axisSize,"start",800,ink,"ylabel");
    const xs=ticks(xticks,a,b,nx,17),ys=ticks(yticks,c,d,ny,13);
    for(const [i,v] of xs.entries()){
        const x=115+800*(v-a)/(b-a);
        const gap=Math.min(v-(xs[i-1]??a-(b-a)),(xs[i+1]??b+(b-a))-v);
        if(grid)pen([[x,80],[x,480]],gridColor,1);
        pen([[x,480],[x,486]]);
        label(+v.toPrecision(digits),x,507,tickSize,"middle",Math.min(150,760*gap/(b-a)),ink,"x"+v);
    }
    for(const v of ys){
        const y=480-400*(v-c)/(d-c);
        if(grid)pen([[115,y],[915,y]],gridColor,1);
        pen([[109,y],[115,y]]);
        label(+v.toPrecision(digits),103,y+5,tickSize,"end",96,ink,"y"+v);
    }
    pen([[115,80],[115,480],[915,480]]);
    label(xlabel,515,537,axisSize,"middle",800,ink,"xlabel");
    let n=0;
    for(const [i,s] of series.entries()){
        if(!s.visible)continue;
        const {color,width:w,radius:r}=s;
        const xy=coords[i].map(([u,v])=>[115+((x0-a)*800+u*(x1-x0))/(b-a),80+((d-y1)*400+v*(y1-y0))/(d-c)]);
        if(xy.some(p=>p.some(x=>!Number.isFinite(x))))throw Error("坐标跨度过小");
        const point=(x,y)=>pen([[x-r,y],[x,y-r],[x+r,y],[x,y+r],[x-r,y]],color,w);
        const discrete=s.discrete||xy.length===1;
        if(discrete){
            for(const [x,y] of xy)if(x>=115&&x<=915&&y>=80&&y<=480)point(x,y);
        }else for(const path of clipped(xy))stroke(pen,path,s);
        if(legend!=="隐藏"){
            const cell=(legend==="下方"?820:Math.min(750,235*columns))/columns;
            const lx=(legend==="下方"?115:legend==="右上"?905-cell*columns:130)+cell*(n%columns);
            const ly=(legend==="下方"?568:107)+Math.floor(n/columns)*27;
            if(discrete)point(lx+15,ly-5);else stroke(pen,[[lx,ly-5],[lx+30,ly-5]],s);
            label(s.name,lx+42,ly,legendSize,"start",cell-50,ink,"series"+s.id);
        }
        n++;
    }
    const inside=(x,y)=>x>=a&&x<=b&&y>=c&&y<=d;
    marks.forEach((m,i)=>{
        if(inside(m.x,m.y)&&(m.kind!=="箭头"||inside(m.x2,m.y2)))
            annotations([m],limits,pen,(...args)=>label(...args,"mark"+i+"_"+m.text));
    });
    return {width:1000,height:565+(legend==="下方"?Math.ceil(n/columns)*27:0),background:draft.background,paths,labels};
}
