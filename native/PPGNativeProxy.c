#define WIN32_LEAN_AND_MEAN
#include <windows.h>

typedef void *(*mono_get_root_domain_fn)(void);
typedef void *(*mono_thread_attach_fn)(void *domain);
typedef void *(*mono_domain_assembly_open_fn)(void *domain, const char *name);
typedef void *(*mono_assembly_get_image_fn)(void *assembly);
typedef void *(*mono_class_from_name_fn)(void *image, const char *namespace_name, const char *name);
typedef void *(*mono_class_get_method_from_name_fn)(void *klass, const char *name, int param_count);
typedef void *(*mono_runtime_invoke_fn)(void *method, void *obj, void **params, void **exc);

static HMODULE self_module;
static char root[MAX_PATH];
static const char OwnershipMarker[] = "PPGFacade.NativeProxy.v1";

static void Append(char *target, const char *suffix)
{
    while (*target) target++;
    while ((*target++ = *suffix++)) {}
}

static void Trace(const char *stage)
{
    char path[MAX_PATH];
    char line[192];
    HANDLE file;
    DWORD written;
    lstrcpyA(path, root);
    Append(path, "\\ppgModCompiler\\logs\\proxy.log");
    lstrcpyA(line, stage);
    Append(line, "\r\n");
    file = CreateFileA(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return;
    WriteFile(file, line, lstrlenA(line), &written, NULL);
    CloseHandle(file);
}

static DWORD WINAPI BootstrapThread(void *unused)
{
    HMODULE mono = NULL;
    mono_get_root_domain_fn root_domain = NULL;
    while (!mono)
    {
        mono = GetModuleHandleA("mono-2.0-bdwgc.dll");
        if (!mono) Sleep(50);
    }
    root_domain = (mono_get_root_domain_fn)GetProcAddress(mono, "mono_get_root_domain");
    if (!root_domain)
    {
        Trace("mono_get_root_domain missing");
        return 0;
    }
    while (!root_domain()) Sleep(50);
    /*
     * mono_get_root_domain becomes non-null before the runtime has finished
     * loading its startup assemblies. Attaching a foreign thread that early
     * intermittently crashes inside mono_dl_open / mono_class_vtable.
     * Let the main Mono thread finish initialization before we attach.
     */
    Sleep(2500);
    mono_thread_attach_fn attach = (mono_thread_attach_fn)GetProcAddress(mono, "mono_thread_attach");
    mono_domain_assembly_open_fn open = (mono_domain_assembly_open_fn)GetProcAddress(mono, "mono_domain_assembly_open");
    mono_assembly_get_image_fn get_image = (mono_assembly_get_image_fn)GetProcAddress(mono, "mono_assembly_get_image");
    mono_class_from_name_fn find_class = (mono_class_from_name_fn)GetProcAddress(mono, "mono_class_from_name");
    mono_class_get_method_from_name_fn find_method = (mono_class_get_method_from_name_fn)GetProcAddress(mono, "mono_class_get_method_from_name");
    mono_runtime_invoke_fn invoke = (mono_runtime_invoke_fn)GetProcAddress(mono, "mono_runtime_invoke");
    if (!attach || !open || !get_image || !find_class || !find_method || !invoke)
    {
        Trace("mono embedding exports missing");
        return 0;
    }
    void *domain = root_domain();
    Trace("root domain ready");
    attach(domain);
    char assembly_path[MAX_PATH];
    lstrcpyA(assembly_path, root);
    Append(assembly_path, "\\ppgModCompiler\\runtime\\PPGNativeBootstrap.dll");
    void *assembly = open(domain, assembly_path);
    if (!assembly) { Trace("assembly open failed"); return 0; }
    void *image = get_image(assembly);
    void *klass = find_class(image, "Doorstop", "Entrypoint");
    void *method = klass ? find_method(klass, "Start", 0) : NULL;
    if (!method) { Trace("Doorstop.Entrypoint.Start missing"); return 0; }
    void *exception = NULL;
    invoke(method, NULL, NULL, &exception);
    Trace(exception ? "managed bootstrap threw" : "managed bootstrap returned");
    return 0;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID reserved)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        Trace(OwnershipMarker);
        self_module = module;
        DisableThreadLibraryCalls(module);
        DWORD length = GetModuleFileNameA(module, root, MAX_PATH);
        while (length > 0 && root[length - 1] != '\\') length--;
        if (length > 0) root[length - 1] = 0;
        HANDLE thread = CreateThread(NULL, 0, BootstrapThread, NULL, 0, NULL);
        if (thread) CloseHandle(thread);
    }
    (void)reserved;
    return TRUE;
}
