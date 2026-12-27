using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MainWindow
{
    void PopulateZeroExamples(){
        var references=new MenuItem{Header="KS 论文对照 · 固定第 11 拍（未收敛）"};
        foreach(var (name,model,snapshot) in ZeroModels.Presets()){
            string label=name switch{
                "ks_simple"=>"KS 简化模型 · 周期求解","ks_full"=>"KS 动态瓣膜 · 周期求解",
                "ks_simple_beat11"=>"KS 简化模型 · 第 11 拍","ks_full_beat11"=>"KS 动态瓣膜 · 第 11 拍",
                "sharma"=>"Sharma · 原始参数","sharma_sinus_fit"=>"Sharma · 窦部标定对照",
                "joint_sharma"=>"Sharma · 探索性参数",
                "cuff_arm"=>"上臂袖带","cuff_wrist"=>"腕部袖带","mynard"=>"Mynard 四腔心",_=>name};
            var item=new MenuItem{Header=label,ToolTip=model["title"]?.ToString()};
            item.Click+=(_,_)=>{
                if(active!=null)return;
                try{
                    var imported=ZeroModels.Import(model);
                    if(Discard())LoadGraph(imported,null);
                }catch(Exception ex){Message(ex.Message,true);}
            };
            (snapshot?references:ZeroCases).Items.Add(item);
        }
        if(references.HasItems)ZeroCases.Items.Add(references);
    }
    async void ImportZero(object sender,RoutedEventArgs e){
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="0D 模型|*.yaml;*.yml;*.json"};
        if(dialog.ShowDialog(this)!=true||active!=null)return;
        using var job=new CancellationTokenSource();
        SetBusy(job);
        try{
            if(new FileInfo(dialog.FileName).Length>1048576)throw new InvalidDataException("配置超过 1 MiB");
            var source=await File.ReadAllTextAsync(dialog.FileName,job.Token);
            var data=await DesktopWorker.Run("model",new{source},Tools.Home,job.Token);
            var next=ZeroModels.Import(data);
            if(Discard())LoadGraph(next,null);
        }catch(Exception ex){Message(ex.Message,true);}
        finally{SetBusy(null);}
    }
}
