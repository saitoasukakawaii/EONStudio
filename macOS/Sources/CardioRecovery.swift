import Foundation
import Darwin

/// Keep an advisory lock on a separate file, since project contents are atomically replaced.
final class DraftLease {
    let file:URL
    private let descriptor:Int32
    private let lock:URL
    private init(file:URL,fd:Int32,lock:URL){self.file=file;self.descriptor=fd;self.lock=lock}
    deinit{Darwin.close(descriptor)}
    private static func claim(_ file:URL)->DraftLease?{
        let lock=file.deletingPathExtension().appendingPathExtension("lock")
        let fd=Darwin.open(lock.path,O_RDWR|O_CREAT|O_NONBLOCK|O_EXLOCK|O_NOFOLLOW|O_CLOEXEC,0o600)
        guard fd>=0 else{return nil}
        return DraftLease(file:file,fd:fd,lock:lock)
    }
    static func create(in folder:URL)throws->DraftLease{
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
        let url=folder.child(UUID().uuidString+".eon")
        guard let lease=claim(url)else{throw StudioFailure("无法锁定恢复副本")}
        return lease
    }
    static func acquire(_ url:URL,in root:URL)->DraftLease? {
        guard url.deletingLastPathComponent().standardizedFileURL.path==root.standardizedFileURL.path,
              UUID(uuidString:url.deletingPathExtension().lastPathComponent) != nil,url.pathExtension=="eon",
              let copy=claim(url),let value=try? url.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileSizeKey]),
              value.isRegularFile==true,value.isSymbolicLink != true,(value.fileSize ?? Int.max)<=4<<20 else{return nil}
        return copy
    }
    static func available(in root:URL)->[URL]{
        let files=(try? FileManager.default.contentsOfDirectory(at:root,includingPropertiesForKeys:[.contentModificationDateKey],options:[.skipsHiddenFiles])) ?? []
        return files.compactMap{file->(URL,Date)? in
            guard acquire(file,in:root) != nil,
                  let modified=try? file.resourceValues(forKeys:[.contentModificationDateKey]).contentModificationDate else{return nil}
            return (file,modified)
        }.sorted{$0.1>$1.1}.map{$0.0}
    }
    func write(_ snapshot:SJ)throws{
        let bytes=try snapshot.data()
        guard bytes.count<=4<<20 else{throw StudioFailure("恢复副本超过 4 MiB，请另存后检查数据量")}
        try bytes.write(to:file,options:.atomic)
    }
    func discard()throws{
        if FileManager.default.fileExists(atPath:file.path){try FileManager.default.removeItem(at:file)}
        try? FileManager.default.removeItem(at:lock)
    }
}

@MainActor extension CardioStore {
    var recoveryFolder:URL {service.root.child("recovery")}
    func draftChanged(){
        guard dirty else{discardDraft();return}
        if scheduledDraft != nil{return}
        draftStatus="等待自动备份"
        scheduledDraft=Task{[weak self] in
            do{try await Task.sleep(for:.seconds(2))}catch{return}
            self?.persistDraft()
        }
    }
    func persistDraft(){
        scheduledDraft?.cancel();scheduledDraft=nil
        guard dirty else {discardDraft();return}
        do{
            if lease==nil{lease=try DraftLease.create(in:recoveryFolder)}
            try lease?.write(state.with("macInspector",.object(pending)))
            draftStatus="恢复副本已更新"
        }catch{draftStatus="自动备份失败";record(error.localizedDescription)}
    }
    func discardDraft(){
        scheduledDraft?.cancel();scheduledDraft=nil
        do{try lease?.discard()}
        catch{record("无法清理本次恢复副本 · "+error.localizedDescription)}
        lease=nil;draftStatus=""
    }
    func findDrafts(automatic:Bool=false){
        drafts=DraftLease.available(in:recoveryFolder)
        // An explicit project open during startup takes precedence over an
        // automatic sheet. Available drafts stay on disk and in the status bar.
        recoveryNotice=automatic && explicitOpenPending && !drafts.isEmpty
        if !recoveryNotice && (!automatic || !drafts.isEmpty) {panel = .recovery}
    }
    func recover(_ file:URL){
        guard confirmDiscard(afterSaving:{self.recover(file)}) else{return}
        guard let saved=DraftLease.acquire(file,in:recoveryFolder)else{
            failure="副本不存在或正被其他窗口使用";return
        }
        let snapshot:SJ
        do{snapshot=try SJ(data:Data(contentsOf:file))}
        catch{failure="副本不可读 · "+error.localizedDescription;return}
        perform("edit",["state":snapshot.with("macInspector",.null)],label:"正在校验恢复副本"){data in
            self.replace(data,name:"已恢复工程",unsaved:true)
            let ids=Set(self.nodes.map{$0["id"].text})
            self.pending=snapshot["macInspector"].fields.filter{ids.contains($0.key) && !$0.value["params"].isNull}
            self.activePreset="";self.drafts.removeAll{$0==file}
            self.lease=saved;self.persistDraft()
            self.record("已恢复 \(self.nodes.count) 个模块，请另存工程")
        }
    }
    func removeDraft(_ file:URL){
        guard let saved=DraftLease.acquire(file,in:recoveryFolder)else{failure="无法取得恢复副本";return}
        do{try saved.discard();drafts.removeAll{$0==file}}
        catch{failure=error.localizedDescription}
    }
}
