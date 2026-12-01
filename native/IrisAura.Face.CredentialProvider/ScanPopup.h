// Face-scan popup on the sign-in / lock screen (owner request 2026-12-01; ADR 0019).
//
// IrisAura's own design (BLUEPRINT §0.5 "Face scan glyph"): a dark glass square at the top centre of the screen with the
// bracket-person mark; while scanning an Aura-ring arc (cyan → violet) sweeps around it and the brackets pulse; a match
// draws a check, a failure turns the brackets Aura.Error with a short shake. No third-party glyphs or trade dress.
//
// Plain Win32 + GDI+ (part of Windows) inside LogonUI: a click-through, non-activating layered window owned by LogonUI's
// window, animated by WM_TIMER on LogonUI's UI thread. It only reads a shared phase; it never calls back into the
// provider, so it can outlive the credential safely. Every function is noexcept and fails silently (no popup).

#pragma once

#include <windows.h>
#include <atomic>
#include <memory>

enum class ScanPhase : int
{
    Scanning = 0,
    Matched = 1,
    Failed = 2,
    Closed = 3,  // the user picked another option: fade out quietly
    Waiting = 4, // the lock picture is still up: invisible until the user presses a key (owner request 2026-12-01)
};

struct ScanState
{
    std::atomic<int> phase{ static_cast<int>(ScanPhase::Scanning) };
    std::atomic<int> misses{ 0 }; // failed tries so far (drawn as dots; each new one shakes the popup)
};

// The DLL's module handle (set in DllMain), for the window class.
extern HINSTANCE g_module;

// Module reference count (dllmain.cpp): a live popup keeps the DLL loaded, so its window procedure never vanishes.
void ModuleAddRef() noexcept;
void ModuleRelease() noexcept;

// Shows the popup on the calling (UI) thread, centred at the top of the owner's monitor. nullptr on any failure.
HWND ShowScanPopup(HWND owner, const std::shared_ptr<ScanState>& state) noexcept;

// Closes a popup created by ShowScanPopup (any thread; ignores handles that are not ours any more).
void CloseScanPopup(HWND popup) noexcept;
