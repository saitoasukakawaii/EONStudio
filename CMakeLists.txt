cmake_minimum_required(VERSION 3.20)
project(EONStudio VERSION 0.5.0 LANGUAGES CXX)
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
