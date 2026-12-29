import SwiftUI
import AppKit

struct CardioCanvas:NSViewRepresentable {
    @ObservedObject var model:CardioStore
    func makeNSView(context:Context)->GraphBoard { GraphBoard(model) }
    func updateNSView(_ board:GraphBoard,context:Context){board.sync()}
}

@MainActor final class GraphBoard:NSView {
    private let model:CardioStore
    private var lastRevision = -1, lastFit = -1, lastJump = -1
    private var frames=[String:CGRect]()
    private var contactFrames=[Contact]()
    private var paths=[CGPath]()
    private var pan:CGPoint = .zero {didSet{model.camera=pan}}
    private var scale:CGFloat = 1
    private var action:Gesture = .idle
    private var delta:CGSize = .zero
    private var start=CGPoint.zero, cursor=CGPoint.zero
    private var selectionAtStart=Set<String>()
    private var pending:Contact?
    private var framedSize=CGSize.zero
    private var fitPending=true
    private var jumpPending=false
    private var handMode=false
    private enum Gesture {case idle,connect,move,select,pan}
    private struct Contact {
        let node,name,side:String
        let center:CGPoint
        let data:SJ
        var endpoint:SJ {["node":.string(node),"port":.string(name)]}
    }

    override var isFlipped:Bool {true}
    override var acceptsFirstResponder:Bool {true}
    override var isOpaque:Bool {true}
    init(_ model:CardioStore) {
        self.model=model
        super.init(frame:.zero)
        if model.cameraFit==model.fitID {
            scale=model.zoom;pan=model.camera;lastFit=model.fitID;fitPending=false
        }
        lastJump=model.cameraJump
        registerForDraggedTypes([.string])
        setAccessibilityRole(.group)
        setAccessibilityLabel("血流网络建模画布")
        sync()
    }
    required init?(coder:NSCoder) {fatalError()}
    override func layout(){
        super.layout()
        if fitPending || (model.autoFrame && framedSize != bounds.size) {fit()}
        if jumpPending {jump()}
    }
    private func jump(){
        guard bounds.width>80,bounds.height>80 else{return}
        jumpPending=false;model.cameraJump=lastJump
        if let id=model.selectedID,let rect=frames[id]{
            pan=CGPoint(x:bounds.midX-scale*rect.midX,y:bounds.midY-scale*rect.midY)
        }
        needsDisplay=true
    }
    func sync(){
        if lastRevision != model.revision {
            lastRevision=model.revision
            pending=nil;delta = .zero; action = .idle
            layoutGraph()
        }
        if scale != model.zoom { magnify(to:model.zoom,anchor:CGPoint(x:bounds.midX,y:bounds.midY),publish:false) }
        if lastFit != model.fitID {
            fitPending=true; lastFit=model.fitID;fit()
        }
        if lastJump != model.jumpID {
            lastJump=model.jumpID;jumpPending=true;jump()
        }
        needsDisplay=true
    }
    private func layoutGraph() {
        frames.removeAll(keepingCapacity:true);contactFrames.removeAll(keepingCapacity:true)
        for (b,n) in zip(model.blocks,model.nodes) {
            let id=b["id"].text
            let d=model.selection.contains(id) ? delta:.zero
            let frame=CGRect(x:n["x"].value+d.width,y:n["y"].value+d.height,width:b["width"].value,height:b["height"].value)
            frames[id]=frame
            let tree=b["kind"].text=="Network1D"
            for side in ["Left","Right","Center"] {
                let contacts=b["ports"].items.filter{$0["side"].text==side}
                for (i,p) in contacts.enumerated() {
                    let x=side=="Center" ? frame.midX:side=="Left" ? frame.minX:frame.maxX
                    let y=side=="Center" ? frame.maxY:tree ? frame.minY+74+24*CGFloat(i):frame.midY
                    contactFrames.append(Contact(node:id,name:p["name"].text,side:side,center:CGPoint(x:x,y:y),data:p))
                }
            }
        }
        let index=Dictionary(grouping:contactFrames){$0.node+"."+$0.name}
        paths=model.wires.map { w in
            func port(_ key:String,_ side:String)->Contact? {
                let choices=index[w[key]["node"].text+"."+w[key]["port"].text]
                return choices?.first{$0.side==w[side].text} ?? choices?.first
            }
            guard let a=port("from","left"),let b=port("to","right") else {return CGMutablePath()}
            return wire(a.center,a.side,b.center,b.side)
        }
    }
    private func fit() {
        guard bounds.width>80,bounds.height>80 else {return}
        fitPending=false;model.cameraFit=model.fitID;framedSize=bounds.size
        guard !frames.isEmpty else {pan = .zero;scale=1;publishZoom();return}
        let box=frames.values.reduce(CGRect.null){$0.union($1)}.insetBy(dx:-54,dy:-66)
        scale=max(0.08,min(1.28,min(bounds.width/box.width,bounds.height/box.height)))
        pan=CGPoint(x:bounds.midX-box.midX*scale,y:bounds.midY-box.midY*scale)
        publishZoom()
        needsDisplay=true
    }
    private func publishZoom() {
        let value=scale
        DispatchQueue.main.async { [weak self] in
            guard let self,self.scale==value,model.zoom != value else {return}
            model.zoom=value
        }
    }
    private func magnify(to new:CGFloat,anchor p:CGPoint,publish:Bool=true) {
        model.autoFrame=false
        let target=max(0.08,min(new,3))
        let center=graphPoint(p)
        pan=CGPoint(x:p.x-center.x*target,y:p.y-center.y*target)
        scale=target
        if publish {publishZoom()}
        needsDisplay=true
    }
    private func graphPoint(_ point:CGPoint)->CGPoint {
        CGPoint(x:(point.x-pan.x)/scale,y:(point.y-pan.y)/scale)
    }
    private func local(_ event:NSEvent)->CGPoint {convert(event.locationInWindow,from:nil)}
    private func contact(at p:CGPoint)->Contact? {
        contactFrames.last {hypot($0.center.x-p.x,$0.center.y-p.y)<max(8,8/scale)}
    }
    private func node(at p:CGPoint)->String? {
        model.blocks.reversed().first {frames[$0["id"].text]?.contains(p)==true}?["id"].text
    }
    private func line(at p:CGPoint)->Int? {
        paths.lastIndex{ $0.copy(strokingWithWidth:max(9,9/scale),lineCap:.round,lineJoin:.round,miterLimit:2).contains(p) }
    }
    private func wire(_ a:CGPoint,_ from:String,_ b:CGPoint,_ to:String)->CGPath {
        let path=CGMutablePath();path.move(to:a)
        let pull=min(146,max(40,abs(b.x-a.x)*0.48))
        func control(_ p:CGPoint,_ side:String)->CGPoint {
            side=="Center" ? CGPoint(x:p.x,y:p.y+pull):CGPoint(x:p.x+(side=="Right" ? pull:-pull),y:p.y)
        }
        let dx=b.x-a.x
        if abs(a.y-b.y)<12 && ((from=="Right" && dx<0) || (from=="Left" && dx>0)) {
            let y=max(a.y,b.y)+95
            let c=control(a,from),d=control(b,to)
            path.addCurve(to:CGPoint(x:(a.x+b.x)/2,y:y),control1:c,control2:CGPoint(x:c.x,y:y))
            path.addCurve(to:b,control1:CGPoint(x:d.x,y:y),control2:d)
        } else {
            path.addCurve(to:b,control1:control(a,from),control2:control(b,to))
        }
        return path
    }
    override func draw(_ dirtyRect:NSRect) {
        guard let context=NSGraphicsContext.current?.cgContext else {return}
        let dark=effectiveAppearance.bestMatch(from:[.aqua,.darkAqua]) == .darkAqua
        let paper=dark ? NSColor(studio:"#191D24"):NSColor(studio:"#F6F8FC")
        paper.setFill();bounds.fill()
        context.saveGState()
        context.translateBy(x:pan.x,y:pan.y);context.scaleBy(x:scale,y:scale)
        let bounds=CGRect(origin:graphPoint(.zero),size:CGSize(width:self.bounds.width/scale,height:self.bounds.height/scale))
        let spacing=scale<0.35 ? 100.0:scale<0.62 ? 50.0:25.0
        context.setFillColor(NSColor.tertiaryLabelColor.withAlphaComponent(0.24).cgColor)
        for y in stride(from:floor(bounds.minY/spacing)*spacing,through:bounds.maxY,by:spacing) {
            for x in stride(from:floor(bounds.minX/spacing)*spacing,through:bounds.maxX,by:spacing) {
                context.fillEllipse(in:CGRect(x:x-0.85/scale,y:y-0.85/scale,width:1.7/scale,height:1.7/scale))
            }
        }
        context.setLineCap(.round)
        for (i,path) in paths.enumerated() {
            let selected=model.selectedLink==i
            context.addPath(path)
            context.setStrokeColor((selected ? NSColor.controlAccentColor:dark ? NSColor(studio:"#8298B4"):NSColor(studio:"#91A4BC")).cgColor)
            context.setLineWidth(selected ? 3.5:2.15);context.strokePath()
        }
        for b in model.blocks {
            guard let rect=frames[b["id"].text],bounds.intersects(rect.insetBy(dx:-10,dy:-10)) else {continue}
            drawBlock(b,rect,context,dark)
        }
        for port in contactFrames where bounds.contains(port.center) {
            let active=pending?.endpoint==port.endpoint || action == .connect && contact(at:cursor)?.endpoint==port.endpoint
            let size:CGFloat=active ? 14:10
            let rect=CGRect(x:port.center.x-size/2,y:port.center.y-size/2,width:size,height:size)
            context.setFillColor((active ? NSColor.controlAccentColor:NSColor.controlBackgroundColor).cgColor)
            context.fillEllipse(in:rect)
            context.setStrokeColor((active ? NSColor.controlAccentColor:NSColor(studio:"#6687AB")).cgColor)
            context.setLineWidth(2);context.strokeEllipse(in:rect)
        }
        if let pending,action == .connect {
            context.addPath(wire(pending.center,pending.side,cursor,pending.side=="Right" ? "Left":"Right"))
            context.setStrokeColor(NSColor.controlAccentColor.cgColor);context.setLineWidth(2.5)
            context.setLineDash(phase:0,lengths:[5,5]);context.strokePath()
        }
        if action == .select {
            let box=selectionBox
            context.setFillColor(NSColor.controlAccentColor.withAlphaComponent(0.1).cgColor);context.fill(box)
            context.setStrokeColor(NSColor.controlAccentColor.cgColor);context.setLineWidth(1/scale);context.stroke(box)
        }
        context.restoreGState()
    }

    private func drawBlock(_ b:SJ,_ rect:CGRect,_ context:CGContext,_ dark:Bool) {
        let id=b["id"].text,kind=b["kind"].text
        let selected=model.selection.contains(id)
        let tint=NSColor(studio:b["ink"].text)
        let card=NSBezierPath(roundedRect:rect,xRadius:13,yRadius:13)
        context.saveGState()
        context.setShadow(offset:CGSize(width:0,height:-2),blur:5,color:NSColor.black.withAlphaComponent(dark ? 0.22:0.08).cgColor)
        (dark ? NSColor(studio:"#2D3440"):NSColor.white).setFill();card.fill()
        context.restoreGState()
        (selected ? NSColor.controlAccentColor:NSColor.separatorColor).setStroke()
        card.lineWidth=selected ? 2.5:1;card.stroke()
        let icon=CGRect(x:rect.minX+16,y:rect.minY+20,width:38,height:38)
        tint.withAlphaComponent(dark ? 0.24:0.09).setFill()
        NSBezierPath(roundedRect:icon,xRadius:11,yRadius:11).fill()
        let config=NSImage.SymbolConfiguration(pointSize:18,weight:.semibold).applying(.init(paletteColors:[tint]))
        if let symbol=NSImage(systemSymbolName:moduleSymbol(kind),accessibilityDescription:nil)?.withSymbolConfiguration(config) {
            let r=min(1,26/max(symbol.size.width,symbol.size.height))
            let area=CGRect(x:icon.midX-symbol.size.width*r/2,y:icon.midY-symbol.size.height*r/2,
                            width:symbol.size.width*r,height:symbol.size.height*r)
            symbol.draw(in:area,from:.zero,operation:.sourceOver,fraction:1,respectFlipped:true,hints:nil)
        }
        func label(_ text:String,_ frame:CGRect,_ size:CGFloat,_ color:NSColor,_ bold:Bool=false,_ right:Bool=false){
            let style=NSMutableParagraphStyle()
            style.lineBreakMode = .byTruncatingTail;style.alignment=right ? .right:.left
            (text as NSString).draw(in:frame,withAttributes:[.font:NSFont.systemFont(ofSize:size,weight:bold ? .semibold:.regular),
                                                              .foregroundColor:color,.paragraphStyle:style])
        }
        let x=rect.minX+64
        label(id,CGRect(x:x,y:rect.minY+17,width:rect.width-74,height:22),15,.labelColor,true)
        label(b["treeTitle"].text.isEmpty ? b["title"].text:b["treeTitle"].text,
              CGRect(x:x,y:rect.minY+40,width:rect.width-74,height:20),12,.secondaryLabelColor)
        for port in contactFrames where port.node==id && port.side != "Center" {
            let right=port.side=="Right"
            if kind=="Network1D" {
                let value=port.name+" · "+(port.data["caption"].text.isEmpty ? port.data["hint"].text:port.data["caption"].text)
                label(value,CGRect(x:right ? rect.midX+4:rect.minX+11,y:port.center.y-8,width:rect.width/2-15,height:17),
                      11,port.data["issue"].isNull ? .secondaryLabelColor:.systemOrange,false,right)
            }
        }
    }

    private var selectionBox:CGRect {
        CGRect(x:min(start.x,cursor.x),y:min(start.y,cursor.y),width:abs(start.x-cursor.x),height:abs(start.y-cursor.y))
    }
    override func mouseDown(with event:NSEvent) {
        window?.makeFirstResponder(self)
        guard !model.running else {return}
        start=graphPoint(local(event));cursor=start
        delta = .zero
        if handMode || event.modifierFlags.contains(.option) {action = .pan;return}
        let extending = !event.modifierFlags.intersection([.shift,.command]).isEmpty
        if let hit=contact(at:start) {
            if let pending,pending.endpoint != hit.endpoint {
                model.connect(pending.endpoint,hit.endpoint)
                self.pending=nil;action = .idle
            } else {pending=hit;action = .connect}
        } else if let id=node(at:start) {
            model.selectedLink=nil;pending=nil
            if extending { model.selection.formSymmetricDifference([id]) }
            else if !model.selection.contains(id) {model.selection=[id]}
            if event.clickCount>=2 {
                model.selection=[id];model.panel=panelForSelection;action = .idle
            } else {action = .move}
        } else if let i=line(at:start) {
            model.selectedLink=i;model.selection=[];pending=nil;action = .idle
            if event.modifierFlags.contains(.option) {model.deleteSelection()}
        } else {
            pending=nil;model.selectedLink=nil
            if !extending {model.selection=[]}
            selectionAtStart=model.selection;action = .select
        }
        needsDisplay=true
    }
    private var panelForSelection:CardioPanel {
        switch model.selected["type"].text {
        case "Network1D":return .tree
        case "BC_flow","BC_pressure","BC_velocity":return .boundary
        case "BC_pairedTree","BC_pairedMultiWK","BC_terminal":return .load
        default:return .equation
        }
    }
    override func mouseDragged(with event:NSEvent) {
        cursor=graphPoint(local(event))
        switch action {
        case .pan:model.autoFrame=false;pan.x+=event.deltaX;pan.y+=event.deltaY
        case .move:
            delta=CGSize(width:(cursor.x-start.x).rounded(),height:(cursor.y-start.y).rounded())
            layoutGraph()
        case .select:
            model.selection=selectionAtStart.union(frames.compactMap{selectionBox.intersects($0.value) ? $0.key:nil})
        default:break
        }
        needsDisplay=true
    }
    override func mouseUp(with event:NSEvent){
        if action == .connect,let anchor=pending {
            if let target=contact(at:graphPoint(local(event))),target.endpoint != anchor.endpoint {
                model.connect(anchor.endpoint,target.endpoint);pending=nil
            } else if hypot(cursor.x-start.x,cursor.y-start.y)>10 {pending=nil}
        } else if action == .move && delta != .zero {
            model.move(model.selection,by:delta)
            delta = .zero;layoutGraph()
        }
        action = .idle;needsDisplay=true
    }
    override func mouseMoved(with event:NSEvent) {
        if pending != nil {cursor=graphPoint(local(event));needsDisplay=true}
    }
    override func otherMouseDragged(with event:NSEvent){model.autoFrame=false;pan.x+=event.deltaX;pan.y+=event.deltaY;needsDisplay=true}
    override func magnify(with event:NSEvent){magnify(to:scale*(1+event.magnification),anchor:local(event))}
    override func scrollWheel(with event:NSEvent) {
        if event.modifierFlags.contains(.command) || !event.hasPreciseScrollingDeltas {
            magnify(to:scale*exp(event.scrollingDeltaY*(event.hasPreciseScrollingDeltas ? 0.008:0.07)),anchor:local(event))
        } else {model.autoFrame=false;pan.x+=event.scrollingDeltaX;pan.y+=event.scrollingDeltaY;needsDisplay=true}
    }
    override func keyDown(with event:NSEvent) {
        if event.isARepeat && event.keyCode==49 {return}
        switch event.keyCode {
        case 49:handMode=true;NSCursor.openHand.set()
        case 115:model.fit()
        case 51,117:model.deleteSelection()
        case 53:pending=nil;action = .idle;model.selection=[];model.selectedLink=nil;delta = .zero;layoutGraph();needsDisplay=true
        case 123...126:
            let d:CGFloat=event.modifierFlags.contains(.shift) ? 10:1
            model.move(model.selection,by:CGSize(width:event.keyCode==123 ? -d:event.keyCode==124 ? d:0,
                                                height:event.keyCode==125 ? d:event.keyCode==126 ? -d:0))
        default:super.keyDown(with:event)
        }
    }
    override func keyUp(with event:NSEvent) {
        if event.keyCode==49 {handMode=false;NSCursor.arrow.set()}
        else {super.keyUp(with:event)}
    }
    override func performKeyEquivalent(with event:NSEvent)->Bool {
        guard window?.firstResponder===self,event.modifierFlags.contains(.command) else {return super.performKeyEquivalent(with:event)}
        switch event.charactersIgnoringModifiers?.lowercased() {
        case "a":selectAll(nil)
        case "x":cut(nil)
        case "c":copy(nil)
        case "v":paste(nil)
        case "z":event.modifierFlags.contains(.shift) ? model.redo():model.undo()
        default:return super.performKeyEquivalent(with:event)
        }
        return true
    }
    override func selectAll(_ sender:Any?) {model.selection=Set(frames.keys);model.selectedLink=nil}
    @objc func copy(_ sender:Any?) {model.copy()}
    @objc func cut(_ sender:Any?) {model.copy(cut:true)}
    @objc func paste(_ sender:Any?) {model.paste()}
    @objc private func removeSelection(){model.deleteSelection()}
    @objc private func configureNode(){model.panel=panelForSelection}
    @objc private func ask(){model.askAboutSelection()}
    @objc private func equations(){model.panel = .equation}
    override func menu(for event:NSEvent)->NSMenu? {
        guard !model.running else {return nil}
        let p=graphPoint(local(event))
        let menu=NSMenu()
        func add(_ title:String,_ action:Selector) {
            let item=menu.addItem(withTitle:title,action:action,keyEquivalent:"");item.target=self
        }
        if let id=node(at:p) {
            if !model.selection.contains(id){model.selection=[id]}
            model.selectedLink=nil
            if model.selection.count==1 {
                if panelForSelection != .equation {add("编辑"+panelForSelection.rawValue,#selector(configureNode))}
                add("查看模块方程",#selector(equations));add("询问 AI",#selector(ask));menu.addItem(.separator())
            }
            add("复制",#selector(copy(_:)));add("剪切",#selector(cut(_:)))
            add("删除所选模块",#selector(removeSelection))
        } else if let index=line(at:p) {
            model.selectedLink=index;model.selection=[]
            add("断开连接",#selector(removeSelection))
        } else {
            if model.hasClipboard {add("粘贴",#selector(paste(_:)))}
            add("全选",#selector(selectAll(_:)))
        }
        return menu
    }
    private func dragKind(_ sender:NSDraggingInfo)->String? {
        guard !model.running,let text=sender.draggingPasteboard.string(forType:.string),text.hasPrefix("eon-module/") else {return nil}
        let kind=String(text.dropFirst(11))
        return model.library["modules"].items.contains(where:{$0["kind"].text==kind}) ? kind:nil
    }
    override func draggingEntered(_ sender:NSDraggingInfo)->NSDragOperation {dragKind(sender)==nil ? []:.copy}
    override func performDragOperation(_ sender:NSDraggingInfo)->Bool {
        guard let kind=dragKind(sender) else {return false}
        let p=graphPoint(convert(sender.draggingLocation,from:nil))
        model.add(kind,at:CGPoint(x:p.x-86,y:p.y-40))
        return true
    }
}
