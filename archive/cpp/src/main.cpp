#include "win.hpp"
#include "seaclear/editor.hpp"
#include "seaclear/media.hpp"
#include <shellapi.h>
#include <fstream>

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int) {
    bool self_test = false;
    try {
        seaclear::ComApartment apartment;
        seaclear::GdiPlusSession imaging;
        INITCOMMONCONTROLSEX controls{sizeof(controls), ICC_STANDARD_CLASSES | ICC_BAR_CLASSES | ICC_LISTVIEW_CLASSES};
        if (!InitCommonControlsEx(&controls)) throw std::runtime_error("Could not initialize Windows controls.");
        int count{};
        auto args = CommandLineToArgvW(GetCommandLineW(), &count);
        if (!args) throw std::runtime_error("Could not read the command line.");
        seaclear::unique_resource<HLOCAL, LocalFree> arguments(args);
        std::wstring argument = count > 1 ? args[1] : L"";
        self_test = argument == L"--self-test";
        if (self_test) argument.clear();
        return seaclear::run_editor(instance, argument, self_test);
    } catch (const std::exception& error) {
        if (!self_test) MessageBoxW(nullptr, seaclear::widen(error.what()).c_str(), L"SeaClear native", MB_OK | MB_ICONERROR);
        wchar_t executable[32768]{}; GetModuleFileNameW(nullptr, executable, 32768);
        std::ofstream log(std::filesystem::path(executable).parent_path() / L"native-ui-smoke.log");
        log << "FAIL " << error.what() << '\n'; return 1;
    }
}
