#pragma once
#include "win.hpp"
#include "seaclear/engine.hpp"

namespace seaclear {
enum class View { single, horizontal, vertical };
class Surface {
public:
    explicit Surface(HWND);
    ~Surface();
    Surface(const Surface&) = delete;
    Surface& operator=(const Surface&) = delete;
    void resize();
    void preview(const Display*, View, bool original, int rotation);
    void scope(const Scopes*, bool histogram, bool logarithmic);
private:
    struct Impl;
    HWND window_;
    std::unique_ptr<Impl> impl_;
};
}
