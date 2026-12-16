cmake_minimum_required(VERSION 3.20)
project(StudioWorkbench LANGUAGES CXX)
# Keep all pinned mixed CLI options. Only Studio's --tree-wave entry point
# adds velocity control and moving-face diagnostics.
add_subdirectory("${EON_COUPLING_SOURCE_DIR}" mixed)
set_property(SOURCE "${EON_COUPLING_SOURCE_DIR}/apps/multiscale.cpp"
    TARGET_DIRECTORY eon-multiscale APPEND PROPERTY COMPILE_DEFINITIONS main=eon_mixed_main)
target_sources(eon-multiscale PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/../../native/tree_wave.cpp")
set_target_properties(eon-multiscale PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}")
set(api "${EON_CARDIO0D_SOURCE_DIR}/experimental/transient-api")
add_executable(eon-transient "${api}/main.cpp")
foreach(component IN ITEMS transient-api hybrid-time hybrid dae cvsim21-events cvsim21 heldt-reflex bound-feedback hybrid-feedback)
  target_include_directories(eon-transient PRIVATE "${api}/../${component}/include")
endforeach()
target_link_libraries(eon-transient PRIVATE EON::Cardio0D yaml-cpp)
target_compile_features(eon-transient PRIVATE cxx_std_17)
if(MINGW)
  target_link_options(eon-transient PRIVATE -municode)
endif()
