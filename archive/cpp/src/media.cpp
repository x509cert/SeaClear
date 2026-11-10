#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <seaclear/media.hpp>
#include "process.hpp"
#include <windows.h>
#include <objidl.h>
#include <gdiplus.h>
#include <shellapi.h>
#include <shobjidl.h>
#include <wrl/client.h>
#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <cstring>
#include <cwctype>
#include <exception>
#include <iomanip>
#include <limits>
#include <locale>
#include <map>
#include <sstream>
#include <stdexcept>
#include <system_error>
#include <thread>
#include <tuple>
#include <utility>

namespace seaclear {
namespace {
using detail::ChildProcess;
constexpr std::uint64_t maximum_pixels = 100'000'000;
[[noreturn]] void windows_error(const char* operation) {
    throw std::system_error(static_cast<int>(GetLastError()), std::system_category(), operation);
}
void gdip(Gdiplus::Status status, const char* operation) {
    if (status != Gdiplus::Ok)
        throw std::runtime_error(std::string(operation) + " (GDI+ status " + std::to_string(status) + ")");
}
void bounds(std::uint32_t w, std::uint32_t h) {
    if (!w || !h || static_cast<std::uint64_t>(w) * h > maximum_pixels)
        throw std::runtime_error("Media frames must be between 1 and 100 megapixels.");
}
std::wstring lower(std::wstring text) {
    std::transform(text.begin(), text.end(), text.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towlower(c)); });
    return text;
}
std::wstring extension(const fs::path& path) { return lower(path.extension().native()); }
double valid_dpi(double value) { return std::isfinite(value) && value > 0 ? value : 96; }
std::wstring number(double value) {
    std::wostringstream stream;
    stream.imbue(std::locale::classic());
    stream << std::setprecision(15) << value;
    return stream.str();
}
std::wstring wide(std::string_view text) {
    if (text.empty()) return {};
    const int size = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring result(size, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), result.data(), size);
    return result;
}
void guard_original(const fs::path& source, const fs::path& destination) {
    const auto a = fs::weakly_canonical(fs::absolute(source));
    const auto b = fs::weakly_canonical(fs::absolute(destination));
    std::error_code error;
    if (lower(a.native()) == lower(b.native()) || (fs::exists(b) && fs::equivalent(a, b, error)))
        throw std::runtime_error("Choose a different file name to keep the original unchanged.");
}
struct FileHandle {
    HANDLE value;
    explicit FileHandle(HANDLE handle) : value(handle) {}
    FileHandle(const FileHandle&) = delete;
    FileHandle& operator=(const FileHandle&) = delete;
    ~FileHandle() { if (value != INVALID_HANDLE_VALUE) CloseHandle(value); }
};
class TemporaryOutput {
    fs::path path_;
public:
    TemporaryOutput(const TemporaryOutput&) = delete;
    TemporaryOutput& operator=(const TemporaryOutput&) = delete;
    explicit TemporaryOutput(const fs::path& destination) {
        GUID id{};
        if (FAILED(CoCreateGuid(&id))) throw std::runtime_error("Cannot create output identity.");
        std::array<wchar_t, 40> text{};
        StringFromGUID2(id, text.data(), static_cast<int>(text.size()));
        path_ = destination;
        path_ += L"." + std::wstring(text.data()) + L".partial";
        const FileHandle file(CreateFileW(path_.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
            FILE_ATTRIBUTE_NORMAL, nullptr));
        if (file.value == INVALID_HANDLE_VALUE) windows_error("Create temporary output");
    }
    ~TemporaryOutput() { if (!path_.empty()) DeleteFileW(path_.c_str()); }
    const fs::path& path() const noexcept { return path_; }
    void publish(const fs::path& destination, std::stop_token stop) {
        check_stop(stop);
        // A no-replace rename also protects numbered review outputs against races.
        if (!MoveFileExW(path_.c_str(), destination.c_str(), MOVEFILE_WRITE_THROUGH))
            windows_error("Publish output (choose an unused destination)");
        path_.clear();
    }
};
struct Property {
    std::vector<std::uintptr_t> storage;
    Gdiplus::PropertyItem* item{};
    Property(Gdiplus::Image& image, PROPID id) {
        const auto size = image.GetPropertyItemSize(id);
        if (!size) return;
        storage.resize((size + sizeof(std::uintptr_t) - 1) / sizeof(std::uintptr_t));
        item = reinterpret_cast<Gdiplus::PropertyItem*>(storage.data());
        if (image.GetPropertyItem(id, size, item) != Gdiplus::Ok) item = nullptr;
    }
    std::wstring text() const {
        if (!item || item->type != PropertyTagTypeASCII || !item->value || !item->length) return {};
        const auto* begin = static_cast<const char*>(item->value);
        const auto* end = std::find(begin, begin + item->length, '\0');
        return wide(std::string_view(begin, static_cast<std::size_t>(end - begin)));
    }
    double numeric() const {
        if (!item || !item->value) return 0;
        if (item->type == PropertyTagTypeShort && item->length >= 2) {
            std::uint16_t value{};
            std::memcpy(&value, item->value, sizeof(value));
            return value;
        }
        if (item->type == PropertyTagTypeRational && item->length >= 8) {
            std::array<std::uint32_t, 2> value{};
            std::memcpy(value.data(), item->value, sizeof(value));
            return value[1] ? static_cast<double>(value[0]) / value[1] : 0;
        }
        return 0;
    }
};
int orientation(Gdiplus::Image& image) {
    const int value = static_cast<int>(Property(image, PropertyTagOrientation).numeric());
    return value >= 1 && value <= 8 ? value : 1;
}
void orient(Gdiplus::Bitmap& image, int value) {
    constexpr std::array<Gdiplus::RotateFlipType, 8> transforms{
        Gdiplus::RotateNoneFlipNone, Gdiplus::RotateNoneFlipX, Gdiplus::Rotate180FlipNone,
        Gdiplus::Rotate180FlipX, Gdiplus::Rotate90FlipX, Gdiplus::Rotate90FlipNone,
        Gdiplus::Rotate270FlipX, Gdiplus::Rotate270FlipNone};
    gdip(image.RotateFlip(transforms[static_cast<std::size_t>(value - 1)]), "Orient photo");
}
struct BitmapLock {
    Gdiplus::Bitmap& image;
    Gdiplus::BitmapData data{};
    BitmapLock(const BitmapLock&) = delete;
    BitmapLock& operator=(const BitmapLock&) = delete;
    BitmapLock(Gdiplus::Bitmap& bitmap, UINT flags) : image(bitmap) {
        Gdiplus::Rect rectangle(0, 0, static_cast<INT>(image.GetWidth()), static_cast<INT>(image.GetHeight()));
        gdip(image.LockBits(&rectangle, flags, PixelFormat32bppARGB, &data), "Lock photo pixels");
    }
    ~BitmapLock() { image.UnlockBits(&data); }
};
std::pair<unsigned, unsigned> scaled(unsigned w, unsigned h, unsigned edge) {
    bounds(w, h);
    const double scale = edge ? std::min(1., static_cast<double>(edge) / std::max(w, h)) : 1.;
    return {std::max(1u, static_cast<unsigned>(std::lround(w * scale))),
        std::max(1u, static_cast<unsigned>(std::lround(h * scale)))};
}
CLSID encoder(const wchar_t* mime) {
    UINT count{}, size{};
    gdip(Gdiplus::GetImageEncodersSize(&count, &size), "Find photo encoders");
    std::vector<std::uintptr_t> memory((size + sizeof(std::uintptr_t) - 1) / sizeof(std::uintptr_t));
    auto* codecs = reinterpret_cast<Gdiplus::ImageCodecInfo*>(memory.data());
    gdip(Gdiplus::GetImageEncoders(count, size, codecs), "Read photo encoders");
    for (UINT i = 0; i != count; ++i) if (std::wcscmp(codecs[i].MimeType, mime) == 0) return codecs[i].Clsid;
    throw std::runtime_error("The requested photo encoder is unavailable.");
}
double numeric(std::string_view text) {
    double value{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), value);
    return error == std::errc{} && end == text.data() + text.size() ? value : 0.;
}
double ratio(std::string_view text, char separator) {
    const auto split = text.find(separator);
    if (split == std::string_view::npos) return 0;
    const double denominator = numeric(text.substr(split + 1));
    return denominator > 0 ? numeric(text.substr(0, split)) / denominator : 0.;
}
std::string unquote(std::string value) {
    if (value.size() < 2 || value.front() != '"' || value.back() != '"') return value;
    std::string result;
    for (std::size_t i = 1; i + 1 < value.size(); ++i) {
        if (value[i] == '\\' && i + 2 < value.size()) {
            ++i;
            result += value[i] == 'n' ? '\n' : value[i] == 'r' ? '\r' : value[i] == 't' ? '\t' : value[i];
        } else result += value[i];
    }
    return result;
}
std::map<std::string, std::string> flat(std::string_view text) {
    std::map<std::string, std::string> entries;
    std::istringstream lines{std::string(text)};
    std::string line;
    while (std::getline(lines, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        const auto split = line.find('=');
        if (split != std::string::npos) entries.emplace(line.substr(0, split), unquote(line.substr(split + 1)));
    }
    return entries;
}
void validate_video(const MediaInfo& info) {
    bounds(info.width, info.height);
    if (!info.video || !std::isfinite(info.duration) || info.duration <= 0 ||
        !std::isfinite(info.frame_rate) || info.frame_rate < .1 || info.frame_rate > 240)
        throw std::runtime_error("Video needs a finite duration and a frame rate between 0.1 and 240 fps.");
}
std::wstring filter(unsigned w, unsigned h, double rate) {
    return L"setpts=PTS-STARTPTS,fps=" + number(rate) + L",scale=" + std::to_wstring(w) +
        L":" + std::to_wstring(h) + L",setsar=1";
}
std::vector<std::wstring> decode_arguments(const MediaInfo& info, double start,
    unsigned w, unsigned h, double rate, bool loop, bool single = false) {
    std::vector<std::wstring> args{L"-v", L"error", L"-nostdin"};
    if (loop) args.insert(args.end(), {L"-stream_loop", L"-1"});
    args.insert(args.end(), {L"-ss", number(start), L"-i", fs::absolute(info.path).native(),
        L"-map", L"0:v:0", L"-an", L"-sn", L"-dn", L"-vf", filter(w, h, rate),
        L"-pix_fmt", L"bgra"});
    if (single) args.insert(args.end(), {L"-frames:v", L"1"});
    args.insert(args.end(), {L"-f", L"rawvideo", L"pipe:1"});
    return args;
}
}

GdiPlusSession::GdiPlusSession() {
    Gdiplus::GdiplusStartupInput input;
    ULONG_PTR token{};
    gdip(Gdiplus::GdiplusStartup(&token, &input, nullptr), "Initialize GDI+");
    token_ = token;
}
GdiPlusSession::~GdiPlusSession() { if (token_) Gdiplus::GdiplusShutdown(token_); }
bool is_video(const fs::path& path) {
    const auto e = extension(path);
    return e == L".mp4" || e == L".mov" || e == L".m4v" || e == L".mkv" ||
        e == L".avi" || e == L".wmv" || e == L".webm" || e == L".mts" || e == L".m2ts";
}
bool is_photo(const fs::path& path) {
    const auto e = extension(path);
    return e == L".jpg" || e == L".jpeg" || e == L".png" || e == L".tif" || e == L".tiff" || e == L".bmp";
}
Frame load_photo(const fs::path& path, unsigned maximum_edge, std::stop_token stop) {
    check_stop(stop);
    GdiPlusSession session;
    Gdiplus::Bitmap image(path.c_str(), TRUE);
    gdip(image.GetLastStatus(), "Open photo");
    bounds(image.GetWidth(), image.GetHeight());
    const int direction = orientation(image);
    double dx = valid_dpi(image.GetHorizontalResolution()), dy = valid_dpi(image.GetVerticalResolution());
    const bool color_profile = image.GetPropertyItemSize(PropertyTagICCProfile) != 0;
    orient(image, direction);
    if (direction >= 5) std::swap(dx, dy);
    const auto [width, height] = scaled(image.GetWidth(), image.GetHeight(), maximum_edge);
    Frame frame;
    frame.resize(width, height);
    frame.dpi_x = dx;
    frame.dpi_y = dy;
    std::unique_ptr<Gdiplus::Bitmap> rendered;
    Gdiplus::Bitmap* pixels = &image;
    if (width != image.GetWidth() || height != image.GetHeight() || color_profile) {
        rendered = std::make_unique<Gdiplus::Bitmap>(width, height, PixelFormat32bppARGB);
        gdip(rendered->GetLastStatus(), "Create photo surface");
        Gdiplus::Graphics graphics(rendered.get());
        gdip(graphics.SetCompositingMode(Gdiplus::CompositingModeSourceCopy), "Set photo compositing");
        gdip(graphics.SetInterpolationMode(Gdiplus::InterpolationModeHighQualityBicubic), "Set photo interpolation");
        Gdiplus::ImageAttributes attributes;
        gdip(attributes.SetWrapMode(Gdiplus::WrapModeTileFlipXY), "Set photo edge mode");
        gdip(graphics.DrawImage(&image, Gdiplus::Rect(0, 0, width, height), 0, 0,
            image.GetWidth(), image.GetHeight(), Gdiplus::UnitPixel, &attributes), "Render photo");
        pixels = rendered.get();
    }
    BitmapLock locked(*pixels, Gdiplus::ImageLockModeRead);
    for (unsigned y = 0; y != height; ++y) {
        check_stop(stop);
        std::memcpy(frame.pixels.data() + static_cast<std::size_t>(y) * width * 4,
            static_cast<const std::uint8_t*>(locked.data.Scan0) + static_cast<std::ptrdiff_t>(y) * locked.data.Stride,
            static_cast<std::size_t>(width) * 4);
    }
    return frame;
}
void export_photo(const fs::path& source, const fs::path& destination, const Settings& settings,
    int rotation, std::stop_token stop) {
    check_stop(stop);
    guard_original(source, destination);
    settings.validate();
    const auto ext = extension(destination);
    if (ext != L".png" && ext != L".jpg" && ext != L".jpeg")
        throw std::runtime_error("Photo export supports PNG and JPEG.");
    Frame frame = rotate(correct(load_photo(source, 0, stop), settings, stop), rotation, stop);
    GdiPlusSession session;
    Gdiplus::Bitmap bitmap(frame.width, frame.height, static_cast<INT>(frame.width * 4),
        PixelFormat32bppARGB, frame.pixels.data());
    gdip(bitmap.GetLastStatus(), "Create export bitmap");
    gdip(bitmap.SetResolution(static_cast<Gdiplus::REAL>(frame.dpi_x),
        static_cast<Gdiplus::REAL>(frame.dpi_y)), "Set export resolution");
    TemporaryOutput temporary(destination);
    const auto codec = encoder(ext == L".png" ? L"image/png" : L"image/jpeg");
    ULONG quality = 95;
    Gdiplus::EncoderParameters parameters{};
    parameters.Count = 1;
    parameters.Parameter[0].Guid = Gdiplus::EncoderQuality;
    parameters.Parameter[0].Type = Gdiplus::EncoderParameterValueTypeLong;
    parameters.Parameter[0].NumberOfValues = 1;
    parameters.Parameter[0].Value = &quality;
    gdip(bitmap.Save(temporary.path().c_str(), &codec, ext == L".png" ? nullptr : &parameters), "Encode photo");
    temporary.publish(destination, stop);
}

fs::path find_video_tool(std::wstring_view name) {
    if (name != L"ffmpeg" && name != L"ffprobe") throw std::invalid_argument("Unknown video tool.");
    const std::wstring filename = std::wstring(name) + L".exe";
    std::wstring executable(32768, L'\0');
    const DWORD length = GetModuleFileNameW(nullptr, executable.data(), static_cast<DWORD>(executable.size()));
    if (!length || length == executable.size()) windows_error("Locate executable");
    executable.resize(length);
    const auto base = fs::path(executable).parent_path();
    auto local = base / L"tools" / L"ffmpeg" / filename;
    if (fs::is_regular_file(local)) return local;
    // Native build folders can live several levels below the repository tools.
    for (auto directory = base.parent_path(); !directory.empty(); directory = directory.parent_path()) {
        local = directory / L"tools" / L"ffmpeg" / filename;
        if (fs::is_regular_file(local)) return local;
        if (directory == directory.root_path()) break;
    }
    const DWORD required = GetEnvironmentVariableW(L"PATH", nullptr, 0);
    if (required) {
        std::wstring path(required, L'\0');
        const DWORD copied = GetEnvironmentVariableW(L"PATH", path.data(), required);
        if (copied && copied < required) {
            path.resize(copied);
            std::wistringstream directories(path);
            std::wstring directory;
            while (std::getline(directories, directory, L';')) {
                if (directory.size() >= 2 && directory.front() == L'"' && directory.back() == L'"')
                    directory = directory.substr(1, directory.size() - 2);
                if (directory.empty()) continue;
                auto candidate = fs::path(directory) / filename;
                if (fs::is_regular_file(candidate)) return fs::absolute(candidate);
            }
        }
    }
    throw std::runtime_error("FFmpeg/ffprobe are not installed. Place them in tools\\ffmpeg or on PATH.");
}
MediaInfo probe_media(const fs::path& path, std::stop_token stop) {
    check_stop(stop);
    MediaInfo info;
    info.path = fs::absolute(path);
    info.video = is_video(path);
    if (!info.video) {
        if (!is_photo(path)) throw std::runtime_error("Unsupported media file extension.");
        GdiPlusSession session;
        Gdiplus::Image bitmap(path.c_str(), FALSE);
        gdip(bitmap.GetLastStatus(), "Open photo metadata");
        info.width = bitmap.GetWidth();
        info.height = bitmap.GetHeight();
        bounds(info.width, info.height);
        if (orientation(bitmap) >= 5) std::swap(info.width, info.height);
        info.metadata = std::to_wstring(info.width) + L" x " + std::to_wstring(info.height) +
            L" | " + std::to_wstring(Gdiplus::GetPixelFormatSize(bitmap.GetPixelFormat())) + L"-bit";
        auto append = [&](const std::wstring& text) { if (!text.empty()) info.metadata += L" | " + text; };
        const auto make = Property(bitmap, PropertyTagEquipMake).text();
        const auto model = Property(bitmap, PropertyTagEquipModel).text();
        append(make + (!make.empty() && !model.empty() ? L" " : L"") + model);
        append(Property(bitmap, PropertyTagExifDTOrig).text());
        for (auto [id, label, suffix] : {
            std::tuple<PROPID, const wchar_t*, const wchar_t*>{PropertyTagExifExposureTime, L"Exposure ", L" s"},
            {PropertyTagExifFNumber, L"f/", L""}, {PropertyTagExifISOSpeed, L"ISO ", L""},
            {PropertyTagExifFocalLength, L"Focal length ", L" mm"}}) {
            const double value = Property(bitmap, id).numeric();
            if (value > 0) append(std::wstring(label) + number(value) + suffix);
        }
        check_stop(stop);
        return info;
    }
    ChildProcess probe(find_video_tool(L"ffprobe"), {L"-v", L"error", L"-show_entries",
        L"stream=index,codec_type,width,height,avg_frame_rate,duration,sample_aspect_ratio,color_transfer:stream_tags=rotate:stream_side_data=rotation:format=duration",
        L"-of", L"flat", L"-i", info.path.native()}, false, false, stop);
    probe.finish(stop);
    const auto entries = flat(probe.output());
    std::string prefix;
    unsigned first_video = std::numeric_limits<unsigned>::max();
    for (const auto& [key, value] : entries) {
        if (key.ends_with(".codec_type") && value == "audio") info.audio = true;
        constexpr std::string_view streams = "streams.stream.";
        if (key.starts_with(streams) && key.ends_with(".codec_type") && value == "video") {
            const auto digits = std::string_view(key).substr(streams.size());
            unsigned index{};
            const auto [end, error] = std::from_chars(digits.data(), digits.data() + digits.size(), index);
            if (error == std::errc{} && end != digits.data() && end != digits.data() + digits.size() &&
                *end == '.' && index < first_video) {
                first_video = index;
                prefix = key.substr(0, key.size() - std::string("codec_type").size());
            }
        }
    }
    if (prefix.empty()) throw std::runtime_error("This file has no video stream.");
    auto get = [&](std::string_view key) {
        const auto found = entries.find(prefix + std::string(key));
        return found == entries.end() ? std::string{} : found->second;
    };
    const auto transfer = get("color_transfer");
    if (transfer == "smpte2084" || transfer == "arib-std-b67")
        throw std::runtime_error("HDR PQ/HLG video is unsupported. Convert to SDR before opening.");
    double width = numeric(get("width")), height = numeric(get("height"));
    bounds(width > 0 && width <= maximum_pixels ? static_cast<unsigned>(width) : 0,
        height > 0 && height <= maximum_pixels ? static_cast<unsigned>(height) : 0);
    const double aspect = ratio(get("sample_aspect_ratio"), ':');
    if (std::isfinite(aspect) && aspect > 0) width = std::round(width * aspect);
    double rotation = numeric(get("tags.rotate"));
    for (const auto& [key, value] : entries)
        if (key.starts_with(prefix + "side_data_list.") && key.ends_with(".rotation")) rotation = numeric(value);
    if (std::isfinite(rotation) && std::abs(std::remainder(rotation, 180.)) > 45) std::swap(width, height);
    if (!std::isfinite(width) || !std::isfinite(height) || width < 1 || height < 1 ||
        width > maximum_pixels || height > maximum_pixels || width * height > maximum_pixels)
        throw std::runtime_error("Video dimensions exceed the 100-megapixel limit.");
    info.width = static_cast<unsigned>(width);
    info.height = static_cast<unsigned>(height);
    info.frame_rate = ratio(get("avg_frame_rate"), '/');
    info.duration = numeric(get("duration"));
    if (!(info.duration > 0)) {
        const auto format = entries.find("format.duration");
        if (format != entries.end()) info.duration = numeric(format->second);
    }
    validate_video(info);
    info.metadata = std::to_wstring(info.width) + L" x " + std::to_wstring(info.height) +
        L" | " + number(info.duration) + L" s | " + number(info.frame_rate) + L" fps" +
        (info.audio ? L" | Audio" : L"");
    return info;
}

struct VideoReader::Impl {
    MediaInfo info;
    unsigned width{}, height{};
    double start{}, rate{};
    std::uint64_t index{};
    bool loop{}, ended{};
    std::stop_token lifetime_stop;
    std::unique_ptr<ChildProcess> decoder;
};
VideoReader::VideoReader(const MediaInfo& info, double start, unsigned maximum_edge,
    bool loop, std::stop_token stop) : impl_(std::make_unique<Impl>()) {
    check_stop(stop);
    validate_video(info);
    if (!std::isfinite(start)) throw std::invalid_argument("Video position must be finite.");
    impl_->info = info;
    impl_->start = std::clamp(start, 0., info.last_frame());
    impl_->rate = std::min(30., info.frame_rate);
    impl_->loop = loop;
    impl_->lifetime_stop = stop;
    const auto [w, h] = scaled(info.width, info.height, maximum_edge ? std::min(maximum_edge, 640u) : 640u);
    impl_->width = w;
    impl_->height = h;
    impl_->decoder = std::make_unique<ChildProcess>(find_video_tool(L"ffmpeg"),
        decode_arguments(info, impl_->start, w, h, impl_->rate, loop), false, true, stop);
}
VideoReader::~VideoReader() = default;
VideoReader::VideoReader(VideoReader&&) noexcept = default;
VideoReader& VideoReader::operator=(VideoReader&&) noexcept = default;
double VideoReader::frame_rate() const noexcept { return impl_ ? impl_->rate : 0; }
bool VideoReader::read(Frame& frame, double& position, std::stop_token stop) {
    check_stop(stop);
    check_stop(impl_->lifetime_stop);
    if (impl_->ended) return false;
    frame.resize(impl_->width, impl_->height);
    frame.dpi_x = frame.dpi_y = 96;
    if (!impl_->decoder->read_frame(frame.pixels, stop)) {
        check_stop(impl_->lifetime_stop);
        impl_->decoder->finish(stop);
        impl_->ended = true;
        if (!impl_->index) throw std::runtime_error("No video frames could be decoded.");
        return false;
    }
    check_stop(impl_->lifetime_stop);
    position = impl_->start + static_cast<double>(impl_->index++) / impl_->rate;
    if (impl_->loop) position = std::fmod(position, impl_->info.duration);
    position = std::min(position, impl_->info.last_frame());
    return true;
}
Frame read_video_frame(const MediaInfo& info, double position, unsigned maximum_edge, std::stop_token stop) {
    check_stop(stop);
    validate_video(info);
    if (!std::isfinite(position)) throw std::invalid_argument("Video position must be finite.");
    position = std::clamp(position, 0., info.last_frame());
    const auto [w, h] = scaled(info.width, info.height, maximum_edge);
    ChildProcess decoder(find_video_tool(L"ffmpeg"),
        decode_arguments(info, position, w, h, info.frame_rate, false, true), false, true, stop);
    Frame frame;
    frame.resize(w, h);
    if (!decoder.read_frame(frame.pixels, stop)) {
        decoder.finish(stop);
        throw std::runtime_error("No frame could be decoded at this position.");
    }
    decoder.finish(stop);
    return frame;
}
void export_video(const MediaInfo& info, const fs::path& destination, const Settings& settings,
    int rotation, std::stop_token stop, const std::function<void(double)>& progress) {
    check_stop(stop);
    validate_video(info);
    settings.validate();
    if (rotation != 0 && rotation != 90 && rotation != 180 && rotation != 270)
        throw std::invalid_argument("Rotation must be 0, 90, 180 or 270.");
    guard_original(info.path, destination);
    if (extension(destination) != L".mp4") throw std::runtime_error("Video export supports MP4.");
    TemporaryOutput temporary(destination);
    const auto tool = find_video_tool(L"ffmpeg");
    ChildProcess decoder(tool, decode_arguments(info, 0, info.width, info.height, info.frame_rate, false),
        false, true, stop);
    const std::wstring rotation_filter = rotation == 90 ? L"transpose=clock," :
        rotation == 180 ? L"hflip,vflip," : rotation == 270 ? L"transpose=cclock," : L"";
    ChildProcess encoder_process(tool, {L"-v", L"error", L"-nostdin", L"-y",
        L"-f", L"rawvideo", L"-pixel_format", L"bgra", L"-video_size",
        std::to_wstring(info.width) + L"x" + std::to_wstring(info.height),
        L"-framerate", number(info.frame_rate), L"-i", L"pipe:0",
        L"-i", fs::absolute(info.path).native(), L"-map", L"0:v:0", L"-map", L"1:a:0?",
        L"-map_metadata", L"-1", L"-map_chapters", L"-1", L"-c:v", L"libx264",
        L"-preset", L"fast", L"-crf", L"18", L"-pix_fmt", L"yuv420p",
        L"-vf", rotation_filter + L"pad=ceil(iw/2)*2:ceil(ih/2)*2,setsar=1",
        L"-c:a", L"aac", L"-b:a", L"192k", L"-t", number(info.duration),
        L"-metadata:s:v:0", L"rotate=0", L"-movflags", L"+faststart",
        L"-f", L"mp4", fs::absolute(temporary.path()).native()}, true, false, stop);
    Frame frame;
    frame.resize(info.width, info.height);
    std::vector<std::uint8_t> corrected(frame.pixels.size());
    std::uint64_t count{};
    while (decoder.read_frame(frame.pixels, stop)) {
        process(frame.pixels, corrected, frame.width, frame.height, settings, stop);
        encoder_process.write(corrected, stop);
        ++count;
        if (progress) progress(std::min(.99, static_cast<double>(count) / (info.duration * info.frame_rate)));
    }
    decoder.finish(stop);
    if (!count) throw std::runtime_error("The video contains no decodable frames.");
    encoder_process.close_input();
    encoder_process.finish(stop);
    temporary.publish(destination, stop);
    if (progress) progress(1.);
}

void recycle_file(const fs::path& path) {
    const auto absolute = fs::absolute(path);
    if (!fs::is_regular_file(absolute)) throw std::runtime_error("The source file no longer exists.");
    std::exception_ptr failure;
    std::thread worker([&] {
        try {
            const HRESULT initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
            if (FAILED(initialized)) throw std::runtime_error("Cannot initialize Recycle Bin operation.");
            struct Apartment { ~Apartment() { CoUninitialize(); } } apartment;
            auto check = [](HRESULT result) {
                if (FAILED(result)) throw std::system_error(static_cast<int>(result), std::system_category(),
                    "Move to Recycle Bin (the original was kept)");
            };
            Microsoft::WRL::ComPtr<IFileOperation> operation;
            Microsoft::WRL::ComPtr<IShellItem> item;
            check(CoCreateInstance(CLSID_FileOperation, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&operation)));
            check(SHCreateItemFromParsingName(absolute.c_str(), nullptr, IID_PPV_ARGS(&item)));
            check(operation->SetOperationFlags(FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE |
                FOFX_ADDUNDORECORD | FOF_ALLOWUNDO | FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI));
            check(operation->DeleteItem(item.Get(), nullptr));
            check(operation->PerformOperations());
            BOOL aborted{};
            check(operation->GetAnyOperationsAborted(&aborted));
            if (aborted || fs::exists(absolute)) throw std::runtime_error("The file could not be recycled. The original was kept.");
        } catch (...) { failure = std::current_exception(); }
    });
    worker.join();
    if (failure) std::rethrow_exception(failure);
}
fs::path review_destination(const fs::path& source) {
    const auto folder = fs::absolute(source).parent_path() / L"color_corrected";
    fs::create_directories(folder);
    const auto source_ext = extension(source);
    const auto ext = is_video(source) ? L".mp4" : source_ext == L".jpg" || source_ext == L".jpeg" ? L".jpg" : L".png";
    const auto stem = source.stem().native();
    for (std::uint64_t index = 0; ; ++index) {
        auto candidate = folder / (stem + (index ? L" (" + std::to_wstring(index) + L")" : L"") + ext);
        if (!fs::exists(candidate)) return candidate;
    }
}
std::vector<MediaInfo> list_folder(const fs::path& folder, std::stop_token stop) {
    check_stop(stop);
    std::vector<MediaInfo> result;
    for (const auto& entry : fs::directory_iterator(folder)) {
        check_stop(stop);
        if (entry.is_regular_file() && (is_photo(entry.path()) || is_video(entry.path()))) {
            MediaInfo info;
            info.path = fs::absolute(entry.path());
            info.video = is_video(entry.path());
            result.push_back(std::move(info));
        }
    }
    std::sort(result.begin(), result.end(), [](const MediaInfo& a, const MediaInfo& b) {
        const auto x = lower(a.path.filename().native()), y = lower(b.path.filename().native());
        return x == y ? a.path.native() < b.path.native() : x < y;
    });
    return result;
}
}
