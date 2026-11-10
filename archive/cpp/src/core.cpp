#include "core_internal.hpp"
#include <bit>
#include <cstring>
#include <limits>
#include <stdexcept>

#if defined(SEACLEAR_X64)
#if defined(_MSC_VER)
#include <intrin.h>
#else
#include <cpuid.h>
#endif
#endif

namespace seaclear {
namespace {
std::size_t frame_bytes(std::uint32_t width, std::uint32_t height) {
    if (!width || !height || std::size_t(width) > std::numeric_limits<std::size_t>::max() / 4 / height)
        throw std::invalid_argument("Expected nonzero dimensions and a representable BGRA32 buffer.");
    return std::size_t(width) * height * 4;
}

void validate_rotation(int degrees) {
    if (degrees != 0 && degrees != 90 && degrees != 180 && degrees != 270)
        throw std::invalid_argument("Rotation must be 0, 90, 180, or 270 degrees.");
}

bool has_avx2() noexcept {
#if defined(SEACLEAR_X64) && defined(SEACLEAR_HAS_AVX2)
    int cpu[4]{};
#if defined(_MSC_VER)
    __cpuid(cpu, 0);
    if (cpu[0] < 7)
        return false;
    __cpuidex(cpu, 1, 0);
#else
    if (__get_cpuid_max(0, nullptr) < 7)
        return false;
    unsigned a, b, c, d;
    __cpuid_count(1, 0, a, b, c, d);
    cpu[2] = static_cast<int>(c);
#endif
    // Both CPU AVX and OSXSAVE are required before executing XGETBV.
    constexpr int required = (1 << 27) | (1 << 28);
    if ((cpu[2] & required) != required)
        return false;
#if defined(_MSC_VER)
    if ((_xgetbv(0) & 6) != 6)
        return false;
    __cpuidex(cpu, 7, 0);
    return (cpu[1] & (1 << 5)) != 0;
#else
    unsigned low, high;
    __asm__ volatile ("xgetbv" : "=a"(low), "=d"(high) : "c"(0));
    if ((low & 6) != 6)
        return false;
    __cpuid_count(7, 0, a, b, c, d);
    return (b & (1u << 5)) != 0;
#endif
#else
    return false;
#endif
}

Backend resolved_backend(Backend backend) noexcept {
    if (backend != Backend::automatic)
        return backend;
    if (backend_available(Backend::avx2))
        return Backend::avx2;
    if (backend_available(Backend::portable_simd))
        return Backend::portable_simd;
    return Backend::scalar;
}

void scalar_row(const std::uint8_t* src, std::uint8_t* dst, std::size_t pixels,
    const detail::Transform& t, const detail::Tables& lut, std::stop_token token) {
    for (std::size_t i = 0; i < pixels; ++i) {
        if ((i & 1023) == 0)
            check_stop(token);
        detail::scalar_pixel(src + i * 4, dst + i * 4, t, lut);
    }
}

#if defined(SEACLEAR_X64) || defined(SEACLEAR_ARM64)
void portable_row(const std::uint8_t* src, std::uint8_t* dst, std::size_t pixels,
    const detail::Transform& t, const detail::Tables& lut, std::stop_token token) {
    std::size_t i = 0;
    for (; pixels - i >= 2; i += 2) {
        if ((i & 1023) == 0)
            check_stop(token);
        const auto* p = src + i * 4;
        auto* q = dst + i * 4;
        detail::Vec2 r(lut.linear[p[2]], lut.linear[p[6]]);
        detail::Vec2 g(lut.linear[p[1]], lut.linear[p[5]]);
        detail::Vec2 b(lut.linear[p[0]], lut.linear[p[4]]);
        detail::grade(r, g, b, t);
        double red[2], green[2], blue[2];
        detail::finish(r, 0, t).store(red);
        detail::finish(g, 1, t).store(green);
        detail::finish(b, 2, t).store(blue);
        for (std::size_t lane = 0; lane < 2; ++lane) {
            q[lane * 4 + 2] = detail::encode(red[lane], lut);
            q[lane * 4 + 1] = detail::encode(green[lane], lut);
            q[lane * 4 + 0] = detail::encode(blue[lane], lut);
            q[lane * 4 + 3] = p[lane * 4 + 3];
        }
    }
    if (i < pixels)
        detail::scalar_pixel(src + i * 4, dst + i * 4, t, lut);
}
#endif

bool is_neutral(const Settings& s) noexcept {
    return s.strength == 0 && s.warmth == 0 && s.tint == 0 && s.exposure == 0 &&
        s.contrast == 0 && s.saturation == 0 && s.dehaze == 0 &&
        s.gain == std::array<double, 3>{1, 1, 1} &&
        s.luminosity == std::array<double, 3>{} && !s.protect_highlights;
}
}

namespace detail {
namespace {
std::uint8_t encode_reference(double value) noexcept {
    value = std::clamp(value, 0.0, 1.0);
    const double srgb = value <= .0031308 ? value * 12.92 : 1.055 * std::pow(value, 1 / 2.4) - .055;
    const double scaled = srgb * 255;
    int rounded = static_cast<int>(scaled);
    const double fraction = scaled - rounded;
    if (fraction > .5 || (fraction == .5 && (rounded & 1)))
        ++rounded;
    return static_cast<std::uint8_t>(std::clamp(rounded, 0, 255));
}
}

Tables::Tables() {
    for (std::size_t i = 0; i < 256; ++i) {
        const double s = static_cast<double>(i) / 255;
        linear[i] = s <= .04045 ? s / 12.92 : std::pow((s + .055) / 1.055, 2.4);
    }
    for (std::size_t i = 0; i < Tables::threshold_count; ++i) {
        std::uint64_t low = 0, high = std::bit_cast<std::uint64_t>(1.0);
        // Search representable doubles, not an inverse gamma approximation:
        // the transition includes libm rounding and sRGB ties-to-even.
        while (high - low > 1) {
            const auto middle = low + (high - low) / 2;
            if (encode_reference(std::bit_cast<double>(middle)) > i)
                high = middle;
            else
                low = middle;
        }
        thresholds[i] = std::bit_cast<double>(high);
    }
    int result = 0;
    for (std::size_t i = 0; i < Tables::encoding_size; ++i) {
        const double value = static_cast<double>(i) / Tables::encoding_size;
        while (result < 255 && value >= thresholds[result])
            ++result;
        encoding[i] = static_cast<std::uint8_t>(result);
    }
}

const Tables& tables() {
    static const Tables value;
    return value;
}

Transform::Transform(const Settings& s) {
    const double path = s.depth_m * (1 - s.artificial_light) + s.distance_m;
    const double amount = s.strength * (1 - std::exp(-path / 18));
    color_gain[0] = std::exp(amount * 1.45 + s.warmth * .35 + s.tint * .12);
    color_gain[1] = std::exp(amount * (s.water == Water::green ? -.16 : .16) - s.tint * .24);
    color_gain[2] = std::exp(-amount * (s.water == Water::green ? .02 : .13) - s.warmth * .35);
    exposure = std::pow(2, s.exposure);
    contrast = std::pow(2, s.contrast);
    saturation = 1 + s.saturation;
    haze = s.dehaze;
    for (int c = 0; c < 3; ++c) {
        channel[c] = s.gain[c];
        offset[c] = s.luminosity[c];
    }
    protect = s.protect_highlights;
    knee = tables().linear[230];
    range = tables().linear[250] - knee;
}
}

void check_stop(std::stop_token token) {
    if (token.stop_requested())
        throw std::runtime_error("Operation cancelled.");
}

void Settings::validate() const {
    const auto check = [](double value, double minimum, double maximum) {
        if (!std::isfinite(value) || value < minimum || value > maximum)
            throw std::invalid_argument("Correction setting is nonfinite or outside its allowed range.");
    };
    check(depth_m, 0, 60);
    check(distance_m, 0, 15);
    check(strength, 0, 1);
    check(artificial_light, 0, 1);
    check(warmth, -1, 1);
    check(tint, -1, 1);
    check(exposure, -3, 3);
    check(contrast, -1, 1);
    check(saturation, -1, 1);
    check(dehaze, 0, .5);
    for (double value : gain)
        check(value, 0, 2);
    for (double value : luminosity)
        check(value, -1, 1);
    if (water != Water::blue && water != Water::green)
        throw std::invalid_argument("Invalid water type.");
}

Settings Settings::neutral() {
    Settings result;
    result.strength = result.contrast = result.saturation = result.dehaze = 0;
    return result;
}

void Frame::resize(std::uint32_t w, std::uint32_t h) {
    pixels.resize(frame_bytes(w, h));
    width = w;
    height = h;
}

void Frame::validate() const {
    if (pixels.size() != frame_bytes(width, height))
        throw std::invalid_argument("The pixel buffer must contain exactly width * height * 4 bytes.");
    if (!std::isfinite(dpi_x) || !std::isfinite(dpi_y) || dpi_x <= 0 || dpi_y <= 0)
        throw std::invalid_argument("Frame DPI must be positive and finite.");
}

bool backend_available(Backend backend) noexcept {
    switch (backend) {
    case Backend::automatic:
    case Backend::scalar:
        return true;
    case Backend::portable_simd:
#if defined(SEACLEAR_X64) || defined(SEACLEAR_ARM64)
        return true;
#else
        return false;
#endif
    case Backend::avx2: {
        static const bool available = has_avx2();
        return available;
    }
    default:
        return false;
    }
}

std::string_view backend_name(Backend backend) noexcept {
    if (!backend_available(backend))
        return "unavailable";
    switch (resolved_backend(backend)) {
    case Backend::scalar: return "scalar";
    case Backend::avx2: return "AVX2";
    case Backend::portable_simd:
#if defined(SEACLEAR_ARM64)
        return "NEON";
#else
        return "SSE2";
#endif
    default: return "unavailable";
    }
}

void process(std::span<const std::uint8_t> source, std::span<std::uint8_t> destination,
    std::uint32_t width, std::uint32_t height, const Settings& settings, std::stop_token token,
    Backend backend) {
    settings.validate();
    const auto bytes = frame_bytes(width, height);
    if (source.size() != bytes || destination.size() != bytes || !source.data() || !destination.data())
        throw std::invalid_argument("Source and destination must each contain exactly width * height * 4 bytes.");
    const auto src = reinterpret_cast<std::uintptr_t>(source.data());
    const auto dst = reinterpret_cast<std::uintptr_t>(destination.data());
    if ((src <= dst && dst - src < bytes) || (dst < src && src - dst < bytes))
        throw std::invalid_argument("Source and destination must not overlap.");
    if (!backend_available(backend))
        throw std::invalid_argument("The requested processing backend is unavailable.");
    check_stop(token);
    if (is_neutral(settings)) {
        // Bounded chunks keep even the exact-copy path responsive to cancellation.
        constexpr std::size_t chunk = 65536;
        for (std::size_t i = 0; i < bytes;) {
            check_stop(token);
            const auto count = std::min(chunk, bytes - i);
            std::memcpy(destination.data() + i, source.data() + i, count);
            i += count;
        }
        check_stop(token);
        return;
    }
    const detail::Transform transform(settings);
    const auto& lut = detail::tables();
    detail::RowProcessor row = scalar_row;
    switch (resolved_backend(backend)) {
#if defined(SEACLEAR_X64) && defined(SEACLEAR_HAS_AVX2)
    case Backend::avx2: row = detail::avx2_row; break;
#endif
#if defined(SEACLEAR_X64) || defined(SEACLEAR_ARM64)
    case Backend::portable_simd: row = portable_row; break;
#endif
    default: break;
    }
    const auto stride = std::size_t(width) * 4;
    for (std::uint32_t y = 0; y < height; ++y) {
        check_stop(token);
        row(source.data() + y * stride, destination.data() + y * stride, width, transform, lut, token);
    }
    check_stop(token);
}

Frame correct(const Frame& source, const Settings& settings, std::stop_token token, Backend backend) {
    source.validate();
    settings.validate();
    check_stop(token);
    Frame result;
    result.dpi_x = source.dpi_x;
    result.dpi_y = source.dpi_y;
    result.resize(source.width, source.height);
    process(source.pixels, result.pixels, source.width, source.height, settings, token, backend);
    return result;
}

Settings auto_fit_rgb(const Frame& source, const Settings& settings, std::stop_token token) {
    source.validate();
    settings.validate();
    check_stop(token);
    const auto& lut = detail::tables();
    const detail::Transform transform(settings);
    std::array<double, 3> peak{};
    std::uint64_t visible = 0;
    for (std::size_t i = 0; i < source.pixels.size(); i += 4) {
        if ((i & 4095) == 0)
            check_stop(token);
        if (!source.pixels[i + 3])
            continue;
        ++visible;
        double r, g, b;
        detail::graded_pixel(source.pixels.data() + i, r, g, b, transform, lut);
        peak[0] = std::max(peak[0], r);
        peak[1] = std::max(peak[1], g);
        peak[2] = std::max(peak[2], b);
    }
    check_stop(token);
    if (!visible)
        return settings;
    constexpr int bin_count = 2048;
    std::array<std::array<std::uint64_t, bin_count>, 3> bins{};
    for (std::size_t i = 0; i < source.pixels.size(); i += 4) {
        if ((i & 4095) == 0)
            check_stop(token);
        if (!source.pixels[i + 3])
            continue;
        std::array<double, 3> color;
        detail::graded_pixel(source.pixels.data() + i, color[0], color[1], color[2], transform, lut);
        for (int c = 0; c < 3; ++c) {
            const int bin = peak[c] > 0
                ? std::clamp(static_cast<int>(color[c] / peak[c] * (bin_count - 1)), 0, bin_count - 1) : 0;
            ++bins[c][bin];
        }
    }
    std::array<double, 3> highlight{}, maximum_scale{};
    double target = transform.knee + transform.range * (lut.linear[242] - transform.knee) /
        (lut.linear[250] - lut.linear[242]);
    const double peak_ceiling = target;
    for (int c = 0; c < 3; ++c) {
        auto remaining = static_cast<std::uint64_t>(std::ceil(static_cast<double>(visible) * .995));
        double percentile = peak[c];
        for (int i = 0; i < bin_count; ++i) {
            if (remaining <= bins[c][i]) {
                percentile = peak[c] * std::min(i + 1, bin_count - 1) / (bin_count - 1);
                break;
            }
            remaining -= bins[c][i];
        }
        highlight[c] = percentile * settings.gain[c] + settings.luminosity[c];
        const double channel_peak = peak[c] * settings.gain[c] + settings.luminosity[c];
        if (highlight[c] <= 0)
            highlight[c] = std::max(0.0, channel_peak);
        maximum_scale[c] = std::numeric_limits<double>::max();
        if (settings.gain[c] > 0)
            maximum_scale[c] = std::min(maximum_scale[c], 2 / settings.gain[c]);
        if (settings.luminosity[c] != 0)
            maximum_scale[c] = std::min(maximum_scale[c], 1 / std::abs(settings.luminosity[c]));
        if (highlight[c] > 0) {
            target = std::min(target, highlight[c] * maximum_scale[c]);
            target = std::min(target, peak_ceiling * (highlight[c] / channel_peak));
        }
    }
    check_stop(token);
    if (highlight[0] <= 0 && highlight[1] <= 0 && highlight[2] <= 0)
        return settings;
    Settings result = settings;
    for (int c = 0; c < 3; ++c) {
        if (highlight[c] <= 0)
            continue;
        const double scale = std::min(target / highlight[c], maximum_scale[c]);
        result.gain[c] = std::clamp(settings.gain[c] * scale, 0.0, 2.0);
        result.luminosity[c] = std::clamp(settings.luminosity[c] * scale, -1.0, 1.0);
    }
    result.protect_highlights = true;
    return result;
}

Frame rotate(const Frame& source, int degrees, std::stop_token token) {
    source.validate();
    validate_rotation(degrees);
    check_stop(token);
    Frame result;
    const bool sideways = degrees == 90 || degrees == 270;
    result.dpi_x = sideways ? source.dpi_y : source.dpi_x;
    result.dpi_y = sideways ? source.dpi_x : source.dpi_y;
    result.resize(sideways ? source.height : source.width, sideways ? source.width : source.height);
    for (std::uint32_t y = 0; y < source.height; ++y) {
        check_stop(token);
        for (std::uint32_t x = 0; x < source.width; ++x) {
            if ((x & 1023) == 0)
                check_stop(token);
            std::uint32_t dx = x, dy = y;
            switch (degrees) {
            case 90: dx = source.height - 1 - y; dy = x; break;
            case 180: dx = source.width - 1 - x; dy = source.height - 1 - y; break;
            case 270: dx = y; dy = source.width - 1 - x; break;
            default: break;
            }
            const auto src = (std::size_t(y) * source.width + x) * 4;
            const auto dst = (std::size_t(dy) * result.width + dx) * 4;
            std::memcpy(result.pixels.data() + dst, source.pixels.data() + src, 4);
        }
    }
    check_stop(token);
    return result;
}

void calculate_scopes(const Frame& source, Scopes& result, int rotation, bool parade, std::stop_token token) {
    source.validate();
    validate_rotation(rotation);
    check_stop(token);
    result.histogram = {};
    result.parade.fill(0);
    result.samples = 0;
    const auto oriented_width = rotation % 180 == 0 ? source.width : source.height;
    for (std::uint32_t y = 0; y < source.height; ++y) {
        check_stop(token);
        for (std::uint32_t x = 0; x < source.width; ++x) {
            if ((x & 1023) == 0)
                check_stop(token);
            const auto i = (std::size_t(y) * source.width + x) * 4;
            if (!source.pixels[i + 3])
                continue;
            ++result.samples;
            std::uint32_t oriented_x = x;
            switch (rotation) {
            case 90: oriented_x = source.height - 1 - y; break;
            case 180: oriented_x = source.width - 1 - x; break;
            case 270: oriented_x = y; break;
            default: break;
            }
            const auto column = static_cast<std::size_t>(std::uint64_t(oriented_x) * Scopes::columns / oriented_width);
            for (std::size_t c = 0; c < 3; ++c) {
                const auto level = source.pixels[i + 2 - c];
                ++result.histogram[c][level];
                if (parade) {
                    auto& bin = result.parade[(c * Scopes::columns + column) * 256 + level];
                    // The public parade uses uint32; saturation avoids wraparound
                    // for exceptionally tall frames while histograms remain exact.
                    if (bin != std::numeric_limits<std::uint32_t>::max())
                        ++bin;
                }
            }
        }
    }
    check_stop(token);
}
}
