#pragma once
#include "core.hpp"
#include <algorithm>
#include <filesystem>
#include <functional>
#include <memory>
#include <string>

namespace seaclear {
namespace fs = std::filesystem;
struct MediaInfo {
    fs::path path;
    bool video{};
    std::uint32_t width{}, height{};
    double duration{}, frame_rate{};
    bool audio{};
    std::wstring metadata;
    double last_frame() const noexcept { return std::max(0., duration - 1. / frame_rate); }
};
class GdiPlusSession {
public:
    GdiPlusSession();
    ~GdiPlusSession();
    GdiPlusSession(const GdiPlusSession&) = delete;
    GdiPlusSession& operator=(const GdiPlusSession&) = delete;
private:
    std::uintptr_t token_{};
};
bool is_video(const fs::path&);
bool is_photo(const fs::path&);
MediaInfo probe_media(const fs::path&, std::stop_token = {});
Frame load_photo(const fs::path&, unsigned maximum_edge = 1600, std::stop_token = {});
void export_photo(const fs::path& source, const fs::path& destination, const Settings&,
    int rotation = 0, std::stop_token = {});
Frame read_video_frame(const MediaInfo&, double position, unsigned maximum_edge = 1600, std::stop_token = {});
fs::path find_video_tool(std::wstring_view name);
class VideoReader {
public:
    VideoReader(const MediaInfo&, double start, unsigned maximum_edge = 640, bool loop = true, std::stop_token = {});
    ~VideoReader();
    VideoReader(VideoReader&&) noexcept;
    VideoReader& operator=(VideoReader&&) noexcept;
    VideoReader(const VideoReader&) = delete;
    VideoReader& operator=(const VideoReader&) = delete;
    bool read(Frame&, double& position, std::stop_token = {});
    double frame_rate() const noexcept;
private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
void export_video(const MediaInfo&, const fs::path& destination, const Settings&, int rotation = 0,
    std::stop_token = {}, const std::function<void(double)>& progress = {});
void recycle_file(const fs::path&);
fs::path review_destination(const fs::path&);
std::vector<MediaInfo> list_folder(const fs::path&, std::stop_token = {});
}
