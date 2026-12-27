// Native vector artwork: an arch with three radial branches on a navy field.
import AppKit
import Foundation

let directory = URL(fileURLWithPath: CommandLine.arguments[1])
let area = CommandLine.arguments.count>2 ? CommandLine.arguments[2]:"main"
let colors:[String:[CGFloat]]=[
    "main":[0.072,0.12,0.21,1, 0.07,0.24,0.37,1],
    "cardio":[0.43,0.04,0.19,1, 0.99,0.26,0.36,1],
    "image":[0.02,0.24,0.32,1, 0.00,0.67,0.60,1],
    "mesh":[0.19,0.12,0.44,1, 0.55,0.35,0.91,1],
    "sim":[0.04,0.17,0.45,1, 0.09,0.52,0.94,1]
]
for width in [16,32,128,256,512] {
    for scale in [1,2] {
        let n = width * scale
        guard let rep = NSBitmapImageRep(bitmapDataPlanes:nil,pixelsWide:n,pixelsHigh:n,bitsPerSample:8,
            samplesPerPixel:4,hasAlpha:true,isPlanar:false,colorSpaceName:.deviceRGB,bytesPerRow:0,bitsPerPixel:0),
              let context=NSGraphicsContext(bitmapImageRep:rep) else { throw CocoaError(.fileWriteUnknown) }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = context
        let c=context.cgContext
        c.scaleBy(x:CGFloat(n)/1024,y:CGFloat(n)/1024)
        c.addPath(CGPath(roundedRect:CGRect(x:90,y:90,width:844,height:844),
                         cornerWidth:186,cornerHeight:186,transform:nil))
        c.clip()
        let space = CGColorSpaceCreateDeviceRGB()
        let background=CGGradient(colorSpace:space, colorComponents:colors[area]!,
                                  locations:[0,1],count:2)!
        c.drawLinearGradient(background,start:CGPoint(x:300,y:100),end:CGPoint(x:610,y:950),options:[.drawsBeforeStartLocation,.drawsAfterEndLocation])
        c.setLineCap(.round)
        c.setLineWidth(109)
        c.setStrokeColor(red:0.92,green:1,blue:1,alpha:1)
        c.setLineJoin(.round)
        func line(_ points:[(CGFloat,CGFloat)],_ size:CGFloat=42){
            c.setLineWidth(size)
            c.addLines(between:points.map{CGPoint(x:$0.0,y:$0.1)})
            c.strokePath()
        }
        func accent(){c.setStrokeColor(red:0.38,green:1,blue:0.88,alpha:1)}
        switch area {
        case "cardio":
            c.setLineWidth(57)
            c.move(to:CGPoint(x:512,y:244))
            c.addCurve(to:CGPoint(x:252,y:681),control1:CGPoint(x:444,y:302),control2:CGPoint(x:136,y:548))
            c.addCurve(to:CGPoint(x:512,y:694),control1:CGPoint(x:311,y:765),control2:CGPoint(x:429,y:791))
            c.addCurve(to:CGPoint(x:772,y:681),control1:CGPoint(x:595,y:791),control2:CGPoint(x:713,y:765))
            c.addCurve(to:CGPoint(x:512,y:244),control1:CGPoint(x:888,y:548),control2:CGPoint(x:580,y:302))
            c.strokePath()
            line([(184,518),(384,518),(445,626),(532,390),(606,518),(840,518)],39)
        case "image":
            line([(237,642),(512,787),(787,642),(512,497),(237,642)],51)
            line([(237,516),(512,371),(787,516)],49)
            accent();line([(237,390),(512,245),(787,390)],49)
        case "mesh":
            let corners:[(CGFloat,CGFloat)]=[(512,792),(768,648),(768,376),(512,232),(256,376),(256,648),(512,792)]
            line(corners,43)
            line([(256,376),(512,792),(768,376),(256,376)],30)
            accent();line([(256,648),(512,509),(768,648)],31)
            line([(512,509),(512,232)],31)
            c.setFillColor(red:0.95,green:1,blue:1,alpha:1)
            for (x,y) in corners+[(512,509)]{c.fillEllipse(in:CGRect(x:x-37,y:y-37,width:74,height:74))}
        case "sim":
            for row in 0..<4 {
                if row==2{accent()}
                let y=CGFloat(711-row*130)
                c.setLineWidth(50)
                c.move(to:CGPoint(x:237,y:y-26))
                c.addCurve(to:CGPoint(x:512,y:y),control1:CGPoint(x:335,y:y-80),control2:CGPoint(x:408,y:y+110))
                c.addCurve(to:CGPoint(x:787,y:y+24),control1:CGPoint(x:623,y:y-108),control2:CGPoint(x:702,y:y+76))
                c.strokePath()
            }
        default:
        c.move(to:CGPoint(x:312,y:295))
        c.addLine(to:CGPoint(x:312,y:495))
        c.addCurve(to:CGPoint(x:712,y:495),control1:CGPoint(x:312,y:745),control2:CGPoint(x:712,y:745))
        c.addLine(to:CGPoint(x:712,y:255))
        c.strokePath()
        c.setLineWidth(67)
        for (x,y,u,v) in [(383,642,312,743),(512,678,512,815),(641,642,712,743)] {
            c.move(to:CGPoint(x:x,y:y)); c.addLine(to:CGPoint(x:u,y:v)); c.strokePath()
        }
        c.setStrokeColor(red:0.2,green:0.89,blue:0.79,alpha:1)
        c.setLineWidth(44)
        c.move(to:CGPoint(x:213,y:399)); c.addLine(to:CGPoint(x:372,y:399))
        c.addLine(to:CGPoint(x:424,y:493)); c.addLine(to:CGPoint(x:492,y:276))
        c.addLine(to:CGPoint(x:549,y:399)); c.addLine(to:CGPoint(x:810,y:399))
        c.strokePath()
        }
        NSGraphicsContext.restoreGraphicsState()
        let name = "icon_\(width)x\(width)" + (scale == 2 ? "@2x" : "") + ".png"
        try rep.representation(using:.png,properties:[:])!.write(to:directory.appendingPathComponent(name))
    }
}
