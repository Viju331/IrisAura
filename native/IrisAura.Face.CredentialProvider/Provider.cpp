// IrisAura face sign-in credential provider — implementation (ADR 0019). See Provider.h for the rules.

#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <ntstatus.h>
#define SECURITY_WIN32
#include <security.h>
#include <ntsecapi.h>
#include <wincrypt.h>
#include <new>
#include <string>
#include <vector>

#include "Provider.h"

#ifndef NT_SUCCESS
#define NT_SUCCESS(status) (((NTSTATUS)(status)) >= 0)
#endif

namespace
{
    constexpr wchar_t PipeName[] = L"\\\\.\\pipe\\IrisAura.Face.SignIn";
    constexpr wchar_t KillSwitchKey[] = L"SOFTWARE\\IrisAura\\FaceSignIn";

    constexpr wchar_t TextLooking[] = L"Looking for your face…";
    constexpr wchar_t TextWaiting[] = L"Look at the camera to sign in.";
    constexpr wchar_t TextSigningIn[] = L"Recognised — signing in…";
    constexpr wchar_t TextRetrying[] = L"Face not recognised. Looking again…";
    constexpr wchar_t TextNoMatch[] = L"Face not recognised after 3 tries. Use your PIN or password.";
    constexpr wchar_t TextNoFace[] = L"No face seen. Use your PIN or password.";
    constexpr wchar_t TextCooldown[] = L"Face sign-in is paused after several tries. Use another sign-in option.";
    constexpr wchar_t TextNotEnrolled[] = L"Face sign-in is not set up. Use another sign-in option.";
    constexpr wchar_t TextNoService[] = L"The IrisAura face service is not running. Use another sign-in option.";
    constexpr wchar_t TextCamera[] = L"The camera is not available. Use another sign-in option.";
    constexpr wchar_t TextRejected[] = L"Windows did not accept the stored password. Run IrisAura face sign-in setup again.";

    struct FieldInfo
    {
        CREDENTIAL_PROVIDER_FIELD_TYPE type;
        const wchar_t* label;
        CREDENTIAL_PROVIDER_FIELD_STATE state;
    };

    constexpr FieldInfo Fields[FieldCount] = {
        { CPFT_TILE_IMAGE, L"IrisAura Face", CPFS_DISPLAY_IN_BOTH },
        { CPFT_LARGE_TEXT, L"IrisAura Face", CPFS_DISPLAY_IN_BOTH },
        { CPFT_SMALL_TEXT, L"Status", CPFS_DISPLAY_IN_SELECTED_TILE },
        { CPFT_COMMAND_LINK, L"Scan my face", CPFS_DISPLAY_IN_SELECTED_TILE },
    };

    HRESULT Duplicate(const wchar_t* text, PWSTR* out) noexcept
    {
        if (out == nullptr)
        {
            return E_INVALIDARG;
        }

        *out = nullptr;
        const size_t chars = wcslen(text) + 1;
        auto* copy = static_cast<PWSTR>(::CoTaskMemAlloc(chars * sizeof(wchar_t)));
        if (copy == nullptr)
        {
            return E_OUTOFMEMORY;
        }

        wcscpy_s(copy, chars, text);
        *out = copy;
        return S_OK;
    }

    void Wipe(std::wstring& text) noexcept
    {
        if (!text.empty())
        {
            ::SecureZeroMemory(text.data(), text.size() * sizeof(wchar_t));
            text.clear();
        }
    }

    bool KillSwitchOn() noexcept
    {
        DWORD value = 0;
        DWORD size = sizeof(value);
        return ::RegGetValueW(HKEY_LOCAL_MACHINE, KillSwitchKey, L"Disabled", RRF_RT_REG_DWORD, nullptr, &value, &size) == ERROR_SUCCESS && value == 1;
    }

    // Base64 (ASCII) → UTF-8 bytes → UTF-16.
    bool DecodeField(const std::string& b64, std::wstring& out) noexcept
    {
        try
        {
            DWORD bytes = 0;
            if (!::CryptStringToBinaryA(b64.c_str(), static_cast<DWORD>(b64.size()), CRYPT_STRING_BASE64, nullptr, &bytes, nullptr, nullptr))
            {
                return false;
            }

            std::vector<char> utf8(bytes + 1, '\0');
            if (!::CryptStringToBinaryA(b64.c_str(), static_cast<DWORD>(b64.size()), CRYPT_STRING_BASE64, reinterpret_cast<BYTE*>(utf8.data()), &bytes, nullptr, nullptr))
            {
                return false;
            }

            const int chars = ::MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(bytes), nullptr, 0);
            out.assign(static_cast<size_t>(chars), L'\0');
            if (chars > 0)
            {
                ::MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(bytes), out.data(), chars);
            }

            ::SecureZeroMemory(utf8.data(), utf8.size());
            return true;
        }
        catch (...)
        {
            return false;
        }
    }

    // Asks the LocalSystem face service. Returns false when the service cannot be reached.
    bool AskService(std::string& reply) noexcept
    {
        try
        {
            HANDLE pipe = INVALID_HANDLE_VALUE;
            for (int attempt = 0; attempt < 20 && pipe == INVALID_HANDLE_VALUE; ++attempt)
            {
                pipe = ::CreateFileW(PipeName, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
                if (pipe == INVALID_HANDLE_VALUE)
                {
                    if (::GetLastError() == ERROR_PIPE_BUSY)
                    {
                        ::WaitNamedPipeW(PipeName, 1000);
                    }
                    else
                    {
                        ::Sleep(500); // the service may still be starting after boot
                    }
                }
            }

            if (pipe == INVALID_HANDLE_VALUE)
            {
                return false;
            }

            const char request[] = "VERIFY\n";
            DWORD written = 0;
            bool ok = ::WriteFile(pipe, request, sizeof(request) - 1, &written, nullptr) != FALSE;
            reply.clear();
            char buffer[512];
            while (ok && reply.size() < 8192 && reply.find('\n') == std::string::npos)
            {
                DWORD read = 0;
                if (!::ReadFile(pipe, buffer, sizeof(buffer), &read, nullptr) || read == 0)
                {
                    break;
                }

                reply.append(buffer, read);
            }

            ::SecureZeroMemory(buffer, sizeof(buffer));
            ::CloseHandle(pipe);
            const auto end = reply.find('\n');
            if (end != std::string::npos)
            {
                reply.resize(end);
            }

            return !reply.empty();
        }
        catch (...)
        {
            return false;
        }
    }

    // The "Negotiate" authentication package id (LSA), for the serialization.
    HRESULT NegotiatePackage(ULONG* package) noexcept
    {
        HANDLE lsa = nullptr;
        NTSTATUS status = ::LsaConnectUntrusted(&lsa);
        if (status != STATUS_SUCCESS)
        {
            return HRESULT_FROM_NT(status);
        }

        char name[] = "Negotiate";
        LSA_STRING lsaName;
        lsaName.Buffer = name;
        lsaName.Length = static_cast<USHORT>(sizeof(name) - 1);
        lsaName.MaximumLength = static_cast<USHORT>(sizeof(name));
        status = ::LsaLookupAuthenticationPackage(lsa, &lsaName, package);
        ::LsaDeregisterLogonProcess(lsa);
        return status == STATUS_SUCCESS ? S_OK : HRESULT_FROM_NT(status);
    }

    // KERB_INTERACTIVE_UNLOCK_LOGON with its strings packed after the structure (pointers become offsets).
    HRESULT PackLogon(CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario, const std::wstring& domain, const std::wstring& user,
        const std::wstring& password, BYTE** out, DWORD* size) noexcept
    {
        const auto cbDomain = static_cast<USHORT>(domain.size() * sizeof(wchar_t));
        const auto cbUser = static_cast<USHORT>(user.size() * sizeof(wchar_t));
        const auto cbPassword = static_cast<USHORT>(password.size() * sizeof(wchar_t));
        const DWORD total = sizeof(KERB_INTERACTIVE_UNLOCK_LOGON) + cbDomain + cbUser + cbPassword;
        auto* buffer = static_cast<BYTE*>(::CoTaskMemAlloc(total));
        if (buffer == nullptr)
        {
            return E_OUTOFMEMORY;
        }

        ::ZeroMemory(buffer, total);
        auto* logon = reinterpret_cast<KERB_INTERACTIVE_UNLOCK_LOGON*>(buffer);
        logon->Logon.MessageType = scenario == CPUS_UNLOCK_WORKSTATION ? KerbWorkstationUnlockLogon : KerbInteractiveLogon;

        BYTE* cursor = buffer + sizeof(KERB_INTERACTIVE_UNLOCK_LOGON);
        auto place = [&](UNICODE_STRING& target, const std::wstring& value, USHORT bytes)
        {
            target.Length = bytes;
            target.MaximumLength = bytes;
            target.Buffer = reinterpret_cast<PWSTR>(static_cast<ULONG_PTR>(cursor - buffer)); // offset, as LSA expects
            if (bytes > 0)
            {
                ::CopyMemory(cursor, value.data(), bytes);
            }

            cursor += bytes;
        };
        place(logon->Logon.LogonDomainName, domain, cbDomain);
        place(logon->Logon.UserName, user, cbUser);
        place(logon->Logon.Password, password, cbPassword);

        *out = buffer;
        *size = total;
        return S_OK;
    }

    // The tile picture: IrisAura's own corner brackets around a face (no third-party artwork), on Aura.Void.
    HBITMAP CreateTileBitmap() noexcept
    {
        constexpr int Size = 192;
        BITMAPINFO info{};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = Size;
        info.bmiHeader.biHeight = -Size;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = BI_RGB;
        void* bits = nullptr;
        HDC screen = ::GetDC(nullptr);
        HBITMAP bitmap = ::CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
        HDC dc = ::CreateCompatibleDC(screen);
        ::ReleaseDC(nullptr, screen);
        if (bitmap == nullptr || dc == nullptr)
        {
            if (dc != nullptr)
            {
                ::DeleteDC(dc);
            }

            return bitmap;
        }

        HGDIOBJ old = ::SelectObject(dc, bitmap);
        RECT all{ 0, 0, Size, Size };
        HBRUSH background = ::CreateSolidBrush(RGB(0x0B, 0x0D, 0x1A)); // Aura.Surface
        ::FillRect(dc, &all, background);
        ::DeleteObject(background);

        HPEN cyan = ::CreatePen(PS_SOLID, 10, RGB(0x22, 0xC3, 0xF2)); // Aura.Cyan
        HGDIOBJ oldPen = ::SelectObject(dc, cyan);
        const int m = 34, l = 40, e = Size - m;
        const POINT corners[4][3] = {
            { { m, m + l }, { m, m }, { m + l, m } },
            { { e - l, m }, { e, m }, { e, m + l } },
            { { m, e - l }, { m, e }, { m + l, e } },
            { { e - l, e }, { e, e }, { e, e - l } },
        };
        for (const auto& corner : corners)
        {
            ::Polyline(dc, corner, 3);
        }

        HBRUSH blue = ::CreateSolidBrush(RGB(0x4A, 0x92, 0xF2)); // Aura.Blue
        HGDIOBJ oldBrush = ::SelectObject(dc, blue);
        HGDIOBJ noPen = ::SelectObject(dc, ::GetStockObject(NULL_PEN));
        ::Ellipse(dc, 74, 58, 118, 104);     // head
        ::Chord(dc, 52, 112, 140, 196, 140, 150, 52, 150); // shoulders
        ::SelectObject(dc, noPen);
        ::SelectObject(dc, oldBrush);
        ::DeleteObject(blue);
        ::SelectObject(dc, oldPen);
        ::DeleteObject(cyan);
        ::SelectObject(dc, old);
        ::DeleteDC(dc);
        return bitmap;
    }
}

// ============================================================================================ FaceCredential

FaceCredential::FaceCredential(FaceProvider* provider, CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario) noexcept
    : _provider(provider), _scenario(scenario)
{
    ModuleAddRef();
    try
    {
        _status = TextLooking;
    }
    catch (...)
    {
    }
}

FaceCredential::~FaceCredential()
{
    CloseScanPopup(_popup);
    ClearCredential();
    if (_events != nullptr)
    {
        _events->Release();
    }

    ModuleRelease();
}

ULONG FaceCredential::AddRef() noexcept { return ++_refs; }

ULONG FaceCredential::Release() noexcept
{
    const ULONG refs = --_refs;
    if (refs == 0)
    {
        delete this;
    }

    return refs;
}

HRESULT FaceCredential::QueryInterface(REFIID riid, void** ppv) noexcept
{
    if (ppv == nullptr)
    {
        return E_POINTER;
    }

    if (riid == IID_IUnknown || riid == IID_ICredentialProviderCredential || riid == IID_ICredentialProviderCredential2)
    {
        *ppv = static_cast<ICredentialProviderCredential2*>(this);
        AddRef();
        return S_OK;
    }

    *ppv = nullptr;
    return E_NOINTERFACE;
}

HRESULT FaceCredential::Advise(ICredentialProviderCredentialEvents* events) noexcept
{
    if (_events != nullptr)
    {
        _events->Release();
    }

    _events = events;
    if (_events != nullptr)
    {
        _events->AddRef();
    }

    // The check starts when the tile is selected on the visible sign-in screen (SetSelected), not here: LogonUI advises
    // the tile while the lock-screen picture still covers the screen, where the scan popup could not be seen
    // (owner report 2026-12-01). LogonUI pre-selects the last-used tile, so a face user still starts at once.
    return S_OK;
}

HRESULT FaceCredential::UnAdvise() noexcept
{
    CloseScanPopup(_popup);
    _popup = nullptr;
    if (_events != nullptr)
    {
        _events->Release();
        _events = nullptr;
    }

    return S_OK;
}

HRESULT FaceCredential::SetSelected(BOOL* autoLogon) noexcept
{
    if (autoLogon == nullptr)
    {
        return E_INVALIDARG;
    }

    *autoLogon = HasCredential() ? TRUE : FALSE;
    // The first selection happens while the lock picture still covers the screen: the camera waits for the key press
    // that lifts it (owner request 2026-12-01). A later selection (face picked again under Sign-in options) is made on
    // the sign-in screen itself, so the scan starts at once.
    StartCheck(!_selectedBefore);
    _selectedBefore = true;
    return S_OK;
}

HRESULT FaceCredential::SetDeselected() noexcept
{
    _cancel = true; // the user picked PIN / password: stop after the current try
    return S_OK;
}

HRESULT FaceCredential::GetFieldState(DWORD fieldId, CREDENTIAL_PROVIDER_FIELD_STATE* state, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* interactive) noexcept
{
    if (fieldId >= FieldCount || state == nullptr || interactive == nullptr)
    {
        return E_INVALIDARG;
    }

    *state = Fields[fieldId].state;
    *interactive = CPFIS_NONE;
    return S_OK;
}

HRESULT FaceCredential::GetStringValue(DWORD fieldId, PWSTR* value) noexcept
{
    try
    {
        if (fieldId == FieldStatus)
        {
            std::lock_guard guard(_lock);
            return Duplicate(_status.c_str(), value);
        }

        if (fieldId < FieldCount && fieldId != FieldTile)
        {
            return Duplicate(Fields[fieldId].label, value);
        }

        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_FAIL;
    }
}

HRESULT FaceCredential::GetBitmapValue(DWORD fieldId, HBITMAP* bitmap) noexcept
{
    if (fieldId != FieldTile || bitmap == nullptr)
    {
        return E_INVALIDARG;
    }

    *bitmap = CreateTileBitmap();
    return *bitmap != nullptr ? S_OK : E_FAIL;
}

HRESULT FaceCredential::GetCheckboxValue(DWORD, BOOL*, PWSTR*) noexcept { return E_NOTIMPL; }
HRESULT FaceCredential::GetSubmitButtonValue(DWORD, DWORD*) noexcept { return E_NOTIMPL; }
HRESULT FaceCredential::GetComboBoxValueCount(DWORD, DWORD*, DWORD*) noexcept { return E_NOTIMPL; }
HRESULT FaceCredential::GetComboBoxValueAt(DWORD, DWORD, PWSTR*) noexcept { return E_NOTIMPL; }
HRESULT FaceCredential::SetStringValue(DWORD, PCWSTR) noexcept { return E_NOTIMPL; }
HRESULT FaceCredential::SetCheckboxValue(DWORD, BOOL) noexcept { return E_NOTIMPL; }
HRESULT FaceCredential::SetComboBoxSelectedValue(DWORD, DWORD) noexcept { return E_NOTIMPL; }

HRESULT FaceCredential::CommandLinkClicked(DWORD fieldId) noexcept
{
    if (fieldId != FieldRetry)
    {
        return E_INVALIDARG;
    }

    StartCheck();
    return S_OK;
}

HRESULT FaceCredential::GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* response,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization, PWSTR* statusText, CREDENTIAL_PROVIDER_STATUS_ICON* statusIcon) noexcept
{
    if (response == nullptr || serialization == nullptr)
    {
        return E_INVALIDARG;
    }

    *response = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
    if (statusText != nullptr)
    {
        *statusText = nullptr;
    }

    if (statusIcon != nullptr)
    {
        *statusIcon = CPSI_NONE;
    }

    try
    {
        std::wstring domain, user, password;
        bool ready = false;
        {
            std::lock_guard guard(_lock);
            ready = _hasCredential;
            if (ready)
            {
                domain = _domain;
                user = _user;
                password = _password;
            }
        }

        if (!ready)
        {
            StartCheck(); // outside the lock: StartCheck takes it itself
            return S_OK;  // nothing yet: the user can wait, retry or pick another option
        }

        ClearCredential(); // one-shot: a match signs in once
        ULONG package = 0;
        HRESULT hr = NegotiatePackage(&package);
        if (SUCCEEDED(hr))
        {
            hr = PackLogon(_scenario, domain, user, password, &serialization->rgbSerialization, &serialization->cbSerialization);
        }

        Wipe(password);
        if (FAILED(hr))
        {
            return S_OK; // fail closed: no credential
        }

        serialization->ulAuthenticationPackage = package;
        serialization->clsidCredentialProvider = CLSID_IrisAuraFaceProvider;
        *response = CPGSR_RETURN_CREDENTIAL_FINISHED;
        return S_OK;
    }
    catch (...)
    {
        *response = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
        return S_OK;
    }
}

HRESULT FaceCredential::ReportResult(NTSTATUS status, NTSTATUS, PWSTR* statusText, CREDENTIAL_PROVIDER_STATUS_ICON* statusIcon) noexcept
{
    if (statusText != nullptr)
    {
        *statusText = nullptr;
    }

    if (statusIcon != nullptr)
    {
        *statusIcon = CPSI_NONE;
    }

    if (!NT_SUCCESS(status))
    {
        SetStatus(TextRejected);
        if (statusText != nullptr && SUCCEEDED(Duplicate(TextRejected, statusText)) && statusIcon != nullptr)
        {
            *statusIcon = CPSI_ERROR;
        }
    }

    return S_OK;
}

HRESULT FaceCredential::GetUserSid(PWSTR* sid) noexcept
{
    if (sid == nullptr)
    {
        return E_INVALIDARG;
    }

    *sid = nullptr;
    const std::wstring& user = _provider->UserSid();
    if (user.empty())
    {
        return S_FALSE; // not tied to a user: LogonUI shows it as its own tile
    }

    return Duplicate(user.c_str(), sid);
}

bool FaceCredential::HasCredential() noexcept
{
    try
    {
        std::lock_guard guard(_lock);
        return _hasCredential;
    }
    catch (...)
    {
        return false; // fail closed
    }
}

void FaceCredential::StartCheck(bool waitForInput) noexcept
{
    if (!waitForInput)
    {
        _startNow = true; // also ends the wait of a check that is already running
    }

    bool expected = false;
    if (HasCredential() || _provider->SteppedAside() || !_checking.compare_exchange_strong(expected, true))
    {
        return;
    }

    _cancel = false;
    _startNow = !waitForInput;

    SetStatus(waitForInput ? TextWaiting : TextLooking);
    try
    {
        _scan = std::make_shared<ScanState>();
        if (waitForInput)
        {
            _scan->phase = static_cast<int>(ScanPhase::Waiting);
        }
    }
    catch (...)
    {
        _checking = false;
        return;
    }

    // The face-scan popup at the top of the screen (UI thread; owned by LogonUI's window).
    CloseScanPopup(_popup);
    HWND owner = nullptr;
    if (_events != nullptr)
    {
        _events->OnCreatingWindow(&owner);
    }

    _popup = ShowScanPopup(owner, _scan);

    // The worker keeps this credential, its provider and the DLL alive until it ends.
    AddRef();
    _provider->AddRef();
    ModuleAddRef();
    HANDLE thread = ::CreateThread(nullptr, 0, &FaceCredential::CheckThread, this, 0, nullptr);
    if (thread == nullptr)
    {
        _checking = false;
        ModuleRelease();
        _provider->Release();
        Release();
        return;
    }

    ::CloseHandle(thread);
}

DWORD WINAPI FaceCredential::CheckThread(LPVOID parameter) noexcept
{
    auto* self = static_cast<FaceCredential*>(parameter);
    FaceProvider* provider = self->_provider;
    std::shared_ptr<ScanState> scan;
    try
    {
        scan = self->_scan; // not replaced while this check runs
    }
    catch (...)
    {
    }

    self->RunCheck(scan);
    self->_checking = false;
    provider->NotifyChanged();
    provider->Release();
    self->Release();
    ModuleRelease();
    return 0;
}

void FaceCredential::RunCheck(const std::shared_ptr<ScanState>& scan) noexcept
{
    auto finish = [&](ScanPhase phase) noexcept
    {
        if (scan != nullptr)
        {
            scan->phase = static_cast<int>(phase);
        }
    };

    // Ends the check without a match: face steps aside so LogonUI shows PIN / password (owner request 2026-12-01).
    auto giveUp = [&](const wchar_t* text) noexcept
    {
        _provider->StepAside(); // before the status text, so a reader never sees the final text with face still offered
        finish(ScanPhase::Failed);
        SetStatus(text);
    };

    try
    {
        // Camera off until the sign-in screen shows: wait for the user's first key press / click / touch after the tile
        // was selected (documented GetLastInputInfo: this session's last input time; no hook, nothing is read).
        const DWORD armedAt = ::GetTickCount();
        while (!_startNow)
        {
            if (_cancel)
            {
                finish(ScanPhase::Closed);
                return;
            }

            LASTINPUTINFO input{ sizeof(LASTINPUTINFO), 0 };
            if (::GetLastInputInfo(&input) && static_cast<LONG>(input.dwTime - armedAt) > static_cast<LONG>(InputGraceMs))
            {
                break;
            }

            ::Sleep(100);
        }

        if (scan != nullptr && scan->phase == static_cast<int>(ScanPhase::Waiting))
        {
            scan->phase = static_cast<int>(ScanPhase::Scanning);
        }

        SetStatus(TextLooking);
        int misses = 0;
        int empty = 0;
        int cameraRetries = 0;
        for (;;)
        {
            if (_cancel)
            {
                finish(ScanPhase::Closed);
                return;
            }

            std::string reply;
            if (!AskService(reply))
            {
                giveUp(TextNoService);
                return;
            }

            if (reply.rfind("OK ", 0) == 0)
            {
                // OK <domain> <user> <password>, base64 each.
                std::vector<std::string> parts;
                size_t start = 3;
                while (start < reply.size())
                {
                    const size_t space = reply.find(' ', start);
                    parts.push_back(reply.substr(start, space == std::string::npos ? std::string::npos : space - start));
                    if (space == std::string::npos)
                    {
                        break;
                    }

                    start = space + 1;
                }

                std::wstring domain, user, password;
                const bool ok = parts.size() == 3 && DecodeField(parts[0], domain) && DecodeField(parts[1], user) && DecodeField(parts[2], password);
                for (auto& part : parts)
                {
                    ::SecureZeroMemory(part.data(), part.size());
                }

                ::SecureZeroMemory(reply.data(), reply.size());
                if (!ok)
                {
                    Wipe(password);
                    giveUp(TextNoService);
                    return;
                }

                // Show the check before Windows signs in (the popup draws it on the UI thread).
                finish(ScanPhase::Matched);
                ::Sleep(650);
                {
                    std::lock_guard guard(_lock); // inside RunCheck's try: a lock error drops the match (fail closed)
                    _domain = std::move(domain);
                    _user = std::move(user);
                    _password = std::move(password);
                    _hasCredential = true;
                    _status = TextSigningIn;
                }

                return;
            }

            const std::string reason = reply.size() > 3 ? reply.substr(3) : std::string();
            if (reason == "no-face")
            {
                // Nobody in view yet (e.g. the lock picture is still up): keep looking; this is not a failed try.
                if (++empty >= MaxEmptyRounds)
                {
                    giveUp(TextNoFace);
                    return;
                }

                continue;
            }

            if (reason == "no-match")
            {
                ++misses;
                if (scan != nullptr)
                {
                    scan->misses = misses;
                }

                if (misses >= MaxTries)
                {
                    giveUp(TextNoMatch);
                    return;
                }

                SetStatus(TextRetrying);
                continue;
            }

            if (reason == "camera" && ++cameraRetries <= MaxCameraRetries)
            {
                ::Sleep(800); // e.g. just woke from sleep: ask again
                continue;
            }

            giveUp(reason == "cooldown" ? TextCooldown
                : reason == "not-enrolled" ? TextNotEnrolled
                : reason == "camera" ? TextCamera
                : TextNoMatch);
            return;
        }
    }
    catch (...)
    {
        giveUp(TextNoService);
    }
}

void FaceCredential::SetStatus(const wchar_t* text) noexcept
{
    try
    {
        std::lock_guard guard(_lock);
        _status = text;
    }
    catch (...)
    {
    }
}

void FaceCredential::ClearCredential() noexcept
{
    try
    {
        std::lock_guard guard(_lock);
        Wipe(_password);
        Wipe(_user);
        Wipe(_domain);
        _hasCredential = false;
    }
    catch (...)
    {
        _hasCredential = false;
    }
}

// ============================================================================================ FaceProvider

FaceProvider::FaceProvider() noexcept { ModuleAddRef(); }

FaceProvider::~FaceProvider()
{
    if (_credential != nullptr)
    {
        _credential->Release();
    }

    if (_events != nullptr)
    {
        _events->Release();
    }

    ModuleRelease();
}

ULONG FaceProvider::AddRef() noexcept { return ++_refs; }

ULONG FaceProvider::Release() noexcept
{
    const ULONG refs = --_refs;
    if (refs == 0)
    {
        delete this;
    }

    return refs;
}

HRESULT FaceProvider::QueryInterface(REFIID riid, void** ppv) noexcept
{
    if (ppv == nullptr)
    {
        return E_POINTER;
    }

    if (riid == IID_IUnknown || riid == IID_ICredentialProvider)
    {
        *ppv = static_cast<ICredentialProvider*>(this);
        AddRef();
        return S_OK;
    }

    if (riid == IID_ICredentialProviderSetUserArray)
    {
        *ppv = static_cast<ICredentialProviderSetUserArray*>(this);
        AddRef();
        return S_OK;
    }

    *ppv = nullptr;
    return E_NOINTERFACE;
}

HRESULT FaceProvider::SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario, DWORD) noexcept
{
    if (scenario != CPUS_LOGON && scenario != CPUS_UNLOCK_WORKSTATION)
    {
        return E_NOTIMPL; // credential UI, change password: not offered
    }

    _enabled = !KillSwitchOn();
    _steppedAside = false; // a new sign-in screen: face gets its three tries again
    try
    {
        wchar_t sid[256]{};
        DWORD size = sizeof(sid);
        _userSid = ::RegGetValueW(HKEY_LOCAL_MACHINE, KillSwitchKey, L"UserSid", RRF_RT_REG_SZ, nullptr, sid, &size) == ERROR_SUCCESS ? sid : L"";
    }
    catch (...)
    {
        _userSid.clear();
    }

    if (_enabled && _credential == nullptr)
    {
        _credential = new (std::nothrow) FaceCredential(this, scenario);
        _enabled = _credential != nullptr;
    }

    return S_OK;
}

HRESULT FaceProvider::SetUserArray(ICredentialProviderUserArray* users) noexcept
{
    // Keep the enrolled user's SID only if that user is on this sign-in screen; otherwise the tile stands alone.
    if (users == nullptr || _userSid.empty())
    {
        return S_OK;
    }

    try
    {
        DWORD count = 0;
        bool found = false;
        if (SUCCEEDED(users->GetCount(&count)))
        {
            for (DWORD i = 0; i < count && !found; ++i)
            {
                ICredentialProviderUser* user = nullptr;
                if (SUCCEEDED(users->GetAt(i, &user)) && user != nullptr)
                {
                    PWSTR sid = nullptr;
                    if (SUCCEEDED(user->GetSid(&sid)) && sid != nullptr)
                    {
                        found = _wcsicmp(sid, _userSid.c_str()) == 0;
                        ::CoTaskMemFree(sid);
                    }

                    user->Release();
                }
            }
        }

        if (!found)
        {
            _userSid.clear();
        }
    }
    catch (...)
    {
        _userSid.clear();
    }

    return S_OK;
}

HRESULT FaceProvider::SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION*) noexcept { return E_NOTIMPL; }

HRESULT FaceProvider::Advise(ICredentialProviderEvents* events, UINT_PTR context) noexcept
try
{
    std::lock_guard guard(_lock);
    if (_events != nullptr)
    {
        _events->Release();
    }

    _events = events;
    _context = context;
    if (_events != nullptr)
    {
        _events->AddRef();
    }

    return S_OK;
}
catch (...)
{
    return E_FAIL;
}

HRESULT FaceProvider::UnAdvise() noexcept
try
{
    std::lock_guard guard(_lock);
    if (_events != nullptr)
    {
        _events->Release();
        _events = nullptr;
    }

    return S_OK;
}
catch (...)
{
    return E_FAIL;
}

HRESULT FaceProvider::GetFieldDescriptorCount(DWORD* count) noexcept
{
    if (count == nullptr)
    {
        return E_INVALIDARG;
    }

    *count = FieldCount;
    return S_OK;
}

HRESULT FaceProvider::GetFieldDescriptorAt(DWORD index, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** descriptor) noexcept
{
    if (index >= FieldCount || descriptor == nullptr)
    {
        return E_INVALIDARG;
    }

    *descriptor = nullptr;
    auto* d = static_cast<CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*>(::CoTaskMemAlloc(sizeof(CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR)));
    if (d == nullptr)
    {
        return E_OUTOFMEMORY;
    }

    ::ZeroMemory(d, sizeof(*d));
    d->dwFieldID = index;
    d->cpft = Fields[index].type;
    const HRESULT hr = Duplicate(Fields[index].label, &d->pszLabel);
    if (FAILED(hr))
    {
        ::CoTaskMemFree(d);
        return hr;
    }

    *descriptor = d;
    return S_OK;
}

HRESULT FaceProvider::GetCredentialCount(DWORD* count, DWORD* defaultIndex, BOOL* autoLogonWithDefault) noexcept
{
    if (count == nullptr || defaultIndex == nullptr || autoLogonWithDefault == nullptr)
    {
        return E_INVALIDARG;
    }

    const bool ready = _enabled && _credential != nullptr && _credential->HasCredential();
    // After the last failed try face steps aside (no option), so LogonUI moves to the user's PIN or password.
    *count = _enabled && _credential != nullptr && (ready || !_steppedAside) ? 1 : 0;
    // Tied to the enrolled user, face is offered as that user's default sign-in option, so the scan starts as soon as
    // the sign-in screen shows (owner request 2026-12-01). The user can still pick PIN or password.
    *defaultIndex = ready || (*count == 1 && !_userSid.empty()) ? 0 : CREDENTIAL_PROVIDER_NO_DEFAULT;
    *autoLogonWithDefault = ready ? TRUE : FALSE; // a recognised face signs in without a click
    return S_OK;
}

HRESULT FaceProvider::GetCredentialAt(DWORD index, ICredentialProviderCredential** credential) noexcept
{
    if (credential == nullptr)
    {
        return E_INVALIDARG;
    }

    *credential = nullptr;
    if (index != 0 || !_enabled || _credential == nullptr)
    {
        return E_INVALIDARG;
    }

    return _credential->QueryInterface(IID_ICredentialProviderCredential, reinterpret_cast<void**>(credential));
}

void FaceProvider::NotifyChanged() noexcept
{
    try
    {
        std::lock_guard guard(_lock);
        if (_events != nullptr)
        {
            _events->CredentialsChanged(_context);
        }
    }
    catch (...)
    {
        // nothing to tell LogonUI; the tile keeps its last state
    }
}
