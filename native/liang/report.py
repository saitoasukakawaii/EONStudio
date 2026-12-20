"""Build an offline, self-contained HTML report from study.py CSV output."""
import csv
import json
import sys
from pathlib import Path

folder=Path(sys.argv[1])
def read(name):
    with (folder/(name+".csv")).open(encoding="utf8") as f:
        return list(csv.DictReader(f))
def series(source,x,y,label,shift=0):
    return [label,[[round(float(r[x])-shift,5),round(float(r[y]),6)] for r in read(source)]]
def curve(key,column,label):
    return series(key,"time_s",column,label)
def trace(key,column,label):
    return series(key,"time_mid_s",column,label,4)
plots=[
["2012 · 肱动脉端面压力","最后一拍 / s","mmHg",trace("open","pressure_mmhg","开放"),trace("closed","pressure_mmhg","全反射")],
["2012 · 肱动脉端面流量","最后一拍 / s","mL/s",trace("open","flow_ml_s","开放"),trace("closed","flow_ml_s","全反射")],
["2013 · 加速加载","时间 / s","mmHg",curve("liang","cuff_mmhg","1D"),curve("lumped","cuff_mmhg","0D")],
["塌陷与复张","时间 / s","无量纲",curve("liang","area_ratio","1D 中心 A/Ab"),curve("lumped","volume_ratio","0D V/Vb")],
["1D · 慢放气振荡","时间 / s","mmHg",curve("oscillations","oscillation_mmhg","高通输出（含转折瞬态）")],
["1D · 放气段逐拍包络","基线压力 / mmHg","mmHg",series("envelope","baseline_mmhg","peak_to_peak_mmhg","峰峰值（12–68 s）")]]
for s in plots[-1][3:]:s[1].reverse()
extra=""
if (folder/"closure.csv").is_file() and (folder/"reopening.csv").is_file():
    plots[:0]=[
        ["0D · 中心复张","时间 / s","V/Vb",curve("single","ratio","单腔"),curve("split","ratio","七腔中心")],
        ["0D · 七腔模型两端压力","时间 / s","mmHg",curve("split","proximal_mmhg","近端"),curve("split","distal_mmhg","远端")],
        ["1D · 受压截面开度","时间 / s","开度",curve("contact","aperture","开度系数")],
        ["1D · 截面流量局部放大","时间 / s","mL/s",*[
            [label,[p for p in curve(key,"face_flow_ml_s",label)[1] if 3.5<=p[0]<=5.15]]
            for key,label in [("control","连续管腔"),("contact","试验性闭塞")]]]]
    extra='<details open><summary>分段与局部闭塞对照</summary><p>复张时刻取放气期中心容积首次重新超过参考值。闭塞时间由每个接受步累计，截面流量取数值通量。闭塞阈值是工程假设。</p>'
    for key,fields,titles in [
        ("reopening",["case","cells","command_mmhg","min_lumen_mmhg","min_center_ratio","first_reopen_s","last_reopen_s"],
         ["算例","腔数","指令 / mmHg","最低腔压 / mmHg","最小中心 V/Vb","首次复张 / s","末次复张 / s"]),
        ("closure",["case","cells","close_ratio","open_ratio","closed_s","leak_ml","volume_error_ml"],
         ["算例","单元","闭塞比","全开比","闭塞 / s","闭塞期通过量 / mL","血量残差 / mL"])]:
        extra+='<table><tr>'+''.join('<th>'+t+'</th>' for t in titles)+'</tr>'
        for row in read(key):
            extra+='<tr>'+''.join('<td>'+((row[k] if k=="case" else format(float(row[k]),".6g")) if row[k] else "—")+'</td>' for k in fields)+'</tr>'
        extra+='</table><br>'
    extra+='</details>'
table="".join("<tr><td>"+r["case"]+"</td>"+"".join("<td>"+format(float(r[k]),".7g")+"</td>" for k in
   ("accepted","rejected","peak_mmhg","min_area_ratio","volume_error_ml"))+"</tr>" for r in read("convergence"))
html="""<!doctype html><html lang="zh"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Liang 袖带数值试验</title><style>
body{margin:3% auto;width:94%;max-width:1150px;background:#f6f7f8;color:#152d37;font:15px/1.65 'Microsoft YaHei',sans-serif}
small{color:#21665e;letter-spacing:1px}h1{margin:.2em 0}main{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,440px),1fr));gap:14px}
section,details{background:white;border:1px solid #dae2e6;border-radius:12px;padding:15px;overflow:auto}h3{margin:0}
canvas{width:100%;height:230px;display:block}output{font:13px/1.6 monospace}details{margin:16px 0}summary{cursor:pointer}
table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums;text-align:right}td,th{padding:6px 12px;border-bottom:1px solid #dde5e8;white-space:nowrap}
td:first-child{text-align:left}label{margin-right:12px;cursor:pointer}p{max-width:84ch} </style>
<small>EONSTUDIO　/　模拟结果　/　合成输入</small><h1>上臂袖带与肱动脉响应</h1>
<p>在曲线上移动指针查看最近采样值，勾选图例可显示或隐藏各条曲线。2012 采用末端反射边界。2013 使用可塌陷壁与气囊反馈。0D 与 1D 的入口和空间分辨率不同。</p>
<main></main>EXTRA<details open><summary>基础算例的步长、网格与守恒检验</summary>
<table><thead><tr><th>算例</th><th>接受步</th><th>拒步</th><th>峰压 / mmHg</th><th>最小 A/Ab</th><th>血量残差 / mL</th></tr></thead><tbody>TABLE</tbody></table>
<p>liang、fine、finer、finest 的受压段分别用 41、81、161、321 个单元。dt 将 CFL 减半。最小面积比取中心单元输出时刻，局部塌陷仍受网格影响。</p></details>
<p>原单腔算例在放气后存在负腔压与复张延迟。慢放气高通曲线包含加载转折的滤波瞬态。此页用于数值研究，未验证临床血压估计。</p>
<script>
const data=DATA, colors=['#087a75','#bb4c1b'];
for (const [title,xname,yname,...lines] of data){
 const block=document.createElement('section');document.querySelector('main').append(block);
 block.innerHTML='<h3>'+title+'</h3>'+lines.map(([k],i)=>'<label style="color:'+colors[i]+'"><input type=checkbox checked>'+k+'</label>').join('')+'<canvas></canvas><output></output>';
 const c=block.querySelector('canvas'),g=c.getContext('2d'),out=block.querySelector('output'),checks=[...block.querySelectorAll('input')];
 let x0=Infinity,x1=-Infinity,y0=Infinity,y1=-Infinity;
 for(const [,pairs] of lines)for(const [x,y] of pairs){x0=Math.min(x0,x);x1=Math.max(x1,x);y0=Math.min(y0,y);y1=Math.max(y1,y)}
 const pad=.05*(y1-y0||1);y0-=pad;y1+=pad;
 function draw(cursor){
  const w=c.clientWidth,h=230;c.width=w*2;c.height=h*2;g.scale(2,2);
  const X=x=>57+(x-x0)/(x1-x0)*(w-76),Y=y=>h-42-(y-y0)/(y1-y0)*(h-68);
  g.fillStyle='#47616b';g.font='12px sans-serif';g.fillText(yname,3,15);g.fillText(xname,w/2-32,h-4);
  for(let i=0;i<=4;i++){const y=y0+i*(y1-y0)/4,x=x0+i*(x1-x0)/4;
   g.fillText(+y.toFixed(2),3,Y(y)+4);g.fillText(+x.toFixed(2),X(x)-9,h-23);g.fillStyle='#dfe7ea';g.fillRect(55,Y(y),w-74,1);g.fillStyle='#47616b'}
  let text=[];
  lines.forEach(([label,pairs],i)=>{
   if(!checks[i].checked)return;
   g.beginPath();g.strokeStyle=colors[i];g.lineWidth=1.5;
   for(const [x,y] of pairs)g.lineTo(X(x),Y(y));g.stroke();
   if(cursor!==undefined){let [x,y]=pairs.reduce((a,b)=>Math.abs(X(a[0])-cursor)<Math.abs(X(b[0])-cursor)?a:b);
    if(cursor<X(pairs[0][0])-1||cursor>X(pairs.at(-1)[0])+1)return;
    g.fillStyle=colors[i];g.beginPath();g.arc(X(x),Y(y),4,0,2*Math.PI);g.fill();text.push(label+' ('+x.toFixed(3)+', '+y.toFixed(4)+')')}
  });out.textContent=text.join('   ')||'　';
 }
 c.onpointermove=e=>draw(e.offsetX);c.onpointerleave=()=>draw();for(const check of checks)check.onchange=()=>draw();
 new ResizeObserver(()=>draw()).observe(c);draw();
}
</script></html>"""
(folder/"report.html").write_text(html.replace("EXTRA",extra).replace("TABLE",table).replace("DATA",json.dumps(plots,separators=(",",":"))),encoding="utf8")
