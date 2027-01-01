#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <wrl/client.h>
#include <memory>
#include <new>
#include <string>

namespace
{
    // Match the CommandStateHandlers registered by EelDitor.iss: the command of a repository, and of any other folder.
    constexpr CLSID GitMenuClass = {0x97a08ef1, 0x70ed, 0x467c, {0xa5, 0x25, 0x68, 0x19, 0x27, 0x45, 0x3c, 0x90}};
    constexpr CLSID FolderMenuClass = {0x3d5a6f0e, 0x8c21, 0x4b7e, {0x9f, 0x14, 0x2b, 0x6e, 0xc0, 0xd7, 0x51, 0xa8}};
    // The command that compares two folders or files, whole: a registry command would start once for each selected one.
    constexpr CLSID CompareMenuClass = {0x5e0c7b92, 0x1f4d, 0x4a63, {0xb8, 0x3a, 0x71, 0xd9, 0x0e, 0x62, 0xf5, 0x1c}};
    constexpr wchar_t CompareMenuKey[] = L"CLSID\\{5E0C7B92-1F4D-4A63-B83A-71D90E62F51C}";
    long moduleReferences = 0;

    template<typename Interface>
    class ComObject : public Interface
    {
    public:
        ComObject() { InterlockedIncrement(&moduleReferences); }
        virtual ~ComObject() { InterlockedDecrement(&moduleReferences); }

        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
        {
            if (!result) return E_POINTER;
            *result = nullptr;
            if (iid != __uuidof(IUnknown) && iid != __uuidof(Interface)) return E_NOINTERFACE;
            *result = static_cast<Interface*>(this);
            AddRef();
            return S_OK;
        }

        ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&references); }

        ULONG STDMETHODCALLTYPE Release() override
        {
            ULONG count = InterlockedDecrement(&references);
            if (count == 0) delete this;
            return count;
        }

    private:
        long references = 1;
    };

    // Each folder gets one command: the repository's shows its folder tree too, so the two never stand side by side.
    template<bool ForRepository>
    class MenuState final : public ComObject<IExplorerCommandState>
    {
    public:
        HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL allowSlow, EXPCMDSTATE* state) override
        {
            if (!state) return E_POINTER;
            *state = ECS_HIDDEN;
            DWORD count = 0;
            if (!items || FAILED(items->GetCount(&count)) || count != 1) return S_OK;
            // Explorer can retry off its UI thread, including for folders on a network drive.
            if (!allowSlow) return E_PENDING;

            Microsoft::WRL::ComPtr<IShellItem> item;
            if (FAILED(items->GetItemAt(0, item.GetAddressOf()))) return S_OK;
            PWSTR rawPath = nullptr;
            HRESULT result = item->GetDisplayName(SIGDN_FILESYSPATH, &rawPath);
            std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> path(rawPath, CoTaskMemFree);
            if (FAILED(result) || !path) return S_OK;

            try
            {
                std::wstring marker(path.get());
                if (marker.empty()) return S_OK;
                if (marker.back() != L'\\') marker += L'\\';
                marker += L".git";
                // A linked worktree has a .git file in place of a .git directory.
                bool repository = GetFileAttributesW(marker.c_str()) != INVALID_FILE_ATTRIBUTES;
                if (repository == ForRepository) *state = ECS_ENABLED;
                return S_OK;
            }
            catch (const std::bad_alloc&)
            {
                return E_OUTOFMEMORY;
            }
        }
    };

    std::wstring ProgramPath()
    {
        HMODULE module = nullptr;
        wchar_t path[32768];
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                reinterpret_cast<LPCWSTR>(&moduleReferences), &module)) return {};
        DWORD length = GetModuleFileNameW(module, path, ARRAYSIZE(path));
        if (length == 0 || length == ARRAYSIZE(path)) return {};
        std::wstring program(path, length);
        return program.substr(0, program.rfind(L'\\') + 1) + L"EelDitor.exe";
    }

    // What can be compared: one folder (with another, chosen later), two folders, or two files. Empty: nothing.
    struct Selection
    {
        std::wstring paths[2];
        DWORD count = 0;
        bool folders = false;
    };

    Selection Read(IShellItemArray* items)
    {
        Selection selection, nothing;
        DWORD count = 0;
        if (!items || FAILED(items->GetCount(&count)) || count < 1 || count > 2) return nothing;
        for (DWORD i = 0; i < count; i++)
        {
            Microsoft::WRL::ComPtr<IShellItem> item;
            if (FAILED(items->GetItemAt(i, item.GetAddressOf()))) return nothing;
            PWSTR rawPath = nullptr;
            HRESULT result = item->GetDisplayName(SIGDN_FILESYSPATH, &rawPath);
            std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> path(rawPath, CoTaskMemFree);
            if (FAILED(result) || !path) return nothing;
            // The disk is asked, not the shell, to which a .zip file is a folder.
            DWORD attributes = GetFileAttributesW(path.get());
            if (attributes == INVALID_FILE_ATTRIBUTES) return nothing;
            bool folder = (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
            if (i > 0 && folder != selection.folders) return nothing;
            selection.folders = folder;
            selection.paths[i] = path.get();
        }
        if (count == 1 && !selection.folders) return nothing;
        selection.count = count;
        return selection;
    }

    // The installer writes the texts in its language.
    HRESULT CompareTitle(const wchar_t* name, const wchar_t* otherwise, PWSTR* title)
    {
        wchar_t text[200];
        DWORD size = sizeof(text);
        bool found = RegGetValueW(HKEY_CLASSES_ROOT, CompareMenuKey, name, RRF_RT_REG_SZ, nullptr, text, &size) == ERROR_SUCCESS;
        return SHStrDupW(found ? text : otherwise, title);
    }

    class CompareMenu final : public ComObject<IExplorerCommand>
    {
    public:
        HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray* items, PWSTR* title) override
        {
            if (!title) return E_POINTER;
            *title = nullptr;
            DWORD count = 0;
            if (items) items->GetCount(&count);
            return count == 1 ? CompareTitle(L"TitleOne", L"Compare in Eel-ditor with\x2026", title)
                : CompareTitle(L"TitleTwo", L"Compare in Eel-ditor", title);
        }

        HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, PWSTR* icon) override
        {
            if (!icon) return E_POINTER;
            *icon = nullptr;
            try
            {
                std::wstring program = ProgramPath();
                return program.empty() ? E_FAIL : SHStrDupW((program + L",0").c_str(), icon);
            }
            catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }
        }

        HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, PWSTR* tip) override
        {
            if (!tip) return E_POINTER;
            *tip = nullptr;
            return E_NOTIMPL;
        }

        HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* name) override
        {
            if (!name) return E_POINTER;
            *name = CompareMenuClass;
            return S_OK;
        }

        HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL allowSlow, EXPCMDSTATE* state) override
        {
            if (!state) return E_POINTER;
            *state = ECS_HIDDEN;
            DWORD count = 0;
            if (!items || FAILED(items->GetCount(&count)) || count < 1 || count > 2) return S_OK;
            if (!allowSlow) return E_PENDING;
            try
            {
                if (Read(items).count > 0) *state = ECS_ENABLED;
                return S_OK;
            }
            catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }
        }

        HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items, IBindCtx*) override
        {
            try
            {
                Selection selection = Read(items);
                std::wstring program = ProgramPath();
                if (selection.count == 0 || program.empty()) return S_OK;
                std::wstring command = L"\"" + program + L"\" --compare";
                // Folders: the window first shows both, with their dates, and asks how to compare them.
                if (selection.folders) command += L" --ask";
                for (DWORD i = 0; i < selection.count; i++)
                {
                    std::wstring path = selection.paths[i];
                    // The backslash at the end of a drive's root (C:\) would escape the closing quote.
                    if (path.back() == L'\\') path += L'.';
                    command += L" \"" + path + L"\"";
                }
                STARTUPINFOW startup = {sizeof(startup)};
                PROCESS_INFORMATION process = {};
                if (!CreateProcessW(program.c_str(), &command[0], nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &process))
                    return HRESULT_FROM_WIN32(GetLastError());
                AllowSetForegroundWindow(process.dwProcessId);
                CloseHandle(process.hThread);
                CloseHandle(process.hProcess);
                return S_OK;
            }
            catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }
        }

        HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* flags) override
        {
            if (!flags) return E_POINTER;
            *flags = ECF_DEFAULT;
            return S_OK;
        }

        HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** commands) override
        {
            if (!commands) return E_POINTER;
            *commands = nullptr;
            return E_NOTIMPL;
        }
    };

    template<typename Object>
    HRESULT CreateObject(REFIID iid, void** result)
    {
        auto object = new (std::nothrow) Object();
        if (!object) return E_OUTOFMEMORY;
        HRESULT status = object->QueryInterface(iid, result);
        object->Release();
        return status;
    }

    template<typename Object>
    class MenuFactory final : public ComObject<IClassFactory>
    {
    public:
        HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** result) override
        {
            if (!result) return E_POINTER;
            *result = nullptr;
            return outer ? CLASS_E_NOAGGREGATION : CreateObject<Object>(iid, result);
        }

        HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override
        {
            if (lock) InterlockedIncrement(&moduleReferences);
            else InterlockedDecrement(&moduleReferences);
            return S_OK;
        }
    };
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** result)
{
    if (!result) return E_POINTER;
    *result = nullptr;
    if (clsid == GitMenuClass) return CreateObject<MenuFactory<MenuState<true>>>(iid, result);
    if (clsid == FolderMenuClass) return CreateObject<MenuFactory<MenuState<false>>>(iid, result);
    if (clsid == CompareMenuClass) return CreateObject<MenuFactory<CompareMenu>>(iid, result);
    return CLASS_E_CLASSNOTAVAILABLE;
}

STDAPI DllCanUnloadNow()
{
    return InterlockedCompareExchange(&moduleReferences, 0, 0) == 0 ? S_OK : S_FALSE;
}
