#ifndef NOMINMAX
#define NOMINMAX
#endif
#include "process.hpp"
#include <seaclear/core.hpp>
#include <windows.h>
#include <algorithm>
#include <array>
#include <functional>
#include <stdexcept>
#include <system_error>
#include <thread>
#include <utility>

namespace seaclear::detail {
namespace {
[[noreturn]] void fail(const char* operation) {
    throw std::system_error(static_cast<int>(GetLastError()), std::system_category(), operation);
}
struct Handle {
    HANDLE value{};
    Handle() = default;
    explicit Handle(HANDLE h) : value(h) {}
    ~Handle() { reset(); }
    Handle(Handle&& h) noexcept : value(std::exchange(h.value, nullptr)) {}
    Handle& operator=(Handle&& h) noexcept {
        if (this != &h) { reset(); value = std::exchange(h.value, nullptr); }
        return *this;
    }
    void reset() noexcept {
        if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value);
        value = nullptr;
    }
};
struct Pipe {
    Handle read, write;
    explicit Pipe(bool child_reads) {
        SECURITY_ATTRIBUTES sa{sizeof(sa), nullptr, TRUE};
        HANDLE r{}, w{};
        if (!CreatePipe(&r, &w, &sa, 0)) fail("CreatePipe");
        read = Handle(r);
        write = Handle(w);
        if (!SetHandleInformation(child_reads ? w : r, HANDLE_FLAG_INHERIT, 0))
            fail("SetHandleInformation");
    }
};
class Attributes {
    std::vector<std::uintptr_t> storage_;
public:
    LPPROC_THREAD_ATTRIBUTE_LIST value{};
    explicit Attributes(std::span<HANDLE> handles) {
        SIZE_T size{};
        InitializeProcThreadAttributeList(nullptr, 1, 0, &size);
        storage_.resize((size + sizeof(std::uintptr_t) - 1) / sizeof(std::uintptr_t));
        value = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage_.data());
        if (!InitializeProcThreadAttributeList(value, 1, 0, &size)) {
            value = nullptr;
            fail("InitializeProcThreadAttributeList");
        }
        if (!UpdateProcThreadAttribute(value, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                handles.data(), handles.size_bytes(), nullptr, nullptr)) {
            DeleteProcThreadAttributeList(value);
            value = nullptr;
            fail("UpdateProcThreadAttribute");
        }
    }
    ~Attributes() { if (value) DeleteProcThreadAttributeList(value); }
};
void drain(HANDLE pipe, std::string& text, bool& truncated, std::size_t limit) noexcept {
    std::array<char, 8192> buffer{};
    DWORD count{};
    while (ReadFile(pipe, buffer.data(), static_cast<DWORD>(buffer.size()), &count, nullptr) && count) {
        try {
            const auto keep = std::min<std::size_t>(count, limit - text.size());
            text.append(buffer.data(), keep);
            truncated = truncated || keep != count;
        } catch (...) { truncated = true; }
    }
}
}

std::wstring quote_argument(std::wstring_view argument) {
    std::wstring result = L"\"";
    std::size_t slashes{};
    for (wchar_t c : argument) {
        if (c == L'\\') { ++slashes; continue; }
        result.append(slashes * (c == L'"' ? 2 : 1), L'\\');
        slashes = 0;
        if (c == L'"') result += L'\\';
        result += c;
    }
    result.append(slashes * 2, L'\\');
    return result + L'"';
}

struct ChildProcess::Impl {
    Handle process, input, output, error;
    std::thread output_thread, error_thread;
    std::string stdout_text, stderr_text;
    bool stdout_truncated{}, stderr_truncated{}, streaming{}, finished{};
    std::stop_token lifetime_stop;
    using Callback = std::stop_callback<std::function<void()>>;
    std::unique_ptr<Callback> cancellation;

    void terminate() noexcept {
        if (process.value && WaitForSingleObject(process.value, 0) == WAIT_TIMEOUT)
            TerminateProcess(process.value, ERROR_CANCELLED);
    }
    void join() noexcept {
        if (output_thread.joinable()) output_thread.join();
        if (error_thread.joinable()) error_thread.join();
    }
    ~Impl() {
        cancellation.reset();
        terminate();
        input.reset();
        if (process.value) WaitForSingleObject(process.value, INFINITE);
        join();
    }
};

ChildProcess::ChildProcess(const std::filesystem::path& executable,
    const std::vector<std::wstring>& args, bool input, bool streaming_output, std::stop_token stop)
    : impl_(std::make_unique<Impl>()) {
    check_stop(stop);
    Pipe in(true), out(false), err(false);
    std::wstring command = quote_argument(executable.native());
    for (const auto& arg : args) { command += L' '; command += quote_argument(arg); }
    if (command.size() >= 32767) throw std::runtime_error("Video command line is too long.");
    std::array<HANDLE, 3> inherited{in.read.value, out.write.value, err.write.value};
    Attributes attributes(inherited);
    STARTUPINFOEXW startup{};
    startup.StartupInfo.cb = sizeof(startup);
    startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    startup.StartupInfo.hStdInput = in.read.value;
    startup.StartupInfo.hStdOutput = out.write.value;
    startup.StartupInfo.hStdError = err.write.value;
    startup.lpAttributeList = attributes.value;
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, TRUE,
            CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT, nullptr, nullptr,
            &startup.StartupInfo, &process)) fail("CreateProcessW");
    impl_->process = Handle(process.hProcess);
    Handle thread(process.hThread);
    in.read.reset();
    out.write.reset();
    err.write.reset();
    impl_->input = std::move(in.write);
    impl_->output = std::move(out.read);
    impl_->error = std::move(err.read);
    impl_->streaming = streaming_output;
    impl_->lifetime_stop = stop;
    auto* p = impl_.get();
    impl_->error_thread = std::thread([p] {
        drain(p->error.value, p->stderr_text, p->stderr_truncated, 65536);
    });
    if (!streaming_output) impl_->output_thread = std::thread([p] {
        drain(p->output.value, p->stdout_text, p->stdout_truncated, 1024 * 1024);
    });
    impl_->cancellation = std::make_unique<Impl::Callback>(stop, [p] { p->terminate(); });
    if (!input) close_input();
    check_stop(stop);
}
ChildProcess::~ChildProcess() = default;
ChildProcess::ChildProcess(ChildProcess&&) noexcept = default;
ChildProcess& ChildProcess::operator=(ChildProcess&&) noexcept = default;

bool ChildProcess::read_frame(std::span<std::uint8_t> bytes, std::stop_token stop) {
    check_stop(stop);
    check_stop(impl_->lifetime_stop);
    if (!impl_->streaming) throw std::logic_error("Process does not have streaming output.");
    Impl::Callback cancellation(stop, [p = impl_.get()] { p->terminate(); });
    std::size_t offset{};
    while (offset != bytes.size()) {
        DWORD count{};
        const auto request = static_cast<DWORD>(std::min<std::size_t>(bytes.size() - offset, 1 << 20));
        const BOOL ok = ReadFile(impl_->output.value, bytes.data() + offset, request, &count, nullptr);
        const DWORD error = ok ? ERROR_SUCCESS : GetLastError();
        check_stop(stop);
        check_stop(impl_->lifetime_stop);
        if (!ok && error != ERROR_BROKEN_PIPE)
            throw std::system_error(static_cast<int>(error), std::system_category(), "Read video pipe");
        if (!ok || !count) {
            if (offset) throw std::runtime_error("The decoder returned an incomplete video frame.");
            return false;
        }
        offset += count;
    }
    return true;
}
void ChildProcess::write(std::span<const std::uint8_t> bytes, std::stop_token stop) {
    check_stop(stop);
    check_stop(impl_->lifetime_stop);
    Impl::Callback cancellation(stop, [p = impl_.get()] { p->terminate(); });
    std::size_t offset{};
    while (offset != bytes.size()) {
        DWORD count{};
        const BOOL ok = WriteFile(impl_->input.value, bytes.data() + offset,
            static_cast<DWORD>(std::min<std::size_t>(bytes.size() - offset, 1 << 20)), &count, nullptr);
        check_stop(stop);
        check_stop(impl_->lifetime_stop);
        if (!ok || !count) {
            impl_->terminate();
            WaitForSingleObject(impl_->process.value, INFINITE);
            impl_->join();
            throw std::runtime_error("Video encoder input failed: " + impl_->stderr_text);
        }
        offset += count;
    }
}
void ChildProcess::close_input() noexcept { impl_->input.reset(); }
void ChildProcess::finish(std::stop_token stop) {
    check_stop(stop);
    check_stop(impl_->lifetime_stop);
    Impl::Callback cancellation(stop, [p = impl_.get()] { p->terminate(); });
    if (WaitForSingleObject(impl_->process.value, INFINITE) != WAIT_OBJECT_0) fail("Wait for video tool");
    impl_->join();
    check_stop(stop);
    check_stop(impl_->lifetime_stop);
    DWORD code{};
    if (!GetExitCodeProcess(impl_->process.value, &code)) fail("Get video tool exit code");
    if (code) throw std::runtime_error("Video tool failed: " + impl_->stderr_text);
    if (impl_->stdout_truncated) throw std::runtime_error("Video tool output exceeded the size limit.");
    impl_->finished = true;
}
std::string ChildProcess::output() const {
    if (!impl_->finished) throw std::logic_error("Process output is not ready.");
    return impl_->stdout_text;
}
}
