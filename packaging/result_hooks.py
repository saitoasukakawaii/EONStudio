"""Use a bounded incremental reader for both transient and periodic results."""
def hooks(gui, replace):
    main = gui / "static/multiscale.js"
    reopen = gui / "static/case_result_reopen.js"
    replace(reopen, 'const MAX_INTERACTIVE=8*1024*1024;', 'import {resultBudget as MAX_INTERACTIVE} from "./result_reader.js";')
    for old in ("原生交互文件超过 8 MiB，请使用证据 ZIP 离线分析", "原生交互文件超过 8 MiB，请使用证据复核工具或离线 CSV 分析"):
        replace(reopen,old,"原生数据超出 64 MiB 总量限制")
    replace(main,r'''function parseCSV(raw){const lines=raw.trim().split(/\r?\n/),header=lines.shift().split(",");return lines.filter(Boolean).map(l=>Object.fromEntries(l.split(",").map((v,i)=>[header[i],v])));}''',
            'import {resultReader,vesselRows} from "./result_reader.js";')
    replace(main,'''    const csv=loaded?loaded.csv:async name=>{const r=await fetch(info.files[name]);if(!r.ok)throw Error("结果已过期");const raw=await r.text();if(raw.length>8*1024*1024)throw Error("结果过大，请下载 CSV 后处理");return raw;};''',
            '''    const csv=resultReader(info,loaded,(name,n)=>status("正在读取 "+name+" · "+n+" 行"));''')
    for expr in ('labels','channels','last','history','previous','await csv("interfaces.csv")',
                 'ledger','await csv("fields.csv")','await csv("lumped.csv")'):
        replace(main,'parseCSV('+expr+')',expr)
    replace(main,'const raw=parseCSV(exchanges);','const raw=exchanges;')
    replace(main,'fieldRows.filter(r=>vesselKey(r)===key)','vesselRows(fieldRows,key,vesselKey)')
    replace(main,'fieldRows.filter(r=>vesselKey(r)===$("vessel").value)','vesselRows(fieldRows,$("vessel").value,vesselKey)')
    replace(main,'if(info.summary?.mode==="periodic"){await getPeriodicResults(info,csv,manifest,json);return;}',
            '''if(info.summary?.mode==="periodic"){
        await getPeriodicResults(info,csv,manifest,json);
        status("周期结果已载入 · "+(periodicData.converged?"已收敛":"未收敛，仅诊断"));return;
    }''')
    replace(main,'if(!info.offline)studyWorkbench.configure(info,graph,{fields:fieldRows,lumped:lumpedRows,interfaces:interfaceRows});',
            '''if(!info.offline)studyWorkbench.configure(info,graph,{fields:fieldRows,lumped:lumpedRows,interfaces:interfaceRows});
    const report="已载入 "+fieldRows.length+" 条血管场记录 · "+lumpedRows.length+" 条集总记录";
    const note=document.createElement("span");note.id="result-size";note.textContent=report;$("links").prepend(note);
    status("求解完成 · "+report);''')
    replace(main, 'if(!view.same)input.dataset.converted=view.unit;', '''if(k==="field_stride"){
        label.textContent="场输出间隔 field_stride";
        label.title="每隔多少个宏步保存一次血管场。增大可减小文件，但会降低波形的时间分辨率，不改变求解步长。";
    }
    if(!view.same)input.dataset.converted=view.unit;''')
    replace(main,'    const svgEl=$(target);svgEl.replaceChildren();',
            '''    const svgEl=$(target);svgEl.replaceChildren();
    const originalTitle=title,originalX=xunit;
    const axes=plotAxes(xunit,y,title);
    title=axes.title;xunit=axes.horizontal.unit;
    svgEl.dataset.unitPlot="";svgEl.needsRefresh=false;
    svgEl.refreshUnits=()=>plotSeries(series,x,y,originalTitle,originalX,target,discrete);''')
    replace(main,'[Number(r[x]),Number(r[y])]', '[axes.horizontal.to(Number(r[x])),axes.vertical.to(Number(r[y]))]')
    replace(main,'ylabel:target==="wave-pressure-plot"?', 'ylabel:!axes.vertical.same?axes.vertical.unit:target==="wave-pressure-plot"?')
    replace(main,'import {resultReader,vesselRows}', 'import {plotAxes} from "./unit_system.js";\nimport {resultReader,vesselRows}')
    replace(main,'import {plotAxes} from "./unit_system.js";', '''import {fieldIndex,probeSeries,envelope} from "./result_index.js";
import {plotAxes} from "./unit_system.js";''')
    replace(main,'const points=g.p.filter((_,j)=>j%Math.max(1,Math.ceil(g.p.length/3000))===0||j===g.p.length-1);',
            'const points=envelope(g.p);')
    replace(main,'    if($("mode").value==="joint"){', '''    const index=fieldIndex(rows),hint=$("field-hint");
    hint.textContent="";$("cell").removeAttribute("aria-invalid");
    if($("mode").value==="joint"){''')
    replace(main,'p=vesselProfile(rows,key,t);','p=vesselProfile(index.byTime.get(t)??[],key,t);')
    replace(main,'name:vessel,rows:rows.filter(r=>r.time_s===t)', 'name:vessel,rows:index.byTime.get(t)??[]')
    replace(main,r'''        const probes=[...new Set($("cell").value.split(",").map(s=>s.trim()).filter(s=>/^\d+$/.test(s)))].slice(0,4);
        plotSeries(probes.map(p=>({name:"cell "+p,rows:rows.filter(r=>Number(r.cell)===Number(p))})),"time_s",q,vessel+" · "+q);''',
            '''        let series;
        try{series=probeSeries(rows,$("cell").value);}
        catch(error){
            setPlotView(false);$("plot").replaceChildren();delete $("plot").refreshUnits;
            $("cell").setAttribute("aria-invalid","true");
            hint.textContent=error.message;return;
        }
        plotSeries(series,"time_s",q,vessel+" · "+q);
        if(!$("plot").firstChild)hint.textContent="选中单元未输出此物理量，请选择其他量或单元。";''')
    replace(main,'frames=[...new Set(vesselRows(fieldRows,$("vessel").value,vesselKey).map(r=>r.time_s))].sort((a,b)=>Number(a)-Number(b));',
            'frames=fieldIndex(vesselRows(fieldRows,$("vessel").value,vesselKey)).times;')
    replace(main,'stop();frames=[];fieldRows=[];', '''stop();frames=[];fieldRows=[];
    for(const svg of document.querySelectorAll("svg[data-unit-plot]")){
        delete svg.refreshUnits;
        if(["plot","pressure-profile","flow-profile"].includes(svg.id))svg.replaceChildren();
    }''')
    replace(gui/"static/multiscale.html",'0D：mmHg、mL、s；1D：SI（m、Pa、s）。','参数以字段标注为准。可在「单位换算」中调整显示。')
