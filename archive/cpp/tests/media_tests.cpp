#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <seaclear/media.hpp>
#include "..\src\process.hpp"
#include <windows.h>
#include <objidl.h>
#include <gdiplus.h>
#include <shellapi.h>
#include <shobjidl.h>
#include <shlguid.h>
#include <wrl/client.h>
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstring>
#include <fstream>
#include <iostream>
#include <iterator>
#include <limits>
#include <memory>
#include <stdexcept>
#include <string>
#include <thread>

namespace {
using namespace seaclear;
void require(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}
template<class F> void rejects(F&& action, const char* message) {
    bool failed{};
    try { action(); } catch (const std::exception&) { failed = true; }
    require(failed, message);
}
void ok(Gdiplus::Status status) { require(status == Gdiplus::Ok, "GDI+ fixture operation failed."); }
struct Fixtures {
    fs::path directory;
    Fixtures() {
        GUID guid{};
        require(SUCCEEDED(CoCreateGuid(&guid)), "Cannot create fixture identity.");
        std::array<wchar_t, 40> text{};
        StringFromGUID2(guid, text.data(), static_cast<int>(text.size()));
        directory = fs::absolute(fs::path(L"cpp") / L"build" / (L"media-fixtures-" + std::wstring(text.data())));
        fs::create_directories(directory);
    }
    ~Fixtures() { std::error_code error; fs::remove_all(directory, error); }
    fs::path operator/(const wchar_t* name) const { return directory / name; }
};
CLSID codec(const wchar_t* mime) {
    UINT count{}, size{};
    ok(Gdiplus::GetImageEncodersSize(&count, &size));
    std::vector<std::uintptr_t> bytes((size + sizeof(std::uintptr_t) - 1) / sizeof(std::uintptr_t));
    auto* codecs = reinterpret_cast<Gdiplus::ImageCodecInfo*>(bytes.data());
    ok(Gdiplus::GetImageEncoders(count, size, codecs));
    for (UINT i = 0; i != count; ++i) if (std::wcscmp(codecs[i].MimeType, mime) == 0) return codecs[i].Clsid;
    throw std::runtime_error("Missing fixture image encoder.");
}
void save_photo(const fs::path& path, Frame& frame, const wchar_t* mime = L"image/png") {
    Gdiplus::Bitmap image(frame.width, frame.height, static_cast<INT>(frame.width * 4),
        PixelFormat32bppARGB, frame.pixels.data());
    ok(image.SetResolution(static_cast<float>(frame.dpi_x), static_cast<float>(frame.dpi_y)));
    const auto encoder = codec(mime);
    ok(image.Save(path.c_str(), &encoder));
}
std::vector<std::uint8_t> bytes(const fs::path& path) {
    std::ifstream file(path, std::ios::binary);
    return {std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
}
void write_bytes(const fs::path& path, const std::vector<std::uint8_t>& data) {
    std::ofstream file(path, std::ios::binary);
    file.write(reinterpret_cast<const char*>(data.data()), static_cast<std::streamsize>(data.size()));
    require(static_cast<bool>(file), "Cannot write fixture.");
}
void insert_orientation(const fs::path& original, const fs::path& target, unsigned direction) {
    auto jpeg = bytes(original);
    require(jpeg.size() > 2 && jpeg[0] == 255 && jpeg[1] == 216, "Invalid JPEG fixture.");
    // Minimal EXIF/TIFF IFD containing the standard orientation SHORT.
    const std::array<std::uint8_t, 36> exif{255,225,0,34,'E','x','i','f',0,0,
        'I','I',42,0,8,0,0,0,1,0,18,1,3,0,1,0,0,0,
        static_cast<std::uint8_t>(direction),0,0,0,0,0,0,0};
    jpeg.insert(jpeg.begin() + 2, exif.begin(), exif.end());
    write_bytes(target, jpeg);
}
void put_big(std::vector<std::uint8_t>& data, std::size_t offset, std::uint32_t value) {
    for (unsigned i = 0; i != 4; ++i) data[offset + i] = static_cast<std::uint8_t>(value >> (24 - i * 8));
}
std::vector<std::uint8_t> linear_rgb_profile() {
    constexpr unsigned tags = 9;
    std::vector<std::uint8_t> profile(132 + tags * 12);
    auto signature = [&](std::size_t offset, const char* text) { std::memcpy(profile.data() + offset, text, 4); };
    put_big(profile, 8, 0x02100000);
    signature(12, "mntr");
    signature(16, "RGB ");
    signature(20, "XYZ ");
    profile[24] = 7; profile[25] = 234; profile[27] = 1; profile[29] = 1;
    signature(36, "acsp");
    signature(40, "MSFT");
    put_big(profile, 64, 1);
    put_big(profile, 68, 0x0000f6d6);
    put_big(profile, 72, 0x00010000);
    put_big(profile, 76, 0x0000d32d);
    put_big(profile, 128, tags);
    unsigned tag{};
    auto add = [&](const char* name, const std::vector<std::uint8_t>& contents) {
        while (profile.size() % 4) profile.push_back(0);
        const auto offset = static_cast<std::uint32_t>(profile.size());
        signature(132 + tag * 12, name);
        put_big(profile, 136 + tag * 12, offset);
        put_big(profile, 140 + tag * 12, static_cast<std::uint32_t>(contents.size()));
        profile.insert(profile.end(), contents.begin(), contents.end());
        ++tag;
    };
    auto xyz = [&](const char* name, double x, double y, double z) {
        std::vector<std::uint8_t> contents(20);
        std::memcpy(contents.data(), "XYZ ", 4);
        put_big(contents, 8, static_cast<std::uint32_t>(std::lround(x * 65536)));
        put_big(contents, 12, static_cast<std::uint32_t>(std::lround(y * 65536)));
        put_big(contents, 16, static_cast<std::uint32_t>(std::lround(z * 65536)));
        add(name, contents);
    };
    xyz("wtpt", .9642, 1, .8249);
    xyz("rXYZ", .4360747, .2225045, .0139322);
    xyz("gXYZ", .3850649, .7168786, .0971045);
    xyz("bXYZ", .1430804, .0606169, .7141733);
    std::vector<std::uint8_t> curve(14);
    std::memcpy(curve.data(), "curv", 4);
    put_big(curve, 8, 1);
    curve[12] = 1;
    add("rTRC", curve); add("gTRC", curve); add("bTRC", curve);
    const std::string description = "SeaClear generated linear RGB";
    std::vector<std::uint8_t> desc(12 + description.size() + 1 + 8 + 70);
    std::memcpy(desc.data(), "desc", 4);
    put_big(desc, 8, static_cast<std::uint32_t>(description.size() + 1));
    std::memcpy(desc.data() + 12, description.c_str(), description.size() + 1);
    add("desc", desc);
    std::vector<std::uint8_t> copyright(40);
    std::memcpy(copyright.data(), "text", 4);
    std::memcpy(copyright.data() + 8, "Generated locally for testing", 28);
    add("cprt", copyright);
    put_big(profile, 0, static_cast<std::uint32_t>(profile.size()));
    return profile;
}
void tag_tiff_profile(const fs::path& source, const fs::path& target) {
    auto data = bytes(source);
    require(data.size() > 8 && data[0] == 'I' && data[1] == 'I', "Unexpected TIFF fixture byte order.");
    auto get = [&](std::size_t offset, unsigned length) {
        std::uint32_t value{};
        for (unsigned i = 0; i != length; ++i) value |= static_cast<std::uint32_t>(data.at(offset + i)) << (i * 8);
        return value;
    };
    auto put = [&](std::size_t offset, std::uint32_t value, unsigned length) {
        for (unsigned i = 0; i != length; ++i) data.at(offset + i) = static_cast<std::uint8_t>(value >> (i * 8));
    };
    const auto old_ifd = get(4, 4), count = get(old_ifd, 2);
    std::vector<std::array<std::uint8_t, 12>> entries(count + 1);
    for (unsigned i = 0; i != count; ++i)
        std::copy_n(data.begin() + old_ifd + 2 + i * 12, 12, entries[i].begin());
    const auto profile = linear_rgb_profile();
    while (data.size() % 4) data.push_back(0);
    const auto profile_offset = static_cast<std::uint32_t>(data.size());
    data.insert(data.end(), profile.begin(), profile.end());
    auto& icc = entries.back();
    icc[0] = 0x73; icc[1] = 0x87; icc[2] = 7;
    for (unsigned i = 0; i != 4; ++i) {
        icc[4 + i] = static_cast<std::uint8_t>(profile.size() >> (i * 8));
        icc[8 + i] = static_cast<std::uint8_t>(profile_offset >> (i * 8));
    }
    std::sort(entries.begin(), entries.end(), [](const auto& a, const auto& b) {
        return (a[0] | (a[1] << 8)) < (b[0] | (b[1] << 8));
    });
    const auto new_ifd = static_cast<std::uint32_t>(data.size());
    data.resize(data.size() + 2 + entries.size() * 12 + 4);
    put(4, new_ifd, 4);
    put(new_ifd, static_cast<std::uint32_t>(entries.size()), 2);
    for (std::size_t i = 0; i != entries.size(); ++i)
        std::copy(entries[i].begin(), entries[i].end(), data.begin() + new_ifd + 2 + i * 12);
    write_bytes(target, data);
}
Frame patterned(unsigned width = 17, unsigned height = 11) {
    Frame frame;
    frame.resize(width, height);
    frame.dpi_x = 144;
    frame.dpi_y = 120;
    for (unsigned y = 0; y != height; ++y) for (unsigned x = 0; x != width; ++x) {
        const auto i = (static_cast<std::size_t>(y) * width + x) * 4;
        frame.pixels[i] = static_cast<std::uint8_t>(20 + (x * 7) % 180);
        frame.pixels[i + 1] = static_cast<std::uint8_t>(35 + (y * 9) % 180);
        frame.pixels[i + 2] = static_cast<std::uint8_t>(200 - (x * 3 + y * 2) % 150);
        frame.pixels[i + 3] = static_cast<std::uint8_t>((x + y) % 4 * 85);
    }
    return frame;
}
void photo_tests(const Fixtures& f) {
    auto original = patterned();
    const auto source = f / L"alpha source.png";
    save_photo(source, original);
    const auto original_bytes = bytes(source);
    const auto loaded = load_photo(source, 0);
    require(loaded.width == original.width && loaded.height == original.height, "Photo dimensions changed.");
    require(loaded.pixels == original.pixels, "PNG load did not preserve BGRA and alpha.");
    require(std::abs(loaded.dpi_x - 144) < .1 && std::abs(loaded.dpi_y - 120) < .1, "Photo DPI lost.");
    export_photo(source, f / L"neutral.png", Settings::neutral());
    const auto saved = load_photo(f / L"neutral.png", 0);
    require(saved.pixels == loaded.pixels, "Neutral full-resolution PNG export changed pixels.");
    require(std::abs(saved.dpi_x - loaded.dpi_x) < .1 && std::abs(saved.dpi_y - loaded.dpi_y) < .1,
        "PNG export lost DPI.");
    export_photo(source, f / L"rotated.png", Settings::neutral(), 90);
    const auto rotated = load_photo(f / L"rotated.png", 0);
    require(rotated.pixels == rotate(loaded, 90).pixels && rotated.width == loaded.height,
        "Photo export rotation or transparency incorrect.");
    Settings graded = Settings::neutral();
    graded.exposure = 1;
    graded.gain = {1.6, 1.3, 1.1};
    std::vector<std::uint8_t> unprotected;
    for (const bool protect : {false, true}) {
        graded.protect_highlights = protect;
        const auto destination = f / (protect ? L"protected-\u6d77\u8272-\u03bb.png" : L"unprotected-\u6d77\u8272-\u03bb.png");
        export_photo(source, destination, graded);
        const auto actual = load_photo(destination, 0);
        require(actual.pixels == correct(loaded, graded).pixels, "Photo export did not use the core protection setting.");
        for (std::size_t i = 3; i < actual.pixels.size(); i += 4)
            require(actual.pixels[i] == loaded.pixels[i], "Graded photo export changed transparency.");
        if (!protect) unprotected = actual.pixels;
        else require(actual.pixels != unprotected, "Highlight protection had no effect on photo export.");
    }
    const auto unicode_source = f / L"\u6d77\u5e95-\u00e9-\u03bb.png";
    save_photo(unicode_source, original);
    require(load_photo(unicode_source, 0).pixels == loaded.pixels &&
        probe_media(unicode_source).width == loaded.width, "Non-ASCII photo path failed.");
    export_photo(unicode_source, f / L"\u4fee\u6b63-\u00e9.png", Settings::neutral());
    auto gray = patterned(8, 8);
    for (std::size_t i = 0; i < gray.pixels.size(); i += 4) {
        gray.pixels[i] = gray.pixels[i + 1] = gray.pixels[i + 2] = 128;
        gray.pixels[i + 3] = i == 0 ? 255 : static_cast<std::uint8_t>((i / 4) % 4 * 85);
    }
    save_photo(f / L"linear-untagged.tiff", gray, L"image/tiff");
    tag_tiff_profile(f / L"linear-untagged.tiff", f / L"linear-tagged.tiff");
    const auto managed = load_photo(f / L"linear-tagged.tiff", 0);
    require(managed.pixels[0] >= 184 && managed.pixels[0] <= 191 &&
        managed.pixels[1] >= 184 && managed.pixels[1] <= 191 &&
        managed.pixels[2] >= 184 && managed.pixels[2] <= 191, "Embedded linear ICC profile was not converted to sRGB.");
    for (std::size_t i = 3; i < managed.pixels.size(); i += 4)
        require(managed.pixels[i] == gray.pixels[i], "ICC color conversion changed transparency.");
    export_photo(f / L"linear-tagged.tiff", f / L"icc-srgb.png", Settings::neutral());
    require(load_photo(f / L"icc-srgb.png", 0).pixels == managed.pixels, "ICC converted PNG export changed colors.");
    export_photo(source, f / L"quality.jpg", Settings::neutral());
    require(probe_media(f / L"quality.jpg").width == original.width, "JPEG export failed.");
    rejects([&] { export_photo(source, source, Settings::neutral()); }, "Export overwrote source.");
    const auto link = f / L"source-hardlink.png";
    fs::create_hard_link(source, link);
    rejects([&] { export_photo(source, link, Settings::neutral()); }, "Export allowed a source hard link.");
    require(bytes(source) == original_bytes, "Original photo bytes changed.");
    const auto existing = f / L"existing.png";
    write_bytes(existing, {1,2,3,4});
    std::stop_source cancellation;
    cancellation.request_stop();
    rejects([&] { export_photo(source, existing, Settings::neutral(), 0, cancellation.get_token()); },
        "Canceled photo export succeeded.");
    require(bytes(existing) == std::vector<std::uint8_t>({1,2,3,4}), "Canceled photo export replaced output.");
    rejects([&] { export_photo(source, existing, Settings::neutral()); }, "Photo export overwrote an existing destination.");
    require(bytes(existing) == std::vector<std::uint8_t>({1,2,3,4}), "Existing destination was damaged.");
    auto large = patterned(1701, 2);
    save_photo(f / L"large.png", large);
    require(load_photo(f / L"large.png").width == 1600, "Default photo preview is not bounded to 1600.");
    export_photo(f / L"large.png", f / L"large-full.png", Settings::neutral());
    require(load_photo(f / L"large-full.png", 0).width == 1701, "Export used preview resolution.");
    auto opaque = patterned(13, 9);
    for (std::size_t i = 3; i < opaque.pixels.size(); i += 4) opaque.pixels[i] = 255;
    save_photo(f / L"base.jpg", opaque, L"image/jpeg");
    const auto base = load_photo(f / L"base.jpg", 0);
    for (unsigned orientation = 2; orientation <= 8; ++orientation) {
        const auto path = f.directory / (L"orientation-" + std::to_wstring(orientation) + L".jpg");
        insert_orientation(f / L"base.jpg", path, orientation);
        const auto actual = load_photo(path, 0);
        require(actual.width == (orientation >= 5 ? base.height : base.width), "EXIF orientation width incorrect.");
        require(actual.height == (orientation >= 5 ? base.width : base.height), "EXIF orientation height incorrect.");
        for (unsigned y = 0; y != base.height; ++y) for (unsigned x = 0; x != base.width; ++x) {
            unsigned dx{}, dy{};
            switch (orientation) {
            case 2: dx = base.width - 1 - x; dy = y; break;
            case 3: dx = base.width - 1 - x; dy = base.height - 1 - y; break;
            case 4: dx = x; dy = base.height - 1 - y; break;
            case 5: dx = y; dy = x; break;
            case 6: dx = base.height - 1 - y; dy = x; break;
            case 7: dx = base.height - 1 - y; dy = base.width - 1 - x; break;
            default: dx = y; dy = base.width - 1 - x; break;
            }
            const auto from = (static_cast<std::size_t>(y) * base.width + x) * 4;
            const auto to = (static_cast<std::size_t>(dy) * actual.width + dx) * 4;
            require(std::equal(base.pixels.begin() + from, base.pixels.begin() + from + 4,
                actual.pixels.begin() + to), "EXIF orientation pixel placement incorrect.");
        }
        require(probe_media(path).width == actual.width, "EXIF metadata dimensions disagree with decode.");
    }
    for (auto [name, mime] : {std::pair{L"image.tiff", L"image/tiff"}, {L"image.bmp", L"image/bmp"}}) {
        save_photo(f / name, opaque, mime);
        require(load_photo(f / name, 0).width == opaque.width, "TIFF/BMP decode failed.");
    }
    fs::create_directory(f / L"subfolder");
    save_photo(f.directory / L"subfolder" / L"excluded.png", opaque);
    write_bytes(f / L"ignored.txt", {});
    const auto listed = list_folder(f.directory);
    require(!listed.empty(), "Folder media list empty.");
    for (const auto& item : listed)
        require(item.path.parent_path() == f.directory && item.path.extension() != L".txt", "Folder list included unsupported/subfolder files.");
    const auto first = review_destination(source);
    require(first.parent_path().filename() == L"color_corrected" && first.extension() == L".png",
        "Review destination format/folder incorrect.");
    write_bytes(first, {1});
    const auto second = review_destination(source);
    require(second.filename() == L"alpha source (1).png", "Review destination did not number collision.");
    std::cout << "Photo media tests passed.\n";
}
void run_tool(const fs::path& tool, std::vector<std::wstring> arguments) {
    detail::ChildProcess child(tool, arguments);
    child.finish();
}
void video_tests(const Fixtures& f) {
    fs::path ffmpeg, ffprobe;
    try { ffmpeg = find_video_tool(L"ffmpeg"); ffprobe = find_video_tool(L"ffprobe"); }
    catch (const std::exception& e) { std::cout << "SKIP video media tests: " << e.what() << '\n'; return; }
    const auto source = f / L"-quoted ' space & unicode-\u03bb.mp4";
    run_tool(ffmpeg, {L"-v", L"error", L"-nostdin", L"-f", L"lavfi", L"-i",
        L"testsrc2=size=32x18:rate=6:duration=2", L"-f", L"lavfi", L"-i",
        L"sine=frequency=440:sample_rate=44100:duration=2", L"-c:v", L"libx264",
        L"-pix_fmt", L"yuv420p", L"-c:a", L"aac", L"-metadata", L"title=quoted \"value\" trailing\\",
        L"-shortest", source.native()});
    const auto source_bytes = bytes(source);
    const auto info = probe_media(source);
    require(info.width == 32 && info.height == 18 && info.audio && std::abs(info.duration - 2) < .1 &&
        std::abs(info.frame_rate - 6) < .001, "Video probe dimensions/rate/duration/audio incorrect.");
    detail::ChildProcess quote_probe(ffprobe, {L"-v", L"error", L"-show_entries", L"format_tags=title", L"-of",
        L"default=nw=1", L"-i", source.native()});
    quote_probe.finish();
    require(quote_probe.output().find("quoted \"value\" trailing\\") != std::string::npos, "Windows argv quoting corrupted quotes/backslashes.");
    require(detail::quote_argument(L"") == L"\"\"" &&
        detail::quote_argument(L"x\\") == L"\"x\\\\\"", "Windows argv quoting edge cases incorrect.");
    const auto first = read_video_frame(info, 0, 0);
    require(first.width == 32 && first.height == 18, "Full video frame size incorrect.");
    require(read_video_frame(info, .5, 16).width == 16, "Video preview size incorrect.");
    rejects([&] { read_video_frame(info, std::numeric_limits<double>::quiet_NaN()); }, "Nonfinite seek accepted.");
    std::vector<std::vector<std::uint8_t>> sequence;
    {
        VideoReader reader(info, 0, 640, false);
        Frame frame;
        double position{}, last = -1;
        std::uint8_t* allocation{};
        while (reader.read(frame, position)) {
            require(position > last, "Finite streaming positions are not monotonic.");
            last = position;
            if (!allocation) allocation = frame.pixels.data();
            else require(allocation == frame.pixels.data(), "VideoReader did not reuse caller buffer.");
            sequence.push_back(frame.pixels);
        }
        require(!reader.read(frame, position), "Finite reader did not stay at EOF.");
    }
    require(sequence.size() == 12 && sequence.front() == first.pixels, "Finite video frame count/order incorrect.");
    {
        VideoReader reader(info, 0, 640, true);
        Frame frame;
        double position{};
        for (std::size_t i = 0; i < sequence.size() * 3; ++i) {
            require(reader.read(frame, position), "Looped reader reached EOF.");
            require(frame.pixels == sequence[i % sequence.size()], "Looped reader skipped/reordered frames at boundary.");
            require(std::abs(position - (i % sequence.size()) / 6.) < .001, "Looped display position incorrect.");
        }
    }
    {
        VideoReader reader(info, .5, 640, true);
        Frame frame;
        double position{};
        for (std::size_t i = 0; i < sequence.size() * 2; ++i) {
            require(reader.read(frame, position), "Seeked loop reader reached EOF.");
            require(frame.pixels == sequence[(i + 3) % sequence.size()], "Seeked loop restarted at the wrong frame.");
        }
    }
    {
        std::stop_source stop;
        VideoReader reader(info, 0, 640, true, stop.get_token());
        Frame frame;
        double position{};
        require(reader.read(frame, position), "Cancelable reader produced no first frame.");
        stop.request_stop();
        rejects([&] { reader.read(frame, position); }, "Lifetime cancellation did not stop streaming.");
    }
    {
        VideoReader reader(info, 0, 640, true);
        Frame frame;
        double position{};
        std::stop_source stop;
        std::jthread cancel([&] { std::this_thread::sleep_for(std::chrono::milliseconds(20)); stop.request_stop(); });
        rejects([&] { while (reader.read(frame, position, stop.get_token())) {} },
            "Read cancellation did not interrupt pipe reads.");
    }
    const auto corrected = f / L"corrected.mp4";
    Settings settings = Settings::neutral();
    settings.protect_highlights = true;
    export_video(info, corrected, settings, 90);
    const auto output = probe_media(corrected);
    require(output.width == 18 && output.height == 32 && output.audio &&
        std::abs(output.duration - info.duration) < .2, "Video export rotation/audio/duration incorrect.");
    const auto highlight_source = f / L"\u6d77\u8272-highlights.mp4";
    run_tool(ffmpeg, {L"-v", L"error", L"-nostdin", L"-f", L"lavfi", L"-i",
        L"color=c=0xEEEEEE:size=16x16:rate=5:duration=0.4", L"-c:v", L"libx264",
        L"-qp", L"0", highlight_source.native()});
    const auto highlight_info = probe_media(highlight_source);
    const auto highlight_frame = read_video_frame(highlight_info, 0, 0);
    settings.exposure = .8;
    std::uint8_t unprotected_highlight{};
    for (const bool protect : {false, true}) {
        settings.protect_highlights = protect;
        const auto destination = f / (protect ? L"\u4fee\u6b63-protected.mp4" : L"\u4fee\u6b63-unprotected.mp4");
        export_video(highlight_info, destination, settings);
        const auto actual = read_video_frame(probe_media(destination), 0, 0);
        const auto expected = correct(highlight_frame, settings);
        require(std::abs(static_cast<int>(actual.pixels[0]) - expected.pixels[0]) <= 4,
            "Video export did not use the core protection setting.");
        if (!protect) unprotected_highlight = actual.pixels[0];
        else require(unprotected_highlight > actual.pixels[0] + 4, "Video highlight protection was not encoded.");
    }
    rejects([&] { export_video(info, source, settings); }, "Video original overwrite allowed.");
    const auto existing = f / L"existing.mp4";
    write_bytes(existing, {9,8,7});
    std::stop_source stop;
    rejects([&] {
        export_video(info, existing, settings, 0, stop.get_token(), [&](double) { stop.request_stop(); });
    }, "Mid-export cancellation was ignored.");
    require(bytes(existing) == std::vector<std::uint8_t>({9,8,7}) && bytes(source) == source_bytes,
        "Canceled export changed destination/source.");
    const auto portrait = f / L"portrait.mp4";
    run_tool(ffmpeg, {L"-v", L"error", L"-nostdin", L"-display_rotation", L"90", L"-i", source.native(),
        L"-c", L"copy", portrait.native()});
    const auto portrait_info = probe_media(portrait);
    require(portrait_info.width == 18 && portrait_info.height == 32, "Source rotation not normalized in probe.");
    require(read_video_frame(portrait_info, 0, 0).width == 18, "Source rotation not normalized in decoder.");
    export_video(portrait_info, f / L"portrait-export.mp4", Settings::neutral());
    const auto portrait_export = probe_media(f / L"portrait-export.mp4");
    require(portrait_export.width == 18 && portrait_export.height == 32, "Portrait export applied rotation twice.");
    const auto sar = f / L"sar.mkv";
    run_tool(ffmpeg, {L"-v", L"error", L"-nostdin", L"-f", L"lavfi", L"-i",
        L"testsrc=size=15x17:rate=5:duration=1", L"-vf", L"setsar=2", L"-c:v", L"ffv1", sar.native()});
    const auto sar_info = probe_media(sar);
    require(sar_info.width == 30 && sar_info.height == 17, "Sample aspect ratio not normalized.");
    export_video(sar_info, f / L"sar-export.mp4", Settings::neutral());
    const auto sar_export = probe_media(f / L"sar-export.mp4");
    require(sar_export.width == 30 && sar_export.height == 18 && !sar_export.audio, "Odd dimensions were not minimally padded.");
    for (const auto* transfer : {L"smpte2084", L"arib-std-b67"}) {
        const auto hdr = f.directory / (std::wstring(transfer) + L".mp4");
        run_tool(ffmpeg, {L"-v", L"error", L"-nostdin", L"-i", source.native(), L"-an",
            L"-vf", L"setparams=color_trc=" + std::wstring(transfer) + L":color_primaries=bt2020:colorspace=bt2020nc",
            L"-c:v", L"libx264", hdr.native()});
        rejects([&] { probe_media(hdr); }, "HDR PQ/HLG video accepted.");
    }
    const auto fast = f / L"fast.mp4";
    run_tool(ffmpeg, {L"-v", L"error", L"-nostdin", L"-f", L"lavfi", L"-i",
        L"testsrc2=size=720x32:rate=60:duration=0.2", L"-c:v", L"libx264", fast.native()});
    VideoReader fast_reader(probe_media(fast), 0, 1600, false);
    Frame frame;
    double position{};
    require(fast_reader.frame_rate() == 30 && fast_reader.read(frame, position) && frame.width == 640,
        "Playback resolution/rate limits ignored.");
    rejects([&] {
        detail::ChildProcess oversized(ffmpeg, {L"-v", L"error", L"-nostdin", L"-f", L"lavfi",
            L"-i", L"color=size=640x640", L"-frames:v", L"1", L"-pix_fmt", L"bgra",
            L"-f", L"rawvideo", L"pipe:1"});
        oversized.finish();
    }, "Subprocess stdout size limit was not enforced.");
    for (const auto& entry : fs::directory_iterator(f.directory))
        require(entry.path().extension() != L".partial", "Export left a partial output.");
    std::cout << "Video media tests passed.\n";
}
Microsoft::WRL::ComPtr<IShellItem> recycled_fixture_item(const fs::path& fixture) {
    using Microsoft::WRL::ComPtr;
    ComPtr<IShellItem> bin;
    const auto created = SHCreateItemFromParsingName(
        L"::{645FF040-5081-101B-9F08-00AA002F954E}", nullptr, IID_PPV_ARGS(&bin));
    require(SUCCEEDED(created), "Cannot inspect Recycle Bin to verify fixture recycling.");
    ComPtr<IEnumShellItems> items;
    require(SUCCEEDED(bin->BindToHandler(nullptr, BHID_EnumItems, IID_PPV_ARGS(&items))),
        "Cannot enumerate Recycle Bin to verify fixture recycling.");
    for (;;) {
        ComPtr<IShellItem> item;
        const HRESULT next = items->Next(1, &item, nullptr);
        if (next == S_FALSE) return {};
        require(next == S_OK, "Recycle Bin enumeration failed.");
        wchar_t* raw{};
        if (SUCCEEDED(item->GetDisplayName(SIGDN_NORMALDISPLAY, &raw))) {
            std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> display(raw, CoTaskMemFree);
            const std::wstring_view name(display.get());
            const auto without_extension = fixture.parent_path() / fixture.stem();
            if (name == fixture.native() || name == without_extension.native() ||
                name == fixture.filename().native() || name == fixture.stem().native()) return item;
        }
    }
}
void restore_recycled_fixture(IShellItem* item, const fs::path& fixture) {
    using Microsoft::WRL::ComPtr;
    wchar_t* raw{};
    require(SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &raw)), "Cannot identify recycled fixture bytes for safe cleanup.");
    std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> recycled_path(raw, CoTaskMemFree);
    const std::vector<std::uint8_t> expected{83,101,97,67,108,101,97,114};
    require(bytes(fs::path(recycled_path.get())) == expected, "Recycled fixture identity check failed; entry was not touched.");
    require(!fs::exists(fixture), "Fixture restore destination already exists; entry was not touched.");
    ComPtr<IShellItem> folder;
    require(SUCCEEDED(SHCreateItemFromParsingName(fixture.parent_path().c_str(), nullptr, IID_PPV_ARGS(&folder))),
        "Cannot identify isolated fixture restore directory.");
    ComPtr<IFileOperation> operation;
    require(SUCCEEDED(CoCreateInstance(CLSID_FileOperation, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&operation))),
        "Cannot create isolated fixture restore operation.");
    require(SUCCEEDED(operation->SetOperationFlags(
        FOFX_EARLYFAILURE | FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI)), "Cannot configure fixture restore.");
    require(SUCCEEDED(operation->MoveItem(item, folder.Get(), fixture.filename().c_str(), nullptr)),
        "Cannot schedule exact fixture restore.");
    require(SUCCEEDED(operation->PerformOperations()), "Cannot restore exact fixture from Recycle Bin.");
    BOOL aborted{};
    require(SUCCEEDED(operation->GetAnyOperationsAborted(&aborted)) && !aborted &&
        fs::is_regular_file(fixture) && bytes(fixture) == expected, "Exact fixture restore was not completed.");
}
void recycle_tests(const Fixtures& fixtures) {
    const auto identity = L"SeaClear-recycle-fixture-" + fixtures.directory.filename().native();
    const auto fixture = fixtures.directory / (identity + L".txt");
    rejects([&] { recycle_file(fixture); }, "Recycling a missing fixture unexpectedly succeeded.");
    require(!fs::exists(fixture), "Missing-file recycling created an entry.");
    write_bytes(fixture, {83,101,97,67,108,101,97,114});
    std::exception_ptr failure;
    bool unavailable{};
    std::jthread worker([&] {
        try {
            APTTYPE type{};
            APTTYPEQUALIFIER qualifier{};
            auto uninitialized_or_implicit_mta = [&] {
                const auto result = CoGetApartmentType(&type, &qualifier);
                return result == CO_E_NOTINITIALIZED || (SUCCEEDED(result) && type == APTTYPE_MTA &&
                    qualifier == APTTYPEQUALIFIER_IMPLICIT_MTA);
            };
            require(uninitialized_or_implicit_mta(), "Recycle test worker unexpectedly has an explicit COM apartment.");
            try { recycle_file(fixture); }
            catch (const std::exception& error) {
                require(fs::is_regular_file(fixture), "Failed recycling removed its fixture.");
                unavailable = true;
                std::cout << "SKIP recycle integration: this location/environment rejected recycling; "
                    << "fixture was preserved: " << error.what() << '\n';
                return;
            }
            require(!fs::exists(fixture), "Successful recycling left its fixture in place.");
            require(uninitialized_or_implicit_mta(), "Recycling explicitly initialized the calling worker's COM apartment.");
            const auto initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
            require(SUCCEEDED(initialized), "Cannot initialize fixture Recycle Bin verification.");
            struct Apartment { ~Apartment() { CoUninitialize(); } } apartment;
            Microsoft::WRL::ComPtr<IShellItem> recycled;
            for (unsigned attempt = 0; attempt != 20 && !recycled; ++attempt) {
                recycled = recycled_fixture_item(fixture);
                if (!recycled) std::this_thread::sleep_for(std::chrono::milliseconds(100));
            }
            require(recycled != nullptr, "Recycled fixture was not found in the Recycle Bin; deletion was not verified as recycling.");
            try {
                rejects([&] { recycle_file(fixture); }, "Recycling the already-recycled fixture unexpectedly succeeded.");
                require(fs::is_directory(fixtures.directory), "Missing-file recycling damaged the fixture directory.");
            } catch (...) {
                restore_recycled_fixture(recycled.Get(), fixture);
                throw;
            }
            restore_recycled_fixture(recycled.Get(), fixture);
            require(!recycled_fixture_item(fixture), "Restored fixture still appears in the Recycle Bin.");
        } catch (...) { failure = std::current_exception(); }
    });
    worker.join();
    if (failure) std::rethrow_exception(failure);
    if (!unavailable) std::cout << "Recycle fixture test passed: std::jthread/STA, bin verified, missing paths safe, exact fixture restored for local cleanup.\n";
}
}

void run_media_tests() {
    seaclear::GdiPlusSession session;
    Fixtures fixtures;
    photo_tests(fixtures);
    video_tests(fixtures);
    recycle_tests(fixtures);
}
