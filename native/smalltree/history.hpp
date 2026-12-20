#pragma once
#include <array>
#include <cstddef>

namespace eon::studio {

// One pressure ring per outlet. The slot about to be overwritten (lag 0)
// is excluded. Interleave independent outlets to hide multiply/add latency
// without reassociating any of the sums or copying the pressure rings.
struct HistoryView {
    const double* pressure;
    const double* kernel;
};

template<std::size_t N>
inline std::array<double, N> historyDot(const HistoryView* inputs, int length, int slot) {
    std::array<double, N> sum{};
    auto range = [&](int first, int last, int origin) {
        for (int m=first; m<last; ++m)
            for (std::size_t j=0; j<N; ++j)
                sum[j] += inputs[j].pressure[origin-m] * inputs[j].kernel[m];
    };
    range(1, slot+1, slot);
    range(slot+1, length, length+slot);
    return sum;
}
} // namespace eon::studio
