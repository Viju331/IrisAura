// IrisAura face sign-in credential provider — DLL entry points and class factory (ADR 0019).
//
// Registered only by scripts/face-signin/install.ps1 (owner exception for DEV-01) and removed by uninstall.ps1. There is
// deliberately no DllRegisterServer: nothing registers this DLL by accident (regsvr32 does nothing).

#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <ntstatus.h>
#include <new>

#include "Provider.h"

namespace
{
    std::atomic<long> g_moduleRefs{ 0 };

    class ClassFactory final : public IClassFactory
    {
    public:
        ClassFactory() noexcept { ModuleAddRef(); }

        IFACEMETHODIMP_(ULONG) AddRef() noexcept override { return ++_refs; }

        IFACEMETHODIMP_(ULONG) Release() noexcept override
        {
            const ULONG refs = --_refs;
            if (refs == 0)
            {
                delete this;
            }

            return refs;
        }

        IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) noexcept override
        {
            if (ppv == nullptr)
            {
                return E_POINTER;
            }

            if (riid == IID_IUnknown || riid == IID_IClassFactory)
            {
                *ppv = static_cast<IClassFactory*>(this);
                AddRef();
                return S_OK;
            }

            *ppv = nullptr;
            return E_NOINTERFACE;
        }

        IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) noexcept override
        {
            if (ppv == nullptr)
            {
                return E_POINTER;
            }

            *ppv = nullptr;
            if (outer != nullptr)
            {
                return CLASS_E_NOAGGREGATION;
            }

            auto* provider = new (std::nothrow) FaceProvider();
            if (provider == nullptr)
            {
                return E_OUTOFMEMORY;
            }

            const HRESULT hr = provider->QueryInterface(riid, ppv);
            provider->Release();
            return hr;
        }

        IFACEMETHODIMP LockServer(BOOL lock) noexcept override
        {
            if (lock)
            {
                ModuleAddRef();
            }
            else
            {
                ModuleRelease();
            }

            return S_OK;
        }

    private:
        ~ClassFactory() { ModuleRelease(); }

        std::atomic<ULONG> _refs{ 1 };
    };
}

void ModuleAddRef() noexcept { ++g_moduleRefs; }

void ModuleRelease() noexcept { --g_moduleRefs; }

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID /*reserved*/) noexcept
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = module;
        ::DisableThreadLibraryCalls(module);
    }

    return TRUE;
}

_Use_decl_annotations_
STDAPI DllCanUnloadNow()
{
    return g_moduleRefs.load() > 0 ? S_FALSE : S_OK;
}

_Use_decl_annotations_
STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, LPVOID* object)
{
    if (object == nullptr)
    {
        return E_POINTER;
    }

    *object = nullptr;
    if (clsid != CLSID_IrisAuraFaceProvider)
    {
        return CLASS_E_CLASSNOTAVAILABLE;
    }

    auto* factory = new (std::nothrow) ClassFactory();
    if (factory == nullptr)
    {
        return E_OUTOFMEMORY;
    }

    const HRESULT hr = factory->QueryInterface(iid, object);
    factory->Release();
    return hr;
}
