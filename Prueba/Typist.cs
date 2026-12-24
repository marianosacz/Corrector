using System.Runtime.InteropServices;

namespace Prueba;

// Kind: char, enter, shiftenter, altenter, ctrlz, back, tab, left, f2, pause, click, altgr, before, hotkey.
readonly record struct Step(string Kind, char C = '\0', int N = -1, string Text = "");

static class Typist
{
    public static bool Armed;   // solo la prueba en vivo la prende
    static readonly int Size = Marshal.SizeOf<Native.Input>();

    public static List<Step> Parse(string keys)
    {
        var steps = new List<Step>();
        for (var i = 0; i < keys.Length; i++)
        {
            if (keys[i] != '{') { steps.Add(new("char", keys[i])); continue; }
            var end = keys.IndexOf('}', i);
            if (end < 0) throw new FormatException("falta } en " + keys);
            var body = keys[(i + 1)..end];
            var space = body.IndexOf(' ');
            var (name, arg) = space < 0 ? (body, "") : (body[..space], body[(space + 1)..]);
            steps.Add(name switch
            {
                "Enter" => new("enter"),
                "Shift+Enter" => new("shiftenter"),
                "Alt+Enter" => new("altenter"),
                "F2" => new("f2"),
                "Barra" => new("click", N: ExcelTarget.Bar),
                "Back" => new("back"),
                "Ctrl+Z" => new("ctrlz"),
                "Tab" => new("tab"),
                "Pausar" => new("hotkey"),
                "Izq" => new("left"),
                "Pausa" => new("pause", N: int.Parse(arg)),
                "Clic" => new("click", N: arg == "" ? -1 : int.Parse(arg)),
                "Habia" => new("before", Text: arg),
                _ when name.StartsWith("AltGr+") && name.Length == 7 => new("altgr", name[6]),
                _ => throw new FormatException("orden desconocida: " + body),
            });
            i = end;
        }
        return steps;
    }

    static nint Layout => Native.GetKeyboardLayout(Native.GetWindowThreadProcessId(Guard.Target, out _));

    // Tecla virtual y si va con Shift, según la distribución. Null si no se puede sin AltGr.
    public static (ushort Vk, bool Shift)? Key(char c, nint layout)
    {
        var scan = Native.VkKeyScanExW(c, layout);
        return scan == -1 || (scan & 0x600) != 0 ? null : ((ushort)(scan & 0xFF), (scan & 0x100) != 0);
    }

    static Native.Input Event(ushort vk, bool up)
    {
        var scan = Native.MapVirtualKeyExW(vk, 4, Layout);
        var extended = (scan & 0xFF00) != 0 || vk is >= 0x21 and <= 0x2E or 0xA5 or 0x5B;   // flechas, Inicio, Supr, AltGr, Windows
        return new() { Type = 1, U = { Key = new() { Vk = vk, Scan = (ushort)(scan & 0xFF), Flags = (up ? 2u : 0) | (extended ? 1u : 0) } } };
    }

    static void Raw(params Native.Input[] inputs)
    {
        if (!Armed) throw new InvalidOperationException("la prueba no está habilitada para mandar teclas");
        if (Native.SendInput((uint)inputs.Length, inputs, Size) != inputs.Length) throw new NotTested("Windows no aceptó las teclas");
    }

    static void Send(params Native.Input[] inputs)
    {
        Guard.BeforeSend();
        Raw(inputs);
    }

    // Aprieta los modificadores, la tecla, y los suelta aunque se frene en el medio.
    public static void Press(ushort vk, ushort modifier = 0, int gap = 0)
    {
        if (modifier == 0) { Send(Event(vk, false), Event(vk, true)); return; }
        Send(Event(modifier, false));
        try
        {
            if (gap > 0) Guard.Sleep(gap);
            Send(Event(vk, false));
            if (gap > 0) Guard.Sleep(gap);
            Send(Event(vk, true));
        }
        finally { Raw(Event(modifier, true)); }
    }

    public static void Type(Step step, int ms)
    {
        var gap = ms == 0 ? 0 : 10;
        switch (step.Kind)
        {
            case "char":
                var key = Key(step.C, Layout) ?? throw new NotTested($"la distribución de teclado no tiene '{step.C}'");
                Press(key.Vk, key.Shift ? (ushort)0xA0 : (ushort)0, gap);
                break;
            case "altgr":
                var letter = Key(char.ToLower(step.C), Layout) ?? throw new NotTested($"no hay tecla para '{step.C}'");
                var upper = char.IsUpper(step.C);
                if (upper) Send(Event(0xA0, false));
                // AutoHotkey necesita ver AltDerecho apretado un momento, como con una persona.
                try { Press(letter.Vk, 0xA5, 30); }
                finally { if (upper) Raw(Event(0xA0, true)); }
                Guard.Sleep(60);
                break;
            case "enter": Press(0x0D); break;
            case "shiftenter": Press(0x0D, 0xA0, gap); break;
            case "altenter": Press(0x0D, 0xA4, gap); break;
            case "f2": Press(0x71); break;
            case "back": Press(0x08); break;
            case "ctrlz": Press((ushort)'Z', 0xA2); break;
            case "tab": Press(0x09); break;
            case "hotkey":   // Windows+Mayús+O
                Send(Event(0x5B, false));
                try { Press((ushort)'O', 0xA0, 20); }
                finally { Raw(Event(0x5B, true)); }
                Guard.Sleep(200);
                break;
            case "left": Press(0x25); break;
            case "pause": Guard.Sleep(step.N); return;
        }
        Guard.Sleep(ms);
    }

    static Native.Input Mouse(Point p, uint flags)
    {
        // Coordenadas absolutas sobre todo el escritorio (0 a 65535).
        int left = Native.GetSystemMetrics(76), top = Native.GetSystemMetrics(77), width = Native.GetSystemMetrics(78), height = Native.GetSystemMetrics(79);
        return new() { Type = 0, U = { Mouse = new() { X = (int)(((p.X - left) * 65536L + 32768) / width), Y = (int)(((p.Y - top) * 65536L + 32768) / height), Flags = flags | 0xC001 } } };
    }

    public static void Move(Point p) => Send(Mouse(p, 0));

    public static void Click(Point p)
    {
        if (Native.GetAncestor(Native.WindowFromPoint(p), 2) != Guard.Target) throw new NotTested("el punto del clic no cae en la ventana de la prueba");
        Send(Mouse(p, 0), Mouse(p, 2), Mouse(p, 4));
    }

    // Un movimiento de cero: no escribe ni mueve nada, pero deja a este proceso pedir el frente.
    static void Nudge()
    {
        if (Armed) Native.SendInput(1, [new() { Type = 0, U = { Mouse = new() { Flags = 1 } } }], Size);
    }

    public static bool BringFront(nint window)
    {
        for (var i = 0; i < 10; i++)
        {
            if (Native.GetForegroundWindow() == window) return true;
            if (Native.IsIconic(window)) Native.ShowWindow(window, 9);
            Nudge();
            // Con Alt apretado Windows deja traer una ventana; se suelta ya en la nueva, así no abre ningún menú.
            var alt = i >= 2 && Armed;
            if (alt) Native.SendInput(1, [new() { Type = 1, U = { Key = new() { Vk = 0x12, Scan = 0x38 } } }], Size);
            Native.SetForegroundWindow(window);
            if (alt) Native.SendInput(1, [new() { Type = 1, U = { Key = new() { Vk = 0x12, Scan = 0x38, Flags = 2 } } }], Size);
            Thread.Sleep(60);
        }
        return Native.GetForegroundWindow() == window;
    }
}
