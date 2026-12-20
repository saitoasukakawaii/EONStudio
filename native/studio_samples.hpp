#pragma once
#include <algorithm>
#include <complex>
#include <cstddef>
#include <future>
#include <system_error>
#include <thread>
#include <vector>

namespace eon::cardio1d::micro {
// Specialize the same I3/I2 continued fraction for x^2 = i*b. Its real
// denominator is >= 2*k and the validated |x| <= 1e6 keeps squares finite.
inline std::complex<double> studio_imaginary_ratio(double b, int depth) {
    double real=0., imag=0.;
    for (int k=depth; k>=3; --k) {
        const double a=2.*k+real, factor=b/(a*a+imag*imag);
        real=imag*factor;
        imag=a*factor;
    }
    return {real,imag};
}

// The frequency samples are independent and the Tree is immutable. Each
// worker owns k and its conjugate partner. The inverse FFT runs only after
// all frequency samples are available, in the same order for every team size.
template<class Sample>
void studio_frequency_samples(std::size_t count, Sample sample) {
    const unsigned workers = count < 1024 ? 1 :
        std::clamp(std::thread::hardware_concurrency(), 1u, 4u);
    auto chunk = [&](unsigned first) {
        for (std::size_t k = first; k < count; k += workers) sample(k);
    };
    std::vector<std::future<void>> pending;
    for (unsigned first = 1; first < workers; ++first) {
        try {
            pending.emplace_back(std::async(std::launch::async, chunk, first));
        } catch (const std::system_error& e) {
            if (e.code() != std::errc::resource_unavailable_try_again) throw;
            chunk(first);
        }
    }
    chunk(0);
    for (auto& task : pending) task.get();
}
} // namespace eon::cardio1d::micro
