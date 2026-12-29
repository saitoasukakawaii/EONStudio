import SwiftUI

/// CPR is a display aid. The chart and CSV use the saved section distances and edited radii.
struct BranchProfilePanel:View {
    let study:VascularStudy
    let service:SuiteService
    let profiles:[BranchProfile]
    @Binding var draft:VascularDraft
    @Environment(\.dismiss) private var dismiss
    @State private var branch:Int
    @State private var index:Int
    @State private var projection:StripProjection
    @State private var thickness:Int
    @State private var angle=0
    @State private var overlay=true
    @State private var proportional=true
    @State private var strip:CurvedStrip?
    @State private var problem:String?
    @State private var retry=0
    @State private var exportError:String?
    init(_ study:VascularStudy,draft:Binding<VascularDraft>,service:SuiteService,initial:CurvedStrip?=nil) {
        self.study=study;self.service=service;_draft=draft
        let value=draft.wrappedValue,i=study.branchIndex(value.section)
        let rows=study.branches.indices.map{BranchProfile(study,branch:$0,edits:value.edits)}
        profiles=rows;_branch=State(initialValue:i)
        _index=State(initialValue:rows[i].points.firstIndex(where:{$0.id==value.section}) ?? 0)
        _strip=State(initialValue:initial)
        _projection=State(initialValue:initial?.request.projection ?? .single)
        _thickness=State(initialValue:initial?.request.thickness==0 ? 4:(initial?.request.thickness ?? 4))
    }
    private var profile:BranchProfile{profiles[branch]}
    private var position:Int{min(max(0,index),profile.points.count-1)}
    private var point:BranchProfile.Point{profile.points[position]}
    private var request:StripRequest{StripRequest(branch,projection,thickness)}
    private var current:CurvedStrip? {
        strip?.request==request && strip?.digest==study.digest ? strip:nil
    }
    private var job:String{"\(branch)-\(projection.rawValue)-\(thickness)-\(retry)"}
    var body:some View{
        VStack(alignment:.leading,spacing:12){
            HStack(spacing:12){
                Label("沿程复核",systemImage:"waveform.path").font(.title2.bold())
                Picker("支路",selection:Binding(get:{branch},set:{branch=$0;index=0})){
                    ForEach(study.branches.indices,id:\.self){i in
                        let b=study.branches[i]
                        Text("B\(i+1)    N\(b["start"].int) – N\(b["end"].int)").tag(i)
                    }
                }.labelsHidden().frame(width:155)
                Text("\(profile.points.count) 个截面   ·   \(studioFormat(profile.length,5)) mm")
                    .foregroundStyle(.secondary).monospacedDigit()
                Spacer()
                Button("导出本支 CSV…"){
                    do{try StudioFiles.write(profile.csv,name:"branch-\(profile.branch)-profile.csv")}
                    catch{exportError=error.localizedDescription}
                }.help("包含修订前后的面积和等效直径、触边方向数与 LPS 坐标")
            }
            controls
            Divider()
            HStack(alignment:.top,spacing:18){
                VStack(alignment:.leading,spacing:8){
                    inspection
                    instruction
                }
                Divider()
                section.frame(width:193)
            }
            if let exportError{StudioNotice(text:exportError,warning:true)}
            Divider()
            footer
        }.padding(18)
            .frame(minWidth:825,idealWidth:910,maxWidth:1400,minHeight:526,idealHeight:594,maxHeight:940)
            .task(id:job){
                guard current==nil else{return}
                let key=request
                problem=nil
                do{
                    let next=try await service.curvedStrip(study,request:key)
                    try Task.checkCancellation()
                    if key==request {strip=next}
                }catch{if !Task.isCancelled && key==request {problem=error.localizedDescription}}
            }
    }
    private var controls:some View{
        HStack(spacing:12){
            Picker("方位",selection:$angle){
                ForEach(CurvedStrip.angles.indices,id:\.self){i in
                    Text("\(CurvedStrip.angles[i])°").tag(i)
                }
            }.pickerStyle(.segmented).frame(width:232)
            Picker("投影",selection:$projection){
                ForEach(StripProjection.allCases,id:\.self){p in Text(p.title).tag(p)}
            }.frame(width:134)
            if projection != .single {
                Picker("厚度",selection:$thickness){
                    ForEach([2,4,8],id:\.self){mm in Text("\(mm) mm").tag(mm)}
                }.labelsHidden().frame(width:80).accessibilityLabel("厚层宽度")
            }
            Spacer(minLength:2)
            Toggle("标签",isOn:$overlay)
            Toggle("等比例",isOn:$proportional)
                .help("按沿程距离和横向偏移的毫米比例显示。关闭时会将图像铺满画面。")
        }.controlSize(.small)
    }
    private var inspection:some View{
        GeometryReader{geo in
            let h=max(90,(geo.size.height-52)*0.65)
            let w=geo.size.width
            let half=current?.half ?? 1
            let width=proportional ? max(1,min(w,h*profile.length/(2*half))):w
            let height=proportional ? max(1,min(h,w*2*half/profile.length)):h
            let x=profile.position(position)
            VStack(spacing:8){
                ZStack {
                    Color(white:0.07)
                    if let loaded=current,
                       let image=try? (overlay ? loaded.overlay:loaded.plain)[angle].image(){
                        Image(decorative:image,scale:1).resizable().interpolation(.medium)
                            .frame(width:width,height:height)
                        Path{p in
                            p.move(to:CGPoint(x:width*x,y:0));p.addLine(to:CGPoint(x:width*x,y:height))
                        }.stroke(Color.yellow,lineWidth:1.6).frame(width:width,height:height)
                        VStack{
                            HStack{
                                tag("CPR  ·  ±\(studioFormat(half,4)) mm")
                                Spacer()
                                tag(proportional ? "等比例":"铺满")
                            }
                            Spacer()
                            HStack{tag("s  \(studioFormat(point.distance,5)) mm");Spacer()}
                        }.padding(8)
                    }else if let problem{
                        VStack(spacing:7){
                            Text(problem).foregroundStyle(.white).lineLimit(3).help(problem)
                            Button("重新载入"){retry+=1}
                        }.padding()
                    }else{
                        ProgressView("沿中心线采样…").environment(\.colorScheme,.dark)
                    }
                }.frame(width:w,height:h).clipShape(RoundedRectangle(cornerRadius:9))
                    .contentShape(Rectangle()).gesture(scrub(width:width,padding:(w-width)/2))
                HStack(spacing:11){
                    let d=profile.points.map(\.diameter)
                    Text("等效直径  \(studioFormat(d.min() ?? 0,4)) – \(studioFormat(d.max() ?? 0,4)) mm")
                        .fontWeight(.medium).monospacedDigit()
                    if profile.points.contains(where:{$0.edited}) {Text("虚线为原轮廓").foregroundStyle(.secondary)}
                    Spacer()
                    if profile.points.contains(where:{$0.clipped>0}){
                        Text("橙点为触边截面").foregroundStyle(.secondary)
                    }
                }.font(.caption)
                ProfilePlot(profile:profile,selection:position)
                    .frame(width:width).contentShape(Rectangle()).gesture(scrub(width:width,padding:0))
                HStack {
                    Text("0");Spacer()
                    Text("沿程距离  \(studioFormat(profile.length,5)) mm")
                }.font(.caption.monospacedDigit()).foregroundStyle(.secondary).frame(width:min(w,max(200,width)))
            }.frame(width:w,height:geo.size.height)
        }
    }
    private func scrub(width:Double,padding:Double)->some Gesture{
        DragGesture(minimumDistance:0).onChanged{value in
            let x=value.location.x-padding
            if x>=0,x<=width{index=profile.nearest(x/width)}
        }
    }
    private func tag(_ name:String)->some View{
        Text(name).font(.caption.monospacedDigit()).foregroundStyle(.white)
            .padding(.horizontal,6).padding(.vertical,3).background(.black.opacity(0.72),in:Capsule())
    }
    private var instruction:some View{
        let labels=study.dual ? "青色为真腔，橙色为假腔。":"青色为分割。"
        let sample=projection.usesPeak ? "标签来自极值深度。":"标签来自中心层。"
        return Text("点击图像或曲线定位截面。灰度为 8 位预览，格纹为影像范围外。"+(overlay ? labels+sample:"")+"直径按截面轮廓计算。")
            .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
    }
    private var section:some View{
        let row=study.rows[point.id],r=draft.edits[point.id] ?? row["radii"].numbers
        let t=SectionTransform(side:154,half:row["half"].value)
        return VStack(alignment:.leading,spacing:7){
            HStack{
                Text("截面 \(point.id+1)").fontWeight(.semibold)
                Spacer()
                if point.clipped>0 {Text("触边").foregroundStyle(.orange)}
                if point.edited {Text("已修改").foregroundStyle(.teal)}
            }
            ZStack {
                Color(white:0.07)
                if let image=try? study.pixels(point.id){
                    Image(decorative:image,scale:1).resizable().interpolation(.high).frame(width:t.side,height:t.side)
                }
                Path{p in
                    p.addLines(r.enumerated().map{t.point($0.offset,$0.element)});p.closeSubpath()
                }.stroke(row["lumen"].int==2 ? Color.orange:Color.mint,lineWidth:1.5)
                    .frame(width:t.side,height:t.side)
            }.frame(height:t.side).clipShape(RoundedRectangle(cornerRadius:9))
            Text("Ø \(studioFormat(point.diameter,5)) mm").font(.title3.weight(.medium)).monospacedDigit()
            Text("面积   \(studioFormat(point.area,5)) mm²").monospacedDigit()
            if point.edited {
                Text("原直径   \(studioFormat(point.original,5)) mm").foregroundStyle(.secondary)
            }
            Text("中心 LPS · mm").foregroundStyle(.secondary)
            Text(point.center.map{studioFormat($0,5)}.joined(separator:" , ")).textSelection(.enabled)
                .font(.callout.monospacedDigit()).lineLimit(2)
            Spacer(minLength:0)
            Button("定位最小直径"){index=profile.minimum}.controlSize(.small)
                .help("仅比较本支已采样截面，包含端点和触边截面")
            HStack(spacing:6){
                let a=profile.next(after:position,where:{$0.clipped>0})
                let b=profile.next(after:position,where:{$0.edited})
                Button("下一触边"){if let a{index=a}}.disabled(a==nil)
                Button("下一修改"){if let b{index=b}}.disabled(b==nil)
            }.controlSize(.small)
        }.font(.callout)
    }
    private var footer:some View{
        HStack(spacing:10){
            Button{index=position-1}label:{Image(systemName:"chevron.left")}
                .disabled(position==0).keyboardShortcut(.leftArrow,modifiers:[]).help("上一截面")
            Slider(value:Binding(get:{Double(position)},set:{index=Int($0.rounded())}),
                   in:0...Double(profile.points.count-1),step:1).accessibilityLabel("支路截面位置")
            Button{index=position+1}label:{Image(systemName:"chevron.right")}
                .disabled(position==profile.points.count-1).keyboardShortcut(.rightArrow,modifiers:[]).help("下一截面")
            Text("本支 \(position+1) / \(profile.points.count)").monospacedDigit().frame(minWidth:85)
            Button("取消"){dismiss()}.keyboardShortcut(.cancelAction)
            Button("转到截面 \(point.id+1)"){draft.section=point.id;dismiss()}
                .keyboardShortcut(.defaultAction).buttonStyle(.borderedProminent)
        }
    }
}

private struct ProfilePlot:View {
    let profile:BranchProfile
    let selection:Int
    var body:some View{
        Canvas{ctx,size in
            let rows=profile.points
            let high=rows.map{max($0.diameter,$0.original)}.max() ?? 1
            let low=rows.map{min($0.diameter,$0.original)}.min() ?? 0
            let upper=high+max(0.02,0.14*(high-low))
            let lower=max(0,low-max(0.02,0.14*(high-low)))
            func coord(_ i:Int,original:Bool=false)->CGPoint {
                let value=original ? rows[i].original:rows[i].diameter
                return CGPoint(x:size.width*profile.position(i),y:size.height*(upper-value)/(upper-lower))
            }
            for i in 0...2 {
                let y=size.height*Double(i)/2
                ctx.stroke(Path{p in p.move(to:CGPoint(x:0,y:y));p.addLine(to:CGPoint(x:size.width,y:y))},
                           with:.color(.secondary.opacity(0.2)),lineWidth:0.7)
            }
            if rows.contains(where:{$0.edited}){
                ctx.stroke(Path{p in p.addLines(rows.indices.map{coord($0,original:true)})},
                           with:.color(.secondary),style:StrokeStyle(lineWidth:1.5,dash:[4,3]))
            }
            ctx.stroke(Path{p in p.addLines(rows.indices.map{coord($0)})},with:.color(.teal),lineWidth:2)
            for i in rows.indices {
                let p=coord(i)
                let r:CGFloat=selection==i ? 5:(rows.count>50 ? 1.7:3.3)
                let dot=Path(ellipseIn:CGRect(x:p.x-r,y:p.y-r,width:r*2,height:r*2))
                ctx.fill(dot,with:.color(rows[i].clipped>0 ? Color.orange:Color.teal))
                if selection==i {
                    ctx.stroke(dot,with:.color(.primary),lineWidth:1.3)
                    let cursor=Path{line in
                        line.move(to:CGPoint(x:p.x,y:0));line.addLine(to:CGPoint(x:p.x,y:size.height))
                    }
                    ctx.stroke(cursor,with:.color(.primary.opacity(0.42)),style:StrokeStyle(lineWidth:1,dash:[2,3]))
                }
            }
        }.accessibilityLabel("当前截面等效直径 \(studioFormat(profile.points[selection].diameter,5)) 毫米")
    }
}
