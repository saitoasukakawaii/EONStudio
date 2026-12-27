import AppKit
import MetalKit
import SwiftUI

// The palette in the native legend matches the linear segments in the shader.
let palette: [Color] = [
    Color(red: 0.13, green: 0.22, blue: 0.58),
    Color(red: 0.05, green: 0.56, blue: 0.76),
    Color(red: 0.12, green: 0.77, blue: 0.68),
    Color(red: 0.88, green: 0.87, blue: 0.39),
    Color(red: 0.98, green: 0.44, blue: 0.23),
    Color(red: 0.77, green: 0.12, blue: 0.28)
]

let fieldShader = """
#include <metal_stdlib>
using namespace metal;
struct Raster {
    float4 position [[position]];
    float3 point;
    float value;
    float wire;
};
vertex Raster project(uint id [[vertex_id]], device const float4* mesh [[buffer(0)]],
                      constant float4* args [[buffer(1)]]) {
    float4 v = mesh[id];
    float yaw = args[0].x, pitch = args[0].y;
    float x = cos(yaw)*v.x + sin(yaw)*v.z;
    float w = -sin(yaw)*v.x + cos(yaw)*v.z;
    float y = v.y*cos(pitch) - w*sin(pitch);
    float z = v.y*sin(pitch) + w*cos(pitch);
    float3 p = float3(x,y,z);
    float4 position = float4(x*args[0].z,y*args[0].w,0.5-z*0.45-args[1].x*0.00005,1.);
    return {position,p,v.w,args[1].x};
}
fragment float4 shade(Raster v [[stage_in]]) {
    if(v.wire > .5) return float4(0.025,0.065,0.14,0.44);
    const float3 ramp[] = {float3(.13,.22,.58),float3(.05,.56,.76),float3(.12,.77,.68),
                           float3(.88,.87,.39),float3(.98,.44,.23),float3(.77,.12,.28)};
    float t = clamp(v.value,0.f,1.f)*5.f;
    int i = min(int(t),4);
    float3 c = mix(ramp[i],ramp[i+1],t-float(i));
    float3 n = normalize(cross(dfdx(v.point),dfdy(v.point)));
    if(n.z < 0) n = -n;
    float light = 0.75 + 0.25 * max(0.f,dot(n,normalize(float3(-.3,.6,.8))));
    return float4(c*light,1);
}
"""

struct SurfaceCamera: Sendable, Equatable {
    var yaw: Float = -0.30, pitch: Float = 0.20, zoom: Float = 1
    mutating func rotate(_ dx:CGFloat,_ dy:CGFloat){
        yaw += Float(dx)*0.009; pitch -= Float(dy)*0.009
    }
    mutating func magnify(_ factor:Float){zoom=min(8,max(0.3,zoom*factor))}
}

@MainActor
final class SurfaceView: MTKView {
    private var pipeline: MTLRenderPipelineState?
    private var queue: MTLCommandQueue?
    private var depth: MTLDepthStencilState?
    private var vertices: MTLBuffer?
    private var indices: MTLBuffer?
    private var count = 0
    private var lastMesh: UUID?
    private var reset = 0
    var camera=SurfaceCamera() {didSet{if camera != oldValue{needsDisplay=true}}}
    var cameraChanged:((SurfaceCamera)->Void)?
    var doubleClick:(()->Void)?
    var fallback:((String)->Void)?
    var issue:String? {notice?.stringValue}
    private var wire = false
    private var notice: NSTextField?

    override init(frame: NSRect, device: MTLDevice?) {
        super.init(frame: frame, device: device)
        isPaused = true
        enableSetNeedsDisplay = true
        colorPixelFormat = .bgra8Unorm
        depthStencilPixelFormat = .depth32Float
        sampleCount = device?.supportsTextureSampleCount(4) == true ? 4 : 1
        clearColor = MTLClearColorMake(0.048,0.083,0.132,1)
        do {
            guard let device else { throw StudioFailure("当前设备无法使用 Metal") }
            let library = try device.makeLibrary(source: fieldShader, options: nil)
            let descriptor = MTLRenderPipelineDescriptor()
            descriptor.vertexFunction = library.makeFunction(name: "project")
            descriptor.fragmentFunction = library.makeFunction(name: "shade")
            descriptor.depthAttachmentPixelFormat = depthStencilPixelFormat
            descriptor.rasterSampleCount = sampleCount
            let color = descriptor.colorAttachments[0]!
            color.pixelFormat = colorPixelFormat
            color.isBlendingEnabled = true
            color.sourceRGBBlendFactor = .sourceAlpha
            color.destinationRGBBlendFactor = .oneMinusSourceAlpha
            pipeline = try device.makeRenderPipelineState(descriptor: descriptor)
            let d = MTLDepthStencilDescriptor()
            d.depthCompareFunction = .lessEqual
            d.isDepthWriteEnabled = true
            depth = device.makeDepthStencilState(descriptor: d)
            queue = device.makeCommandQueue()
        } catch {
            showMessage(error.localizedDescription)
        }
    }
    required init(coder: NSCoder) { fatalError("Use init(frame:device:)") }

    private func showMessage(_ message: String) {
        let label = NSTextField(wrappingLabelWithString: message)
        label.textColor = .white
        label.frame = bounds.insetBy(dx: 32, dy: 28)
        label.autoresizingMask = [.width, .height]
        addSubview(label)
        notice = label
        if let fallback {DispatchQueue.main.async{fallback(message)}}
    }

    func update(mesh: Surface, lines: Bool, reset: Int) {
        guard let device, pipeline != nil else { return }
        if lastMesh != mesh.id {
            let v = mesh.vertices.withUnsafeBytes { device.makeBuffer(bytes: $0.baseAddress!, length: $0.count, options: .storageModeShared) }
            let f = mesh.triangles.withUnsafeBytes { device.makeBuffer(bytes: $0.baseAddress!, length: $0.count, options: .storageModeShared) }
            notice?.removeFromSuperview()
            guard let v, let f else {
                showMessage("Metal 缓冲区分配失败")
                return
            }
            vertices = v
            indices = f
            count = mesh.triangles.count
            lastMesh = mesh.id
        }
        wire = lines
        if self.reset != reset {
            self.reset = reset
            restore()
        }
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let pipeline, let vertices, let indices, let queue, let depth, count > 0,
              let pass = currentRenderPassDescriptor, let drawable = currentDrawable,
              let buffer = queue.makeCommandBuffer(), let encoder = buffer.makeRenderCommandEncoder(descriptor: pass)
              else { return }
        encoder.setRenderPipelineState(pipeline)
        encoder.setDepthStencilState(depth)
        encoder.setVertexBuffer(vertices, offset: 0, index: 0)
        let aspect = Float(drawableSize.width / max(1, drawableSize.height))
        let s = camera.zoom * 1.62
        for line in 0...(wire ? 1 : 0) {
            var args = (SIMD4(camera.yaw,camera.pitch,s / max(1,aspect),s * min(1,aspect)), SIMD4(Float(line),0,0,0))
            encoder.setVertexBytes(&args, length: MemoryLayout.size(ofValue: args), index: 1)
            encoder.setTriangleFillMode(line == 0 ? .fill : .lines)
            encoder.drawIndexedPrimitives(type: .triangle, indexCount: count, indexType: .uint32,
                                          indexBuffer: indices, indexBufferOffset: 0)
        }
        encoder.endEncoding()
        buffer.present(drawable)
        buffer.commit()
    }

    private func restore() {
        camera=SurfaceCamera();needsDisplay=true
    }
    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 {
            if let doubleClick {doubleClick()}else{restore();cameraChanged?(camera)}
        }
    }
    override func mouseDragged(with event: NSEvent) {
        camera.rotate(event.deltaX,event.deltaY)
        cameraChanged?(camera)
    }
    override func scrollWheel(with event: NSEvent) {
        camera.magnify(exp(Float(event.scrollingDeltaY)*0.018));cameraChanged?(camera)
    }
    override func magnify(with event: NSEvent) {
        camera.magnify(1+Float(event.magnification));cameraChanged?(camera)
    }
}

struct ModelCanvas: NSViewRepresentable {
    let surface: Surface
    let wire: Bool
    let reset: Int
    var selected: UInt64?
    var camera: SurfaceCamera?
    var change: ((SurfaceCamera)->Void)?
    var doubleClick:(()->Void)?
    var fallback:((String)->Void)?
    func makeNSView(context: Context) -> SurfaceView {
        let device=selected.map{id in MTLCopyAllDevices().first{$0.registryID==id}} ?? MTLCreateSystemDefaultDevice()
        let view=SurfaceView(frame:.zero,device:device)
        if let error=view.issue,let fallback{DispatchQueue.main.async{fallback(error)}}
        return view
    }
    func updateNSView(_ view: SurfaceView, context: Context) {
        view.cameraChanged=change;view.doubleClick=doubleClick;view.fallback=fallback
        view.update(mesh: surface, lines: wire, reset: reset)
        if let camera{view.camera=camera}
    }
}
