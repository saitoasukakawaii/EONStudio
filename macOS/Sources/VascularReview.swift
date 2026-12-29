import Foundation
import AppKit

/// The archive has no paths or executable payloads. Derived mesh and solver outputs are regenerated.
private struct ReviewFile:Codable,Sendable {
    let format:String
    let version:Int
    let record,images,volume:Data
    let digest:String
    let section,inlet:Int
    let blind,approved:Set<Int>
    let edits:[Int:[Double]]
    let mesh:Bool
    let step:String
    let automaticStep:Bool?
    let phase:AcquisitionPhase?
    init(_ data:VascularDraft)throws{
        guard let src=data.study else{throw StudioFailure("没有可保存的截面。")}
        format="eonstudio-cta-review";version=1
        record=try Data(contentsOf:src.root.checked("study.json",maxBytes:4_000_000))
        guard VascularStudy.hash(record)==src.digest else{throw StudioFailure("原始截面记录已更改。")}
        digest=src.digest;images=src.images;volume=src.volume
        edits=data.edits;section=data.section;inlet=data.inlet;blind=data.blind;approved=data.approved
        mesh=data.mesh;step=data.step;automaticStep=data.automaticStep;phase=data.phase
    }
    func restore(_ root:URL)throws->VascularDraft {
        guard format=="eonstudio-cta-review",version==1,record.count<=4_000_000,images.count<=512*97*97,
              volume.count<=16_000_000,VascularStudy.hash(record)==digest else{throw StudioFailure("复核文件不完整或版本不支持。")}
        try record.write(to:root.child("study.json"),options:.withoutOverwriting)
        try images.write(to:root.child("sections.bin"),options:.withoutOverwriting)
        try volume.write(to:root.child("volume.bin"),options:.withoutOverwriting)
        let study=try VascularStudy(root)
        guard study.rows.indices.contains(section),study.outlets.contains(inlet),
              blind.isSubset(of:Set(study.outlets)),!blind.contains(inlet),
              approved.isSubset(of:Set(study.contacts.map{$0["id"].int})),step.utf8.count<100,
              edits.allSatisfy({key,r in study.rows.indices.contains(key) && VascularStudy.validEdit(r,row:study.rows[key])})
        else{throw StudioFailure("复核记录的端口或截面超出范围。")}
        var draft=VascularDraft()
        draft.install(study);draft.phase=phase ?? .unspecified;draft.section=section;draft.inlet=inlet;draft.blind=blind;draft.approved=approved
        draft.edits=edits;draft.mesh=mesh;draft.step=step;draft.automaticStep=automaticStep ?? false
        return draft
    }
}

extension VascularDraft {
    func saveReview(_ url:URL)throws {
        let record=try ReviewFile(self)
        try JSONEncoder().encode(record).write(to:url,options:.atomic)
    }
    static func loadReview(_ url:URL,root:URL)throws->Self {
        let safe=try url.deletingLastPathComponent().checked(url.lastPathComponent,maxBytes:40<<20)
        return try JSONDecoder().decode(ReviewFile.self,from:Data(contentsOf:safe)).restore(root)
    }
}

@MainActor extension SuiteStore {
    var hasReview:Bool {vascular.study != nil}
    func saveReview() {
        guard let target=StudioFiles.target("血管截面复核.eoncta") else{return}
        do{
            try vascular.saveReview(target);vascular.dirty=false
            status="已保存复核文件 · "+target.lastPathComponent
            error=nil
        }catch{self.error=error.localizedDescription}
    }
    func openReview(_ url:URL) {
        guard module == .image,!running,confirmReplace() else{return}
        perform("核对截面与灰度数据"){[self] in
            let dest=try service.create(jobRoot)
            let loaded=try await Task.detached{try VascularDraft.loadReview(url,root:dest)}.value
            try Task.checkCancellation()
            clear();initialized=true;input=SuiteInput(source:url,solver:input.solver);initial=""
            vascular=loaded;reviewOpen=true
            status="已载入复核文件 · "+url.lastPathComponent
        }
    }
    func startReview(){
        guard !running,module == .image else{return}
        if hasReview {reviewOpen=true;return}
        guard let volume=result?.volume,!stale else{error="请先运行当前输入并检查分割。";return}
        vascular=VascularDraft()
        vascular.loops=volume.dual || snapshot?.loops==true
        if volume.dual {vascular.step="1"}
        reviewOpen=true
        extractSections()
    }
    func extractSections(_ options:VascularDraft?=nil){
        guard let volume=result?.volume,!stale else{error="请先分割本次影像。";return}
        if vascular.dirty && !confirmReplace(){return}
        perform("提取中心线与正交截面"){[self] in
            let request=try (options ?? vascular).extract(volume)
            try await processStudy(request,moving:false)
        }
    }
    func moveCenter(_ point:[Double]){
        perform("重算修订后的截面"){[self] in
            try await processStudy(vascular.center(point),moving:true)
        }
    }
    private func processStudy(_ request:SJ,moving:Bool)async throws {
        let dest=try service.create(jobRoot)
        failedJob=dest
        try await service.run(request,in:dest)
        let data=try await Task.detached{try VascularStudy(dest)}.value
        try Task.checkCancellation()
        failedJob=nil
        vascular.install(data,move:moving)
        status="已载入 \(data.branches.count) 条支路 · \(data.rows.count) 个截面"
    }
    func generateVessels(){
        perform(vascular.mesh ? "生成血管树和参考网格":"生成 1D 血管树"){[self] in
            let req=try vascular.reconstruction()
            let dest=try service.create(jobRoot)
            failedJob=dest
            try await service.run(req,in:dest)
            let summary=try SJ(data:Data(contentsOf:dest.checked("tree1d.json",maxBytes:4_000_000)))
            guard summary["study_sha256"]==req["studyDigest"],summary["inlet"]==req["inlet"],
                  summary["solver_units"].text=="m",summary["geometry_units"].text=="mm" else{
                throw StudioFailure("模型与当前截面记录或单位不匹配。")
            }
            let engine=CardioService(root:dest,runtime:service.runtime)
            let graph=try await engine.request("ctaTree",["folder":.string(dest.path)])
            let file=dest.child("cardio.eon")
            _=try await engine.request("validate",["state":graph["state"]])
            _=try await engine.request("save",["state":graph["state"],"path":.string(file.path)])
            let reload=try await engine.request("open",["path":.string(file.path)])
            guard reload["state"]==graph["state"] else{throw StudioFailure("1D 工程写回校验失败。")}
            try Task.checkCancellation()
            let draft=vascular,runtime=service.runtime
            let version=Bundle.main.object(forInfoDictionaryKey:"CFBundleShortVersionString") as? String ?? "development"
            let record=Task.detached{
                try VascularModel.record(dest,draft:draft,tree:summary,state:graph["state"],runtime:runtime,version:version)
            }
            try await withTaskCancellationHandler{try await record.value}onCancel:{record.cancel()}
            try Task.checkCancellation()
            failedJob=nil
            vascular.summary=summary;vascular.built=dest
            status="已检查 1D 工程 · \(summary["segments"].items.count) 段 · \(summary["ports"].items.count) 个端口"
        }
    }
}
