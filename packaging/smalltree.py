"""Install the C++ periodic outlet in a staged, pinned Cardio1D checkout."""
from pathlib import Path
import shutil
import sys
import micro_speed
import step_speed

SOURCE = Path(__file__).resolve().parents[1] / "native" / "smalltree"


def replace(text, start, end, value=""):
    if text.count(start) != 1:
        raise ValueError("Review updated Cardio1D source at " + start)
    i = text.index(start)
    j = text.index(end, i + len(start)) if end else i + len(start)
    return text[:i] + value + text[j:]


def install(one, coupling):
    cmake = one / "CMakeLists.txt"
    config = cmake.read_text(encoding="utf-8")
    config = replace(config, "option(EON_LEGACY_SST ", "if (${CMAKE_SYSTEM_NAME}")
    config = replace(config, "if(EON_LEGACY_SST)", "add_library(eoncardio1d STATIC", """add_subdirectory(SmallTree)
list(APPEND EXTRA_LIBS SmallTree)

""")
    mixed = coupling / "CMakeLists.txt"
    mixed_text = replace(mixed.read_text(encoding="utf-8"), "  enable_language(Fortran)\n", None)

    artery = one / "Artery.cpp"
    source = replace(artery.read_text(encoding="utf-8"), "void Artery::initialSST(", "void Artery::initialSTOutput()",
                     '#include "outlet.inc"\n')
    source = replace(source, "#include <Artery.h>", None, '#include <Artery.h>\n#include "periodic.hpp"')
    node = one / "ArteryNode.cpp"
    nodes = replace(node.read_text(encoding="utf-8"), "    int maxGen = 0;", "    std::vector<int> ArterySTIndex;")
    # No global allocation or unbounded pre-pass to estimate the tree depth.
    nodes = replace(nodes, "            ArterySTIndex.push_back(arteryIndex);",
                    "    for (int j=0;j<ArterySTIndex.size();++j)", """            ArterySTIndex.push_back(arteryIndex);
        }
    }
""")
    ah = one / "include/Artery.h"
    nh = one / "include/ArteryNode.h"
    a = replace(ah.read_text(encoding="utf-8"), "// some value for small structure tree", "/*")
    n = replace(nh.read_text(encoding="utf-8"), 'extern "C"  void impedance_init_driver_', "struct NodeBase")
    i = n.index("inline int getMaxGen(")
    n = n[:i] + n[n.index("\n}", i)+2:]

    micro_speed.install(one)
    for file, text in [(cmake, config), (mixed, mixed_text), (artery, source),
                       (node, nodes), (ah, a), (nh, n)]:
        file.write_text(text, encoding="utf-8")
    folder = one / "SmallTree"
    for name in ("periodic.cpp", "periodic.hpp", "fft.hpp", "outlet.inc"):
        shutil.copyfile(SOURCE / name, folder / name)
    (folder / "CMakeLists.txt").write_text("""add_library(SmallTree STATIC periodic.cpp)
target_compile_features(SmallTree PUBLIC cxx_std_20)
target_include_directories(SmallTree PUBLIC ${CMAKE_CURRENT_SOURCE_DIR} PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/../include)
if(CMAKE_CXX_COMPILER_ID MATCHES "GNU|Clang")
    target_compile_options(SmallTree PRIVATE -fno-fast-math -ffp-contract=off)
endif()
""", encoding="utf-8")
    step_speed.install(one)


if __name__ == "__main__":
    install(*map(Path, sys.argv[1:]))
