import SwiftUI

struct CardioPanelHost:View {
    @ObservedObject var model:CardioStore
    let item:CardioPanel
    var body:some View {
        if !model.pending.isEmpty && [.solver,.tree,.load,.boundary,.assistant,.study,.refinement,.equation,.research].contains(item) {
            CardioDialog(model:model,title:"继续前请先确认模块参数",subtitle:"将校验所有待应用的修改。校验失败时保留原始输入。",width:510,height:280){
                List(model.pending.keys.sorted(),id:\.self){id in
                    HStack{Text(id);Spacer();Button("继续编辑"){model.hideInspector=false;model.locate(id)}}
                }
                HStack{Button("还原全部"){model.resetFields()};Spacer();Button("应用并继续"){model.applyFields()}.buttonStyle(.borderedProminent)}.padding()
            }
        } else { panel }
    }
    @ViewBuilder private var panel:some View {
        switch item {
        case .regulation:RegulationComparisonPanel(model:model)
        case .recovery:RecoveryPanel(model:model)
        case .solver:SolverEditor(model:model)
        case .tools:CardioTools(model:model)
        case .history:RunHistory(model:model)
        case .equation:EquationPanel(model:model)
        case .locate,.scenarios:ProjectPicker(model:model,locate:item == .locate)
        case .boundary:BoundaryPanel(model:model)
        case .tree:TreeEditor(model:model)
        case .load:LoadPanel(model:model)
        case .research:ResearchPanel(model:model)
        case .study:StudyPanel(model:model)
        case .refinement:RefinementPanel(model:model)
        case .profiles:ProfilePanel(model:model)
        case .waves:WavePanel(model:model)
        case .assistant:AssistantPanel(model:model)
        }
    }
}

struct ProjectPicker:View {
    @ObservedObject var model:CardioStore
    var locate:Bool
    @State private var text=""
    @State private var group="全部"
    @State private var selected:String?
    private var all:[SJ] {locate ? model.blocks:model.library["examples"].items}
    private var groups:[String] {
        var result=["全部"]
        for row in all where !result.contains(row["group"].text){result.append(row["group"].text)}
        return result
    }
    private func pick(_ key:String) {
        if locate {model.locate(key)}else{model.example(key)}
    }
    var body:some View {
        let rows=all.filter{row in
            CardioStore.matches(row,text) && (group=="全部" || row["group"].text==group)
        }
        let field=locate ? "id":"key"
        let lookup=Dictionary(rows.map{($0[field].text,$0)},uniquingKeysWith:{a,_ in a})
        return CardioDialog(model:model,title:locate ? "定位模块":"算例库",
                            subtitle:locate ? "查找模块或树端口。支持用空格组合关键词。":"输入多个关键词筛选，例如「1D 调节」或「Willis33 右」。",
                            width:695,height:564) {
            VStack(spacing:10){
                if !locate {
                    Picker("分类",selection:$group){
                        ForEach(groups,id:\.self){Text($0).tag($0)}
                    }.labelsHidden().pickerStyle(.segmented)
                }
                StudioSearchList(prompt:locate ? "搜索名称、标识、类型或端口":"搜索名称、编号或分组",query:$text,
                                 selection:$selected,ids:rows.map{$0[field].text},activate:pick){key,active in
                    let row=lookup[key] ?? .null
                    HStack(spacing:9) {
                        Text(row[locate ? "id":"group"].text).font(.caption.monospaced()).foregroundStyle(.secondary)
                            .frame(width:89,alignment:.leading).lineLimit(1).truncationMode(.middle)
                        Text(row["title"].text).lineLimit(2).fontWeight(active ? .semibold:.regular)
                        Spacer()
                        Text(row[locate ? "kind":"key"].text).font(.caption.monospaced()).foregroundStyle(.secondary).lineLimit(1)
                        Image(systemName:active ? "return":"chevron.right").font(.caption).foregroundStyle(.secondary)
                    }
                }
                if let selected,let values=lookup[selected]?["meanMlS"].items,values.count==6 {
                    Text("表 2 参考均值 · 右/左 ACA、MCA、PCA（mL/s）  "+values.map(\.text).joined(separator:"  "))
                        .font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                }
                HStack{
                    Text("\(rows.count) 项").monospacedDigit()
                    if rows.isEmpty && group != "全部" {Button("查看全部分组"){group="全部"}}
                    Spacer()
                    Text("↑ ↓ 选择   ↩ "+(locate ? "定位":"打开"))
                }.font(.callout).foregroundStyle(.secondary)
            }.padding(15)
        }
    }
}

struct RunHistory:View {
    @ObservedObject var model:CardioStore
    @State private var query=""
    @State private var choice:String?
    var body:some View {
        let filtered=model.history.filter{query.isEmpty || ($0["model"].text+$0["status"].text+$0["id"].text).localizedCaseInsensitiveContains(query)}
        CardioDialog(model:model,title:"计算历史",subtitle:"每次回放都会检查工程快照和原始数据。",width:788,height:550) {
            VStack(spacing:12){
                TextField("筛选模型、日期或状态",text:$query).textFieldStyle(.roundedBorder)
                if model.history.isEmpty {StudioEmpty("暂无记录","clock","完成一次计算后，结果将出现在这里。")}
                else {
                    List(selection:$choice){
                        ForEach(filtered.indices,id:\.self){i in
                            let row=filtered[i]
                            HStack(spacing:16){
                                Text(row["route"].text).font(.headline).frame(width:66,alignment:.leading)
                                VStack(alignment:.leading,spacing:4){
                                    if !row["model"].text.isEmpty {Text(row["model"].text).fontWeight(.medium)}
                                    Text(row["status"].text).font(.callout).foregroundStyle(.secondary)
                                }
                                Spacer()
                                Text(String(row["completed"].text.prefix(19)).replacingOccurrences(of:"T",with:" ")).font(.caption.monospaced())
                            }.padding(.vertical,7).tag(row["folder"].text)
                        }
                    }.listStyle(.bordered(alternatesRowBackgrounds:true))
                    HStack {
                        Button("显示目录"){if let choice{NSWorkspace.shared.open(URL(fileURLWithPath:choice))}}
                        Spacer()
                        Button("叠加比较"){if let choice{model.replay(choice,overlay:true)}}.disabled(!model.hasOutput || model.channelNames.isEmpty || model.channelNames.count+model.comparisons.count>=4 || choice==model.output["folder"].text || model.comparisons.contains{$0["folder"].text==choice})
                        Button("恢复工程和结果"){if let choice{model.replay(choice,restore:true)}}
                        Button("查看结果"){if let choice{model.replay(choice)}}.buttonStyle(.borderedProminent)
                    }.disabled(choice==nil)
                }
            }.padding(16)
        }
    }
}

struct EquationPanel:View {
    @ObservedObject var model:CardioStore
    var body:some View{
        let eq=model.block["equations"]
        CardioDialog(model:model,title:model.block["title"].text+" · 方程",subtitle:model.selectedID ?? "",width:700,height:480){
            ScrollView{
                VStack(alignment:.leading,spacing:18){
                    Text(eq["summary"].text).font(.headline)
                    ForEach(eq["lines"].items.indices,id:\.self){i in
                        StudioEquation(source:eq["lines"][i].text).padding(12).frame(maxWidth:.infinity,alignment:.leading)
                            .background(.quaternary,in:RoundedRectangle(cornerRadius:8))
                    }
                    Text(eq["notes"].text).lineSpacing(5).textSelection(.enabled)
                    Button("复制 LaTeX"){StudioFiles.copy(eq["copyText"].text)}
                }.padding(20)
            }
        }
    }
}

private struct RecoveryPanel:View {
    @ObservedObject var model:CardioStore
    @State private var removal:URL?
    var body:some View {
        CardioDialog(model:model,title:"恢复工程",subtitle:"打开副本后请另存为工程。关闭本窗口会保留副本，正在编辑的工程不会出现在这里。",width:680,height:434){
            if model.drafts.isEmpty {
                StudioEmpty("暂无可恢复的工程","clock.arrow.circlepath","编辑画布时会在本机自动备份。")
            }else{
                List(model.drafts,id:\.self){file in
                    let values=try? file.resourceValues(forKeys:[.contentModificationDateKey,.fileSizeKey])
                    HStack(spacing:12){
                        Image(systemName:"doc.badge.clock").font(.title2).foregroundStyle(.secondary)
                        VStack(alignment:.leading,spacing:4){
                            Text(values?.contentModificationDate?.formatted(date:.abbreviated,time:.standard) ?? "自动备份").font(.headline)
                            Text(ByteCountFormatter.string(fromByteCount:Int64(values?.fileSize ?? 0),countStyle:.file)
                                 + " · " + String(file.lastPathComponent.prefix(8))).foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button("恢复"){model.recover(file)}
                        Button{removal=file}label:{Image(systemName:"trash")}.help("删除此恢复副本")
                    }.padding(.vertical,7)
                }.confirmationDialog("永久删除这个恢复副本？",isPresented:Binding(get:{removal != nil},set:{if !$0{removal=nil}}),presenting:removal){url in
                    Button("删除副本",role:.destructive){model.removeDraft(url)}
                    Button("取消",role:.cancel){}
                }
            }
        }
    }
}
