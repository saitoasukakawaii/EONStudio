import SwiftUI
import AppKit
import Metal

struct SuiteViewport:View {
    @ObservedObject var model:SuiteStore
    var body:some View {
        ZStack {
            Color(red:0.048,green:0.083,blue:0.132)
            if let volume=model.result?.volume {
                RasterView(model:model,volume:volume)
            }else if let mesh=model.mesh {
                if model.renderer==0 {
                    RasterView(model:model,surface:mesh)
                }else{
                    let id=model.renderer
                    ModelCanvas(surface:mesh,wire:model.overlay,reset:model.reset,selected:id,camera:model.camera,
                                change:{model.camera=$0},doubleClick:{model.plot()},fallback:{message in
                        if model.renderer==id {
                            model.renderNote=message+"，已切换到 CPU";model.renderer=0
                        }
                    }).id(id)
                }
            }
            if model.loadingFrame {ProgressView().controlSize(.small).padding(10).background(.regularMaterial,in:Capsule())}
            VStack {
                HStack(alignment:.top) {
                    VStack(alignment:.leading,spacing:6){
                        if let volume=model.result?.volume {
                            Text("\(VolumeStack.planeNames[model.axis])    \(model.slice+1) / \(model.axisCount)")
                            Text(volume.spacing.map{studioFormat($0,4)}.joined(separator:" × ")+" mm").foregroundStyle(.white.opacity(0.7))
                        }else if let mesh=model.mesh {
                            Text(mesh.field)
                            if model.paired && model.times.indices.contains(model.frame) {
                                Text("\(model.solid ? "管壁":"流体")   ·   \(studioFormat(model.times[model.frame])) s")
                                    .foregroundStyle(.white.opacity(0.7))
                            }
                        }
                    }
                    Spacer()
                    if let mesh=model.mesh {
                        legend(mesh)
                    }
                }
                Spacer()
                HStack{
                    if model.result?.volume != nil {
                        Text(model.marking ? (model.input.dual ? ((model.markFalse ? "点选假腔种子":"点选真腔种子")+" · 按住 ⌥ 点击追加"):"单击切片选择 LPS 种子"):"滚动切片   ·   双击查看沿程曲线")
                    }else{
                        Text("拖动旋转   ·   滚动缩放   ·   双击查看节点分布")
                        Spacer()
                        Text(model.renderer==0 ? "CPU":"Metal").bold()
                    }
                }.font(.caption).foregroundStyle(.white.opacity(0.73))
            }.monospacedDigit().foregroundStyle(.white).padding(16).allowsHitTesting(false)
        }.clipShape(RoundedRectangle(cornerRadius:11))
    }
    private func legend(_ mesh:Surface)->some View{
        VStack(alignment:.trailing,spacing:5){
            LinearGradient(colors:palette,startPoint:.leading,endPoint:.trailing).frame(height:9).clipShape(Capsule())
            HStack{
                Text(studioFormat(mesh.minimum,5))
                Spacer()
                Text(studioFormat(mesh.maximum,5))
            }.font(.caption)
        }.frame(width:188)
    }
}

private struct RasterView:NSViewRepresentable {
    @ObservedObject var model:SuiteStore
    var volume:VolumeStack?
    var surface:Surface?
    func makeNSView(context:Context)->RasterPane {RasterPane()}
    func updateNSView(_ pane:RasterPane,context:Context){
        pane.set(model:model,volume:volume,surface:surface)
    }
    static func dismantleNSView(_ pane:RasterPane,coordinator:()){pane.cancel()}
}

@MainActor private final class RasterPane:NSView {
    private weak var model:SuiteStore?
    private var task:Task<Void,Never>?
    private var rendered:CGImage?
    private var physical=CGSize.zero
    private var sliceMode=false
    private var current=""
    private var markers=[ImageSeed]()
    private var loaded=""
    private var scroll=0.0
    private var frameVolume:VolumeStack?
    private var frameMesh:Surface?
    private var layoutSize:CGSize = .zero
    private var appearanceKey=""
    override var isOpaque:Bool{true}
    override func layout(){
        super.layout()
        if bounds.size != layoutSize {
            layoutSize=bounds.size
            if let model{set(model:model,volume:frameVolume,surface:frameMesh)}
            needsDisplay=true
        }
    }
    override func resetCursorRects(){
        addCursorRect(bounds,cursor:sliceMode ? (model?.marking==true ? .crosshair:.arrow):.openHand)
    }
    func cancel(){task?.cancel();task=nil;current=""}
    func set(model:SuiteStore,volume:VolumeStack?,surface:Surface?){
        self.model=model;frameVolume=volume;frameMesh=surface;sliceMode=volume != nil
        let key="\(model.marking)-\(sliceMode)"
        if appearanceKey != key {appearanceKey=key;window?.invalidateCursorRects(for:self)}
        let axis=model.axis,index=model.slice,camera=model.camera,overlay=model.overlay
        let scale=min(2,window?.backingScaleFactor ?? 1)
        let w=max(2,min(Int(bounds.width*scale),3840)),h=max(2,min(Int(bounds.height*scale),3840))
        let id:String
        if let volume {
            id="\(volume.root.path)|\(axis)|\(index)|\(overlay)"
        }else if let surface {
            id="\(surface.id)-\(camera)-\(overlay)-\(w)-\(h)"
        }else{return}
        let visible=volume==nil ? []:model.seedMarkers.filter{$0.voxel[axis]==index}
        if markers != visible {markers=visible;needsDisplay=true}
        guard current != id else{return}
        task?.cancel();current=id
        let worker=Task.detached(priority:.userInitiated){()throws->PixelImage in
            try Task.checkCancellation()
            if let volume {return try volume.slice(axis:axis,index:index,overlay:overlay)}
            if let surface {return try SurfaceRaster.render(surface,camera:camera,wire:overlay,width:w,height:h)}
            throw StudioFailure("没有显示数据")
        }
        task=Task{[weak self] in
            do {
                let image=try await withTaskCancellationHandler{try await worker.value}onCancel:{worker.cancel()}
                guard let self,!Task.isCancelled,id==current else{return}
                rendered=try image.image();physical=volume?.planeSize(axis) ?? .zero;loaded=id;needsDisplay=true
            }catch{if !Task.isCancelled{self?.model?.error=error.localizedDescription}}
        }
    }
    private var area:CGRect {
        guard sliceMode,physical.width>0,physical.height>0 else{return bounds}
        let box=bounds.insetBy(dx:14,dy:32)
        let s=min(box.width/physical.width,box.height/physical.height)
        guard s.isFinite && s>0 else{return bounds}
        let w=physical.width*s,h=physical.height*s
        return CGRect(x:box.midX-w/2,y:box.midY-h/2,width:w,height:h)
    }
    override func draw(_ dirtyRect:NSRect){
        guard let c=NSGraphicsContext.current?.cgContext else{return}
        c.setFillColor(red:0.048,green:0.083,blue:0.132,alpha:1);c.fill(bounds)
        guard let rendered else{return}
        c.interpolationQuality=sliceMode ? .medium:.high
        c.draw(rendered,in:area)
        guard let volume=frameVolume,let model,loaded==current else{return}
        for seed in markers {
            guard let marker=seed.position(in:volume,axis:model.axis,index:model.slice) else{continue}
            let p=CGPoint(x:area.minX+marker.x*area.width,y:area.maxY-marker.y*area.height)
            c.setStrokeColor(NSColor.black.cgColor);c.setLineWidth(3.8)
            c.strokeEllipse(in:CGRect(x:p.x-6,y:p.y-6,width:12,height:12))
            c.setStrokeColor(seed.secondary ? NSColor.white.cgColor:NSColor.systemYellow.cgColor);c.setLineWidth(1.7)
            c.strokeEllipse(in:CGRect(x:p.x-6,y:p.y-6,width:12,height:12))
            c.move(to:CGPoint(x:p.x-10,y:p.y));c.addLine(to:CGPoint(x:p.x+10,y:p.y))
            c.move(to:CGPoint(x:p.x,y:p.y-10));c.addLine(to:CGPoint(x:p.x,y:p.y+10));c.strokePath()
        }
    }
    override func mouseDown(with event:NSEvent){
        guard let model else{return}
        if sliceMode && model.marking{
            let p=convert(event.locationInWindow,from:nil)
            if loaded != current || !area.contains(p) || model.running {return}
            let x=(p.x-area.minX)/area.width,y=(area.maxY-p.y)/area.height
            model.chooseSeed(x:x,y:y,append:event.modifierFlags.contains(.option))
        }else if event.clickCount==2 {model.plot()}
    }
    override func mouseDragged(with event:NSEvent){if !sliceMode{model?.camera.rotate(event.deltaX,event.deltaY)}}
    override func magnify(with event:NSEvent){if !sliceMode{model?.camera.magnify(1+Float(event.magnification))}}
    override func scrollWheel(with event:NSEvent){
        guard let model else{return}
        if sliceMode{
            scroll+=event.scrollingDeltaY/(event.hasPreciseScrollingDeltas ? 12:1)
            let n=Int(scroll)
            if n != 0{scroll-=Double(n);model.slice=min(model.axisCount-1,max(0,model.slice-n))}
        }else{model.camera.magnify(exp(Float(event.scrollingDeltaY)*0.018))}
    }
}
