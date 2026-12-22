using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace EONStudio;

internal sealed record ImageSpatial(double[] Origin,double[][] Direction);
internal sealed record CtaNode(int Id,int Degree,double[] Point)
{
    public override string ToString()=>$"N{Id}  ·  {string.Join(", ",Point.Select(p=>p.ToString("F1")))}";
}
internal sealed record CtaSection(int Id,double[] Point,double S,double Half,double[] Radii,double Area,int Clipped,int Lumen);
internal sealed record Contact(int Id,double[] Point,double Area,int Branch,int[] Pair,double Distance)
{
    public override string ToString()=>$"T{Id}  ·  B{Branch}  ·  {Area:F2} mm²";
}
internal sealed record CtaBranch(int Id,int Start,int End,double Length,CtaSection[] Sections)
{
    public override string ToString()=>$"B{Id}    N{Start} — N{End}     {Length:F1} mm";
}
internal sealed record CtaStats(int Components,int Excluded,int Added);
internal sealed record CtaStudy(CtaNode[] Nodes,CtaBranch[] Branches,CtaStats Stats,int Pixels,JsonElement[] Removed,int Cycles,Contact[] Contacts)
{
    internal static CtaStudy Read(string folder)
    {
        var path=Path.Combine(folder,"study.json");
        if(new FileInfo(path).Length>4_000_000)throw new InvalidDataException("截面数据过大");
        var data=JsonSerializer.Deserialize<CtaStudy>(File.ReadAllBytes(path),
            new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
        var sections=data.Branches.SelectMany(b=>b.Sections).ToArray();
        if(data.Pixels!=97||sections.Length is <2 or >512||data.Nodes.Count(n=>n.Degree==1)<2||
            data.Cycles!=data.Branches.Length-data.Nodes.Length+1||data.Contacts.Length>64||
            sections.Where((s,i)=>s.Id!=i||s.Half<=0||s.Radii.Length!=24||s.Radii.Any(r=>r<=0)).Any()||
            new FileInfo(Path.Combine(folder,"sections.bin")).Length!=sections.Length*97*97)
            throw new InvalidDataException("截面与切片数据不匹配");
        return data;
    }
}

internal partial class SuiteWindow
{
    bool bifurcation,canSeed,loopExample,blindExample;
    void CtaExample(object sender,RoutedEventArgs e)=>Select("",true);
    void BlindExample(object sender,RoutedEventArgs e)
    {
        LoopExample(sender,e);blindExample=true;
        SourceName.Text="合成夹层  ·  假腔盲端与回接侧支";
        Hint.Text="按 F5 后打开血管重建，复核 T1。此示例请选 N1 入口，并在设置盲端中勾选假腔末端 N5。";
    }
    void LoopExample(object sender,RoutedEventArgs e)
    {
        Select("");loopExample=true;
        SourceName.Text="合成夹层  ·  双交通口与回接侧支";
        Seed.Text="0,0,39.2";FalseSeed.Text="12.6,0,39.2";
        Dual.IsChecked=true;UpdateAnatomy();
        Hint.Text="按 F5 显示双腔，再提取中心线。核对两处候选交通口后生成带回路的模型。";
    }
    void SwitchAnatomy(object sender,RoutedEventArgs e)
    {
        UpdateAnatomy();
        if(result!=null&&canSeed)StaleSegmentation();
    }
    void UpdateAnatomy()
    {
        bool dual=Dual.IsChecked==true;
        if(dual){Loops.IsChecked=true;ClosingRadius.Text="0";}
        Loops.IsEnabled=ClosingRadius.IsEnabled=!dual;
        SecondLumen.Visibility=VisibleIf(dual);
        SeedLabel.Text=dual?"真腔种子  ·  LPS (mm)":"种子坐标  ·  LPS (mm)";
        SeedHelp.Text=dual?"先用普通模式分割。Shift + 单击选真腔，Ctrl + 单击选假腔。多组坐标用分号隔开，再按 F5。":
            "在切片上 Shift + 单击选种子，再按 F5。留空保留阈值内的全部体素。";
        GestureHint.Text=dual?"滚轮翻层  ·  Shift 选真腔  ·  Ctrl 选假腔":"滚轮翻层   ·   Shift + 单击选种子   ·   双击绘图";
    }
    void StaleSegmentation()
    {
        Vascular.IsEnabled=false;Handoff.Visibility=Visibility.Collapsed;
        Status.Text="当前显示的是上次分割。按 F5 重新计算后可提取中心线。";
    }
    void PickSeed(Point p,bool second=false)
    {
        if(result is not {Spatial:{ } spatial} data||Picture.Source==null||
            p.X<0||p.Y<0||p.X>=Picture.ActualWidth||p.Y>=Picture.ActualHeight)return;
        if(!canSeed){Status.Text="历史结果仅供重建。需要重分割时请先载入原始影像";return;}
        int axis=2-Plane.SelectedIndex,x=axis==0?1:0,y=axis==2?1:2;
        int[] indices=new int[3];
        indices[axis]=(int)Slice.Value;
        indices[x]=(int)(p.X/Picture.ActualWidth*data.Shape[x]);
        indices[y]=(int)(p.Y/Picture.ActualHeight*data.Shape[y]);
        try{
            var lps=Enumerable.Range(0,3).Select(i=>spatial.Origin[i]+Enumerable.Range(0,3)
                .Sum(j=>spatial.Direction[i][j]*indices[j]*data.Spacing[j]));
            var text=string.Join(",",lps.Select(v=>v.ToString("G12",CultureInfo.InvariantCulture)));
            setting=true;(second?FalseSeed:Seed).Text=text;setting=false;
            StaleSegmentation();
            Status.Text="已选种子 "+text+" mm。按 F5 重新分割后再重建";
        }catch(Exception ex){setting=false;Failure(ex);}
    }
    async void ReviewVessels(object sender,RoutedEventArgs e)
    {
        if(result==null||running!=null)return;
        var sourceResult=result;
        using var cts=running=new();
        Busy(true);
        try{
            Status.Text="正在提取中心线并沿血管正交重切…";
            var editor=await AnalyzeCta(sourceResult,cts.Token);
            editor.Owner=this;editor.Show();
            Status.Text="已提取中心线。请核对端点方向及分叉附近的截面";
        }catch(OperationCanceledException){Status.Text="已取消提取";}
        catch(Exception ex){Failure(ex);}
        finally{running=null;Busy(false);}
    }
    async Task<CtaWindow> AnalyzeCta(SuiteResult data,CancellationToken token)
    {
        var parent=Path.GetFullPath(Root.Text);
        var folder=Path.Combine(parent,"CTA-"+Guid.NewGuid().ToString("N")[..12]);
        var req=new{module="sections",source=data.Folder,dual=data.Dual,loops=Loops.IsChecked==true,interval=BoundarySignal.Number(Interval.Text),
            spur=BoundarySignal.Number(Spur.Text),closing=data.Dual?0:BoundarySignal.Number(ClosingRadius.Text)};
        await SuiteRunner.Execute(folder,req,token);
        var study=await Task.Run(()=>CtaStudy.Read(folder),token);
        token.ThrowIfCancellationRequested();
        return new CtaWindow(folder,study,data);
    }
    internal static async Task<SuiteWindow> OpenCtaMesh(string recipe)
    {
        var window=new SuiteWindow(SuiteModule.All.Single(m=>m.Key=="mesh"),recipe);
        if(window.source!=recipe)throw new InvalidDataException("请检查 eonmesh.json 与 lumen.npz 是否存在");
        window.Root.Text=Path.GetDirectoryName(recipe)!;
        window.Show();
        await window.RunJob();
        if(window.result!=null){
            window.Overlay.IsChecked=false;
            window.Draw();
        }
        return window;
    }
}

public partial class MainWindow
{
    internal static Graph CtaGraph(string folder)
    {
        string file=Path.Combine(folder,"tree1d.json");
        if(new FileInfo(file).Length>4_000_000)throw new InvalidDataException("CTA 模型过大");
        var tree=JsonNode.Parse(File.ReadAllBytes(file))!;
        if(tree["solver_units"]?.ToString()!="m"||tree["geometry_units"]?.ToString()!="mm")
            throw new InvalidDataException("请核对 CTA 坐标及半径单位");
        var net=new JsonArray();
        foreach(var s in tree["segments"]!.AsArray()){
            double l=TreeModel.Value(s!["L"]),p=TreeModel.Value(s["Rp"]),d=TreeModel.Value(s["Rd"]);
            if(!(l>0&&p>0&&d>0))throw new InvalidDataException("段长和半径须为正数");
            // Explicit, editable research assumptions. CTA supplies geometry only.
            net.Add(new JsonObject{
                ["label"]=s["label"]!.ToString(),["sn"]=s["sn"]!.GetValue<int>(),["tn"]=s["tn"]!.GetValue<int>(),
                ["L"]=l,["Rp"]=p,["Rd"]=d,["M"]=Math.Clamp((int)Math.Ceiling(l/.0015),3,4000),
                ["E"]=500000,["h0"]=.05*(p+d),["Pd"]=10000,["Pext"]=0,["R_proximal"]=0,
                ["R_distal"]=0,["gamma_profile"]=2,["wellBalancedArtery"]=true});
        }
        TreeModel.ValidateTopology(net);
        var ports=TreeModel.Ports(net);
        bool paired=tree["axial"]?.GetValue<bool>()==true&&
            (tree["ends"] is JsonArray ends?ends[0]?.ToString()=="port":ports.Count==4);
        if(ports.Count(x=>x.Inlet)!=(paired?2:1)||ports.Count!=tree["ports"]!.AsArray().Count)
            throw new InvalidDataException("端口与分割结果不一致");
        var states=new JsonArray();
        var closed=tree["ports"]!.AsArray().Where(p=>p!["closed"]?.GetValue<bool>()==true)
            .Select(p=>p!["node"]!.GetValue<int>()).ToHashSet();
        if(closed.Any(id=>!ports.Any(p=>p.Number==id&&!p.Inlet)))
            throw new InvalidDataException("盲端与 1D 末端不对应");
        foreach(var port in ports){
            var vessel=net.Single(s=>s!["label"]!.ToString()==port.Label)!;
            vessel[port.Inlet?"inlet":"outletType"]="external";
            var bc=port.Inlet?new BoundarySignal("Pa","linear",1,
                "time_s,value\n0,10000\n0.04,10025\n0.08,10000\n0.2,10000",null):
                closed.Contains(port.Number)?new BoundarySignal("m³/s","linear",1,"",0):
                new BoundarySignal("Pa","linear",1,"",10000);
            states.Add(new JsonArray(port.Key,bc.Encode()));
        }
        var config=new JsonObject{["network"]=net,["solver"]=new JsonObject{["couplingConservativeJunctions"]=true}};
        var trial=new JsonObject{["id"]="CTA_1",["duration"]=.2,["steps"]=200,["maxDt"]="",
            ["focus"]=ports.First(p=>p.Inlet).Key,["states"]=states};
        var parameters=new JsonObject{["config"]=config,["trial"]=trial};
        TreeModel.Validate(parameters,false);
        var g=new Graph{Settings=new JsonObject{["rho"]=1060,["mu"]=.004,["cfl"]=.4,["hr"]=60}};
        g.Nodes.Add(new Block("CTA_1",TreeModel.Kind,new Point(48,52),parameters));
        return g;
    }
    internal static void OpenCtaGraph(string file)
    {
        var graph=Graph.Load(file);
        var window=new MainWindow();
        window.LoadGraph(graph,null);
        window.Show();
        window.Message("已载入 CTA 几何副本。壁厚、弹性与边界为研究示例，请双击血管树核对后求解");
    }
}
