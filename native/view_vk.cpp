// Vulkan 1.3 dynamic rendering. Only the finished colour attachment crosses
// the API boundary; all geometry, depth testing and shading stay in Vulkan.
#define NOMINMAX
#define VK_USE_PLATFORM_WIN32_KHR
#define VK_NO_PROTOTYPES
#define VULKAN_HPP_ENABLE_DYNAMIC_LOADER_TOOL 0
#include <windows.h>
#include <wrl/client.h>
#include <dxgi1_2.h>
#include <vulkan/vulkan_raii.hpp>
#include <algorithm>
#include <cstring>
#include <vector>
#include "view_vk.h"
#include "spv_project.h"
#include "spv_plane.h"
#include "spv_lines.h"
#include "spv_wire.h"
#include "spv_field.h"
#include "spv_pixel.h"

namespace {
namespace vr=vk::raii;
using Microsoft::WRL::ComPtr;
using Stage=vk::PipelineStageFlagBits;
using Access=vk::AccessFlagBits;
using Layout=vk::ImageLayout;
using Usage=vk::ImageUsageFlagBits;
using Buff=vk::BufferUsageFlagBits;
using Mem=vk::MemoryPropertyFlagBits;
constexpr auto format=vk::Format::eB8G8R8A8Unorm;
constexpr auto depthFormat=vk::Format::eD32Sfloat;
constexpr auto handleKind=vk::ExternalMemoryHandleTypeFlagBits::eD3D11Texture;
constexpr auto single=vk::SampleCountFlagBits::e1;
constexpr auto color=vk::ImageAspectFlagBits::eColor;
constexpr auto depth=vk::ImageAspectFlagBits::eDepth;
constexpr const char* extensions[]={VK_KHR_EXTERNAL_MEMORY_WIN32_EXTENSION_NAME,
                                    VK_KHR_WIN32_KEYED_MUTEX_EXTENSION_NAME};
void require(bool condition){if(!condition)throw E_FAIL;}
void check(HRESULT hr){if(hr!=S_OK)throw FAILED(hr)?hr:E_FAIL;}

PFN_vkGetInstanceProcAddr loader(){
    static const auto module=LoadLibraryExW(L"vulkan-1.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(!module)throw E_NOTIMPL;
    auto proc=reinterpret_cast<PFN_vkGetInstanceProcAddr>(GetProcAddress(module,"vkGetInstanceProcAddr"));
    if(!proc||!proc(nullptr,"vkEnumerateInstanceVersion"))throw E_NOTIMPL;
    return proc;
}
struct Instance {
    vr::Context context{loader()};
    vr::Instance instance{nullptr};
    vr::PhysicalDevice physical{nullptr};
    uint32_t family=0;

    explicit Instance(LUID id){
        require(context.enumerateInstanceVersion()>=VK_API_VERSION_1_3);
        vk::ApplicationInfo app("EONStudio",1,"EONView",1,VK_API_VERSION_1_3);
        instance=vr::Instance(context,vk::InstanceCreateInfo({},&app));
        for(auto& gpu:instance.enumeratePhysicalDevices()){
            auto props=gpu.getProperties2<vk::PhysicalDeviceProperties2,vk::PhysicalDeviceIDProperties>();
            auto& ident=props.get<vk::PhysicalDeviceIDProperties>();
            if(!ident.deviceLUIDValid||std::memcmp(ident.deviceLUID.data(),&id,sizeof id))continue;
            auto info=gpu.getProperties();
            require(info.apiVersion>=VK_API_VERSION_1_3&&gpu.getFeatures().geometryShader);
            auto features=gpu.getFeatures2<vk::PhysicalDeviceFeatures2,vk::PhysicalDeviceDynamicRenderingFeatures>();
            require(features.get<vk::PhysicalDeviceDynamicRenderingFeatures>().dynamicRendering!=0);
            auto supported=gpu.enumerateDeviceExtensionProperties();
            for(auto name:extensions)
                require(std::any_of(supported.begin(),supported.end(),[&](const auto& e){
                    return !std::strcmp(name,e.extensionName.data());
                }));
            vk::PhysicalDeviceExternalImageFormatInfo external(handleKind);
            vk::PhysicalDeviceImageFormatInfo2 query(format,vk::ImageType::e2D,vk::ImageTiling::eOptimal,Usage::eColorAttachment);
            query.pNext=&external;
            auto result=gpu.getImageFormatProperties2<vk::ImageFormatProperties2,vk::ExternalImageFormatProperties>(query);
            auto flags=result.get<vk::ExternalImageFormatProperties>().externalMemoryProperties.externalMemoryFeatures;
            require(bool(flags&vk::ExternalMemoryFeatureFlagBits::eImportable));
            for(auto& queue:gpu.getQueueFamilyProperties()){
                if(queue.queueFlags&vk::QueueFlagBits::eGraphics){physical=std::move(gpu);return;}
                ++family;
            }
        }
        throw E_NOTIMPL;
    }
};
struct Buffer {
    vr::DeviceMemory memory{nullptr};
    vr::Buffer buffer{nullptr};
    vr::BufferView view{nullptr};
};
struct Image {
    vr::DeviceMemory memory{nullptr};
    vr::Image image{nullptr};
    vr::ImageView view{nullptr};
};
struct Surface {
    ComPtr<ID3D11Texture2D> shared;
    ComPtr<IDXGIKeyedMutex> mutex;
    Image output,msaa,z;
    UINT width=0,height=0;
};

class View final : public VulkanView, private Instance {
    ID3D11Device* presenter;
    vr::Device device{nullptr};
    vr::Queue queue{nullptr};
    vr::CommandPool pool{nullptr};
    vr::CommandBuffer cmd{nullptr};
    vr::Fence fence{nullptr};
    vr::DescriptorSetLayout bindings{nullptr};
    vr::PipelineLayout layout{nullptr};
    vr::DescriptorPool descriptors{nullptr};
    vr::DescriptorSet slices{nullptr};
    vr::Pipeline solid{nullptr},wire{nullptr},plane{nullptr};
    Buffer xyz,values,index[2],voxels[2];
    uint32_t counts[2]{};
    vk::SampleCountFlagBits samples=single;
    bool imaging=false;
    std::unique_ptr<Surface> target;

    uint32_t memoryIndex(uint32_t bits,vk::MemoryPropertyFlags flags) const {
        auto types=physical.getMemoryProperties();
        for(uint32_t i=0;i<types.memoryTypeCount;i++)
            if((bits&(1u<<i))&&(types.memoryTypes[i].propertyFlags&flags)==flags)return i;
        throw E_OUTOFMEMORY;
    }
    void begin(){
        cmd.reset();
        cmd.begin(vk::CommandBufferBeginInfo(vk::CommandBufferUsageFlagBits::eOneTimeSubmit));
    }
    void submit(const void* sync=nullptr){
        cmd.end();
        device.resetFences(*fence);
        vk::SubmitInfo info;
        info.setCommandBuffers(*cmd);
        info.pNext=sync;
        queue.submit(info,*fence);
        require(device.waitForFences(*fence,true,5000000000ull)==vk::Result::eSuccess);
    }
    Buffer allocate(uint32_t size,vk::BufferUsageFlags use,vk::MemoryPropertyFlags flags){
        Buffer out;
        out.buffer=vr::Buffer(device,vk::BufferCreateInfo({},size,use));
        auto req=out.buffer.getMemoryRequirements();
        out.memory=vr::DeviceMemory(device,vk::MemoryAllocateInfo(req.size,memoryIndex(req.memoryTypeBits,flags)));
        out.buffer.bindMemory(*out.memory,0);
        return out;
    }
    Buffer upload(uint32_t size,Buff usage,const void* src){
        auto staging=allocate(size,Buff::eTransferSrc,Mem::eHostVisible|Mem::eHostCoherent);
        std::memcpy(staging.memory.mapMemory(0,size),src,size);
        staging.memory.unmapMemory();
        auto out=allocate(size,usage|Buff::eTransferDst,Mem::eDeviceLocal);
        begin();
        cmd.copyBuffer(*staging.buffer,*out.buffer,vk::BufferCopy(0,0,size));
        vk::MemoryBarrier uploaded(Access::eTransferWrite,Access::eMemoryRead);
        cmd.pipelineBarrier(Stage::eTransfer,Stage::eAllGraphics,{},uploaded,{},{});
        submit();
        return out;
    }
    Image attachment(UINT w,UINT h,bool z,bool shared,HANDLE handle=nullptr){
        Image out;
        auto fmt=z?depthFormat:format;
        vk::ExternalMemoryImageCreateInfo external(handleKind);
        vk::ImageCreateInfo desc({},vk::ImageType::e2D,fmt,{w,h,1},1,1,shared?single:samples,
            vk::ImageTiling::eOptimal,z?Usage::eDepthStencilAttachment:Usage::eColorAttachment);
        if(shared)desc.pNext=&external;
        out.image=vr::Image(device,desc);
        auto req=out.image.getMemoryRequirements();
        vk::MemoryDedicatedAllocateInfo dedicated(*out.image);
        vk::ImportMemoryWin32HandleInfoKHR importInfo(handleKind,handle);
        if(shared){
            auto props=device.getMemoryWin32HandlePropertiesKHR(handleKind,handle);
            req.memoryTypeBits&=props.memoryTypeBits;
            dedicated.pNext=&importInfo;
        }
        vk::MemoryAllocateInfo mem(req.size,memoryIndex(req.memoryTypeBits,Mem::eDeviceLocal));
        mem.pNext=&dedicated;
        out.memory=vr::DeviceMemory(device,mem);
        out.image.bindMemory(*out.memory,0);
        out.view=vr::ImageView(device,vk::ImageViewCreateInfo({},*out.image,vk::ImageViewType::e2D,fmt,{},
            {z?depth:color,0,1,0,1}));
        return out;
    }
    void resize(UINT w,UINT h){
        if(target&&target->width==w&&target->height==h)return;
        target=std::make_unique<Surface>();
        auto& s=*target;
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width=w;desc.Height=h;desc.ArraySize=desc.MipLevels=desc.SampleDesc.Count=1;
        desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.BindFlags=D3D11_BIND_RENDER_TARGET;
        desc.MiscFlags=D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX|D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
        check(presenter->CreateTexture2D(&desc,nullptr,&s.shared));
        check(s.shared.As(&s.mutex));
        ComPtr<IDXGIResource1> resource;
        check(s.shared.As(&resource));
        HANDLE handle=nullptr;
        check(resource->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&handle));
        struct CloseNT { HANDLE value; ~CloseNT(){CloseHandle(value);} } owned{handle};
        s.output=attachment(w,h,false,true,handle);
        if(!imaging){
            s.z=attachment(w,h,true,false);
            if(samples!=single)s.msaa=attachment(w,h,false,false);
        }
        s.width=w;s.height=h;
    }

    template<size_t N> vr::ShaderModule shader(const unsigned char (&code)[N]){
        static_assert(N%4==0);
        std::vector<uint32_t> words(N/4);
        std::memcpy(words.data(),code,N);
        return vr::ShaderModule(device,vk::ShaderModuleCreateInfo({},N,words.data()));
    }
    vr::Pipeline pipeline(bool isPlane,bool lines){
        auto vertex=isPlane?shader(spv_plane):shader(spv_project);
        auto fragment=isPlane?shader(spv_pixel):lines?shader(spv_wire):shader(spv_field);
        vr::ShaderModule geometry{nullptr};
        using Shader=vk::ShaderStageFlagBits;
        std::vector<vk::PipelineShaderStageCreateInfo> stages;
        stages.emplace_back(vk::PipelineShaderStageCreateFlags{},Shader::eVertex,*vertex,isPlane?"plane":"project");
        if(lines){
            geometry=shader(spv_lines);
            stages.emplace_back(vk::PipelineShaderStageCreateFlags{},Shader::eGeometry,*geometry,"lines");
        }
        stages.emplace_back(vk::PipelineShaderStageCreateFlags{},Shader::eFragment,*fragment,isPlane?"pixel":lines?"wire":"field");
        vk::VertexInputBindingDescription streams[]={{0,12},{1,4}};
        vk::VertexInputAttributeDescription attributes[]={{0,0,vk::Format::eR32G32B32Sfloat,0},{1,1,vk::Format::eR32Sfloat,0}};
        vk::PipelineVertexInputStateCreateInfo inputs;
        if(!isPlane)inputs.setVertexBindingDescriptions(streams).setVertexAttributeDescriptions(attributes);
        vk::PipelineInputAssemblyStateCreateInfo topology({},vk::PrimitiveTopology::eTriangleList);
        vk::PipelineViewportStateCreateInfo viewport({},1,nullptr,1,nullptr);
        vk::PipelineRasterizationStateCreateInfo raster;
        raster.lineWidth=1;
        vk::PipelineMultisampleStateCreateInfo multisample({},isPlane?single:samples);
        vk::PipelineDepthStencilStateCreateInfo test({},!isPlane,!isPlane,vk::CompareOp::eLess);
        vk::PipelineColorBlendAttachmentState output;
        output.colorWriteMask=vk::ColorComponentFlagBits::eR|vk::ColorComponentFlagBits::eG|
                              vk::ColorComponentFlagBits::eB|vk::ColorComponentFlagBits::eA;
        vk::PipelineColorBlendStateCreateInfo blending;
        blending.setAttachments(output);
        vk::DynamicState dynamic[]={vk::DynamicState::eViewport,vk::DynamicState::eScissor};
        vk::PipelineDynamicStateCreateInfo changing({},dynamic);
        vk::PipelineRenderingCreateInfo render;
        render.setColorAttachmentFormats(format);
        if(!isPlane)render.depthAttachmentFormat=depthFormat;
        vk::GraphicsPipelineCreateInfo info;
        info.setStages(stages).setLayout(*layout).setPNext(&render)
            .setPVertexInputState(&inputs).setPInputAssemblyState(&topology)
            .setPViewportState(&viewport).setPRasterizationState(&raster)
            .setPMultisampleState(&multisample).setPDepthStencilState(&test)
            .setPColorBlendState(&blending).setPDynamicState(&changing);
        return device.createGraphicsPipeline(nullptr,info);
    }

public:
    View(LUID id,ID3D11Device* bridge):Instance(id),presenter(bridge){
        float priority=1;
        vk::DeviceQueueCreateInfo queues({},family,1,&priority);
        vk::PhysicalDeviceDynamicRenderingFeatures dynamic(true);
        vk::PhysicalDeviceFeatures features;
        features.geometryShader=true;
        vk::DeviceCreateInfo info;
        info.setQueueCreateInfos(queues).setPEnabledFeatures(&features).setPNext(&dynamic).setPEnabledExtensionNames(extensions);
        device=vr::Device(physical,info);
        queue=device.getQueue(family,0);
        pool=vr::CommandPool(device,vk::CommandPoolCreateInfo(vk::CommandPoolCreateFlagBits::eResetCommandBuffer,family));
        cmd=std::move(device.allocateCommandBuffers({*pool,vk::CommandBufferLevel::ePrimary,1}).front());
        fence=vr::Fence(device,vk::FenceCreateInfo{});
        auto limits=physical.getProperties().limits;
        auto four=vk::SampleCountFlagBits::e4;
        if(limits.framebufferColorSampleCounts&limits.framebufferDepthSampleCounts&four)samples=four;
    }
    ~View() override {
        try{if(*device)device.waitIdle();}catch(...){}
    }
    void setup(bool isVolume){
        imaging=isVolume;
        using Shader=vk::ShaderStageFlagBits;
        vk::PushConstantRange range(Shader::eVertex|Shader::eFragment,0,sizeof(Camera));
        vk::PipelineLayoutCreateInfo pipelineInfo;
        pipelineInfo.setPushConstantRanges(range);
        if(imaging){
            auto type=vk::DescriptorType::eUniformTexelBuffer;
            vk::DescriptorSetLayoutBinding maps[]={{0,type,1,Shader::eFragment},{1,type,1,Shader::eFragment}};
            bindings=vr::DescriptorSetLayout(device,vk::DescriptorSetLayoutCreateInfo({},maps));
            vk::DescriptorPoolSize capacity(type,2);
            descriptors=vr::DescriptorPool(device,vk::DescriptorPoolCreateInfo(
                vk::DescriptorPoolCreateFlagBits::eFreeDescriptorSet,1,capacity));
            slices=std::move(device.allocateDescriptorSets({*descriptors,*bindings}).front());
            pipelineInfo.setSetLayouts(*bindings);
        }
        layout=vr::PipelineLayout(device,pipelineInfo);
        if(imaging)plane=pipeline(true,false);
        else{solid=pipeline(false,false);wire=pipeline(false,true);}
    }
    void mesh(UINT n,const float* points,UINT outer,const UINT* a,UINT section,const UINT* b) override {
        setup(false);
        xyz=upload(n*12,Buff::eVertexBuffer,points);
        counts[0]=outer;counts[1]=section;
        index[0]=upload(outer*4,Buff::eIndexBuffer,a);
        if(section)index[1]=upload(section*4,Buff::eIndexBuffer,b);
    }
    void field(UINT count,const float* scalar) override {
        auto next=upload(count*4,Buff::eVertexBuffer,scalar);
        std::swap(values,next);
    }
    void volume(UINT count,const BYTE* gray,const BYTE* mask) override {
        require(count<=physical.getProperties().limits.maxTexelBufferElements);
        setup(true);
        for(UINT i=0;i<2;++i){
            voxels[i]=upload(count,Buff::eUniformTexelBuffer,i?mask:gray);
            auto& v=voxels[i];
            v.view=vr::BufferView(device,vk::BufferViewCreateInfo({},*v.buffer,vk::Format::eR8Uint,0,count));
            vk::WriteDescriptorSet write;
            write.setDstSet(*slices).setDstBinding(i).setDescriptorType(vk::DescriptorType::eUniformTexelBuffer)
                 .setTexelBufferView(*v.view);
            device.updateDescriptorSets(write,{});
        }
    }

    void present(ID3D11DeviceContext* ctx,ID3D11Texture2D* dest,UINT w,UINT h,const Camera& camera,
                 bool cut,bool edges) override {
        resize(w,h);
        auto& s=*target;
        bool ms=!imaging&&samples!=single;
        begin();
        auto transition=[&](const Image& image,bool z,bool acquire){
            auto loc=z?Layout::eDepthStencilAttachmentOptimal:Layout::eColorAttachmentOptimal;
            auto dst=z?Access::eDepthStencilAttachmentWrite:Access::eColorAttachmentWrite;
            vk::ImageMemoryBarrier barrier({},dst,Layout::eUndefined,loc,
                acquire?VK_QUEUE_FAMILY_EXTERNAL:VK_QUEUE_FAMILY_IGNORED,acquire?family:VK_QUEUE_FAMILY_IGNORED,
                *image.image,{z?depth:color,0,1,0,1});
            cmd.pipelineBarrier(Stage::eTopOfPipe,Stage::eAllGraphics,{},{},{},barrier);
        };
        transition(s.output,false,true);
        if(ms)transition(s.msaa,false,false);
        if(!imaging)transition(s.z,true,false);
        vk::RenderingAttachmentInfo rgba,depthInfo;
        rgba.imageView=ms?*s.msaa.view:*s.output.view;
        rgba.imageLayout=Layout::eColorAttachmentOptimal;
        rgba.loadOp=vk::AttachmentLoadOp::eClear;
        rgba.storeOp=ms?vk::AttachmentStoreOp::eDontCare:vk::AttachmentStoreOp::eStore;
        rgba.clearValue.color=vk::ClearColorValue(std::array<float,4>{247/255.f,249/255.f,253/255.f,1.f});
        if(ms){
            rgba.resolveMode=vk::ResolveModeFlagBits::eAverage;
            rgba.resolveImageView=*s.output.view;
            rgba.resolveImageLayout=Layout::eColorAttachmentOptimal;
        }
        vk::Rect2D rect({0,0},{w,h});
        vk::RenderingInfo draw;
        draw.setRenderArea(rect).setLayerCount(1).setColorAttachments(rgba);
        if(!imaging){
            depthInfo.imageView=*s.z.view;
            depthInfo.imageLayout=Layout::eDepthStencilAttachmentOptimal;
            depthInfo.loadOp=vk::AttachmentLoadOp::eClear;
            depthInfo.storeOp=vk::AttachmentStoreOp::eDontCare;
            depthInfo.clearValue.depthStencil=vk::ClearDepthStencilValue(1,0);
            draw.pDepthAttachment=&depthInfo;
        }
        cmd.beginRendering(draw);
        cmd.setViewport(0,vk::Viewport(0,float(h),float(w),-float(h),0,1));
        cmd.setScissor(0,rect);
        constexpr auto graphics=vk::PipelineBindPoint::eGraphics;
        cmd.bindPipeline(graphics,imaging?*plane:edges?*wire:*solid);
        cmd.pushConstants<Camera>(*layout,vk::ShaderStageFlagBits::eVertex|vk::ShaderStageFlagBits::eFragment,0,camera);
        if(imaging){
            cmd.bindDescriptorSets(graphics,*layout,0,*slices,{});
            cmd.draw(3,1,0,0);
        }else{
            require(counts[cut]&&*values.buffer);
            vk::Buffer buffers[]={*xyz.buffer,*values.buffer};
            vk::DeviceSize offsets[]={0,0};
            cmd.bindVertexBuffers(0,buffers,offsets);
            cmd.bindIndexBuffer(*index[cut].buffer,0,vk::IndexType::eUint32);
            cmd.drawIndexed(counts[cut],1,0,0,0);
        }
        cmd.endRendering();
        vk::ImageMemoryBarrier release(Access::eColorAttachmentWrite,{},Layout::eColorAttachmentOptimal,Layout::eGeneral,
            family,VK_QUEUE_FAMILY_EXTERNAL,*s.output.image,{color,0,1,0,1});
        cmd.pipelineBarrier(Stage::eColorAttachmentOutput,Stage::eBottomOfPipe,{},{},{},release);
        // Key 0 grants Vulkan write access. Key 1 grants the WPF bridge read access.
        uint64_t write=0,read=1;
        uint32_t timeout=1500;
        vk::Win32KeyedMutexAcquireReleaseInfoKHR mutex(1,&*s.output.memory,&write,&timeout,1,&*s.output.memory,&read);
        submit(&mutex);
        check(s.mutex->AcquireSync(read,timeout));
        ctx->CopyResource(dest,s.shared.Get());
        check(s.mutex->ReleaseSync(write));
    }
};
}
bool VulkanView::available(LUID id){
    try{Instance test(id);return true;}catch(...){return false;}
}
std::unique_ptr<VulkanView> VulkanView::create(LUID id,ID3D11Device* presenter){
    return std::make_unique<View>(id,presenter);
}
