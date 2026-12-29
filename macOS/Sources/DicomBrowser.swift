import SwiftUI

struct DicomBrowser:View {
    @ObservedObject var model:SuiteStore
    let catalog:DicomCatalog
    @State private var chosen:DicomChoice?
    init(model:SuiteStore,catalog:DicomCatalog){
        self.model=model;self.catalog=catalog
        let existing=model.input.dicom
        if let existing,model.input.source==catalog.folder,catalog.series.contains(existing.series){
            _chosen=State(initialValue:existing)
        }else{
            _chosen=State(initialValue:catalog.series.first{$0.problem==nil}.map(DicomChoice.init))
        }
    }
    var body:some View{
        VStack(spacing:0){
            HStack(spacing:11){
                Image(systemName:"square.stack.3d.up").font(.title2).foregroundStyle(.teal)
                VStack(alignment:.leading,spacing:3){
                    Text("DICOM 序列与裁剪").font(.title3.bold())
                    Text(catalog.folder.lastPathComponent+" · \(catalog.series.count) 组")
                        .font(.callout).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                }
                Spacer()
                Button("取消"){model.catalog=nil}.keyboardShortcut(.cancelAction)
            }.padding(.horizontal,19).padding(.vertical,13).background(.bar)
            Divider()
            HStack(spacing:0){
                choices.frame(width:203)
                Divider()
                if let chosen{
                    DicomCropEditor(model:model,folder:catalog.folder,choice:chosen).id(chosen.series.id)
                }else{
                    StudioEmpty("暂无可用序列","exclamationmark.triangle","请检查左侧原因，再选择经典单帧 CT 或 MR 目录。")
                        .frame(maxWidth:.infinity,maxHeight:.infinity)
                }
            }
        }.frame(minWidth:880,idealWidth:986,maxWidth:1470,minHeight:534,idealHeight:594,maxHeight:960)
    }
    private var choices:some View{
        ScrollView{
            LazyVStack(alignment:.leading,spacing:6){
                ForEach(catalog.series){row in
                    let active=chosen?.series.id==row.id
                    Button{
                        if !active{chosen=DicomChoice(row)}
                    }label:{
                        VStack(alignment:.leading,spacing:6){
                            HStack(spacing:4){
                                Text(row.title).font(.body.weight(.medium)).lineLimit(2)
                                Spacer(minLength:0)
                                if active{Image(systemName:"checkmark.circle.fill").foregroundStyle(Color.accentColor)}
                            }
                            Text(row.description).font(.callout).monospacedDigit()
                                .foregroundStyle(row.problem==nil ? Color.secondary:Color.orange)
                                .fixedSize(horizontal:false,vertical:true)
                        }.padding(10).frame(maxWidth:.infinity,alignment:.leading)
                            .background(active ? Color.accentColor.opacity(0.14):Color.clear,in:RoundedRectangle(cornerRadius:8))
                            .contentShape(Rectangle())
                    }.buttonStyle(.plain).disabled(row.problem != nil)
                }
            }.padding(10)
        }.background(.bar)
    }
}

struct DicomCropEditor:View {
    @ObservedObject var model:SuiteStore
    let folder:URL
    let series:DicomSeries
    @State private var values:[String]
    @State private var preview:DicomPreview?
    @State private var failure:String?
    @State private var axis=2
    @State private var levels:[Int]
    @State private var retry=0
    @GestureState private var drag:DragGesture.Value?
    init(model:SuiteStore,folder:URL,choice:DicomChoice){
        self.model=model;self.folder=folder;series=choice.series
        _values=State(initialValue:Self.entries(choice.crop))
        _levels=State(initialValue:zip(choice.crop.start,choice.crop.end).map{($0+$1)/2})
    }
    private static func entries(_ crop:DicomCrop)->[String]{
        zip(crop.start,crop.end).flatMap{[String($0),String($1)]}
    }
    private var crop:DicomCrop?{
        var result=DicomCrop(series.dimensions)
        for i in 0..<3{
            guard let a=Int(values[2*i]),let b=Int(values[2*i+1]),a>=1,b<=series.dimensions[i],a<=b else{return nil}
            result.set(i,lower:a,upper:b)
        }
        return result
    }
    private var doubleLumen:Bool {
        model.input.source==folder && model.input.dicom?.series==series && model.input.dual
    }
    private var overLimit:Bool {
        guard let crop else{return true}
        return crop.count>(doubleLumen ? 2_000_000:128_000_000)
    }
    var body:some View{
        VStack(spacing:0){
            HStack(spacing:0){
                VStack(alignment:.leading,spacing:10){
                    HStack{
                        Text("采样预览").font(.headline)
                        Spacer()
                        Picker("视图",selection:$axis){
                            ForEach([2,1,0],id:\.self){i in Text(VolumeStack.planeNames[i]).tag(i)}
                        }.pickerStyle(.segmented).labelsHidden().frame(width:154)
                    }
                    viewer.frame(minHeight:196)
                    slider
                    Text("拖框选取范围，切换平面可调整第三个方向。预览经过抽样，分割使用原始分辨率。")
                        .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
                }.padding(16)
                Divider()
                inspector.frame(width:243)
            }
            Divider()
            HStack(spacing:9){
                if let issue=model.error {
                    Text(issue).foregroundStyle(.red).font(.callout).lineLimit(2).help(issue)
                }else{
                    Text("仅本机读取 · 不显示患者字段").font(.callout).foregroundStyle(.secondary)
                }
                Spacer()
                Button("载入设置"){accept(false)}.disabled(overLimit || model.running || failure != nil)
                    .help("先载入影像范围，以便手动调整阈值和种子")
                Button("载入并分割"){accept(true)}.buttonStyle(.borderedProminent)
                    .disabled(overLimit || model.running || preview==nil).keyboardShortcut(.defaultAction)
            }.padding(.horizontal,17).frame(height:56).background(.bar)
        }.task(id:retry){
            failure=nil
            do{
                let result=try await model.service.dicomPreview(folder,row:series)
                try Task.checkCancellation()
                preview=result
            }catch{if !Task.isCancelled{failure=error.localizedDescription}}
        }
    }
    private func accept(_ start:Bool){
        guard let crop,!overLimit else{return}
        var plan=DicomChoice(series);plan.crop=crop
        model.acceptSeries(plan,runNow:start)
    }
    private var slider:some View{
        let count=series.dimensions[axis]
        return HStack(spacing:8){
            Text("第 \(levels[axis]) / \(count) 层").font(.callout.monospacedDigit()).fixedSize()
            Slider(value:Binding(get:{Double(levels[axis])},set:{levels[axis]=min(count,max(1,Int($0.rounded())))}),
                   in:1...Double(max(count,2)),step:1)
            Stepper("调整层号",value:$levels[axis],in:1...count).labelsHidden()
            Button("选区中心"){
                if let crop {levels=zip(crop.start,crop.end).map{($0+$1)/2}}
            }.disabled(crop==nil)
        }.controlSize(.small).disabled(count==1 || preview==nil)
    }
    private var viewer:some View{
        GeometryReader{proxy in
            ZStack{
                Color(red:0.048,green:0.083,blue:0.132)
                if let preview,let image=try? preview.plane(axis,layer:levels[axis]){
                    let size=preview.fit(axis,in:proxy.size)
                    imageView(image,size:size)
                }else if let failure{
                    VStack(spacing:12){
                        Text(failure).foregroundStyle(.white).multilineTextAlignment(.center).textSelection(.enabled)
                        Button("重试预览"){retry+=1}
                    }.padding(20)
                }else{
                    VStack(spacing:11){
                        ProgressView().controlSize(.small)
                        Text("正在读取预览…").foregroundStyle(.white)
                    }
                }
            }.clipShape(RoundedRectangle(cornerRadius:11))
        }
    }
    private func proposed(_ gesture:DragGesture.Value,_ size:CGSize)->DicomCrop{
        func relative(_ p:CGPoint)->CGPoint {CGPoint(x:p.x/size.width,y:p.y/size.height)}
        var result=crop ?? DicomCrop(series.dimensions)
        if size.width>0 && size.height>0{
            result.select(relative(gesture.startLocation),relative(gesture.location),axis:axis)
        }
        return result
    }
    private func imageView(_ image:CGImage,size:CGSize)->some View{
        let current=drag.map{proposed($0,size)} ?? crop
        return Image(decorative:image,scale:1).resizable().interpolation(.medium)
            .frame(width:size.width,height:size.height)
            .overlay{
                if let current{
                    let rect=current.rect(axis:axis,in:size)
                    let outside=levels[axis]<current.start[axis] || levels[axis]>current.end[axis]
                    Canvas{context,canvas in
                        var mask=Path(CGRect(origin:.zero,size:canvas))
                        mask.addRect(rect)
                        context.fill(mask,with:.color(.black.opacity(0.59)),style:FillStyle(eoFill:true))
                        context.stroke(Path(rect.insetBy(dx:min(1,rect.width/3),dy:min(1,rect.height/3))),
                                       with:.color(outside ? .orange:.mint),lineWidth:2)
                    }
                    if outside{
                        Text("当前层在选区外").font(.callout.weight(.medium)).foregroundStyle(.orange)
                            .padding(7).background(.black.opacity(0.75),in:Capsule())
                    }
                }
            }.contentShape(Rectangle())
            .gesture(DragGesture(minimumDistance:4)
                .updating($drag){value,state,_ in state=value}
                .onEnded{value in values=Self.entries(proposed(value,size))})
    }
    private var inspector:some View{
        ScrollView{
            VStack(alignment:.leading,spacing:12){
                HStack{
                    Text("裁剪范围").font(.headline)
                    Spacer()
                    Button("恢复全图"){values=Self.entries(DicomCrop(series.dimensions))}.controlSize(.small)
                }
                Text("从 1 开始，包含起止两层。").font(.callout).foregroundStyle(.secondary)
                Grid(alignment:.leading,horizontalSpacing:8,verticalSpacing:9){
                    GridRow{
                        Text("轴");Text("起点");Text("终点");Text("上限")
                    }.foregroundStyle(.secondary).font(.caption)
                    ForEach(0..<3,id:\.self){i in
                        GridRow{
                            Text(["X","Y","Z"][i]).font(.body.weight(.medium))
                            number(i,0)
                            number(i,1)
                            Text(String(series.dimensions[i])).monospacedDigit().foregroundStyle(.secondary)
                        }
                    }
                }
                Text(series.spacing.map{studioFormat($0,4)}.joined(separator:" × ")+" mm")
                    .monospacedDigit().foregroundStyle(.secondary).font(.callout)
                Divider()
                if let crop{
                    Text(crop.summary).font(.system(.title3,design:.rounded).weight(.semibold)).monospacedDigit()
                    Text("\(crop.count) 个体素").font(.callout).foregroundStyle(.secondary)
                    capacity("单腔分割",crop.count,128_000_000)
                    capacity("中心线",crop.count,8_000_000)
                    capacity("双腔分割",crop.count,2_000_000)
                    if overLimit{StudioNotice(text:"当前模式超出容量，请缩小选区。",warning:true)}
                }else{StudioNotice(text:"起点不能大于终点。请输入范围内的整数。",warning:true)}
            }.padding(15).frame(maxWidth:.infinity,alignment:.leading)
        }.background(.bar)
    }
    private func number(_ axis:Int,_ end:Int)->some View{
        let index=2*axis+end
        let invalid = !(1...series.dimensions[axis]).contains(Int(values[index]) ?? 0)
        return TextField("",text:$values[index]).textFieldStyle(.roundedBorder).monospacedDigit()
            .accessibilityLabel(["X","Y","Z"][axis]+(end==0 ? " 起点":" 终点"))
            .foregroundStyle(invalid ? Color.red:Color.primary).frame(minWidth:42,maxWidth:60)
    }
    private func capacity(_ label:String,_ count:Int,_ limit:Int)->some View{
        HStack{
            Image(systemName:count<=limit ? "checkmark.circle":"exclamationmark.triangle")
                .foregroundStyle(count<=limit ? Color.teal:Color.orange)
            Text(label)
            Spacer()
            Text("≤ \(limit/10000) 万").foregroundStyle(.secondary).font(.caption.monospacedDigit())
        }.help("仅检查体素数量，后续还需核对分割、拓扑和网格。")
    }
}
