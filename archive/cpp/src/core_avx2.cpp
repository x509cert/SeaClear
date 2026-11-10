#include "core_internal.hpp"

#if defined(SEACLEAR_X64)
#include <immintrin.h>

namespace seaclear::detail {
namespace {
struct Vec4 {
    __m256d v;
    explicit Vec4(double x) noexcept : v(_mm256_set1_pd(x)) {}
    explicit Vec4(__m256d x) noexcept : v(x) {}
    Vec4(double a, double b, double c, double d) noexcept : v(_mm256_set_pd(d, c, b, a)) {}
    void store(double* p) const noexcept { _mm256_storeu_pd(p, v); }
    friend Vec4 operator+(Vec4 a, Vec4 b) noexcept { return Vec4(_mm256_add_pd(a.v, b.v)); }
    friend Vec4 operator-(Vec4 a, Vec4 b) noexcept { return Vec4(_mm256_sub_pd(a.v, b.v)); }
    friend Vec4 operator*(Vec4 a, Vec4 b) noexcept { return Vec4(_mm256_mul_pd(a.v, b.v)); }
    friend Vec4 operator/(Vec4 a, Vec4 b) noexcept { return Vec4(_mm256_div_pd(a.v, b.v)); }
    friend Vec4 max_zero(Vec4 x) noexcept { return Vec4(_mm256_max_pd(_mm256_setzero_pd(), x.v)); }
    friend Vec4 select_greater(Vec4 a, Vec4 b, Vec4 yes, Vec4 no) noexcept {
        return Vec4(_mm256_blendv_pd(no.v, yes.v, _mm256_cmp_pd(a.v, b.v, _CMP_GT_OQ)));
    }
};
}

void avx2_row(const std::uint8_t* src, std::uint8_t* dst, std::size_t pixels,
    const Transform& t, const Tables& lut, std::stop_token token) {
    std::size_t i = 0;
    for (; pixels - i >= 4; i += 4) {
        if ((i & 1023) == 0)
            check_stop(token);
        const auto* p = src + i * 4;
        auto* q = dst + i * 4;
        Vec4 r(lut.linear[p[2]], lut.linear[p[6]], lut.linear[p[10]], lut.linear[p[14]]);
        Vec4 g(lut.linear[p[1]], lut.linear[p[5]], lut.linear[p[9]], lut.linear[p[13]]);
        Vec4 b(lut.linear[p[0]], lut.linear[p[4]], lut.linear[p[8]], lut.linear[p[12]]);
        grade(r, g, b, t);
        double red[4], green[4], blue[4];
        finish(r, 0, t).store(red);
        finish(g, 1, t).store(green);
        finish(b, 2, t).store(blue);
        for (std::size_t lane = 0; lane < 4; ++lane) {
            q[lane * 4 + 2] = encode(red[lane], lut);
            q[lane * 4 + 1] = encode(green[lane], lut);
            q[lane * 4 + 0] = encode(blue[lane], lut);
            q[lane * 4 + 3] = p[lane * 4 + 3];
        }
    }
    _mm256_zeroupper();
    for (; i < pixels; ++i)
        scalar_pixel(src + i * 4, dst + i * 4, t, lut);
    check_stop(token);
}
}
#endif
