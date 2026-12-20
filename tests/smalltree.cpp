#include "periodic.hpp"
#include <cmath>
#include <iostream>
#include <stdexcept>
using namespace eon::cardio1d::micro;

static void close(Complex actual, Complex expected, double tolerance=2e-11) {
    if (!(std::abs(actual-expected)<=tolerance*std::max(1.,std::abs(expected))))
        throw std::runtime_error("periodic SST reference mismatch");
}

int main() {
    Geometry g;
    g.root=.0026485; g.cutoff=.0003;
    g.exponent=2.7; g.asymmetry=.4048;
    const auto scale=1.06*981/(10*11.);
    const auto z=periodic::solve(Tree(g),16384,1.1,scale);
    // Frozen checkpoints of the previous CCA run. Negative Nyquist, DC,
    // positive fundamental, conjugate pair and initial kernel samples.
    close(z.impedance.at(0),{7215.469862242889,17.010930843049});
    close(z.impedance.at(8192),4310.515465754333);
    close(z.impedance.at(8193),{4535.791612591033,1222.127067960223});
    close(z.impedance.at(8191),std::conj(z.impedance.at(8193)));
    close(z.kernel.at(0),21.072600778820924);
    close(z.kernel.at(1),-.0892463154911851);
    close(z.kernel.at(7),-.0295074597053142);

    // One bifurcation with an independent, nonzero leaf load. At DC the
    // three tubes reduce to Poiseuille resistance in series and parallel.
    g.root=.001; g.cutoff=.0008; g.leafR=8e8;
    auto resistance=[&](double r){return 8*g.mu*g.lengthRatio/(pi*r*r*r);};
    const auto expected=resistance(g.root)+1./(1./(resistance(.0006)+g.leafR)+1./(resistance(.0007)+g.leafR));
    const Tree tree(g,Tree::Daughters{.6,.7});
    const auto odd=periodic::solve(tree,127,.9,1.);
    close(odd.impedance.at(63),expected/periodic::resistanceSI);
    close(odd.impedance.front(),std::conj(odd.impedance.back()));
    for (double b:{1e-10,1e-3,1.,20.,1e3,1e5,1e7,1e12}) {
        int depth=32+int(10*std::sqrt(std::sqrt(b)));
        Complex ratio{};
        for (int k=depth;k>=3;--k) ratio=Complex(0.,b)/(2.*k+ratio);
        close(studio_imaginary_ratio(b,depth),ratio,2e-12);
    }
    for (double bad:{0.,-1.,1.,1.01}) {
        bool rejected=false;
        try { Tree invalid(g,Tree::Daughters{.6,bad}); }
        catch (const std::invalid_argument&) {rejected=true;}
        if (!rejected) throw std::runtime_error("invalid daughter ratio accepted");
    }
    std::cout<<"Periodic CCA, DC, terminal resistance, ratios and parity passed\n";
}
