#include "fft.hpp"
#include <algorithm>
#include <chrono>
#include <iostream>
#include <stdexcept>

using namespace eon::cardio1d::micro::periodic::fft;

int main() {
    double worst=0;
    for (unsigned n:{1,2,3,4,5,6,7,8,10,15,16,20,25,31,50,64,125,127,250,257,
                     512,625,1000,1024,1250,16000,16001,16384}) {
        Array x(n);
        x[0]=1;
        backward(x);
        for (auto v:x) if (!(std::abs(v-1.)<2e-12)) throw std::runtime_error("DC gain");
        double norm=0;
        for (unsigned j=0;j<n;++j) {
            x[j]={std::sin(.312*j)+.2,std::cos(.743*j)};
            norm+=std::abs(x[j]);
        }
        auto y=x;
        backward(y);
        const unsigned count=n>1024 ? 33 : n;
        for (unsigned bin=0;bin<count;++bin) {
            const unsigned k=bin*(n-1)/std::max(1u,count-1);
            Value expected{}, correction{};
            for (unsigned j=0;j<n;++j) {
                const auto phi=tau*((std::uint64_t(j)*k)%n)/n;
                const auto term=x[j]*std::polar(1.,phi)-correction;
                const auto next=expected+term;
                correction=(next-expected)-term;
                expected=next;
            }
            const double diff=std::abs(y[k]-expected)/std::max(1.,norm);
            if (!(diff<2e-13)) throw std::runtime_error("inverse DFT mismatch, N="+std::to_string(n));
            worst=std::max(diff,worst);
        }
        if (n>=16000) {
            const auto start=std::chrono::steady_clock::now();
            for (int i=0;i<100;++i) {y=x; backward(y);}
            const double ms=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count();
            std::cout<<n<<" inverse FFT including copy: "<<ms/100<<" ms\n";
        }
    }
    std::cout<<"28 FFT sizes verified, worst scaled error: "<<worst<<'\n';
}
