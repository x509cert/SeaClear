#pragma once
#include <windows.h>
#include <commctrl.h>
#include <wrl/client.h>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>

namespace seaclear {
using Microsoft::WRL::ComPtr;
inline std::wstring widen(std::string_view text) {
    if (text.empty()) return {};
    int count = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring result(static_cast<std::size_t>(count), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), result.data(), count);
    return result;
}
inline void check_hr(HRESULT result, const char* operation) {
    if (FAILED(result)) throw std::runtime_error(std::string(operation) + " (HRESULT " + std::to_string(result) + ")");
}
template<class T, auto Destroy> class unique_resource {
public:
    unique_resource() = default;
    explicit unique_resource(T value) noexcept : value_(value) {}
    ~unique_resource() { reset(); }
    unique_resource(const unique_resource&) = delete;
    unique_resource& operator=(const unique_resource&) = delete;
    unique_resource(unique_resource&& other) noexcept : value_(other.release()) {}
    unique_resource& operator=(unique_resource&& other) noexcept {
        if (this != &other) reset(other.release()); return *this;
    }
    T get() const noexcept { return value_; }
    explicit operator bool() const noexcept { return value_ != T{}; }
    T release() noexcept { return std::exchange(value_, T{}); }
    void reset(T value = {}) noexcept { if (value_) Destroy(value_); value_ = value; }
private:
    T value_{};
};
using unique_font = unique_resource<HFONT, DeleteObject>;
using unique_brush = unique_resource<HBRUSH, DeleteObject>;
using unique_bitmap = unique_resource<HBITMAP, DeleteObject>;
using unique_image_list = unique_resource<HIMAGELIST, ImageList_Destroy>;
class window_dc {
public:
    explicit window_dc(HWND window) : window_(window), dc_(GetDC(window)) {
        if (!dc_) throw std::runtime_error("Could not acquire a window drawing context.");
    }
    ~window_dc() { ReleaseDC(window_, dc_); }
    window_dc(const window_dc&) = delete;
    window_dc& operator=(const window_dc&) = delete;
    HDC get() const noexcept { return dc_; }
private:
    HWND window_{};
    HDC dc_{};
};
class selected_object {
public:
    selected_object(HDC dc, HGDIOBJ object) : dc_(dc), previous_(SelectObject(dc, object)) {
        if (!previous_ || previous_ == HGDI_ERROR) throw std::runtime_error("Could not select a drawing resource.");
    }
    ~selected_object() { SelectObject(dc_, previous_); }
    selected_object(const selected_object&) = delete;
    selected_object& operator=(const selected_object&) = delete;
private:
    HDC dc_{};
    HGDIOBJ previous_{};
};
class ComApartment {
public:
    explicit ComApartment(DWORD mode = COINIT_APARTMENTTHREADED) {
        HRESULT result = CoInitializeEx(nullptr, mode);
        check_hr(result, "Initialize COM"); active_ = true;
    }
    ~ComApartment() { if (active_) CoUninitialize(); }
    ComApartment(const ComApartment&) = delete;
    ComApartment& operator=(const ComApartment&) = delete;
private:
    bool active_{};
};
}
