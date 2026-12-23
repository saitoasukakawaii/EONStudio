using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace EONStudio;

internal partial class AortaWindow:Window
{
    sealed class Row
    {
        public int Id;
        public double[][] Path=[];
        public int Parent;
        public bool Conflict;
        public bool Bone;
        public bool SharedSignal;
        public string Name=>(Conflict?"△":"")+(Parent>0?$"B{Id} / {Parent}":"B"+Id);
        public string Reason="";
        public int[]? Suggestion;
        public string? Hint;
        string label="";
        public string Label{get=>label;set{label=value;Changed?.Invoke();}}
        public string Length{get;set;}="";
        public Action? Changed;
        string radius="";
        bool include;
        public string Radius{get=>radius;set{radius=value;Changed?.Invoke();}}
        public bool Include{get=>include;set{include=value;Changed?.Invoke();}}
    }
    readonly string root,study,digest;
    readonly int[] approved;
    int[] supported=[];
    int[] SelectedOpenings=>UseBridges.IsChecked==true&&approved.Length==0?supported:approved;
    string source,volume="",trace="",routeDigest="",model="";
    int nx,ny,nz;
    int[] offset=[];
    double[] pitch=[];
    double[][] line=[];
    Row[] rows=[];
    JsonElement? history;
    Row Branch(int id)=>rows.Single(r=>r.Id==id);
    sealed record Finding(string Text,double[] Point){public override string ToString()=>Text;}
    readonly List<(double[] Point,int Color)> evidencePoints=[];
    readonly int[] endSuggestions=new int[2];
    Finding? active;
    byte[] pixels=[],mip=[],labels=[];
    static readonly int[] ColorsByLabel=[0,0x15D7B1,0xFF922E,0xBD79FF,0x468AFF,0xFF285A,0x35CBDD,0xFFD040,0xFF2020,0xEC558F];
    CancellationTokenSource? work;
    internal AortaWindow(string root,string study,string digest,int[] approved,string source,string series)
    {
        this.root=root;this.study=study;this.digest=digest;this.approved=approved;
        this.source=Directory.Exists(source)?source:"";
        InitializeComponent();
        Series.Text=series;
        foreach(var box in new[]{Series,Bounds})box.TextChanged+=(_,_)=>ClearVolume();
        foreach(var box in new[]{Up,Down,Targets,Step,Low,ChildrenBox,Organs})box.TextChanged+=(_,_)=>ClearTrace();
        Depth.SelectionChanged+=(_,_)=>ClearTrace();
        AutoOrgans.Click+=(_,_)=>ClearTrace();
        IncludeSuspect.Click+=(_,_)=>ClearTrace();
        ContactLevel.SelectionChanged+=(_,_)=>Changed();
        UseBridges.Click+=(_,_)=>{
            Changed();Status.Text=SelectedOpenings.Length>0?
                "本次将采用主干开口 "+string.Join("、",SelectedOpenings)+"。请逐处复核原层。":"未选择主干开口。";
        };
        foreach(var combo in new[]{StartEnd,StopEnd})combo.SelectionChanged+=(_,_)=>Changed();
        foreach(var box in new[]{Modulus,ClotIds,ClotDensity,ClotPoisson,Attach,Pockets})box.TextChanged+=(_,_)=>Changed();
        ClotLaw.SelectionChanged+=(_,_)=>Changed();
        Closing+=(_,e)=>{if(work!=null){e.Cancel=true;work.Cancel();}};
        Detail.Text=$"已选局部交通口 {approved.Length} 处。";
    }
    void SaveGuide(object sender,RoutedEventArgs e){
        var d=new SaveFileDialog{Filter="本机定位记录|*.json",FileName="guides.json"};
        if(d.ShowDialog(this)!=true)return;
        try{
            var spec=new{version=1,series=Series.Text,box=Bounds.Text,proximal=Up.Text,distal=Down.Text,
                targets=Targets.Text,low=Low.Text,step=Step.Text,children=ChildrenBox.Text,organs=Organs.Text,
                autoOrgans=AutoOrgans.IsChecked==true,history=KeepIds.IsChecked==true?history:null,depth=Depth.SelectedIndex+1};
            File.WriteAllBytes(d.FileName,JsonSerializer.SerializeToUtf8Bytes(spec));
            Status.Text="定位已保存。保留在病例目录，勾选的分支与汇合假设需再次复核。";
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void LoadGuide(object sender,RoutedEventArgs e){
        var d=new OpenFileDialog{Filter="本机定位记录|*.json"};
        if(d.ShowDialog(this)!=true)return;
        try{
            if(new FileInfo(d.FileName).Length>1000000)throw new InvalidDataException("定位记录过大");
            var spec=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(d.FileName));
            string Field(string key)=>spec.GetProperty(key).GetString()!;
            var args=new[]{Field("series"),Field("box"),Field("proximal"),Field("distal"),Field("targets"),Field("low"),Field("step")};
            if(spec.GetProperty("version").GetInt32()!=1||Numbers(args[1]).Length!=6||
                args.Skip(2).Take(3).Any(s=>Guides(s).Length>30))throw new InvalidDataException("无效定位记录");
            ClearVolume();
            history=spec.TryGetProperty("history",out var saved)&&saved.ValueKind==JsonValueKind.Object?saved.Clone():null;
            KeepIds.IsChecked=true;
            ChildrenBox.Text=spec.TryGetProperty("children",out var children)?children.GetString():"";
            Organs.Text=spec.TryGetProperty("organs",out var organs)?organs.GetString():"";
            AutoOrgans.IsChecked=!spec.TryGetProperty("autoOrgans",out var auto)||auto.GetBoolean();
            Depth.SelectedIndex=spec.TryGetProperty("depth",out var depth)?Math.Clamp(depth.GetInt32()-1,0,2):2;
            (Series.Text,Bounds.Text,Up.Text,Down.Text,Targets.Text,Low.Text,Step.Text)=
                (args[0],args[1],args[2],args[3],args[4],args[5],args[6]);
            Status.Text="已导入定位。选择同一期 CT 目录，载入后重新复核分支。";
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void ClearVolume(){
        volume="";pixels=mip=[];Trace.IsEnabled=false;Preview.Source=null;ClearTrace();
    }
    void ClearTrace(){
        trace="";line=[];rows=[];Branches.ItemsSource=null;Build.IsEnabled=false;
        StartEnd.SelectedIndex=StopEnd.SelectedIndex=0;Evidence.Text="";ClotIds.Text="";
        Pockets.Text="";Attach.Text="0";
        Events.ItemsSource=null;evidencePoints.Clear();active=null;
        UseEvidence.IsEnabled=false;Array.Clear(endSuggestions);
        supported=[];UseBridges.IsChecked=false;UseBridges.IsEnabled=false;
        Changed();
    }
    void Changed(){Buttons.IsEnabled=Labels.IsEnabled=false;labels=[];model="";Draw();}
    void InvalidateModel(object sender,RoutedEventArgs e)=>Changed();
    void Choose(object sender,RoutedEventArgs e){
        var dlg=new OpenFolderDialog{Title="同一期 CT 所在目录"};
        if(dlg.ShowDialog(this)==true){source=dlg.FolderName;ClearVolume();Status.Text="已选择本地 CT 目录";}
    }
    static int[] Numbers(string s)=>s.Split([',','，',' ','\t'],StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
    static int[][] Guides(string s)=>s.Split(['\r','\n',';','；'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
        .Select(x=>Numbers(x) is {Length:3} p?p:throw new InvalidDataException("每行需要三个坐标")).ToArray();
    static string Coordinates(double[] p)=>string.Join(",",p.Select(x=>(int)Math.Round(x)));
    static int[][] Entries(string text)=>text.Split(['\r','\n',';','；'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(Numbers).ToArray();
    static object[][] ChildGuides(string text)=>Entries(text)
        .Select(p=>p.Length==4?new object[]{p[0],p[1..]}:throw new InvalidDataException("定位需要编号及三个坐标")).ToArray();
    static string EndLabel(JsonElement e)=>e.GetProperty("candidate").GetString() switch {
        "possible_blind_end"=>"疑似盲端","continues_to_cut"=>"延续至切面",
        _=>e.GetProperty("evidence").GetString() switch{
            "bilateral_signal"=>"两侧仍增强，待核","recovery"=>"减弱后恢复，不能判闭合",_=>"证据不足"}};
    static string Junction(JsonElement b)
    {
        var info=b.GetProperty("junction_evidence");
        if(info.TryGetProperty("paired_access",out _))return "两通道均通向父支增强区，父腔待核";
        if(info.TryGetProperty("basis",out var basis)){
            if(basis.GetString()=="discordant")return "开口与路径判断冲突，腔别待核";
            var side=info.GetProperty("attachment").GetProperty("side").GetString()=="FL"?"假":"真";
            return $"开口贴近暂定{side}腔（9 组一致），净供流待核";
        }
        if(info.GetProperty("ostium") is {ValueKind:JsonValueKind.Object} gate&&gate.GetProperty("both_reachable").GetBoolean())
            return "开口两侧均有增强路径，不能区分供流";
        var origin=info.GetProperty("upstream").GetString();
        return b.GetProperty("source_hint").GetString() switch {
            "TL"=>"偏向暂定真腔","FL"=>"偏向暂定假腔","both_possible"=>"两腔分别延续候选",
            "enhanced_path"=>origin switch{"TL"=>"增强连续，上游偏真腔","FL"=>"增强连续，上游偏假腔",_=>"增强连续，腔别待核"},
            _=>info.GetProperty("anchor").ValueKind==JsonValueKind.Number?"两腔路径难区分":"分叉证据不足"};
    }
    void Adopt(object sender,RoutedEventArgs e)
    {
        Branches.CommitEdit();Branches.CommitEdit(DataGridEditingUnit.Row,true);
        int filled=0;
        var combos=new[]{StartEnd,StopEnd};
        for(int i=0;i<2;i++)
            if(combos[i].SelectedIndex==0&&endSuggestions[i]!=0){
                combos[i].SelectedIndex=endSuggestions[i];filled++;
            }
        if(string.IsNullOrWhiteSpace(Pockets.Text)){
            var lines=rows.Where(r=>r.Include&&r.Suggestion!=null)
                .Select(r=>r.Id+","+string.Join(",",r.Suggestion!)).ToArray();
            if(lines.Length>0){Pockets.Text=string.Join(Environment.NewLine,lines);filled+=lines.Length;}
        }
        Status.Text=filled==0?"没有可填的完整建议。请检查勾选项及端部证据，已有设置保持原值。":
            $"已填入 {filled} 项建议。里程根据开口外的追踪段估计，请核对父支连接、破口和两端后生成。";
    }
    static string End(int index)=>index switch{1=>"blind",2=>"port",_=>throw new InvalidDataException("请分别复核近端与远端。")};
    static string Hash(byte[] bytes)=>Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    void Cancel(object sender,RoutedEventArgs e)=>work?.Cancel();
    static string Crossing(JsonElement item){
        if(!item.TryGetProperty("crossing",out var result))return "";
        return result.GetProperty("state").GetString() switch{
            "persistent"=>" · 三档均支持","threshold_sensitive"=>" · 阈值敏感",
            "manual"=>" · 人工标记",_=>" · 尚无连续亮桥"};
    }
    void ReadEvidence(JsonElement record)
    {
        var items=new List<Finding>();
        void Add(string title,JsonElement item){
            if(item.TryGetProperty("intervals_mm",out var intervals)){
                int n=0;
                foreach(var span in item.GetProperty("dual_spans").EnumerateArray()){
                    var mid=(span[0].GetInt32()+span[1].GetInt32())/2;
                    var pos=item.GetProperty("track")[mid].GetProperty("tl_voxel").Deserialize<double[]>()!;
                    var mm=intervals[n++];
                    items.Add(new($"{title} · 暂定双腔 {mm[0].GetDouble():F1}–{mm[1].GetDouble():F1} mm",pos));
                }
            }
            foreach(var section in item.GetProperty("track").EnumerateArray()){
                if(section.TryGetProperty("interpolated",out _))continue;
                if(section.TryGetProperty("tl_voxel",out var tl))evidencePoints.Add((tl.Deserialize<double[]>()!,0x00ED90));
                if(section.TryGetProperty("fl_voxel",out var fl))evidencePoints.Add((fl.Deserialize<double[]>()!,0xFF933E));
            }
            if(item.TryGetProperty("boundaries",out var limits))
            foreach(var limit in limits.EnumerateArray()){
                var point=limit.GetProperty("voxel").Deserialize<double[]>()!;
                string side=limit.GetProperty("side").GetString()=="proximal"?"近":"远";
                string state=limit.GetProperty("state").GetString() switch{
                    "possible_blind_end"=>"盲闭候选","bilateral_signal"=>"双侧仍增强","crossing"=>"跨腔通道候选",
                    "cut"=>"追踪截断","at_parent"=>"接近父支","signal_gap"=>"中断后再现","recovery" or "partial_recovery"=>"增强恢复",_=>"待核"};
                items.Add(new($"{title} · 双腔{side}端 · {state} · 层 {Math.Round(point[2])}",point));
            }
            foreach(var signal in item.GetProperty("events").EnumerateArray()){
                var point=signal.GetProperty("voxel").Deserialize<double[]>()!;
                string kind=signal.GetProperty("kind").GetString() switch{
                    "possible_tear"=>"破口候选",
                    "signal_gap"=>"信号中断",
                    _=>signal.GetProperty("side").GetString()=="proximal"?"近端盲闭候选":"远端盲闭候选"};
                items.Add(new($"{title} · {kind}{Crossing(signal)} · 层 {Math.Round(point[2])}",point));
            }
        }
        Add("主干",record.GetProperty("lumen"));
        int side=0;
        foreach(var end in record.GetProperty("lumen").GetProperty("ends").EnumerateArray()){
            var point=end.GetProperty("voxel").Deserialize<double[]>()!;
            endSuggestions[side]=end.GetProperty("candidate").GetString() switch{
                "possible_blind_end"=>1,"continues_to_cut"=>2,_=>0};
            items.Add(new($"主干{(side++==0?"近端":"远端")} · {EndLabel(end)} · 层 {Math.Round(point[2])}",point));
        }
        foreach(var hole in record.GetProperty("lumen").GetProperty("focal_openings").EnumerateArray()){
            var point=hole.GetProperty("voxel").Deserialize<double[]>()!;
            int id=hole.GetProperty("id").GetInt32();
            string state=approved.Contains(id)?"局部已选":"局部未选";
            items.Add(new($"主干 · 局部破口 {id}{Crossing(hole)} · {state} · 层 {Math.Round(point[2])}",point));
        }
        string[] organs=["","左肾","右肾","肝","脾","肠系膜","椎旁 · 注意骨质干扰"];
        foreach(var candidate in record.GetProperty("automatic_organs").EnumerateArray()){
            var point=candidate.GetProperty("voxel").Deserialize<double[]>()!;
            var name=organs[candidate.GetProperty("organ").GetInt32()];
            items.Add(new($"B{candidate.GetProperty("branch")} · {name}终点候选 · 层 {Math.Round(point[2])}",point));
            evidencePoints.Add((point,0x51ACFF));
            if(candidate.TryGetProperty("extension_voxels",out var path))
                foreach(var p in path.Deserialize<double[][]>()!)evidencePoints.Add((p,0xC6A5FF));
        }
        foreach(var b in record.GetProperty("excluded_branches").EnumerateArray()){
            var check=b.GetProperty("corridor");
            string reason=check.GetProperty("reason").GetString() switch{
                "dense_core"=>"穿入高密度区","sustained_contact"=>"持续贴近高密度区",
                "unsupported_small_branch"=>"小支增强通路不连续",_=>"父支已隔离"};
            if(check.TryGetProperty("shared_parent",out var stem))
                reason+=$"，与 B{stem} 共段 {check.GetProperty("overlap_mm").GetDouble():F1} mm";
            var path=b.GetProperty("voxels").Deserialize<double[][]>()!;
            var point=path[path.Length/2];
            if(b.TryGetProperty("bone",out var risk)&&risk.GetProperty("voxels").GetArrayLength()>0)
                point=risk.GetProperty("voxels")[0].Deserialize<double[]>()!;
            items.Add(new($"B{b.GetProperty("id")} · 已隔离 · {reason}",point));
            evidencePoints.Add((point,0xFF36C9));
        }
        foreach(var b in record.GetProperty("branches").EnumerateArray()){
            if(b.TryGetProperty("bone",out var bone)){
                var risk=bone.GetProperty("voxels").Deserialize<double[][]>()!;
                foreach(var p in risk)evidencePoints.Add((p,0xFF36C9));
                if(risk.Length>0)items.Add(new($"B{b.GetProperty("id")} · 骨性干扰 · {bone.GetProperty("continuous_mm").GetDouble():F1} mm",risk[risk.Length/2]));
            }
            Add("B"+b.GetProperty("id").GetInt32(),b.GetProperty("lumen"));
            var point=b.GetProperty("junction_evidence").GetProperty("voxel").Deserialize<double[]>()!;
            if(b.GetProperty("junction_evidence").TryGetProperty("attachment",out var opening))
                point=opening.GetProperty("voxel").Deserialize<double[]>()!;
            items.Add(new($"B{b.GetProperty("id")} 分叉 · {Junction(b)} · 层 {Math.Round(point[2])}",point));
        }
        Events.ItemsSource=items;Events.IsEnabled=items.Count>0;
    }
    void LocateEvent(object sender,SelectionChangedEventArgs e){
        if(Events.SelectedItem is not Finding f)return;
        active=f;Projection.IsChecked=false;Slice.Value=Math.Round(f.Point[2]);Draw();
        Status.Text=f.Text+"。请对照相邻层，候选不会自动改变求解拓扑。";
    }
    async Task Job(int stage){
        if(work!=null)return;
        using var cts=work=new();
        Body.IsEnabled=false;Stop.Visibility=Visibility.Visible;
        var dir=System.IO.Path.Combine(root,"Aorta-"+Guid.NewGuid().ToString("N")[..12]);
        try{
            if(stage==0){
                ClearVolume();
                if(!Directory.Exists(source))throw new InvalidDataException("请先选择 CT 目录");
                int[] box=Numbers(Bounds.Text);
                if(box.Length!=6)throw new InvalidDataException("请输入六个裁剪端点");
                Status.Text="分块读取 CT 并核对局部序列…";
                await SuiteRunner.Execute(dir,new{module="overview",study,digest,source,series=Series.Text.Trim(),box},cts.Token);
                var f=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dir,"frame.json")));
                int[] shape=f.GetProperty("shape").Deserialize<int[]>()!;
                (nx,ny,nz)=(shape[0],shape[1],shape[2]);
                pitch=f.GetProperty("spatial").GetProperty("spacing").Deserialize<double[]>()!;
                offset=f.GetProperty("offset").Deserialize<int[]>()!;
                var data=await File.ReadAllBytesAsync(Path.Combine(dir,"overview.bin"),cts.Token);
                if(data.Length!=(long)nx*ny*nz)throw new InvalidDataException("体数据尺寸不匹配");
                mip=await Task.Run(()=>{
                    var v=new byte[nx*nz];
                    for(int z=0;z<nz;z++)for(int y=0;y<ny;y++)for(int x=0;x<nx;x++){
                        int k=(nz-1-z)*nx+x;
                        v[k]=Math.Max(v[k],data[(z*ny+y)*nx+x]);
                    }
                    return v;
                });
                pixels=data;volume=dir;Slice.Minimum=offset[2];Slice.Maximum=offset[2]+nz-1;Slice.Value=offset[2]+nz/2;
                Trace.IsEnabled=true;Projection.IsChecked=false;Draw();Status.Text="空间与灰度核对通过。请点选近端入口、弓部途经点和远端出口。";
            }else if(stage==1){
                ClearTrace();Status.Text="正在按增强信号与物理距离追踪主干和候选支路…";
                await SuiteRunner.Execute(dir,new{module="aorta",study,digest,source=volume,proximal=Guides(Up.Text),
                    distal=Guides(Down.Text),targets=Guides(Targets.Text),step=BoundarySignal.Number(Step.Text),low=BoundarySignal.Number(Low.Text),
                    depth=Depth.SelectedIndex+1,children=ChildGuides(ChildrenBox.Text),organs=ChildGuides(Organs.Text),
                    autoOrgans=AutoOrgans.IsChecked==true,includeSuspect=IncludeSuspect.IsChecked==true,
                    history=KeepIds.IsChecked==true?history:null},cts.Token);
                var raw=File.ReadAllBytes(Path.Combine(dir,"routes.json"));
                routeDigest=Hash(raw);
                var f=JsonSerializer.Deserialize<JsonElement>(raw);
                line=f.GetProperty("center").Deserialize<double[][]>()!;
                history=f.GetProperty("history").Clone();
                var association=f.GetProperty("association");
                var evidence=f.GetProperty("lumen");
                ReadEvidence(f);
                var ends=evidence.GetProperty("ends");
                supported=evidence.GetProperty("focal_openings").EnumerateArray()
                    .Where(h=>h.GetProperty("crossing").GetProperty("state").GetString()=="persistent")
                    .Select(h=>h.GetProperty("id").GetInt32()).ToArray();
                UseBridges.IsEnabled=approved.Length==0&&supported.Length>0;
                UseBridges.Content=$"复核后采用三档均支持的主干开口（{supported.Length}）";
                Evidence.Text=$"近端延伸 {ends[0].GetProperty("count")} 层 · {EndLabel(ends[0])}，远端延伸 {ends[1].GetProperty("count")} 层 · {EndLabel(ends[1])}。连续性事件 {evidence.GetProperty("events").GetArrayLength()} 处，局部已选开口 {approved.Length} 处。";
                rows=f.GetProperty("branches").EnumerateArray().Select(b=>new Row{
                    Id=b.GetProperty("id").GetInt32(),Path=b.GetProperty("voxels").Deserialize<double[][]>()!,
                    Parent=b.TryGetProperty("parent",out var parent)?parent.GetInt32():0,
                    Label=b.GetProperty("name").GetString()!,
                    Suggestion=b.GetProperty("suggested_pocket").Deserialize<int[]>(),
                    Hint=b.GetProperty("source_hint").GetString(),
                    Bone=b.TryGetProperty("bone",out _),
                    SharedSignal=b.GetProperty("junction_evidence").GetProperty("ostium") is
                        {ValueKind:JsonValueKind.Object} gate&&gate.GetProperty("both_reachable").GetBoolean(),
                    Conflict=b.GetProperty("lineage").GetString()=="parent_changed",
                    Reason=$"{b.GetProperty("reason")}。{Junction(b)}，双腔候选 {b.GetProperty("lumen").GetProperty("dual_spans").GetArrayLength()} 段",
                    Radius=b.GetProperty("radius").ToString(),
                    Length=b.GetProperty("length").GetDouble().ToString("F1"),Changed=Changed}).ToArray();
                Branches.ItemsSource=rows;trace=dir;Build.IsEnabled=true;Projection.IsChecked=true;Draw();
                UseEvidence.IsEnabled=endSuggestions.Any(i=>i!=0)||rows.Any(r=>r.Suggestion!=null);
                if(!UseEvidence.IsEnabled)Evidence.Text+=" 缺少完整证据，未预填。";
                Status.Text=$"{rows.Length} 条可选，隔离 {f.GetProperty("excluded_branches").GetArrayLength()} 条。沿用 {association.GetProperty("matched")} 个支号，恢复 {association.GetProperty("rerooted").GetArrayLength()} 处分叉。可选支路中父支变化 {rows.Count(r=>r.Conflict)} 处，骨性干扰 {rows.Count(r=>r.Bone)} 条。";
            }else{
                Branches.CommitEdit();Branches.CommitEdit(DataGridEditingUnit.Row,true);
                Changed();Status.Text="正在拼合侧支开口、检查表面碰撞并生成联合模型…";
                foreach(var row in rows.Reverse())if(row.Include&&row.Parent>0)Branch(row.Parent).Include=true;
                Branches.Items.Refresh();
                var selected=rows.Where(r=>r.Include).Select(r=>r.Id).ToArray();
                var radii=rows.Select(r=>BoundarySignal.Number(r.Radius)).ToArray();
                await SuiteRunner.Execute(dir,new{module="aorta_fsi",study,digest,source=trace,volume,routeDigest,selected,
                    approved=SelectedOpenings,radii,ends=new[]{End(StartEnd.SelectedIndex),End(StopEnd.SelectedIndex)},
                    pockets=Entries(Pockets.Text),clotDensity=BoundarySignal.Number(ClotDensity.Text),
                    clotPoisson=BoundarySignal.Number(ClotPoisson.Text),attach=BoundarySignal.Number(Attach.Text),contactLevel=ContactLevel.SelectedIndex,
                    clotLaw=new[]{"linear","neo_hookean","stvk"}[ClotLaw.SelectedIndex],
                    names=rows.Select(r=>r.Label).ToArray(),clots=Numbers(ClotIds.Text),modulus=BoundarySignal.Number(Modulus.Text)},cts.Token);
                string whole=Path.Combine(dir,"whole");
                var bytes=MainWindow.CtaGraph(whole).Export();
                TreeRun.Compile(Graph.Restore(bytes));
                await File.WriteAllBytesAsync(Path.Combine(whole,"cardio.eon"),bytes,cts.Token);
                var f=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dir,"model.json")));
                var raw=await File.ReadAllBytesAsync(Path.Combine(dir,"overlay.bin"),cts.Token);
                if(raw.Length!=pixels.Length||Array.Exists(raw,x=>x>9))throw new InvalidDataException("标签缓存与影像不匹配");
                labels=raw;Labels.IsEnabled=true;Labels.IsChecked=true;
                model=dir;Buttons.IsEnabled=true;Draw();
                var contacts=f.GetProperty("branches").EnumerateArray()
                    .Where(b=>b.GetProperty("pocket").ValueKind==JsonValueKind.Object)
                    .Select(b=>{
                        var inlet=b.GetProperty("feed").GetString() switch{
                            "both"=>"双腔接续","TL"=>"真腔供流","FL"=>"假腔供流",_=>"单腔供流"};
                        int openings=b.GetProperty("pocket").GetProperty("openings").GetArrayLength();
                        return $"B{b.GetProperty("id")} {inlet} · {openings} 处破口";
                    });
                var conflicts=f.GetProperty("branches").EnumerateArray().Where(b=>{
                    var hint=Branch(b.GetProperty("id").GetInt32()).Hint;
                    return hint is "TL" or "FL" or "both_possible" &&
                        b.GetProperty("feed").GetString()!=(hint=="both_possible"?"both":hint);
                }).Select(b=>$"B{b.GetProperty("id")} 建模连接与增强路径提示不同，请复核");
                var alerts=rows.Where(r=>r.Include&&(r.Bone||r.Conflict)).Select(r=>$"B{r.Id}");
                Detail.Text=string.Join("，",contacts.Concat(conflicts));
                foreach(var b in f.GetProperty("branches").EnumerateArray()){
                    var row=Branch(b.GetProperty("id").GetInt32());
                    if(!row.SharedSignal)continue;
                    var chosen=b.GetProperty("feed").GetString() switch{
                        "TL"=>"暂定真腔","FL"=>"暂定假腔","both"=>"双通道",_=>"单通道"};
                    Detail.Text+=$" B{row.Id} 两侧路径均可达，网格采用{chosen}，净供流待核。";
                }
                if(alerts.Any())Detail.Text+=" 需复核骨性干扰或父支变化 "+string.Join("、",alerts);
                Status.Text=$"已生成 {f.GetProperty("segments")} 段 1D 血管、{f.GetProperty("outlets")} 个出口和 {f.GetProperty("cells")} 个四面体。边界条件和材料为试算假设。";
                if(File.Exists(Path.Combine(dir,"thrombus-material.json"))){
                    var report=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dir,"thrombus-material.json")));
                    var hit=report.GetProperty("voxel_check");
                    var surface=report.GetProperty("surface_check");
                    var audit=Path.Combine(dir,"contact-check.json");
                    if(File.Exists(audit)){
                        var check=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(audit));
                        Detail.Text+=$" 补接模型共享面复算，壁 {check.GetProperty("wall_mm2").GetDouble():F5} mm²，瓣 {check.GetProperty("flap_mm2").GetDouble():F5} mm²。";
                    }
                    if(surface.GetProperty("status").GetString()=="sampled"){
                        double p95=surface.GetProperty("reference_to_fsi").GetProperty("p95_mm").GetDouble();
                        double back=surface.GetProperty("fsi_to_reference").GetProperty("p95_mm").GetDouble();
                        Detail.Text+=$" 血栓表面距离 P95，体素至耦合 {p95:F3} mm，反向 {back:F3} mm。";
                    }
                    Status.Text+=$" 血栓体素 / 耦合 {report.GetProperty("mask_mm3").GetDouble():F2} / {report.GetProperty("modeled_mm3").GetDouble():F2} mm³，补接 {report.GetProperty("support_links").GetArrayLength()} 处。回投覆盖 {hit.GetProperty("matched")} / {hit.GetProperty("reference")}，额外 {hit.GetProperty("extra")}。";
                }
            }
        }finally{Body.IsEnabled=true;Stop.Visibility=Visibility.Collapsed;work=null;}
    }
    async Task Run(int stage){try{await Job(stage);}catch(OperationCanceledException){Status.Text="已取消";}catch(Exception e){Status.Text=e.Message;}}
    async void Read(object sender,RoutedEventArgs e)=>await Run(0);
    async void Track(object sender,RoutedEventArgs e)=>await Run(1);
    async void Generate(object sender,RoutedEventArgs e)=>await Run(2);
    void Redraw(object sender,RoutedEventArgs e)=>Draw();
    void Draw(){
        if(pixels.Length==0||Slice.Value<offset[2]||Slice.Value>=offset[2]+nz)return;
        bool proj=Projection.IsChecked==true;
        int height=proj?nz:ny,z=(int)Slice.Value-offset[2];
        int[] pix=new int[nx*height];
        for(int i=0;i<pix.Length;i++)pix[i]=(proj?mip[i]:pixels[z*nx*ny+i])*65793;
        if(!proj&&Labels.IsChecked==true&&labels.Length!=0)
            for(int i=0;i<pix.Length;i++){
                int tag=labels[z*nx*ny+i];
                if(tag>0)pix[i]=((pix[i]&0xfefefe)>>1)+((ColorsByLabel[tag]&0xfefefe)>>1);
            }
        void Dot(double[] p,int color,int r){
            if(!proj&&Math.Abs(p[2]-Slice.Value)>2.5)return;
            int x=(int)Math.Round(p[0]-offset[0]),y=(int)Math.Round(proj?nz-1-p[2]+offset[2]:p[1]-offset[1]);
            for(int j=Math.Max(0,y-r);j<=Math.Min(height-1,y+r);j++)
                for(int i=Math.Max(0,x-r);i<=Math.Min(nx-1,x+r);i++)pix[j*nx+i]=color;
        }
        foreach(var p in line)Dot(p,0x02efdb,2);
        foreach(var b in rows){
            foreach(var p in b.Path)Dot(p,b.Include?0xff8d15:0xaab2cf,1);
            Dot(b.Path[^1],b.Include?0xffcb15:0xffffff,2);
        }
        foreach(var hit in evidencePoints)Dot(hit.Point,hit.Color,1);
        if(active is not null&&!proj){
            var pos=active.Point;
            for(int i=-5;i<=5;i++)foreach(int edge in new[]{-5,5}){
                Dot([pos[0]+i,pos[1]+edge,pos[2]],0xffeb20,0);
                Dot([pos[0]+edge,pos[1]+i,pos[2]],0xffeb20,0);
            }
        }
        foreach(var text in new[]{Up.Text,Down.Text,Targets.Text})
            try{foreach(var p in Guides(text))Dot(p.Select(v=>(double)v).ToArray(),0xff4260,1);}catch(Exception){}
        try{
            foreach(var v in Entries(Organs.Text).Where(v=>v.Length==4)){
                double[] p=[v[1],v[2],v[3]];
                Dot(p,0xffffff,3);Dot(p,0x175880,2);
            }
        }catch(FormatException){}catch(OverflowException){}
        Preview.Source=BitmapSource.Create(nx,height,96,96*pitch[0]/pitch[proj?2:1],PixelFormats.Bgr32,null,pix,nx*4);
        Location.Text=proj?"冠状最大密度投影 · 仅供空间定位":$"轴向层 {Slice.Value:F0}    /    {offset[2]+nz-1}";
    }
    void Scroll(object sender,MouseWheelEventArgs e){Projection.IsChecked=false;Slice.Value+=Math.Sign(e.Delta);Draw();}
    void Place(object sender,MouseButtonEventArgs e){
        if(Projection.IsChecked==true||pixels.Length==0)return;
        var p=e.GetPosition(Preview);
        int x=(int)(p.X*nx/Preview.ActualWidth),y=(int)(p.Y*ny/Preview.ActualHeight);
        if(x<0||x>=nx||y<0||y>=ny)return;
        var box=Mode.SelectedIndex switch{0=>Up,1=>Down,2=>Targets,_=>Organs};
        var prefix=box==Organs?$"{Mode.SelectedIndex-2},":"";
        box.Text=(box.Text.TrimEnd()+Environment.NewLine+prefix+$"{x+offset[0]},{y+offset[1]},{(int)Slice.Value}").Trim();
        box.ScrollToEnd();
    }
    void Keep(object sender,RoutedEventArgs e){
        foreach(var row in rows.Reverse())if(row.Include&&row.Parent>0)Branch(row.Parent).Include=true;
        var chosen=rows.Where(r=>r.Include).OrderBy(r=>r.Parent!=0).ToList();
        var s=string.Join(Environment.NewLine,chosen.Where(r=>r.Parent==0).Select(r=>Coordinates(r.Path[^1])));
        var children=string.Join(Environment.NewLine,chosen.Where(r=>r.Parent>0)
            .Select(r=>(chosen.FindIndex(a=>a.Id==r.Parent)+1)+","+Coordinates(r.Path[^1])));
        if(s.Length!=0){Targets.Text=s;ChildrenBox.Text=children;Status.Text="终点已复制到左侧。修改后请重新追踪。";}
    }
    void Locate(object sender,MouseButtonEventArgs e){
        if(Branches.SelectedItem is not Row b)return;
        Projection.IsChecked=false;Slice.Value=Math.Round(b.Path[^1][2]);Draw();
        Detail.Text=$"{b.Name}  ·  {b.Length} mm  ·  终点 {Coordinates(b.Path[^1])}。{b.Reason}"+
            (b.Conflict?"。父支与上次不同，请对照原路径。":"");
    }
    void Cardio(object sender,RoutedEventArgs e)=>MainWindow.OpenCtaGraph(Path.Combine(model,"whole","cardio.eon"));
    void Folder(object sender,RoutedEventArgs e)=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(model){UseShellExecute=true});
    async Task Mesh(string name){
        try{await ((SuiteWindow)SuiteModule.Open("mesh",Path.Combine(model,"mesh",name+".msh"))).RunAxialMesh();}
        catch(Exception e){Status.Text=e.Message;}
    }
    async void Fluid(object sender,RoutedEventArgs e)=>await Mesh("fluid");
    async void Solid(object sender,RoutedEventArgs e)=>await Mesh("solid");
    void Sim(object sender,RoutedEventArgs e)=>SuiteModule.Open("sim",Path.Combine(model,"case.yaml"));
    internal static async Task Check(string root,string config,bool solve)
    {
        if(Directory.Exists(root))throw new IOException("测试目录已存在");
        Directory.CreateDirectory(root);
        var spec=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(config));
        string Field(string key)=>spec.GetProperty(key).GetString()!;
        var study=Field("study");
        var view=new AortaWindow(root,study,Hash(File.ReadAllBytes(Path.Combine(study,"axial.json"))),
            spec.GetProperty("approved").Deserialize<int[]>()!,Field("input"),Field("series"));
        view.Show();view.Bounds.Text=Field("box");
        await view.Job(0);
        view.Up.Text=Field("proximal");view.Down.Text=Field("distal");view.Targets.Text=Field("targets");
        if(spec.TryGetProperty("organs",out var organs))view.Organs.Text=organs.GetString();
        view.IncludeSuspect.IsChecked=spec.TryGetProperty("includeSuspect",out var keep)&&keep.GetBoolean();
        await view.Job(1);
        if(spec.TryGetProperty("retrace",out var retrace)&&retrace.GetBoolean()){
            view.Targets.Text=spec.TryGetProperty("retraceTargets",out var next)?next.GetString():"";
            await view.Job(1);
            if(spec.TryGetProperty("expectMatches",out var expected)){
                var current=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(view.trace,"routes.json")));
                if(current.GetProperty("association").GetProperty("matched").GetInt32()!=expected.GetInt32())
                    throw new InvalidDataException("重追踪沿用的支号数量与预期不一致");
            }
        }
        if(spec.TryGetProperty("useSupported",out var automatic)&&automatic.GetBoolean()){
            if(!view.UseBridges.IsEnabled)throw new InvalidDataException("无独立复核通过的亮桥候选");
            view.UseBridges.IsChecked=true;
        }
        foreach(var i in spec.GetProperty("select").EnumerateArray())view.Branch(i.GetInt32()).Include=true;
        view.Branches.Items.Refresh();
        view.StartEnd.SelectedIndex=spec.GetProperty("proximal_end").GetInt32();
        view.StopEnd.SelectedIndex=spec.GetProperty("distal_end").GetInt32();
        view.ClotIds.Text=Field("material");
        if(spec.TryGetProperty("pockets",out var pockets))view.Pockets.Text=pockets.GetString();
        if(spec.TryGetProperty("attach",out var attach))view.Attach.Text=attach.ToString();
        if(spec.TryGetProperty("contactLevel",out var level))view.ContactLevel.SelectedIndex=level.GetInt32();
        if(spec.TryGetProperty("clotDensity",out var density))view.ClotDensity.Text=density.ToString();
        if(spec.TryGetProperty("clotPoisson",out var nu))view.ClotPoisson.Text=nu.ToString();
        if(spec.TryGetProperty("clotLaw",out var law))view.ClotLaw.SelectedIndex=law.GetInt32();
        await view.Job(2);
        await MainWindow.CaptureWorkflow((FrameworkElement)view.Content,root,"aorta");
        File.WriteAllLines(Path.Combine(root,"outputs.txt"),[view.volume,view.trace,view.model]);
        var g=Graph.Load(Path.Combine(view.model,"whole","cardio.eon"));
        await TreeRun.Run(TreeRun.Compile(g),g.Export(),Path.Combine(root,"trial"),default);
        var rows=File.ReadAllLines(Path.Combine(root,"trial","ports.csv"));
        if(rows.Length!=201||rows.Skip(1).Any(row=>row.Split(',').Any(v=>!double.IsFinite(BoundarySignal.Number(v)))))
            throw new InvalidDataException("1D 联合试算失败");
        foreach(var part in solve?new[]{"fluid","solid","fsi"}:new[]{"fluid","solid"}){
            var page=(SuiteWindow)(part=="fsi"?SuiteModule.Open("sim",Path.Combine(view.model,"case.yaml")):
                  SuiteModule.Open("mesh",Path.Combine(view.model,"mesh",part+".msh")));
            await page.CheckDomain(root,part);
            page.Close();
        }
        File.WriteAllText(Path.Combine(root,"passed.txt"),view.Status.Text);
        view.Close();
    }
}
