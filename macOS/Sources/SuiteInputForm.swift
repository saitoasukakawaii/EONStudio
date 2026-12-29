import SwiftUI

struct SuiteInputForm:View{
    @ObservedObject var model:SuiteStore
    var module:SuiteModule{model.module}
    var body:some View {
        ScrollView {
            VStack(alignment:.leading,spacing:13){
                StudioSectionTitle("输入")
                HStack{
                    Button("打开文件…"){model.choose()}
                    if module == .image{
                        Menu("载入示例"){
                            ForEach(ImageExample.allCases){sample in
                                Button(sample.rawValue){model.setImageExample(sample)}
                            }
                        }.fixedSize()
                    }else{Button("载入示例"){model.sample()}}
                    if module == .mesh {Button("流固示例"){model.sample(wall:true)}}
                }.controlSize(.small)
                HStack(alignment:.center){
                    Image(systemName:module.symbol).font(.title2).foregroundStyle(Color(nsColor:NSColor(studio:module.tint)))
                    VStack(alignment:.leading,spacing:4){
                        Text(model.input.title).font(.headline).lineLimit(1).truncationMode(.middle)
                        Text(model.input.dicom != nil ? (model.input.source?.lastPathComponent ?? ""):(model.input.source?.deletingLastPathComponent().path ?? "合成数据 · 固定种子"))
                            .font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                    }
                }.padding(12).frame(maxWidth:.infinity,alignment:.leading)
                    .background(.quaternary,in:RoundedRectangle(cornerRadius:9)).help(model.input.source?.path ?? "内置合成数据")
                if model.reviewOnly {
                    Button("继续复核…",action:model.startReview)
                    Text("这是独立复核文件。可继续编辑截面或生成模型。要重新分割，请打开原影像。")
                        .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
                }else if module == .image {imaging}
                else{
                    if module == .sim {
                        Button("打开解剖模型…"){if let file=StudioFiles.pick(["eoncase"]){model.select(file)}}
                    }
                    if model.input.referenceMesh {
                        VascularMeshSummary(model:model)
                    }else if model.editable {editor}
                    else if model.input.ext=="eoncase" {
                        Label("病例输入已绑定",systemImage:"lock.shield").font(.headline)
                        Text("运行前会校验清单与各输入文件，再复制到本次任务的输出目录。").foregroundStyle(.secondary)
                        Button("查看清单…"){model.panel = .editor}
                    }else{
                        Text("将读取已有的网格或节点场。").foregroundStyle(.secondary)
                    }
                    if module == .sim && !model.sourcePreview{solver}
                    if module == .mesh {
                        Divider()
                        Button("四面体网格检查…"){model.inspect(model.auditSource)}
                        Text("检查 Gmsh 2.2 ASCII 网格的体积、外表面、材料界面和最低质量单元。")
                            .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
                    }
                }
                Divider()
                HStack{
                    StudioSectionTitle("输出目录")
                    Spacer()
                    Button("更改…",action:model.chooseRoot).controlSize(.small)
                }
                Text(model.jobRoot.path).font(.caption).foregroundStyle(.secondary)
                    .lineLimit(2).truncationMode(.middle).help(model.jobRoot.path).textSelection(.enabled)
                HStack{
                    Button("打开结果…"){if let file=StudioFiles.pick(["eonview"]){model.reopen(file)}}
                    Button("历史记录",action:model.findHistory)
                }.controlSize(.small)
            }.padding(16).frame(maxWidth:.infinity,alignment:.leading)
        }.background(.bar)
    }
    private var imaging:some View {
        Group{
            HStack{
                Button("DICOM 目录…"){model.choose(directory:true)}
                if let series=model.input.dicom,let folder=model.input.source {
                    Button("序列与裁剪…"){model.scanSeries(folder)}
                        .help(series.crop.summary+" 个体素")
                }
            }
            if let selection=model.input.dicom{
                Text((selection.crop.full ? "完整序列 · ":"已裁剪 · ")+selection.crop.summary)
                    .font(.callout.monospacedDigit()).foregroundStyle(.secondary)
            }
            Divider()
            StudioSectionTitle("阈值与区域生长")
            HStack(spacing:10){
                inputField("强度下限",$model.input.low)
                inputField("强度上限",$model.input.high)
            }
            inputField("高斯平滑 σ  (mm)",$model.input.sigma)
            Toggle("双腔分割",isOn:$model.input.dual)
                .onChange(of:model.input.dual){model.marking=false;model.markFalse=false}
            if model.input.dual {
                Text("分别指定两腔种子。可先关闭双腔并分割，再从切片选点。多个同腔坐标用分号隔开。")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            }
            if let note=model.seedWarning{StudioNotice(text:note,warning:true)}
            seedField(model.input.dual ? "真腔":"种子",false,$model.input.seed)
            if model.input.dual {seedField("假腔",true,$model.input.falseSeed)}
            else{
                Text("留空保留整个阈值区间。选点后仅保留与种子六邻域连通的区域。")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
                Toggle("保留侧支回路",isOn:$model.input.loops)
                    .help("保留可能的再汇合支路，需要逐一检查。双腔模式会自动保留回路。")
            }
        }
    }
    private func seedField(_ name:String,_ secondary:Bool,_ value:Binding<String>)->some View {
        let active=model.marking && model.markFalse==secondary
        return VStack(alignment:.leading,spacing:6){
            HStack(spacing:6){
                Circle().fill(secondary ? Color.orange:Color.teal).frame(width:7,height:7)
                Text(name+" · LPS (mm)").font(.callout)
                Spacer()
                Button(active ? "取消选点":"从切片选点"){
                    model.markFalse=secondary;model.marking = !active
                }.disabled(model.viewingHistory || model.result?.volume==nil || model.result?.volume?.origin.isEmpty==true)
            }.controlSize(.small)
            HStack(spacing:6){
                TextField(model.input.dual ? "x, y, z  ·  必填":"x, y, z  ·  可选",text:value)
                    .textFieldStyle(.roundedBorder).accessibilityLabel(name+"种子坐标")
                if !value.wrappedValue.isEmpty {
                    if model.result?.volume != nil && !model.viewingHistory{
                        Button{model.locateSeed(secondary:secondary)}label:{Image(systemName:"scope")}
                            .buttonStyle(.borderless).help("定位"+name+"种子，重复点击可轮换同腔种子")
                    }
                    Button{value.wrappedValue="";if active {model.marking=false}}label:{Image(systemName:"xmark.circle.fill")}
                        .buttonStyle(.plain).foregroundStyle(.secondary).help("清空"+name+"坐标")
                }
            }
        }
    }
    private func inputField(_ name:String,_ bind:Binding<String>)->some View{
        VStack(alignment:.leading,spacing:5){
            Text(name).font(.callout)
            TextField(name,text:bind).textFieldStyle(.roundedBorder).font(.body.monospacedDigit())
                .foregroundStyle(Double(bind.wrappedValue)?.isFinite==true ? Color.primary:Color.red).labelsHidden()
        }
    }
    private var editor:some View {
        VStack(alignment:.leading,spacing:9){
            HStack {
                StudioSectionTitle((module == .mesh ? "管道配方 · JSON":"求解输入 · YAML")+(model.dirty ? " *":""))
                Spacer()
                Button{model.saveInput()}label:{Image(systemName:"square.and.arrow.down")}.help("另存配置")
                Button{model.panel = .editor}label:{Image(systemName:"arrow.up.left.and.arrow.down.right")}.help("展开编辑器")
            }.buttonStyle(.borderless)
            TextEditor(text:$model.input.text).font(.system(size:11.5,design:.monospaced))
                .padding(6).background(Color(nsColor:.textBackgroundColor),in:RoundedRectangle(cornerRadius:7))
                .overlay(RoundedRectangle(cornerRadius:7).stroke(.separator)).frame(height:module == .mesh ? 251:188)
            Text(module == .mesh ? "可修改管道截面、周向分区、径向层数和轴向尺寸。":
                 (model.input.ext=="msh" ? "已按 +X 直管填入边界 1、2、3 的 Stokes 模板。":"相对网格路径按原始输入文件所在目录解析。"))
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
        }
    }
    private var solver:some View{
        VStack(alignment:.leading,spacing:9){
            HStack{
                StudioSectionTitle("本机求解")
                Spacer()
                Stepper("MPI 进程  \(model.input.ranks)",value:$model.input.ranks,in:1...64).monospacedDigit()
            }
            HStack{
                Text(model.input.solver==model.service.solver ? "随包 EONSim":model.input.solver.lastPathComponent)
                    .lineLimit(1).truncationMode(.middle).help(model.input.solver.path)
                Spacer()
                if model.input.solver != model.service.solver {Button("恢复"){model.input.solver=model.service.solver}}
                Button("选择…"){if let url=StudioFiles.pick([]){model.input.solver=url}}
            }.controlSize(.small)
            if model.input.solver != model.service.solver {
                Text("请仅运行可信程序，并使用与之匹配的 MPI。").font(.caption).foregroundStyle(.orange)
            }
        }
    }
}
