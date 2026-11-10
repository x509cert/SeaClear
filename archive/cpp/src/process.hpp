#pragma once
#include <cstdint>
#include <filesystem>
#include <memory>
#include <span>
#include <stop_token>
#include <string>
#include <vector>

namespace seaclear::detail {
std::wstring quote_argument(std::wstring_view);

// Each instance owns exactly one child; cancellation never enumerates processes.
class ChildProcess {
public:
    ChildProcess(const std::filesystem::path&, const std::vector<std::wstring>&,
        bool input = false, bool streaming_output = false, std::stop_token = {});
    ~ChildProcess();
    ChildProcess(ChildProcess&&) noexcept;
    ChildProcess& operator=(ChildProcess&&) noexcept;
    ChildProcess(const ChildProcess&) = delete;
    ChildProcess& operator=(const ChildProcess&) = delete;
    bool read_frame(std::span<std::uint8_t>, std::stop_token = {});
    void write(std::span<const std::uint8_t>, std::stop_token = {});
    void close_input() noexcept;
    void finish(std::stop_token = {});
    std::string output() const;
private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
}
