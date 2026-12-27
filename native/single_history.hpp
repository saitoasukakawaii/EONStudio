#pragma once
#include "smalltree/fft.hpp"
#include <memory>

// Fixed-step single-ended convolution. The implicit coefficient is handled
// by the port solve. Only accepted pressure or flow deviations enter history.
namespace eon::cardio1d::micro {
struct SingleKernel {
    bool impedance;
    std::vector<double> weights;
    double omitted = 0.;
    // Given a bounded input X, the discarded history contributes at most
    // max|X| * omitted * |DC gain| in the output units of this convolution.
    void shorten(double tolerance, double gain) {
        if (!(tolerance>=0. && tolerance<=.01 && std::isfinite(gain) && gain>0.))
            throw std::invalid_argument("Invalid single-tree tail tolerance or DC gain");
        if (!tolerance) return;
        long double tail=0.;
        while (weights.size()>1) {
            const auto next=tail+std::abs(weights.back());
            if (next>tolerance*gain) break;
            tail=next;
            weights.pop_back();
        }
        omitted=double(tail/gain);
        weights.shrink_to_fit();
    }
};
class SingleHistory {
    static constexpr std::size_t block = 64;
    using Array = periodic::fft::Array;
    std::shared_ptr<const SingleKernel> kernel;
    std::vector<double> past, future;
    std::size_t mask;
public:
    // The Network commits beds serially. Reuse transform buffers only within
    // this network. Each outlet retains its own input and accumulated bias.
    struct Workspace {
        const std::size_t steps;
        std::vector<Array> phases;
        Array in, data, filter;
        explicit Workspace(std::size_t size): steps(size) {}
        void reserve(std::size_t size) {
            for (std::size_t b=block<<phases.size(); b<=size; b*=2)
                phases.push_back(periodic::fft::phases(2*b));
            if (!phases.empty()) {
                const auto n = phases.back().size();
                in.resize(n); data.resize(n); filter.resize(n);
            }
        }
    };
private:
    std::shared_ptr<Workspace> work;
    std::size_t count = 0;

    // At the midpoint of each aligned interval of length 2*b, propagate the
    // completed left half to the right half once. Only the upper b outputs
    // of the cyclic convolution are used, so none wrap around in time.
    void propagate(std::size_t b) {
        const auto& w=kernel->weights;
        const auto n = b*2;
        auto& in=work->in;
        auto& data=work->data;
        auto& filter=work->filter;
        const auto& twiddle = work->phases[std::countr_zero(b/block)];
        std::fill_n(in.begin(), n, 0.);
        std::copy_n(past.begin()+((count-b)&mask), b, in.begin());
        periodic::fft::smooth(in.data(), data.data(), twiddle, 1);
        const auto size = std::min(n, w.size());
        in[0]=0.;
        std::copy_n(w.begin()+1, size-1, in.begin()+1);
        std::fill(in.begin()+size, in.begin()+n, 0.);
        periodic::fft::smooth(in.data(), filter.data(), twiddle, 1);
        for (std::size_t i=0; i<n; ++i)
            in[i] = std::conj(periodic::fft::multiply(data[i], filter[i]));
        periodic::fft::smooth(in.data(), data.data(), twiddle, 1);
        for (std::size_t j=0; j<std::min(b, work->steps-count); ++j)
            future[(count+j)&mask] += data[b+j].real()/n;
    }
public:
    SingleHistory(std::shared_ptr<const SingleKernel> k, std::shared_ptr<Workspace> scratch)
        : kernel(std::move(k)), work(std::move(scratch)) {
        if (!kernel || !work || kernel->weights.empty() || kernel->weights.size()>work->steps)
            throw std::invalid_argument("Invalid single-tree kernel or workspace");
        const auto longest=std::bit_floor(work->steps-1);
        // At a large aligned midpoint only the last window can affect the
        // following window. A power of two keeps each FFT input contiguous.
        const auto window=std::min(longest,std::max(block,std::bit_ceil(kernel->weights.size()-1)));
        const auto size=work->steps<=block ? work->steps : window;
        mask=std::bit_ceil(size)-1;
        past.resize(size);
        future.resize(size);
        if (window>=block && work->steps>block) work->reserve(window);
    }
    const SingleKernel& coefficients() const {return *kernel;}
    const std::shared_ptr<Workspace>& workspace() const {return work;}
    double bias() const {
        if (count>=work->steps) throw std::out_of_range("increase microcirculation.steps");
        const auto& w=kernel->weights;
        double result = future[count&mask];
        for (std::size_t i=1; i<=std::min(count%block,w.size()-1); ++i)
            result+=w[i]*past[(count-i)&mask];
        return result;
    }
    void record(double deviation) {
        if (count>=work->steps) throw std::out_of_range("increase microcirculation.steps");
        future[count&mask]=0.;
        past[count&mask]=deviation;
        ++count;
        if (count%block==0 && count<work->steps && kernel->weights.size()>1)
            propagate(std::min(mask+1,count & (std::size_t(0)-count)));
    }
    static std::size_t storageBytes(std::size_t steps, std::size_t beds) {
        // Three scalar arrays and three complex work arrays plus twiddles.
        const auto n=steps<=block ? 0 : 2*std::bit_floor(steps-1);
        return 3*beds*steps*sizeof(double)+5*n*sizeof(Array::value_type);
    }
};
} // namespace eon::cardio1d::micro
