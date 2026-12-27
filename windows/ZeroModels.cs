using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MainWindow
{
    void PopulateZeroExamples(){
        foreach(var (name,model) in ZeroModels.Examples){
            string label=name switch{"cuff_arm"=>"上臂袖带","cuff_wrist"=>"腕部袖带","mynard"=>"Mynard 四腔心",_=>name};
            var item=new MenuItem{Header=label,ToolTip=model!["title"]?.ToString()};
            item.Click+=(_,_)=>{
                if(active!=null)return;
                try{
                    var imported=ZeroModels.Import(model.AsObject());
                    if(Discard())LoadGraph(imported,null);
                }catch(Exception ex){Message(ex.Message,true);}
            };
            ZeroCases.Items.Add(item);
        }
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
