struct CameraData {
    float4 rowX, rowY, rowZ;
    uint4 slice;  // starting voxel, column stride, row stride, mask enabled
};
#ifdef EON_SPIRV
[[vk::push_constant]] CameraData camera;
#else
cbuffer Camera : register(b0) { CameraData camera; };
#endif
struct Vertex { float4 pos : SV_POSITION; float value : TEXCOORD0; };
struct Edge { float4 pos : SV_POSITION; float value : TEXCOORD0; float3 bary : TEXCOORD1; };

Vertex project(float3 p : POSITION, float value : TEXCOORD0) {
    Vertex o;
    o.pos = float4(dot(camera.rowX.xyz,p), dot(camera.rowY.xyz,p), .5 + dot(camera.rowZ.xyz,p), 1);
    o.value = value;
    return o;
}
float4 ramp(float value) {
    float v = saturate(value) * 4;
    const float3 colors[5] = {float3(35,71,131),float3(23,123,228),float3(37,197,190),
                              float3(243,215,105),float3(224,82,68)};
    int i = min((int)v, 3);
    return float4(lerp(colors[i],colors[i+1],v-i)/255,1);
}
float4 field(Vertex i) : SV_Target { return ramp(i.value); }

// Keep shared vertices and the depth test even when highlighting element edges.
[maxvertexcount(3)]
void lines(triangle Vertex input[3], inout TriangleStream<Edge> stream) {
    [unroll] for(int k=0;k<3;++k) {
        Edge e;
        e.pos = input[k].pos;
        e.value = input[k].value;
        e.bary = float3(k==0,k==1,k==2);
        stream.Append(e);
    }
}
float4 wire(Edge i) : SV_Target {
    float3 footprint = max(fwidth(i.bary),1e-7);
    float3 distance = i.bary / footprint;
    float u = smoothstep(.08,.85,min(distance.x,min(distance.y,distance.z)));
    // Preserve the scalar field when a triangle is smaller than a screen pixel.
    float height = rcp(max(footprint.x,max(footprint.y,footprint.z)));
    return lerp(ramp(i.value),float4(35,67,97,255)/255,(1-u)*smoothstep(.35,2.5,height));
}

Buffer<uint> gray : register(t0);
Buffer<uint> mask : register(t1);
float4 plane(uint id : SV_VertexID) : SV_POSITION {
    return float4(id==1?3:-1, id==2?-3:1, 0, 1);
}
float4 pixel(float4 p : SV_POSITION) : SV_Target {
    uint4 slice = camera.slice;
    uint ix = slice.x + (uint)p.x*slice.y + (uint)p.y*slice.z;
    uint v = gray[ix];
    if (slice.w && mask[ix]) return float4(v/3u,110u+v/2u,100u+v/2u,255)/255;
    return float4(v,v,v,255)/255;
}
