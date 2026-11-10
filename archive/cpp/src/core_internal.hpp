#pragma once

#include "seaclear/core.hpp"
#include <algorithm>
#include <cmath>
#include <cstddef>

#if defined(_M_X64) || defined(__x86_64__)
#define SEACLEAR_X64 1
#include <emmintrin.h>
#elif defined(_M_ARM64) || defined(__aarch64__)
#define SEACLEAR_ARM64 1
#if defined(_MSC_VER)
#include <arm64_neon.h>
#else
#include <arm_neon.h>
#endif
#endif

namespace seaclear::detail {
struct Tables {
    static constexpr std::size_t threshold_count = 255, encoding_size = 4096;
    // Raw arrays in data used by the AVX TU avoid shared std::array accessor
    // COMDATs compiled with different instruction-set flags in debug builds.
    double linear[256]{};
    double thresholds[threshold_count]{};
    std::uint8_t encoding[encoding_size]{};
    Tables();
};
const Tables& tables();

// Keep the encoder local and visible in each TU: the isolated, non-LTCG AVX2
// loop otherwise needs three out-of-line baseline calls for every pixel.
static inline std::uint8_t encode(double value, const Tables& lut) noexcept {
    if (!(value > 0))
        return 0;
    if (value >= 1)
        return 255;
    const int result = lut.encoding[static_cast<std::size_t>(value * Tables::encoding_size)];
    return static_cast<std::uint8_t>(result < 255 && value >= lut.thresholds[result] ? result + 1 : result);
}

struct Transform {
    double color_gain[3]{}, channel[3]{}, offset[3]{};
    double exposure{}, contrast{}, saturation{}, haze{}, knee{}, range{};
    bool protect{};
    explicit Transform(const Settings&);
};

// Internal linkage is important: an AVX-compiled COMDAT must never replace a
// baseline helper during linking (including unoptimized/debug builds).
static inline double max_zero(double v) noexcept { return v > 0 ? v : 0; }
static inline double select_greater(double a, double b, double yes, double no) noexcept {
    return a > b ? yes : no;
}

#if defined(SEACLEAR_X64) || defined(SEACLEAR_ARM64)
// Two independent pixels, never interleaved channel arithmetic. Keeping the same
// expression tree as the scalar path also keeps byte transitions deterministic.
struct Vec2 {
#if defined(SEACLEAR_X64)
    __m128d v;
    explicit Vec2(double x) noexcept : v(_mm_set1_pd(x)) {}
    explicit Vec2(__m128d x) noexcept : v(x) {}
    Vec2(double a, double b) noexcept : v(_mm_set_pd(b, a)) {}
    void store(double* p) const noexcept { _mm_storeu_pd(p, v); }
    friend Vec2 operator+(Vec2 a, Vec2 b) noexcept { return Vec2(_mm_add_pd(a.v, b.v)); }
    friend Vec2 operator-(Vec2 a, Vec2 b) noexcept { return Vec2(_mm_sub_pd(a.v, b.v)); }
    friend Vec2 operator*(Vec2 a, Vec2 b) noexcept { return Vec2(_mm_mul_pd(a.v, b.v)); }
    friend Vec2 operator/(Vec2 a, Vec2 b) noexcept { return Vec2(_mm_div_pd(a.v, b.v)); }
    friend Vec2 max_zero(Vec2 x) noexcept { return Vec2(_mm_max_pd(_mm_setzero_pd(), x.v)); }
    friend Vec2 select_greater(Vec2 a, Vec2 b, Vec2 yes, Vec2 no) noexcept {
        const auto mask = _mm_cmpgt_pd(a.v, b.v);
        return Vec2(_mm_or_pd(_mm_and_pd(mask, yes.v), _mm_andnot_pd(mask, no.v)));
    }
#else
    float64x2_t v;
    explicit Vec2(double x) noexcept : v(vdupq_n_f64(x)) {}
    explicit Vec2(float64x2_t x) noexcept : v(x) {}
    Vec2(double a, double b) noexcept : v(vdupq_n_f64(a)) { v = vsetq_lane_f64(b, v, 1); }
    void store(double* p) const noexcept { vst1q_f64(p, v); }
    friend Vec2 operator+(Vec2 a, Vec2 b) noexcept { return Vec2(vaddq_f64(a.v, b.v)); }
    friend Vec2 operator-(Vec2 a, Vec2 b) noexcept { return Vec2(vsubq_f64(a.v, b.v)); }
    friend Vec2 operator*(Vec2 a, Vec2 b) noexcept { return Vec2(vmulq_f64(a.v, b.v)); }
    friend Vec2 operator/(Vec2 a, Vec2 b) noexcept { return Vec2(vdivq_f64(a.v, b.v)); }
    friend Vec2 max_zero(Vec2 x) noexcept { return Vec2(vmaxq_f64(vdupq_n_f64(0), x.v)); }
    friend Vec2 select_greater(Vec2 a, Vec2 b, Vec2 yes, Vec2 no) noexcept {
        return Vec2(vbslq_f64(vcgtq_f64(a.v, b.v), yes.v, no.v));
    }
#endif
};
#endif

template<class V> static V luma(V r, V g, V b) noexcept {
    return V(.2126) * r + V(.7152) * g + V(.0722) * b;
}

template<class V> static void grade(V& r, V& g, V& b, const Transform& t) noexcept {
    const V original = luma(r, g, b);
    r = r * V(t.color_gain[0]);
    g = g * V(t.color_gain[1]);
    b = b * V(t.color_gain[2]);
    const V changed = luma(r, g, b);
    const V denominator = select_greater(changed, V(0), changed, V(1));
    const V normalization = select_greater(changed, V(0), original / denominator, V(1));
    r = max_zero((r * normalization - V(t.haze * .07)) / V(1 - t.haze));
    g = max_zero((g * normalization - V(t.haze * .18)) / V(1 - t.haze));
    b = max_zero((b * normalization - V(t.haze * .22)) / V(1 - t.haze));
    const V y = luma(r, g, b);
    r = max_zero(((y + (r - y) * V(t.saturation)) * V(t.exposure) - V(.18)) * V(t.contrast) + V(.18));
    g = max_zero(((y + (g - y) * V(t.saturation)) * V(t.exposure) - V(.18)) * V(t.contrast) + V(.18));
    b = max_zero(((y + (b - y) * V(t.saturation)) * V(t.exposure) - V(.18)) * V(t.contrast) + V(.18));
}

template<class V> static V finish(V value, int channel, const Transform& t) noexcept {
    value = value * V(t.channel[channel]) + V(t.offset[channel]);
    if (!t.protect)
        return value;
    const V excess = max_zero(value - V(t.knee));
    return select_greater(value, V(t.knee),
        V(t.knee) + V(t.range) * (excess / (V(t.range) + excess)), value);
}

static inline void graded_pixel(const std::uint8_t* src, double& r, double& g, double& b,
    const Transform& t, const Tables& lut) noexcept {
    r = lut.linear[src[2]];
    g = lut.linear[src[1]];
    b = lut.linear[src[0]];
    grade(r, g, b, t);
}

static inline void scalar_pixel(const std::uint8_t* src, std::uint8_t* dst,
    const Transform& t, const Tables& lut) noexcept {
    double r, g, b;
    graded_pixel(src, r, g, b, t, lut);
    dst[2] = encode(finish(r, 0, t), lut);
    dst[1] = encode(finish(g, 1, t), lut);
    dst[0] = encode(finish(b, 2, t), lut);
    dst[3] = src[3];
}

using RowProcessor = void (*)(const std::uint8_t*, std::uint8_t*, std::size_t,
    const Transform&, const Tables&, std::stop_token);

#if defined(SEACLEAR_X64) && defined(SEACLEAR_HAS_AVX2)
// The only entry into the AVX2 translation unit; callers must check OS YMM state.
void avx2_row(const std::uint8_t*, std::uint8_t*, std::size_t,
    const Transform&, const Tables&, std::stop_token);
#endif
}
