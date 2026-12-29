import AppKit
import CryptoKit
import Foundation

enum AcquisitionPhase:String,CaseIterable,Sendable,Codable{
    case unspecified,systole,diastole,ungated
    var display:String {
        switch self{
        case .unspecified:"未记录"
        case .systole:"收缩期"
        case .diastole:"舒张期"
        case .ungated:"未门控"
        }
    }
}

/// A portable model contains geometry, explicit assumptions and data for the two
/// workspaces. Only the separate review archive includes image and mask bytes.
enum VascularModel {
    static let manifest="cta-manifest.json"
    static let required:Set<String>=["cardio.eon","tree1d.json","sections.csv","segment-map.csv"]
    static let mesh:Set<String>=["lumen.npz","lumen.obj","eonmesh.json"]
    static func artifacts(_ tree:SJ)->Set<String>{
        var names=required
        if !tree["mesh_sha256"].isNull{names.formUnion(mesh)}
        if !tree["mesh_labels_sha256"].isNull{names.insert("lumen-labels.bin")}
        return names
    }
    static func hash(_ file:URL)throws->String{
        let stream=try FileHandle(forReadingFrom:file)
        defer{try? stream.close()}
        var sha=SHA256()
        while let block=try stream.read(upToCount:1<<20),!block.isEmpty{
            try Task.checkCancellation()
            sha.update(data:block)
        }
        return sha.finalize().map{String(format:"%02x",$0)}.joined()
    }
    static func record(_ root:URL,draft:VascularDraft,tree:SJ,state:SJ,runtime:URL,version:String)throws{
        guard let study=draft.study,tree["study_sha256"].text==study.digest,
              let project=state["canvas"]["nodes"].items.first,project["type"].text=="Network1D",
              let initial=project["params"]["config"]["network"].items.first else {
            throw StudioFailure("1D 状态与复核记录不匹配。")
        }
        let trial=project["params"]["trial"]
        var rows=["section_id_0based,screen_number,branch,s_mm,L_mm,P_mm,S_mm,area_mm2,diameter_mm,edited,center_moved,clipped_directions,lumen"]
        let moved=Set(study.raw["moved"].items.map(\.int))
        for branch in study.branches{
            for s in branch["sections"].items{
                let i=s["id"].int
                let area=VascularStudy.area(draft.edits[i] ?? s["radii"].numbers)
                var columns=[String(i),String(i+1),branch["id"].text,s["s"].text]
                columns+=s["point"].numbers.map{String($0)}
                columns+=[String(area),String(2*sqrt(area/Double.pi)),draft.edits[i]==nil ? "0":"1",
                          moved.contains(i) ? "1":"0",s["clipped"].text,s["lumen"].text]
                rows.append(columns.joined(separator:","))
            }
        }
        let segments=tree["segments"].items
        var links=["label,source_node,target_node,branch,from_section_0based,to_section_0based,length_m,proximal_radius_m,distal_radius_m"]
        for segment in segments{
            let keys=["label","sn","tn","branch","from_section","to_section","L","Rp","Rd"]
            let from=segment["from_section"].int,to=segment["to_section"].int
            guard !segment["from_section"].isNull,!segment["to_section"].isNull,
                  study.rows.indices.contains(from),study.rows.indices.contains(to),
                  study.branchIndex(from)+1==segment["branch"].int,study.branchIndex(to)==study.branchIndex(from)
            else{throw StudioFailure("血管段与截面编号不一致。")}
            links.append(keys.map{segment[$0].text}.joined(separator:","))
        }
        for (name,lines) in [("sections.csv",rows),("segment-map.csv",links)]{
            try Data((lines.joined(separator:"\n")+"\n").utf8).write(to:root.child(name),options:.withoutOverwriting)
        }
        var ports=[SJ]()
        for port in tree["ports"].items{
            let node=port["node"].int,inlet=node==draft.inlet
            guard let segment=segments.first(where:{$0[inlet ? "sn":"tn"].int==node}) else{
                throw StudioFailure("无法将 N\(node) 对应到 1D 管段。")
            }
            let label=segment["label"].text+(inlet ? ".in":".out")
            guard let state=trial["states"].items.first(where:{$0[0].text==label}) else{
                throw StudioFailure("N\(node) 缺少对应的 1D 边界。")
            }
            let end=study.endSection(node)
            ports.append(["node":.integer(node),"role":.string(inlet ? "inlet":port["closed"].flag ? "blind":"outlet"),
                          "section_id":end["id"],"lps_mm":end["point"],"waveform":state[1],
                          "terminal":.string(label),"mesh_tag":draft.mesh ? port["tag"]:.null])
        }
        var files=[String:SJ]()
        for name in artifacts(tree) {
            let file=try root.checked(name,maxBytes:256<<20)
            files[name] = .string(try hash(file))
        }
        if draft.mesh {
            guard files["lumen.npz"]==tree["mesh_sha256"],tree["mesh_labels_sha256"].isNull ||
                files["lumen-labels.bin"]==tree["mesh_labels_sha256"] else{throw StudioFailure("重建网格与端口记录不一致。")}
        }
        let versions=try SJ(data:Data(contentsOf:runtime.checked("modules/sources.json")))
        let revisions:SJ=["EONMedImage":versions["EONMedImage"]["revision"],"EONMesh":versions["EONMesh"]["revision"],
                          "cardio_sha256":.string(try hash(runtime.checked("Cardio.dll"))),
                          "solver_files_sha256":.string(try hash(runtime.checked("engine/files.json"))),
                          "module_files_sha256":.string(try hash(runtime.checked("modules/files.json")))]
        let source:SJ=["coordinates":"LPS","units":"mm","spatial":study.raw["spatial"],"shape":study.raw["shape"],
                       "phase":.string(draft.phase.rawValue),"phase_source":.string(draft.phase == .unspecified ? "unknown":"manual"),
                       "registration":"native_image_frame","study_sha256":.string(study.digest),
                       "dual":.bool(study.dual),"contacts":study.raw["contacts"],"approved":tree["approved"],
                       "interval_mm":study.raw["interval"],"spur_mm":study.raw["spur"],"closing_mm":study.raw["closing"]]
        let assumptions:SJ=["source":"research_defaults","young_modulus_pa":initial["E"],"thickness":"0.05 * (Rp + Rd)",
                            "wall_thickness_source":"assumed","pressure_pa":initial["Pd"],"external_pressure_pa":initial["Pext"],
                            "initial_trial_s":trial["duration"],"intervals":trial["steps"],"settings":state["canvas"]["settings"]]
        let contents:SJ=["version":1,"format":"eonstudio-cta-model","review_required":true,"studio":.string(version),
                         "engines":revisions,"source":source,"ports":.array(ports),"assumptions":assumptions,
                         "network_units":"m","reference_mesh":.bool(draft.mesh),"files":.object(files)]
        guard files["tree1d.json"] != nil,ports.count==study.outlets.count,
              try SJ(data:Data(contentsOf:root.checked("tree1d.json",maxBytes:4_000_000)))==tree else{
            throw StudioFailure("生成记录期间 1D 模型已变化，请重新生成。")
        }
        try contents.data(pretty:true).write(to:root.child(manifest),options:.withoutOverwriting)
    }
    static func export(_ root:URL,to parent:URL)throws->URL{
        let fm=FileManager.default
        let record=try Data(contentsOf:root.checked(manifest,maxBytes:4_000_000))
        let info=try SJ(data:record)
        let tree=try SJ(data:Data(contentsOf:root.checked("tree1d.json",maxBytes:4_000_000)))
        let names=artifacts(tree)
        guard info["format"].text=="eonstudio-cta-model",info["version"].int==1,Set(info["files"].keys)==names
        else{throw StudioFailure("导出清单与模型文件不一致。")}
        let token=UUID().uuidString
        let staging=parent.child(".eon-export-"+token)
        let target=parent.child("EON CTA "+String(token.prefix(8)))
        try fm.createDirectory(at:staging,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        var finished=false
        defer{if !finished{try? fm.removeItem(at:staging)}}
        for name in names.sorted(){
            try Task.checkCancellation()
            let source=try root.checked(name,maxBytes:256<<20)
            let copy=staging.child(name)
            try fm.copyItem(at:source,to:copy)
            guard try hash(copy)==info["files"][name].text else{throw StudioFailure("\(name) 在生成后已更改，请重新生成。")}
        }
        try record.write(to:staging.child(manifest),options:.withoutOverwriting)
        try Task.checkCancellation()
        try fm.moveItem(at:staging,to:target)
        finished=true
        return target
    }
}

@MainActor extension SuiteStore {
    func exportVessels(){
        guard !running,let root=vascular.built,let parent=StudioFiles.pick([],directory:true) else{return}
        perform("校验并导出重建模型"){[self] in
            let task=Task.detached{try VascularModel.export(root,to:parent)}
            let url=try await withTaskCancellationHandler{try await task.value}onCancel:{task.cancel()}
            status="已导出 "+url.lastPathComponent
            NSWorkspace.shared.activateFileViewerSelecting([url])
        }
    }
}
