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
                    Button("载入示例"){model.sample()}
                    if module == .mesh {Button("流固示例"){model.sample(wall:true)}}
                }.controlSize(.small)
                HStack(alignment:.center){
                    Image(systemName:module.symbol).font(.title2).foregroundStyle(Color(nsColor:NSColor(studio:module.tint)))
                    VStack(alignment:.leading,spacing:4){
                        Text(model.input.title).font(.headline).lineLimit(1).truncationMode(.middle)
                        Text(model.input.source?.deletingLastPathComponent().path ?? "高斯噪声 · 固定种子")
                            .font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                    }
                }.padding(12).frame(maxWidth:.infinity,alignment:.leading)
                    .background(.quaternary,in:RoundedRectangle(cornerRadius:9)).help(model.input.source?.path ?? "内置合成数据")
                if module == .image {imaging}
                else{
                    if module == .sim {
                        Button("打开解剖模型…"){if let file=StudioFiles.pick(["eoncase"]){model.select(file)}}
                    }
                    if model.editable {editor}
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
            Button("选择 DICOM 序列目录…"){model.choose(directory:true)}
            Divider()
            StudioSectionTitle("阈值与区域生长")
            HStack(spacing:10){
                inputField("强度下限",$model.input.low)
                inputField("强度上限",$model.input.high)
            }
            inputField("高斯平滑 σ  (mm)",$model.input.sigma)
            VStack(alignment:.leading,spacing:6){
                Text("种子坐标 · LPS (mm)").font(.callout)
                TextField("x, y, z  ·  可选",text:$model.input.seed).textFieldStyle(.roundedBorder)
                HStack{
                    Button(model.marking ? "取消选点":"从切片选点"){
                        model.marking.toggle()
                    }.disabled(model.viewingHistory || model.result?.volume==nil || model.result?.volume?.origin.isEmpty==true)
                    Button("清空种子"){model.input.seed="";model.marking=false}.disabled(model.input.seed.isEmpty)
                }.controlSize(.small)
            }
            Text("留空时保留整个阈值区间，指定种子后仅保留与该点六邻域连通的区域。切片沿体素轴显示。")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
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
