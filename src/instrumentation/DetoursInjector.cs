// Handles DLL injection for instrumented mode.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ComMap.Instrumentation;

internal enum ProcessArch
{
    Unknown,
    X86,
    X64
}

internal static class DetoursInjector
{
    private const string HookDllBaseName = "com_map_instrument";

    public static bool TryGetProcessArchitecture(int pid, out ProcessArch arch, out string? error)
    {
        arch = ProcessArch.Unknown;
        error = null;

        var handle = OpenProcess(ProcessAccessFlags.QueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            error = $"OpenProcess failed (PID {pid}) - {Marshal.GetLastWin32Error()}";
            return false;
        }

        try
        {
            if (TryGetProcessArchViaWow64(handle, out arch, out error))
            {
                return true;
            }

            if (!IsWow64Process(handle, out var isWow64))
            {
                error = $"IsWow64Process failed (PID {pid}) - {Marshal.GetLastWin32Error()}";
                return false;
            }

            if (!Environment.Is64BitOperatingSystem)
            {
                arch = ProcessArch.X86;
            }
            else
            {
                arch = isWow64 ? ProcessArch.X86 : ProcessArch.X64;
            }

            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool TryResolveHookDll(ProcessArch arch, out string? path)
    {
        path = null;
        if (arch == ProcessArch.Unknown)
        {
            return false;
        }

        var archSuffix = arch == ProcessArch.X64 ? "x64" : "x86";
        var archName = arch == ProcessArch.X64 ? "x64" : "x86";
        var fileName = $"{HookDllBaseName}_{archName}.dll";

        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, fileName),
            Path.Combine(AppContext.BaseDirectory, "instrumentation", fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "instrumentation", "bin", archSuffix, fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "instrumentation", fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "instrumentation", "bin", archSuffix, $"{HookDllBaseName}.dll")
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                path = Path.GetFullPath(candidate);
                return true;
            }
        }

        return false;
    }

    public static bool TryInject(int pid, string dllPath, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
        {
            error = $"Hook DLL not found: {dllPath}";
            return false;
        }

        var processHandle = OpenProcess(
            ProcessAccessFlags.CreateThread |
            ProcessAccessFlags.QueryInformation |
            ProcessAccessFlags.VirtualMemoryOperation |
            ProcessAccessFlags.VirtualMemoryWrite |
            ProcessAccessFlags.VirtualMemoryRead,
            false,
            pid);

        if (processHandle == IntPtr.Zero)
        {
            error = $"OpenProcess failed (PID {pid}) - {Marshal.GetLastWin32Error()}";
            return false;
        }

        var remoteBuffer = IntPtr.Zero;
        var remoteThread = IntPtr.Zero;

        try
        {
            var dllBytes = Encoding.Unicode.GetBytes(dllPath + "\0");
            remoteBuffer = VirtualAllocEx(
                processHandle,
                IntPtr.Zero,
                (uint)dllBytes.Length,
                AllocationType.Commit | AllocationType.Reserve,
                MemoryProtection.ReadWrite);

            if (remoteBuffer == IntPtr.Zero)
            {
                error = $"VirtualAllocEx failed (PID {pid}) - {Marshal.GetLastWin32Error()}";
                return false;
            }

            if (!WriteProcessMemory(processHandle, remoteBuffer, dllBytes, (uint)dllBytes.Length, out _))
            {
                error = $"WriteProcessMemory failed (PID {pid}) - {Marshal.GetLastWin32Error()}";
                return false;
            }

            var kernel32 = GetModuleHandle("kernel32.dll");
            if (kernel32 == IntPtr.Zero)
            {
                error = $"GetModuleHandle(kernel32.dll) failed - {Marshal.GetLastWin32Error()}";
                return false;
            }

            var loadLibrary = GetProcAddress(kernel32, "LoadLibraryW");
            if (loadLibrary == IntPtr.Zero)
            {
                error = $"GetProcAddress(LoadLibraryW) failed - {Marshal.GetLastWin32Error()}";
                return false;
            }

            remoteThread = CreateRemoteThread(
                processHandle,
                IntPtr.Zero,
                0,
                loadLibrary,
                remoteBuffer,
                0,
                out _);

            if (remoteThread == IntPtr.Zero)
            {
                error = $"CreateRemoteThread failed (PID {pid}) - {Marshal.GetLastWin32Error()}";
                return false;
            }

            WaitForSingleObject(remoteThread, 5000);
            if (!GetExitCodeThread(remoteThread, out var exitCode) || exitCode == 0)
            {
                error = $"LoadLibraryW failed in target process (PID {pid}).";
                return false;
            }

            return true;
        }
        finally
        {
            if (remoteThread != IntPtr.Zero)
            {
                CloseHandle(remoteThread);
            }

            if (remoteBuffer != IntPtr.Zero)
            {
                VirtualFreeEx(processHandle, remoteBuffer, 0, FreeType.Release);
            }

            CloseHandle(processHandle);
        }
    }

    private static bool TryGetProcessArchViaWow64(IntPtr handle, out ProcessArch arch, out string? error)
    {
        arch = ProcessArch.Unknown;
        error = null;

        var kernel32 = GetModuleHandle("kernel32.dll");
        if (kernel32 == IntPtr.Zero)
        {
            return false;
        }

        var proc = GetProcAddress(kernel32, "IsWow64Process2");
        if (proc == IntPtr.Zero)
        {
            return false;
        }

        var del = Marshal.GetDelegateForFunctionPointer<IsWow64Process2Delegate>(proc);
        if (!del(handle, out var processMachine, out var nativeMachine))
        {
            error = $"IsWow64Process2 failed - {Marshal.GetLastWin32Error()}";
            return false;
        }

        if (processMachine == IMAGE_FILE_MACHINE_UNKNOWN)
        {
            arch = nativeMachine switch
            {
                IMAGE_FILE_MACHINE_AMD64 => ProcessArch.X64,
                IMAGE_FILE_MACHINE_I386 => ProcessArch.X86,
                _ => ProcessArch.Unknown
            };
            return arch != ProcessArch.Unknown;
        }

        arch = processMachine switch
        {
            IMAGE_FILE_MACHINE_I386 => ProcessArch.X86,
            IMAGE_FILE_MACHINE_AMD64 => ProcessArch.X64,
            _ => ProcessArch.Unknown
        };

        return arch != ProcessArch.Unknown;
    }

    private const ushort IMAGE_FILE_MACHINE_UNKNOWN = 0x0;
    private const ushort IMAGE_FILE_MACHINE_I386 = 0x014c;
    private const ushort IMAGE_FILE_MACHINE_AMD64 = 0x8664;

    [Flags]
    private enum ProcessAccessFlags : uint
    {
        CreateThread = 0x0002,
        QueryInformation = 0x0400,
        QueryLimitedInformation = 0x1000,
        VirtualMemoryOperation = 0x0008,
        VirtualMemoryRead = 0x0010,
        VirtualMemoryWrite = 0x0020
    }

    [Flags]
    private enum AllocationType : uint
    {
        Commit = 0x1000,
        Reserve = 0x2000
    }

    private enum MemoryProtection : uint
    {
        ReadWrite = 0x04
    }

    private enum FreeType : uint
    {
        Release = 0x8000
    }

    private delegate bool IsWow64Process2Delegate(IntPtr hProcess, out ushort processMachine, out ushort nativeMachine);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(ProcessAccessFlags desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process(IntPtr hProcess, out bool wow64Process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr address, uint size, AllocationType allocationType, MemoryProtection protection);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr address, uint size, FreeType freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr baseAddress, byte[] buffer, uint size, out UIntPtr bytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(
        IntPtr hProcess,
        IntPtr threadAttributes,
        uint stackSize,
        IntPtr startAddress,
        IntPtr parameter,
        uint creationFlags,
        out uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeThread(IntPtr thread, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string moduleName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string procName);
}
