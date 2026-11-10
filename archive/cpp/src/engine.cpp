#include "seaclear/engine.hpp"
#include <algorithm>
#include <cmath>
#include <format>
#include <stdexcept>
#include <utility>

namespace seaclear {
Engine::Engine(std::function<void()> notify) : notify_(std::move(notify)),
    thread_([this](std::stop_token stop) { run(stop); }) {}
Engine::~Engine() { stop(); }
void Engine::stop() {
    thread_.request_stop();
    { std::lock_guard lock(mutex_); interrupt_.request_stop(); }
    wake_.notify_all();
    if (thread_.joinable()) thread_.join();
}
void Engine::interrupt() {
    interrupt_.request_stop();
    interrupt_ = std::stop_source{};
}
void Engine::announce() { wake_.notify_all(); notify_(); }
void Engine::open(fs::path path) {
    { std::lock_guard lock(mutex_);
      interrupt(); request_.path = std::move(path); ++request_.media; ++request_.transport;
      request_.position = 0; request_.playing = false; request_.rotation = 0;
      request_.fit_source.reset(); state_.fitting = false;
      state_.loading = true; state_.status = L"Loading media..."; }
    announce();
}
void Engine::clear() {
    { std::lock_guard lock(mutex_);
      interrupt(); request_.path.clear(); ++request_.media; ++request_.transport;
      request_.fit_source.reset(); state_.fitting = false; state_.loading = false;
      request_.playing = false; state_.loaded = false; state_.playing = false;
      state_.status = L"Review complete. Open another photo, video, or folder."; pending_.reset(); }
    announce();
}
void Engine::set_settings(Settings value) {
    value.validate();
    { std::lock_guard lock(mutex_); request_.settings = value; state_.settings = value; ++request_.visual; }
    announce();
}
void Engine::set_rotation(int value) {
    value = (value % 360 + 360) % 360;
    { std::lock_guard lock(mutex_); request_.rotation = value; state_.rotation = value; ++request_.visual; }
    announce();
}
void Engine::play(bool value) {
    { std::lock_guard lock(mutex_);
      if (!state_.loaded || !state_.media.video || state_.loading || state_.fitting) return;
      interrupt();
      if (request_.transport == presented_transport_) request_.position = state_.position;
      request_.playing = value; ++request_.transport;
      state_.playing = value; }
    announce();
}
void Engine::seek(double position, bool resume) {
    { std::lock_guard lock(mutex_);
      if (!state_.loaded || !state_.media.video || state_.loading || state_.fitting) return;
      interrupt(); request_.position = std::clamp(position, 0., state_.media.last_frame());
      request_.playing = resume; state_.playing = resume; ++request_.transport; }
    announce();
}
void Engine::wait_paused(std::stop_token stop) {
    std::unique_lock lock(mutex_);
    wake_.wait(lock, stop, [&] { return !state_.playing && presented_transport_ == request_.transport; });
    check_stop(stop);
}
void Engine::auto_rgb(std::shared_ptr<const Frame> source) {
    if (!source) return;
    { std::lock_guard lock(mutex_);
      if (!state_.loaded || state_.loading || state_.fitting) return;
      request_.fit_source = std::move(source); ++request_.fit; state_.fitting = true;
      state_.status = L"Aligning populated RGB highlights..."; }
    announce();
}
void Engine::scopes(bool enabled, bool parade, bool original) {
    { std::lock_guard lock(mutex_);
      if (request_.scopes == enabled && request_.parade == parade && request_.original == original) return;
      request_.scopes = enabled; request_.parade = parade; request_.original = original; ++request_.visual; }
    announce();
}
EditorState Engine::state() const { std::lock_guard lock(mutex_); return state_; }
std::shared_ptr<const Display> Engine::take_display() {
    std::lock_guard lock(mutex_); return std::exchange(pending_, {});
}
void Engine::run(std::stop_token stop) {
    std::array<std::shared_ptr<Frame>, 6> sources;
    std::array<std::shared_ptr<Display>, 6> displays;
    for (auto& f : sources) f = std::make_shared<Frame>();
    for (auto& f : displays) f = std::make_shared<Display>();
    auto acquire_source = [&]() {
        for (auto& f : displays) if (f.use_count() == 1) f->original.reset();
        for (auto& f : sources) if (f.use_count() == 1) return f;
        throw std::runtime_error("Preview source pool exhausted.");
    };
    auto acquire_display = [&]() {
        for (auto& f : displays) if (f.use_count() == 1) return f;
        throw std::runtime_error("Preview display pool exhausted.");
    };
    std::uint64_t media = 0, transport = 0, visual = ~std::uint64_t{}, fit = 0;
    std::shared_ptr<Frame> source;
    MediaInfo info;
    std::unique_ptr<VideoReader> reader;
    auto clock = std::chrono::steady_clock::now(), scope_clock = clock - std::chrono::seconds(1);
    std::uint64_t index = 0, frame_version = 0;
    double position = 0;
    while (!stop.stop_requested()) {
        Request req;
        std::stop_token token;
        {
            std::unique_lock lock(mutex_);
            wake_.wait(lock, stop, [&] {
                return request_.media != media || request_.transport != transport || request_.visual != visual
                    || request_.fit != fit || (request_.playing && state_.loaded);
            });
            if (stop.stop_requested()) break;
            req = request_; token = interrupt_.get_token();
        }
        try {
            if (req.media != media) {
                reader.reset();
                if (req.path.empty()) {
                    source.reset(); media = req.media; transport = req.transport; visual = req.visual; continue;
                }
                auto loaded_info = probe_media(req.path, token);
                std::error_code size_error;
                auto bytes = fs::file_size(loaded_info.path, size_error);
                if (!size_error) loaded_info.metadata += std::format(L" | {:.1f} MiB", bytes / 1048576.);
                auto loaded = acquire_source();
                *loaded = loaded_info.video ? read_video_frame(loaded_info, 0, 1600, token)
                    : load_photo(loaded_info.path, 1600, token);
                check_stop(token);
                {
                    std::lock_guard lock(mutex_);
                    if (request_.media != req.media) continue;
                    info = std::move(loaded_info); source = std::move(loaded); position = 0;
                    request_.playing = info.video; req.playing = info.video;
                    state_.media = info; state_.loaded = true; state_.loading = false; state_.playing = info.video;
                    state_.rotation = 0; state_.position = 0; state_.media_version = req.media;
                    state_.status = info.video ? L"Video playing. Auto RGB works during playback; P pauses."
                        : L"Photo loaded. Set dive conditions or use Auto RGB.";
                }
                media = req.media; transport = req.transport;
                visual = ~std::uint64_t{}; reader.reset(); index = 0; clock = std::chrono::steady_clock::now();
            }
            if (!source) { visual = req.visual; transport = req.transport; continue; }
            bool new_frame = false;
            if (req.transport != transport) {
                reader.reset(); position = req.position; index = 0; clock = std::chrono::steady_clock::now();
                if (info.video && !req.playing) {
                    auto decoded = acquire_source();
                    *decoded = read_video_frame(info, position, 1600, token);
                    source = std::move(decoded); new_frame = true;
                }
                transport = req.transport;
            }
            if (req.fit != fit && req.fit_source) {
                auto fitted = auto_fit_rgb(*req.fit_source, req.settings, token);
                {
                    std::lock_guard lock(mutex_);
                    if (request_.media != media || token.stop_requested()) continue;
                    if (request_.settings == req.settings) {
                        request_.settings = fitted; req.settings = fitted; state_.settings = fitted;
                        req.visual = ++request_.visual;
                        state_.status = L"RGB highlights aligned; soft highlight protection enabled.";
                    }
                    request_.fit_source.reset(); state_.fitting = false;
                }
                fit = req.fit; notify_();
            }
            fit = req.fit;
            if (req.playing && info.video) {
                if (!reader) {
                    reader = std::make_unique<VideoReader>(info, position, 640, true, token);
                    index = 0; clock = std::chrono::steady_clock::now();
                }
                auto decoded = acquire_source();
                if (!reader->read(*decoded, position, token)) throw std::runtime_error("Video decoder reached an unexpected end.");
                auto due = clock + std::chrono::duration_cast<std::chrono::steady_clock::duration>(
                    std::chrono::duration<double>(static_cast<double>(index++) / reader->frame_rate()));
                auto now = std::chrono::steady_clock::now();
                if (now - due > std::chrono::duration<double>(1. / reader->frame_rate())) continue;
                {
                    std::unique_lock lock(mutex_);
                    if (wake_.wait_until(lock, stop, due, [&] {
                        return request_.media != media || request_.transport != transport || request_.fit != fit;
                    })) continue;
                }
                check_stop(token);
                source = std::move(decoded); new_frame = true;
                std::lock_guard lock(mutex_);
                req.settings = request_.settings; req.visual = request_.visual;
                req.scopes = request_.scopes; req.parade = request_.parade; req.original = request_.original;
                req.rotation = request_.rotation;
            }
            if (!new_frame && visual == req.visual) continue;
            auto display = acquire_display();
            display->original = source; display->corrected.resize(source->width, source->height);
            display->corrected.dpi_x = source->dpi_x; display->corrected.dpi_y = source->dpi_y;
            auto begin = std::chrono::steady_clock::now();
            process(source->pixels, display->corrected.pixels, source->width, source->height, req.settings, token);
            display->process_ms = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - begin).count();
            display->rotation = req.rotation; display->position = position;
            display->media_version = media; display->settings_version = req.visual;
            display->frame_version = ++frame_version;
            auto now = std::chrono::steady_clock::now();
            display->scopes_valid = req.scopes && (!req.playing || now - scope_clock >= std::chrono::milliseconds(66));
            if (display->scopes_valid) {
                calculate_scopes(req.original ? *source : display->corrected, display->scopes, req.rotation, req.parade, token);
                scope_clock = now;
            }
            {
                std::lock_guard lock(mutex_);
                if (request_.media != media || token.stop_requested()) continue;
                pending_ = std::move(display); state_.position = position; presented_transport_ = req.transport;
            }
            visual = req.visual; wake_.notify_all(); notify_();
        } catch (const std::exception& error) {
            if (stop.stop_requested()) break;
            if (token.stop_requested()) continue;
            std::string text = error.what();
            {
                std::lock_guard lock(mutex_);
                if (token.stop_requested()) continue;
                state_.status = L"Could not complete operation: " + std::wstring(text.begin(), text.end());
                state_.loading = false; state_.fitting = false;
                request_.fit_source.reset(); fit = request_.fit; request_.playing = false; state_.playing = false;
                media = request_.media; transport = request_.transport; visual = request_.visual;
                request_.rotation = state_.rotation; request_.position = state_.position;
                if (state_.loaded) request_.path = state_.media.path;
                presented_transport_ = transport;
            }
            reader.reset(); wake_.notify_all(); notify_();
        }
    }
}
}
