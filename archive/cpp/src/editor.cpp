#include "seaclear/editor.hpp"
#include "renderer.hpp"
#include <shellapi.h>
#include <shobjidl.h>
#include <uxtheme.h>
#include <dwmapi.h>
#include <psapi.h>
#include <gdiplus.h>
#include <algorithm>
#include <atomic>
#include <fstream>
#include <iomanip>
#include <optional>
#include <sstream>

namespace seaclear {
namespace {
constexpr UINT frame_message = WM_APP + 1, job_message = WM_APP + 2, thumb_message = WM_APP + 3;
constexpr COLORREF background = RGB(12, 23, 31), panel_color = RGB(20, 33, 42), foreground = RGB(232, 240, 244);
enum Id : int {
    open_file = 100, open_folder, export_file, cancel_export, previous, next, photos, videos, ribbon_toggle,
    rotate_left, rotate_right, fullscreen_toggle, horizontal, vertical, original_toggle, adjustments_toggle,
    reset, float_panel, hide_panel, auto_rgb, protection, water, units, scope_mode, log_scale, play_pause,
    timeline, review_delete, review_keep, review_corrected, full_play, full_original, full_close, first_slider = 1000
};
enum class Parameter { depth, red, green, blue, red_luma, green_luma, blue_luma, strength, distance, light,
    warmth, tint, saturation, exposure, contrast, dehaze };
struct Row {
    Parameter parameter{};
    const wchar_t* name{};
    double minimum{}, maximum{}, step{.01};
    HWND label{}, slider{}, value{};
    int y{};
};
struct Item { MediaInfo info; int image{-1}; };
struct Thumb { fs::path path; Frame frame; };
struct JobResult { bool success{}, review{}; Id action{}; fs::path source, saved; std::wstring message; };
std::wstring number(double value, int precision = 1) {
    std::wostringstream out; out << std::fixed << std::setprecision(precision) << value; return out.str();
}
std::wstring timestamp(double seconds) {
    int value = static_cast<int>(std::max(0., seconds));
    std::wostringstream out; out << value / 60 << L":" << std::setw(2) << std::setfill(L'0') << value % 60; return out.str();
}
std::wstring control_text(HWND hwnd) {
    int count = GetWindowTextLengthW(hwnd);
    std::wstring result(static_cast<std::size_t>(count + 1), L'\0');
    GetWindowTextW(hwnd, result.data(), count + 1); result.resize(count); return result;
}
class Editor {
public:
    Editor(HINSTANCE instance, bool smoke) : instance_(instance), smoke_(smoke),
        background_(CreateSolidBrush(background)), panel_brush_(CreateSolidBrush(panel_color)),
        engine_([this] { if (main_) PostMessageW(main_, frame_message, 0, 0); }) {}
    ~Editor() { shutdown(); if (main_) DestroyWindow(main_); }
    int run(const std::wstring& argument);
    static LRESULT CALLBACK procedure(HWND, UINT, WPARAM, LPARAM) noexcept;
    static LRESULT CALLBACK slider_procedure(HWND, UINT, WPARAM, LPARAM, UINT_PTR, DWORD_PTR) noexcept;
private:
    LRESULT message(HWND, UINT, WPARAM, LPARAM);
    HWND make(HWND, const wchar_t*, const wchar_t*, int, DWORD = 0);
    HWND button(HWND, const wchar_t*, Id, const wchar_t* tip = nullptr);
    void tooltip(HWND, const wchar_t*);
    void create_controls();
    void update_fonts();
    void layout();
    void layout_panel();
    void move(HWND, int, int, int, int, bool panel = false);
    void sync_controls();
    void command(Id);
    void slider_changed(HWND);
    void frame_ready();
    void choose_file(bool folder);
    void open_path(const fs::path&, bool single = true);
    void rebuild_ribbon();
    void navigate(int);
    void start_thumbnails();
    void receive_thumbnails();
    void start_job(Id, fs::path destination = {});
    void receive_job();
    void toggle_adjustments();
    void float_adjustments();
    void dock_adjustments();
    void toggle_fullscreen();
    void toggle_diagnostics();
    void diagnostics();
    void update_scopes();
    void status(std::wstring text);
    bool shortcut(MSG&);
    void shutdown();
    void smoke_tick();
    double get(Parameter) const;
    void set(Parameter, double);
    HINSTANCE instance_{};
    HWND main_{}, pane_{}, preview_{}, scope_{}, floating_{}, fullscreen_{}, diagnostics_{}, diagnostic_text_{}, tooltips_{};
    std::unique_ptr<Surface> preview_surface_, scope_surface_, fullscreen_surface_;
    unique_brush background_, panel_brush_;
    unique_font font_, small_font_, title_font_, floating_font_, fullscreen_font_, diagnostics_font_;
    unique_image_list images_;
    std::vector<std::unique_ptr<std::wstring>> tips_;
    std::vector<Row> rows_;
    std::vector<HWND> controls_;
    HWND open_{}, folder_{}, export_{}, cancel_{}, title_{}, meta_{}, status_{}, position_{}, list_{};
    HWND depth_units_{}, water_{}, scope_selector_{}, log_{}, protect_{}, panel_title_{}, gain_title_{}, luma_title_{}, color_title_{}, footer_{};
    HWND panel_float_{}, panel_hide_{}, panel_reset_{}, auto_{}, depth_title_{}, water_title_{}, timeline_{}, play_{}, time_{};
    HWND filter_photos_{}, filter_videos_{}, ribbon_collapse_{}, folder_label_{}, previous_{}, next_{};
    HWND full_play_{}, full_original_{}, full_close_{};
    std::array<HWND, 7> preview_buttons_{};
    std::array<HWND, 3> review_buttons_{};
    unsigned dpi_{96};
    int scroll_{}, pane_height_{920};
    bool dock_visible_{true}, ribbon_visible_{true}, show_photos_{true}, show_videos_{true}, feet_{true};
    bool histogram_{}, logarithmic_{true}, original_{}, full_original_view_{}, updating_{}, rebuilding_{}, closing_{}, job_busy_{};
    bool ui_loaded_{}, ui_playing_{}, ui_busy_{};
    bool dragging_{}, control_drag_{};
    HWND slider_drag_{};
    int slider_offset_{};
    POINT drag_start_{};
    double drag_position_{};
    View view_{View::vertical};
    Settings settings_;
    int rotation_{};
    fs::path folder_path_;
    std::vector<Item> items_;
    std::vector<std::size_t> visible_;
    int selected_{-1};
    std::uint64_t loaded_version_{};
    std::shared_ptr<const Display> display_, scope_display_;
    Engine engine_;
    std::jthread job_, thumbnails_;
    std::mutex job_mutex_, thumbnail_mutex_;
    std::optional<JobResult> job_result_;
    std::condition_variable_any thumb_wake_;
    std::vector<Thumb> thumbs_;
    std::atomic<double> progress_{-1};
    bool smoke_{};
    int smoke_step_{}, smoke_result_{};
    std::chrono::steady_clock::time_point smoke_start_;
    fs::path smoke_folder_, smoke_export_;
    std::wstring smoke_log_;
    double last_process_ms_{};
    std::uint64_t frame_count_{}, last_frame_count_{};
    double measured_fps_{};
};
HWND Editor::make(HWND parent, const wchar_t* type, const wchar_t* text, int id, DWORD style) {
    HWND result = CreateWindowExW(0, type, text, WS_CHILD | WS_VISIBLE | style, 0, 0, 20, 20,
        parent, reinterpret_cast<HMENU>(static_cast<INT_PTR>(id)), instance_, nullptr);
    if (!result) throw std::runtime_error("Could not create a native editor control.");
    SendMessageW(result, WM_SETFONT, reinterpret_cast<WPARAM>(font_.get()), TRUE);
    controls_.push_back(result); return result;
}
HWND Editor::button(HWND parent, const wchar_t* text, Id id, const wchar_t* tip) {
    HWND result = make(parent, L"BUTTON", text, id, BS_OWNERDRAW | WS_TABSTOP);
    if (tip) tooltip(result, tip); return result;
}
void Editor::tooltip(HWND control, const wchar_t* text) {
    auto value = std::make_unique<std::wstring>(text);
    TOOLINFOW info{sizeof(info)}; info.hwnd = main_; info.uFlags = TTF_IDISHWND | TTF_SUBCLASS;
    info.uId = reinterpret_cast<UINT_PTR>(control); info.lpszText = value->data();
    SendMessageW(tooltips_, TTM_ADDTOOLW, 0, reinterpret_cast<LPARAM>(&info)); tips_.push_back(std::move(value));
}
void Editor::move(HWND hwnd, int x, int y, int w, int h, bool panel) {
    if (!hwnd) return;
    auto scale = [hwnd](int value) { return MulDiv(value, static_cast<int>(GetDpiForWindow(hwnd)), 96); };
    MoveWindow(hwnd, scale(x), scale(y - (panel ? scroll_ : 0)), scale(std::max(1, w)), scale(std::max(1, h)), TRUE);
}
double Editor::get(Parameter p) const {
    switch (p) {
    case Parameter::depth: return settings_.depth_m;
    case Parameter::red: return settings_.gain[0]; case Parameter::green: return settings_.gain[1]; case Parameter::blue: return settings_.gain[2];
    case Parameter::red_luma: return settings_.luminosity[0]; case Parameter::green_luma: return settings_.luminosity[1]; case Parameter::blue_luma: return settings_.luminosity[2];
    case Parameter::strength: return settings_.strength; case Parameter::distance: return settings_.distance_m;
    case Parameter::light: return settings_.artificial_light; case Parameter::warmth: return settings_.warmth;
    case Parameter::tint: return settings_.tint; case Parameter::saturation: return settings_.saturation;
    case Parameter::exposure: return settings_.exposure; case Parameter::contrast: return settings_.contrast; case Parameter::dehaze: return settings_.dehaze;
    } return 0;
}
void Editor::set(Parameter p, double value) {
    switch (p) {
    case Parameter::depth: settings_.depth_m = value; break;
    case Parameter::red: settings_.gain[0] = value; break; case Parameter::green: settings_.gain[1] = value; break; case Parameter::blue: settings_.gain[2] = value; break;
    case Parameter::red_luma: settings_.luminosity[0] = value; break; case Parameter::green_luma: settings_.luminosity[1] = value; break; case Parameter::blue_luma: settings_.luminosity[2] = value; break;
    case Parameter::strength: settings_.strength = value; break; case Parameter::distance: settings_.distance_m = value; break;
    case Parameter::light: settings_.artificial_light = value; break; case Parameter::warmth: settings_.warmth = value; break;
    case Parameter::tint: settings_.tint = value; break; case Parameter::saturation: settings_.saturation = value; break;
    case Parameter::exposure: settings_.exposure = value; break; case Parameter::contrast: settings_.contrast = value; break; case Parameter::dehaze: settings_.dehaze = value; break;
    }
}
void Editor::update_fonts() {
    std::erase_if(controls_, [](HWND control) { return !IsWindow(control); });
    auto create_font = [&](HWND root, int size, int weight) { return CreateFontW(-MulDiv(size, static_cast<int>(GetDpiForWindow(root)), 72),
        0, 0, 0, weight, FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
        CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI"); };
    auto font = unique_font(create_font(main_, 10, FW_NORMAL));
    auto compact_font = unique_font(create_font(main_, 9, FW_NORMAL));
    auto title = unique_font(create_font(main_, 18, FW_SEMIBOLD));
    auto floating = unique_font(floating_ ? create_font(floating_, 10, FW_NORMAL) : nullptr);
    auto fullscreen = unique_font(fullscreen_ ? create_font(fullscreen_, 10, FW_NORMAL) : nullptr);
    auto diagnostics = unique_font(diagnostics_ ? create_font(diagnostics_, 10, FW_NORMAL) : nullptr);
    if (!font || !compact_font || !title || (floating_ && !floating) || (fullscreen_ && !fullscreen) || (diagnostics_ && !diagnostics))
        throw std::runtime_error("Could not create DPI-aware editor fonts.");
    for (auto control : controls_) {
        HWND root = GetAncestor(control, GA_ROOT);
        HFONT value = root == floating_ ? floating.get() : root == fullscreen_ ? fullscreen.get()
            : root == diagnostics_ ? diagnostics.get() : font.get();
        if (control == meta_ || (control == footer_ && root == main_)) value = compact_font.get();
        SendMessageW(control, WM_SETFONT, reinterpret_cast<WPARAM>(value), TRUE);
    }
    font_ = std::move(font); small_font_ = std::move(compact_font); title_font_ = std::move(title);
    floating_font_ = std::move(floating); fullscreen_font_ = std::move(fullscreen); diagnostics_font_ = std::move(diagnostics);
}
void Editor::create_controls() {
    dpi_ = GetDpiForWindow(main_);
    update_fonts();
    tooltips_ = CreateWindowExW(WS_EX_TOPMOST, TOOLTIPS_CLASSW, nullptr, WS_POPUP | TTS_ALWAYSTIP,
        0, 0, 0, 0, main_, nullptr, instance_, nullptr);
    SendMessageW(tooltips_, TTM_SETMAXTIPWIDTH, 0, 420);
    open_ = button(main_, L"Open photo / video", open_file, L"Open a file (Ctrl+O). You can also drop files or folders.");
    folder_ = button(main_, L"Open folder", open_folder, L"Open a folder (Ctrl+Shift+O).");
    export_ = button(main_, L"Export photo", export_file, L"Export the full-resolution original with these corrections (Ctrl+Shift+S).");
    cancel_ = button(main_, L"Cancel export", cancel_export); ShowWindow(cancel_, SW_HIDE);
    title_ = make(main_, L"STATIC", L"No media selected", 0, SS_ENDELLIPSIS);
    meta_ = make(main_, L"STATIC", L"PHOTOS / VIDEOS", 0, SS_ENDELLIPSIS);
    status_ = make(main_, L"STATIC", L"Open a photo, video, or folder. Originals stay untouched.", 0, SS_ENDELLIPSIS);
    const wchar_t* labels[]{L"<-", L"->", L"[ ]", L"--", L"|", L"\u2298", L"-"};
    const Id ids[]{rotate_left, rotate_right, fullscreen_toggle, horizontal, vertical, original_toggle, adjustments_toggle};
    const wchar_t* descriptions[]{L"Rotate 90 degrees left", L"Rotate 90 degrees right", L"Fullscreen (F12)",
        L"Original above / corrected below", L"Original left / corrected right", L"Full-frame original / edited", L"Show / hide adjustments"};
    for (int i = 0; i < 7; ++i) preview_buttons_[i] = button(main_, labels[i], ids[i], descriptions[i]);
    preview_ = CreateWindowExW(0, L"SeaClear.Preview", L"Media preview", WS_CHILD | WS_VISIBLE | WS_TABSTOP,
        0, 0, 640, 480, main_, nullptr, instance_, this);
    play_ = button(main_, L"Play", play_pause, L"Play/pause (P). Preview audio is muted; export retains audio.");
    timeline_ = make(main_, TRACKBAR_CLASSW, L"Video position", timeline, TBS_HORZ | TBS_NOTICKS | WS_TABSTOP);
    SendMessageW(timeline_, TBM_SETRANGE, TRUE, MAKELPARAM(0, 10000));
    SetWindowSubclass(timeline_, slider_procedure, 1, reinterpret_cast<DWORD_PTR>(this));
    time_ = make(main_, L"STATIC", L"0:00 / 0:00", 0);
    review_buttons_[0] = button(main_, L"Delete (Del)", review_delete, L"Recycle the original; never permanently delete it.");
    review_buttons_[1] = button(main_, L"Keep as-is (Space)", review_keep, L"Keep the original byte-exact and remove it from this review queue.");
    review_buttons_[2] = button(main_, L"Keep corrected (Enter)", review_corrected, L"Save a unique full-resolution correction, then recycle the original.");
    filter_photos_ = make(main_, L"BUTTON", L"Photos", photos, BS_AUTOCHECKBOX | WS_TABSTOP);
    filter_videos_ = make(main_, L"BUTTON", L"Videos", videos, BS_AUTOCHECKBOX | WS_TABSTOP);
    SendMessageW(filter_photos_, BM_SETCHECK, BST_CHECKED, 0); SendMessageW(filter_videos_, BM_SETCHECK, BST_CHECKED, 0);
    folder_label_ = make(main_, L"STATIC", L"", 0, SS_ENDELLIPSIS);
    previous_ = button(main_, L"<", previous); next_ = button(main_, L">", next);
    position_ = make(main_, L"STATIC", L"", 0, SS_CENTER);
    ribbon_collapse_ = button(main_, L"-", ribbon_toggle, L"Minimize / restore the thumbnail strip.");
    list_ = make(main_, WC_LISTVIEWW, L"Media thumbnail ribbon", 50,
        LVS_ICON | LVS_SINGLESEL | LVS_SHOWSELALWAYS | LVS_AUTOARRANGE | LVS_ALIGNLEFT | LVS_SHAREIMAGELISTS | WS_TABSTOP | WS_HSCROLL);
    SetWindowSubclass(list_, slider_procedure, 1, reinterpret_cast<DWORD_PTR>(this));
    ListView_SetBkColor(list_, background); ListView_SetTextBkColor(list_, background); ListView_SetTextColor(list_, foreground);
    ListView_SetExtendedListViewStyle(list_, LVS_EX_DOUBLEBUFFER | LVS_EX_INFOTIP);
    ListView_SetIconSpacing(list_, MulDiv(132, dpi_, 96), MulDiv(100, dpi_, 96));
    images_.reset(ImageList_Create(96, 64, ILC_COLOR32, 1, 16));
    ListView_SetImageList(list_, images_.get(), LVSIL_NORMAL);
    pane_ = CreateWindowExW(WS_EX_CONTROLPARENT, L"SeaClear.Pane", L"Adjustments", WS_CHILD | WS_VISIBLE | WS_VSCROLL | WS_CLIPCHILDREN,
        0, 0, 350, 700, main_, nullptr, instance_, this);
    panel_title_ = make(pane_, L"STATIC", L"Adjustments", 0);
    panel_reset_ = button(pane_, L"Reset", reset); panel_float_ = button(pane_, L"Float", float_panel);
    panel_hide_ = button(pane_, L"-", hide_panel, L"Hide adjustments; use + next to \u2298 to restore.");
    scope_selector_ = make(pane_, WC_COMBOBOXW, L"Scope", scope_mode, CBS_DROPDOWNLIST | WS_TABSTOP);
    SendMessageW(scope_selector_, CB_ADDSTRING, 0, reinterpret_cast<LPARAM>(L"RGB parade"));
    SendMessageW(scope_selector_, CB_ADDSTRING, 0, reinterpret_cast<LPARAM>(L"Histogram"));
    SendMessageW(scope_selector_, CB_SETCURSEL, 0, 0);
    log_ = make(pane_, L"BUTTON", L"Log scale", log_scale, BS_AUTOCHECKBOX | WS_TABSTOP);
    SendMessageW(log_, BM_SETCHECK, BST_CHECKED, 0); ShowWindow(log_, SW_HIDE);
    scope_ = CreateWindowExW(0, L"SeaClear.Scope", L"RGB parade / histogram", WS_CHILD | WS_VISIBLE,
        0, 0, 310, 185, pane_, nullptr, instance_, this);
    depth_title_ = make(pane_, L"STATIC", L"DIVE CONDITIONS", 0);
    depth_units_ = make(pane_, WC_COMBOBOXW, L"Depth and distance units", units, CBS_DROPDOWNLIST | WS_TABSTOP);
    SendMessageW(depth_units_, CB_ADDSTRING, 0, reinterpret_cast<LPARAM>(L"ft"));
    SendMessageW(depth_units_, CB_ADDSTRING, 0, reinterpret_cast<LPARAM>(L"m")); SendMessageW(depth_units_, CB_SETCURSEL, 0, 0);
    water_title_ = make(pane_, L"STATIC", L"Water type", 0);
    water_ = make(pane_, WC_COMBOBOXW, L"Water type", water, CBS_DROPDOWNLIST | WS_TABSTOP);
    SendMessageW(water_, CB_ADDSTRING, 0, reinterpret_cast<LPARAM>(L"Blue / open ocean"));
    SendMessageW(water_, CB_ADDSTRING, 0, reinterpret_cast<LPARAM>(L"Green / coastal water")); SendMessageW(water_, CB_SETCURSEL, 0, 0);
    gain_title_ = make(pane_, L"STATIC", L"RGB CHANNEL GAIN (%)", 0);
    auto_ = button(pane_, L"Auto RGB", auto_rgb, L"Align populated highlights with every visible channel peak at or below 95%. Works during playback; soft protection remains active on later frames.");
    luma_title_ = make(pane_, L"STATIC", L"RGB CHANNEL LUMINOSITY (%)", 0);
    color_title_ = make(pane_, L"STATIC", L"COLOR BALANCE", 0);
    protect_ = make(pane_, L"BUTTON", L"Protect highlights", protection, BS_AUTOCHECKBOX | WS_TABSTOP);
    tooltip(protect_, L"Soft highlight roll-off, enabled by Auto RGB. Disable for the original hard-clipping behavior.");
    footer_ = make(pane_, L"STATIC", L"Depth is a starting point, not exact recovery.\r\nCompletely lost source detail cannot be recreated.", 0);
    rows_.reserve(20);
    auto row = [&](Parameter p, const wchar_t* text, double lo, double hi, int y, double step = .01) {
        rows_.push_back({p, text, lo, hi, step, {}, {}, {}, y}); auto& r = rows_.back();
        int id = first_slider + static_cast<int>(rows_.size()) - 1;
        r.label = make(pane_, L"STATIC", text, 0);
        r.slider = make(pane_, TRACKBAR_CLASSW, text, id, TBS_HORZ | TBS_NOTICKS | WS_TABSTOP);
        r.value = make(pane_, L"STATIC", L"", 0, SS_RIGHT);
        SendMessageW(r.slider, TBM_SETRANGE, TRUE, MAKELPARAM(0, 10000));
        SetWindowSubclass(r.slider, slider_procedure, 1, reinterpret_cast<DWORD_PTR>(this));
        tooltip(r.slider, L"Adjust correction. Double-click the slider thumb to reset only this setting to zero.");
    };
    row(Parameter::depth, L"Depth", 0, 60, 296, .3048);
    row(Parameter::red, L"R", 0, 2, 402); row(Parameter::green, L"G", 0, 2, 426); row(Parameter::blue, L"B", 0, 2, 450);
    row(Parameter::red_luma, L"R", -1, 1, 526); row(Parameter::green_luma, L"G", -1, 1, 550); row(Parameter::blue_luma, L"B", -1, 1, 574);
    row(Parameter::strength, L"Color recovery (%)", 0, 1, 606);
    row(Parameter::distance, L"Subject distance (ft)", 0, 15, 630, .03048);
    row(Parameter::light, L"Dive light / strobe (%)", 0, 1, 654);
    row(Parameter::warmth, L"Warmth", -1, 1, 704); row(Parameter::tint, L"Tint", -1, 1, 728);
    row(Parameter::saturation, L"Saturation", -1, 1, 752); row(Parameter::exposure, L"Exposure (EV)", -3, 3, 776);
    row(Parameter::contrast, L"Contrast", -1, 1, 800); row(Parameter::dehaze, L"Haze reduction (%)", 0, .5, 824);
    for (auto hwnd : {filter_photos_, filter_videos_, log_, protect_}) SetWindowTheme(hwnd, L"", L"");
    preview_surface_ = std::make_unique<Surface>(preview_); scope_surface_ = std::make_unique<Surface>(scope_);
    DragAcceptFiles(main_, TRUE); SetTimer(main_, 1, 1000, nullptr);
    sync_controls(); layout();
}
void Editor::layout_panel() {
    if (!pane_) return;
    RECT rect{}; GetClientRect(pane_, &rect);
    unsigned pane_dpi = GetDpiForWindow(pane_);
    int w = MulDiv(rect.right, 96, pane_dpi), h = MulDiv(rect.bottom, 96, pane_dpi);
    scroll_ = std::clamp(scroll_, 0, std::max(0, pane_height_ - h));
    SCROLLINFO scroll{sizeof(scroll), SIF_RANGE | SIF_PAGE | SIF_POS, 0, pane_height_ - 1,
        static_cast<UINT>(std::max(1, h)), scroll_};
    SetScrollInfo(pane_, SB_VERT, &scroll, TRUE);
    move(panel_title_, 12, 12, 105, 25, true); move(panel_reset_, w - 158, 10, 52, 26, true);
    move(panel_float_, w - 102, 10, 52, 26, true); move(panel_hide_, w - 46, 10, 32, 26, true);
    move(scope_selector_, 12, 45, 154, 150, true); move(log_, w - 108, 46, 96, 24, true);
    move(scope_, 10, 76, w - 20, 185, true); move(depth_title_, 14, 274, w - 28, 20, true);
    move(depth_units_, w - 65, 296, 52, 110, true);
    move(water_title_, 14, 324, w - 28, 18, true); move(water_, 14, 344, w - 28, 130, true);
    move(gain_title_, 14, 378, w - 115, 20, true); move(auto_, w - 91, 374, 77, 24, true);
    move(protect_, 14, 478, w - 28, 20, true);
    move(luma_title_, 14, 504, w - 28, 20, true); move(color_title_, 14, 682, w - 28, 20, true);
    move(footer_, 14, 864, w - 28, 45, true);
    for (const auto& r : rows_) {
        if (r.parameter == Parameter::depth) {
            move(r.label, 14, r.y + 2, 40, 20, true); move(r.slider, 57, r.y, std::max(35, w - 255), 22, true);
            move(r.value, w - 193, r.y + 2, 122, 20, true);
        } else {
            bool channel = r.parameter >= Parameter::red && r.parameter <= Parameter::blue_luma;
            int label = channel ? 18 : 132;
            move(r.label, 14, r.y + 2, label, 20, true); move(r.slider, 20 + label, r.y, w - label - 78, 22, true);
            move(r.value, w - 53, r.y + 2, 39, 20, true);
        }
    }
    update_scopes();
}
void Editor::layout() {
    if (!main_ || !preview_) return;
    RECT rect{}; GetClientRect(main_, &rect);
    int w = MulDiv(rect.right, 96, dpi_), h = MulDiv(rect.bottom, 96, dpi_);
    int pw = dock_visible_ && !floating_ ? 350 : 0;
    int ribbon = folder_path_.empty() ? 0 : (ribbon_visible_ ? 142 : 34);
    int bottom = h - 30 - ribbon, content_w = w - pw;
    move(folder_, w - 452, 20, 114, 34); move(open_, w - 330, 20, 166, 34); move(export_, w - 156, 20, 142, 34);
    move(cancel_, w - 580, 20, 120, 34);
    int controls_x = content_w - 7 * 42 - 14;
    move(title_, 14, 84, std::max(100, controls_x - 26), 28);
    for (int i = 0; i < 7; ++i) move(preview_buttons_[i], controls_x + 42 * i, 78, 36, 32);
    move(preview_, 14, 118, content_w - 28, bottom - 118 - 116);
    move(play_, 14, bottom - 108, 74, 28); move(timeline_, 96, bottom - 108, content_w - 238, 28);
    move(time_, content_w - 135, bottom - 103, 120, 24);
    move(meta_, 14, bottom - 73, content_w - 28, 26);
    move(review_buttons_[0], 14, bottom - 39, 116, 28); move(review_buttons_[1], 138, bottom - 39, 170, 28);
    move(review_buttons_[2], 316, bottom - 39, 192, 28);
    if (!floating_) move(pane_, w - pw, 70, 350, bottom - 70);
    bool folder = !folder_path_.empty();
    for (auto hwnd : {folder_label_, filter_photos_, filter_videos_, previous_, next_, position_, ribbon_collapse_})
        ShowWindow(hwnd, folder ? SW_SHOWNA : SW_HIDE);
    ShowWindow(list_, folder && ribbon_visible_ ? SW_SHOWNA : SW_HIDE);
    move(folder_label_, 14, bottom + 8, w - 450, 22); move(filter_photos_, w - 421, bottom + 5, 76, 24);
    move(filter_videos_, w - 340, bottom + 5, 76, 24); move(previous_, w - 255, bottom + 4, 36, 26);
    move(position_, w - 214, bottom + 8, 118, 20); move(next_, w - 92, bottom + 4, 36, 26);
    move(ribbon_collapse_, w - 50, bottom + 4, 36, 26); move(list_, 14, bottom + 35, w - 28, 102);
    move(status_, 14, h - 24, w - 28, 24);
    if (floating_) {
        RECT floating{}; GetClientRect(floating_, &floating);
        MoveWindow(pane_, 0, 0, floating.right, floating.bottom, TRUE);
    }
    layout_panel();
    if (preview_surface_) preview_surface_->resize();
    if (scope_surface_) scope_surface_->resize();
    InvalidateRect(main_, nullptr, FALSE); InvalidateRect(preview_, nullptr, FALSE);
}
void Editor::sync_controls() {
    updating_ = true;
    auto state = engine_.state();
    settings_ = state.settings; rotation_ = state.rotation;
    bool busy = state.loading || state.fitting || job_busy_, enabled = state.loaded && !busy;
    for (const auto& row : rows_) {
        double value = get(row.parameter);
        SendMessageW(row.slider, TBM_SETPOS, TRUE, static_cast<LPARAM>(std::lround((value - row.minimum) / (row.maximum - row.minimum) * 10000)));
        double step = row.step;
        if (row.parameter == Parameter::depth) step = feet_ ? .3048 : .1;
        if (row.parameter == Parameter::distance) step = feet_ ? .03048 : .1;
        int ticks = std::max(1, static_cast<int>(std::lround(step / (row.maximum - row.minimum) * 10000)));
        SendMessageW(row.slider, TBM_SETLINESIZE, 0, ticks); SendMessageW(row.slider, TBM_SETPAGESIZE, 0, ticks * 10);
        std::wstring label;
        if (row.parameter == Parameter::depth) {
            label = number(feet_ ? value / .3048 : value) + (feet_ ? L" ft / " : L" m / ")
                + number(feet_ ? value : value / .3048) + (feet_ ? L" m" : L" ft");
        } else if (row.parameter == Parameter::distance) {
            label = number(feet_ ? value / .3048 : value);
            SetWindowTextW(row.label, feet_ ? L"Subject distance (ft)" : L"Subject distance (m)");
        } else label = number(row.parameter == Parameter::exposure ? value : value * 100, row.parameter == Parameter::exposure ? 1 : 0);
        SetWindowTextW(row.value, label.c_str()); EnableWindow(row.slider, enabled);
    }
    SendMessageW(water_, CB_SETCURSEL, settings_.water == Water::green ? 1 : 0, 0);
    SendMessageW(protect_, BM_SETCHECK, settings_.protect_highlights ? BST_CHECKED : BST_UNCHECKED, 0);
    for (auto hwnd : {panel_reset_, water_, depth_units_, protect_}) EnableWindow(hwnd, enabled);
    EnableWindow(auto_, enabled); EnableWindow(open_, !busy); EnableWindow(folder_, !busy);
    EnableWindow(filter_photos_, !busy); EnableWindow(filter_videos_, !busy); EnableWindow(list_, !busy);
    EnableWindow(export_, enabled && !state.playing); EnableWindow(play_, enabled && state.media.video);
    EnableWindow(timeline_, enabled && state.media.video);
    for (auto hwnd : review_buttons_) EnableWindow(hwnd, enabled);
    for (int i = 0; i < 6; ++i) EnableWindow(preview_buttons_[i], enabled);
    EnableWindow(previous_, !busy && selected_ > 0);
    EnableWindow(next_, !busy && selected_ + 1 < static_cast<int>(visible_.size()));
    SetWindowTextW(export_, state.media.video ? L"Export video" : L"Export photo");
    SetWindowTextW(play_, state.playing ? L"Pause" : L"Play");
    if (full_play_) SetWindowTextW(full_play_, state.playing ? L"Pause" : L"Play");
    bool adjustments_visible = floating_ ? IsWindowVisible(floating_) != FALSE : dock_visible_;
    SetWindowTextW(preview_buttons_[6], adjustments_visible ? L"-" : L"+");
    if (state.loaded) {
        SetWindowTextW(title_, state.media.path.filename().c_str()); SetWindowTextW(meta_, state.media.metadata.c_str());
        std::wstring value = timestamp(state.position) + L" / " + timestamp(state.media.duration); SetWindowTextW(time_, value.c_str());
        if (state.media.video && !dragging_) SendMessageW(timeline_, TBM_SETPOS, TRUE,
            static_cast<LPARAM>(std::lround(state.position / std::max(.0001, state.media.last_frame()) * 10000)));
    } else {
        SetWindowTextW(title_, L"No media selected"); SetWindowTextW(meta_, L"PHOTOS / VIDEOS");
        SetWindowTextW(time_, L"0:00 / 0:00");
    }
    if (!job_busy_) SetWindowTextW(status_, state.status.c_str());
    std::wstring pos = std::to_wstring(selected_ + 1) + L" / " + std::to_wstring(visible_.size());
    SetWindowTextW(position_, pos.c_str());
    updating_ = false;
    ui_loaded_ = state.loaded; ui_playing_ = state.playing; ui_busy_ = busy;
}
void Editor::status(std::wstring text) { SetWindowTextW(status_, text.c_str()); }
void Editor::frame_ready() {
    auto state = engine_.state();
    bool changed = state.media_version != loaded_version_ || state.settings != settings_ || state.rotation != rotation_
        || state.loaded != ui_loaded_ || state.playing != ui_playing_ || (state.loading || state.fitting || job_busy_) != ui_busy_;
    if (!state.loaded) { display_.reset(); scope_display_.reset(); }
    if (auto latest = engine_.take_display()) {
        display_ = std::move(latest); last_process_ms_ = display_->process_ms; ++frame_count_;
        if (display_->scopes_valid) { scope_display_ = display_; InvalidateRect(scope_, nullptr, FALSE); }
    }
    if (state.media_version != loaded_version_ && state.loaded) {
        loaded_version_ = state.media_version; rotation_ = 0; view_ = View::vertical; original_ = false;
        selected_ = -1;
        for (std::size_t i = 0; i < visible_.size(); ++i)
            if (items_[visible_[i]].info.path == state.media.path) { selected_ = static_cast<int>(i); break; }
        rebuilding_ = true;
        ListView_SetItemState(list_, -1, 0, LVIS_SELECTED);
        if (selected_ >= 0) { ListView_SetItemState(list_, selected_, LVIS_SELECTED, LVIS_SELECTED); ListView_EnsureVisible(list_, selected_, FALSE); }
        rebuilding_ = false;
        update_scopes();
    }
    if (changed) sync_controls();
    else {
        std::wstring value = timestamp(state.position) + L" / " + timestamp(state.media.duration);
        if (control_text(time_) != value) SetWindowTextW(time_, value.c_str());
        if (state.media.video && !dragging_) SendMessageW(timeline_, TBM_SETPOS, TRUE,
            static_cast<LPARAM>(std::lround(state.position / std::max(.0001, state.media.last_frame()) * 10000)));
        if (!job_busy_ && control_text(status_) != state.status) SetWindowTextW(status_, state.status.c_str());
    }
    InvalidateRect(preview_, nullptr, FALSE); if (fullscreen_) InvalidateRect(fullscreen_, nullptr, FALSE);
}
void Editor::update_scopes() {
    bool visible = (floating_ ? IsWindowVisible(floating_) != FALSE : dock_visible_) && 76 + 185 - scroll_ > 0;
    engine_.scopes(visible, !histogram_, original_ && view_ == View::single);
}
void Editor::slider_changed(HWND slider) {
    if (updating_) return;
    for (const auto& r : rows_) if (r.slider == slider) {
        double ticks = static_cast<double>(SendMessageW(slider, TBM_GETPOS, 0, 0));
        set(r.parameter, r.minimum + ticks * (r.maximum - r.minimum) / 10000.);
        engine_.set_settings(settings_); sync_controls(); break;
    }
}
void Editor::choose_file(bool folder) {
    ComPtr<IFileDialog> dialog;
    if (folder) check_hr(CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog)), "Create folder dialog");
    else check_hr(CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog)), "Create file dialog");
    DWORD options{}; dialog->GetOptions(&options);
    dialog->SetOptions(options | FOS_FORCEFILESYSTEM | (folder ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST));
    if (!folder) {
        COMDLG_FILTERSPEC filters[]{{L"Photos and videos", L"*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp;*.mp4;*.mov;*.m4v;*.mkv;*.avi;*.wmv;*.webm;*.mts;*.m2ts"}, {L"All files", L"*.*"}};
        dialog->SetFileTypes(2, filters);
    }
    if (dialog->Show(main_) != S_OK) return;
    ComPtr<IShellItem> result; check_hr(dialog->GetResult(&result), "Read selected file");
    PWSTR path{}; check_hr(result->GetDisplayName(SIGDN_FILESYSPATH, &path), "Read selected path");
    unique_resource<PWSTR, CoTaskMemFree> memory(path);
    fs::path selected(memory.get()); open_path(selected, !folder);
}
void Editor::open_path(const fs::path& path, bool single) {
    if (job_busy_) return;
    if (fs::is_directory(path)) {
        auto listed = list_folder(path);
        thumbnails_.request_stop(); thumb_wake_.notify_all(); if (thumbnails_.joinable()) thumbnails_.join();
        folder_path_ = fs::absolute(path); items_.clear(); ImageList_RemoveAll(images_.get());
        for (auto& info : listed) items_.push_back({std::move(info), -1});
        selected_ = -1; rebuild_ribbon();
        if (!visible_.empty()) engine_.open(items_[visible_[0]].info.path);
        else status(L"No media match the Photos / Videos filters. The current preview is unchanged.");
    } else {
        if (single) {
            folder_path_.clear(); items_.clear(); visible_.clear(); selected_ = -1;
            thumbnails_.request_stop(); thumb_wake_.notify_all();
            if (thumbnails_.joinable()) thumbnails_.join();
            rebuild_ribbon();
        }
        engine_.open(fs::absolute(path));
    }
    layout();
}
void Editor::rebuild_ribbon() {
    rebuilding_ = true; ListView_DeleteAllItems(list_); visible_.clear(); selected_ = -1;
    auto current = engine_.state().media.path;
    for (std::size_t i = 0; i < items_.size(); ++i) {
        auto& item = items_[i];
        if (item.info.video ? !show_videos_ : !show_photos_) continue;
        visible_.push_back(i);
        std::wstring text = (item.info.video ? L"[VIDEO] " : L"") + item.info.path.filename().wstring();
        LVITEMW value{}; value.mask = LVIF_TEXT | LVIF_IMAGE; value.iItem = static_cast<int>(visible_.size() - 1);
        value.pszText = text.data(); value.iImage = item.image; ListView_InsertItem(list_, &value);
        if (item.info.path == current) selected_ = value.iItem;
    }
    if (selected_ >= 0) ListView_SetItemState(list_, selected_, LVIS_SELECTED, LVIS_SELECTED);
    rebuilding_ = false;
    std::wstring label = folder_path_.wstring() + L" | " + std::to_wstring(visible_.size()) + L" of " + std::to_wstring(items_.size()) + L" items";
    SetWindowTextW(folder_label_, label.c_str()); start_thumbnails(); sync_controls();
}
void Editor::navigate(int delta) {
    if (job_busy_ || engine_.state().loading || visible_.empty()) return;
    int index = selected_ < 0 && delta > 0 ? 0 : selected_ + delta;
    if (index >= 0 && index < static_cast<int>(visible_.size())) engine_.open(items_[visible_[index]].info.path);
}
void Editor::start_thumbnails() {
    thumbnails_.request_stop(); thumb_wake_.notify_all(); if (thumbnails_.joinable()) thumbnails_.join();
    { std::lock_guard lock(thumbnail_mutex_); thumbs_.clear(); }
    std::vector<MediaInfo> work;
    for (auto index : visible_) if (items_[index].image < 0) work.push_back(items_[index].info);
    if (work.empty()) return;
    thumbnails_ = std::jthread([this, work = std::move(work)](std::stop_token stop) {
        for (const auto& item : work) {
            if (stop.stop_requested()) break;
            try {
                auto frame = item.video ? read_video_frame(probe_media(item.path, stop), 0, 96, stop) : load_photo(item.path, 96, stop);
                std::unique_lock lock(thumbnail_mutex_);
                thumb_wake_.wait(lock, stop, [&] { return thumbs_.size() < 8; });
                if (stop.stop_requested()) break;
                thumbs_.push_back({item.path, std::move(frame)}); lock.unlock();
                PostMessageW(main_, thumb_message, 0, 0);
            } catch (const std::exception&) { if (stop.stop_requested()) break; }
        }
    });
}
void Editor::receive_thumbnails() {
    std::vector<Thumb> incoming;
    { std::lock_guard lock(thumbnail_mutex_); incoming.swap(thumbs_); }
    thumb_wake_.notify_all();
    for (auto& result : incoming) {
        auto found = std::find_if(items_.begin(), items_.end(), [&](const Item& item) { return item.info.path == result.path; });
        if (found == items_.end() || found->image >= 0) continue;
        BITMAPINFO info{}; info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER); info.bmiHeader.biWidth = 96;
        info.bmiHeader.biHeight = -64; info.bmiHeader.biPlanes = 1; info.bmiHeader.biBitCount = 32; info.bmiHeader.biCompression = BI_RGB;
        void* bits{}; unique_bitmap bitmap(CreateDIBSection(nullptr, &info, DIB_RGB_COLORS, &bits, nullptr, 0));
        if (!bitmap || !bits) continue;
        auto pixels = static_cast<std::uint8_t*>(bits); std::fill_n(pixels, 96 * 64 * 4, std::uint8_t{0});
        double scale = std::min(96. / result.frame.width, 64. / result.frame.height);
        int width = std::max(1, static_cast<int>(result.frame.width * scale)), height = std::max(1, static_cast<int>(result.frame.height * scale));
        int left = (96 - width) / 2, top = (64 - height) / 2;
        for (int y = 0; y < height; ++y) for (int x = 0; x < width; ++x) {
            auto source = (static_cast<std::size_t>(y * result.frame.height / height) * result.frame.width + x * result.frame.width / width) * 4;
            auto destination = (static_cast<std::size_t>(top + y) * 96 + left + x) * 4;
            unsigned a = result.frame.pixels[source + 3];
            for (int c = 0; c < 3; ++c) pixels[destination + c] = static_cast<std::uint8_t>((result.frame.pixels[source + c] * a + 127) / 255);
            pixels[destination + 3] = 255;
        }
        found->image = ImageList_Add(images_.get(), bitmap.get(), nullptr);
        auto index = static_cast<std::size_t>(found - items_.begin());
        for (std::size_t i = 0; i < visible_.size(); ++i) if (visible_[i] == index) {
            LVITEMW value{}; value.mask = LVIF_IMAGE; value.iItem = static_cast<int>(i); value.iImage = found->image;
            ListView_SetItem(list_, &value); break;
        }
    }
}
void Editor::start_job(Id action, fs::path destination) {
    auto state = engine_.state();
    if (!state.loaded || state.loading || state.fitting || job_busy_) return;
    bool review = action == review_delete || action == review_keep || action == review_corrected;
    if (!review && state.playing) { status(L"Pause playback before exporting."); return; }
    if (!review && destination.empty()) {
        ComPtr<IFileSaveDialog> dialog;
        check_hr(CoCreateInstance(CLSID_FileSaveDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog)), "Create export dialog");
        COMDLG_FILTERSPEC photos[]{{L"JPEG photo", L"*.jpg"}, {L"PNG photo (lossless)", L"*.png"}}, video[]{{L"MP4 video", L"*.mp4"}};
        dialog->SetFileTypes(state.media.video ? 1 : 2, state.media.video ? video : photos);
        dialog->SetDefaultExtension(state.media.video ? L"mp4" : L"jpg");
        std::wstring name = state.media.path.stem().wstring() + (state.media.video ? L"-seaclear.mp4" : L"-seaclear.jpg");
        dialog->SetFileName(name.c_str());
        if (dialog->Show(main_) != S_OK) return;
        ComPtr<IShellItem> result; check_hr(dialog->GetResult(&result), "Read export destination");
        PWSTR path{}; check_hr(result->GetDisplayName(SIGDN_FILESYSPATH, &path), "Read export path");
        unique_resource<PWSTR, CoTaskMemFree> memory(path);
        destination = memory.get();
    }
    if (job_.joinable()) job_.join();
    engine_.play(false); job_busy_ = true; progress_ = -1; sync_controls();
    ShowWindow(cancel_, action == review_keep || action == review_delete ? SW_HIDE : SW_SHOWNA);
    status(review ? L"Reviewing current media..." : L"Exporting full-resolution correction...");
    job_ = std::jthread([this, action, destination = std::move(destination), state, review](std::stop_token stop) mutable {
        JobResult result; result.review = review; result.action = action; result.source = state.media.path;
        try {
            engine_.wait_paused(stop);
            if (action == review_corrected) destination = review_destination(state.media.path);
            if (!review || action == review_corrected) {
                if (state.media.video) export_video(state.media, destination, state.settings, state.rotation, stop,
                    [this](double value) { progress_ = value; });
                else export_photo(state.media.path, destination, state.settings, state.rotation, stop);
                result.saved = destination;
            }
            check_stop(stop);
            if (action == review_delete || action == review_corrected) recycle_file(state.media.path);
            result.success = true;
            result.message = review ? L"Review complete. Original kept or moved to the Recycle Bin."
                : L"Saved " + destination.filename().wstring() + L". Original unchanged.";
        } catch (const std::exception& error) {
            result.message = stop.stop_requested() ? L"Operation canceled. Original retained."
                : L"Operation failed: " + widen(error.what());
            if (!result.saved.empty()) result.message += L" Corrected copy retained at " + result.saved.wstring();
        }
        { std::lock_guard lock(job_mutex_); job_result_ = std::move(result); }
        PostMessageW(main_, job_message, 0, 0);
    });
}
void Editor::receive_job() {
    std::optional<JobResult> result;
    { std::lock_guard lock(job_mutex_); result.swap(job_result_); }
    if (!result) return;
    if (job_.joinable()) job_.join();
    job_busy_ = false; ShowWindow(cancel_, SW_HIDE); progress_ = -1;
    status(result->message);
    if (result->success && result->review) {
        int next_index = selected_ < 0 ? 0 : selected_;
        std::erase_if(items_, [&](const Item& item) { return item.info.path == result->source; });
        rebuild_ribbon();
        if (!visible_.empty()) engine_.open(items_[visible_[std::min(next_index, static_cast<int>(visible_.size() - 1))]].info.path);
        else engine_.clear();
    }
    sync_controls(); status(result->message);
}
void Editor::toggle_adjustments() {
    if (floating_) ShowWindow(floating_, IsWindowVisible(floating_) ? SW_HIDE : SW_SHOWNORMAL);
    else { dock_visible_ = !dock_visible_; ShowWindow(pane_, dock_visible_ ? SW_SHOWNA : SW_HIDE); }
    layout(); sync_controls(); update_scopes();
}
void Editor::float_adjustments() {
    if (floating_) { dock_adjustments(); return; }
    floating_ = CreateWindowExW(WS_EX_TOOLWINDOW, L"SeaClear.Floating", L"SeaClear | Adjustments",
        WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN, CW_USEDEFAULT, CW_USEDEFAULT, MulDiv(370, dpi_, 96),
        MulDiv(780, dpi_, 96), main_, nullptr, instance_, this);
    if (!floating_) throw std::runtime_error("Could not create floating adjustments.");
    SetParent(pane_, floating_); update_fonts(); ShowWindow(pane_, SW_SHOWNA); ShowWindow(floating_, SW_SHOW);
    SetWindowTextW(panel_float_, L"Dock"); layout(); sync_controls();
}
void Editor::dock_adjustments() {
    if (!floating_) return;
    HWND old = floating_; SetParent(pane_, main_); floating_ = nullptr; DestroyWindow(old);
    dock_visible_ = true; update_fonts(); ShowWindow(pane_, SW_SHOWNA); SetWindowTextW(panel_float_, L"Float"); layout(); sync_controls();
}
void Editor::toggle_fullscreen() {
    if (fullscreen_) {
        HWND old = fullscreen_; fullscreen_surface_.reset();
        std::erase_if(controls_, [old](HWND control) { return GetAncestor(control, GA_ROOT) == old; });
        fullscreen_ = full_play_ = full_original_ = full_close_ = nullptr; DestroyWindow(old); return;
    }
    auto state = engine_.state();
    if (!state.loaded || state.loading || state.fitting || job_busy_) return;
    MONITORINFO monitor{sizeof(monitor)}; GetMonitorInfoW(MonitorFromWindow(main_, MONITOR_DEFAULTTONEAREST), &monitor);
    fullscreen_ = CreateWindowExW(WS_EX_TOPMOST, L"SeaClear.Fullscreen", L"SeaClear fullscreen",
        WS_POPUP | WS_CLIPCHILDREN, monitor.rcMonitor.left, monitor.rcMonitor.top,
        monitor.rcMonitor.right - monitor.rcMonitor.left, monitor.rcMonitor.bottom - monitor.rcMonitor.top,
        main_, nullptr, instance_, this);
    full_original_view_ = original_ && view_ == View::single;
    full_play_ = button(fullscreen_, L"Play", full_play);
    full_original_ = button(fullscreen_, L"\u2298", full_original, L"Original / edited in fullscreen only");
    full_close_ = button(fullscreen_, L"Close (F12)", full_close);
    update_fonts();
    RECT rect{}; GetClientRect(fullscreen_, &rect);
    int cx = rect.right / 2, y = rect.bottom - MulDiv(48, dpi_, 96);
    SetWindowPos(full_play_, nullptr, cx - 140, y, 85, 32, SWP_NOZORDER);
    SetWindowPos(full_original_, nullptr, cx - 48, y, 60, 32, SWP_NOZORDER);
    SetWindowPos(full_close_, nullptr, cx + 20, y, 125, 32, SWP_NOZORDER);
    fullscreen_surface_ = std::make_unique<Surface>(fullscreen_);
    ShowWindow(fullscreen_, SW_SHOW); SetForegroundWindow(fullscreen_); engine_.play(true); sync_controls();
}
void Editor::toggle_diagnostics() {
    if (diagnostics_) {
        HWND old = diagnostics_;
        std::erase_if(controls_, [old](HWND control) { return GetAncestor(control, GA_ROOT) == old; });
        diagnostics_ = nullptr; diagnostic_text_ = nullptr; DestroyWindow(old); return;
    }
    diagnostics_ = CreateWindowExW(WS_EX_TOOLWINDOW, L"SeaClear.Diagnostics", L"SeaClear | Native diagnostics",
        WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 520, 460, main_, nullptr, instance_, this);
    diagnostic_text_ = make(diagnostics_, L"EDIT", L"", 0, ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL | WS_VSCROLL);
    update_fonts();
    RECT rect{}; GetClientRect(diagnostics_, &rect); MoveWindow(diagnostic_text_, 10, 10, rect.right - 20, rect.bottom - 20, TRUE);
    SetTimer(diagnostics_, 1, 1000, nullptr); diagnostics(); ShowWindow(diagnostics_, SW_SHOW);
}
void Editor::diagnostics() {
    if (!diagnostic_text_) return;
    PROCESS_MEMORY_COUNTERS_EX memory{}; memory.cb = sizeof(memory);
    GetProcessMemoryInfo(GetCurrentProcess(), reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&memory), sizeof(memory));
    MEMORYSTATUSEX system{sizeof(system)}; GlobalMemoryStatusEx(&system);
    DWORD handles{}; GetProcessHandleCount(GetCurrentProcess(), &handles);
    std::wostringstream out;
    out << L"Native C++23 / " << widen(backend_name()) << L"\r\n\r\n"
        << L"Working set: " << number(memory.WorkingSetSize / 1048576.) << L" MiB\r\n"
        << L"Private committed: " << number(memory.PrivateUsage / 1048576.) << L" MiB\r\n"
        << L"System memory load: " << system.dwMemoryLoad << L"%\r\n"
        << L"Process handles: " << handles << L"\r\n"
        << L"GDI objects: " << GetGuiResources(GetCurrentProcess(), GR_GDIOBJECTS) << L"\r\n"
        << L"USER objects: " << GetGuiResources(GetCurrentProcess(), GR_USEROBJECTS) << L"\r\n"
        << L"Preview rate: " << number(measured_fps_) << L" fps\r\n"
        << L"Last correction: " << number(last_process_ms_, 2) << L" ms\r\n";
    if (display_) out << L"Preview: " << display_->corrected.width << L" x " << display_->corrected.height << L"\r\n";
    out << L"\r\nNo managed heap or garbage collector.\r\nFrames and GPU bitmaps are reused.\r\nFFmpeg subprocess memory is excluded.";
    SetWindowTextW(diagnostic_text_, out.str().c_str());
}
void Editor::command(Id id) {
    auto state = engine_.state();
    if (id == cancel_export) { job_.request_stop(); status(L"Canceling export..."); return; }
    if (id == open_file) { if (!state.loading && !job_busy_) choose_file(false); return; }
    if (id == open_folder) { if (!state.loading && !job_busy_) choose_file(true); return; }
    if (id == adjustments_toggle || id == hide_panel) { toggle_adjustments(); return; }
    if (id == float_panel) { float_adjustments(); return; }
    if (id == scope_mode) {
        histogram_ = SendMessageW(scope_selector_, CB_GETCURSEL, 0, 0) == 1;
        ShowWindow(log_, histogram_ ? SW_SHOWNA : SW_HIDE); update_scopes(); InvalidateRect(scope_, nullptr, FALSE); return;
    }
    if (id == log_scale) { logarithmic_ = SendMessageW(log_, BM_GETCHECK, 0, 0) == BST_CHECKED; InvalidateRect(scope_, nullptr, FALSE); return; }
    if (id == ribbon_toggle) { ribbon_visible_ = !ribbon_visible_; SetWindowTextW(ribbon_collapse_, ribbon_visible_ ? L"-" : L"+"); layout(); return; }
    if (id == full_close) { toggle_fullscreen(); return; }
    if (id == full_original) {
        full_original_view_ = !full_original_view_;
        InvalidateRect(full_original_, nullptr, FALSE); InvalidateRect(fullscreen_, nullptr, FALSE); return;
    }
    if (state.loading || state.fitting || job_busy_) return;
    if (id == photos || id == videos) {
        show_photos_ = SendMessageW(filter_photos_, BM_GETCHECK, 0, 0) == BST_CHECKED;
        show_videos_ = SendMessageW(filter_videos_, BM_GETCHECK, 0, 0) == BST_CHECKED;
        rebuild_ribbon(); status(L"Media filters updated. Current preview and edits are unchanged."); return;
    }
    if (id == previous) { navigate(-1); return; } if (id == next) { navigate(1); return; }
    if (!state.loaded) return;
    switch (id) {
    case reset: settings_ = Settings{}; engine_.set_settings(settings_); engine_.set_rotation(0); sync_controls(); break;
    case units: feet_ = SendMessageW(depth_units_, CB_GETCURSEL, 0, 0) == 0; sync_controls(); break;
    case water: settings_.water = SendMessageW(water_, CB_GETCURSEL, 0, 0) == 1 ? Water::green : Water::blue; engine_.set_settings(settings_); break;
    case protection: settings_.protect_highlights = SendMessageW(protect_, BM_GETCHECK, 0, 0) == BST_CHECKED; engine_.set_settings(settings_); break;
    case auto_rgb:
        original_ = false; update_scopes();
        if (display_) engine_.auto_rgb(display_->original); break;
    case rotate_left: engine_.set_rotation(rotation_ - 90); break; case rotate_right: engine_.set_rotation(rotation_ + 90); break;
    case horizontal: view_ = View::horizontal; original_ = false; update_scopes(); break;
    case vertical: view_ = View::vertical; original_ = false; update_scopes(); break;
    case original_toggle: view_ = View::single; original_ = !original_; update_scopes(); break;
    case fullscreen_toggle: toggle_fullscreen(); break;
    case play_pause: case full_play: engine_.play(!state.playing); break;
    case export_file: case review_delete: case review_keep: case review_corrected: start_job(id); break;
    default: break;
    }
    for (auto button : preview_buttons_) InvalidateRect(button, nullptr, FALSE);
    InvalidateRect(preview_, nullptr, FALSE);
}
void Editor::shutdown() {
    if (closing_) return;
    closing_ = true;
    job_.request_stop(); thumbnails_.request_stop(); thumb_wake_.notify_all();
    engine_.stop();
    if (job_.joinable()) job_.join(); if (thumbnails_.joinable()) thumbnails_.join();
    fullscreen_surface_.reset(); scope_surface_.reset(); preview_surface_.reset();
    if (fullscreen_) { DestroyWindow(fullscreen_); fullscreen_ = nullptr; }
    if (floating_) { DestroyWindow(floating_); floating_ = nullptr; }
    if (diagnostics_) { DestroyWindow(diagnostics_); diagnostics_ = nullptr; }
}
bool Editor::shortcut(MSG& msg) {
    if (msg.message != WM_KEYDOWN && msg.message != WM_SYSKEYDOWN) return false;
    bool control = (GetKeyState(VK_CONTROL) & 0x8000) != 0, shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
    bool alt = (GetKeyState(VK_MENU) & 0x8000) != 0, repeat = (msg.lParam & (1LL << 30)) != 0;
    if (alt && msg.wParam == 'D') { if (!repeat) toggle_diagnostics(); return true; }
    if (msg.wParam == VK_ESCAPE) {
        if (fullscreen_) toggle_fullscreen(); else if (diagnostics_) toggle_diagnostics(); else return false; return true;
    }
    if (msg.wParam == VK_F12) { if (!repeat) toggle_fullscreen(); return true; }
    if (control && msg.wParam == 'O') {
        auto state = engine_.state();
        if (!repeat && !job_busy_ && !state.loading && !state.fitting) choose_file(shift);
        return true;
    }
    if (control && shift && msg.wParam == 'S') { if (!repeat) start_job(export_file); return true; }
    if (!control && !alt && (msg.wParam == VK_LEFT || msg.wParam == VK_RIGHT)) {
        if (shift && (msg.hwnd == preview_ || msg.hwnd == fullscreen_)) {
            auto state = engine_.state(); engine_.seek(state.position + (msg.wParam == VK_LEFT ? -1 : 1), state.playing);
        } else if (!shift) navigate(msg.wParam == VK_LEFT ? -1 : 1);
        return true;
    }
    wchar_t kind[64]{}; GetClassNameW(msg.hwnd, kind, 64);
    bool field = _wcsicmp(kind, L"Edit") == 0 || _wcsicmp(kind, WC_COMBOBOXW) == 0 || _wcsicmp(kind, TRACKBAR_CLASSW) == 0;
    LONG_PTR style = GetWindowLongPtrW(msg.hwnd, GWL_STYLE);
    bool check = _wcsicmp(kind, L"Button") == 0 && ((style & BS_TYPEMASK) == BS_AUTOCHECKBOX);
    if (!control && !alt && !field && (msg.wParam == 'P' || (fullscreen_ && msg.wParam == VK_SPACE))) {
        if (!repeat && !job_busy_) engine_.play(!engine_.state().playing); return true;
    }
    if (!control && !alt && !field && !check && !fullscreen_) {
        Id action{};
        if (msg.wParam == VK_DELETE) action = review_delete; else if (msg.wParam == VK_SPACE) action = review_keep;
        else if (msg.wParam == VK_RETURN) action = review_corrected; else return false;
        if (!repeat) start_job(action); return true;
    }
    return false;
}
LRESULT CALLBACK Editor::slider_procedure(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp, UINT_PTR, DWORD_PTR data) noexcept {
    auto self = reinterpret_cast<Editor*>(data);
    try {
        if (msg == WM_NCDESTROY) RemoveWindowSubclass(hwnd, slider_procedure, 1);
        if (hwnd == self->list_) {
            if (msg == WM_LBUTTONDOWN && (wp & MK_CONTROL) && !self->job_busy_) {
                self->dragging_ = self->control_drag_ = true;
                self->drag_start_ = {static_cast<short>(LOWORD(lp)), static_cast<short>(HIWORD(lp))};
                SetCapture(hwnd); return 0;
            }
            if ((msg == WM_CAPTURECHANGED || ((msg == WM_LBUTTONUP || msg == WM_MOUSEMOVE) && self->dragging_)) && self->control_drag_)
                return self->message(hwnd, msg, wp, lp);
            return DefSubclassProc(hwnd, msg, wp, lp);
        }
        if (msg == WM_LBUTTONDBLCLK && hwnd != self->timeline_ && IsWindowEnabled(hwnd)) {
            RECT thumb{}; SendMessageW(hwnd, TBM_GETTHUMBRECT, 0, reinterpret_cast<LPARAM>(&thumb));
            POINT point{static_cast<short>(LOWORD(lp)), static_cast<short>(HIWORD(lp))};
            if (PtInRect(&thumb, point)) {
                for (const auto& row : self->rows_) if (row.slider == hwnd) {
                    self->set(row.parameter, 0); self->engine_.set_settings(self->settings_); self->sync_controls(); return 0;
                }
            }
        }
        if ((msg == WM_LBUTTONDOWN || msg == WM_LBUTTONDBLCLK || msg == WM_MOUSEMOVE) && IsWindowEnabled(hwnd)
            && (msg != WM_MOUSEMOVE || (self->slider_drag_ == hwnd && GetCapture() == hwnd && (wp & MK_LBUTTON)))) {
            RECT channel{}, thumb{}; SendMessageW(hwnd, TBM_GETCHANNELRECT, 0, reinterpret_cast<LPARAM>(&channel));
            SendMessageW(hwnd, TBM_GETTHUMBRECT, 0, reinterpret_cast<LPARAM>(&thumb));
            POINT point{static_cast<short>(LOWORD(lp)), static_cast<short>(HIWORD(lp))};
            if (msg != WM_MOUSEMOVE) {
                self->slider_offset_ = PtInRect(&thumb, point) ? point.x - (thumb.left + thumb.right) / 2 : 0;
                self->slider_drag_ = hwnd; SetFocus(hwnd); SetCapture(hwnd);
            }
            int inset = (thumb.right - thumb.left) / 2;
            double fraction = std::clamp((point.x - self->slider_offset_ - channel.left - inset)
                / static_cast<double>(std::max(1L, channel.right - channel.left - 2 * inset)), 0., 1.);
            auto minimum = SendMessageW(hwnd, TBM_GETRANGEMIN, 0, 0), maximum = SendMessageW(hwnd, TBM_GETRANGEMAX, 0, 0);
            SendMessageW(hwnd, TBM_SETPOS, TRUE, minimum + static_cast<LPARAM>(std::lround(fraction * (maximum - minimum))));
            if (hwnd == self->timeline_) self->message(self->main_, WM_HSCROLL, TB_THUMBTRACK, reinterpret_cast<LPARAM>(hwnd));
            else self->slider_changed(hwnd);
            return 0;
        }
        if (msg == WM_LBUTTONUP && self->slider_drag_ == hwnd) {
            self->slider_drag_ = nullptr; if (GetCapture() == hwnd) ReleaseCapture(); return 0;
        }
        if (msg == WM_CAPTURECHANGED && self->slider_drag_ == hwnd) self->slider_drag_ = nullptr;
    } catch (...) { return 0; }
    return DefSubclassProc(hwnd, msg, wp, lp);
}
LRESULT CALLBACK Editor::procedure(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) noexcept {
    auto self = reinterpret_cast<Editor*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (msg == WM_NCCREATE) {
        self = static_cast<Editor*>(reinterpret_cast<CREATESTRUCTW*>(lp)->lpCreateParams);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
        wchar_t name[64]{}; GetClassNameW(hwnd, name, 64);
        if (wcscmp(name, L"SeaClear.Main") == 0) self->main_ = hwnd;
        else if (wcscmp(name, L"SeaClear.Pane") == 0) self->pane_ = hwnd;
        else if (wcscmp(name, L"SeaClear.Preview") == 0) self->preview_ = hwnd;
        else if (wcscmp(name, L"SeaClear.Scope") == 0) self->scope_ = hwnd;
        else if (wcscmp(name, L"SeaClear.Floating") == 0) self->floating_ = hwnd;
        else if (wcscmp(name, L"SeaClear.Fullscreen") == 0) self->fullscreen_ = hwnd;
        else if (wcscmp(name, L"SeaClear.Diagnostics") == 0) self->diagnostics_ = hwnd;
    }
    if (!self) return DefWindowProcW(hwnd, msg, wp, lp);
    try { return self->message(hwnd, msg, wp, lp); }
    catch (const std::exception& error) {
        self->status(L"Native editor error: " + widen(error.what()));
        if (self->smoke_) {
            self->smoke_result_ = 1; self->smoke_log_ += widen(error.what()) + L"\r\n";
            PostMessageW(self->main_, WM_CLOSE, 0, 0);
        }
        return msg == WM_CREATE ? -1 : DefWindowProcW(hwnd, msg, wp, lp);
    }
}
LRESULT Editor::message(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
    case WM_CREATE:
        if (hwnd == main_) { create_controls(); if (smoke_) { smoke_start_ = std::chrono::steady_clock::now(); SetTimer(main_, 99, 50, nullptr); } }
        if (hwnd == main_ || hwnd == floating_ || hwnd == diagnostics_) {
            BOOL dark = TRUE; DwmSetWindowAttribute(hwnd, 20, &dark, sizeof(dark));
        }
        return 0;
    case frame_message: frame_ready(); return 0;
    case thumb_message: receive_thumbnails(); return 0;
    case job_message: receive_job(); return 0;
    case WM_COMMAND:
        if (!updating_ && (HIWORD(wp) == BN_CLICKED || HIWORD(wp) == CBN_SELCHANGE)) command(static_cast<Id>(LOWORD(wp)));
        return 0;
    case WM_HSCROLL:
        if (reinterpret_cast<HWND>(lp) == timeline_) {
            if (updating_) return 0;
            auto state = engine_.state();
            if (LOWORD(wp) == TB_THUMBTRACK || LOWORD(wp) == TB_THUMBPOSITION || LOWORD(wp) == TB_ENDTRACK
                || LOWORD(wp) == TB_LINEUP || LOWORD(wp) == TB_LINEDOWN || LOWORD(wp) == TB_PAGEUP || LOWORD(wp) == TB_PAGEDOWN) {
                double position = SendMessageW(timeline_, TBM_GETPOS, 0, 0) / 10000. * state.media.last_frame();
                engine_.seek(position, state.playing);
            }
        } else slider_changed(reinterpret_cast<HWND>(lp));
        return 0;
    case WM_VSCROLL:
        if (hwnd == pane_) {
            SCROLLINFO value{sizeof(value), SIF_ALL}; GetScrollInfo(pane_, SB_VERT, &value);
            switch (LOWORD(wp)) {
            case SB_LINEUP: scroll_ -= 24; break; case SB_LINEDOWN: scroll_ += 24; break;
            case SB_PAGEUP: scroll_ -= static_cast<int>(value.nPage); break; case SB_PAGEDOWN: scroll_ += static_cast<int>(value.nPage); break;
            case SB_THUMBTRACK: scroll_ = value.nTrackPos; break; case SB_TOP: scroll_ = 0; break; case SB_BOTTOM: scroll_ = pane_height_; break;
            default: break;
            } layout_panel();
        } return 0;
    case WM_MOUSEWHEEL:
        if (hwnd == pane_ || IsChild(pane_, hwnd)) { scroll_ -= GET_WHEEL_DELTA_WPARAM(wp) / WHEEL_DELTA * 72; layout_panel(); return 0; }
        break;
    case WM_SIZE:
        if (hwnd == main_) layout();
        else if (hwnd == floating_) {
            RECT r{}; GetClientRect(hwnd, &r); MoveWindow(pane_, 0, 0, r.right, r.bottom, TRUE); layout_panel();
        } else if (hwnd == pane_) layout_panel();
        else if (hwnd == diagnostics_ && diagnostic_text_) {
            RECT r{}; GetClientRect(hwnd, &r); MoveWindow(diagnostic_text_, 10, 10, r.right - 20, r.bottom - 20, TRUE);
        }
        return 0;
    case WM_GETMINMAXINFO: {
        auto info = reinterpret_cast<MINMAXINFO*>(lp);
        if (hwnd == main_) info->ptMinTrackSize = {MulDiv(980, dpi_, 96), MulDiv(660, dpi_, 96)};
        else if (hwnd == floating_) info->ptMinTrackSize = {MulDiv(350, dpi_, 96), MulDiv(520, dpi_, 96)};
        return 0;
    }
    case WM_DPICHANGED:
        if (hwnd == main_ || hwnd == floating_ || hwnd == fullscreen_ || hwnd == diagnostics_) {
            if (hwnd == main_) dpi_ = HIWORD(wp);
            auto r = reinterpret_cast<RECT*>(lp);
            SetWindowPos(hwnd, nullptr, r->left, r->top, r->right - r->left, r->bottom - r->top, SWP_NOZORDER | SWP_NOACTIVATE);
            update_fonts();
            layout();
        } return 0;
    case WM_ERASEBKGND: {
        RECT r{}; GetClientRect(hwnd, &r); FillRect(reinterpret_cast<HDC>(wp), &r,
            hwnd == pane_ || hwnd == floating_ ? panel_brush_.get() : background_.get()); return 1;
    }
    case WM_CTLCOLORSTATIC: case WM_CTLCOLORBTN: case WM_CTLCOLOREDIT: {
        HDC dc = reinterpret_cast<HDC>(wp); SetTextColor(dc, foreground); SetBkMode(dc, TRANSPARENT);
        for (const auto& row : rows_) if (reinterpret_cast<HWND>(lp) == row.label) {
            if (row.parameter == Parameter::red || row.parameter == Parameter::red_luma) SetTextColor(dc, RGB(255, 115, 128));
            if (row.parameter == Parameter::green || row.parameter == Parameter::green_luma) SetTextColor(dc, RGB(93, 224, 142));
            if (row.parameter == Parameter::blue || row.parameter == Parameter::blue_luma) SetTextColor(dc, RGB(108, 157, 255));
            break;
        }
        return reinterpret_cast<LRESULT>(hwnd == pane_ ? panel_brush_.get() : background_.get());
    }
    case WM_DRAWITEM: {
        auto draw = reinterpret_cast<DRAWITEMSTRUCT*>(lp);
        if (draw->CtlType != ODT_BUTTON) break;
        bool disabled = (draw->itemState & ODS_DISABLED) != 0, down = (draw->itemState & ODS_SELECTED) != 0;
        bool active = (draw->CtlID == horizontal && view_ == View::horizontal) || (draw->CtlID == vertical && view_ == View::vertical)
            || (draw->CtlID == original_toggle && original_) || (draw->CtlID == full_original && full_original_view_);
        unique_brush brush(CreateSolidBrush(active ? RGB(50, 100, 92) : down ? RGB(44, 80, 90) : RGB(34, 57, 70)));
        FillRect(draw->hDC, &draw->rcItem, brush.get()); SetBkMode(draw->hDC, TRANSPARENT);
        SetTextColor(draw->hDC, disabled ? RGB(106, 125, 134) : foreground);
        selected_object selected(draw->hDC, reinterpret_cast<HFONT>(SendMessageW(draw->hwndItem, WM_GETFONT, 0, 0)));
        std::wstring text = control_text(draw->hwndItem);
        DrawTextW(draw->hDC, text.c_str(), static_cast<int>(text.size()), &draw->rcItem, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        if (draw->itemState & ODS_FOCUS) { RECT focus = draw->rcItem; InflateRect(&focus, -3, -3); DrawFocusRect(draw->hDC, &focus); }
        return TRUE;
    }
    case WM_PAINT: {
        PAINTSTRUCT paint{}; BeginPaint(hwnd, &paint); EndPaint(hwnd, &paint);
        if (hwnd == preview_ && preview_surface_) preview_surface_->preview(display_.get(), view_, original_, rotation_);
        else if (hwnd == scope_ && scope_surface_) scope_surface_->scope(scope_display_ ? &scope_display_->scopes : nullptr, histogram_, logarithmic_);
        else if (hwnd == fullscreen_ && fullscreen_surface_) fullscreen_surface_->preview(display_.get(), View::single, full_original_view_, rotation_);
        else if (hwnd == main_) {
            window_dc drawing(main_); HDC dc = drawing.get(); selected_object selected(dc, title_font_.get());
            SetBkMode(dc, TRANSPARENT); SetTextColor(dc, RGB(77, 220, 195));
            RECT title{MulDiv(60, dpi_, 96), MulDiv(14, dpi_, 96), MulDiv(290, dpi_, 96), MulDiv(52, dpi_, 96)};
            DrawTextW(dc, L"SeaClear", -1, &title, DT_SINGLELINE | DT_VCENTER);
            auto icon = LoadIconW(instance_, MAKEINTRESOURCEW(101));
            DrawIconEx(dc, MulDiv(14, dpi_, 96), MulDiv(18, dpi_, 96), icon, MulDiv(36, dpi_, 96), MulDiv(36, dpi_, 96), 0, nullptr, DI_NORMAL);
        }
        return 0;
    }
    case WM_LBUTTONDOWN:
        if (hwnd == preview_ || hwnd == fullscreen_) {
            if (job_busy_ || engine_.state().loading || engine_.state().fitting) return 0;
            SetFocus(hwnd); dragging_ = true; control_drag_ = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
            drag_start_ = {static_cast<short>(LOWORD(lp)), static_cast<short>(HIWORD(lp))};
            auto state = engine_.state(); drag_position_ = state.position;
            if (!control_drag_) engine_.play(false); SetCapture(hwnd);
        } return 0;
    case WM_MOUSEMOVE:
        if (dragging_ && !control_drag_ && (wp & MK_LBUTTON)) {
            auto state = engine_.state();
            if (state.media.video) {
                RECT r{}; GetClientRect(hwnd, &r); double delta = static_cast<short>(LOWORD(lp)) - drag_start_.x;
                engine_.seek(drag_position_ + delta / std::max(1L, r.right) * state.media.duration, false);
            }
        } return 0;
    case WM_LBUTTONUP:
        if (dragging_) {
            int delta = static_cast<short>(LOWORD(lp)) - drag_start_.x;
            dragging_ = false; ReleaseCapture();
            if (control_drag_ && std::abs(delta) >= MulDiv(40, dpi_, 96)) navigate(delta < 0 ? -1 : 1);
        } return 0;
    case WM_CAPTURECHANGED: dragging_ = false; return 0;
    case WM_NOTIFY: {
        auto note = reinterpret_cast<NMHDR*>(lp);
        if (note->hwndFrom == list_ && note->code == LVN_ITEMCHANGED && !rebuilding_) {
            auto change = reinterpret_cast<NMLISTVIEW*>(lp);
            if ((change->uNewState & LVIS_SELECTED) && !(change->uOldState & LVIS_SELECTED)
                && change->iItem >= 0 && change->iItem != selected_ && !job_busy_) {
                engine_.open(items_[visible_.at(change->iItem)].info.path);
            }
        } else if (note->hwndFrom == list_ && note->code == LVN_GETINFOTIPW) {
            auto tip = reinterpret_cast<NMLVGETINFOTIPW*>(lp);
            if (tip->iItem >= 0 && tip->iItem < static_cast<int>(visible_.size()))
                wcsncpy_s(tip->pszText, tip->cchTextMax, items_[visible_[tip->iItem]].info.path.c_str(), _TRUNCATE);
        }
        return 0;
    }
    case WM_DROPFILES: {
        auto drop = reinterpret_cast<HDROP>(wp); UINT length = DragQueryFileW(drop, 0, nullptr, 0);
        unique_resource<HDROP, DragFinish> dropped_files(drop);
        std::wstring path(length + 1, L'\0'); DragQueryFileW(drop, 0, path.data(), length + 1);
        path.resize(length); open_path(path); return 0;
    }
    case WM_TIMER:
        if (hwnd == diagnostics_) diagnostics();
        else if (hwnd == main_ && wp == 99) smoke_tick();
        else if (hwnd == main_) {
            measured_fps_ = static_cast<double>(frame_count_ - last_frame_count_); last_frame_count_ = frame_count_;
            if (job_busy_ && progress_.load() >= 0) status(L"Exporting full-resolution video... " + number(progress_.load() * 100, 0) + L"%");
        } return 0;
    case WM_CLOSE:
        if (hwnd == floating_) { if (!closing_) dock_adjustments(); else DestroyWindow(hwnd); }
        else if (hwnd == fullscreen_) toggle_fullscreen();
        else if (hwnd == diagnostics_) toggle_diagnostics();
        else if (hwnd == main_) { shutdown(); DestroyWindow(hwnd); }
        return 0;
    case WM_DESTROY:
        if (hwnd == main_) PostQuitMessage(smoke_result_); return 0;
    case WM_NCDESTROY:
        if (hwnd == main_) main_ = nullptr;
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0); break;
    default: break;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}
void Editor::smoke_tick() {
    auto require = [](bool condition, const char* text) { if (!condition) throw std::runtime_error(text); };
    if (std::chrono::steady_clock::now() - smoke_start_ > std::chrono::seconds(70))
        throw std::runtime_error("Native desktop smoke test timed out.");
    auto state = engine_.state();
    if (smoke_step_ == 0) {
        wchar_t temp[MAX_PATH]{}; GetTempPathW(MAX_PATH, temp);
        smoke_folder_ = fs::path(temp) / (L"SeaClearCpp-smoke-" + std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount64()));
        require(fs::create_directory(smoke_folder_), "Could not create isolated UI fixture folder.");
        Gdiplus::Bitmap image(64, 48, PixelFormat32bppARGB);
        for (UINT y = 0; y < 48; ++y) for (UINT x = 0; x < 64; ++x)
            image.SetPixel(x, y, Gdiplus::Color(255, static_cast<BYTE>(x * 3 + 30), static_cast<BYTE>(y * 4 + 30), 160));
        CLSID png{0x557cf406, 0x1a04, 0x11d3, {0x9a,0x73,0x00,0x00,0xf8,0x1e,0xf3,0x2e}};
        require(image.Save((smoke_folder_ / L"one.png").c_str(), &png) == Gdiplus::Ok, "Could not create native UI photo fixture.");
        fs::copy_file(smoke_folder_ / L"one.png", smoke_folder_ / L"two.png");
        open_path(smoke_folder_); ++smoke_step_; return;
    }
    if (smoke_step_ == 1 && state.loaded && display_) {
        auto saved_settings = settings_;
        SendMessageW(depth_units_, CB_SETCURSEL, 1, 0); command(units);
        require(settings_ == saved_settings && !feet_, "Unit switching changed the physical correction.");
        SendMessageW(depth_units_, CB_SETCURSEL, 0, 0); command(units);
        auto& red = *std::find_if(rows_.begin(), rows_.end(), [](const Row& row) { return row.parameter == Parameter::red; });
        RECT channel{}, thumb{}; SendMessageW(red.slider, TBM_GETCHANNELRECT, 0, reinterpret_cast<LPARAM>(&channel));
        auto click = MAKELPARAM(channel.right - 1, (channel.top + channel.bottom) / 2);
        SendMessageW(red.slider, WM_LBUTTONDOWN, MK_LBUTTON, click); SendMessageW(red.slider, WM_LBUTTONUP, 0, click);
        require(settings_.gain[0] > 1.8, "Trackbar click did not move directly to the chosen value.");
        SendMessageW(red.slider, TBM_GETTHUMBRECT, 0, reinterpret_cast<LPARAM>(&thumb));
        SendMessageW(red.slider, WM_LBUTTONDBLCLK, MK_LBUTTON, MAKELPARAM((thumb.left + thumb.right) / 2, (thumb.top + thumb.bottom) / 2));
        require(settings_.gain[0] == 0 && settings_.gain[1] == saved_settings.gain[1], "Thumb double-click did not reset only red.");
        settings_ = saved_settings; engine_.set_settings(settings_);
        command(horizontal); require(view_ == View::horizontal, "Horizontal comparison failed.");
        settings_.exposure = 2; engine_.set_settings(settings_); engine_.set_rotation(90);
        command(auto_rgb); ++smoke_step_; return;
    }
    if (smoke_step_ == 2 && !state.fitting && state.settings.protect_highlights && display_ && display_->rotation == 90) {
        require(SendMessageW(protect_, BM_GETCHECK, 0, 0) == BST_CHECKED, "Auto RGB did not synchronize native controls.");
        auto saved = display_->original;
        SendMessageW(filter_photos_, BM_SETCHECK, BST_UNCHECKED, 0);
        SendMessageW(filter_videos_, BM_SETCHECK, BST_UNCHECKED, 0); command(photos);
        require(visible_.empty() && display_->original == saved, "Filtering discarded the open preview.");
        SendMessageW(filter_photos_, BM_SETCHECK, BST_CHECKED, 0); command(photos);
        require(visible_.size() == 2, "Photo filter did not restore the ribbon.");
        command(adjustments_toggle); require(!dock_visible_, "Adjustments did not collapse.");
        command(adjustments_toggle); command(float_panel); require(floating_ && GetParent(pane_) == floating_, "Adjustments did not float.");
        command(adjustments_toggle); require(!IsWindowVisible(floating_), "Floating adjustments did not hide.");
        command(adjustments_toggle); dock_adjustments(); require(GetParent(pane_) == main_, "Adjustments did not redock.");
        command(ribbon_toggle); require(!ribbon_visible_, "Ribbon did not collapse."); command(ribbon_toggle);
        toggle_diagnostics(); require(diagnostic_text_ && GetWindowTextLengthW(diagnostic_text_) > 20, "Native diagnostics are empty."); toggle_diagnostics();
        toggle_fullscreen(); require(fullscreen_ != nullptr, "Fullscreen failed."); toggle_fullscreen();
        require(!full_play_ && !full_original_ && !full_close_, "Fullscreen retained destroyed control handles.");
        command(vertical); command(original_toggle); require(original_, "Original comparison failed."); command(original_toggle);
        RECT original{}, toggle{}; GetWindowRect(preview_buttons_[5], &original); GetWindowRect(preview_buttons_[6], &toggle);
        require(toggle.left >= original.right, "Adjustments toggle is not right of the crossed-circle button.");
        smoke_export_ = smoke_folder_ / L"export.png"; start_job(export_file, smoke_export_); ++smoke_step_; return;
    }
    if (smoke_step_ == 3 && !job_busy_ && fs::exists(smoke_export_)) {
        auto exported = load_photo(smoke_export_, 0);
        require(exported.width == 48 && exported.height == 64, "Native UI export lost full-resolution rotation.");
        SendMessageW(list_, WM_LBUTTONDOWN, MK_LBUTTON | MK_CONTROL, MAKELPARAM(20, 20));
        SendMessageW(list_, WM_MOUSEMOVE, MK_LBUTTON | MK_CONTROL, MAKELPARAM(160, 20));
        SendMessageW(list_, WM_LBUTTONUP, MK_CONTROL, MAKELPARAM(160, 20));
        ++smoke_step_; return;
    }
    if (smoke_step_ == 4 && !state.loading && state.media.path.filename() == L"two.png") {
        start_job(review_keep); ++smoke_step_; return;
    }
    if (smoke_step_ == 5 && !job_busy_ && visible_.size() == 1 && !state.loading) {
        require(fs::exists(smoke_folder_ / L"one.png") && fs::exists(smoke_folder_ / L"two.png"),
            "Keep as-is changed source files.");
        smoke_log_ += L"PASS native Direct3D/Direct2D rendering, async photo load, correction, auto RGB, scopes, filters,\r\n"
            L"panel hide/float/dock, ribbon collapse and Ctrl-drag, units, slider click/reset, fullscreen,\r\n"
            L"diagnostics, rotation, export and keep-as-is.\r\n";
        PostMessageW(main_, WM_CLOSE, 0, 0); ++smoke_step_;
    }
}
int Editor::run(const std::wstring& argument) {
    const wchar_t* classes[]{L"SeaClear.Main", L"SeaClear.Pane", L"SeaClear.Preview", L"SeaClear.Scope",
        L"SeaClear.Floating", L"SeaClear.Fullscreen", L"SeaClear.Diagnostics"};
    for (auto name : classes) {
        WNDCLASSEXW type{sizeof(type)}; type.hInstance = instance_; type.lpfnWndProc = procedure;
        type.hCursor = LoadCursorW(nullptr, IDC_ARROW); type.hIcon = LoadIconW(instance_, MAKEINTRESOURCEW(101));
        type.hIconSm = type.hIcon; type.lpszClassName = name; type.style = CS_DBLCLKS;
        if (!RegisterClassExW(&type) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) throw std::runtime_error("Could not register native editor window.");
    }
    dpi_ = GetDpiForSystem();
    main_ = CreateWindowExW(0, classes[0], L"SeaClear | Native C++23 underwater photo & video studio",
        WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN, CW_USEDEFAULT, CW_USEDEFAULT,
        MulDiv(1320, dpi_, 96), MulDiv(920, dpi_, 96), nullptr, nullptr, instance_, this);
    if (!main_) throw std::runtime_error("Could not create the native editor window.");
    ShowWindow(main_, SW_SHOW); UpdateWindow(main_);
    if (!argument.empty()) open_path(argument);
    MSG msg{};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        if (shortcut(msg)) continue;
        if (msg.message == WM_MOUSEWHEEL && (msg.hwnd == pane_ || IsChild(pane_, msg.hwnd))) {
            SendMessageW(pane_, WM_MOUSEWHEEL, msg.wParam, msg.lParam); continue;
        }
        HWND dialog = GetAncestor(msg.hwnd, GA_ROOT);
        if (!IsDialogMessageW(dialog, &msg)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    }
    if (smoke_) {
        wchar_t executable[32768]{}; GetModuleFileNameW(nullptr, executable, 32768);
        std::wofstream log(fs::path(executable).parent_path() / L"native-ui-smoke.log"); log << smoke_log_;
        if (!smoke_folder_.empty() && smoke_folder_.filename().wstring().starts_with(L"SeaClearCpp-smoke-")) fs::remove_all(smoke_folder_);
    }
    return static_cast<int>(msg.wParam);
}
}
int run_editor(void* instance, const std::wstring& argument, bool self_test) {
    Editor editor(static_cast<HINSTANCE>(instance), self_test); return editor.run(argument);
}
}
