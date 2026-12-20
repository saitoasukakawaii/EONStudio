"""Apply Studio's independent frequency sampling to the pinned 1D checkout."""
from hashlib import sha256
from pathlib import Path
import shutil
import sys


def install(one):
    folder = one / "include" / "eoncardio1d"
    header = folder / "StructuredTree.hpp"
    text = header.read_text(encoding="utf-8")
    if sha256(text.encode()).hexdigest() != "8b8ac4ed3edd232dd35c5a353e7fa21dd45574ffd5c5e8d7fde2842dbc910a3e":
        raise ValueError("Review Studio's frequency sampling against a clean pinned StructuredTree.hpp")
    text = text.replace("#pragma once", '#pragma once\n#include "studio_samples.hpp"\n#include <optional>')
    # Both the periodic and transient solvers share this validated Tree.
    # Periodic inputs may give two independent daughter ratios directly.
    text = text.replace("explicit Tree(Geometry geometry):g(geometry) {", """struct Daughters { double left, right; };
    explicit Tree(Geometry geometry, std::optional<Daughters> ratios=std::nullopt):g(geometry) {""")
    text = text.replace("build(0,0,a,a*std::sqrt(g.asymmetry),index);", """const auto d=ratios.value_or(Daughters{a,a*std::sqrt(g.asymmetry)});
        if(!positive(d.left)||!positive(d.right)||d.left>=1.||d.right>=1.)
            throw std::invalid_argument("daughter ratios must be between zero and one");
        build(0,0,d.left,d.right,index);""")
    text = text.replace("for(int k=32+int(10*std::sqrt(x));k>=3;--k) ratio=x2/(2.*k+ratio);",
                        """const int depth=32+int(10*std::sqrt(x));
        if (x2.real()==0.) ratio=studio_imaginary_ratio(x2.imag(),depth);
        else for(int k=depth;k>=3;--k) ratio=x2/(2.*k+ratio);""")
    text = text.replace("for(std::size_t k=0;k<=m/2;++k) {",
                        "studio_frequency_samples(m/2+1,[&](std::size_t k) {")
    text = text.replace("    }\n    for(auto& x:data) {", "    });\n    for(auto& x:data) {")
    shutil.copyfile(Path(__file__).resolve().parents[1] / "native/studio_samples.hpp",
                    folder / "studio_samples.hpp")
    header.write_text(text, encoding="utf-8")


if __name__ == "__main__":
    install(Path(sys.argv[1]))
