#include "renderer.hpp"
#include <d3d11.h>
#include <dxgi1_2.h>
#include <d2d1_1.h>
#include <dwrite.h>
#include <algorithm>
#include <cmath>
#include <limits>

namespace seaclear {
namespace {
class DeviceLost : public std::runtime_error {
public:
    DeviceLost() : std::runtime_error("The graphics device needs to be recreated.") {}
};
void check_graphics(HRESULT result, const char* operation) {
    if (result == D2DERR_RECREATE_TARGET || result == DXGI_ERROR_DEVICE_REMOVED || result == DXGI_ERROR_DEVICE_RESET)
        throw DeviceLost{};
    check_hr(result, operation);
}
struct Device {
    ComPtr<ID3D11Device> d3d;
    ComPtr<ID3D11DeviceContext> immediate;
    ComPtr<ID2D1Factory1> factory;
    ComPtr<ID2D1Device> d2d;
    ComPtr<IDXGIFactory2> dxgi;
    ComPtr<IDWriteFactory> write;
    Device() {
        constexpr D3D_FEATURE_LEVEL levels[]{D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
        auto create = [&](D3D_DRIVER_TYPE type) {
            HRESULT hr = D3D11CreateDevice(nullptr, type, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                levels, 2, D3D11_SDK_VERSION, &d3d, nullptr, &immediate);
            if (hr == E_INVALIDARG) hr = D3D11CreateDevice(nullptr, type, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                levels + 1, 1, D3D11_SDK_VERSION, &d3d, nullptr, &immediate);
            return hr;
        };
        HRESULT hr = create(D3D_DRIVER_TYPE_HARDWARE);
        if (FAILED(hr)) hr = create(D3D_DRIVER_TYPE_WARP);
        check_hr(hr, "Create Direct3D 11 device");
        D2D1_FACTORY_OPTIONS options{};
        check_hr(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, __uuidof(ID2D1Factory1),
            &options, reinterpret_cast<void**>(factory.GetAddressOf())), "Create Direct2D factory");
        ComPtr<IDXGIDevice> device;
        check_hr(d3d.As(&device), "Get DXGI device");
        check_hr(factory->CreateDevice(device.Get(), &d2d), "Create Direct2D device");
        ComPtr<IDXGIAdapter> adapter;
        check_hr(device->GetAdapter(&adapter), "Get display adapter");
        check_hr(adapter->GetParent(IID_PPV_ARGS(&dxgi)), "Get DXGI factory");
        check_hr(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
            reinterpret_cast<IUnknown**>(write.GetAddressOf())), "Create DirectWrite factory");
    }
};
std::weak_ptr<Device> shared_device;
std::shared_ptr<Device> device() {
    if (auto existing = shared_device.lock()) return existing;
    auto result = std::make_shared<Device>(); shared_device = result; return result;
}
D2D1_COLOR_F color(float r, float g, float b, float a = 1) { return D2D1::ColorF(r, g, b, a); }
}
struct Surface::Impl {
    std::shared_ptr<Device> graphics = device();
    ComPtr<IDXGISwapChain1> chain;
    ComPtr<ID2D1DeviceContext> context;
    ComPtr<ID2D1Bitmap1> target;
    ComPtr<ID2D1Bitmap> original, corrected, raster;
    ComPtr<ID2D1SolidColorBrush> brush;
    ComPtr<IDWriteTextFormat> text;
    std::vector<std::uint8_t> upload, scope_pixels;
    std::uint64_t last_frame{std::numeric_limits<std::uint64_t>::max()};
    UINT width{1}, height{1};
    explicit Impl(HWND hwnd) {
        check_hr(graphics->d2d->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &context), "Create drawing context");
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width = 1; desc.Height = 1; desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count = 1; desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 2; desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        desc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        check_hr(graphics->dxgi->CreateSwapChainForHwnd(graphics->d3d.Get(), hwnd, &desc, nullptr, nullptr, &chain),
            "Create window swap chain");
        graphics->dxgi->MakeWindowAssociation(hwnd, DXGI_MWA_NO_ALT_ENTER);
        check_hr(context->CreateSolidColorBrush(color(.85f, .92f, .95f), &brush), "Create drawing brush");
        check_hr(graphics->write->CreateTextFormat(L"Segoe UI", nullptr, DWRITE_FONT_WEIGHT_NORMAL,
            DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL, 12, L"en-us", &text), "Create text format");
        resize(hwnd);
    }
    void resize(HWND hwnd) {
        RECT rect{}; GetClientRect(hwnd, &rect);
        UINT w = static_cast<UINT>(std::max(1L, rect.right)), h = static_cast<UINT>(std::max(1L, rect.bottom));
        float dpi = static_cast<float>(GetDpiForWindow(hwnd));
        context->SetDpi(dpi, dpi);
        if (target && w == width && h == height) return;
        context->SetTarget(nullptr); target.Reset();
        check_hr(chain->ResizeBuffers(0, w, h, DXGI_FORMAT_UNKNOWN, 0), "Resize swap chain");
        ComPtr<IDXGISurface> surface;
        check_hr(chain->GetBuffer(0, IID_PPV_ARGS(&surface)), "Get drawing surface");
        auto props = D2D1::BitmapProperties1(D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE), dpi, dpi);
        check_hr(context->CreateBitmapFromDxgiSurface(surface.Get(), &props, &target), "Create drawing target");
        context->SetTarget(target.Get()); context->SetDpi(dpi, dpi); width = w; height = h;
    }
    void bitmap(ComPtr<ID2D1Bitmap>& result, const Frame& frame) {
        if (frame.pixels.empty()) return;
        upload.resize(frame.pixels.size());
        for (std::size_t i = 0; i < upload.size(); i += 4) {
            unsigned a = frame.pixels[i + 3];
            for (int c = 0; c < 3; ++c) upload[i + c] = static_cast<std::uint8_t>((frame.pixels[i + c] * a + 127) / 255);
            upload[i + 3] = static_cast<std::uint8_t>(a);
        }
        auto size = result ? result->GetPixelSize() : D2D1_SIZE_U{};
        if (!result || size.width != frame.width || size.height != frame.height) {
            result.Reset();
            auto props = D2D1::BitmapProperties(D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED));
            check_hr(context->CreateBitmap(D2D1::SizeU(frame.width, frame.height), upload.data(), frame.width * 4,
                &props, &result), "Create preview bitmap");
        } else check_hr(result->CopyFromMemory(nullptr, upload.data(), frame.width * 4), "Update preview bitmap");
    }
    void label(std::wstring_view value, D2D1_RECT_F rect, D2D1_COLOR_F ink = color(.65f, .76f, .82f)) {
        brush->SetColor(ink);
        context->DrawText(value.data(), static_cast<UINT32>(value.size()), text.Get(), rect, brush.Get());
    }
    void image(ID2D1Bitmap* bitmap, D2D1_RECT_F box, int rotation) {
        if (!bitmap) return;
        auto size = bitmap->GetSize();
        float w = rotation % 180 ? size.height : size.width, h = rotation % 180 ? size.width : size.height;
        float scale = std::min((box.right - box.left) / w, (box.bottom - box.top) / h);
        auto center = D2D1::Point2F((box.left + box.right) / 2, (box.top + box.bottom) / 2);
        context->SetTransform(D2D1::Matrix3x2F::Rotation(static_cast<float>(rotation))
            * D2D1::Matrix3x2F::Translation(center.x, center.y));
        context->DrawBitmap(bitmap, D2D1::RectF(-size.width * scale / 2, -size.height * scale / 2,
            size.width * scale / 2, size.height * scale / 2), 1, D2D1_BITMAP_INTERPOLATION_MODE_LINEAR);
        context->SetTransform(D2D1::Matrix3x2F::Identity());
    }
    void end() {
        check_graphics(context->EndDraw(), "Finish Direct2D frame");
        HRESULT hr = chain->Present(0, 0);
        if (hr != DXGI_STATUS_OCCLUDED) check_graphics(hr, "Present DirectX frame");
    }
};
Surface::Surface(HWND window) : window_(window), impl_(std::make_unique<Impl>(window)) {}
Surface::~Surface() = default;
void Surface::resize() {
    if (!impl_) { impl_ = std::make_unique<Impl>(window_); return; }
    try { impl_->resize(window_); }
    catch (...) {
        if (shared_device.lock() == impl_->graphics) shared_device.reset();
        impl_.reset(); impl_ = std::make_unique<Impl>(window_);
    }
}
void Surface::preview(const Display* display, View view, bool show_original, int rotation) try {
    resize();
    auto& p = *impl_;
    if (display && p.last_frame != display->frame_version) {
        p.bitmap(p.original, *display->original); p.bitmap(p.corrected, display->corrected);
        p.last_frame = display->frame_version;
    }
    p.context->BeginDraw(); p.context->SetTransform(D2D1::Matrix3x2F::Identity());
    p.context->Clear(color(.025f, .055f, .075f));
    auto size = p.context->GetSize();
    float width = size.width, height = size.height;
    if (!display) {
        p.label(L"SeaClear", D2D1::RectF(width / 2 - 35, height / 2 - 25, width, height), color(.3f, .86f, .76f));
        p.label(L"Open or drop a photo, video, or folder", D2D1::RectF(width / 2 - 110, height / 2, width, height));
    } else if (view == View::single) {
        p.image(show_original ? p.original.Get() : p.corrected.Get(), D2D1::RectF(0, 0, width, height), rotation);
    } else {
        D2D1_RECT_F first{}, second{};
        if (view == View::vertical) {
            first = D2D1::RectF(0, 20, width / 2 - 2, height); second = D2D1::RectF(width / 2 + 2, 20, width, height);
        } else {
            first = D2D1::RectF(0, 20, width, height / 2 - 2); second = D2D1::RectF(0, height / 2 + 20, width, height);
        }
        p.image(p.original.Get(), first, rotation); p.image(p.corrected.Get(), second, rotation);
        p.label(L"ORIGINAL", D2D1::RectF(first.left + 5, first.top - 19, first.right, first.top));
        p.label(L"CORRECTED", D2D1::RectF(second.left + 5, second.top - 19, second.right, second.top));
    }
    p.end();
} catch (const DeviceLost&) {
    if (shared_device.lock() == impl_->graphics) shared_device.reset();
    impl_.reset(); InvalidateRect(window_, nullptr, FALSE);
}
void Surface::scope(const Scopes* scopes, bool histogram, bool logarithmic) try {
    resize();
    auto& p = *impl_;
    p.context->BeginDraw(); p.context->Clear(color(.01f, .02f, .025f));
    auto size = p.context->GetSize();
    float left = 25, top = 8, right = size.width - 6, bottom = size.height - 20;
    if (right <= left || bottom <= top) { p.end(); return; }
    p.brush->SetColor(color(.13f, .2f, .23f));
    for (int i = 0; i < 5; ++i) {
        float y = top + (bottom - top) * i / 4;
        p.context->DrawLine(D2D1::Point2F(left, y), D2D1::Point2F(right, y), p.brush.Get());
        p.label(std::to_wstring(100 - i * 25), D2D1::RectF(0, y - 6, left, y + 10));
        p.brush->SetColor(color(.13f, .2f, .23f));
    }
    if (scopes && !histogram) {
        constexpr unsigned rw = Scopes::columns * 3, rh = 256;
        p.scope_pixels.assign(rw * rh * 4, 0);
        std::uint32_t peak = *std::max_element(scopes->parade.begin(), scopes->parade.end());
        double divisor = peak ? std::log1p(peak) : 1;
        for (unsigned c = 0; c < 3; ++c)
            for (unsigned x = 0; x < Scopes::columns; ++x)
                for (unsigned level = 0; level < 256; ++level) {
                    auto count = scopes->parade[(c * Scopes::columns + x) * 256 + level];
                    auto at = ((255 - level) * rw + c * Scopes::columns + x) * 4;
                    std::uint8_t intensity = count ? static_cast<std::uint8_t>(45 + 210 * std::log1p(count) / divisor) : std::uint8_t{0};
                    p.scope_pixels[at + 2 - c] = intensity; p.scope_pixels[at + 3] = intensity ? 255 : 0;
                }
        if (!p.raster) {
            auto props = D2D1::BitmapProperties(D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED));
            check_hr(p.context->CreateBitmap(D2D1::SizeU(rw, rh), p.scope_pixels.data(), rw * 4, &props, &p.raster), "Create parade bitmap");
        } else check_hr(p.raster->CopyFromMemory(nullptr, p.scope_pixels.data(), rw * 4), "Update parade bitmap");
        p.context->DrawBitmap(p.raster.Get(), D2D1::RectF(left, top, right, bottom), 1, D2D1_BITMAP_INTERPOLATION_MODE_LINEAR);
    } else if (scopes) {
        std::uint64_t peak = 0;
        for (const auto& channel : scopes->histogram) peak = std::max(peak, *std::max_element(channel.begin(), channel.end()));
        double divisor = logarithmic ? std::log1p(static_cast<double>(peak)) : static_cast<double>(peak);
        divisor = std::max(1., divisor);
        for (int c = 0; c < 3; ++c) {
            p.brush->SetColor(c == 0 ? color(1, .32f, .4f) : c == 1 ? color(.25f, .88f, .55f) : color(.32f, .57f, 1));
            D2D1_POINT_2F previous{};
            for (int i = 0; i < 256; ++i) {
                double value = static_cast<double>(scopes->histogram[c][i]);
                float fraction = static_cast<float>((logarithmic ? std::log1p(value) : value) / divisor);
                auto point = D2D1::Point2F(left + (right - left) * i / 255, bottom - (bottom - top) * fraction);
                if (i) p.context->DrawLine(previous, point, p.brush.Get(), 1.2f);
                previous = point;
            }
        }
    }
    p.label(histogram ? L"0 - shadows              255 - highlights" : L"        R                     G                     B",
        D2D1::RectF(left, bottom + 2, right, size.height));
    p.end();
} catch (const DeviceLost&) {
    if (shared_device.lock() == impl_->graphics) shared_device.reset();
    impl_.reset(); InvalidateRect(window_, nullptr, FALSE);
}
}
