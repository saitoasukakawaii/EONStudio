import AppKit
import SwiftUI
import Foundation

// Capture just an offscreen hosting view. No window, screen access or application activation.
@main struct DashboardCheck {
    @MainActor static func capture(_ content: some View, root: URL, name: String, width: CGFloat, height: CGFloat) throws {
        let card = content.frame(width:width, height:height, alignment:.topLeading)
            .environment(\.colorScheme,.light)
            .background(Color(nsColor: .windowBackgroundColor))
        let container = NSHostingView(rootView:card)
        container.frame=NSRect(x:0,y:0,width:width,height:height)
        container.layoutSubtreeIfNeeded()
        guard let rep=container.bitmapImageRepForCachingDisplay(in:container.bounds) else { throw StudioFailure("Failed to prepare preview") }
        container.cacheDisplay(in:container.bounds,to:rep)
        guard let data=rep.representation(using:.png,properties:[:]), data.count>8000 else { throw StudioFailure("No preview") }
        try data.write(to:root.child("build/mac/"+name+".png"))
        print("PASS",name,data.count,"bytes")
    }
    @MainActor static func main() throws {
        let root=URL(fileURLWithPath:CommandLine.arguments[1])
        let resources=root.child("build/mac/EONStudio.app/Contents/Resources")
        let study=try DissectionStudy.load(resources)
        try capture(DissectionReview(data:study),root:root,name:"review",width:880,height:740)
        try capture(DissectionReview(data:study,selection:"true_branch",recovery:true),
                    root:root,name:"direction",width:670,height:830)
        try capture(Comparisons(data:Comparison.load(resources)),root:root,name:"pairs",width:880,height:683)
        let state=Workspace()
        state.data=try Dataset(root:resources.child("TwoLumens"))
        state.record=state.data?.info
        state.metric = .difference
        state.selectedSection = 202
        state.frameIndex = 7
        try capture(Curve(state:state,small:false).padding(24),root:root,name:"curves",width:750,height:420)
    }
}
