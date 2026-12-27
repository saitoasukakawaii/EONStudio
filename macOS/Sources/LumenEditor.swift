import SwiftUI
import simd
import Metal

struct LumenShape:Equatable {
    var center=0.5
    var width=0.4
    var delta = 0.0
    var curve=2
    let proximal:Double,distal:Double,length:Double
    init(vessel:SJ){
        proximal=vessel["R0"].double ?? vessel["Rp"].value
        distal=vessel["R0"].double ?? vessel["Rd"].value
        length=vessel["L"].value
    }
    var maxWidth:Double {max(0.02,min(0.94,2*min(center,1-center)-0.01))}
    var profile:[CGPoint] {
        let n=curve==0 ? 1:4
        var points=[CGPoint(x:0,y:proximal)]
        for i in -n...n {
            let t=abs(Double(i)/Double(n))
            let x=center+min(maxWidth,width)*Double(i)/Double(2*n)
            let k=curve==0 ? 1-t:curve==1 ? 1-t*t:1-3*t*t+2*t*t*t
            points.append(CGPoint(x:x,y:(proximal+(distal-proximal)*x)*(1+delta*k)))
        }
        return points+[CGPoint(x:1,y:distal)]
    }
    /// Build the open wall in metres once for both the preview and CAD output.
    private func geometry()->([SIMD3<Double>],[UInt32])? {
        guard length>0,proximal>0,distal>0,length.isFinite,proximal.isFinite,distal.isFinite else{return nil}
        let slices=profile,sides=48
        var vertices=[SIMD3<Double>](),indices=[UInt32]()
        for (i,p) in slices.enumerated() {
            for j in 0..<sides {
                let a=2*Double.pi*Double(j)/Double(sides)
                vertices.append(SIMD3(p.x*length,cos(a)*p.y,sin(a)*p.y))
                if i>0 {
                    let a=UInt32((i-1)*sides+j),b=UInt32((i-1)*sides+(j+1)%sides),stride=UInt32(sides)
                    indices.append(contentsOf:[a,b,a+stride,b,b+stride,a+stride])
                }
            }
        }
        return (vertices,indices)
    }
    func stl()throws->Data {
        guard let (points,indices)=geometry() else{throw StudioFailure("管段半径与长度须为正数")}
        func xyz(_ p:SIMD3<Double>)->String{"\(p.x) \(p.y) \(p.z)"}
        var data="solid lumen_mm\n"
        for i in stride(from:0,to:indices.count,by:3) {
            let a=points[Int(indices[i])],b=points[Int(indices[i+1])],c=points[Int(indices[i+2])]
            let n=simd_normalize(simd_cross(b-a,c-a))
            guard n.x.isFinite,n.y.isFinite,n.z.isFinite else{throw StudioFailure("无法导出退化的三角面")}
            data+="facet normal \(xyz(n))\nouter loop\n"
            for vertex in [a,b,c] {data+="vertex \(xyz(vertex*1000))\n"}
            data+="endloop\nendfacet\n"
        }
        return Data((data+"endsolid lumen_mm\n").utf8)
    }
    var surface:Surface? {
        guard let (points,indices)=geometry() else{return nil}
        let largest=profile.map(\.y).max() ?? 1
        let dimension=max(length,2.4*largest)
        let vertices=points.map{p in
            let r=hypot(p.y,p.z)
            return SIMD4<Float>(Float((p.x-0.5*length)/dimension),Float(p.y/dimension),
                                Float(p.z/dimension),Float(0.12+0.6*(1-r/largest)))
        }
        let meta=ViewIndex(version:1,count:vertices.count,fields:["r"],metrics:[],times:nil,time_s:nil,cut:false,bounds:nil,domainRanges:nil)
        return Surface(metadata:meta,field:"r",vertices:vertices,triangles:indices,minimum:0,maximum:largest)
    }
}

struct LumenEditor:View {
    @State var shape:LumenShape
    var editable:Bool
    let apply:([CGPoint])->Void
    @State private var wire=false
    @State private var handle:Int?
    @State private var issue:String?
    @State private var useMetal:Bool
    @State private var camera:SurfaceCamera
    @State private var rendered:CGImage?
    @State private var dragStart:SurfaceCamera?
    private let available:Bool
    private struct Frame:Equatable{
        let shape:LumenShape,wire:Bool,camera:SurfaceCamera
    }
    init(shape:LumenShape,editable:Bool,software:Bool=false,apply:@escaping ([CGPoint])->Void){
        _shape=State(initialValue:shape)
        self.editable=editable;self.apply=apply
        available=MTLCreateSystemDefaultDevice() != nil
        _useMetal=State(initialValue:available && !software)
        _camera=State(initialValue:Self.initialView(shape))
    }
    private static func initialView(_ shape:LumenShape)->SurfaceCamera{
        let radius=shape.profile.map(\.y).max() ?? 0
        let size=max(1e-9,max(shape.length,2.4*radius))
        let zoom=min(4.7,size/max(1e-9,2*radius+0.062*shape.length))
        return SurfaceCamera(yaw:-0.26,pitch:0.17,zoom:Float(zoom))
    }
    private var preview:some View {
        let frame=Frame(shape:shape,wire:wire,camera:camera)
        return ZStack(alignment:.topTrailing){
            Color(red:0.048,green:0.083,blue:0.132)
            if useMetal,let surface=shape.surface {
                ModelCanvas(surface:surface,wire:wire,reset:0,camera:camera,change:{camera=$0},
                            doubleClick:{camera=Self.initialView(shape)},fallback:{_ in useMetal=false})
            }else{
                Group{
                    if let rendered{Image(decorative:rendered,scale:2).resizable()}
                    else{ProgressView().frame(maxWidth:.infinity,maxHeight:.infinity)}
                }
                .gesture(DragGesture().onChanged{value in
                    if dragStart==nil{dragStart=camera}
                    var current=dragStart ?? camera
                    current.rotate(value.translation.width,value.translation.height)
                    camera=current
                }.onEnded{_ in dragStart=nil})
                .onTapGesture(count:2){camera=Self.initialView(shape)}
                .task(id:frame){
                    let worker=Task.detached(priority:.userInitiated){
                        guard let surface=frame.shape.surface else{throw StudioFailure("无效的管腔尺寸")}
                        return try SurfaceRaster.render(surface,camera:frame.camera,wire:frame.wire,width:1532,height:348)
                    }
                    do{
                        let pixels=try await withTaskCancellationHandler{try await worker.value}onCancel:{worker.cancel()}
                        try Task.checkCancellation()
                        rendered=try pixels.image()
                    }catch{if !Task.isCancelled{issue=error.localizedDescription}}
                }
            }
            HStack{
                if available{Button(useMetal ? "Metal":"CPU"){useMetal.toggle()}.help("切换绘制方式")}
                Button{camera.magnify(1/1.2)}label:{Image(systemName:"minus")}
                Button{camera.magnify(1.2)}label:{Image(systemName:"plus")}
                Button{camera=Self.initialView(shape)}label:{Image(systemName:"arrow.counterclockwise")}
            }.buttonStyle(.plain).foregroundStyle(.white).font(.caption).padding(11)
        }.frame(width:766,height:174).clipShape(RoundedRectangle(cornerRadius:9))
    }
    @Environment(\.dismiss) var dismiss
    var body:some View {
        VStack(alignment:.leading,spacing:14) {
            HStack{
                Text("管腔形态").font(.title2.bold())
                Spacer()
                Button("狭窄"){shape.delta = -0.5}
                Button("动脉瘤"){shape.delta=0.7}
                Button("原管径"){shape.delta=0}
                Spacer()
                Picker("曲线类型",selection:$shape.curve){
                    Text("线性").tag(0);Text("抛物线").tag(1);Text("三次样条").tag(2)
                }.pickerStyle(.segmented).frame(width:290)
            }
            GeometryReader{area in
                let size=area.size,points=shape.profile
                let sy=(0.43*size.height)/max(1e-10,max(max(shape.proximal,shape.distal)*1.5,points.map(\.y).max() ?? 0))
                let sx=max(1,size.width-42)
                Canvas { ctx,_ in
                    func point(_ p:CGPoint,_ direction:Double=1)->CGPoint{
                        CGPoint(x:21+p.x*sx,y:size.height/2-direction*p.y*sy)
                    }
                    var path=Path()
                    path.addLines(points.map{point($0)}+points.reversed().map{point($0,-1)})
                    path.closeSubpath()
                    ctx.fill(path,with:.color(.cyan.opacity(0.16)));ctx.stroke(path,with:.color(.blue),lineWidth:2)
                    if shape.proximal>0 && shape.distal>0 {
                        for index in [1,points.count/2,points.count-2] {
                            let p=point(points[index])
                            let dot=Path(ellipseIn:CGRect(x:p.x-6,y:p.y-6,width:12,height:12))
                            ctx.fill(dot,with:.color(.blue));ctx.stroke(dot,with:.color(.white),lineWidth:2)
                        }
                    }
                }.contentShape(Rectangle())
                    .gesture(DragGesture(minimumDistance:1).onChanged{drag in
                        let t=(drag.location.x-21)/sx
                        if handle==nil {handle=abs((drag.startLocation.x-21)/sx-shape.center)<shape.width/4 ? 1:0}
                        if handle==1 {
                            shape.center=min(0.97,0.995-shape.width/2,max(0.03,shape.width/2+0.005,t))
                            let base=shape.proximal+(shape.distal-shape.proximal)*shape.center
                            shape.delta=min(5,max(-0.98,(size.height/2-drag.location.y)/sy/max(1e-10,base)-1))
                        } else {shape.width=min(shape.maxWidth,max(0.02,abs(t-shape.center)*2))}
                    }.onEnded{_ in handle=nil})
            }.frame(height:162).background(.quaternary.opacity(0.5),in:RoundedRectangle(cornerRadius:9))
            HStack(spacing:20){
                slider("中心位置",$shape.center,0.03...0.97)
                slider("长度比例",$shape.width,0.02...shape.maxWidth)
                slider("直径变化",$shape.delta,-0.98...5)
            }
            preview
            HStack {
                Toggle("网格线",isOn:$wire)
                Text("总长 \(studioFormat(shape.length*1000)) mm · \(shape.profile.count-1) 段")
                Spacer()
                Button("导出 STL…"){
                    do{try StudioFiles.write(shape.stl(),name:"lumen.stl");issue=nil}
                    catch{issue=error.localizedDescription}
                }.help("以毫米为单位，导出两端开放的三角形管腔")
                Button("取消"){dismiss()}.keyboardShortcut(.cancelAction)
                Button("应用分段"){apply(shape.profile);dismiss()}.keyboardShortcut(.defaultAction)
                    .disabled(!editable || shape.surface==nil || shape.delta==0)
            }
            if let issue{StudioNotice(text:issue,warning:true)}
            Text(editable ? "拖动中点调整位置和直径，拖动两侧调整病变长度。STL 以毫米为单位，两端开放。":"外部端口和静脉可预览和导出 STL。请在内部动脉应用病变。")
                .font(.callout).foregroundStyle(.secondary)
        }.padding(22).frame(width:810)
            .onChange(of:shape.center){_,_ in shape.width=min(shape.width,shape.maxWidth)}
            .onChange(of:shape.delta){_,_ in camera.zoom=min(camera.zoom,Self.initialView(shape).zoom)}
    }
    private func slider(_ name:String,_ value:Binding<Double>,_ range:ClosedRange<Double>)->some View {
        VStack(alignment:.leading){
            Text(name+"  "+studioFormat(value.wrappedValue*100,4)+"%").font(.callout.monospacedDigit())
            Slider(value:value,in:range)
        }
    }
}
