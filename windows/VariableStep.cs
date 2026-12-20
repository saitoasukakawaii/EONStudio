using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

// This extension belongs to Studio's mixed solver. Validate a private
// copy before handing legacy v2 fields to the parameter/catalog DLL.
internal sealed record VariableStep(int Count,int Rejected,double Min,double Max,double Worst)
{
    public string Summary=>$"自适应 {Count:N0} 步 · 拒绝 {Rejected} 次 · {Min*1e3:G4}–{Max*1e3:G4} ms";
    internal static JsonObject Defaults()=>new(){["pressure_abs_pa"]=1.0,["volume_abs_m3"]=1e-11,["relative"]=1e-3};
    internal static void ValidateAndDetach(JsonObject input){
        if(input["settings"] is not JsonObject s)return;
        if(s.ContainsKey("study_substeps")){
            if(s.ContainsKey("adaptive")||s["study_substeps"] is not JsonValue item||!item.TryGetValue<int>(out int n)||n is <2 or >512)
                throw new InvalidDataException("收敛验证的 1D 子步数无效");
            s.Remove("study_substeps");
        }
        if(!s.ContainsKey("adaptive"))return;
        if(s["adaptive"] is not JsonObject a||a.Count!=3)throw new InvalidDataException("自适应控制参数不完整");
        foreach(string k in Defaults().Select(p=>p.Key)){
            if(a[k] is not JsonValue field||field.GetValueKind()!=System.Text.Json.JsonValueKind.Number)
                throw new InvalidDataException("自适应参数无效 "+k);
            double x=Result.Number(field.ToString());
            if(k=="relative"?x<0||x>.1:x<=0)throw new InvalidDataException("自适应容差超出范围 "+k);
        }
        s.Remove("adaptive");
    }
    internal static VariableStep Read(string output,JsonNode settings,CancellationToken token){
        var periodic=settings["periodic"]!=null;
        var receipt=JsonNode.Parse(File.ReadAllBytes(Path.Combine(output,periodic?"periodic.json":"complete.json")))!;
        var end=periodic?receipt["period_s"]!.GetValue<double>()*receipt["cycles"]!.GetValue<int>():settings["duration_s"]!.GetValue<double>();
        using var reader=File.OpenText(Path.Combine(output,"adaptive.csv"));
        if(reader.ReadLine()!="t0_s,t1_s,dt_s,estimated_error,rejected_steps,newton_iterations")
            throw new InvalidDataException("自适应步长记录表头不正确");
        int count=0,rejected=0;
        double t=0,min=double.PositiveInfinity,max=0,worst=0;
        while(reader.ReadLine() is string line){
            token.ThrowIfCancellationRequested();
            var row=line.Split(',');
            if(row.Length!=6||++count>200000||Result.Number(row[0])!=t||
               !int.TryParse(row[4],out var retries)||retries is <0 or >5||!int.TryParse(row[5],out int iterations)||iterations<0)
                throw new InvalidDataException("自适应步长记录无效");
            double next=Result.Number(row[1]),h=Result.Number(row[2]),error=Result.Number(row[3]);
            if(next<=t||next-t!=h||error is <0 or >1)throw new InvalidDataException("自适应接受步时间或误差无效");
            t=next;rejected+=retries;min=Math.Min(h,min);max=Math.Max(h,max);worst=Math.Max(worst,error);
        }
        if(t!=end||count!=receipt["accepted_steps"]!.GetValue<int>()||
            periodic&&rejected!=receipt["rejected_steps"]!.GetValue<int>())throw new InvalidDataException("自适应记录与回执不一致");
        return new(count,rejected,min,max,worst);
    }
}
