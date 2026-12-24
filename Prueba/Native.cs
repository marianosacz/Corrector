using System.Runtime.InteropServices;

namespace Prueba;

static class Native
{
    public delegate nint HookProc(int code, nint w, nint l);
    public delegate bool EnumProc(nint window, nint l);

    [StructLayout(LayoutKind.Sequential)] public struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] public struct Input { public uint Type; public InputUnion U; }
    [StructLayout(LayoutKind.Sequential)] public struct Msg { public nint Window; public uint Message; public nint W, L; public uint Time; public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true)] public static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] public static extern nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [DllImport("user32.dll")] public static extern int GetMessageW(out Msg msg, nint window, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool PeekMessageW(out Msg msg, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern bool PostThreadMessageW(uint thread, uint msg, nint w, nint l);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] public static extern nint GetModuleHandleW(nint name);

    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] public static extern short VkKeyScanExW(char c, nint layout);
    [DllImport("user32.dll")] public static extern uint MapVirtualKeyExW(uint code, uint type, nint layout);
    [DllImport("user32.dll")] public static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] public static extern short GetKeyState(int vk);

    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint window, char[] name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(nint window, char[] text, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint window, uint msg, nint w, nint l);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowExW(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);

    [DllImport("kernel32.dll")] public static extern nint CreateJobObjectW(nint security, nint name);
    [DllImport("kernel32.dll")] public static extern bool SetInformationJobObject(nint job, int kind, nint info, int size);
    [DllImport("kernel32.dll")] public static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll")] public static extern bool IsProcessInJob(nint process, nint job, out bool result);
    [DllImport("kernel32.dll")] public static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(nint handle);

    public static string Title(nint window)
    {
        var text = new char[512];
        return new string(text, 0, GetWindowTextW(window, text, text.Length));
    }

    public static int Pid(nint window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return pid;
    }
}

// Todo lo que abre la prueba entra acá: al cerrar el trabajo (o si la prueba se cae), Windows lo cierra.
sealed class Job : IDisposable
{
    nint _handle = Native.CreateJobObjectW(0, 0);

    public Job()
    {
        var info = Marshal.AllocHGlobal(144);   // JOBOBJECT_EXTENDED_LIMIT_INFORMATION en 64 bits
        Marshal.Copy(new byte[144], 0, info, 144);
        Marshal.WriteInt32(info, 16, 0x2000);   // KILL_ON_JOB_CLOSE
        Native.SetInformationJobObject(_handle, 9, info, 144);
        Marshal.FreeHGlobal(info);
    }

    public void Add(System.Diagnostics.Process process) => Native.AssignProcessToJobObject(_handle, process.Handle);

    public bool Contains(int pid)
    {
        var process = Native.OpenProcess(0x1000, false, pid);
        if (process == 0) return false;
        var found = Native.IsProcessInJob(process, _handle, out var inside) && inside;
        Native.CloseHandle(process);
        return found && _handle != 0;
    }

    public void Dispose()
    {
        if (_handle != 0) Native.CloseHandle(_handle);
        _handle = 0;
    }
}
