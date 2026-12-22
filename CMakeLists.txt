cmake_minimum_required(VERSION 3.20)
project(EONStudio VERSION 0.8.1 LANGUAGES CXX)
set(JSON_INCLUDE_DIR "" CACHE PATH "Directory containing nlohmann/json.hpp (v3.12.0)")
if(NOT JSON_INCLUDE_DIR)
  set(JSON_INCLUDE_DIR "${CMAKE_CURRENT_BINARY_DIR}/deps")
  file(DOWNLOAD
    https://raw.githubusercontent.com/nlohmann/json/55f93686c01528224f448c19128836e7df245f72/single_include/nlohmann/json.hpp
    "${JSON_INCLUDE_DIR}/nlohmann/json.hpp" TLS_VERIFY ON
    EXPECTED_HASH SHA256=aaf127c04cb31c406e5b04a63f1ae89369fccde6d8fa7cdda1ed4f32dfc5de63)
endif()
add_library(eon_studio SHARED native/studio.cpp)
target_compile_features(eon_studio PRIVATE cxx_std_17)
if(MSVC)
  set_property(TARGET eon_studio PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()
target_include_directories(eon_studio PRIVATE "${JSON_INCLUDE_DIR}")
target_compile_definitions(eon_studio PRIVATE EON_BUILD)
install(TARGETS eon_studio RUNTIME DESTINATION . LIBRARY DESTINATION lib)

# The desktop can also run without this optional hardware renderer.
if(WIN32 AND MSVC)
  add_library(eon_view SHARED native/view.cpp)
  target_compile_features(eon_view PRIVATE cxx_std_17)
  set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS native/view.hlsl)
  file(READ "${CMAKE_CURRENT_SOURCE_DIR}/native/view.hlsl" view_hlsl)
  file(GENERATE OUTPUT "${CMAKE_CURRENT_BINARY_DIR}/view_shader.h"
       CONTENT "constexpr char shaders[] = R\"hlsl(\n${view_hlsl})hlsl\";\n")
  target_include_directories(eon_view PRIVATE "${CMAKE_CURRENT_BINARY_DIR}")
  option(EON_VULKAN "Build the optional Vulkan 1.3 renderer" OFF)
  if(EON_VULKAN)
    find_path(EON_VK_INCLUDE vulkan/vulkan_raii.hpp HINTS "$ENV{VULKAN_SDK}/Include" REQUIRED)
    find_program(EON_DXC dxc HINTS "$ENV{VULKAN_SDK}/Bin" REQUIRED)
    target_compile_definitions(eon_view PRIVATE EON_VULKAN)
    add_custom_command(TARGET eon_view POST_BUILD COMMAND "${CMAKE_COMMAND}" -E copy_if_different
      "${CMAKE_CURRENT_SOURCE_DIR}/native/Vulkan-Headers.LICENSE.txt"
      "$<TARGET_FILE_DIR:eon_view>/Vulkan-Headers.LICENSE.txt" VERBATIM)
    install(FILES native/Vulkan-Headers.LICENSE.txt DESTINATION ThirdParty/Vulkan-Headers)
    target_sources(eon_view PRIVATE native/view_vk.cpp)
    target_include_directories(eon_view SYSTEM PRIVATE "${EON_VK_INCLUDE}")
    function(eon_shader entry profile)
      set(dst "${CMAKE_CURRENT_BINARY_DIR}/spv_${entry}.h")
      add_custom_command(OUTPUT "${dst}"
        COMMAND "${EON_DXC}" -spirv -fspv-target-env=vulkan1.3 -D EON_SPIRV
                -T "${profile}_6_0" -E "${entry}" -Vn "spv_${entry}" -Fh "${dst}"
                "${CMAKE_CURRENT_SOURCE_DIR}/native/view.hlsl"
        DEPENDS native/view.hlsl VERBATIM)
      target_sources(eon_view PRIVATE "${dst}")
    endfunction()
    eon_shader(project vs)
    eon_shader(plane vs)
    eon_shader(lines gs)
    eon_shader(field ps)
    eon_shader(wire ps)
    eon_shader(pixel ps)
  endif()
  set_property(TARGET eon_view PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
  target_link_libraries(eon_view PRIVATE d3d11 d3d9 dxgi d3dcompiler)
  install(TARGETS eon_view RUNTIME DESTINATION .)
endif()

# Optional Windows inspection module. Both CI packages supply a pinned checkout.
if(WIN32 AND EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/mesh-source/native/sdk/CMakeLists.txt")
  file(SHA256 "${CMAKE_CURRENT_SOURCE_DIR}/mesh-source/native/sdk/dotnet/EonMesh.cs" mesh_adapter)
  file(SHA256 "${CMAKE_CURRENT_SOURCE_DIR}/windows/Mesh/EonMesh.cs" studio_adapter)
  if(NOT mesh_adapter STREQUAL studio_adapter)
    message(FATAL_ERROR "EONMesh SDK adapter mismatch")
  endif()
  enable_language(C)
  add_subdirectory(mesh-source/native/sdk mesh-sdk)
  set_target_properties(eonmesh_sdk PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}")
  if(MSVC)
    set_property(TARGET eonmesh_sdk PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
  endif()
endif()
