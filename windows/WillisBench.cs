using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MainWindow
{
    // Alastruey et al. (2007), Table 2. Flow order is RACA, LACA, RMCA,
    // LMCA, RPCA, LPCA. Reference values are never used as boundary inputs.
    sealed record WillisRow(string Id,string Title,int[] Remove,int[] Reverse,double[] MeanMlS);
    static readonly Lazy<WillisRow[]> WillisCases=new(()=>{
        using var file=typeof(MainWindow).Assembly.GetManifestResourceStream("Willis33.json")
            ?? throw new InvalidDataException("缺少 Willis33 对照表");
        return JsonSerializer.Deserialize<WillisRow[]>(file)??throw new InvalidDataException("Willis33 对照表为空");
    });

    void WillisMenu(object sender,RoutedEventArgs e)
    {
        if(sender is not MenuItem menu || menu.Items.Count!=2)return;
        foreach(var row in WillisCases.Value){
            var item=new MenuItem{Header=row.Title+" · 10 拍",Tag="Willis33/"+row.Id,
                ToolTip="Alastruey 2007 表 2  ·  右、左大脑前动脉，中动脉，后动脉平均流量 (mL/s)\n"+
                    string.Join("    ",row.MeanMlS.Select(v=>v.ToString("F2")))};
            item.Click+=TreeExample;
            menu.Items.Add(item);
        }
    }

    static Graph WillisTrial(string id)
    {
        var row=WillisCases.Value.Single(v=>v.Id==id);
        var g=TreeSample("Willis33");
        var p=g.Nodes.Single().Parameters;
        var net=TreeModel.Vessels(p);
        if(net.Count!=33)throw new InvalidDataException("请检查 Willis33 的源拓扑");
        for(int i=net.Count;i>=1;i--){
            var v=net[i-1]!;
            if(!v["label"]!.ToString().StartsWith($"V{i}_",StringComparison.Ordinal))
                throw new InvalidDataException("Willis33 血管编号已变更，请核对预设");
            if(row.Remove.Contains(i)){net.RemoveAt(i-1);continue;}
            // When A1 or P1 is missing, orient the remaining communicating
            // artery towards the isolated branch. Do not add an artificial port.
            if(row.Reverse.Contains(i)){
                if(TreeModel.Value(v["Rp"])!=TreeModel.Value(v["Rd"]))
                    throw new InvalidDataException("请先核对交通动脉的锥度");
                var start=v["sn"]!.GetValue<int>();
                v["sn"]=v["tn"]!.GetValue<int>();
                v["tn"]=start;
            }
            v["M"]=Math.Max(2,(int)Math.Ceiling(TreeModel.Value(v["L"])/.005));
        }
        var trial=TreeModel.Trial(p);
        trial["duration"]=10;
        trial["steps"]=2000;
        TreeModel.Validate(p,false);
        return g;
    }
}
