using System.Runtime.InteropServices;

namespace Prueba;

sealed class Stopped : Exception;
sealed class NotTested(string why) : Exception(why);

// Freno de la prueba: una vez puesto, no sale ni una tecla más.
static class Guard
{
    static readonly Lock Gate = new();
    public static ManualResetEventSlim Stop = new();
    public static string Reason = "";
    public static int Code;
    public static nint Target;                 // la única ventana en la que se puede escribir
    public static string TargetTitle = "";     // además, parte del título que tiene que verse (Bloc de notas: nuestra pestaña)
    public static Func<nint> Foreground = Native.GetForegroundWindow;   // las pruebas la cambian

    public static void Abort(int code, string reason)
    {
        lock (Gate)
        {
            if (Stop.IsSet) return;
            (Code, Reason) = (code, reason);
            Stop.Set();
        }
    }

    public static void Sleep(int ms)
    {
        if (Stop.Wait(ms)) throw new Stopped();
    }

    public static void BeforeSend()
    {
        if (Stop.IsSet) throw new Stopped();
        var window = Foreground();
        if (Target != 0 && window == Target && (TargetTitle == "" || Native.Title(window).Contains(TargetTitle))) return;
        Abort(3, "la ventana de adelante dejó de ser la de la prueba");
        throw new Stopped();
    }

    public static void Reset()
    {
        Stop = new();
        (Reason, Code, Target, TargetTitle) = ("", 0, 0, "");
    }
}

// Ganchos que solo miran: la primera tecla, clic o movimiento físico frena todo.
static class Watch
{
    const uint Reinstall = 0x8001;
    static readonly Native.HookProc Keys = OnKey, Mouse = OnMouse;   // vivos mientras dure el gancho
    static uint _thread;
    static nint _keys, _mouse;
    public static volatile bool Armed;
    public static long LastPhysical, LastClick;

    public static void Start()
    {
        var ready = new ManualResetEventSlim();
        var ok = false;
        new Thread(() =>
        {
            _thread = Native.GetCurrentThreadId();
            Native.PeekMessageW(out _, 0, 0, 0, 0);   // crea la cola antes de que alguien le escriba
            ok = Install();
            ready.Set();
            while (Native.GetMessageW(out var msg, 0, 0, 0) > 0)
                if (msg.Message == Reinstall && !Install()) Guard.Abort(1, "no se pudo reponer el freno");
        }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
        if (!ready.Wait(5000) || !ok) throw new InvalidOperationException("no se pudieron instalar los ganchos del freno");
    }

    // Vuelve a ponerlos para quedar primeros: si el corrector se traga una tecla física, igual la vemos.
    public static void MoveToFront() => Native.PostThreadMessageW(_thread, Reinstall, 0, 0);

    static bool Install()
    {
        var module = Native.GetModuleHandleW(0);
        var keys = Native.SetWindowsHookExW(13, Keys, module, 0);
        var mouse = Native.SetWindowsHookExW(14, Mouse, module, 0);
        if (_keys != 0) Native.UnhookWindowsHookEx(_keys);
        if (_mouse != 0) Native.UnhookWindowsHookEx(_mouse);
        (_keys, _mouse) = (keys, mouse);
        return keys != 0 && mouse != 0;
    }

    public static bool PhysicalKey(int message, uint flags) => (flags & 0x10) == 0 && message is 0x100 or 0x104;
    public static bool PhysicalMouse(uint flags) => (flags & 0x01) == 0;

    static nint OnKey(int code, nint w, nint l)
    {
        // MS: 2026-12-24: una tecla anula el clic: si la persona está escribiendo en otro chat, ahí no arranca nada.
        if (code >= 0 && PhysicalKey((int)w, (uint)Marshal.ReadInt32(l, 8))) { LastClick = 0; Touched("la persona tocó el teclado"); }
        return Native.CallNextHookEx(0, code, w, l);
    }

    static nint OnMouse(int code, nint w, nint l)
    {
        if (code >= 0 && PhysicalMouse((uint)Marshal.ReadInt32(l, 12)))
        {
            if ((int)w == 0x201) LastClick = Environment.TickCount64;   // botón izquierdo abajo: con ese clic se elige el chat
            Touched("la persona tocó el mouse");
        }
        return Native.CallNextHookEx(0, code, w, l);
    }

    static void Touched(string what)
    {
        LastPhysical = Environment.TickCount64;
        if (Armed) Guard.Abort(2, what);
    }
}
