using EONStudio;
using System.Globalization;

internal static class ResultTests
{
    static void Reject(Action action)
    {
        try { action(); throw new Exception("Invalid result accepted"); }
        catch (InvalidDataException) { }
    }

    public static void Export(string root)
    {
        WaveTests.Known();
        var test=new Trace("test",[0,.01,.02,.027],[2,-3,5,5],"Pa");
        var m=Measurement.Read(test,3,0);
        if (m.Count!=4 || m.Min!=1 || m.Max!=2 || m.Dy!=-3 || m.Dt!=-.027 ||
            Math.Abs(m.Mean-2.25)>1e-12 || m.Range!=8 || Measurement.Read(test,2,2).Range!=0)
            throw new Exception("Interval statistics, repeated extrema or cursor direction failed");
        Reject(()=>Measurement.Read(test,0,4));
        if (Profiles.Nearest(test.X,.023)!=2 || Profiles.Nearest(test.X,.024)!=3 ||
            Profiles.Nearest(test.X,-1)!=0 || Profiles.Nearest(test.X,1)!=3 ||
            new FieldScale(1,1).Fraction(1)!=.5 || new FieldScale(-2,2).Fraction(-1)!=.25)
            throw new Exception("Nonuniform grid or color scale failed");
        Vessel V(string id,int a,int b,int d=1) => new Vessel(d,id,2,1,a,b);
        var layout=Topology.Layout([V("left",2,3),V("root",1,2),V("right",2,4),V("other",2,3,2)]);
        if (layout.Count!=4 || layout[0].Vessel.Name!="root" || layout[1].Column!=1 ||
            layout[2].Column!=1 || layout[3].Column!=0 ||
            layout.Select(l=>(l.Column,l.Lane)).Distinct().Count()!=4 ||
            Topology.Layout([V("A",1,2),V("B",2,1)]).Count!=2)
            throw new Exception("Branch layout or domain separation failed");
        var p=new Trace("P1",[0.01,0.02],[1.2345678901234567,-1e-17],"Pa");
        var q=new Trace("Q1",p.X,[3,4],"m³/s");
        var shifted=new Trace("P2",[0.011,0.02],[5,6],"Pa");
        var converted=Analysis.Display(p,true);
        if (converted.Unit!="mmHg" || Math.Abs(converted.Y[0]-1.2345678901234567/133.322387415)>1e-15 ||
            p.Y[0]!=1.2345678901234567 || Analysis.Display(q,true).Y[0]!=3e6 ||
            Analysis.Display(q with {Unit="m³"},true).Unit!="mL")
            throw new Exception("Incorrect unit projection or modified SI source");
        var other=new Result("ok",[p with { Y=[2,8] }],false);
        Reject(()=>Analysis.Match(true,p,other,"run"));
        Reject(()=>Analysis.Match(false,p,other,"bad,run"));
        Reject(()=>Analysis.Match(false,p,other with { Traces=[shifted with {Name=p.Name}] },"run"));
        Reject(()=>Analysis.Match(false,p,other with { Traces=[q with {Name=p.Name}] },"run"));
        Reject(()=>Analysis.Match(false,p,other with { Traces=[q] },"run"));
        var remote=Analysis.Match(false,p,other,"run-2");
        if (remote.Name!="P1 @ run-2" || remote.Y[1]!=8) throw new Exception("Wrong archive selected");
        Waveforms.Export(Path.Combine(root,"cross.csv"),false,[converted,Analysis.Display(remote,true)],default);
        if (File.ReadLines(Path.Combine(root,"cross.csv")).First()!="time_s,P1 [mmHg],P1 @ run-2 [mmHg]")
            throw new Exception("Cross-run CSV lost identity or units");
        string path=Path.Combine(root,"selection.csv");
        File.WriteAllText(path,"previous");
        Reject(()=>Waveforms.Export(path,false,[p,q],default));
        Reject(()=>Waveforms.Export(path,false,[p,shifted],default));
        Reject(()=>Waveforms.Export(path,false,[p,p],default));
        Reject(()=>Waveforms.Export(path,false,[],default));
        Reject(()=>Waveforms.Export(path,false,Enumerable.Range(1,5).Select(i=>p with { Name="P"+i }).ToArray(),default));
        try { Waveforms.Export(path,false,[p],new CancellationToken(true)); throw new Exception("Cancel ignored"); }
        catch (OperationCanceledException) {}
        if (File.ReadAllText(path)!="previous" || Directory.GetFiles(root,"selection.csv.*.tmp").Length!=0)
            throw new Exception("Failed export modified destination");
        var culture=CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
            Waveforms.Export(path,true,[p],default);
            var lines=File.ReadAllLines(path);
            if (lines[0]!="phase_s,P1 [Pa]" || lines.Length!=3 || !lines[1].StartsWith("0.01,") ||
                !lines.Skip(1).Select(s=>double.Parse(s.Split(',')[1],CultureInfo.InvariantCulture)).SequenceEqual(p.Y))
                throw new Exception("CSV precision or locale changed");
        }
        finally { CultureInfo.CurrentCulture=culture; }
        Console.WriteLine("Grid, unit, selection, locale, precision and cancelled export tests passed");
    }

    public static void Replay(string root,string folder,Result original)
    {
        var dir=Path.Combine(root,folder);
        var entry=RunArchive.List(root,default).Single(r=>r.Folder==dir);
        var replay=RunArchive.Open(entry.Folder,default);
        if (replay.Status!=original.Status || replay.Periodic!=original.Periodic ||
            replay.Traces.Count!=original.Traces.Count) throw new Exception("Replay status or shape changed");
        foreach (var (left,right) in original.Traces.Zip(replay.Traces))
            if (left.Label!=right.Label || !left.X.SequenceEqual(right.X) || !left.Y.SequenceEqual(right.Y))
                throw new Exception("Replay changed samples");
        var pressure=replay.Traces.Where(t=>t.Unit=="Pa").Take(2).ToArray();
        if (pressure.Length!=2) throw new Exception("Missing pressure comparison");
        Waveforms.Export(Path.Combine(dir,"comparison.csv"),replay.Periodic,pressure,default);

        var profiles=RunArchive.LoadProfiles(dir,default);
        var v=profiles.Vessels.Single();
        WaveTests.Native(dir,profiles,v);
        if (profiles.Times.Length!=(replay.Periodic ? 16:21) || v.Count!=20 || v.Name!="aorta")
            throw new Exception("Missing vessel data");
        foreach (var (key,unit) in new[]{("a","m²"),("q","m³/s"),("p","Pa")})
        {
            var series=profiles.Probe(v,unit,7,true);
            Reject(()=>profiles.Probe(v,unit,20,true));
            Waveforms.Export(Path.Combine(dir,"probe-"+key+".csv"),replay.Periodic,[series],default);
            if (key=="p") Measurement.Save(Path.Combine(dir,"measurement.csv"),series,replay.Periodic,1,series.X.Length-2);
            for (int j=0;j<profiles.Times.Length;j++)
                if (series.Y[j]!=profiles.Slice(v,unit,j,true).Y[7])
                    throw new Exception("Probe does not match the selected frame");
            var slice=profiles.Slice(v,unit,profiles.Times.Length-1,true);
            Waveforms.ExportTable(Path.Combine(dir,"profile-"+key+".csv"),"x_mm",[slice],default);
        }

        // Damage a separate copy and keep the native evidence unmodified.
        string scratch=Path.Combine(root,"corrupt-"+folder);
        Directory.CreateDirectory(Path.Combine(scratch,"output"));
        foreach (string name in new[] { "input.eon","manifest.json","studio-result.json" })
            File.Copy(Path.Combine(dir,name),Path.Combine(scratch,name),true);
        foreach (string name in new[] { "complete.json","periodic.json","periodic_channels.csv","periodic_last.csv","interfaces.csv","fields.csv","lumped.csv","periodic_labels.csv","periodic_previous.csv","periodic_history.csv","ledger.csv","exchanges.csv" })
        {
            var source=Path.Combine(dir,"output",name);
            if (File.Exists(source)) File.Copy(source,Path.Combine(scratch,"output",name),true);
        }
        {
            string dataName=replay.Periodic ? "periodic_labels.csv" : "fields.csv";
            string fields=Path.Combine(scratch,"output",dataName);
            var model=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")))!;
            var rows=File.ReadAllLines(fields);
            int first=Array.FindIndex(rows,line=>line.Contains(",2,aorta,0,"));
            string originalRow=rows[first];
            foreach (string bad in new[]{"0.009","NaN"})
            {
                var cells=originalRow.Split(',');
                cells[4]=bad;
                rows[first]=string.Join(",",cells);
                Reject(()=>Profiles.Read(model,replay,new StringReader(string.Join("\n",rows)),default));
            }
            rows[first]=originalRow.Replace(",2,aorta,0,",",2,aorta,1,");
            Reject(()=>Profiles.Read(model,replay,new StringReader(string.Join("\n",rows)),default));
            Reject(()=>Profiles.Read(model,replay,new StringReader(string.Join("\n",rows.Take(first))),default));
            File.AppendAllText(fields," ");
            Reject(()=>RunArchive.LoadProfiles(scratch,default));
            string index=Path.Combine(scratch,"studio-result.json");
            var old=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(index))!;
            foreach(var key in new[]{"periodic_history.csv","periodic_previous.csv","ledger.csv","exchanges.csv","lumped.csv"})
                old["Files"]!.AsObject().Remove("output/"+key);
            old["Version"]=2;
            File.WriteAllText(index,old.ToJsonString());
            File.Copy(Path.Combine(dir,"output",dataName),fields,true);
            if(RunArchive.Open(scratch,default).Audit!=null)throw new Exception("Unsigned audit in v2");
            old["Version"]=1;
            old["Files"]!.AsObject().Remove("output/"+dataName);
            File.WriteAllText(index,old.ToJsonString());
            RunArchive.Open(scratch,default);
            Reject(()=>RunArchive.LoadProfiles(scratch,default));
        }
        File.AppendAllText(Path.Combine(scratch,"output",replay.Periodic ? "periodic_last.csv" : "interfaces.csv")," ");
        Reject(()=>RunArchive.Open(scratch,default));
        File.WriteAllText(Path.Combine(scratch,"studio-result.json"),"{}");
        Reject(()=>RunArchive.Open(scratch,default));
        if (RunArchive.List(root,default).Single(r=>r.Folder==dir).Status!=original.Status)
            throw new Exception("Damaged index blocked healthy history");
        Console.WriteLine($"Replayed {folder}, compared all {replay.Traces.Count} channels and rejected changed evidence");
    }
}
