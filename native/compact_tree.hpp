#pragma once
#include "single_history.hpp"
#include <eoncardio1d/StructuredTree.hpp>
#include <array>

// Long runs use an independently checked decaying BE-CQ response. No
// periodic extension of the pressure / flow data enters the convolution.
namespace eon::cardio1d::micro {
inline constexpr std::size_t compactLagLimit=1u<<18;
inline constexpr double pairedTolerance=1.e-9;

template<std::size_t N,class Transfer>
std::array<std::shared_ptr<const SingleKernel>,N>
compactCoefficients(double h,std::size_t steps,double tolerance,bool z,Transfer transfer) {
    if(!positive(h)||!steps||!positive(tolerance)||tolerance>.01)
        throw std::invalid_argument("Invalid compact tree grid or tolerance");
    const auto dc=transfer(Complex{}),first=transfer(Complex{1./h});
    // Keep the three entries of the symmetric two-port admittance on the
    // same grid. Compare each tail with its OWN DC magnitude (av is negative).
    for(std::size_t m=1024;m<=2*compactLagLimit;m*=2){
        std::array<periodic::fft::Array,N> data;
        for(auto& x:data)x.resize(m);
        studio_frequency_samples(m/2+1,[&](std::size_t k){
            const auto sample=transfer((1.-std::polar(1.,-2*pi*k/m))/h);
            for(std::size_t i=0;i<N;++i){
                data[i][k]=sample[i];
                if(k&&k<m/2)data[i][m-k]=std::conj(sample[i]);
            }
        });
        std::array<std::shared_ptr<const SingleKernel>,N> out;
        bool resolved=true;
        for(std::size_t i=0;i<N;++i){
            auto& x=data[i];
            periodic::fft::backward(x);
            const double scale=std::abs(dc[i].real());
            if(!positive(scale))throw std::runtime_error("Invalid compact tree DC response");
            const double check=std::min(1.e-9,tolerance*.125)*scale;
            if(std::abs(x.front().real()/m-first[i].real())>check){resolved=false;break;}
            auto k=std::make_shared<SingleKernel>();
            k->impedance=z;
            k->weights.reserve(m);
            long double far=0.,sum=0.;
            for(std::size_t j=0;j<m;++j){
                const auto a=x[j].real()/m;
                if(!std::isfinite(a))throw std::runtime_error("Nonfinite compact CQ coefficient");
                k->weights.push_back(a);
                if(j>=m/2)far+=std::abs(a);
                sum+=a;
            }
            // Reject wraparound, even if a signed tail cancels at DC.
            if(far>check||std::abs(sum-dc[i].real())>check){resolved=false;break;}
            k->shorten(tolerance,scale);
            if(k->weights.size()>m/2){resolved=false;break;}
            if(k->weights.size()>steps)k->weights.resize(steps);
            out[i]=std::move(k);
        }
        if(resolved)return out;
    }
    throw std::runtime_error("Compact tree kernel did not converge; use a shorter run with full history or a larger stable dt");
}

// Four causal convolutions, three distinct kernels, one shared scratch area.
// Cross terms are symmetric. Bed keeps the largest supported lag window,
// even if the current kernel contains far fewer coefficients.
class PairedHistory {
    std::array<std::shared_ptr<const SingleKernel>,3> kernels;
    SingleHistory aa,av,va,vv;
public:
    PairedHistory(const Tree& tree,double h,std::size_t steps,std::shared_ptr<SingleHistory::Workspace> scratch)
        :kernels(compactCoefficients<3>(h,steps,pairedTolerance,false,[&](Complex s){
            const auto y=tree.paired(s);
            return std::array<Complex,3>{y.aa,y.av,y.vv};
        })),aa(kernels[0],scratch),av(kernels[1],scratch),va(kernels[1],scratch),vv(kernels[2],scratch){}
    Y<double> first() const {
        return {kernels[0]->weights.front(),kernels[1]->weights.front(),kernels[2]->weights.front()};
    }
    std::size_t lags() const {
        return std::max({kernels[0]->weights.size(),kernels[1]->weights.size(),kernels[2]->weights.size()})-1;
    }
    const auto& workspace() const {return aa.workspace();}
    std::pair<double,double> bias() const {return {aa.bias()+av.bias(),va.bias()+vv.bias()};}
    void record(double a,double v){aa.record(a);av.record(v);va.record(a);vv.record(v);}
};
} // namespace eon::cardio1d::micro
