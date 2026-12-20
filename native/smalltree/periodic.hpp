#pragma once
#include <eoncardio1d/StructuredTree.hpp>
#include <cstddef>

namespace eon::cardio1d::micro::periodic {

// 1 dyn s/cm^5 = 10^5 Pa s/m^3.
inline constexpr double resistanceSI = 1e5;
struct Response {
    std::vector<Complex> impedance; // physical CGS, DC at floor(N/2)
    std::vector<double> kernel;     // time-domain coefficients for solveOutletSST
};

Response solve(const Tree& bed, std::size_t n, double period, double scale);
void write(const Response& response, double root, double cutoff, double period);

} // namespace eon::cardio1d::micro::periodic
