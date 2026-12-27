#include "../native/single_kernel.hpp"
#include <iostream>
#include <iomanip>

using namespace eon::cardio1d::micro;
int main() try {
    Geometry geometry;
    geometry.cutoff=3.e-4;
    const double h=.0004;
    const std::size_t n=4096;
    auto scratch=std::make_shared<SingleHistory::Workspace>(n);
    double worst=0.,worstSingle=0.;
    for(double radius:{1.,.97,1.03}){
        Tree tree(geometry,std::nullopt,radius);
        const auto direct=weights(tree,true,h,n);
        PairedHistory fast(tree,h,n,scratch);
        const auto first=fast.first();
        const auto gain=tree.paired(0.).aa.real();
        worst=std::max({worst,std::abs(first.aa-direct.front().aa)/gain,std::abs(first.av-direct.front().av)/gain,
                        std::abs(first.vv-direct.front().vv)/gain});
        std::vector<double> a(n),v(n);
        for(std::size_t i=0;i<n;++i){
            a[i]=std::sin(.021*i)+.04*std::cos(.7*i);
            v[i]=std::cos(.013*i)+.14*std::sin(.9*i);
            const auto [qa,qv]=fast.bias();
            // The reference includes both cross terms and every single lag.
            double expectedA=0.,expectedV=0.;
            for(std::size_t j=1;j<=i;++j){
                expectedA+=direct[j].aa*a[i-j]+direct[j].av*v[i-j];
                expectedV+=direct[j].av*a[i-j]+direct[j].vv*v[i-j];
            }
            worst=std::max({worst,std::abs(qa-expectedA)/gain,std::abs(qv-expectedV)/gain});
            fast.record(a[i],v[i]);
        }
        for(bool z:{false,true}){
            const auto ref=singleKernel(tree,h,n,z,0.);
            const auto compact=singleKernel(tree,h,n,z,1.e-6,true);
            const auto dc=tree.impedance(0.).real();
            double l1=0.;
            for(std::size_t j=0;j<n;++j)
                l1+=std::abs(ref->weights[j]-(j<compact->weights.size()?compact->weights[j]:0.));
            worstSingle=std::max(worstSingle,l1/(z?dc:1./dc));
        }
    }
    std::cout<<std::setprecision(9)<<"Paired maximum absolute bias error / DC gain: "<<worst
             <<"\nSingle maximum kernel L1 difference / DC gain: "<<worstSingle<<'\n';
    if(!(worst<5.e-9&&worstSingle<1.01e-6))return 1;
    return 0;
} catch(const std::exception& e){
    std::cerr<<e.what()<<'\n';
    return 2;
}
