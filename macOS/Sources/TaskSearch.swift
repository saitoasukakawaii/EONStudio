import SwiftUI

/// A shortcut delegates to the same open/edit handlers as buttons and file drops.
@MainActor struct StudioAction {
    let key:String
    let name:String
    let group:String
    let icon:String
    let hint:String
    let perform:(StudioSession)->Void
    init(_ key:String,_ name:String,_ group:String,_ icon:String,_ hint:String="",perform:@escaping(StudioSession)->Void){
        self.key=key;self.name=name;self.group=group;self.icon=icon;self.hint=hint;self.perform=perform
    }
    func matches(_ text:String)->Bool{
        StudioSearch.matches(text,in:[key,name,group,hint])
    }
    static func list(_ session:StudioSession,catalog:SJ)->[StudioAction] {
        var items:[StudioAction]=[
            .init("open","打开工程、影像或结果…","文件","folder","⌘O · eon eoncta eonview msh nii pvd vtu"){$0.choose()},
            .init("cardio","EONCardio · 血流建模","工作区","waveform.path.ecg","⌘1 · 0D 1D"){$0.show("cardio")},
            .init("heartbeat","四腔心脏与末梢调节","快速开始","heart.text.square","闭环 · 对照 · 40 拍 heartRegulated"){$0.useCardio{$0.example("heartRegulated")}},
            .init("outlets","双出口 · RCR 与小血管树","快速开始","arrow.triangle.branch","末梢调节 · 10 拍 RegulatedOutlets"){$0.useCardio{$0.example("RegulatedOutlets")}},
            .init("history","查看心血管计算历史","EONCardio","clock.arrow.circlepath","结果 · 回放 · 恢复"){$0.useCardio{$0.runs()}},
            .init("solver","求解设置","EONCardio","slider.horizontal.3","时间 步长 周期 耦合 心率"){$0.useCardio{$0.panel = .solver}},
            .init("library","打开算例库","EONCardio","books.vertical","⇧⌘L · 示例"){$0.useCardio{$0.panel = .scenarios}},
            .init("locate","定位模块或端口","EONCardio","scope","⌘G · 画布"){$0.useCardio{$0.panel = .locate}},
            .init("study","敏感性分析与参数反演","EONCardio","chart.xyaxis.line","校准 拟合 优化"){$0.useCardio{$0.panel = .study}},
            .init("research","袖带、微循环与闭环","EONCardio","flask","研究 实验"){$0.useCardio{$0.panel = .research}},
            .init("waves","波分析与反射","EONCardio","waveform","分离 脉搏波"){$0.useCardio{$0.panel = .waves}},
            .init("recover","恢复未保存的工程","EONCardio","arrow.counterclockwise","草稿 副本"){$0.useCardio{$0.findDrafts()}},
            .init("viewer","三维分析与回放","工作区","play.rectangle","⌘5 · 主动脉弓 双腔夹层"){$0.show("viewer")},
            .init("guide","使用指南","帮助","questionmark.circle","快捷键 · 离线手册"){$0.show("guide")}
        ]
        if session.cardio.output["canCompareRegulation"].flag {
            items.insert(.init("comparison","调节对照","当前结果","chart.xyaxis.line","逐拍均值 CSV 关闭 开启"){$0.useCardio{$0.compareRegulation()}},at:1)
        }
        let image=session.image
        if image.canStartReview {
            let label=image.hasReview ? (image.stale ? "继续复核上次分割":"继续复核血管截面"):"从分割重建血管"
            items.insert(.init("review",label,"EONMedImage","point.3.connected.trianglepath.dotted",
                               image.outputTitle+" · CTA 中心线 1D 网格"){s in
                s.show("image")
                if s.image.canStartReview {s.image.startReview()}
            },at:1)
        }
        for module in SuiteModule.allCases {
            items.append(.init(module.id,module.title+" · "+module.heading,"工作区",module.symbol,
                               module.formats.joined(separator:" ")){session in session.show(module.id)})
            items.append(.init(module.id+"/history","查看历史结果",module.title,"clock.arrow.circlepath","恢复 重新打开"){session in
                let store=session.model(module)
                session.show(module.id)
                if !store.running && !store.presentingDialog {store.findHistory()}
            })
        }
        for example in [ImageExample.branch,.dual,.blind] {
            items.append(.init("image/"+example.rawValue,example.rawValue+" · 合成影像","EONMedImage","point.3.connected.trianglepath.dotted",
                               "CTA 血管重建 中心线 截面"){$0.imageExample(example)})
        }
        items.append(.init("dicom","选择 DICOM 序列目录…","EONMedImage","folder","CT MR 影像 分割 裁剪"){s in
            s.show("image")
            if !s.image.running && !s.image.presentingDialog {s.image.choose(directory:true)}
        })
        for file in session.cardio.recent.prefix(12) {
            let url=URL(fileURLWithPath:file)
            items.append(.init("recent/"+file,url.lastPathComponent,"最近工程","doc",url.deletingLastPathComponent().lastPathComponent){$0.open(url)})
        }
        for item in catalog["examples"].items {
            let key=item["key"].text
            if ["heartRegulated","RegulatedOutlets"].contains(key){continue}
            items.append(.init("example/"+key,item["title"].text,item["group"].text+" 算例","book",key){$0.useCardio{$0.example(key)}})
        }
        return items
    }
}

extension StudioSession {
    func beginSearch(in area:String){
        guard StudioWindows.ids.contains(area),searchArea==nil else{return}
        if area=="cardio" && cardio.panel != nil{return}
        if let module=SuiteModule(rawValue:area),model(module).presentingDialog{return}
        chosenAction=nil;searchArea=area
    }
    func finishSearch(){
        let next=chosenAction
        chosenAction=nil;searchArea=nil
        next?.perform(self)
    }
}

struct TaskSearch:View {
    @ObservedObject var session:StudioSession
    @State private var selected:String?
    @State private var query=""
    @State private var catalog:SJ = .null
    @State private var note=""
    @Environment(\.dismiss) private var dismiss
    var body:some View {
        let available=catalog.isNull ? session.cardio.library:catalog
        let actions=StudioAction.list(session,catalog:available).filter{$0.matches(query)}
        let byKey=Dictionary(actions.map{($0.key,$0)},uniquingKeysWith:{first,_ in first})
        VStack(alignment:.leading,spacing:13){
            StudioSectionTitle("查找操作","\(actions.count) 项")
            StudioSearchList(prompt:"查找工作区、算例、工具或最近工程",query:$query,selection:$selected,ids:actions.map(\.key),
                             activate:{key in session.chosenAction=byKey[key];dismiss()}){key,active in
                if let item=byKey[key]{
                    HStack(spacing:10) {
                        Image(systemName:item.icon).frame(width:28).foregroundStyle(Color.accentColor)
                        VStack(alignment:.leading,spacing:3){
                            Text(item.name).fontWeight(active ? .semibold:.regular).lineLimit(1)
                            if !item.hint.isEmpty {Text(item.hint).font(.caption).foregroundStyle(.secondary).lineLimit(1)}
                        }
                        Spacer()
                        Text(item.group).font(.callout).foregroundStyle(.secondary)
                        Image(systemName:active ? "return":"chevron.right").font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
            HStack {
                Text(note.isEmpty ? "↑ ↓ 选择    ↩ 打开    esc 取消":note).font(.callout).foregroundStyle(.secondary).lineLimit(2)
                Spacer()
                Button("取消"){dismiss()}.keyboardShortcut(.cancelAction)
            }
        }.padding(18).frame(width:632,height:520)
            .task{
                guard session.cardio.library["examples"].isNull else{return}
                do{catalog=try await session.cardio.service.request("catalog")}
                catch{if !Task.isCancelled {note="算例目录暂不可用 · "+error.localizedDescription}}
            }
    }
}
