using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

internal sealed partial class BoundaryDialog
{
    void OpenLibrary(){
        var list=new ListBox{Height=230,BorderBrush=Brushes.LightGray};
        var name=new TextBox{Margin=new Thickness(0,10,0,10),MaxLength=60,ToolTip="另存为新的波形名"};
        var note=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
        var panel=new StackPanel{Margin=new Thickness(20)};
        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        var window=new Window{Owner=this,Title="本地波形库",Width=442,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel,FontFamily=FontFamily,
            Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)}};
        panel.Children.Add(new TextBlock{Text="压力、流量和速度波形",Style=(Style)window.FindResource("HeadingStyle"),Margin=new Thickness(0,0,0,10)});
        panel.Children.Add(list);panel.Children.Add(name);panel.Children.Add(actions);panel.Children.Add(note);
        list.SelectionChanged+=(_,_)=>name.Text=list.SelectedItem as string??"";
        using var job=new CancellationTokenSource();
        window.Closed+=(_,_)=>job.Cancel();
        async Task Request(string action){
            if(!panel.IsEnabled)return;
            var id=action=="save"?name.Text.Trim():list.SelectedItem as string??"";
            if(action=="delete"&&(id==""||MessageBox.Show(window,"删除波形 "+id+"？","波形库",MessageBoxButton.YesNo)!=MessageBoxResult.Yes))return;
            panel.IsEnabled=false;note.Text="正在读取…";
            try{
                var request=new JsonObject{["action"]=action,["name"]=id};
                if(action=="save")request["wave"]=new JsonObject{["unit"]=previous,["method"]=method.SelectedValue.ToString(),
                    ["harmonics"]=(int)order.SelectedItem,["text"]=csv.Text};
                var data=await DesktopWorker.Run("waves",request,Tools.Home,job.Token);
                if(action=="get"){
                    var w=data["wave"]!;string next=w["unit"]!.ToString();
                    if(!BoundarySignal.Units(kind).Contains(next))throw new InvalidDataException("波形的物理量与当前边界不匹配");
                    previous=next;unit.SelectedItem=next;order.SelectedItem=w["harmonics"]!.GetValue<int>();
                    method.SelectedValue=w["method"]!.ToString();csv.Text=w["text"]!.ToString();window.Close();return;
                }
                list.ItemsSource=data["names"]!.AsArray().Select(x=>x!.ToString()).ToArray();
                note.Text=action=="save"?"已保存 "+id:"输入新名称可将当前边界波形存入本地库。";
            }catch(Exception ex){note.Text=ex.Message;}
            finally{panel.IsEnabled=true;}
        }
        foreach(var (title,key) in new[]{("载入","get"),("保存当前波形","save"),("删除","delete")}){
            var b=new Button{Content=title,Style=(Style)window.FindResource(key=="get"?"Primary":"Outline")};
            b.Click+=async(_,_)=>await Request(key);actions.Children.Add(b);
        }
        list.MouseDoubleClick+=async(_,_)=>await Request("get");
        window.Loaded+=async(_,_)=>await Request("list");window.ShowDialog();
    }
}
