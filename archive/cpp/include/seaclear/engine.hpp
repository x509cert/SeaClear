#pragma once
#include "media.hpp"
#include <chrono>
#include <condition_variable>
#include <mutex>
#include <thread>

namespace seaclear {
struct Display {
    std::shared_ptr<const Frame> original;
    Frame corrected;
    Scopes scopes;
    bool scopes_valid{};
    int rotation{};
    double position{}, process_ms{};
    std::uint64_t media_version{}, settings_version{}, frame_version{};
};
struct EditorState {
    MediaInfo media;
    Settings settings;
    std::wstring status{L"Open a photo, video, or folder. Originals stay untouched."};
    bool loaded{}, playing{}, loading{}, fitting{};
    double position{};
    int rotation{};
    std::uint64_t media_version{};
};
class Engine {
public:
    explicit Engine(std::function<void()> notify);
    ~Engine();
    Engine(const Engine&) = delete;
    Engine& operator=(const Engine&) = delete;
    void open(fs::path);
    void clear();
    void set_settings(Settings);
    void set_rotation(int);
    void play(bool);
    void wait_paused(std::stop_token);
    void seek(double, bool resume);
    void auto_rgb(std::shared_ptr<const Frame>);
    void scopes(bool enabled, bool parade, bool original);
    EditorState state() const;
    std::shared_ptr<const Display> take_display();
    void stop();
private:
    struct Request {
        fs::path path;
        Settings settings;
        std::uint64_t media{}, transport{}, visual{}, fit{};
        int rotation{};
        double position{};
        bool playing{}, scopes{true}, parade{true}, original{};
        std::shared_ptr<const Frame> fit_source;
    };
    void run(std::stop_token);
    void interrupt();
    void announce();
    mutable std::mutex mutex_;
    std::condition_variable_any wake_;
    Request request_;
    EditorState state_;
    std::stop_source interrupt_;
    std::shared_ptr<Display> pending_;
    std::uint64_t presented_transport_{};
    std::function<void()> notify_;
    std::jthread thread_;
};
}
