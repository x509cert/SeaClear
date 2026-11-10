#pragma once
#include <array>
#include <cstdint>
#include <span>
#include <stop_token>
#include <string_view>
#include <vector>

namespace seaclear {
enum class Water { blue, green };
enum class Backend { automatic, scalar, portable_simd, avx2 };
struct Settings {
    double depth_m{15}, distance_m{2};
    Water water{Water::blue};
    double strength{.75}, artificial_light{}, warmth{}, tint{}, exposure{};
    double contrast{.08}, saturation{.10}, dehaze{.08};
    std::array<double, 3> gain{1, 1, 1}, luminosity{};
    bool protect_highlights{};
    void validate() const;
    static Settings neutral();
    bool operator==(const Settings&) const = default;
};
struct Frame {
    std::uint32_t width{}, height{};
    double dpi_x{96}, dpi_y{96};
    std::vector<std::uint8_t> pixels;
    void resize(std::uint32_t w, std::uint32_t h);
    void validate() const;
};
void check_stop(std::stop_token);
bool backend_available(Backend) noexcept;
std::string_view backend_name(Backend = Backend::automatic) noexcept;
void process(std::span<const std::uint8_t> source, std::span<std::uint8_t> destination,
    std::uint32_t width, std::uint32_t height, const Settings&, std::stop_token = {},
    Backend = Backend::automatic);
Frame correct(const Frame&, const Settings&, std::stop_token = {}, Backend = Backend::automatic);
Settings auto_fit_rgb(const Frame&, const Settings&, std::stop_token = {});
Frame rotate(const Frame&, int degrees, std::stop_token = {});
struct Scopes {
    static constexpr int columns = 96;
    std::array<std::array<std::uint64_t, 256>, 3> histogram{};
    std::array<std::uint32_t, 3 * columns * 256> parade{};
    std::uint64_t samples{};
};
void calculate_scopes(const Frame&, Scopes&, int rotation = 0, bool parade = true, std::stop_token = {});
}
