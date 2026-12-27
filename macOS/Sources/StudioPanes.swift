import SwiftUI
import AppKit

/// Keep the drawing area flexible even when the two sidebars have long labels.
struct StudioPanes<Left:View,Center:View,Right:View>:View {
    var hideLeft=false
    var hideRight=false
    var leading:CGFloat=196
    var trailing:CGFloat=285
    var minimumCenter:CGFloat=400
    @ViewBuilder let left:()->Left
    @ViewBuilder let center:()->Center
    @ViewBuilder let right:()->Right
    @State private var extraLeft:CGFloat=0
    @State private var extraRight:CGFloat=0
    private func allowed(_ value:CGFloat,_ low:CGFloat,_ high:CGFloat)->CGFloat {
        max(low,min(high,value))
    }
    var body:some View {
        GeometryReader {space in
            let room=space.size.width-minimumCenter-2
            let rightLimit=hideLeft ? room:room-160
            let rw=hideRight ? 0:allowed(trailing+extraRight,245,min(468,rightLimit))
            let lw=hideLeft ? 0:allowed(leading+extraLeft,160,min(374,room-rw))
            HStack(spacing:0){
                if !hideLeft {
                    left().frame(width:lw).clipped()
                    PaneHandle(value:lw,reverse:false,reset:{extraLeft=0}){v in
                        extraLeft=allowed(v,160,min(374,room-rw))-leading
                    }
                }
                center().frame(maxWidth:.infinity,maxHeight:.infinity).clipped()
                if !hideRight {
                    PaneHandle(value:rw,reverse:true,reset:{extraRight=0}){v in
                        extraRight=allowed(v,245,min(468,room-lw))-trailing
                    }
                    right().frame(width:rw).clipped()
                }
            }
        }
    }
}

private struct PaneHandle:View {
    let value:CGFloat
    let reverse:Bool
    let reset:()->Void
    let resize:(CGFloat)->Void
    @State private var start:CGFloat?
    @State private var hover=false
    var body:some View {
        Rectangle().fill(hover || start != nil ? Color.accentColor:Color(nsColor:.separatorColor)).frame(width:1)
            .overlay{
                Color.clear.frame(width:9).contentShape(Rectangle())
                    .onHover{flag in
                        if flag != hover {hover=flag;if flag {NSCursor.resizeLeftRight.push()}else{NSCursor.pop()}}
                    }
                    .onDisappear{if hover{NSCursor.pop();hover=false}}
                    .onTapGesture(count:2,perform:reset)
                    .gesture(DragGesture(minimumDistance:2,coordinateSpace:.global).onChanged{change in
                        if start==nil {start=value}
                        resize((start ?? value)+(reverse ? -1:1)*change.translation.width)
                    }.onEnded{_ in start=nil})
            }.zIndex(2).accessibilityElement()
            .accessibilityLabel(reverse ? "右边栏宽度":"左边栏宽度").accessibilityValue("\(Int(value))")
            .accessibilityAdjustableAction{direction in resize(value+(direction == .increment ? 12 : -12))}
    }
}
