#include "seaclear/core.hpp"
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <cstdio>
#include <limits>
#include <memory>
#include <numeric>
#include <stdexcept>
#include <string>

namespace {
using namespace seaclear;

void expect(bool condition, const char* message) {
    if (!condition)
        throw std::runtime_error(std::string("Core test: ") + message);
}

template<class Exception = std::exception, class F> void expect_throw(F&& action, const char* message) {
    bool caught = false;
    try {
        action();
    } catch (const Exception&) {
        caught = true;
    }
    expect(caught, message);
}

Frame patterned(std::uint32_t width, std::uint32_t height) {
    Frame result;
    result.resize(width, height);
    std::uint32_t state = 0x178b43a9;
    for (auto& byte : result.pixels) {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        byte = static_cast<std::uint8_t>(state);
    }
    return result;
}

Frame solid(std::uint32_t count, std::array<std::uint8_t, 4> bgra) {
    Frame result;
    result.resize(count, 1);
    for (std::size_t i = 0; i < result.pixels.size(); i += 4)
        std::copy(bgra.begin(), bgra.end(), result.pixels.begin() + i);
    return result;
}

double linear(std::uint8_t byte) {
    const double s = byte / 255.0;
    return s <= .04045 ? s / 12.92 : std::pow((s + .055) / 1.055, 2.4);
}

std::uint8_t reference_encode(double value) {
    value = std::clamp(value, 0.0, 1.0);
    const double srgb = value <= .0031308 ? value * 12.92 : 1.055 * std::pow(value, 1 / 2.4) - .055;
    const double scaled = srgb * 255;
    const double low = std::floor(scaled);
    const double fraction = scaled - low;
    const int rounded = static_cast<int>(low) +
        ((fraction > .5 || (fraction == .5 && (static_cast<int>(low) & 1))) ? 1 : 0);
    return static_cast<std::uint8_t>(std::clamp(rounded, 0, 255));
}

// Independent, direct port of ScalarColorProcessor.cs: no production LUT or
// transform helpers are used by the numerical oracle.
std::vector<std::uint8_t> reference(const Frame& frame, const Settings& s) {
    const double path = s.depth_m * (1 - s.artificial_light) + s.distance_m;
    const double amount = s.strength * (1 - std::exp(-path / 18));
    const double red_gain = std::exp(amount * 1.45 + s.warmth * .35 + s.tint * .12);
    const double green_gain = std::exp(amount * (s.water == Water::green ? -.16 : .16) - s.tint * .24);
    const double blue_gain = std::exp(-amount * (s.water == Water::green ? .02 : .13) - s.warmth * .35);
    const double exposure = std::pow(2, s.exposure);
    const double contrast = std::pow(2, s.contrast);
    const double saturation = 1 + s.saturation;
    const auto luma = [](double r, double g, double b) { return .2126 * r + .7152 * g + .0722 * b; };
    std::vector<std::uint8_t> result(frame.pixels.size());
    for (std::size_t i = 0; i < result.size(); i += 4) {
        double r = linear(frame.pixels[i + 2]);
        double g = linear(frame.pixels[i + 1]);
        double b = linear(frame.pixels[i]);
        const double original_luma = luma(r, g, b);
        r *= red_gain;
        g *= green_gain;
        b *= blue_gain;
        const double new_luma = luma(r, g, b);
        const double normalization = new_luma > 0 ? original_luma / new_luma : 1;
        r *= normalization;
        g *= normalization;
        b *= normalization;
        r = std::max(0.0, (r - s.dehaze * .07) / (1 - s.dehaze));
        g = std::max(0.0, (g - s.dehaze * .18) / (1 - s.dehaze));
        b = std::max(0.0, (b - s.dehaze * .22) / (1 - s.dehaze));
        const double y = luma(r, g, b);
        r = y + (r - y) * saturation;
        g = y + (g - y) * saturation;
        b = y + (b - y) * saturation;
        std::array<double, 3> color{r, g, b};
        for (std::size_t c = 0; c < 3; ++c) {
            double value = std::max(0.0, (color[c] * exposure - .18) * contrast + .18) * s.gain[c] + s.luminosity[c];
            const double knee = linear(230);
            const double range = linear(250) - knee;
            if (s.protect_highlights && value > knee) {
                const double excess = value - knee;
                value = knee + range * (excess / (range + excess));
            }
            result[i + 2 - c] = reference_encode(value);
        }
        result[i + 3] = frame.pixels[i + 3];
    }
    return result;
}

void test_backends() {
    std::array<Settings, 6> settings;
    settings[0] = Settings{};
    settings[1] = Settings::neutral();
    settings[1].gain = {1.8, .2, 1.3};
    settings[1].luminosity = {-.12, .23, .04};
    settings[2].water = Water::green;
    settings[2].warmth = -.7;
    settings[2].tint = .9;
    settings[2].exposure = -1.7;
    settings[2].saturation = -.8;
    settings[3].depth_m = 60;
    settings[3].distance_m = 15;
    settings[3].strength = 1;
    settings[3].dehaze = .5;
    settings[3].contrast = 1;
    settings[3].exposure = 3;
    settings[3].saturation = 1;
    settings[3].gain = {0, 2, 2};
    settings[3].luminosity = {1, -1, 1};
    settings[4] = settings[3];
    settings[4].protect_highlights = true;
    settings[5] = settings[2];
    settings[5].artificial_light = 1;
    settings[5].distance_m = 0;
    settings[5].contrast = -1;
    settings[5].exposure = -3;
    settings[5].protect_highlights = true;
    constexpr std::array backends{Backend::scalar, Backend::portable_simd, Backend::avx2, Backend::automatic};
    for (auto width : {1u, 2u, 3u, 4u, 5u, 7u, 15u, 31u, 32u, 33u, 63u, 64u, 65u, 1023u, 1024u, 1025u}) {
        auto source = patterned(width, 3);
        std::fill_n(source.pixels.begin(), 4, std::uint8_t{0});
        std::fill(source.pixels.end() - 4, source.pixels.end(), std::uint8_t{255});
        const auto snapshot = source.pixels;
        for (const auto& s : settings) {
            const auto expected = reference(source, s);
            for (const auto backend : backends) {
                if (!backend_available(backend))
                    continue;
                std::vector<std::uint8_t> guarded(source.pixels.size() + 14, 0xa5);
                const auto destination = std::span(guarded).subspan(7, source.pixels.size());
                process(source.pixels, destination, source.width, source.height, s, {}, backend);
                expect(std::equal(destination.begin(), destination.end(), expected.begin()), "backend differs from scalar C# oracle");
                expect(std::all_of(guarded.begin(), guarded.begin() + 7, [](auto v) { return v == 0xa5; }) &&
                    std::all_of(guarded.end() - 7, guarded.end(), [](auto v) { return v == 0xa5; }), "backend writes beyond destination");
            }
        }
        expect(source.pixels == snapshot, "processing changes the source");
    }
    expect(backend_available(Backend::scalar) && backend_available(Backend::automatic), "mandatory backend missing");
    expect(!backend_available(static_cast<Backend>(99)), "invalid backend accepted");
    expect(!backend_name().empty(), "automatic backend has no name");
}

void test_neutral_ownership_and_reuse() {
    Frame source;
    source.resize(256, 1);
    source.dpi_x = 72;
    source.dpi_y = 144;
    for (std::size_t i = 0; i < 256; ++i) {
        source.pixels[i * 4] = static_cast<std::uint8_t>(i);
        source.pixels[i * 4 + 1] = static_cast<std::uint8_t>(255 - i);
        source.pixels[i * 4 + 2] = static_cast<std::uint8_t>(i ^ 0x55);
        source.pixels[i * 4 + 3] = static_cast<std::uint8_t>(i);
    }
    auto result = correct(source, Settings::neutral());
    expect(result.pixels == source.pixels, "neutral conversion is not byte-exact");
    expect(result.pixels.data() != source.pixels.data(), "correct aliases source ownership");
    expect(result.dpi_x == 72 && result.dpi_y == 144, "correction loses DPI");
    auto* storage = result.pixels.data();
    result.resize(256, 1);
    expect(result.pixels.data() == storage, "same-size resize reallocates");
    process(source.pixels, result.pixels, source.width, source.height, Settings{});
    expect(result.pixels == reference(source, Settings{}), "reused destination has stale pixels");
    for (std::size_t i = 3; i < source.pixels.size(); i += 4)
        expect(result.pixels[i] == source.pixels[i], "alpha was corrected or premultiplied");
    process(source.pixels, result.pixels, source.width, source.height, Settings::neutral());
    expect(result.pixels == source.pixels, "reused neutral destination is incomplete");
    auto channel = Settings::neutral();
    channel.gain = {0, 0, 0};
    channel.luminosity = {1, .5, -1};
    result = correct(source, channel);
    for (std::size_t i = 0; i < result.pixels.size(); i += 4)
        expect(result.pixels[i] == 0 && result.pixels[i + 1] == reference_encode(.5) &&
            result.pixels[i + 2] == 255, "channel gain/luminosity extrema are incorrect");
}

void test_gamma_boundaries() {
    const auto black = solid(4, {0, 0, 0, 127});
    auto s = Settings::neutral();
    s.gain = {0, 0, 0};
    // These input offsets straddle every rounded-byte transition, including
    // near-black linear gamma and the nonlinear sRGB segment.
    for (int level = 0; level < 255; ++level) {
        const double srgb = (level + .5) / 255;
        const double boundary = srgb <= .04045 ? srgb / 12.92 : std::pow((srgb + .055) / 1.055, 2.4);
        for (double value : {std::nextafter(boundary, 0.0), boundary, std::nextafter(boundary, 1.0)}) {
            s.luminosity.fill(value);
            for (const auto backend : {Backend::scalar, Backend::portable_simd, Backend::avx2}) {
                if (!backend_available(backend))
                    continue;
                const auto result = correct(black, s, {}, backend);
                for (std::size_t i = 0; i < result.pixels.size(); i += 4)
                    expect(result.pixels[i] == reference_encode(value) && result.pixels[i + 1] == reference_encode(value) &&
                        result.pixels[i + 2] == reference_encode(value), "sRGB threshold or tie rounding differs from direct gamma");
            }
        }
    }
}

void test_validation_and_cancellation() {
    auto frame = patterned(4, 2);
    auto destination = frame.pixels;
    const auto neutral = Settings::neutral();
    expect_throw<std::invalid_argument>([&] { process(frame.pixels, frame.pixels, 4, 2, neutral); }, "in-place processing accepted");
    std::vector<std::uint8_t> overlapping(40);
    expect_throw<std::invalid_argument>([&] { process(std::span(overlapping).first(32),
        std::span(overlapping).subspan(4, 32), 4, 2, neutral); }, "forward partial overlap accepted");
    expect_throw<std::invalid_argument>([&] { process(std::span(overlapping).subspan(4, 32),
        std::span(overlapping).first(32), 4, 2, neutral); }, "backward partial overlap accepted");
    std::vector<std::uint8_t> adjacent(64);
    process(std::span(adjacent).first(32), std::span(adjacent).subspan(32), 4, 2, neutral);
    expect_throw<std::invalid_argument>([&] { process(frame.pixels, std::span(destination).first(31), 4, 2, neutral); }, "short destination accepted");
    expect_throw<std::invalid_argument>([&] { process(std::span(frame.pixels).first(31), destination, 4, 2, neutral); }, "short source accepted");
    expect_throw<std::invalid_argument>([&] { process(frame.pixels, destination, 0, 2, neutral); }, "zero width accepted");
    expect_throw<std::invalid_argument>([&] { process(frame.pixels, destination, 4, 0, neutral); }, "zero height accepted");
    expect_throw<std::invalid_argument>([&] { process(frame.pixels, destination,
        std::numeric_limits<std::uint32_t>::max(), std::numeric_limits<std::uint32_t>::max(), neutral); }, "overflowing dimensions accepted");
    expect_throw<std::invalid_argument>([&] { process(frame.pixels, destination, 4, 2, neutral, {}, static_cast<Backend>(99)); }, "invalid backend accepted");
    for (const auto backend : {Backend::portable_simd, Backend::avx2})
        if (!backend_available(backend))
            expect_throw<std::invalid_argument>([&] { process(frame.pixels, destination, 4, 2, neutral, {}, backend); }, "unavailable backend silently selected");
    using Member = double Settings::*;
    const std::array<Member, 10> members{&Settings::depth_m, &Settings::distance_m, &Settings::strength,
        &Settings::artificial_light, &Settings::warmth, &Settings::tint, &Settings::exposure,
        &Settings::contrast, &Settings::saturation, &Settings::dehaze};
    for (const auto member : members) {
        for (double bad : {std::numeric_limits<double>::quiet_NaN(), std::numeric_limits<double>::infinity(), -100.0, 100.0}) {
            auto settings = neutral;
            settings.*member = bad;
            expect_throw<std::invalid_argument>([&] { settings.validate(); }, "invalid scalar setting accepted");
        }
    }
    for (std::size_t channel = 0; channel < 3; ++channel) {
        auto settings = neutral;
        settings.gain[channel] = 2.01;
        expect_throw<std::invalid_argument>([&] { settings.validate(); }, "gain range ignored");
        settings = neutral;
        settings.luminosity[channel] = std::numeric_limits<double>::quiet_NaN();
        expect_throw<std::invalid_argument>([&] { settings.validate(); }, "nonfinite channel offset accepted");
    }
    auto settings = neutral;
    settings.water = static_cast<Water>(99);
    expect_throw<std::invalid_argument>([&] { settings.validate(); }, "invalid water accepted");
    auto invalid = frame;
    invalid.pixels.pop_back();
    expect_throw<std::invalid_argument>([&] { invalid.validate(); }, "invalid Frame length accepted");
    invalid = frame;
    invalid.dpi_x = 0;
    expect_throw<std::invalid_argument>([&] { invalid.validate(); }, "invalid Frame DPI accepted");
    const auto snapshot = frame.pixels;
    std::stop_source stop;
    stop.request_stop();
    Scopes scopes;
    scopes.samples = 123;
    const auto token = stop.get_token();
    expect_throw<std::runtime_error>([&] { check_stop(token); }, "check_stop ignores cancellation");
    expect_throw<std::runtime_error>([&] { process(frame.pixels, destination, 4, 2, neutral, token); }, "neutral copy ignores cancellation");
    expect_throw<std::runtime_error>([&] { process(frame.pixels, destination, 4, 2, Settings{}, token); }, "correction ignores cancellation");
    expect_throw<std::runtime_error>([&] { (void)correct(frame, neutral, token); }, "correct ignores cancellation");
    expect_throw<std::runtime_error>([&] { (void)auto_fit_rgb(frame, neutral, token); }, "auto RGB ignores cancellation");
    expect_throw<std::runtime_error>([&] { (void)rotate(frame, 90, token); }, "rotation ignores cancellation");
    expect_throw<std::runtime_error>([&] { calculate_scopes(frame, scopes, 0, true, token); }, "scopes ignore cancellation");
    expect(scopes.samples == 123 && destination == snapshot && frame.pixels == snapshot, "pre-cancelled operation modifies caller buffers");
}

void test_auto_rgb_and_protection() {
    auto source = solid(1000, {205, 215, 225, 255});
    // A single bright outlier must not determine a populated highlight fit.
    source.pixels[0] = source.pixels[1] = source.pixels[2] = 255;
    auto initial = Settings::neutral();
    const auto snapshot = source.pixels;
    const auto fitted = auto_fit_rgb(source, initial);
    fitted.validate();
    expect(fitted.protect_highlights, "auto RGB does not enable its soft shoulder");
    const auto corrected = correct(source, fitted);
    expect(corrected.pixels[4] > 0 && std::abs(int(corrected.pixels[4]) - int(corrected.pixels[5])) <= 1 &&
        std::abs(int(corrected.pixels[4]) - int(corrected.pixels[6])) <= 1, "peak-limited fit loses populated highlight alignment");
    expect(corrected.pixels[0] > corrected.pixels[4] && corrected.pixels[0] == 242 &&
        corrected.pixels[1] <= 242 && corrected.pixels[2] <= 242, "bright outlier exceeds 95-percent peak ceiling");
    auto sparse = solid(1000, {0, 0, 0, 255});
    sparse.pixels[0] = 255; sparse.pixels[1] = 220; sparse.pixels[2] = 180;
    for (double offset : {0.0, -.1}) {
        auto sparse_settings = Settings::neutral();
        sparse_settings.exposure = 3;
        sparse_settings.gain = {2, 1.5, .7};
        sparse_settings.luminosity.fill(offset);
        const auto sparse_fit = auto_fit_rgb(sparse, sparse_settings);
        const auto sparse_result = correct(sparse, sparse_fit);
        expect(sparse_fit.protect_highlights && sparse_result.pixels[0] == 242 &&
            sparse_result.pixels[1] == 242 && sparse_result.pixels[2] == 242,
            "black percentile hides a sparse channel peak");
        expect(std::equal(sparse_result.pixels.begin() + 4, sparse_result.pixels.end(), sparse.pixels.begin() + 4),
            "sparse peak fitting lifts black background");
        expect(correct(sparse, auto_fit_rgb(sparse, sparse_fit)).pixels == sparse_result.pixels,
            "repeated peak-limited fitting changes pixels");
    }
    expect(source.pixels == snapshot, "auto RGB mutates source");
    auto transparent = solid(5, {255, 255, 255, 0});
    expect(auto_fit_rgb(transparent, initial) == initial, "transparent pixels influence fitting");
    const auto black = solid(5, {0, 0, 0, 255});
    expect(auto_fit_rgb(black, initial) == initial, "black-only fit invents highlights");
    auto hidden_outlier = solid(1000, {205, 215, 225, 255});
    hidden_outlier.pixels.insert(hidden_outlier.pixels.end(), {255, 255, 255, 0});
    hidden_outlier.width = 1001;
    expect(auto_fit_rgb(hidden_outlier, initial) == auto_fit_rgb(solid(1000, {205, 215, 225, 255}), initial),
        "transparent outlier changes percentile bins");
    // The red channel cannot reach the nominal target at gain <= 2. Every
    // other channel must come down to its achievable shared target.
    const auto limited_source = solid(20, {180, 160, 40, 255});
    const auto limited_fit = auto_fit_rgb(limited_source, initial);
    const auto limited = correct(limited_source, limited_fit);
    expect(std::abs(limited_fit.gain[0] - 2) < 1e-12, "weakest channel does not reach allowed gain");
    expect(std::abs(int(limited.pixels[0]) - int(limited.pixels[2])) <= 1 &&
        std::abs(int(limited.pixels[1]) - int(limited.pixels[2])) <= 1, "channels do not share an achievable highlight target");
    initial.gain = {1.8, 1.3, .7};
    initial.luminosity = {.7, .3, -.01};
    const auto offset_fit = auto_fit_rgb(solid(40, {200, 190, 180, 255}), initial);
    for (std::size_t c = 0; c < 3; ++c)
        expect(std::abs(offset_fit.gain[c] / initial.gain[c] -
            offset_fit.luminosity[c] / initial.luminosity[c]) < 1e-12, "fitting fails to scale luminosity with gain");
    const auto offset_result = correct(solid(40, {200, 190, 180, 255}), offset_fit);
    expect(std::abs(int(offset_result.pixels[0]) - int(offset_result.pixels[2])) <= 1 &&
        std::abs(int(offset_result.pixels[1]) - int(offset_result.pixels[2])) <= 1, "lifted-channel fit loses shared highlights");
    auto offset_limited = Settings::neutral();
    offset_limited.gain[0] = 0;
    offset_limited.luminosity[0] = .8;
    const auto offset_limited_fit = auto_fit_rgb(solid(20, {220, 220, 220, 255}), offset_limited);
    expect(std::abs(offset_limited_fit.luminosity[0] - 1) < 1e-12 && offset_limited_fit.gain[0] == 0,
        "shared highlight target ignores luminosity limit");
    const auto offset_limited_result = correct(solid(20, {220, 220, 220, 255}), offset_limited_fit);
    expect(std::abs(int(offset_limited_result.pixels[0]) - int(offset_limited_result.pixels[2])) <= 1 &&
        std::abs(int(offset_limited_result.pixels[1]) - int(offset_limited_result.pixels[2])) <= 1,
        "offset-limited highlight target is not shared");
    auto unchanged_fields = offset_fit;
    unchanged_fields.gain = initial.gain;
    unchanged_fields.luminosity = initial.luminosity;
    unchanged_fields.protect_highlights = initial.protect_highlights;
    expect(unchanged_fields == initial, "auto RGB changes non-channel grading settings");
    auto protection = Settings::neutral();
    protection.exposure = 3;
    protection.protect_highlights = true;
    const auto ramp = solid(2, {230, 240, 250, 255});
    const auto protected_result = correct(ramp, protection);
    expect(protected_result.pixels[0] < protected_result.pixels[1] &&
        protected_result.pixels[1] <= protected_result.pixels[2] && protected_result.pixels[2] <= 250,
        "protection fails to retain brighter-channel ordering");
    protection = Settings::neutral();
    protection.protect_highlights = true;
    const auto below = solid(4, {0, 100, 220, 7});
    expect(correct(below, protection).pixels == below.pixels, "soft shoulder changes values below the knee");
}

void test_rotation_and_scopes() {
    Frame source;
    source.resize(3, 2);
    source.dpi_x = 80;
    source.dpi_y = 120;
    source.pixels = {1, 11, 21, 255, 2, 12, 22, 128, 3, 13, 23, 0,
                     4, 14, 24, 255, 5, 15, 25, 255, 6, 16, 26, 255};
    const auto snapshot = source.pixels;
    const std::array<std::array<int, 6>, 4> orders{{
        {0, 1, 2, 3, 4, 5}, {3, 0, 4, 1, 5, 2},
        {5, 4, 3, 2, 1, 0}, {2, 5, 1, 4, 0, 3}}};
    auto scopes = std::make_unique<Scopes>();
    auto rotated_scopes = std::make_unique<Scopes>();
    int index = 0;
    for (int degrees : {0, 90, 180, 270}) {
        const auto oriented = rotate(source, degrees);
        const bool sideways = degrees % 180 != 0;
        expect(oriented.width == (sideways ? 2u : 3u) && oriented.height == (sideways ? 3u : 2u), "rotated dimensions incorrect");
        expect(oriented.dpi_x == (sideways ? 120 : 80) && oriented.dpi_y == (sideways ? 80 : 120), "rotation fails to orient DPI");
        expect(oriented.pixels.data() != source.pixels.data(), "rotation aliases source");
        for (std::size_t i = 0; i < 6; ++i)
            for (std::size_t c = 0; c < 4; ++c)
                expect(oriented.pixels[i * 4 + c] == source.pixels[orders[index][i] * 4 + c], "rotation direction or alpha incorrect");
        calculate_scopes(source, *scopes, degrees);
        calculate_scopes(oriented, *rotated_scopes);
        expect(scopes->samples == 5 && scopes->histogram == rotated_scopes->histogram &&
            scopes->parade == rotated_scopes->parade, "oriented scopes differ from rotated-image scopes");
        for (std::size_t c = 0; c < 3; ++c) {
            expect(std::accumulate(scopes->histogram[c].begin(), scopes->histogram[c].end(), std::uint64_t{}) == 5,
                "histogram count includes transparent pixels");
            expect(scopes->histogram[c][source.pixels[2 - c]] == 1, "histogram channel order incorrect");
            expect(scopes->histogram[c][source.pixels[10 - c]] == 0, "transparent color counted");
        }
        ++index;
    }
    calculate_scopes(source, *scopes);
    expect(scopes->parade[(0 * Scopes::columns + 0) * 256 + 21] == 1 &&
        scopes->parade[(1 * Scopes::columns + 32) * 256 + 12] == 1 &&
        scopes->parade[(2 * Scopes::columns + 64) * 256 + 6] == 1, "parade column/channel indexing incorrect");
    calculate_scopes(source, *scopes, 90, false);
    expect(scopes->samples == 5 && std::all_of(scopes->parade.begin(), scopes->parade.end(), [](auto v) { return v == 0; }),
        "histogram-only reuse leaves stale parade values");
    auto transparent = solid(3, {255, 255, 255, 0});
    calculate_scopes(transparent, *scopes);
    expect(scopes->samples == 0 && std::all_of(scopes->histogram[0].begin(), scopes->histogram[0].end(), [](auto v) { return v == 0; }),
        "reused scopes retain old histogram");
    for (int invalid : {-90, 1, 360}) {
        expect_throw<std::invalid_argument>([&] { (void)rotate(source, invalid); }, "invalid rotation accepted");
        expect_throw<std::invalid_argument>([&] { calculate_scopes(source, *scopes, invalid); }, "invalid scope rotation accepted");
    }
    expect(source.pixels == snapshot, "rotation/scopes modify source");
}
}

void run_core_tests() {
    test_backends();
    test_neutral_ownership_and_reuse();
    test_gamma_boundaries();
    test_validation_and_cancellation();
    test_auto_rgb_and_protection();
    test_rotation_and_scopes();
}

void run_core_benchmark() {
    using namespace seaclear;
    constexpr std::uint32_t width = 1600, height = 900;
    constexpr int warmups = 3, iterations = 8;
    const auto source = patterned(width, height);
    std::vector<std::uint8_t> expected(source.pixels.size());
    std::vector<std::uint8_t> destination(source.pixels.size());
    const auto checksum = [](std::span<const std::uint8_t> bytes) {
        std::uint64_t hash = 14695981039346656037ull;
        for (auto byte : bytes) {
            hash ^= byte;
            hash *= 1099511628211ull;
        }
        return hash;
    };
    const auto source_checksum = checksum(source.pixels);
    std::printf("Core benchmark: %ux%u BGRA32, reusable destination, %d warmups, %d timed iterations\n"
        "Input: xorshift32 seed=0x178b43a9; checksum=FNV-1a64; equality/checksums excluded from timing\n",
        width, height, warmups, iterations);
    for (bool protect : {false, true}) {
        Settings settings;
        settings.protect_highlights = protect;
        process(source.pixels, expected, width, height, settings, {}, Backend::scalar);
        const auto expected_checksum = checksum(expected);
        std::printf("Settings: defaults, protect_highlights=%s\n", protect ? "true" : "false");
        for (const auto backend : {Backend::scalar, Backend::portable_simd, Backend::avx2}) {
            if (!backend_available(backend)) {
                std::printf("  %s: unavailable\n", backend == Backend::avx2 ? "AVX2" : "portable SIMD");
                continue;
            }
            for (int i = 0; i < warmups; ++i) {
                process(source.pixels, destination, width, height, settings, {}, backend);
                expect(destination == expected, "benchmark warmup differs from scalar output");
            }
            const auto start = std::chrono::steady_clock::now();
            for (int i = 0; i < iterations; ++i)
                process(source.pixels, destination, width, height, settings, {}, backend);
            const double seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count();
            expect(destination == expected, "benchmark timed output differs from scalar output");
            const auto actual_checksum = checksum(destination);
            expect(actual_checksum == expected_checksum, "benchmark output checksum differs from scalar output");
            expect(checksum(source.pixels) == source_checksum, "benchmark processing changes source pixels");
            expect(seconds > 0, "benchmark clock did not advance");
            const auto name = backend_name(backend);
            std::printf("  %.*s: %.3f ms/frame, %.2f MPix/s, %.2f frames/s, checksum=%016llx, exact=yes\n",
                static_cast<int>(name.size()), name.data(), seconds * 1000 / iterations,
                static_cast<double>(width) * height * iterations / seconds / 1e6,
                iterations / seconds, static_cast<unsigned long long>(actual_checksum));
        }
    }
}
