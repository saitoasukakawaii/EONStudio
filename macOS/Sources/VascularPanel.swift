import SwiftUI
import AppKit

private struct ContactSelection:Identifiable {let id:Int}

struct VascularPanel:View {
    @ObservedObject var model:SuiteStore
    var transfer:((URL,SuiteModule)->Void)?
    var openCardio:((URL)->Void)?
    @State private var settings=false
    @State private var profile=false
    @State private var selected:ContactSelection?
    private var data:VascularDraft {model.vascular}
    private var canExtract:Bool {model.result?.volume != nil && !model.stale}
    private var disabled:Bool {model.running || !model.hasReview}
    var body:some View{
        VStack(spacing:0){
            header
            Divider()
            if let study=data.study {
                HStack(spacing:0){
                    VascularMap(study:study,draft:$model.vascular,moveCenter:model.moveCenter).frame(width:224)
                    Divider()
                    VascularSection(model:model,study:study).frame(minWidth:360,maxWidth:.infinity)
                    Divider()
                    options(study).frame(width:267)
                }.disabled(model.running)
                    .sheet(isPresented:$profile){
                        BranchProfilePanel(study,draft:$model.vascular,service:model.service)
                    }
                    .sheet(item:$selected){item in
                        VascularContacts(study,draft:$model.vascular,initial:item.id)
                    }
            }else{
                initial
            }
            Divider()
            if let error=model.error {errorBar(error)}
            footer
        }.frame(minWidth:902,idealWidth:1024,maxWidth:1520,minHeight:554,idealHeight:647,maxHeight:1080)
            .interactiveDismissDisabled(model.running)
            .onDisappear{if !model.running{model.error=nil}}
    }
    private var header:some View{
        HStack(spacing:13){
            Image(systemName:"point.3.connected.trianglepath.dotted").font(.title2).foregroundStyle(.teal)
            VStack(alignment:.leading,spacing:3){
                Text("血管重建"+(data.dirty ? " · 未保存":"")).font(.title3.bold())
                if let study=data.study{
                    Text("\(study.rows.count) 个截面  ·  间距 \(data.interval) mm  ·  \(study.outlets.count) 个端口")
                        .font(.callout).foregroundStyle(.secondary)
                }else{Text("中心线与正交截面 · LPS 毫米").foregroundStyle(.secondary)}
            }
            Spacer()
            if model.stale {
                Label("上次分割",systemImage:"exclamationmark.triangle").foregroundStyle(.orange)
                    .help("输入已修改。这里的截面和生成的模型仍来自上次分割。")
            }
            if model.hasReview {
                Button{profile=true}label:{Label("沿程复核…",systemImage:"waveform.path")}
                    .disabled(model.running).help("曲面重建 CPR · 沿支路核对直径和截面")
            }
            if canExtract && model.hasReview{
                Button("重新提取…"){settings=true}.disabled(model.running)
                    .popover(isPresented:$settings,arrowEdge:.bottom){
                        VascularSettings(model:model){settings=false}.padding(17).frame(width:306)
                    }
            }
            Button{model.saveReview()}label:{Label("保存复核…",systemImage:"square.and.arrow.down")}
                .disabled(disabled).help("保存 .eoncta 文件，包含灰度、分割、截面与修订，请妥善保管")
            Button("完成"){model.reviewOpen=false}.disabled(model.running)
                .keyboardShortcut(.cancelAction).help("回到影像窗口，在本次会话中保留复核内容")
        }.padding(.horizontal,18).padding(.vertical,12).background(.bar)
    }
    private var initial:some View{
        VStack(spacing:17){
            Image(systemName:"point.3.connected.trianglepath.dotted").font(.system(size:42)).foregroundStyle(.teal)
            if let busy=model.busy {
                Text(busy).font(.title3.bold())
                Text("将从当前分割中提取支路与截面。可在下方停止任务。").foregroundStyle(.secondary)
            }else{
                VascularSettings(model:model){}.frame(width:320)
            }
        }.frame(maxWidth:.infinity,maxHeight:.infinity)
    }
    private func errorBar(_ message:String)->some View{
        HStack(alignment:.top,spacing:8){
            Image(systemName:"exclamationmark.triangle.fill").foregroundStyle(.orange)
            Text(message).textSelection(.enabled).lineLimit(3).help(message)
            Spacer()
            if let folder=model.failedJob {
                Button("打开日志"){NSWorkspace.shared.activateFileViewerSelecting([folder.child("worker.log")])}
            }
            Button{model.error=nil}label:{Image(systemName:"xmark.circle.fill")}.buttonStyle(.plain).help("关闭提示")
        }.font(.callout).padding(.vertical,7).padding(.horizontal,17).background(.orange.opacity(0.10))
    }
    private func options(_ study:VascularStudy)->some View{
        ScrollView{
            VStack(alignment:.leading,spacing:13){
                if !study.contacts.isEmpty {
                    contacts(study)
                    Divider()
                }
                ports(study)
                Divider()
                generation
                if let reason=blocker {
                    StudioNotice(text:reason,warning:true)
                }else if study.clipped.count>0{
                    StudioNotice(text:"有 \(study.clipped.count) 个截面触边。请用左侧定位按钮核对轮廓。",warning:true)
                }
                let removed=study.raw["removed"].items.count
                let excluded=study.raw["stats"]["excluded"].int
                let added=study.raw["stats"]["added"].int
                if removed+added+excluded>0 {
                    Text("已去除短枝 \(removed) 条，排除 \(excluded) 个体素，闭合新增 \(added) 个体素。")
                        .foregroundStyle(.secondary).font(.caption).fixedSize(horizontal:false,vertical:true)
                }
                Text("研究示例使用 0.2 s 压力脉冲和预设材料。求解前请核对边界和材料。")
                    .foregroundStyle(.secondary).font(.callout).fixedSize(horizontal:false,vertical:true)
                Text("复核文件含灰度和分割数据，请妥善保管。")
                    .foregroundStyle(.secondary).font(.caption).fixedSize(horizontal:false,vertical:true)
            }.padding(15)
        }.background(.bar)
    }
    private func contacts(_ study:VascularStudy)->some View{
        VStack(alignment:.leading,spacing:8){
            StudioSectionTitle("接触候选","已确认 \(data.approved.count) / \(study.contacts.count)")
            ForEach(study.contacts.indices,id:\.self){index in
                let row=study.contacts[index],done=data.approved.contains(index+1)
                Button{selected=ContactSelection(id:index+1)}label:{
                    HStack(spacing:7){
                        Image(systemName:done ? "checkmark.circle.fill":"circle").foregroundStyle(done ? Color.teal:Color.orange)
                        Text("C\(index+1)  ·  \(studioFormat(row["area"].value,4)) mm²").monospacedDigit()
                        Spacer()
                        Text(done ? "查看":"复核").foregroundStyle(Color.accentColor)
                        Image(systemName:"chevron.right").font(.caption).foregroundStyle(.secondary)
                    }.padding(8).background(.background,in:RoundedRectangle(cornerRadius:7)).contentShape(Rectangle())
                }.buttonStyle(.plain)
            }
        }
    }
    private func ports(_ study:VascularStudy)->some View{
        VStack(alignment:.leading,spacing:8){
            StudioSectionTitle("端口","开放出口 \(study.outlets.count-data.blind.count-1)")
            HStack{
                Text("入口")
                Picker("入口",selection:Binding(get:{data.inlet},set:{model.vascular.chooseInlet($0)})){
                    ForEach(study.outlets,id:\.self){node in Text(study.endName(node)).tag(node)}
                }.labelsHidden()
                locate(study,data.inlet)
            }
            ForEach(study.outlets.filter{$0 != data.inlet},id:\.self){node in
                HStack(spacing:7){
                    Text(study.endName(node)).monospacedDigit()
                    Spacer()
                    if study.outlets.count>2{
                        Toggle("盲端",isOn:Binding(get:{data.blind.contains(node)},set:{value in
                            if data.blind.contains(node) != value {model.vascular.toggleBlind(node)}
                        })).help("盲端按零流量处理，参考网格中作为管壁")
                    }else{Text("出口").foregroundStyle(.secondary)}
                    locate(study,node)
                }
            }
            if study.dual && study.outlets.count>2 {
                Text("请核对假腔末端。若无下游出口，请勾选盲端。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            }
        }
    }
    private func locate(_ study:VascularStudy,_ node:Int)->some View{
        Button{model.vascular.section=study.endSection(node)["id"].int}label:{Image(systemName:"scope")}
            .buttonStyle(.borderless).help("定位端口 N\(node) 的截面")
    }
    private var generation:some View{
        VStack(alignment:.leading,spacing:8){
            StudioSectionTitle("生成内容")
            Picker("采集相位",selection:Binding(get:{data.phase},set:{model.vascular.phase=$0;model.vascular.invalidate()})){
                ForEach(AcquisitionPhase.allCases,id:\.self){phase in Text(phase.display).tag(phase)}
            }.help("按来源手动记录，不明确时保留未记录。此项不改变几何或求解参数。")
            Label("1D 血管网络 · \(data.study?.segments ?? 0) 段",systemImage:"checkmark.circle.fill")
            Toggle("同时生成参考网格",isOn:Binding(get:{data.mesh},set:{model.vascular.mesh=$0;model.vascular.invalidate()}))
            if data.mesh {
                HStack{
                    Toggle("自动间距",isOn:Binding(get:{data.automaticStep},set:{value in
                        model.vascular.automaticStep=value;model.vascular.invalidate()
                    }))
                    if !data.automaticStep{
                        TextField("0.8",text:Binding(get:{data.step},set:{model.vascular.step=$0;model.vascular.invalidate()}))
                            .textFieldStyle(.roundedBorder).multilineTextAlignment(.trailing)
                        Text("mm").foregroundStyle(.secondary)
                    }else if data.built != nil {
                        Spacer()
                        Text(studioFormat(data.summary["mesh_step_mm"].value,5)+" mm").monospacedDigit()
                    }
                }
                Text("阶梯状 Tet4 网格，供几何和质量检查。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            }
        }
    }
    private var blocker:String?{
        guard let study=data.study else{return nil}
        if !data.pending.isEmpty {return "还需逐个核对 \(data.pending.count) 处连接。"}
        if data.blind.count>=study.outlets.count-1 {return "至少保留一个开放出口。"}
        if study.segments>256 {return "1D 最多 256 段。请增大截面间距并重新提取。"}
        if data.mesh && !data.automaticStep && !(0.05...5.0).contains(Double(data.step) ?? -1) {return "网格间距应在 0.05 – 5 mm 之间。"}
        return nil
    }
    @ViewBuilder private var footer:some View{
        HStack(spacing:11){
            if let busy=model.busy{
                StudioProgress(text:busy,start:model.start,stop:model.stop)
                Spacer()
            }else if let root=data.built{
                output(root)
            }else{
                Text(model.status).font(.callout).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                    .help(model.status)
                Spacer()
                if let next=data.pending.first{
                    Button("复核下一处…"){selected=ContactSelection(id:next)}.buttonStyle(.borderedProminent)
                }else if model.hasReview{
                    Button(data.mesh ? "生成 1D 与网格":"生成 1D 工程"){model.generateVessels()}
                        .disabled(blocker != nil).buttonStyle(.borderedProminent)
                }
            }
        }.padding(.horizontal,17).frame(minHeight:58).background(.bar)
    }
    private func output(_ root:URL)->some View{
        let summary=data.summary
        return HStack(spacing:10){
            Image(systemName:"checkmark.circle.fill").font(.title3).foregroundStyle(.teal)
            VStack(alignment:.leading,spacing:3){
                Text("已校验 \(summary["segments"].items.count) 段 · \(summary["ports"].items.count) 个端口").font(.headline)
                if data.mesh{
                    Text("\(summary["tetrahedra"].int) 个四面体 · 修正 \(summary["regularized_voxels"].int) 个体素")
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
            Spacer()
            Button("结果目录"){NSWorkspace.shared.open(root)}.help(root.path)
            Button("导出模型…",action:model.exportVessels)
                .help("另建模型文件夹，保存管段、边界和网格，不含源影像。模型仍含解剖几何和空间坐标。")
            if data.mesh,let transfer{
                Button("在 EONMesh 检查"){model.reviewOpen=false;transfer(root.child("eonmesh.json"),.mesh)}
            }
            if let openCardio{
                Button("打开 1D 工程"){model.reviewOpen=false;openCardio(root.child("tree1d.json"))}
                    .buttonStyle(.borderedProminent).help("在 EONCardio 中打开可编辑副本")
            }
        }
    }
}

private struct VascularSettings:View{
    @ObservedObject var model:SuiteStore
    @State private var options:VascularDraft
    var close:()->Void
    init(model:SuiteStore,close:@escaping ()->Void){
        self.model=model;_options=State(initialValue:model.vascular);self.close=close
    }
    var body:some View{
        VStack(alignment:.leading,spacing:13){
            StudioSectionTitle("中心线提取","mm")
            field("截面间距",$options.interval)
            field("短枝阈值",$options.spur)
            if model.result?.volume?.dual != true{
                field("闭合半径",$options.closing)
                Toggle("保留侧支回路",isOn:$options.loops)
            }else{
                Text("双腔模式保留回路，禁用闭合。").foregroundStyle(.secondary)
            }
            Text("较大间距可减少截面数。重新提取会替换当前复核内容。")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            HStack{
                Spacer()
                Button("提取中心线"){close();model.extractSections(options)}.buttonStyle(.borderedProminent)
            }
        }
    }
    private func field(_ text:String,_ binding:Binding<String>)->some View{
        HStack{
            Text(text)
            Spacer()
            TextField(text,text:binding).textFieldStyle(.roundedBorder).frame(width:90)
        }
    }
}
