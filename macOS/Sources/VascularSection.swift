import SwiftUI

/// Pixel centres of the odd-sized orthogonal image lie in [-half, +half].
/// SwiftUI and the section bytes both use a top-left origin.
struct SectionTransform {
    let side:CGFloat
    let half:Double
    var center:CGPoint {CGPoint(x:side/2,y:side/2)}
    var scale:Double {Double(side)*48/(97*half)}
    func point(_ index:Int,_ value:Double)->CGPoint {
        let angle=Double.pi*Double(index)/12
        return CGPoint(x:center.x+cos(angle)*value*scale,y:center.y+sin(angle)*value*scale)
    }
    func offsets(_ p:CGPoint)->(Double,Double){
        ((p.x-center.x)/scale,(p.y-center.y)/scale)
    }
    func radius(_ index:Int,_ p:CGPoint)->Double{
        let (x,y)=offsets(p),angle=Double.pi*Double(index)/12
        return min(half,max(half/96,x*cos(angle)+y*sin(angle)))
    }
    func closest(_ p:CGPoint,_ r:[Double])->Int? {
        let distances=r.enumerated().map{index,value in
            let q=point(index,value)
            return hypot(p.x-q.x,p.y-q.y)
        }
        guard let key=distances.indices.min(by:{distances[$0]<distances[$1]}),distances[key]<=15 else{return nil}
        return key
    }
}

struct VascularSection:View {
    @ObservedObject var model:SuiteStore
    let study:VascularStudy
    @Namespace private var plane
    @State private var moving=false
    @State private var showOriginal=false
    @State private var scalePopover=false
    @State private var handle=0
    @GestureState private var drag:DragGesture.Value?
    private var data:VascularDraft {model.vascular}
    private var section:Int {data.section}
    private var row:SJ {data.row}
    private var color:Color {row["lumen"].int==2 ? Color(red:1,green:0.68,blue:0.26):Color(red:0.20,green:0.94,blue:0.88)}
    private var sectionSelection:Binding<Double>{
        Binding(get:{Double(section)},set:{model.vascular.section=min(study.rows.count-1,max(0,Int($0.rounded())))})
    }
    private var canMove:Bool {data.canMove}
    private var surfaceTitle:String {
        let kind=study.dual ? (row["lumen"].int==2 ? "假腔":"真腔"):"正交"
        return "\(kind)截面 \(section+1) / \(study.rows.count)"
    }
    var body:some View{
        VStack(alignment:.leading,spacing:10){
            HStack(spacing:7) {
                Text(surfaceTitle).font(.headline).monospacedDigit()
                Spacer(minLength:1)
                Button{model.vascular.undoEdit()}label:{Label("撤销",systemImage:"arrow.uturn.backward")}
                    .keyboardShortcut("z",modifiers:.command).disabled(data.undo.isEmpty)
                    .help("撤销上一次轮廓修改，并定位到该截面")
                Button("还原本层"){model.vascular.edit(nil)}.disabled(data.edits[section]==nil)
            }.controlSize(.small)
            planeView.frame(minHeight:194)
            slider
            HStack(spacing:8){
                Toggle("移动中心",isOn:$moving).toggleStyle(.button)
                    .disabled(!canMove)
                    .help(data.edits.isEmpty ? "仅能移动支路内部的中心，端口和分叉点锁定":"请先撤销轮廓编辑")
                if data.previous != nil {
                    Button("撤销移点"){model.vascular.undoCenter()}.disabled(!data.edits.isEmpty)
                        .help("恢复移点前的中心线和确认状态")
                }
                Spacer()
                Button("Ø \(studioFormat(data.diameter,5)) mm…"){scalePopover=true}
                    .help("输入等效直径，等比例修改整个截面")
                    .popover(isPresented:$scalePopover){
                        SectionDiameter(draft:$model.vascular,close:{scalePopover=false})
                    }
                Toggle("原轮廓",isOn:$showOriginal).disabled(data.edits[section]==nil)
            }.controlSize(.small)
            if moving {
                Text("在管腔内点选新中心。重算该支路后需重新核对接触候选。")
                    .foregroundStyle(.secondary).font(.callout).frame(height:32,alignment:.leading)
            }else{
                adjustment
            }
            Text("LPS  "+row["point"].numbers.map{studioFormat($0,5)}.joined(separator:" , ")+"  mm")
                .font(.caption.monospacedDigit()).foregroundStyle(.secondary).textSelection(.enabled).lineLimit(1)
        }.padding(16)
            .onChange(of:section){moving=false;handle=0}
            .onChange(of:study.digest){moving=false}
    }
    private var slider:some View{
        HStack(spacing:9){
            Button{model.vascular.section-=1}label:{Image(systemName:"chevron.left")}
                .disabled(section<=0).keyboardShortcut(.leftArrow,modifiers:[]).help("上一截面")
            Slider(value:sectionSelection,in:0...Double(study.rows.count-1),step:1)
                .accessibilityLabel("选择截面").accessibilityValue("\(section+1)")
            Button{model.vascular.section+=1}label:{Image(systemName:"chevron.right")}
                .disabled(section>=study.rows.count-1).keyboardShortcut(.rightArrow,modifiers:[]).help("下一截面")
            Text("B\(data.branch["id"].int) · \(studioFormat(row["s"].value,4)) mm")
                .monospacedDigit().foregroundStyle(.secondary).font(.callout).fixedSize()
        }.controlSize(.small)
    }
    private var adjustment:some View{
        HStack(spacing:7){
            Picker("方向",selection:$handle) {
                ForEach(0..<24,id:\.self){i in Text("\(i*15)°").tag(i)}
            }.labelsHidden().frame(width:68)
            Stepper("\(studioFormat(data.radii[handle],4)) mm",onIncrement:{nudge(1)},onDecrement:{nudge(-1)})
                .monospacedDigit().fixedSize().help("调整所选点，每次 0.05 mm")
            Spacer(minLength:0)
            Text("轮廓").foregroundStyle(.secondary).font(.caption)
            ControlGroup{
                Button("−2%"){scale(0.98)}.disabled(data.resized(data.diameter*0.98)==nil)
                    .help("整个轮廓缩小 2%")
                Button("+2%"){scale(1.02)}
                    .help("整个轮廓放大 2%").disabled(data.resized(data.diameter*1.02)==nil)
            }.fixedSize()
        }.controlSize(.small).frame(height:32)
    }
    private func nudge(_ direction:Double){
        var values=data.radii
        values[handle]=data.clamp(handle,values[handle]+direction*0.05)
        commit(values)
    }
    private func scale(_ factor:Double){
        if let values=data.resized(data.diameter*factor) {commit(values)}
    }
    private func commit(_ values:[Double]){
        if values != data.radii {model.vascular.edit(values==row["radii"].numbers ? nil:values)}
    }
    private var planeView:some View{
        GeometryReader{proxy in
            let size=proxy.size
            let transform=SectionTransform(side:min(size.width,size.height),half:row["half"].value)
            ZStack {
                Color(white:0.07)
                slice(transform)
                VStack(alignment:.leading){
                    HStack {
                        if row["clipped"].int>0 {
                            badge("触边 · \(row["clipped"].int) 个方向",warning:true)
                        }else if data.edits[section] != nil {badge("已修改")}
                        Spacer()
                        badge("±\(studioFormat(row["half"].value,4)) mm")
                    }
                    Spacer()
                    HStack{
                        badge(moving ? "点选新中心":"拖动圆点修订轮廓")
                        Spacer()
                        let values=proposed(transform)
                        badge("\(studioFormat(VascularStudy.area(values),5)) mm²")
                    }
                }.padding(9).allowsHitTesting(false)
            }.clipShape(RoundedRectangle(cornerRadius:11))
        }
    }
    private func badge(_ text:String,warning:Bool=false)->some View{
        Text(text).font(.caption.weight(.medium)).monospacedDigit()
            .foregroundStyle(warning ? Color.yellow:Color.white)
            .padding(.vertical,4).padding(.horizontal,7).background(.black.opacity(0.68),in:Capsule())
    }
    private func proposed(_ transform:SectionTransform)->[Double] {
        var r=data.radii
        if !moving,let drag,let key=transform.closest(drag.startLocation,r){
            r[key]=data.clamp(key,transform.radius(key,drag.location))
        }
        return r
    }
    private func path(_ r:[Double],_ t:SectionTransform)->Path {
        Path{p in p.addLines(r.enumerated().map{t.point($0.offset,$0.element)});p.closeSubpath()}
    }
    private func slice(_ t:SectionTransform)->some View{
        let values=proposed(t)
        let current=drag.flatMap{t.closest($0.startLocation,data.radii)} ?? handle
        let original=row["radii"].numbers
        let edited=data.edits[section] != nil
        return ZStack{
            if let image=try? study.pixels(section){
                Image(decorative:image,scale:1).resizable().interpolation(.high)
            }
            Canvas{context,_ in
                let area=path(values,t)
                context.fill(area,with:.color(color.opacity(0.11)))
                context.stroke(area,with:.color(color),lineWidth:1.8)
                if showOriginal && edited {
                    context.stroke(path(original,t),with:.color(.white),style:StrokeStyle(lineWidth:1.3,dash:[3,3]))
                }
                if !moving {
                    for i in values.indices{
                        let p=t.point(i,values[i]),r:CGFloat=i==current ? 5.5:3.3
                        let dot=Path(ellipseIn:CGRect(x:p.x-r,y:p.y-r,width:r*2,height:r*2))
                        context.fill(dot,with:.color(i==current ? .yellow:color))
                        context.stroke(dot,with:.color(.black.opacity(0.85)),lineWidth:1)
                    }
                }
                var plus=Path()
                let c=t.center
                plus.move(to:CGPoint(x:c.x-7,y:c.y));plus.addLine(to:CGPoint(x:c.x+7,y:c.y))
                plus.move(to:CGPoint(x:c.x,y:c.y-7));plus.addLine(to:CGPoint(x:c.x,y:c.y+7))
                context.stroke(plus,with:.color(.black),lineWidth:3)
                context.stroke(plus,with:.color(.yellow),lineWidth:1.5)
            }
        }.frame(width:t.side,height:t.side)
            .contentShape(Rectangle()).coordinateSpace(name:plane)
            .gesture(DragGesture(minimumDistance:0,coordinateSpace:.named(plane))
                .updating($drag){value,state,_ in state=value}
                .onEnded{value in
                    if moving && canMove {
                        let (x,y)=t.offsets(value.location)
                        moving=false;model.moveCenter(data.centerOffset(x:x,y:y))
                    }else if let index=t.closest(value.startLocation,data.radii) {
                        handle=index
                        if hypot(value.translation.width,value.translation.height)>1 {
                            var r=data.radii
                            r[index]=data.clamp(index,t.radius(index,value.location))
                            commit(r)
                        }
                    }
                })
            .accessibilityLabel("截面 \(section+1)，面积 \(studioFormat(data.area,5)) 平方毫米，可用下方角度和半径逐点调整")
    }
}

private struct SectionDiameter:View{
    @Binding var draft:VascularDraft
    var close:()->Void
    @State private var text=""
    @FocusState private var focused:Bool
    var body:some View{
        let range=draft.diameterRange
        let values=Double(text).flatMap{draft.resized($0)}
        VStack(alignment:.leading,spacing:11){
            StudioSectionTitle("等效直径","截面 \(draft.section+1)")
            HStack{
                TextField(studioFormat(draft.diameter,6),text:$text).textFieldStyle(.roundedBorder)
                    .focused($focused).monospacedDigit().accessibilityLabel("新直径，单位毫米")
                Text("mm").foregroundStyle(.secondary)
            }
            Text("可调范围约 \(studioFormat(range.lowerBound,5)) – \(studioFormat(range.upperBound,5)) mm")
                .font(.callout).foregroundStyle(.secondary)
            if let values{
                Text("面积 \(studioFormat(draft.area,5)) → \(studioFormat(VascularStudy.area(values),5)) mm²")
                    .monospacedDigit()
            }else{
                Text("按比例缩放轮廓。各方向限于原半径的 50% – 150%，且不得超出视野。")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            }
            HStack{
                Button("取消",action:close).keyboardShortcut(.cancelAction)
                Spacer()
                Button("应用直径"){if let values {draft.edit(values);close()}}
                    .keyboardShortcut(.defaultAction).disabled(values==nil)
            }
        }.padding(16).frame(width:279).onAppear{focused=true}
    }
}
