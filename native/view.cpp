// Direct3D 11 renders directly into a texture shared with WPF's D3DImage.
// No window handle owned by the application and no per-frame CPU readback.
#define NOMINMAX
#include <windows.h>
#include <d3d9.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <memory>
#include <cstdint>
#include <vector>
#include "view_shader.h"
#include "view_vk.h"

namespace {
using Microsoft::WRL::ComPtr;
void check(HRESULT hr) { if (FAILED(hr)) throw hr; }
template<class F> HRESULT protect(F f) noexcept {
    try { f(); return S_OK; }
    catch(HRESULT hr) { return hr; }
    catch(...) { return E_FAIL; }
}
ComPtr<ID3DBlob> compile(const char* name, const char* target) {
    ComPtr<ID3DBlob> code, messages;
    HRESULT hr = D3DCompile(shaders,sizeof(shaders)-1,"EONView",nullptr,nullptr,name,target,
                            D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&code,&messages);
    if (FAILED(hr) && messages) OutputDebugStringA((char*)messages->GetBufferPointer());
    check(hr);
    return code;
}
struct Programs {
    ComPtr<ID3DBlob> vs=compile("project","vs_5_0"), ps=compile("field","ps_5_0"),
        gs=compile("lines","gs_5_0"), wire=compile("wire","ps_5_0"),
        plane=compile("plane","vs_5_0"), pixel=compile("pixel","ps_5_0");
};
struct Surface {
    ComPtr<IDirect3DTexture9> shared;
    ComPtr<IDirect3DSurface9> back;
    ComPtr<ID3D11Texture2D> color, multisample, depth;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11DepthStencilView> z;
    UINT width=0, height=0;
};
constexpr DXGI_FORMAT bgra = DXGI_FORMAT_B8G8R8A8_UNORM;
ComPtr<IDXGIAdapter1> adapterFor(IDirect3D9Ex* bridge, UINT id, DXGI_ADAPTER_DESC1& desc) {
    // Match the D3D9 presentation surface to the exact D3D11 GPU, even on hybrid laptops.
    LUID luid{};
    check(bridge->GetAdapterLUID(id,&luid));
    ComPtr<IDXGIFactory1> factory;
    check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter1> adapter;
    for (UINT i=0;;++i) {
        check(factory->EnumAdapters1(i,adapter.ReleaseAndGetAddressOf()));
        check(adapter->GetDesc1(&desc));
        if (!memcmp(&desc.AdapterLuid,&luid,sizeof(luid))) break;
    }
    if (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) throw E_FAIL;
    return adapter;
}
struct Renderer {
    ComPtr<IDirect3D9Ex> bridge;
    ComPtr<IDirect3DDevice9Ex> presenter;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11VertexShader> project,plane;
    ComPtr<ID3D11PixelShader> field,wire,pixel;
    ComPtr<ID3D11GeometryShader> lines;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11Buffer> camera,positions,values,indices[2];
    ComPtr<ID3D11ShaderResourceView> voxels[2];
    ComPtr<ID3D11Query> fence;
    Surface view;
    UINT elements[2]{}, points=0, samples=1;
    bool volume=false;
#ifdef EON_VULKAN
    std::unique_ptr<VulkanView> vk;
#endif

    void init(UINT id,bool vulkan) {
        check(Direct3DCreate9Ex(D3D_SDK_VERSION,&bridge));
        DXGI_ADAPTER_DESC1 desc{};
        auto adapter=adapterFor(bridge.Get(),id,desc);
        D3DPRESENT_PARAMETERS params{};
        params.Windowed=TRUE; params.SwapEffect=D3DSWAPEFFECT_DISCARD;
        params.hDeviceWindow=GetDesktopWindow(); params.BackBufferWidth=params.BackBufferHeight=1;
        params.BackBufferFormat=D3DFMT_UNKNOWN;
        check(bridge->CreateDeviceEx(id,D3DDEVTYPE_HAL,params.hDeviceWindow,
            D3DCREATE_HARDWARE_VERTEXPROCESSING | D3DCREATE_MULTITHREADED | D3DCREATE_FPU_PRESERVE,
            &params,nullptr,&presenter));
        D3D_FEATURE_LEVEL level=D3D_FEATURE_LEVEL_11_0;
        check(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
              &level,1,D3D11_SDK_VERSION,&device,nullptr,&ctx));
        D3D11_QUERY_DESC q{D3D11_QUERY_EVENT,0};
        check(device->CreateQuery(&q,&fence));
#ifdef EON_VULKAN
        if(vulkan) {
            vk=VulkanView::create(desc.AdapterLuid,device.Get());
            return;
        }
#else
        if(vulkan)throw E_NOTIMPL;
#endif
        static const Programs p;
        check(device->CreateVertexShader(p.vs->GetBufferPointer(),p.vs->GetBufferSize(),nullptr,&project));
        check(device->CreateVertexShader(p.plane->GetBufferPointer(),p.plane->GetBufferSize(),nullptr,&plane));
        check(device->CreateGeometryShader(p.gs->GetBufferPointer(),p.gs->GetBufferSize(),nullptr,&lines));
        check(device->CreatePixelShader(p.ps->GetBufferPointer(),p.ps->GetBufferSize(),nullptr,&field));
        check(device->CreatePixelShader(p.wire->GetBufferPointer(),p.wire->GetBufferSize(),nullptr,&wire));
        check(device->CreatePixelShader(p.pixel->GetBufferPointer(),p.pixel->GetBufferSize(),nullptr,&pixel));
        D3D11_INPUT_ELEMENT_DESC format[]={
            {"POSITION",0,DXGI_FORMAT_R32G32B32_FLOAT,0,0,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"TEXCOORD",0,DXGI_FORMAT_R32_FLOAT,1,0,D3D11_INPUT_PER_VERTEX_DATA,0}};
        check(device->CreateInputLayout(format,2,p.vs->GetBufferPointer(),p.vs->GetBufferSize(),&layout));
        UINT color=0,z=0;
        if (SUCCEEDED(device->CheckMultisampleQualityLevels(bgra,4,&color)) && color &&
            SUCCEEDED(device->CheckMultisampleQualityLevels(DXGI_FORMAT_D32_FLOAT,4,&z)) && z) samples=4;
        D3D11_RASTERIZER_DESC rs{};
        rs.CullMode=D3D11_CULL_NONE; rs.FillMode=D3D11_FILL_SOLID;
        rs.DepthClipEnable=TRUE; rs.MultisampleEnable=TRUE;
        check(device->CreateRasterizerState(&rs,&raster));
        D3D11_BUFFER_DESC cb{};
        cb.ByteWidth=sizeof(Camera); cb.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        check(device->CreateBuffer(&cb,nullptr,&camera));
    }

    ComPtr<ID3D11Buffer> buffer(UINT bytes,UINT bind,const void* data) {
        D3D11_BUFFER_DESC b{};
        b.ByteWidth=bytes; b.Usage=D3D11_USAGE_IMMUTABLE; b.BindFlags=bind;
        D3D11_SUBRESOURCE_DATA src{data,0,0};
        ComPtr<ID3D11Buffer> resource;
        check(device->CreateBuffer(&b,&src,&resource));
        return resource;
    }

    void resize(UINT w,UINT h) {
        if (!w || !h || w>8192 || h>8192 || uint64_t(w)*h>16777216) throw E_INVALIDARG;
        if (w==view.width && h==view.height) return;
        ctx->OMSetRenderTargets(0,nullptr,nullptr);
        view={};
        Surface s;
        HANDLE shared=nullptr;
        check(presenter->CreateTexture(w,h,1,D3DUSAGE_RENDERTARGET,D3DFMT_A8R8G8B8,
                                        D3DPOOL_DEFAULT,&s.shared,&shared));
        check(s.shared->GetSurfaceLevel(0,&s.back));
        check(device->OpenSharedResource(shared,IID_PPV_ARGS(&s.color)));
        s.width=w; s.height=h;
#ifdef EON_VULKAN
        if(vk){view=std::move(s);return;}
#endif
        D3D11_TEXTURE2D_DESC tex{};
        tex.Width=w; tex.Height=h; tex.MipLevels=tex.ArraySize=1; tex.SampleDesc.Count=samples;
        if (!volume) {
            tex.Format=DXGI_FORMAT_D32_FLOAT; tex.BindFlags=D3D11_BIND_DEPTH_STENCIL;
            check(device->CreateTexture2D(&tex,nullptr,&s.depth));
            check(device->CreateDepthStencilView(s.depth.Get(),nullptr,&s.z));
            if (samples>1) {
                tex.Format=bgra; tex.BindFlags=D3D11_BIND_RENDER_TARGET;
                check(device->CreateTexture2D(&tex,nullptr,&s.multisample));
            }
        }
        check(device->CreateRenderTargetView(s.multisample?s.multisample.Get():s.color.Get(),nullptr,&s.target));
        view=std::move(s);
    }
    void draw(const Camera& p,bool cut,bool edges) {
        const auto& s=view;
#ifdef EON_VULKAN
        if(vk){
            vk->present(ctx.Get(),s.color.Get(),s.width,s.height,p,cut,edges);
            ctx->Flush();
            check(device->GetDeviceRemovedReason());
            return;
        }
#endif
        D3D11_VIEWPORT vp{0,0,float(s.width),float(s.height),0,1};
        ctx->RSSetViewports(1,&vp);
        ctx->RSSetState(raster.Get());
        ctx->OMSetRenderTargets(1,s.target.GetAddressOf(),s.z.Get());
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->UpdateSubresource(camera.Get(),0,nullptr,&p,0,0);
        ctx->VSSetConstantBuffers(0,1,camera.GetAddressOf());
        ctx->PSSetConstantBuffers(0,1,camera.GetAddressOf());
        if (volume) {
            ID3D11ShaderResourceView* maps[]={voxels[0].Get(),voxels[1].Get()};
            ctx->PSSetShaderResources(0,2,maps);
            ctx->VSSetShader(plane.Get(),nullptr,0);
            ctx->PSSetShader(pixel.Get(),nullptr,0);
            ctx->Draw(3,0);
        } else {
            if (!elements[cut] || !values) throw E_INVALIDARG;
            const float bg[]={247/255.f,249/255.f,253/255.f,1};
            ctx->ClearRenderTargetView(s.target.Get(),bg);
            ctx->ClearDepthStencilView(s.z.Get(),D3D11_CLEAR_DEPTH,1,0);
            ID3D11Buffer* vertices[]={positions.Get(),values.Get()};
            UINT strides[]={12,4}, offsets[]={0,0};
            ctx->IASetInputLayout(layout.Get());
            ctx->IASetVertexBuffers(0,2,vertices,strides,offsets);
            ctx->IASetIndexBuffer(indices[cut].Get(),DXGI_FORMAT_R32_UINT,0);
            ctx->VSSetShader(project.Get(),nullptr,0);
            ctx->GSSetShader(edges?lines.Get():nullptr,nullptr,0);
            ctx->PSSetShader(edges?wire.Get():field.Get(),nullptr,0);
            ctx->DrawIndexed(elements[cut],0,0);
        }
        ctx->OMSetRenderTargets(0,nullptr,nullptr);
        if (s.multisample) ctx->ResolveSubresource(s.color.Get(),0,s.multisample.Get(),0,bgra);
        ctx->Flush();
        check(device->GetDeviceRemovedReason());
    }
};
}

#define VIEW extern "C" __declspec(dllexport)
VIEW HRESULT view_adapter(UINT id,wchar_t* name,UINT* memory) {
    return protect([&]{
        ComPtr<IDirect3D9Ex> api;
        check(Direct3DCreate9Ex(D3D_SDK_VERSION,&api));
        if (id>=api->GetAdapterCount()) throw DXGI_ERROR_NOT_FOUND;
        DXGI_ADAPTER_DESC1 desc{};
        adapterFor(api.Get(),id,desc);
        wcsncpy_s(name,128,desc.Description,_TRUNCATE);
        *memory=UINT(desc.DedicatedVideoMemory>>20);
    });
}
VIEW HRESULT view_vulkan(UINT id) {
#ifdef EON_VULKAN
    return protect([&]{
        ComPtr<IDirect3D9Ex> api;
        check(Direct3DCreate9Ex(D3D_SDK_VERSION,&api));
        LUID luid{};
        check(api->GetAdapterLUID(id,&luid));
        if(!VulkanView::available(luid))throw E_NOTIMPL;
    });
#else
    return E_NOTIMPL;
#endif
}
static HRESULT create_renderer(Renderer** output,UINT id,bool vulkan) {
    return protect([&]{
        auto renderer=std::make_unique<Renderer>();
        renderer->init(id,vulkan);
        *output=renderer.release();
    });
}
VIEW HRESULT view_create(Renderer** output,UINT id){return create_renderer(output,id,false);}
VIEW HRESULT view_create_vulkan(Renderer** output,UINT id){return create_renderer(output,id,true);}
VIEW void view_destroy(Renderer* r) { delete r; }

VIEW HRESULT view_mesh(Renderer* r,UINT count,const double* xyz,const double* origin,double size,
                       UINT outer,const UINT* a,UINT section,const UINT* b) {
    return protect([&]{
        if (!count || count>2000000 || !(size>0) || !outer || outer>60000000 || section>60000000)
            throw E_INVALIDARG;
        r->points=count;
        std::vector<float> pts(count*3);
        for (UINT i=0;i<count*3;i++) pts[i]=float((xyz[i]-origin[i%3])/size);
#ifdef EON_VULKAN
        if(r->vk){r->vk->mesh(count,pts.data(),outer,a,section,b);return;}
#endif
        r->positions=r->buffer(count*12,D3D11_BIND_VERTEX_BUFFER,pts.data());
        r->elements[0]=outer; r->elements[1]=section;
        r->indices[0]=r->buffer(outer*4,D3D11_BIND_INDEX_BUFFER,a);
        if (section) r->indices[1]=r->buffer(section*4,D3D11_BIND_INDEX_BUFFER,b);
    });
}
VIEW HRESULT view_field(Renderer* r,UINT count,const double* values,double low,double span) {
    return protect([&]{
        if (!count || count!=r->points || !(span>0)) throw E_INVALIDARG;
        std::vector<float> scalar(count);
        for (UINT i=0;i<count;i++) scalar[i]=float((values[i]-low)/span);
#ifdef EON_VULKAN
        if(r->vk){r->vk->field(count,scalar.data());return;}
#endif
        r->values=r->buffer(count*4,D3D11_BIND_VERTEX_BUFFER,scalar.data());
    });
}
VIEW HRESULT view_volume(Renderer* r,UINT count,const BYTE* gray,const BYTE* mask) {
    return protect([&]{
        if (!count || count>128000000) throw E_INVALIDARG;
        r->volume=true;
#ifdef EON_VULKAN
        if(r->vk){r->vk->volume(count,gray,mask);return;}
#endif
        D3D11_SHADER_RESOURCE_VIEW_DESC format{};
        format.ViewDimension=D3D11_SRV_DIMENSION_BUFFER;
        format.Format=DXGI_FORMAT_R8_UINT; format.Buffer.NumElements=count;
        for (int k=0;k<2;k++) {
            auto data=r->buffer(count,D3D11_BIND_SHADER_RESOURCE,k?mask:gray);
            check(r->device->CreateShaderResourceView(data.Get(),&format,&r->voxels[k]));
        }
    });
}
VIEW HRESULT view_frame(Renderer* r,UINT w,UINT h,const Camera* camera,int cut,int wire,void** back) {
    return protect([&]{
        r->resize(w,h);
        r->draw(*camera,cut!=0,wire!=0);
        *back=r->view.back.Get();
    });
}
// Used for timed tests, never during interactive presentation.
VIEW HRESULT view_finish(Renderer* r) {
    return protect([&]{
        r->ctx->End(r->fence.Get());
        r->ctx->Flush();
        auto begin=GetTickCount64();
        for (;;) {
            HRESULT hr=r->ctx->GetData(r->fence.Get(),nullptr,0,D3D11_ASYNC_GETDATA_DONOTFLUSH);
            check(hr);
            if (hr==S_OK) return;
            if (GetTickCount64()-begin>3000) throw DXGI_ERROR_DEVICE_HUNG;
            SwitchToThread();
        }
    });
}
// Explicit PNG exports and test snapshots are the only readback path.
VIEW HRESULT view_copy(Renderer* r,UINT width,UINT height,BYTE* pixels) {
    return protect([&]{
        if (!r->view.color || width!=r->view.width || height!=r->view.height) throw E_INVALIDARG;
        D3D11_TEXTURE2D_DESC desc{};
        r->view.color->GetDesc(&desc);
        desc.BindFlags=desc.MiscFlags=0;
        desc.Usage=D3D11_USAGE_STAGING; desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        ComPtr<ID3D11Texture2D> cpu;
        check(r->device->CreateTexture2D(&desc,nullptr,&cpu));
        r->ctx->CopyResource(cpu.Get(),r->view.color.Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        check(r->ctx->Map(cpu.Get(),0,D3D11_MAP_READ,0,&map));
        for (UINT i=0;i<height;i++)
            memcpy(pixels+i*width*4,static_cast<const BYTE*>(map.pData)+i*map.RowPitch,width*4);
        r->ctx->Unmap(cpu.Get(),0);
    });
}
