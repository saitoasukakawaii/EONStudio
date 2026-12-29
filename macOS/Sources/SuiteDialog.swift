import SwiftUI

struct SuiteDialog:View {
    @ObservedObject var model:SuiteStore
    let panel:SuitePanel
    @State private var selection:URL?
    @State private var text=""
    @State private var warning:String?
    var title:String{
        switch panel{
        case .log:model.logTitle;case .audit:"四面体网格检查";case .history:"历史结果";case .editor:model.editable ? "编辑计算输入":"解剖模型清单"
        }
    }
    var body:some View {
        VStack(alignment:.leading,spacing:14){
            Text(title).font(.title2.bold())
            Divider()
            switch panel{
            case .log:
                if model.logs.isEmpty {StudioEmpty("尚无日志","text.alignleft","求解信息会保留在任务目录中。")}
                else {ScrollView([.horizontal,.vertical]){Text(model.logs).textSelection(.enabled).font(.callout.monospaced())}}
            case .audit:audit
            case .history:history
            case .editor:
                if model.editable {
                    TextEditor(text:$text).font(.body.monospaced()).padding(8)
                        .background(Color(nsColor:.textBackgroundColor),in:RoundedRectangle(cornerRadius:8))
                }else{
                    ScrollView{Text(text).font(.body.monospaced()).frame(maxWidth:.infinity,alignment:.leading).textSelection(.enabled)}
                }
            }
            Spacer(minLength:0)
            if let warning {Text(warning).foregroundStyle(.red)}
            HStack{
                switch panel{
                case .log:
                    Button("复制日志"){StudioFiles.copy(model.logs)}
                    Button("刷新",action:model.refreshLog)
                    if let root=model.logFolder{
                        Button("显示任务目录"){NSWorkspace.shared.open(root)}.help(root.path)
                    }
                case .audit:
                    Button("导出 JSON…"){
                        do {try StudioFiles.write(try model.audit.data(pretty:true),name:model.audit["report"]["fileName"].text+".audit.json")}
                        catch{warning=error.localizedDescription}
                    }
                case .history:
                    Button("显示目录"){if let selection{NSWorkspace.shared.open(selection.deletingLastPathComponent())}}.disabled(selection==nil)
                case .editor:
                    if model.editable{Button("恢复载入时的配置"){text=model.initial}}
                }
                Spacer()
                Button("关闭"){model.panel=nil}.keyboardShortcut(.cancelAction)
                if panel == .history {
                    Button("打开结果"){if let selection{model.panel=nil;model.reopen(selection)}}
                        .keyboardShortcut(.defaultAction).disabled(selection==nil)
                }
                if panel == .editor && model.editable {
                    Button("应用到输入"){model.input.text=text;model.panel=nil}.keyboardShortcut(.defaultAction)
                }
            }
        }.padding(20).frame(width:panel == .editor ? 815:674,height:panel == .editor ? 623:493)
            .onAppear{text=model.input.text}
    }
    private var history:some View {
        Group{
            if model.recent.isEmpty {StudioEmpty("尚无计算记录","clock","此目录下没有可读取的结果。也可以打开已有的 result.eonview。")}
            else{
                List(model.recent,id:\.self,selection:$selection){file in
                    let folder=file.deletingLastPathComponent()
                    Label(folder.lastPathComponent,systemImage:"folder").font(.body.monospacedDigit())
                        .padding(.vertical,6).help(folder.path).tag(file)
                }
            }
        }
    }
    private var audit:some View{
        let q=model.audit["report"]
        let rows=[("节点","nodes"),("四面体","cells"),("材料","materials"),("外表面三角形","exteriorFaces"),("材料界面","interfaces"),
                  ("总体积 (m³)","volume"),("最小平均比","minMeanRatio"),("质量最低的单元编号","worstElement")]
        return VStack(alignment:.leading,spacing:10){
            Label(q["fileName"].text,systemImage:"cube.transparent").font(.headline)
            ForEach(rows.indices,id:\.self){i in
                let item=rows[i],value=q[item.1]
                LabeledContent(item.0,value:value.double.map{studioFormat($0,10)} ?? "—").monospacedDigit()
            }
            Divider()
            Text("平均比越接近 1，单元越接近正四面体。网格坐标按米解释。").foregroundStyle(.secondary)
        }.textSelection(.enabled)
    }
}
