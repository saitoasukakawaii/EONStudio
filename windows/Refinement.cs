using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed record StudyLevel(string Id,double Step,int Cells,int Cycles,int Accepted,int Substeps,bool Ready);
internal sealed record StudyCurve(string Id,string Caption,string Unit,double[] Values);
internal sealed record StudyDifference(string Axis,string Pair,string Mesh,double Delta,double? Percent,double? Order,bool Ready)
{
    public string Peak=>Percent.HasValue?$"{Percent:G4}%":"无参考峰值";
    public string Rate=>Order.HasValue?$"{Order:F2}":"—";
}
internal sealed record StudySeries(string Name,string Caption,string Unit,List<StudyDifference> Rows)
{
    public string Label=>Caption+"  ["+Unit+"]";
    public bool Pass(double limit)=>Rows.All(r=>r.Ready&&r.Percent!=null)&&
        (Rows[1].Delta==0||Rows[1].Delta<Rows[0].Delta)&&(Rows[3].Delta==0||Rows[3].Delta<Rows[2].Delta)&&
        Rows[1].Percent<=limit&&Rows[3].Percent<=limit;
    public string Verdict(double limit){
        if(Rows.Any(r=>!r.Ready))return "存在未收敛的周期任务，暂不判定";
        if(Rows.Any(r=>r.Percent==null))return "参考峰值为零，检查绝对差";
        var issues=new List<string>();
        foreach(int i in new[]{1,3}){
            if(Rows[i].Delta>0&&Rows[i].Delta>=Rows[i-1].Delta)issues.Add(Rows[i].Axis+"差值未减小");
            else if(Rows[i].Percent>limit)issues.Add(Rows[i].Axis+"差值超过阈值");
        }
        return issues.Count==0?"时间和空间的末次差值均通过筛查":string.Join(" · ",issues);
    }
}
internal sealed record Refinement(List<StudyLevel> Levels,List<StudySeries> Channels,string Folder)
{
    // All runs originate from the same saved editor snapshot. Never change
    // the live graph or continue a refinement from a previous final beat.
    internal static Graph Level(byte[] source,int time,int space,out int cells,out double h,out int bins)
    {
        var graph=Graph.Restore(source);
        if(ZeroSolver.Applies(graph)||TreeRun.Standalone(graph))
            throw new InvalidDataException("请打开含 0D 回路与 1D 血管的耦合工程");
        var s=graph.Settings;
        s.Remove("adaptive");
        double Value(string key,double fallback)=>s[key]==null?fallback:TreeModel.Value(s[key]);
        var p=s["periodic"];
        int phases=p==null?1:p["phases"]?.GetValue<int>()??40;
        double interval=p==null?Value("duration_s",.02):60/Value("hr",75)/phases;
        double requested=Value("macro_dt_s",.0004);
        if(!(interval>0&&requested>0&&interval/requested<=100000))throw new InvalidDataException("请检查时间网格");
        bins=(int)Math.Ceiling(interval/requested);
        h=interval/(bins*time);
        // One representable increment avoids adding a spurious window on division.
        s["macro_dt_s"]=Math.BitIncrement(h);
        int total=0;
        void Refine(JsonNode parameters){
            int m=checked(parameters["M"]!.GetValue<int>()*space);
            if(m>4000)throw new InvalidDataException("加密后单根血管超过 4,000 个网格");
            total=checked(total+m);parameters["M"]=m;
        }
        foreach(var b in graph.Nodes.Where(JointNetwork.Vessel)){
            if(b.IsTree)foreach(var v in TreeModel.Vessels(b.Parameters))Refine(v!);
            else Refine(b.Parameters);
        }
        if(total>20000)throw new InvalidDataException("加密后的 1D 网格数超过耦合上限 20,000");
        if(p==null&&bins*time>100000||p!=null&&(long)bins*time*phases*(p["max_cycles"]?.GetValue<int>()??60)>200000)
            throw new InvalidDataException("加密后的时间步数超出任务预算，请缩短工况或减少最大拍数");
        cells=total;
        return graph;
    }
    static StudyCurve[] Curves(Result result,int bins){
        var set=result.Traces.Where(t=>t.Name.StartsWith("p_EON_")||t.Name.StartsWith("q_d")||
            t.Name.EndsWith(" · P")||t.Name.Contains("_bed_")&&(t.Name.EndsWith("_in")||t.Name.EndsWith("_pc")||t.Name.EndsWith("_delta_v"))).ToArray();
        if(set.Length==0)throw new InvalidDataException("没有可比较的接口量");
        if(result.Periodic)return set.Select(t=>new StudyCurve(t.Name,t.Caption,t.Unit,t.Y)).ToArray();
        // Align endpoint pressures and integrate interval mean flow before
        // comparing. A rejected/retried step must not shift the indices.
        double end=set[0].X[^1];
        return set.Select(t=>{
            double[] y=new double[bins];int k=0;double start=0,previous=0;
            for(int j=0;j<bins;j++){
                double stop=end*((j+1d)/bins),sum=0;
                while(k<t.X.Length&&t.X[k]<=stop+1e-12*end){
                    sum+=(t.X[k]-previous)*t.Y[k];previous=t.X[k++];
                }
                if(k==0||Math.Abs(previous-stop)>1e-12*end)throw new InvalidDataException("瞬态网格未对齐");
                y[j]=t.Unit=="m³/s"?sum/(stop-start):t.Y[k-1];start=stop;
            }
            return new StudyCurve(t.Name,t.Caption,t.Unit,y);
        }).ToArray();
    }
    internal static async Task<Refinement> Run(byte[] source,Tools tools,string folder,IProgress<string>? progress,CancellationToken token,int substeps=4)
    {
        var plans=new[]{("T1",1,1),("T2",2,1),("T4",4,1),("X2",4,2),("X4",4,4)};
        _=Level(source,4,4,out _,out _,out _);
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder,"original.eon"),source,token);
        List<StudyLevel> levels=[];List<StudySeries> series=[];
        Dictionary<string,StudyCurve>? prior=null;
        int index=0;
        foreach(var (id,t,x) in plans){
            token.ThrowIfCancellationRequested();
            var graph=Level(source,t,x,out int cells,out double dt,out int bins);
            progress?.Report($"第 {index+1} / 5 组     {id}    ·    {dt*1000:G5} ms    ·    {cells:N0} 个网格");
            var dir=Path.Combine(folder,id);
            graph.Settings["study_substeps"]=substeps;
            var plan=MixedDrivers.Compile(graph);
            var result=await Runner.Run(tools,plan.Model,dir,false,(_,_)=>{},token,plan.Drivers,plan.Editor)
                ??throw new InvalidDataException("未返回收敛验证结果");
            int accepted=result.Audit==null?result.Traces[0].X.Length:(int)result.Audit.Rows[^1].Accepted;
            int cycles=result.Audit?.Rows.Count??0;
            var good=result.Audit?.Converged??!result.Periodic;
            if(accepted!=bins*t*(result.Periodic?cycles*result.Traces[0].X.Length:1))
                throw new InvalidDataException(id+" 发生额外重试，无法按固定网格比较。请增加 1D 子步数或减小耦合步长");
            if(result.Periodic){
                int domains=JsonNode.Parse(File.ReadAllBytes(Path.Combine(dir,"manifest.json")))!["domains"]!.AsArray()
                    .Count(domain=>domain!["dimension"]!.ToString()=="1d");
                int checkedSteps=0;
                foreach(var line in File.ReadLines(Path.Combine(dir,"output","periodic_windows.csv")).Skip(1)){
                    token.ThrowIfCancellationRequested();
                    var row=line.Split(',');
                    if(row[7]!="1d")continue;
                    if(int.Parse(row[8],CultureInfo.InvariantCulture)!=substeps)
                        throw new InvalidDataException("各级 1D 子步数不一致");
                    checkedSteps++;
                }
                if(checkedSteps!=domains*accepted)throw new InvalidDataException("缺少 1D 子步记录");
            }
            levels.Add(new(id,dt,cells,cycles,accepted,substeps,good));
            var current=Curves(result,bins).ToDictionary(c=>c.Id);
            if(prior==null){
                series=current.Values.OrderByDescending(c=>c.Id.EndsWith("_bed_arterial_in")).Select(c=>new StudySeries(c.Id,c.Caption,c.Unit,[])).ToList();
            }else foreach(var s in series){
                token.ThrowIfCancellationRequested();
                if(!current.TryGetValue(s.Name,out var next)||s.Unit!=next.Unit||next.Values.Length!=prior[s.Name].Values.Length)
                    throw new InvalidDataException("比较通道或网格不一致");
                double peak=0,delta=0;
                var first=prior[s.Name].Values;
                for(int j=0;j<first.Length;j++){
                    peak=Math.Max(peak,Math.Abs(next.Values[j]));
                    delta=Math.Max(delta,Math.Abs(next.Values[j]-first[j]));
                }
                if(!double.IsFinite(delta))throw new InvalidDataException("误差超出数值范围");
                double? rate=index%2==0&&delta>0&&s.Rows[^1].Delta>0?Math.Log2(s.Rows[^1].Delta)-Math.Log2(delta):null;
                string axis=index<=2?"时间":"空间";
                var a=levels[^2];
                string mesh=index<=2?$"{a.Step*1000:G5} → {dt*1000:G5} ms":$"{a.Cells} → {cells} 格";
                s.Rows.Add(new(axis,a.Id+" → "+id,mesh,delta,peak>0?100*(delta/peak):delta==0?0:null,rate,a.Ready&&good));
            }
            prior=current;index++;
        }
        var report=new Refinement(levels,series,folder);
        var data=new StringBuilder("channel,unit,axis,levels,max_abs,percent_of_fine_peak,observed_order,both_ready\n");
        foreach(var s in series)foreach(var r in s.Rows)
            data.AppendLine(FormattableString.Invariant($"{s.Name},{s.Unit},{r.Axis},{r.Pair},{r.Delta:R},{r.Percent:R},{r.Order:R},{r.Ready}"));
        await File.WriteAllTextAsync(Path.Combine(folder,"differences.csv"),data.ToString(),Encoding.UTF8,token);
        await File.WriteAllTextAsync(Path.Combine(folder,"levels.json"),JsonSerializer.Serialize(levels),token);
        return report;
    }
}
