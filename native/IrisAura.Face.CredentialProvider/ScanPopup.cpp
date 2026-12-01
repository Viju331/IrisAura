// Face-scan popup — see ScanPopup.h (ADR 0019).

#include "ScanPopup.h"

#include <algorithm>
#include <cmath>
#include <new>

// GDI+ uses min/max; the project defines NOMINMAX.
namespace Gdiplus
{
    using std::max;
    using std::min;
}
#include <objidl.h>
#include <gdiplus.h>

HINSTANCE g_module = nullptr;

namespace
{
    constexpr wchar_t ClassName[] = L"IrisAuraFaceScanPopup";
    constexpr UINT_PTR TimerId = 1;
    constexpr UINT FrameMs = 33;          // ~30 fps while visible
    constexpr ULONGLONG FadeInMs = 160;
    constexpr ULONGLONG CheckDrawMs = 260;
    constexpr ULONGLONG HoldMatchedMs = 900;
    constexpr ULONGLONG HoldFailedMs = 1300;
    constexpr ULONGLONG FadeOutMs = 220;
    constexpr ULONGLONG MaxLifetimeMs = 75000; // three tries plus waiting for a face; never linger longer
    constexpr int DotCount = 3;                // one dot per try (FaceCredential::MaxTries)
    constexpr double Pi = 3.14159265358979323846;

    struct Popup
    {
        std::shared_ptr<ScanState> state;
        ULONGLONG start = 0;
        ULONGLONG terminalAt = 0;
        int size = 120;
        int x = 0;
        int y = 0;
        ULONG_PTR gdiplus = 0;
        unsigned ticks = 0;
        int lastMisses = 0;
        ULONGLONG missAt = 0;
    };

    void AddRoundRect(Gdiplus::GraphicsPath& path, float x, float y, float w, float h, float r)
    {
        const float d = r * 2;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
    }

    // Draws one frame into a premultiplied 32-bit buffer of size × size.
    BYTE Draw(Popup& p, void* bits, ULONGLONG now)
    {
        using namespace Gdiplus;
        const int s = p.size;
        Bitmap bitmap(s, s, s * 4, PixelFormat32bppPARGB, static_cast<BYTE*>(bits));
        Graphics g(&bitmap);
        g.SetSmoothingMode(SmoothingModeAntiAlias);
        g.SetPixelOffsetMode(PixelOffsetModeHighQuality);
        g.Clear(Color(0, 0, 0, 0));

        const auto phase = static_cast<ScanPhase>(p.state->phase.load());
        if (phase == ScanPhase::Waiting)
        {
            p.start = now; // fade in and the lifetime count from when the scan really starts
            return 0;
        }

        if (phase != ScanPhase::Scanning && p.terminalAt == 0)
        {
            p.terminalAt = now;
        }

        const float k = s / 120.0f;
        const double t = static_cast<double>(now - p.start);
        const double sinceEnd = p.terminalAt == 0 ? 0 : static_cast<double>(now - p.terminalAt);

        // Failure (final, or one missed try): a short horizontal shake.
        const int misses = p.state->misses.load();
        if (misses != p.lastMisses)
        {
            p.lastMisses = misses;
            p.missAt = now;
        }

        float shake = 0;
        const double sinceMiss = p.missAt == 0 ? 1e9 : static_cast<double>(now - p.missAt);
        const double shakeAge = phase == ScanPhase::Failed ? sinceEnd : phase == ScanPhase::Scanning ? sinceMiss : 1e9;
        if (shakeAge < 420)
        {
            shake = static_cast<float>(std::sin(shakeAge / 1000.0 * 2 * Pi * 9) * 6 * k * (1 - shakeAge / 420));
        }

        // Glass square: Aura.Void at 94 %, Frost edge.
        GraphicsPath square;
        AddRoundRect(square, 0.5f + shake, 0.5f, s - 1.0f, s - 1.0f, 30 * k);
        SolidBrush fill(Color(240, 6, 7, 14));
        g.FillPath(&fill, &square);
        Pen edge(Color(64, 226, 230, 244), 1.2f * k);
        g.DrawPath(&edge, &square);

        const Color cyan(255, 34, 195, 242);   // Aura.Cyan
        const Color blue(255, 74, 146, 242);   // Aura.Blue
        const Color violet(255, 138, 63, 242); // Aura.Violet
        const Color frost(255, 226, 230, 244); // Aura.Frost
        const Color error(255, 255, 77, 94);   // Aura.Error

        const float cx = 60 * k + shake;
        const float cy = 60 * k;

        // Corner brackets (pulse while scanning).
        BYTE bracketAlpha = 255;
        if (phase == ScanPhase::Scanning)
        {
            bracketAlpha = static_cast<BYTE>(170 + 85 * (0.5 + 0.5 * std::sin(t / 1000.0 * 2 * Pi * 1.2)));
        }

        const Color bracketColor = phase == ScanPhase::Failed ? error : phase == ScanPhase::Matched ? cyan
            : Color(bracketAlpha, frost.GetR(), frost.GetG(), frost.GetB());
        Pen bracket(bracketColor, 4.2f * k);
        bracket.SetStartCap(LineCapRound);
        bracket.SetEndCap(LineCapRound);
        bracket.SetLineJoin(LineJoinRound);
        const float m = 30 * k, l = 15 * k, e = 90 * k;
        const PointF corners[4][3] = {
            { { m + shake, m + l }, { m + shake, m }, { m + l + shake, m } },
            { { e - l + shake, m }, { e + shake, m }, { e + shake, m + l } },
            { { m + shake, e - l }, { m + shake, e }, { m + l + shake, e } },
            { { e - l + shake, e }, { e + shake, e }, { e + shake, e - l } },
        };
        for (const auto& corner : corners)
        {
            g.DrawLines(&bracket, corner, 3);
        }

        if (phase == ScanPhase::Matched)
        {
            // Check, drawn on.
            const double progress = std::min(1.0, sinceEnd / CheckDrawMs);
            const PointF a(44 * k + shake, 61 * k), b(55 * k + shake, 72 * k), c(77 * k + shake, 48 * k);
            Pen check(cyan, 6.0f * k);
            check.SetStartCap(LineCapRound);
            check.SetEndCap(LineCapRound);
            check.SetLineJoin(LineJoinRound);
            if (progress < 0.4)
            {
                const double f = progress / 0.4;
                g.DrawLine(&check, a, PointF(static_cast<REAL>(a.X + (b.X - a.X) * f), static_cast<REAL>(a.Y + (b.Y - a.Y) * f)));
            }
            else
            {
                const double f = (progress - 0.4) / 0.6;
                const PointF path[3] = { a, b, PointF(static_cast<REAL>(b.X + (c.X - b.X) * f), static_cast<REAL>(b.Y + (c.Y - b.Y) * f)) };
                g.DrawLines(&check, path, 3);
            }
        }
        else
        {
            // Bracket-person mark: head and shoulders.
            const Color personColor = phase == ScanPhase::Failed ? error : frost;
            SolidBrush person(personColor);
            g.FillEllipse(&person, cx - 8.5f * k, 41 * k, 17 * k, 17 * k);
            GraphicsPath shoulders;
            shoulders.AddArc(cx - 17 * k, 62 * k, 34 * k, 30 * k, 180, 180);
            shoulders.CloseFigure();
            g.FillPath(&person, &shoulders);
        }

        if (phase == ScanPhase::Scanning)
        {
            // Aura-ring sweep: a cyan → violet arc circling the mark.
            const float r = 42 * k;
            LinearGradientBrush ring(PointF(cx - r, cy - r), PointF(cx + r, cy + r), cyan, violet);
            Pen sweep(&ring, 3.0f * k);
            sweep.SetStartCap(LineCapRound);
            sweep.SetEndCap(LineCapRound);
            const float angle = static_cast<float>(std::fmod(t / 1000.0 * 300, 360.0));
            g.DrawArc(&sweep, cx - r, cy - r, 2 * r, 2 * r, angle, 95);
            Pen trail(Color(70, blue.GetR(), blue.GetG(), blue.GetB()), 3.0f * k);
            g.DrawArc(&trail, cx - r, cy - r, 2 * r, 2 * r, angle - 40, 40);
        }

        // One dot per try: missed tries in Aura.Error, the rest dim Frost.
        if (phase != ScanPhase::Matched)
        {
            for (int i = 0; i < DotCount; ++i)
            {
                const bool missed = i < misses;
                SolidBrush dot(missed ? error : Color(90, frost.GetR(), frost.GetG(), frost.GetB()));
                const float dx = cx + (i - 1) * 10 * k;
                g.FillEllipse(&dot, dx - 2.6f * k, 104 * k, 5.2f * k, 5.2f * k);
            }
        }

        // Window opacity: fade in, hold, fade out.
        double alpha = std::min(1.0, t / FadeInMs);
        if (p.terminalAt != 0)
        {
            const double hold = static_cast<double>(phase == ScanPhase::Matched ? HoldMatchedMs : phase == ScanPhase::Failed ? HoldFailedMs : 0);
            if (sinceEnd > hold)
            {
                alpha = std::min(alpha, std::max(0.0, 1 - (sinceEnd - hold) / FadeOutMs)); // never flash up
            }
        }
        else if (t > MaxLifetimeMs)
        {
            alpha = std::max(0.0, 1 - (t - MaxLifetimeMs) / FadeOutMs);
        }

        return static_cast<BYTE>(alpha * 255);
    }

    // Renders the current frame. Returns false when the popup has finished (faded out).
    bool Render(HWND window, Popup& p) noexcept
    {
        try
        {
            BITMAPINFO info{};
            info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
            info.bmiHeader.biWidth = p.size;
            info.bmiHeader.biHeight = -p.size;
            info.bmiHeader.biPlanes = 1;
            info.bmiHeader.biBitCount = 32;
            info.bmiHeader.biCompression = BI_RGB;
            void* bits = nullptr;
            HDC screen = ::GetDC(nullptr);
            HDC memory = ::CreateCompatibleDC(screen);
            HBITMAP dib = ::CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
            if (memory == nullptr || dib == nullptr || bits == nullptr)
            {
                if (dib != nullptr)
                {
                    ::DeleteObject(dib);
                }

                if (memory != nullptr)
                {
                    ::DeleteDC(memory);
                }

                ::ReleaseDC(nullptr, screen);
                return false;
            }

            HGDIOBJ old = ::SelectObject(memory, dib);
            const ULONGLONG now = ::GetTickCount64();
            const BYTE alpha = Draw(p, bits, now);
            POINT position{ p.x, p.y };
            SIZE size{ p.size, p.size };
            POINT origin{ 0, 0 };
            BLENDFUNCTION blend{ AC_SRC_OVER, 0, alpha, AC_SRC_ALPHA };
            ::UpdateLayeredWindow(window, screen, &position, &size, memory, &origin, 0, &blend, ULW_ALPHA);
            ::SelectObject(memory, old);
            ::DeleteObject(dib);
            ::DeleteDC(memory);
            ::ReleaseDC(nullptr, screen);

            const bool finished = (p.terminalAt != 0 || now - p.start > MaxLifetimeMs) && alpha == 0;
            return !finished;
        }
        catch (...)
        {
            return false;
        }
    }

    LRESULT CALLBACK WindowProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam) noexcept
    {
        auto* p = reinterpret_cast<Popup*>(::GetWindowLongPtrW(window, GWLP_USERDATA));
        switch (message)
        {
        case WM_TIMER:
            if (p != nullptr && wParam == TimerId)
            {
                if (!Render(window, *p))
                {
                    ::DestroyWindow(window);
                    return 0;
                }

                // Stay above the sign-in screen's own windows while animating.
                if (++p->ticks % 8 == 0)
                {
                    ::SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                }
            }

            return 0;
        case WM_MOUSEACTIVATE:
            return MA_NOACTIVATE;
        case WM_NCDESTROY:
            if (p != nullptr)
            {
                ::KillTimer(window, TimerId);
                ::SetWindowLongPtrW(window, GWLP_USERDATA, 0);
                const ULONG_PTR token = p->gdiplus;
                delete p;
                if (token != 0)
                {
                    Gdiplus::GdiplusShutdown(token);
                }

                ModuleRelease();
            }

            break;
        default:
            break;
        }

        return ::DefWindowProcW(window, message, wParam, lParam);
    }

    bool EnsureClass() noexcept
    {
        WNDCLASSEXW existing{ sizeof(WNDCLASSEXW) };
        if (::GetClassInfoExW(g_module, ClassName, &existing))
        {
            return true;
        }

        WNDCLASSEXW wc{ sizeof(WNDCLASSEXW) };
        wc.lpfnWndProc = WindowProc;
        wc.hInstance = g_module;
        wc.lpszClassName = ClassName;
        wc.hCursor = ::LoadCursorW(nullptr, IDC_ARROW);
        return ::RegisterClassExW(&wc) != 0 || ::GetLastError() == ERROR_CLASS_ALREADY_EXISTS;
    }
}

HWND ShowScanPopup(HWND owner, const std::shared_ptr<ScanState>& state) noexcept
{
    try
    {
        if (g_module == nullptr || state == nullptr || !EnsureClass())
        {
            return nullptr;
        }

        auto* p = new (std::nothrow) Popup();
        if (p == nullptr)
        {
            return nullptr;
        }

        Gdiplus::GdiplusStartupInput input;
        if (Gdiplus::GdiplusStartup(&p->gdiplus, &input, nullptr) != Gdiplus::Ok)
        {
            delete p;
            return nullptr;
        }

        p->state = state;
        p->start = ::GetTickCount64();
        HMONITOR monitor = owner != nullptr ? ::MonitorFromWindow(owner, MONITOR_DEFAULTTOPRIMARY) : ::MonitorFromPoint(POINT{ 0, 0 }, MONITOR_DEFAULTTOPRIMARY);
        MONITORINFO mi{ sizeof(MONITORINFO) };
        ::GetMonitorInfoW(monitor, &mi);
        UINT dpi = owner != nullptr ? ::GetDpiForWindow(owner) : 0;
        if (dpi == 0)
        {
            dpi = ::GetDpiForSystem();
        }

        p->size = ::MulDiv(120, static_cast<int>(dpi), 96);
        p->x = mi.rcMonitor.left + ((mi.rcMonitor.right - mi.rcMonitor.left) - p->size) / 2;
        p->y = mi.rcMonitor.top + ::MulDiv(36, static_cast<int>(dpi), 96);

        HWND window = ::CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
            ClassName, L"IrisAura face scan", WS_POPUP, p->x, p->y, p->size, p->size, owner, nullptr, g_module, nullptr);
        if (window == nullptr)
        {
            Gdiplus::GdiplusShutdown(p->gdiplus);
            delete p;
            return nullptr;
        }

        ModuleAddRef(); // released in WM_NCDESTROY
        ::SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(p));
        Render(window, *p);
        ::ShowWindow(window, SW_SHOWNOACTIVATE);
        ::SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        ::SetTimer(window, TimerId, FrameMs, nullptr);
        return window;
    }
    catch (...)
    {
        return nullptr;
    }
}

void CloseScanPopup(HWND popup) noexcept
{
    if (popup == nullptr || !::IsWindow(popup))
    {
        return;
    }

    wchar_t name[64]{};
    if (::GetClassNameW(popup, name, 64) > 0 && wcscmp(name, ClassName) == 0)
    {
        ::PostMessageW(popup, WM_CLOSE, 0, 0); // DefWindowProc destroys it on its own thread
    }
}
