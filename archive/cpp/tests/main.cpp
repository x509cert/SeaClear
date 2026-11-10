#include "seaclear/core.hpp"
#include "seaclear/media.hpp"
#include "seaclear/engine.hpp"
#include "win.hpp"
#include <windows.h>
#include <objidl.h>
#include <gdiplus.h>
#include <chrono>
#include <cmath>
#include <iostream>
#include <stdexcept>
#include <string_view>
#include <thread>

void run_core_tests();
void run_core_benchmark();
void run_media_tests();
namespace {
bool create_video_fixture(const seaclear::fs::path& destination) {
    seaclear::fs::path tool;
    try { tool = seaclear::find_video_tool(L"ffmpeg"); }
    catch (const std::exception&) { std::cout << "SKIP engine video: FFmpeg is unavailable.\n"; return false; }
    std::wstring command = L"\"" + tool.wstring() + L"\" -v error -f lavfi -i testsrc2=size=1280x720:rate=6 -t 2 -c:v libx264 -pix_fmt yuv420p \""
        + destination.wstring() + L"\"";
    STARTUPINFOW startup{sizeof(startup)}; PROCESS_INFORMATION child{};
    if (!CreateProcessW(tool.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &startup, &child))
        throw std::runtime_error("Cannot launch the isolated engine video fixture generator.");
    seaclear::unique_resource<HANDLE, CloseHandle> process(child.hProcess), thread(child.hThread);
    if (WaitForSingleObject(process.get(), 30000) != WAIT_OBJECT_0) {
        TerminateProcess(process.get(), 1); WaitForSingleObject(process.get(), 3000);
        throw std::runtime_error("Engine fixture generation timed out.");
    }
    DWORD code{}; GetExitCodeProcess(process.get(), &code);
    if (code) throw std::runtime_error("FFmpeg could not generate the engine video fixture.");
    return true;
}
void run_engine_tests() {
    using namespace seaclear;
    wchar_t temporary[MAX_PATH]{}; GetTempPathW(MAX_PATH, temporary);
    fs::path directory = fs::path(temporary) / (L"SeaClearCpp-engine-" + std::to_wstring(GetCurrentProcessId())
        + L"-" + std::to_wstring(GetTickCount64()));
    if (!fs::create_directory(directory)) throw std::runtime_error("Cannot create isolated engine test directory.");
    struct Cleanup { fs::path path; ~Cleanup() { std::error_code error; fs::remove_all(path, error); } } cleanup{directory};
    Gdiplus::Bitmap image(96, 64, PixelFormat32bppARGB);
    for (UINT y = 0; y < 64; ++y) for (UINT x = 0; x < 96; ++x)
        image.SetPixel(x, y, Gdiplus::Color(255, static_cast<BYTE>(x * 2 + 20), static_cast<BYTE>(y * 3 + 20), 160));
    CLSID png{0x557cf406, 0x1a04, 0x11d3, {0x9a,0x73,0x00,0x00,0xf8,0x1e,0xf3,0x2e}};
    if (image.Save((directory / L"source.png").c_str(), &png) != Gdiplus::Ok) throw std::runtime_error("Cannot save engine fixture.");
    std::mutex mutex; std::condition_variable cv; Engine engine([&] { cv.notify_all(); });
    auto wait = [&](auto condition) {
        auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(15);
        std::unique_lock lock(mutex);
        while (!condition()) {
            if (std::chrono::steady_clock::now() >= deadline) throw std::runtime_error("Native engine operation timed out.");
            cv.wait_for(lock, std::chrono::milliseconds(20));
        }
    };
    engine.open(directory / L"source.png");
    wait([&] { return engine.state().loaded && !engine.state().loading; });
    std::shared_ptr<const Display> display;
    wait([&] { if (auto latest = engine.take_display()) display = std::move(latest); return display != nullptr; });
    auto original = display->original;
    for (int i = 0; i < 80; ++i) {
        Settings settings; settings.exposure = (i % 7 - 3) * .2;
        engine.set_settings(settings);
        wait([&] {
            if (auto latest = engine.take_display()) {
                display = std::move(latest);
                return display->corrected.pixels == correct(*original, settings).pixels;
            }
            return false;
        });
    }
    engine.auto_rgb(display->original);
    wait([&] { return !engine.state().fitting; });
    if (!engine.state().settings.protect_highlights) throw std::runtime_error("Engine did not apply Auto RGB.");
    engine.set_rotation(90); engine.scopes(true, true, false);
    wait([&] {
        if (auto latest = engine.take_display()) display = std::move(latest);
        return display->rotation == 90 && display->scopes_valid;
    });
    engine.open(directory / L"missing.png");
    wait([&] { return !engine.state().loading; });
    if (!engine.state().loaded || engine.state().media.path != fs::absolute(directory / L"source.png"))
        throw std::runtime_error("Failed open discarded the previous media.");
    Settings preserved = engine.state().settings; preserved.exposure = .35;
    engine.set_settings(preserved);
    wait([&] {
        if (auto latest = engine.take_display()) display = std::move(latest);
        return display->rotation == 90 && display->original == original && display->corrected.pixels == correct(*original, preserved).pixels;
    });
    engine.auto_rgb(display->original); engine.open(directory / L"also-missing.png");
    wait([&] { return !engine.state().loading && !engine.state().fitting; });
    if (!engine.state().loaded || engine.state().rotation != 90) throw std::runtime_error("Canceling Auto RGB lost the preserved photo.");
    if (create_video_fixture(directory / L"loop.mp4")) {
        engine.open(directory / L"loop.mp4");
        wait([&] { return engine.state().loaded && !engine.state().loading && engine.state().media.video; });
        double previous_position = -1, loop_gap = 0;
        auto previous_time = std::chrono::steady_clock::now();
        bool looped = false;
        wait([&] {
            if (auto latest = engine.take_display(); latest && latest->media_version == engine.state().media_version) {
                display = std::move(latest);
                auto now = std::chrono::steady_clock::now();
                if (previous_position > display->position + .5) {
                    loop_gap = std::chrono::duration<double>(now - previous_time).count(); looped = true;
                }
                previous_position = display->position; previous_time = now;
            }
            return looped;
        });
        if (loop_gap > .75) throw std::runtime_error("Native video looping stalled between clips.");
        if (display->original->width != 640) throw std::runtime_error("Playing video did not use the bounded preview resolution.");
        auto version = display->settings_version;
        engine.auto_rgb(display->original);
        wait([&] { return !engine.state().fitting; });
        Settings fitted = engine.state().settings;
        if (!engine.state().playing || !fitted.protect_highlights) throw std::runtime_error("Live video Auto RGB interrupted playback.");
        wait([&] {
            if (auto latest = engine.take_display()) display = std::move(latest);
            return display->settings_version > version && display->corrected.pixels == correct(*display->original, fitted).pixels;
        });
        for (int i = 0; i < 30; ++i) engine.seek(i * .04, true);
        engine.seek(1.25, true); engine.play(false);
        wait([&] {
            if (auto latest = engine.take_display()) display = std::move(latest);
            return !engine.state().playing && std::abs(display->position - 1.25) < .02;
        });
        engine.wait_paused({});
        if (display->original->width != 1280) throw std::runtime_error("Pausing did not restore the full-detail preview.");
        if (engine.state().settings != fitted) throw std::runtime_error("Seeking changed the fixed video correction.");
        std::cout << "PASS native video loop gap " << loop_gap * 1000 << " ms; live Auto RGB, pooled frames and rapid seek/pause\n";
    }
    engine.clear();
    if (engine.state().loaded) throw std::runtime_error("Engine clear retained editable media.");
    engine.stop();
    std::cout << "PASS native engine reusable pools, coalescing, Auto RGB, scopes, failed-open orientation/source preservation, cancellation\n";
}
}
int main(int argc, char** argv) {
    try {
        seaclear::GdiPlusSession imaging;
        std::string_view selector = argc > 1 ? argv[1] : "";
        if (selector == "--benchmark") { run_core_benchmark(); return 0; }
        if (selector != "--media-only" && selector != "--engine-only") run_core_tests();
        if (selector != "--core-only" && selector != "--engine-only") run_media_tests();
        if (selector != "--core-only" && selector != "--media-only") run_engine_tests();
        std::cout << "PASS native verification; SIMD backend: " << seaclear::backend_name() << '\n';
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "FAIL " << error.what() << '\n'; return 1;
    }
}
