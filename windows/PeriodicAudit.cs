using System.IO;
using System.Text.Json.Nodes;
using static EONStudio.Result;

namespace EONStudio;

internal sealed record BeatCheck(int Cycle,int Stable,double? Worst,int? Phase,string Channel,long Accepted,long Rejected,double Budget);
internal sealed record PeriodicAudit(List<BeatCheck> Rows,int Required,bool Converged)
{
    public string Summary=>Rows[^1] is {Worst:double error} row?
        $"最大归一化误差 {error:G4}   ·   {row.Channel}   ·   相位 {row.Phase}":"首拍仅作基准";

    // Audit the raw previous beat, not the chart's visible/converted data.
    internal static PeriodicAudit Read(string dir,JsonNode ctl,List<Trace> traces,CancellationToken token)
    {
        string FileOf(string file)=>Path.Combine(dir,"periodic_"+file);
        var meta=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"periodic.json")))!;
        static void Require(bool ok){
            if(!ok)throw new InvalidDataException("周期收敛记录、容差或末两拍波形不一致");
        }
        static bool Same(double a,double b)=>double.IsFinite(a)&&double.IsFinite(b)&&
            Math.Abs(a-b)<=1e-12*Math.Max(1e-18,Math.Max(Math.Abs(a),Math.Abs(b)));
        int cycles=meta["cycles"]!.GetValue<int>(),needed=ctl["consecutive"]!.GetValue<int>();
        var phase=traces[0].X;
        bool converged=meta["converged"]!.GetValue<bool>();
        double rel=ctl["relative"]!.GetValue<double>();
        Require(rel==meta["relative"]!.GetValue<double>()&&rel is >=0 and <=.1&&
            meta["previous_available"]!.GetValue<bool>()==(cycles>1)&&cycles is >=1 and <=200);
        var tolerance=new double[traces.Count];
        using var map=File.OpenText(FileOf("channels.csv"));
        map.ReadLine();
        for(int i=0;i<traces.Count;i++){
            var key=traces[i].Unit switch{
                "Pa"=>"pressure_abs_pa","m³/s"=>"flow_abs_m3_s","m³"=>"volume_abs_m3","m²"=>"area_abs_m2",
                _=>throw new InvalidDataException("未知周期量纲")};
            tolerance[i]=ctl[key]!.GetValue<double>();
            var f=(map.ReadLine()??"").Split(',');
            Require(f.Length==4&&f[0]==traces[i].Name&&Number(f[2])==tolerance[i]&&tolerance[i]>0);
        }
        List<BeatCheck> rows=[];
        using var history=File.OpenText(FileOf("history.csv"));
        Require(history.ReadLine()=="cycle,stable_cycles,worst_scaled_error,worst_phase,worst_channel,accepted_steps,rejected_steps,inventory_change_m3,external_inward_m3,global_budget_m3");
        var names=traces.Select(t=>t.Name).ToHashSet();
        int stable=0;long accepted=0,rejected=0;
        for(int k=1;k<=cycles;k++){
            token.ThrowIfCancellationRequested();
            var f=(history.ReadLine()??"").Split(',');
            Require(f.Length==10&&f[0]==k.ToString());
            double? worst=null;int? worstPhase=null;
            if(k==1)Require(f[2]==""&&f[3]==""&&f[4]=="");
            else{
                worst=Number(f[2]);
                Require(worst>=0&&int.TryParse(f[3],out _)&&names.Contains(f[4]));
                worstPhase=int.Parse(f[3]);
                Require(worstPhase>=1&&worstPhase<=phase.Length);
                stable=worst<=1?stable+1:0;
            }
            Require(f[1]==stable.ToString()&&(stable<needed||k==cycles));
            Require(long.TryParse(f[5],out var next)&&next>=accepted+phase.Length&&next<=200000);
            Require(long.TryParse(f[6],out var failed)&&failed>=rejected);
            accepted=next;rejected=failed;
            var budget=Number(f[9]);
            Require(Same(Number(f[7])-Number(f[8]),budget));
            rows.Add(new(k,stable,worst,worstPhase,f[4],accepted,rejected,budget));
        }
        Require(history.ReadLine()==null&&stable==meta["stable_cycles"]!.GetValue<int>()&&
            (stable==needed)==converged&&accepted==meta["accepted_steps"]!.GetValue<long>()&&
            rejected==meta["rejected_steps"]!.GetValue<long>()&&Same(rows[^1].Budget,meta["global_budget_m3"]!.GetValue<double>()));
        if(cycles==1)Require(meta["worst_scaled_error"]==null);
        else{
            using var previous=File.OpenText(FileOf("previous.csv"));
            Require(previous.ReadLine()=="phase_s,"+string.Join(",",traces.Select(t=>t.Name)));
            double peak=0;int row=0,col=0;
            for(int j=0;j<phase.Length;j++){
                token.ThrowIfCancellationRequested();
                var f=(previous.ReadLine()??"").Split(',');
                Require(f.Length==traces.Count+1&&Number(f[0])==phase[j]);
                for(int i=0;i<traces.Count;i++){
                    double a=traces[i].Y[j],b=Number(f[i+1]);
                    double e=Math.Abs(a-b)/(tolerance[i]+rel*Math.Max(Math.Abs(a),Math.Abs(b)));
                    Require(double.IsFinite(e));
                    if(e>peak){peak=e;row=j;col=i;}
                }
            }
            var final=rows[^1];
            Require(previous.ReadLine()==null&&Same(peak,final.Worst!.Value)&&
                Same(peak,meta["worst_scaled_error"]!.GetValue<double>())&&(peak<=1)==(stable>0)&&
                final.Channel==traces[col].Name&&final.Phase==row+1&&
                row==meta["worst_phase"]!.GetValue<int>()&&col==meta["worst_channel"]!.GetValue<int>());
        }
        return new(rows,needed,converged);
    }
}
