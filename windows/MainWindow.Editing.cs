using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace EONStudio;

public partial class MainWindow
{
    readonly EditHistory history=new();
    readonly DispatcherTimer draftTimer=new() { Interval=TimeSpan.FromSeconds(2) };
    RecoveryDraft? draft;
    bool invalidSnapshot;
    string draftFolder=Path.Combine(Tools.Home,"recovery");

    void InitializeEditing()
    {
        draftTimer.Tick+=(_,_)=>PersistDraft();
        Editor.ItemsMoved+=(_,_)=>{graph.Orient();RecordEdit(layout:!invalidSnapshot&&!invalidField);};
        PreviewKeyDown+=(_,e)=>
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)return;
            if (Keyboard.Modifiers!=ModifierKeys.Control || e.Key is not (Key.Z or Key.Y)) return;
            e.Handled=true;
            if (!e.IsRepeat) NavigateHistory(e.Key==Key.Y);
        };
    }

    void RefreshEditing()
    {
        RefreshWorkbench();
        bool dirty=history.Dirty || invalidField || invalidSnapshot;
        Title=$"EON Studio   /   {Path.GetFileName(filename) ?? "未命名工程"}{(dirty ? " *" : "")}";
        UndoButton.IsEnabled=invalidField || invalidSnapshot || history.CanUndo;
        RedoButton.IsEnabled=!invalidField && !invalidSnapshot && history.CanRedo;
    }

    void RecordConnections(){graph.Orient();RecordEdit();Inspect(Tree.SelectedItem as Block);}

    void RecordEdit(string? field=null,bool layout=false)
    {
        bool changed;
        try
        {
            changed=history.Record(layout?graph.LayoutSnapshot(history.Current):graph.Export(),field,layout);
            invalidSnapshot=false;
        }
        catch (Exception ex)
        {
            // A graph can temporarily exceed the cell budget. Keep the last valid state.
            invalidSnapshot=true;
            ClearChart();
            RefreshEditing();
            Message(ex.Message,true);
            return;
        }
        RefreshEditing();
        if (!changed) return;
        if (!layout && Channels.ItemsSource!=null) ClearChart();
        ScheduleDraft();
    }

    void NavigateHistory(bool redo)
    {
        if (active!=null || Editor.IsDragging) return;
        bool keepPreview=!invalidSnapshot&&!invalidField&&history.LayoutStep(redo);
        if (invalidSnapshot || invalidField)
        {
            if (redo) return;
            history.EndGroup();
        }
        else if (!history.Move(redo)) return;
        var selected=(Tree.SelectedItem as Block)?.Id;
        BindGraph(Graph.Restore(history.Current),selected,keepPreview);
        RefreshEditing();
        ScheduleDraft();
        Message(redo ? "已重做" : "已撤销");
    }

    void ScheduleDraft()
    {
        if (!history.Dirty) ClearDraft();
        else
        {
            RecoveryStatus.Text="待更新恢复副本";
            if (!draftTimer.IsEnabled) draftTimer.Start();
        }
    }

    void PersistDraft()
    {
        draftTimer.Stop();
        if (!history.Dirty) return;
        try
        {
            draft ??= RecoveryDraft.Create(draftFolder);
            draft.Write(history.Current);
            RecoveryStatus.Text="恢复副本已更新";
        }
        catch (Exception ex)
        {
            RecoveryStatus.Text="恢复副本写入失败";
            Message("无法写入恢复副本，请手动保存。"+ex.Message,true);
        }
    }

    void ClearDraft()
    {
        draftTimer.Stop();
        RecoveryStatus.Text="";
        if (draft==null) return;
        try { draft.Delete(); }
        catch (Exception ex) { Message("清理恢复副本失败。"+ex.Message,true); }
        finally { draft.Dispose(); draft=null; }
    }

    internal void OfferRecovery()
    {
        try
        {
            foreach (string path in RecoveryDraft.Candidates(draftFolder))
            {
                var candidate=RecoveryDraft.TryClaim(path);
                if (candidate==null) continue;
                try
                {
                    var next=Graph.Load(path);
                    var time=File.GetLastWriteTime(path);
                    var choice=MessageBox.Show(this,
                        $"发现 {time:yyyy-MM-dd HH:mm:ss} 的恢复副本，共 {next.Nodes.Count} 个节点。\n\n"+
                        "选择“是”打开为未命名工程，选择“否”删除此副本。\n选择“取消”保留副本，稍后再处理。",
                        "恢复未保存的工程",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,
                        MessageBoxResult.Cancel);
                    if (choice==MessageBoxResult.Cancel) return;
                    if (choice==MessageBoxResult.No) { candidate.Delete(); continue; }
                    AdoptDraft(next,candidate);
                    return;
                }
                catch (Exception ex) { Message($"无法处理恢复副本 {path}。{ex.Message}",true); }
                finally { if (candidate!=draft) candidate.Dispose(); }
            }
        }
        catch (Exception ex) { Message("无法检查恢复目录。"+ex.Message,true); }
    }

    void AdoptDraft(Graph next,RecoveryDraft candidate)
    {
        LoadGraph(next,null,true);
        draft=candidate;
        RecoveryStatus.Text="已恢复 · 请另存";
        Message("工程已恢复，请另存为新的 .eon 文件");
    }

    async Task SmokeEditing(string dir)
    {
        draftFolder=Path.Combine(dir,"recovery");
        recentPath=Path.Combine(dir,"recent-projects.json");
        var original=graph.Export(true);
        var path=Path.Combine(dir,"original.eon");
        Project.Save(path,original);
        LoadGraph(Graph.Load(path),path);
        try
        {
            void Expect(bool ok,string detail)
            {
                if (!ok) throw new InvalidDataException("Edit smoke failed: "+detail);
            }
            var field=Fields.Children.OfType<TextBox>().First();
            field.Text="0.11";
            field.Text="0.12";
            var edited=graph.Export(true);
            Expect(history.Dirty && UndoButton.IsEnabled && !original.SequenceEqual(edited),"edit");
            NavigateHistory(false);
            Expect(!history.Dirty && !history.CanUndo && original.SequenceEqual(graph.Export(true)),"grouped undo");
            NavigateHistory(true);
            Expect(edited.SequenceEqual(graph.Export(true)),"redo");
            var offset=new Vector(16,8);
            graph.Nodes[0].Location+=offset;
            graph.Nodes[1].Location+=offset;
            Editor.RaiseEvent(new Nodify.Events.ItemsMovedEventArgs([graph.Nodes[0],graph.Nodes[1]],offset)
                { RoutedEvent=Nodify.NodifyEditor.ItemsMovedEvent });
            Expect(history.Current.SequenceEqual(graph.Export(true)),"record group move");
            NavigateHistory(false);
            Expect(edited.SequenceEqual(graph.Export(true)),"undo group move");
            Channels.ItemsSource=new[] { new Trace("Prior run",[0,1],[1,2],"Pa") };
            var updated=graph.Settings.DeepClone().AsObject();
            updated["hr"]=80;
            ApplySettings(updated);
            Expect(Channels.ItemsSource==null && !history.CanRedo,"invalidate previous result");
            NavigateHistory(false);
            Expect(edited.SequenceEqual(graph.Export(true)),"undo solver settings");
            var edge=graph.Edges[0];
            graph.Disconnect.Execute(edge);
            Expect(graph.Edges.Count==3,"disconnect");
            NavigateHistory(false);
            Expect(graph.Edges.Count==4,"restore link");
            Tree.SelectedItem=graph.Nodes.Single(n=>n.Id=="aorta");
            Remove(this,new RoutedEventArgs());
            Expect(!history.CanRedo && graph.Nodes.Count==4 && graph.Edges.Count==2,"delete node and links");
            NavigateHistory(false);
            Expect(edited.SequenceEqual(graph.Export(true)),"undo node deletion");
            var target=graph.Nodes.Single(n=>n.Id=="aorta");
            Tree.SelectedItem=graph.Nodes.First(n=>n!=target);
            var menu=(ContextMenu)FindResource("BlockMenu");
            menu.PlacementTarget=new Border { DataContext=target };
            var delete=menu.Items.OfType<MenuItem>().Single(m=>m.Header?.ToString()=="删除模块");
            delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Expect(!graph.Nodes.Contains(target) && graph.Nodes.Count==4 && graph.Edges.Count==2,"context target and links");
            NavigateHistory(false);
            Expect(edited.SequenceEqual(graph.Export(true)),"undo context deletion");
            delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Expect(edited.SequenceEqual(graph.Export(true)),"ignore detached menu target");
            for (int i=0; i<100 && draftTimer.IsEnabled; i++) await Task.Delay(50);
            Expect(!draftTimer.IsEnabled && draft!=null,"automatic draft timer");
            var candidatePath=RecoveryDraft.Candidates(draftFolder).Single();
            draft!.Dispose();
            draft=null;
            var candidate=RecoveryDraft.TryClaim(candidatePath) ?? throw new IOException("Cannot claim draft");
            AdoptDraft(Graph.Load(candidatePath),candidate);
            Expect(filename==null && history.Dirty && !history.CanUndo && edited.SequenceEqual(graph.Export(true)),
                "recover without original save target");
            Expect(original.SequenceEqual(File.ReadAllBytes(path)),"recovery overwrote original");
            filename=Path.Combine(dir,"recovered.eon");
            Expect(SaveProject(false) && !history.Dirty && !File.Exists(candidatePath),"save cleanup");
            Expect(edited.SequenceEqual(File.ReadAllBytes(filename)),"save recovered content");
        }
        finally { LoadGraph(Graph.Restore(original),null); }
    }
}
