# The C++ SmallTree and micro CLI share Cardio1D's compiled dispatchers.
if(CMAKE_CXX_COMPILER_ID MATCHES "GNU|Clang")
    target_compile_options(eon-micro PRIVATE -fno-fast-math -ffp-contract=off)
endif()

# UCRT64 builds already import UCRT math. For an older MSVCRT-based
# MinGW-w64 toolchain, select only stateless double -> double math calls.
# Do not mix the two CRTs for allocation, FILE*, errno, or C++ objects.
option(STUDIO_MICRO_UCRT_MATH "Use Windows UCRT math for legacy MinGW micro builds" OFF)
if(STUDIO_MICRO_UCRT_MATH)
    if(NOT MINGW OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8 OR NOT CMAKE_DLLTOOL)
        message(FATAL_ERROR "STUDIO_MICRO_UCRT_MATH needs MinGW-w64 x64 and dlltool")
    endif()
    set(math_def "${CMAKE_CURRENT_BINARY_DIR}/studio_micro_math.def")
    set(math_lib "${CMAKE_CURRENT_BINARY_DIR}/libstudio_micro_math.a")
    file(WRITE "${math_def}" "LIBRARY api-ms-win-crt-math-l1-1-0.dll\nEXPORTS\nexp\nlog\npow\n")
    # Older dlltool cannot open absolute paths with non-ASCII directory names.
    execute_process(COMMAND "${CMAKE_DLLTOOL}" -d studio_micro_math.def -l libstudio_micro_math.a
                    WORKING_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}" RESULT_VARIABLE status)
    if(NOT status EQUAL 0)
        message(FATAL_ERROR "Cannot generate the UCRT math import library")
    endif()
    target_link_libraries(eon-micro PRIVATE "${math_lib}")
endif()
