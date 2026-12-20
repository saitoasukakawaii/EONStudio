#pragma once
#include <algorithm>
#include <bit>
#include <cmath>
#include <complex>
#include <cstdint>
#include <numbers>
#include <stdexcept>
#include <vector>

namespace eon::cardio1d::micro::periodic::fft {
using Value = std::complex<double>;
using Array = std::vector<Value>;
constexpr double tau = 2. * std::numbers::pi;

// Finite inputs are checked by the periodic solver. Avoid per-butterfly
// exceptional complex arithmetic.
inline Value multiply(Value a, Value b) {
    return {a.real()*b.real()-a.imag()*b.imag(),a.real()*b.imag()+a.imag()*b.real()};
}

// Build the phase table with O(sqrt(n)) transcendental evaluations. Each
// entry uses at most one product so long transforms do not accumulate drift.
inline Array phases(std::size_t n) {
    Array w(n);
    const auto block = std::size_t(std::sqrt(double(n)));
    for (std::size_t j=0; j<block; ++j) w[j]=std::polar(1., tau*j/n);
    for (std::size_t i=block; i<n; i+=block) {
        const auto base=std::polar(1., tau*i/n);
        for (std::size_t j=0; j<std::min(block,n-i); ++j) w[i+j]=multiply(base,w[j]);
    }
    return w;
}

// Decimate powers of five before the binary butterflies (e.g. 16000 samples).
// All sub-transforms share the original phase table and one output array.
inline void smooth(const Value* in, Value* out, const Array& w, std::size_t stride) {
    const auto n=w.size()/stride;
    if (n%5) {
        for (std::size_t i=0,j=0; i<n; ++i) {
            out[j]=in[i*stride];
            std::size_t b=n/2;
            for (; j&b; b/=2) j^=b;
            j^=b;
        }
        for (std::size_t len=2; len<=n; len*=2) {
            const auto step=w.size()/len;
            for (std::size_t start=0; start<n; start+=len)
                for (std::size_t j=0; j<len/2; ++j) {
                    const auto u=out[start+j], v=multiply(out[start+j+len/2],w[j*step]);
                    out[start+j]=u+v;
                    out[start+j+len/2]=u-v;
                }
        }
        return;
    }
    const auto m=n/5;
    for (std::size_t j=0; j<5; ++j) smooth(in+j*stride,out+j*m,w,stride*5);
    const auto c1=w[w.size()/5].real(), c2=w[2*w.size()/5].real();
    const Value s1{0.,w[w.size()/5].imag()}, s2{0.,w[2*w.size()/5].imag()};
    for (std::size_t j=0; j<m; ++j) {
        const auto x=out[j], b=multiply(out[m+j],w[j*stride]), c=multiply(out[2*m+j],w[2*j*stride]);
        const auto d=multiply(out[3*m+j],w[3*j*stride]), e=multiply(out[4*m+j],w[4*j*stride]);
        const auto t=b+e, u=c+d, v=b-e, z=c-d;
        const auto p=x+c1*t+c2*u, q=x+c2*t+c1*u;
        const auto r=multiply(s1,v)+multiply(s2,z), h=multiply(s2,v)-multiply(s1,z);
        out[j]=x+t+u;
        out[m+j]=p+r; out[4*m+j]=p-r;
        out[2*m+j]=q+h; out[3*m+j]=q-h;
    }
}

// Positive sign and no 1/N factor. Bluestein's convolution handles remaining
// lengths without changing the physical frequency grid.
inline void backward(Array& data) {
    const auto n=data.size();
    if (!n || n>(1u<<24)) throw std::invalid_argument("SST transform size out of range");
    auto reduced=n;
    while (reduced%5==0) reduced/=5;
    if (std::has_single_bit(reduced)) {
        Array result(n);
        smooth(data.data(),result.data(),phases(n),1);
        data.swap(result);
        return;
    }
    const auto m=std::bit_ceil(2*n-1);
    Array a(m), b(m);
    const auto w=phases(m);
    {
        const auto chirp=phases(2*n);
        for (std::size_t j=0; j<n; ++j) {
            const auto c=chirp[(std::uint64_t(j)*j)%(2*n)];
            a[j]=multiply(data[j],c);
            b[j]=std::conj(c);
            if (j) b[m-j]=b[j];
            data[j]=c;
        }
    }
    // B(B(a)*B(b))[m-j]/m is the circular convolution for positive-sign B.
    Array work(m);
    smooth(a.data(),work.data(),w,1);
    smooth(b.data(),a.data(),w,1);
    for (std::size_t j=0; j<m; ++j) b[j]=multiply(work[j],a[j]);
    smooth(b.data(),a.data(),w,1);
    for (std::size_t j=0; j<n; ++j) data[j]=multiply(data[j],a[j ? m-j : 0])/double(m);
}
} // namespace eon::cardio1d::micro::periodic::fft
