// com_map_instrument.cpp - Detours-based RPC client instrumentation.
#include <windows.h>
#include <rpc.h>
#include <detours.h>
#include <string>
#include <stdio.h>

#pragma comment(lib, "rpcrt4.lib")

static const wchar_t* kPipePrefix = L"\\\\.\\pipe\\com_map_instrument_";

static HANDLE g_pipe = INVALID_HANDLE_VALUE;
static CRITICAL_SECTION g_lock;
static DWORD g_pid = 0;
static bool g_lockInitialized = false;
static __declspec(thread) bool g_inHook = false;

typedef RPC_STATUS(RPC_ENTRY* I_RpcSendReceive_t)(RPC_MESSAGE* message);
typedef RPC_STATUS(RPC_ENTRY* RpcBindingFromStringBindingW_t)(RPC_WSTR stringBinding, RPC_BINDING_HANDLE* binding);
typedef RPC_STATUS(RPC_ENTRY* RpcBindingFromStringBindingA_t)(RPC_CSTR stringBinding, RPC_BINDING_HANDLE* binding);

static I_RpcSendReceive_t Real_I_RpcSendReceive = nullptr;
static RpcBindingFromStringBindingW_t Real_RpcBindingFromStringBindingW = nullptr;
static RpcBindingFromStringBindingA_t Real_RpcBindingFromStringBindingA = nullptr;

static void EnsurePipe()
{
    if (g_pipe != INVALID_HANDLE_VALUE)
    {
        return;
    }

    wchar_t pipeName[128] = { 0 };
    swprintf_s(pipeName, sizeof(pipeName) / sizeof(pipeName[0]), L"%s%u", kPipePrefix, g_pid);

    for (int attempt = 0; attempt < 20; ++attempt)
    {
        HANDLE pipe = CreateFileW(pipeName, GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (pipe != INVALID_HANDLE_VALUE)
        {
            g_pipe = pipe;
            return;
        }

        Sleep(50);
    }
}

static std::string WideToUtf8(const wchar_t* text)
{
    if (!text || !*text)
    {
        return std::string();
    }

    int size = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
    if (size <= 1)
    {
        return std::string();
    }

    std::string result;
    result.resize(static_cast<size_t>(size));
    WideCharToMultiByte(CP_UTF8, 0, text, -1, &result[0], size, nullptr, nullptr);
    result.resize(static_cast<size_t>(size) - 1);
    return result;
}

static std::wstring AnsiToWide(const char* text)
{
    if (!text || !*text)
    {
        return std::wstring();
    }

    int size = MultiByteToWideChar(CP_ACP, 0, text, -1, nullptr, 0);
    if (size <= 1)
    {
        return std::wstring();
    }

    std::wstring result;
    result.resize(static_cast<size_t>(size));
    MultiByteToWideChar(CP_ACP, 0, text, -1, &result[0], size);
    result.resize(static_cast<size_t>(size) - 1);
    return result;
}

static std::string EscapeJson(const std::string& input)
{
    std::string out;
    out.reserve(input.size() + 8);
    for (char ch : input)
    {
        switch (ch)
        {
        case '\\':
            out += "\\\\";
            break;
        case '"':
            out += "\\\"";
            break;
        case '\n':
            out += "\\n";
            break;
        case '\r':
            out += "\\r";
            break;
        case '\t':
            out += "\\t";
            break;
        default:
            out += ch;
            break;
        }
    }

    return out;
}

static void WriteEvent(const char* eventName, DWORD tid, int opnum, const wchar_t* binding)
{
    EnsurePipe();
    if (g_pipe == INVALID_HANDLE_VALUE)
    {
        return;
    }

    FILETIME ft;
    GetSystemTimeAsFileTime(&ft);
    ULONGLONG ts = (static_cast<ULONGLONG>(ft.dwHighDateTime) << 32) | ft.dwLowDateTime;

    std::string bindingUtf8 = WideToUtf8(binding);
    std::string json = "{\"event\":\"";
    json += eventName;
    json += "\",\"ts\":";
    json += std::to_string(ts);
    json += ",\"pid\":";
    json += std::to_string(g_pid);
    json += ",\"tid\":";
    json += std::to_string(tid);
    if (opnum >= 0)
    {
        json += ",\"opnum\":";
        json += std::to_string(opnum);
    }
    if (!bindingUtf8.empty())
    {
        json += ",\"binding\":\"";
        json += EscapeJson(bindingUtf8);
        json += "\"";
    }
    json += "}\n";

    if (!g_lockInitialized)
    {
        return;
    }

    EnterCriticalSection(&g_lock);
    DWORD written = 0;
    WriteFile(g_pipe, json.c_str(), static_cast<DWORD>(json.size()), &written, nullptr);
    LeaveCriticalSection(&g_lock);
}

static RPC_STATUS RPC_ENTRY Hook_I_RpcSendReceive(RPC_MESSAGE* message)
{
    if (!g_inHook)
    {
        g_inHook = true;
        RPC_WSTR binding = nullptr;
        std::wstring bindingText;
        if (message && message->Handle)
        {
            if (RpcBindingToStringBindingW(reinterpret_cast<RPC_BINDING_HANDLE>(message->Handle), &binding) == RPC_S_OK)
            {
                bindingText = reinterpret_cast<wchar_t*>(binding);
                RpcStringFreeW(&binding);
            }
        }

        int opnum = message ? static_cast<int>(message->ProcNum) : -1;
        WriteEvent("call", GetCurrentThreadId(), opnum, bindingText.empty() ? nullptr : bindingText.c_str());
        g_inHook = false;
    }

    return Real_I_RpcSendReceive ? Real_I_RpcSendReceive(message) : RPC_S_CALL_FAILED;
}

static RPC_STATUS RPC_ENTRY Hook_RpcBindingFromStringBindingW(RPC_WSTR stringBinding, RPC_BINDING_HANDLE* binding)
{
    RPC_STATUS status = Real_RpcBindingFromStringBindingW ? Real_RpcBindingFromStringBindingW(stringBinding, binding) : RPC_S_CALL_FAILED;
    if (status == RPC_S_OK && !g_inHook)
    {
        g_inHook = true;
        WriteEvent("binding", GetCurrentThreadId(), -1, reinterpret_cast<wchar_t*>(stringBinding));
        g_inHook = false;
    }
    return status;
}

static RPC_STATUS RPC_ENTRY Hook_RpcBindingFromStringBindingA(RPC_CSTR stringBinding, RPC_BINDING_HANDLE* binding)
{
    RPC_STATUS status = Real_RpcBindingFromStringBindingA ? Real_RpcBindingFromStringBindingA(stringBinding, binding) : RPC_S_CALL_FAILED;
    if (status == RPC_S_OK && !g_inHook)
    {
        g_inHook = true;
        std::wstring wide = AnsiToWide(reinterpret_cast<const char*>(stringBinding));
        WriteEvent("binding", GetCurrentThreadId(), -1, wide.empty() ? nullptr : wide.c_str());
        g_inHook = false;
    }
    return status;
}

static void AttachHooks()
{
    HMODULE rpcrt = GetModuleHandleW(L"rpcrt4.dll");
    if (!rpcrt)
    {
        rpcrt = LoadLibraryW(L"rpcrt4.dll");
    }

    if (!rpcrt)
    {
        return;
    }

    Real_I_RpcSendReceive = reinterpret_cast<I_RpcSendReceive_t>(GetProcAddress(rpcrt, "I_RpcSendReceive"));
    Real_RpcBindingFromStringBindingW = reinterpret_cast<RpcBindingFromStringBindingW_t>(GetProcAddress(rpcrt, "RpcBindingFromStringBindingW"));
    Real_RpcBindingFromStringBindingA = reinterpret_cast<RpcBindingFromStringBindingA_t>(GetProcAddress(rpcrt, "RpcBindingFromStringBindingA"));

    DetourTransactionBegin();
    DetourUpdateThread(GetCurrentThread());

    if (Real_I_RpcSendReceive)
    {
        DetourAttach(reinterpret_cast<PVOID*>(&Real_I_RpcSendReceive), Hook_I_RpcSendReceive);
    }
    if (Real_RpcBindingFromStringBindingW)
    {
        DetourAttach(reinterpret_cast<PVOID*>(&Real_RpcBindingFromStringBindingW), Hook_RpcBindingFromStringBindingW);
    }
    if (Real_RpcBindingFromStringBindingA)
    {
        DetourAttach(reinterpret_cast<PVOID*>(&Real_RpcBindingFromStringBindingA), Hook_RpcBindingFromStringBindingA);
    }

    DetourTransactionCommit();
}

static void DetachHooks()
{
    DetourTransactionBegin();
    DetourUpdateThread(GetCurrentThread());

    if (Real_I_RpcSendReceive)
    {
        DetourDetach(reinterpret_cast<PVOID*>(&Real_I_RpcSendReceive), Hook_I_RpcSendReceive);
    }
    if (Real_RpcBindingFromStringBindingW)
    {
        DetourDetach(reinterpret_cast<PVOID*>(&Real_RpcBindingFromStringBindingW), Hook_RpcBindingFromStringBindingW);
    }
    if (Real_RpcBindingFromStringBindingA)
    {
        DetourDetach(reinterpret_cast<PVOID*>(&Real_RpcBindingFromStringBindingA), Hook_RpcBindingFromStringBindingA);
    }

    DetourTransactionCommit();
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        g_pid = GetCurrentProcessId();
        InitializeCriticalSection(&g_lock);
        g_lockInitialized = true;
        AttachHooks();
    }
    else if (reason == DLL_PROCESS_DETACH)
    {
        DetachHooks();
        if (g_pipe != INVALID_HANDLE_VALUE)
        {
            CloseHandle(g_pipe);
            g_pipe = INVALID_HANDLE_VALUE;
        }
        if (g_lockInitialized)
        {
            DeleteCriticalSection(&g_lock);
            g_lockInitialized = false;
        }
    }

    return TRUE;
}
