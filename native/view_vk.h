#pragma once
#include <d3d11.h>
#include <memory>

struct Camera { float rows[12]; UINT slice[4]; };
static_assert(sizeof(Camera)==64);
#ifdef EON_VULKAN
// WPF owns the presentation target. Vulkan owns all rendering resources and
// shares a colour image with the D3D11 presentation device on the same adapter.
struct VulkanView {
    virtual ~VulkanView()=default;
    static bool available(LUID);
    static std::unique_ptr<VulkanView> create(LUID, ID3D11Device*);
    virtual void mesh(UINT count,const float*,UINT outer,const UINT*,UINT section,const UINT*)=0;
    virtual void field(UINT count,const float*)=0;
    virtual void volume(UINT count,const BYTE*,const BYTE*)=0;
    virtual void present(ID3D11DeviceContext*,ID3D11Texture2D*,UINT,UINT,const Camera&,bool,bool)=0;
};
#endif
