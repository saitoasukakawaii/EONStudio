#pragma once
#include "compact_tree.hpp"

namespace eon::cardio1d::micro {
// Backward Euler CQ. The positive-sign FFT needs clockwise samples.
// Invert the transfer function before transformation, never the time weights.
inline std::shared_ptr<const SingleKernel> singleKernel(const Tree& tree,double h,
        std::size_t steps,bool impedance,double tolerance,bool compact=false) {
    if (!positive(h) || !steps || steps>(1u<<24))
        throw std::invalid_argument("Invalid single-tree grid");
    if(compact&&tolerance>0.){
        return compactCoefficients<1>(h,steps,tolerance,impedance,[&](Complex s){
            const auto z=tree.impedance(s);
            return std::array<Complex,1>{impedance?z:1./z};
        })[0];
    }
    // Retain the full physical horizon even in adaptive mode. Threefold
    // padding bounds radial amplification by 1e4 (r^m=1e-12); keep the
    // reference grid for full history and stricter tolerances.
    const auto m=std::bit_ceil((tolerance>=1.e-6 ? 3 : 4)*steps);
    const double r=std::pow(1.e-12,1./m);
    periodic::fft::Array samples(m);
    studio_frequency_samples(m/2+1,[&](std::size_t k) {
        const auto z=tree.impedance((1.-std::polar(r,-2*pi*k/m))/h);
        samples[k]=impedance ? z : 1./z;
        if (k && k<m/2) samples[m-k]=std::conj(samples[k]);
    });
    periodic::fft::backward(samples);
    auto result=std::make_shared<SingleKernel>();
    result->impedance=impedance;
    auto& w=result->weights;
    w.resize(steps);
    for (std::size_t j=0;j<steps;++j) {
        w[j]=samples[j].real()/(m*std::pow(r,double(j)));
        if (!std::isfinite(w[j])) throw std::runtime_error("Nonfinite single-tree CQ coefficient");
    }
    const double dc=tree.impedance(0.).real();
    result->shorten(tolerance,impedance ? dc : 1./dc);
    return result;
}
} // namespace eon::cardio1d::micro
