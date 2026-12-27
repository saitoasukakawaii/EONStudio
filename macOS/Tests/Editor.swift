import Foundation
import SwiftUI

@main @MainActor struct MacEditorCheck {
    static func main() async throws {
        let stage=URL(fileURLWithPath:CommandLine.arguments[1])
        let destination=stage.child("tests/Swift editor "+UUID().uuidString)
        let runtime=CommandLine.arguments.count>2 ? URL(fileURLWithPath:CommandLine.arguments[2]):stage.child("runtime")
        let host=CommandLine.arguments.count>2 ? runtime.child("dotnet/dotnet"):stage.deletingLastPathComponent().child("dotnet/dotnet")
        let engine=CardioService(root:destination,runtime:runtime,host:host)
        let editor=CardioStore(service:engine)
        func settle()async throws{
            await editor.settled()
            if let error=editor.failure {throw StudioFailure(error)}
        }
        editor.start();try await settle()
        let start=editor.state
        precondition(editor.nodes.count==6 && editor.route=="zero" && !editor.dirty)
        editor.move(["LV"],by:CGSize(width:12,height:21));try await settle()
        precondition(editor.canUndo && editor.nodes[0]["x"].value==62 && editor.dirty)
        editor.undo();precondition(editor.state==start)
        editor.redo();precondition(editor.dirty);editor.undo()
        editor.add("R");try await settle()
        precondition(editor.nodes.last?["type"].text=="R")
        let inserted=editor.selectedID!
        editor.connect(["node":"LV","port":"p"],["node":.string(inserted),"port":"in"]);try await settle()
        precondition(editor.wires.count==start["canvas"]["edges"].items.count+1)
        editor.deleteSelection();try await settle()
        precondition(editor.state==start)
        editor.undo();editor.undo();editor.undo()
        precondition(editor.state==start)
        var edited=start
        edited["solver"]="zero";edited["zero"]["steps_per_cycle"]=400
        editor.commit(edited);try await settle()
        editor.file=destination.child("时变边界 1.eon");editor.save();try await settle()
        let reopen=try await engine.request("open",["path":.string(editor.file!.path)])
        precondition(reopen["state"]==edited)
        let json=destination.child("工作区.json")
        try FileManager.default.copyItem(at:editor.file!,to:json)
        editor.open(json);try await settle()
        precondition(editor.file==json && !editor.dirty && editor.state==edited)
        print("PASS native drop/open recognizes a JSON project as editable")
        editor.solve();try await settle()
        precondition(editor.hasOutput && editor.output["traces"][0]["count"].int==400 && !editor.stale)
        print("PASS Swift native editing, connect, delete, undo/redo, save, run")
        editor.move(["LV"],by:CGSize(width:8,height:0));try await settle()
        precondition(!editor.stale && editor.dirty)
        editor.undo()
        var fields=editor.fields(for:"LV")
        fields["id"]=editor.nodes[1]["id"]
        editor.stageFields(fields,for:"LV")
        editor.solve()
        precondition(editor.failure != nil && editor.dirty && editor.stale && !editor.running)
        editor.failure=nil
        fields["id"]="changed_LV"
        editor.stageFields(fields,for:"LV")
        editor.selection=[editor.nodes[1]["id"].text]
        editor.persistDraft()
        let recovery=editor.recoveryFolder
        let draft=editor.lease!.file
        precondition(editor.fields(for:"LV")["id"].text=="changed_LV")
        precondition(DraftLease.available(in:recovery).isEmpty)
        // Model a process disappearing without a clean shutdown.
        editor.lease=nil
        let recovered=CardioStore(service:engine)
        recovered.start();await recovered.settled()
        precondition(recovered.panel == .recovery && recovered.drafts.map(\.path)==[draft.path])
        recovered.recover(draft);await recovered.settled()
        precondition(recovered.failure==nil && recovered.dirty && recovered.file==nil && recovered.pending["LV"]?["id"]=="changed_LV")
        precondition(DraftLease.available(in:recovery).isEmpty)
        recovered.file=destination.child("已恢复(副本).eon")
        recovered.save();await recovered.settled()
        precondition(!recovered.dirty && recovered.failure==nil && !FileManager.default.fileExists(atPath:draft.path))
        let restored=try await engine.request("open",["path":.string(recovered.file!.path)])
        precondition(restored["state"]["canvas"]["nodes"][0]["id"]=="changed_LV" && restored["state"]["macInspector"].isNull)
        precondition(restored["state"]["canvas"]["edges"].items.contains{$0["a"]["node"]=="changed_LV" || $0["b"]["node"]=="changed_LV"})
        recovered.undo()
        precondition(recovered.state==edited)
        recovered.stageFields(fields,for:"LV")
        recovered.solve();await recovered.settled()
        precondition(recovered.hasOutput && recovered.failure==nil && recovered.pending.isEmpty && !recovered.stale)
        recovered.discardDraft()
        print("PASS pending rename, duplicate rejection, layout-only moves, exclusive recovery, save and solve with pending edits")
        let model=try await engine.request("example",["example":"ADAN77"])
        var graph=ArteryGraph(node:model["state"]["canvas"]["nodes"][0],block:model["blocks"][0])
        guard let locked=graph.external.first else {throw StudioFailure("ADAN77 requires the n38 connection")}
        precondition(locked.value.contains("RCR"))
        let initial=graph
        let terminal=graph.ends.first{$0.id==locked.key}!
        graph.selected=terminal.label
        if terminal.inlet {try graph.remove()} else {try graph.insert()}
        do {_=try graph.snapshot();preconditionFailure("Cannot drop a connected end")}catch{}
        graph=initial
        let free=graph.ends.first{!$0.inlet && graph.external[$0.id]==nil}!
        graph.selected=free.label
        try graph.branch(free,inputs:1,outputs:3)
        let state=model["state"]
        let changed=try await engine.request("edit",["op":"tree","id":model["blocks"][0]["id"],"state":state,"params":try graph.snapshot()])
        precondition(changed["blocks"][0]["ports"].items.contains{$0["key"].text==locked.key && $0["origin"].text.contains("RCR")})
        let internalLabel=graph.branches.first{branch in !graph.ends.contains{$0.label==branch["label"].text}}!["label"].text
        graph.selected=internalLabel
        let length=graph.branches.reduce(0){$0+$1["L"].value}
        try graph.split([.init(x:0,y:0.002),.init(x:0.5,y:0.001),.init(x:1,y:0.002)])
        precondition(abs(graph.branches.reduce(0){$0+$1["L"].value}-length)<1e-10)
        _=try await engine.request("edit",["op":"tree","id":model["blocks"][0]["id"],"state":state,"params":try graph.snapshot()])
        print("PASS Swift ADAN77 connection protection, 1-3 branching, lesion, length and state validation")
        for preset in ["Arm5","loop","avWK"] {
            let model=try await engine.request("example",["example":.string(preset)])
            let result=try await engine.request("run",["state":model["state"]])
            precondition(!result["traces"].items.isEmpty)
            print("PASS Swift",preset,result["status"].text)
        }
    }
}
