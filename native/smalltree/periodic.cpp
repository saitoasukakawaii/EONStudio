#include "periodic.hpp"
#include "fft.hpp"
#include <charconv>
#include <fstream>
#include <string>

namespace eon::cardio1d::micro::periodic {

Response solve(const Tree& bed, std::size_t n, double period, double scale) {
    if (!n || n>(1u<<24) || !positive(period) || !positive(scale))
        throw std::invalid_argument("invalid periodic SST grid");
    const auto center=n/2;
    Response response;
    auto& z=response.impedance;
    z.resize(n);
    // Unlike backward-Euler weights, periodic SST samples the imaginary axis.
    // Each worker writes a disjoint conjugate pair. The sole Nyquist bin
    // for even N belongs to the negative half of the exported spectrum.
    studio_frequency_samples(center+1, [&](std::size_t k) {
        const auto value=bed.impedance({0.,fft::tau*k/period})/resistanceSI;
        if (!std::isfinite(value.real()) || !std::isfinite(value.imag()) || value==Complex{})
            throw std::runtime_error("invalid periodic SST impedance");
        if (k) z[center-k]=std::conj(value);
        if (center+k<n) z[center+k]=value;
    });
    fft::Array y(n);
    for (std::size_t j=0; j<n; ++j) y[j]=scale/z[(j+center)%n];
    fft::backward(y);
    response.kernel.reserve(n);
    for (auto v:y) {
        if (!std::isfinite(v.real()) || !std::isfinite(v.imag()))
            throw std::runtime_error("nonfinite periodic SST coefficient");
        response.kernel.push_back(v.real());
    }
    return response;
}

namespace {
// Preserve the diagnostic columns and precision with locale-free, buffered I/O.
void field(std::string& line, double x) {
    char buffer[352];
    auto [end,ec]=std::to_chars(buffer,buffer+sizeof buffer,x,std::chars_format::fixed,16);
    if (ec!=std::errc{}) throw std::runtime_error("SST numeric output failed");
    const auto length=std::size_t(end-buffer);
    line.append(length<26 ? 26-length : 1,' ');
    line.append(buffer,end);
}
} // namespace

void write(const Response& response, double root, double cutoff, double period) {
    const auto n=response.kernel.size();
    if (n!=response.impedance.size() || !n || !positive(period))
        throw std::invalid_argument("inconsistent SST output");
    const auto id=[](double r){return std::to_string(std::int64_t(std::floor(1000.*(100.*r))));};
    const auto suffix=id(root)+"_"+id(cutoff)+"_"+std::to_string(n);
    std::ofstream spectrum, kernel;
    for (auto* out:{&spectrum,&kernel}) out->exceptions(std::ios::failbit|std::ios::badbit);
    spectrum.open("Zhat"+suffix);
    kernel.open("Y_"+suffix);
    std::string line;
    line.reserve(96);
    for (std::size_t j=0; j<n; ++j) {
        const auto z=response.impedance[j];
        line.clear();
        field(line,fft::tau*(double(j)-double(n/2))/period);
        field(line,z.real());
        field(line,z.imag());
        spectrum<<line<<'\n';
        line.clear();
        field(line,response.kernel[j]);
        kernel<<line<<'\n';
    }
    spectrum.close();
    kernel.close();
}
} // namespace eon::cardio1d::micro::periodic
