// IrisAura face sign-in credential provider (ADR 0019; owner exception for DEV-01).
//
// Rules kept from BLUEPRINT §3 / §7.9 and CLAUDE.md:
//   - No camera, ML, network or UI-framework code here: the DLL only asks the LocalSystem IrisAura face service over the
//     SYSTEM-only pipe \\.\pipe\IrisAura.Face.SignIn and receives the sealed credential on a match.
//   - No exception crosses a COM boundary: every interface method catches everything and returns an HRESULT.
//   - Fail closed: any problem shows a status line and returns no credential; Windows' own providers (password, PIN,
//     others) are never filtered, hidden or changed.
//   - Kill switch: HKLM\SOFTWARE\IrisAura\FaceSignIn  Disabled (DWORD) = 1 → the tile is not shown.

#pragma once

#include <windows.h>
#include <credentialprovider.h>
#include <atomic>
#include <mutex>
#include <string>
#include <memory>

#include "ScanPopup.h"

// {34E8C82A-3C15-4890-83B3-A61819F96551}
inline constexpr CLSID CLSID_IrisAuraFaceProvider = { 0x34e8c82a, 0x3c15, 0x4890, { 0x83, 0xb3, 0xa6, 0x18, 0x19, 0xf9, 0x65, 0x51 } };

enum FieldId : DWORD
{
    FieldTile = 0,
    FieldLabel = 1,
    FieldStatus = 2,
    FieldRetry = 3,
    FieldCount = 4,
};

void ModuleAddRef() noexcept;
void ModuleRelease() noexcept;

class FaceProvider;

// The single "IrisAura Face" tile.
// ICredentialProviderCredential2: the tile is a sign-in option of the enrolled user (like Windows Hello), not a
// separate "other user" tile (owner request 2026-12-01).
class FaceCredential final : public ICredentialProviderCredential2
{
public:
    explicit FaceCredential(FaceProvider* provider, CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario) noexcept;

    // IUnknown
    IFACEMETHODIMP_(ULONG) AddRef() noexcept override;
    IFACEMETHODIMP_(ULONG) Release() noexcept override;
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) noexcept override;

    // ICredentialProviderCredential
    IFACEMETHODIMP Advise(ICredentialProviderCredentialEvents* events) noexcept override;
    IFACEMETHODIMP UnAdvise() noexcept override;
    IFACEMETHODIMP SetSelected(BOOL* autoLogon) noexcept override;
    IFACEMETHODIMP SetDeselected() noexcept override;
    IFACEMETHODIMP GetFieldState(DWORD fieldId, CREDENTIAL_PROVIDER_FIELD_STATE* state, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* interactive) noexcept override;
    IFACEMETHODIMP GetStringValue(DWORD fieldId, PWSTR* value) noexcept override;
    IFACEMETHODIMP GetBitmapValue(DWORD fieldId, HBITMAP* bitmap) noexcept override;
    IFACEMETHODIMP GetCheckboxValue(DWORD fieldId, BOOL* checked, PWSTR* label) noexcept override;
    IFACEMETHODIMP GetSubmitButtonValue(DWORD fieldId, DWORD* adjacentTo) noexcept override;
    IFACEMETHODIMP GetComboBoxValueCount(DWORD fieldId, DWORD* items, DWORD* selected) noexcept override;
    IFACEMETHODIMP GetComboBoxValueAt(DWORD fieldId, DWORD item, PWSTR* value) noexcept override;
    IFACEMETHODIMP SetStringValue(DWORD fieldId, PCWSTR value) noexcept override;
    IFACEMETHODIMP SetCheckboxValue(DWORD fieldId, BOOL checked) noexcept override;
    IFACEMETHODIMP SetComboBoxSelectedValue(DWORD fieldId, DWORD selected) noexcept override;
    IFACEMETHODIMP CommandLinkClicked(DWORD fieldId) noexcept override;
    IFACEMETHODIMP GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* response, CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization, PWSTR* statusText, CREDENTIAL_PROVIDER_STATUS_ICON* statusIcon) noexcept override;
    IFACEMETHODIMP ReportResult(NTSTATUS status, NTSTATUS subStatus, PWSTR* statusText, CREDENTIAL_PROVIDER_STATUS_ICON* statusIcon) noexcept override;

    // ICredentialProviderCredential2
    IFACEMETHODIMP GetUserSid(PWSTR* sid) noexcept override;

    // Whether a matched credential is waiting to be submitted.
    bool HasCredential() noexcept;

    // Starts a face check on a worker thread unless one is running: up to MaxTries tries, then face steps aside.
    // With waitForInput the camera stays off until the user presses a key / clicks / touches (the lock picture is
    // lifted and the sign-in screen shows); otherwise, or if a waiting check is running, the scan starts at once.
    void StartCheck(bool waitForInput = false) noexcept;

    // Input within this time after the tile is selected is ignored (the keys of Win+L being released).
    static constexpr DWORD InputGraceMs = 400; // owner report 2026-12-02: 1.5 s swallowed a quick key press

    // Failed tries (a face was seen but not recognised) before face steps aside for PIN / password.
    static constexpr int MaxTries = 3;

    // Rounds with no face in view (about 6 s each) before face steps aside too.
    static constexpr int MaxEmptyRounds = 8;

    // "Camera not available" answers retried before giving up (the camera can need a moment after waking).
    static constexpr int MaxCameraRetries = 2;

private:
    ~FaceCredential();
    static DWORD WINAPI CheckThread(LPVOID parameter) noexcept;
    void RunCheck(const std::shared_ptr<ScanState>& scan) noexcept;
    void SetStatus(const wchar_t* text) noexcept;
    void ClearCredential() noexcept;

    std::atomic<ULONG> _refs{ 1 };
    FaceProvider* _provider; // not owned (the provider outlives its credential)
    CREDENTIAL_PROVIDER_USAGE_SCENARIO _scenario;
    ICredentialProviderCredentialEvents* _events = nullptr;
    std::mutex _lock;
    std::wstring _status;
    std::wstring _domain;
    std::wstring _user;
    std::wstring _password;
    bool _hasCredential = false;
    std::atomic<bool> _checking{ false };
    std::atomic<bool> _cancel{ false }; // another option was picked: stop after the current try
    std::atomic<bool> _startNow{ false }; // the user asked for the scan (Try again / submit): stop waiting
    bool _selectedBefore = false;         // UI thread: a later selection means the sign-in screen is showing
    std::shared_ptr<ScanState> _scan; // set on the UI thread before a check starts; read by its worker
    HWND _popup = nullptr;            // UI thread only
};

class FaceProvider final : public ICredentialProvider, public ICredentialProviderSetUserArray
{
public:
    FaceProvider() noexcept;

    // IUnknown
    IFACEMETHODIMP_(ULONG) AddRef() noexcept override;
    IFACEMETHODIMP_(ULONG) Release() noexcept override;
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) noexcept override;

    // ICredentialProvider
    IFACEMETHODIMP SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario, DWORD flags) noexcept override;
    IFACEMETHODIMP SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization) noexcept override;
    IFACEMETHODIMP Advise(ICredentialProviderEvents* events, UINT_PTR context) noexcept override;
    IFACEMETHODIMP UnAdvise() noexcept override;
    IFACEMETHODIMP GetFieldDescriptorCount(DWORD* count) noexcept override;
    IFACEMETHODIMP GetFieldDescriptorAt(DWORD index, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** descriptor) noexcept override;
    IFACEMETHODIMP GetCredentialCount(DWORD* count, DWORD* defaultIndex, BOOL* autoLogonWithDefault) noexcept override;
    IFACEMETHODIMP GetCredentialAt(DWORD index, ICredentialProviderCredential** credential) noexcept override;

    // ICredentialProviderSetUserArray: LogonUI treats the provider as a V2 provider (per-user sign-in options).
    IFACEMETHODIMP SetUserArray(ICredentialProviderUserArray* users) noexcept override;

    // The enrolled user's SID from HKLM\SOFTWARE\IrisAura\FaceSignIn\UserSid, or empty.
    const std::wstring& UserSid() const noexcept { return _userSid; }

    // Called from the credential's worker thread: ask LogonUI to re-read the tile (status, auto-submit).
    void NotifyChanged() noexcept;

    // After the last failed try: offer no face option until the next sign-in screen, so LogonUI shows the user's
    // other options (PIN, password). Takes effect on the next NotifyChanged.
    void StepAside() noexcept { _steppedAside = true; }
    bool SteppedAside() const noexcept { return _steppedAside; }

private:
    ~FaceProvider();

    std::atomic<ULONG> _refs{ 1 };
    std::mutex _lock;
    ICredentialProviderEvents* _events = nullptr;
    UINT_PTR _context = 0;
    FaceCredential* _credential = nullptr;
    bool _enabled = false;
    std::atomic<bool> _steppedAside{ false };
    std::wstring _userSid;
};
