using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MainWindow
{
    async Task CheckLoadDiagrams(Func<FrameworkElement,string,Task> capture)
    {
        var model=ForkBedLoop();
        var before=model.Export();
        var wk=LoadDialog.ForPair(this,model,model.Nodes.Single(b=>b.Id=="Bed1"));
        wk.Show();
        try{
            await capture((FrameworkElement)wk.Content,"load-wk");
            var rows=wk.Values["sections"]!.AsArray();
            Check(wk.Route.Text.Contains("Arterial.n3")&&wk.Route.Text.Contains("Venous.n1"),"WK endpoints");
            Check(wk.Picker.Items.Count==rows.Count&&wk.Diagram.HiddenCount>0,"WK omission");
            wk.Picker.SelectedIndex=rows.Count/2;
            wk.Width=850;wk.Height=560;
            await capture((FrameworkElement)wk.Content,"load-wk-small");
            var shown=wk.Diagram.VisibleRows.ToArray();
            Check(shown.Contains(0)&&shown.Contains(rows.Count/2)&&shown.Contains(rows.Count-1)&&
                  shown.Length+wk.Diagram.HiddenCount==rows.Count,"WK branch selection");
            int middle=wk.Picker.SelectedIndex;
            var resistance=(TextBox)((DockPanel)wk.Branch.Children[0]).Children[1];
            resistance.Text="-1";
            Check(!wk.Apply.IsEnabled,"invalid branch accepted");
            resistance.Text="1234567";
            wk.Picker.SelectedIndex=0;
            Check(TreeModel.Value(rows[middle]!["R"])==1234567,"hidden branch draft lost");
            void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=rows.Count;i<64;i++)Click(wk.Add);
            Check(rows.Count==64&&!wk.Add.IsEnabled&&wk.Picker.SelectedIndex==63,"64 branch limit");
            for(int i=rows.Count;i>1;i--)Click(wk.Remove);
            await capture((FrameworkElement)wk.Content,"load-wk-one");
            Check(rows.Count==1&&wk.Diagram.HiddenCount==0&&!wk.Remove.IsEnabled,"single branch");
        }finally{wk.Close();}
        Check(model.Export().SequenceEqual(before),"cancelled WK edit changed the project");
        var artery=model.Nodes.Single(b=>b.Id=="Arterial");
        var window=new TreeWindow(this,model,artery,"n4");
        window.Show();
        try{
            var port=TreeModel.Ports(TreeModel.Vessels(artery.Parameters)).Single(p=>p.Name=="n4");
            var pair=window.LoadEditor(port)!;
            pair.Show();
            try{
                await capture((FrameworkElement)pair.Content,"load-paired");
                Check(!pair.Apply.IsVisible&&pair.Diagram.LeafRows>1&&pair.Route.Text.Contains("VenousB.n1"),"external paired tree");
            }finally{pair.Close();}
        }finally{window.Close();}
        var network=new Graph();
        var jcj=AddTree(network,"JCJ58",new());
        var target=TreeModel.Ports(TreeModel.Vessels(jcj.Parameters)).First(t=>!t.Inlet);
        var treeEditor=new TreeWindow(this,network,jcj,target.Name);
        treeEditor.Show();
        try{
            var editor=treeEditor.LoadEditor(target)!;
            editor.Show();
            try{
                Check(editor.Convolution.SelectedIndex==0 && editor.Adaptive.IsChecked==false,"legacy convolution defaults");
                editor.Convolution.SelectedIndex=1;
                editor.Adaptive.IsChecked=true;
                editor.Tolerance.Text="0.1";
                Check(!editor.Apply.IsEnabled,"invalid tail tolerance");
                editor.Tolerance.Text="0.0001";
                editor.AllSingles.IsChecked=true;
                Check(editor.Apply.IsEnabled && treeEditor.ApplyLoad(target,editor)==28,"JCJ58 bulk convolution");
                await capture((FrameworkElement)editor.Content,"load-impedance");
                var original=TreeModel.States(jcj.Parameters);
                jcj.Parameters=treeEditor.Snapshot();
                var saved=Graph.Restore(network.Export());
                var loads=TreeModel.States(saved.Nodes.Single(n=>n.IsTree).Parameters);
                foreach(var (key,state) in original){
                    if(state["load"]?["kind"]?.ToString()!="singleTree")continue;
                    var current=loads[key]["load"]!["params"]!.DeepClone().AsObject();
                    current.Remove("convolution");current.Remove("tailTolerance");
                    Check(JsonNode.DeepEquals(current,state["load"]!["params"]),"bulk setting changed tree geometry");
                }
                var single=TreeRun.Compile(saved)["waves"]!.AsArray().Where(x=>x!["kind"]!.ToString()=="singleTree").ToList();
                Check(single.Count==28 && single.All(x=>x!["params"]!["convolution"]?.ToString()=="impedance" &&
                    TreeModel.Value(x["params"]!["tailTolerance"])==.0001),"lost convolution options on reload");
            }finally{editor.Close();}
        }finally{treeEditor.Close();}
        var standalone=new Graph();
        var arm=AddTree(standalone,"Arm5",new());
        var end=TreeModel.Ports(TreeModel.Vessels(arm.Parameters)).First(t=>!t.Inlet);
        foreach(var kind in new[]{"singleTree","multiWK"}){
            TreeModel.States(arm.Parameters)[end.Key]["load"]=new JsonObject{
                ["kind"]=kind,["params"]=TreeModel.Loads[kind]!["defaults"]!.DeepClone()};
            var editor=new TreeWindow(this,standalone,arm,end.Name);
            editor.Show();
            try{
                var load=editor.LoadEditor(end)!;
                load.Show();
                try{
                    await capture((FrameworkElement)load.Content,"load-"+kind);
                    Check(load.Apply.IsEnabled&&load.Apply.IsVisible,"internal load not editable");
                    if(kind=="singleTree"){
                        Check(load.Diagram.LeafRows>1,"single tree branching");
                        var cut=(TextBox)((DockPanel)load.Common.Children[1]).Children[1];
                        cut.Text="1";Check(!load.Apply.IsEnabled,"cutoff above root");
                        cut.Text=load.Values["root"]!.ToString();
                        await capture((FrameworkElement)load.Content,"load-cutoff");
                        Check(load.Apply.IsEnabled&&load.Diagram.LeafRows==1&&load.Diagram.HiddenCount==0,"cutoff preview");
                    }
                }finally{load.Close();}
            }finally{editor.Close();}
        }
    }
}
