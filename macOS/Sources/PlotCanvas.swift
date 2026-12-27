import SwiftUI
import AppKit

struct StudioPlot:NSViewRepresentable {
    let spec:PlotSpec
    var pick:((Double,Bool)->Void)?
    var change:((PlotSpec)->Void)?
    var editable=true
    func makeNSView(context:Context)->PlotSurface {PlotSurface()}
    func updateNSView(_ surface:PlotSurface,context:Context) {
        surface.onPick=pick;surface.onChange=change;surface.editable=editable
        if surface.spec != spec {surface.spec=spec}
    }
}
@MainActor final class PlotSurface:NSView {
    var spec=PlotSpec() {didSet {needsDisplay=true}}
    var onPick:((Double,Bool)->Void)?
    var onChange:((PlotSpec)->Void)?
    var editable=true
    private var start:CGPoint?
    private var draggingLegend=false
    private var previous:PlotSpec?
    private var layout:PlotDrawing?
    override var isFlipped:Bool {true}
    override func draw(_ dirtyRect:NSRect) {
        let drawing=PlotDrawing(spec,size:bounds.size)
        layout=drawing;drawing.render()
    }
    private func point(_ event:NSEvent)->CGPoint {convert(event.locationInWindow,from:nil)}
    override func mouseDown(with event:NSEvent) {
        guard let layout else {return}
        let location=point(event)
        if event.clickCount>1 {
            if editable {FigureController.show(spec)} else {spec.view=nil;onChange?(spec)}
            return
        }
        start=location;previous=spec
        draggingLegend=layout.legend.contains(location)
    }
    override func mouseDragged(with event:NSEvent) {
        guard let previous,let start,let layout else {return}
        let here=point(event)
        let u=here.x-start.x,v=here.y-start.y
        if draggingLegend {
            spec.legendX=min(1,max(0,previous.legendX+u/max(1,layout.plot.width-layout.legend.width)))
            spec.legendY=min(1,max(0,previous.legendY+v/max(1,layout.plot.height-layout.legend.height)))
        } else {
            let limits=previous.extent
            spec.view=limits.shifted(x:-u*limits.dx/layout.plot.width,y:v*limits.dy/layout.plot.height)
        }
    }
    override func mouseUp(with event:NSEvent) {
        defer{start=nil;previous=nil}
        guard let start,let layout else{return}
        let location=point(event)
        if !draggingLegend && hypot(location.x-start.x,location.y-start.y)<3 && layout.plot.contains(location) {
            onPick?(layout.coordinates(location).x,event.modifierFlags.contains(.shift))
        } else {onChange?(spec)}
    }
    private func zoom(_ factor:Double,event:NSEvent) {
        guard let layout,layout.plot.contains(point(event)) else{return}
        let p=layout.coordinates(point(event))
        spec.view=spec.extent.zoom(min(5,max(0.2,factor)),x:p.x,y:p.y);onChange?(spec)
    }
    override func magnify(with event:NSEvent){zoom(1/(1+event.magnification),event:event)}
    override func scrollWheel(with event:NSEvent){
        if event.hasPreciseScrollingDeltas && !event.modifierFlags.contains(.command) {super.scrollWheel(with:event)}
        else {zoom(exp(-event.scrollingDeltaY*0.04),event:event)}
    }
    override func menu(for event:NSEvent)->NSMenu? {
        let popup=NSMenu()
        if editable {popup.addItem(withTitle:"在独立窗口编辑…",action:#selector(openEditor),keyEquivalent:"").target=self}
        popup.addItem(withTitle:"适应数据",action:#selector(reset),keyEquivalent:"").target=self
        popup.addItem(withTitle:"复制图形",action:#selector(copyImage),keyEquivalent:"").target=self
        return popup
    }
    @objc func openEditor(){FigureController.show(spec)}
    @objc func reset(){spec.view=nil;onChange?(spec)}
    @objc func copyImage(){
        if let png=try? PlotDrawing.export(spec,width:1600,height:1000,format:"png") {
            NSPasteboard.general.clearContents();NSPasteboard.general.setData(png,forType:.png)
        }
    }
}

@MainActor final class FigureController:NSWindowController,NSWindowDelegate {
    private static var active=[UUID:FigureController]()
    private let id=UUID()
    static func show(_ data:PlotSpec) {
        let host=NSHostingController(rootView:FigureEditor(spec:data))
        let window=NSWindow(contentViewController:host)
        window.setContentSize(NSSize(width:1130,height:700))
        window.title=data.title.isEmpty ? "独立绘图 · EON Studio":data.title
        window.styleMask.insert(.resizable)
        window.isReleasedWhenClosed=false
        window.center()
        let controller=FigureController(window:window)
        window.delegate=controller
        active[controller.id]=controller
        controller.showWindow(nil)
    }
    func windowWillClose(_ notification:Notification){Self.active.removeValue(forKey:id)}
}
