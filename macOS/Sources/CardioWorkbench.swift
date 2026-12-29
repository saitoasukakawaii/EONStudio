import SwiftUI
import AppKit

struct CardioWorkbench:View {
    @ObservedObject var model:CardioStore
    @Environment(\.openWindow) private var openWindow
    var body:some View {
        VStack(spacing:0) {
            actions
            Divider()
            Group {
                switch model.page {
                case .canvas:
                    GeometryReader{area in
                        VStack(spacing:0){
                            StudioPanes(hideLeft:model.hideLibrary,hideRight:model.hideInspector){
                                ModuleLibrary(model:model)
                            }center:{canvas}right:{ModelInspector(model:model)}
                            if model.hasOutput && model.preview {
                                SignalPreview(model:model,maximum:max(196,area.size.height-226))
                            }
                        }
                    }
                case .log:CardioLog(model:model)
                case .results:SignalDashboard(model:model)
                case .table:ResultBrowser(model:model)
                }
            }.frame(maxWidth:.infinity,maxHeight:.infinity)
            Divider()
            statusBar
        }
        .frame(minWidth:926,minHeight:600)
        .navigationTitle(model.title)
        .navigationSubtitle("EONCardio")
        .toolbar {
            ToolbarItemGroup(placement:.navigation) {
                Button{openWindow(id:"main")} label:{Label("工作区",systemImage:"square.grid.2x2")}
                Button{model.chooseOpen()} label:{Label("打开工程",systemImage:"folder")}.disabled(model.running)
                Button{model.save()} label:{Label("保存",systemImage:"square.and.arrow.down")}.disabled(model.running)
            }
            ToolbarItem(placement:.principal) {
                Picker("视图",selection:$model.page){
                    ForEach(CardioPage.allCases,id:\.self){page in
                        Text(page.rawValue).tag(page).disabled(!model.hasOutput && (page == .results || page == .table))
                    }
                }.pickerStyle(.segmented).labelsHidden().frame(width:266)
            }
            ToolbarItemGroup {
                Button{model.panel = .assistant} label:{Label("AI 助手",systemImage:"sparkles")}.disabled(model.running)
                Button{model.runs()} label:{Label("计算历史",systemImage:"clock.arrow.circlepath")}.disabled(model.running)
                Button{model.panel = .solver} label:{Label("求解设置",systemImage:"slider.horizontal.3")}.disabled(model.running)
                if model.running {
                    Button(role:.destructive,action:model.stop){Label("停止",systemImage:"stop.fill")}.tint(.red)
                }else{
                    Button{model.solve()} label:{Label("运行",systemImage:"play.fill")}
                        .buttonStyle(.borderedProminent).disabled(model.nodes.isEmpty).help("运行工程 · F5")
                }
            }
        }
        .task {model.start()}
        .onDisappear {if model.dirty{model.persistDraft()}}
        .sheet(item:$model.panel,onDismiss:{model.failure=nil;model.inspectedEnd=nil}) { item in
            CardioPanelHost(model:model,item:item)
        }
        .alert("操作未完成",isPresented:Binding(get:{model.panel==nil && model.failure != nil},set:{if !$0 {model.failure=nil}})){
            Button("好"){model.failure=nil}
        }message:{Text(model.failure ?? "")}
        .dropDestination(for:URL.self){urls,_ in
            guard let url=urls.first,!model.running else {return false}
            if url.pathExtension.lowercased()=="zip"{model.importPackage(url)}else{model.open(url)}
            return true
        }
    }
    private var canvas:some View {
        ZStack(alignment:.bottomLeading) {
            CardioCanvas(model:model)
            if model.nodes.isEmpty {
                StudioEmpty("新建血流网络","point.3.connected.trianglepath.dotted","从左侧拖入模块，连接圆形端口。也可以从算例库开始。")
                    .allowsHitTesting(false)
            }
            HStack(spacing:10){
                Button {model.zoom=max(0.08,model.zoom/1.2)} label:{Image(systemName:"minus")}
                Text("\(Int((100*model.zoom).rounded()))%").font(.caption.monospacedDigit()).frame(width:38)
                Button {model.zoom=min(3,model.zoom*1.2)} label:{Image(systemName:"plus")}
                Divider().frame(height:14)
                Button {model.fit()} label:{Image(systemName:"arrow.up.left.and.arrow.down.right")}.help("缩放到全部模块")
            }.buttonStyle(.borderless).padding(.horizontal,12).padding(.vertical,7)
                .background(.regularMaterial,in:Capsule()).overlay(Capsule().stroke(.separator)).padding(15)
        }
    }
    private var actions:some View {
        HStack(spacing:12){
            Button{model.hideLibrary.toggle()}label:{Image(systemName:"sidebar.left")}.help("显示模块库")
            Menu("文件") {
                Button("新建工程"){model.example("empty")}
                Button("打开工程…"){model.chooseOpen()}
                Menu("最近工程") {
                    ForEach(model.recent,id:\.self){item in
                        Button(URL(fileURLWithPath:item).lastPathComponent){model.open(URL(fileURLWithPath:item))}
                    }
                    Divider()
                    Button("清空最近列表（保留文件）"){model.recent=[];model.persist()}
                }.disabled(model.recent.isEmpty)
                Button("恢复未保存的工程…"){model.findDrafts()}
                Button("导入 0D YAML 或 JSON…"){model.chooseOpen(importModel:true)}
                Divider()
                Button("保存"){model.save()}
                Button("另存为…"){model.save(asCopy:true)}
            }
            Menu("算例"){
                Button("浏览算例库…"){model.panel = .scenarios}
                Divider()
                ForEach(["0D","0D 示例库","1D","1D 对照","Willis33","0D–1D"],id:\.self){group in
                    Menu(group){
                        let list=model.library["examples"].items.filter{$0["group"].text==group}
                        ForEach(list.indices,id:\.self){i in Button(list[i]["title"].text){model.example(list[i]["key"].text)}}
                    }
                }
            }
            Menu("求解"){
                Button("编译检查    F4"){model.solve(check:true)}
                Button("运行    F5"){model.solve()}
                Button("求解设置…"){model.panel = .solver}
                Button("加密与收敛研究…"){model.panel = .refinement}
                Button("工具路径…"){model.panel = .tools}
            }
            Menu("研究"){
                Button("参数敏感性与反演…"){model.panel = .study}
                Button("袖带、微循环与闭环…"){model.panel = .research}
                Button("波分析与反射…"){model.panel = .waves}
            }
            Menu("后处理"){
                Button("调节对照…"){model.compareRegulation()}.disabled(!model.output["canCompareRegulation"].flag)
                Button("导入结果包…"){model.importPackage()}
                Button("导出结果包…"){model.exportPackage()}.disabled(!model.hasOutput)
                Button("查看数据表"){model.page = .table}.disabled(!model.hasOutput)
                Button("当前曲线测量"){model.measuring=true;model.page = .results}.disabled(!model.hasOutput)
                Button("在画布预览曲线"){model.preview=true;model.page = .canvas}.disabled(!model.hasOutput)
                Button("沿程场与网络回放…"){model.panel = .profiles}.disabled(!model.output["profiles"].flag)
                Button("打开结果目录"){
                    NSWorkspace.shared.open(URL(fileURLWithPath:model.output["folder"].text))
                }.disabled(!model.hasOutput)
            }
            Menu("日志"){
                Button("运行日志"){model.errorsOnly=false;model.page = .log}
                Button("错误记录"){model.errorsOnly=true;model.page = .log}
            }
            Divider().frame(height:16)
            Button(action:model.undo){Image(systemName:"arrow.uturn.backward")}.help("撤销").disabled(!model.canUndo)
            Button(action:model.redo){Image(systemName:"arrow.uturn.forward")}.help("重做").disabled(!model.canRedo)
            Spacer()
            if model.hasOutput && model.page == .canvas {
                Button{model.preview.toggle()}label:{Label(model.preview ? "收起波形":"预览波形",systemImage:"waveform.path.ecg")}
            }
            Button{model.panel = .locate}label:{Image(systemName:"magnifyingglass")}.help("定位模块")
            Button{model.solve(check:true)}label:{Label("检查",systemImage:"checkmark.circle")}
                .help("编译检查 · F4").disabled(model.nodes.isEmpty)
            Button{model.hideInspector.toggle()}label:{Image(systemName:"sidebar.right")}.help("显示检查器")
        }.buttonStyle(.borderless).menuStyle(.borderlessButton).fixedMenuSizing()
            .foregroundStyle(.primary).padding(.horizontal,14).padding(.vertical,10)
            .background(.bar).disabled(model.running || model.state.isNull)
    }
    private var statusBar:some View {
        HStack(spacing:12){
            if let busy=model.busy {
                StudioProgress(text:busy,start:model.began,stop:model.stop)
            } else {
                let warning=model.stale || model.diagnostic || model.failure != nil || model.log.last?.error==true
                Image(systemName:warning ? "exclamationmark.triangle.fill":"circle.fill")
                    .font(.system(size:8)).foregroundStyle(warning ? .orange:.green)
                Text(model.stale ? "工程已修改，当前曲线来自上一次计算":model.status)
                    .lineLimit(1).truncationMode(.middle).help(model.status)
            }
            Spacer(minLength:12)
            if !model.pending.isEmpty {
                Menu("\(model.pending.count) 项待应用"){
                    Button("应用全部参数"){model.applyFields()}
                    Button("还原全部参数"){model.resetFields()}
                    Divider()
                    ForEach(model.pending.keys.sorted(),id:\.self){id in
                        Button("继续编辑 "+id){model.hideInspector=false;model.locate(id)}
                    }
                }.menuStyle(.borderlessButton).fixedSize().disabled(model.running)
            }
            if model.recoveryNotice {
                Button("可恢复 \(model.drafts.count) 份草稿…"){model.findDrafts()}
                    .buttonStyle(.link).disabled(model.running).help("查看其他会话留下的自动备份")
            }
            if !model.draftStatus.isEmpty {Text(model.draftStatus).lineLimit(1)}
            Text(model.routeName)
            Divider().frame(height:13)
            Text("\(model.nodes.count) 个模块  ·  \(model.wires.count) 条连接")
        }.font(.caption).foregroundStyle(.secondary).padding(.horizontal,14).frame(height:33).background(.bar)
    }
}

private extension View {
    func fixedMenuSizing()->some View { self.menuIndicator(.visible).controlSize(.regular) }
}
private struct CardioLog:View {
    @ObservedObject var model:CardioStore
    @State private var filter=""
    var body:some View {
        let entries=model.log.filter{(!model.errorsOnly || $0.error) && (filter.isEmpty || $0.message.localizedCaseInsensitiveContains(filter))}
        VStack(alignment:.leading,spacing:14) {
            HStack{
                Text("运行日志").font(.title2.bold())
                Picker("筛选",selection:$model.errorsOnly){
                    Text("全部").tag(false)
                    Text("错误 · \(model.log.filter(\.error).count)").tag(true)
                }.pickerStyle(.segmented).labelsHidden().frame(width:190)
                Spacer()
                TextField("查找日志",text:$filter).textFieldStyle(.roundedBorder).frame(width:220)
                Button("复制"){StudioFiles.copy(entries.map(\.message).joined(separator:"\n"))}.disabled(entries.isEmpty)
                Button("清空"){model.log=[]}
            }
            if entries.isEmpty {StudioEmpty(model.errorsOnly ? "没有错误记录":"没有符合条件的日志","checkmark.circle","")}
            else {
                ScrollViewReader { proxy in
                    ScrollView {
                        LazyVStack(alignment:.leading,spacing:8){
                            ForEach(entries){entry in
                                HStack(alignment:.top,spacing:12){
                                    Text(entry.date,style:.time).foregroundStyle(.secondary).frame(width:88,alignment:.trailing)
                                    Text(entry.message).foregroundStyle(entry.error ? Color.red:.primary).textSelection(.enabled)
                                }.font(.system(.callout,design:.monospaced)).id(entry.id)
                            }
                        }.frame(maxWidth:.infinity,alignment:.leading)
                    }.onChange(of:entries.last?.id,initial:true){_,id in if let id {proxy.scrollTo(id,anchor:.bottom)}}
                }
            }
        }.padding(24)
    }
}

private struct SignalPreview:View {
    @ObservedObject var model:CardioStore
    var maximum:CGFloat
    @State private var start:CGFloat?
    @State private var plot=PlotSpec()
    private var identity:[String] {
        [model.output["folder"].text,model.scale.rawValue]+model.channelNames+model.comparisons.map{$0["folder"].text}
    }
    private var height:CGFloat{min(maximum,max(196,model.previewHeight))}
    private func refresh(){
        let lines=model.series()
        plot=PlotSpec(xTitle:model.phaseAxis ? "周期相位 (s)":"时间 (s)",
                      yTitle:lines.first?.unit ?? "",lines:lines)
    }
    var body:some View {
        VStack(spacing:6) {
            ZStack{
                Divider()
                Capsule().fill(.secondary.opacity(0.65)).frame(width:60,height:4)
            }.frame(height:9).contentShape(Rectangle())
            .onHover{over in if over {NSCursor.resizeUpDown.push()}else{NSCursor.pop()}}
            .onTapGesture(count:2){model.previewHeight=248}
            .gesture(DragGesture(minimumDistance:2,coordinateSpace:.global).onChanged{value in
                if start==nil{start=height}
                model.previewHeight=min(maximum,max(196,(start ?? height)-value.translation.height))
            }.onEnded{_ in start=nil})
            .help("拖动调整预览高度，双击复位")
            HStack{
                let records=model.output["traces"].items
                Picker("通道",selection:Binding(get:{model.channelNames.first ?? ""},set:{model.chooseChannel($0,add:false)})){
                    if model.channelNames.isEmpty {Text("选择通道").tag("")}
                    ForEach(records.indices,id:\.self){i in Text(records[i]["caption"].text).tag(records[i]["name"].text)}
                }.frame(maxWidth:276).disabled(model.running)
                Picker("单位",selection:$model.scale){
                    ForEach(SignalUnits.allCases,id:\.self){Text($0.rawValue).tag($0)}
                }.pickerStyle(.segmented).frame(width:186).labelsHidden()
                Spacer()
                Button("测量"){model.measuring=true;model.page = .results}
                Button("独立绘图"){FigureController.show(plot)}.disabled(plot.lines.isEmpty)
                Button("详细曲线"){model.page = .results}
                Button("收起"){model.preview=false}
            }.controlSize(.small).padding(.horizontal,14)
            StudioPlot(spec:plot,change:{plot=$0}).clipShape(RoundedRectangle(cornerRadius:7)).padding(.horizontal,12).padding(.bottom,7)
        }.frame(height:height).background(.bar)
            .onChange(of:identity,initial:true){_,_ in refresh()}
    }
}
