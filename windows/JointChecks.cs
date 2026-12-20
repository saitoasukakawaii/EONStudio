using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace EONStudio;

public partial class MainWindow
{
    async Task CheckJoint(string folder,Func<FrameworkElement,string,Task> capture)
    {
        foreach(var sample in new[]{"series","pairedMultiWK","pairedTree"}){
            LoadJoint(sample);FitLater();
            var saved=Path.Combine(folder,sample+".eon");
            Project.Save(saved,graph.Export());
            var again=Graph.Load(saved);
            var body=JointNetwork.Compile(again);
            Check(again.Export().SequenceEqual(graph.Export()),"joint round trip");
            var waves=body["waves"]!.AsArray();
            if(sample=="series"){
                Check(body["config"]!["network"]!.AsArray().Count==12&&waves.Count==4,"merged internal junction");
            }else{
                var artery=waves.Single(w=>w!["kind"]!.ToString()==sample)!;
                var vein=waves.Single(w=>w!["kind"]!.ToString()=="return")!;
                Check(artery["node"]!.ToString()==vein["artery"]!.ToString()&&vein["node"]!.ToString()==artery["vein"]!.ToString(),"paired endpoints");
                Tree.SelectedItem=graph.Nodes.Single(n=>JointNetwork.Pair(n.Kind));
                var link=again.Edges.Last();again.Disconnect.Execute(link);
                bool rejected=false;
                try{JointNetwork.Compile(again);}catch(InvalidDataException){rejected=true;}
                Check(rejected,"unpaired venous return");
                again.Connect.Execute(((object)link.B,(object)link.A));
                Check(JsonNode.DeepEquals(body,JointNetwork.Compile(again)),"reversed paired link");
            }
            await capture((FrameworkElement)Content,sample);
            var dir=Path.Combine(folder,sample);
            var result=await Task.Run(()=>TreeRun.Run(body,File.ReadAllBytes(saved),dir,default));
            Check(result.Traces.Count==12&&result.Traces.All(t=>t.Y.All(double.IsFinite)),"joint channels "+sample);
            Check(result.Traces.Any(t=>t.Y.Max()!=t.Y.Min()&&t.Unit=="m³/s"),"steady joint output");
            if(sample=="pairedMultiWK"){
                DisplayResult(result,dir,false,true);
                await capture((FrameworkElement)Content,"paired-result");
            }
        }

        async Task<string> Solve(Graph g,string name,int expected){
            var plan=MixedDrivers.Compile(g);
            Check(plan.Drivers.Count==expected,"driver count "+name);
            var path=Path.Combine(folder,name);
            var solved=await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,plan.Model,path,false,(_,_)=>{},default,plan.Drivers,plan.Editor));
            Check(solved!=null&&solved.Traces.Count>0&&RunArchive.Open(path,default).Traces.Count==solved.Traces.Count,"mixed archive "+name);
            Check(File.ReadAllBytes(Path.Combine(path,"editor.eon")).SequenceEqual(g.Export()),"source graph changed");
            var balances=File.ReadLines(Path.Combine(path,"output","ledger.csv")).Skip(1)
                .Select(s=>s.Split(',').Select(Result.Number).ToArray()).ToArray();
            Check(balances.Length>0&&balances.All(row=>Math.Abs(row[^1])<1e-13),"volume ledger "+name);
            return path;
        }
        LoadJoint("jointLoop");FitLater();await capture((FrameworkElement)Content,"joint-loop");
        var joint=await Solve(graph,"joint-loop",3);
        var receipt=JsonNode.Parse(File.ReadAllText(Path.Combine(joint,"manifest.json")))!;
        var network=receipt["domains"]!.AsArray().Single(d=>d!["dimension"]!.ToString()=="1d")!;
        Check(network["config"]!["network"]!.AsArray().Count==12,"joint trees were split");
        Check(network["drives"]![0]!["kind"]!.ToString()=="velocity","velocity missing in full circuit");
        LoadJoint("loop");FitLater();await capture((FrameworkElement)Content,"loop");
        var loop=await Solve(graph,"loop",2);
        var trajectory=File.ReadLines(Path.Combine(loop,"output","lumped.csv")).Skip(1)
            .Select(l=>l.Split(',')).Where(v=>v[2]=="Reservoir"&&v[3]=="pressure_pa").Select(v=>Result.Number(v[4])).ToArray();
        Check(trajectory.Max()-trajectory.Min()>100,"missing time-dependent reference");
        foreach(var kind in new[]{"BC_pressure","BC_flow","BC_velocity"}){
            var pulse=Graph.Load(Project.Asset("pulse.eon"));
            var initial=pulse.Nodes.Single(b=>b.Id=="inlet");
            pulse.Delete(initial);
            var proximal=pulse.Nodes.Single(b=>b.Id=="proximal");
            bool direct=kind=="BC_velocity";
            if(direct)pulse.Delete(proximal);
            var spec=kind switch{
                "BC_pressure"=>new BoundarySignal("mmHg","linear",1,"0,85\n0.004,93\n0.008,85",null),
                "BC_flow"=>new BoundarySignal("mL/s","linear",1,"0,12\n0.004,14\n0.008,12",null),
                _=>new BoundarySignal("cm/s","linear",1,"0,2\n0.004,4\n0.008,2",null)};
            var inlet=new Block("Drive",kind,initial.Location,spec.Encode());
            pulse.Nodes.Add(inlet);
            pulse.Connect.Execute(((object)inlet.Output,(object)(direct?pulse.Nodes.Single(b=>b.Kind=="Vessel1D").Left:proximal.Left)));
            var dir=await Solve(pulse,"mixed-"+kind,1);
            if(direct){
                pulse.Settings["hr"]=300d;
                pulse.Settings["periodic"]=new JsonObject{["phases"]=10,["max_cycles"]=2,["consecutive"]=1};
                inlet.Parameters=new BoundarySignal("cm/s","linear",1,"0,2\n0.1,4\n0.2,2",null).Encode();
                var plan=MixedDrivers.Compile(pulse);
                var periodic=Path.Combine(folder,"periodic-drive");
                var history=await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,plan.Model,periodic,false,(_,_)=>{},default,plan.Drivers,plan.Editor));
                var receiptPath=Path.Combine(periodic,"output","periodic.json");
                double residual=TreeModel.Value(JsonNode.Parse(File.ReadAllText(receiptPath))!["global_budget_m3"]);
                Check(history?.Periodic==true&&Math.Abs(residual)<1e-11,"periodic source balance "+residual);
            }
            if(kind=="BC_pressure"){
                var p=File.ReadLines(Path.Combine(dir,"output","lumped.csv")).Skip(1)
                    .Select(l=>l.Split(',')).Where(v=>v[2]=="Drive"&&v[3]=="pressure_pa").Select(v=>Result.Number(v[4])).ToArray();
                Check(Math.Abs(p.Max()/133.322387415-93)<1e-6,"pressure drive amplitude");
            }
            if(kind=="BC_flow"){
                var supplied=File.ReadLines(Path.Combine(dir,"output","ledger.csv")).Skip(1)
                    .Select(l=>Result.Number(l.Split(',')[5])).Where(x=>x>0).Sum();
                Check(Math.Abs(supplied-13e-6*.008)<1e-13,"flow volume integration");
            }
        }
    }
}
