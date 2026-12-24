using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Corrector;

// Los ganchos de teclado y mouse: cada tecla pasa por Key antes de llegar al programa.
sealed unsafe class Keyboard(Typing typing, Field field, Func<bool> paused) : IDisposable
{
    internal const nuint Mark = 0x436F7272;   // en dwExtraInfo de todo lo que mandamos
    const long LateMs = 100, SlowMs = 50;   // después de LateMs ya no se empieza a mandar
    // MS: 2026-12-23: Windows se pasa hasta 16 ms de lo que se le pide esperar, y espera 300 a un gancho. DoneMs: para terminar, contando desde la tecla.
    // CheckMs: lo que se mira el Bloc de notas. HeldMs: lo que espera al campo una tecla que se repite sola, que llega cada 33 ms. SeeMs: lo que se espera al campo; lo normal es que muestre una letra a los 10 a 40 ms, y lo peor medido, 115.
    const int CheckMs = 30, SeeMs = 60, HeldMs = 20, DoneMs = 130;
    const int MinCheck = 60, MaxRow = 2048;
    const int HungLooks = 3, DeadLooks = 50, LostLooks = 20;   // vueltas del vigía, de 100 ms
    const int Probe = 20, Few = 5;                             // letras que se vuelve para medir antes de ir más lejos, y de a cuántas

    public event Action<string>? Braked;   // se avisa desde un hilo propio, no desde el gancho
    public event Action? Died;             // sigue colgado: en un segundo el programa se termina
    public event Action? PauseKey;         // desde el hilo del mouse, que no espera a nadie
    public bool PauseKeyWorks { get; private set; } = true;

    // Lo que toca Windows. Las pruebas lo reemplazan.
    internal delegate nint NextHook(nuint message, KBDLLHOOKSTRUCT* key);
    internal delegate int ToChar(uint vk, uint scan, nint window, bool shift, bool altGr, out char c);
    internal delegate int SendKeys(ReadOnlySpan<INPUT> keys);
    internal NextHook Next = static (message, key) => CallNextHookEx(0, 0, message, (nint)key);
    internal ToChar Translate = RealChar;
    internal SendKeys Send = static keys => { fixed (INPUT* p = keys) return (int)SendInput((uint)keys.Length, p, sizeof(INPUT)); };
    internal delegate bool AskBox(nint box, uint message, nint w, nint l, int ms, out nint answer);
    internal Func<nint, (nint Box, string Class)> Focused = RealFocused;
    internal AskBox Ask = static (nint box, uint message, nint w, nint l, int ms, out nint answer) =>
        SendMessageTimeout(box, message, w, l, SMTO_BLOCK | SMTO_ABORTIFHUNG, (uint)ms, out answer) != 0;
    internal Func<nint, int, int, bool> Select = static (box, from, to) => SendNotifyMessage(box, EM_SETSEL, from, to);   // no espera
    internal Func<uint, bool> Down = static vk => GetAsyncKeyState((int)vk) < 0;
    internal Func<nint> Foreground = GetForegroundWindow;
    internal Func<Spot> Now = () => field.Now;
    internal Action Look = () => field.Look();
    internal Action<Shot> See = shot => field.See(shot);
    internal Func<Shot, int, bool> Check = (shot, ms) => field.Check(shot, ms);
    internal Func<int, bool> Settled = ms => field.Settled(ms);
    internal Action<string> Block = exe => field.Block(exe);
    internal Func<uint> LastInput = static () => { var i = new LASTINPUTINFO { Size = 8 }; return GetLastInputInfo(ref i) ? i.Time : 0; };
    internal Func<long> Pointer = static () => GetCursorPos(out var at) ? at : 0;
    internal Action Kill = static () => Process.GetCurrentProcess().Kill();
    internal Func<bool>? Unhook;
    internal Action? Reinstall;

    // Del hilo del gancho y de nadie más.
    readonly List<INPUT> _keys = new(1024), _held = [];
    readonly bool[] _down = new bool[256];
    Spot? _spot;
    nint _typedIn;          // ventana donde se escribió después del último clic, Tab o Enter: ahí Spot.Edge ya no vale
    int _mouseSeen, _clicksSeen, _movesSeen, _turn;
    long _at;               // dónde estaba el puntero con la última tecla
    uint _sent, _lone;      // la última tecla que dejamos pasar; un Alt o Win apretado sin otra tecla
    const char LostDead = '\uFFFF';
    char _dead;             // tecla muerta que espera su letra; LostDead si pasó algo en el medio y no se sabe si sigue esperando
    bool _altLetter, _sending, _replaying;
    nint _over;             // ventana donde se apretó Insert: puede estar escribiendo encima de lo que sigue
    double _waitMs;         // lo que esta tecla esperó a otros: a los demás ganchos de la PC al mandar, o al campo
    bool _repeats;          // sigue apretada y se repite sola
    long _again;            // hasta cuándo no se vuelve a esperar al campo
    long _slow1, _slow2;
    string _slowExe = "";

    // Las comparten los hilos.
    volatile int _mouse, _clicks, _moves, _entry;
    volatile bool _inside;
    volatile string _exe = "", _braked = "";
    volatile uint _seen = (uint)Environment.TickCount;   // cuándo vieron algo los ganchos
    nint _keyHook, _mouseHook;

    // Tiempos dentro del gancho, de a 10 µs. Sin guardar nada más de cada tecla.
    readonly int[] _times = new int[10_001];
    int _count;
    double _worst;

    // ---- Cada tecla ----

    // Devuelve distinto de cero si la tecla no tiene que llegar al programa.
    internal nint Key(nuint message, KBDLLHOOKSTRUCT* k)
    {
        _seen = (uint)Environment.TickCount;
        if (k->ExtraInfo == Mark || _replaying) return Next(message, k);
        var down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
        // MS: 2026-12-23: mientras SendInput trabaja, Windows puede llamarnos con una tecla de otro programa (AutoHotkey).
        // Caería en el medio de la corrección: se guarda y se manda entera, tal cual, apenas termina.
        if (_sending)
        {
            _held.Add(Copy(k, down));
            return 1;
        }

        var start = Stopwatch.GetTimestamp();
        var act = default(Act);
        _exe = "";
        _waitMs = 0;
        _entry++;
        _inside = true;
        try { act = Decide(k, down, start); }
        catch (Exception e) { Cut(Edge.Unknown); Fail(e); }
        finally { _inside = false; }
        if (down) Measure(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        if (act.Swallow) return 1;

        var turn = _turn;
        var eaten = Next(message, k);
        if (act.Letter != 0)
        {
            // Una letra nunca corrige: se anota recién cuando se sabe que nadie se la quedó (un script de AutoHotkey que pone tildes se queda la "a" de Alt + a).
            if (eaten == 0) typing.Char(act.Letter);
        }
        else if (act.Typed && (eaten != 0 || _turn != turn)) Cut(Edge.Unknown);   // no llegó, u otra entró antes
        if (eaten != 0) _altLetter = false;
        else if (act.Typed && k->Vk != VK_PACKET) _sent = k->Vk;
        if (act.Typed && typing.Shoot() is { } shot) See(shot);
        return eaten;
    }

    // Typed: es una tecla que puede cambiar el texto. Letter: la letra que falta anotar.
    readonly record struct Act(bool Typed, char Letter = '\0', bool Swallow = false);

    Act Decide(KBDLLHOOKSTRUCT* k, bool down, long start)
    {
        var vk = k->Vk;
        // MS: 2026-12-23: la última tecla que dejamos pasar tiene que figurar apretada; si no, alguien se la quedó y el recuerdo miente.
        if (_sent != 0 && !Down(_sent)) typing.Forget(Edge.Unknown);
        _sent = 0;

        var was = _repeats = _down[vk & 255];
        _down[vk & 255] = down;
        if (!down)
        {
            if (vk == VK_PACKET) return default;
            if (!Silent(vk)) { if (!was) typing.Forget(Edge.Unknown); }   // se soltó una que no vimos apretar: Windows nos salteó
            else if (vk == _lone && Down(vk)) typing.Forget(Edge.Unknown);   // Alt solo abre el menú, Win solo el Inicio
            return default;
        }
        if (vk != _lone) _lone = IsAltOrWin(vk) && (k->Flags & LLKHF_INJECTED) == 0 ? vk : 0;
        if (Silent(vk)) return default;

        _turn++;
        var typed = new Act(true);
        if (_mouse != _mouseSeen)
        {
            _mouseSeen = _mouse;
            if (_clicks != _clicksSeen) _typedIn = 0;
            var wheel = _clicks == _clicksSeen;
            _clicksSeen = _clicks;
            Cut(wheel && typing.Fresh ? Edge.Start : Edge.Unknown);
        }
        // MS: 2026-12-23: el puntero cambió de lugar y el gancho del mouse no vio nada: Windows lo sacó sin avisar, y pudo haber un clic.
        // No alcanza con que haya actividad que no vimos: si AutoHotkey va primero, las teclas que usa su script tampoco las vemos.
        var at = Pointer();
        if (at != _at && _moves == _movesSeen) Cut(Edge.Unknown);
        (_at, _movesSeen) = (at, _moves);

        var spot = Now();
        var window = Foreground();
        var isPaused = paused();
        // MS: 2026-12-23: Tab elige, completa o cambia de campo (en Gmail acepta lo sugerido en gris). Corregir justo antes lo arruina.
        // F2 abre lo que ya estaba escrito en una celda.
        var moves = vk is VK_TAB or VK_ESCAPE or VK_DELETE or VK_F2 or (>= VK_PRIOR and <= VK_DOWN);
        // MS: 2026-12-23: el foco avisó y todavía no se sabe de qué campo. Si nadie tocó nada casi siempre es el mismo (la celda de Excel que se abre con la primera
        // letra, un editor que se rearma) y la respuesta llega en unos ms: se la espera, para no olvidar lo escrito.
        if (spot.Why == Why.Looking && !moves && !isPaused && _spot?.Window == window && Wait(null)) spot = Now();
        if (isPaused || spot.Why != Why.On || spot.Window != window || spot.Exe == _braked)
        {
            Cut(Edge.Unknown);
            _spot = null;
            _typedIn = !isPaused && (moves || vk == VK_RETURN) ? 0 : window;
            if (moves || (vk == VK_RETURN && spot.Sheet && spot.Exe != "excel.exe")) Look();   // en una planilla, la celda que sigue
            return typed;
        }
        _exe = spot.Exe;
        var cell = spot.Sheet ? spot : null;
        if (!ReferenceEquals(spot, _spot))
        {
            if (_spot != null && _typedIn == window) typing.Late(_spot, cell);
            _spot = spot;
            Cut(_typedIn == window ? Edge.Unknown : spot.Edge);
            typing.Straightens = false;
        }
        (typing.NoArrows, typing.Limited, typing.Cell, typing.Completes) = (spot.NoArrows, spot.Limited, cell, spot.Exe == "excel.exe" && vk is VK_RETURN or VK_TAB);
        typing.Check ??= Wait;

        if (_altLetter)
        {
            _altLetter = false;
            if (vk != VK_PACKET) Cut(Edge.Unknown);
        }

        bool ctrl = Down(VK_CONTROL), alt = Down(VK_MENU), win = Down(VK_LWIN) || Down(VK_RWIN), shift = Down(VK_SHIFT);
        var free = !ctrl && !alt && !win;   // con una de esas apretada no se manda nada
        _typedIn = window;

        if (moves)
        {
            // MS: 2026-12-24: en Excel, Tab confirma la celda igual que Enter.
            if (vk == VK_TAB && typing.Completes && free && _dead == 0 && _over != window && typing.Enter().Edit is { } edit) Put(edit, spot, k, start);
            _typedIn = 0;
            Cut(Edge.Unknown);
            Look();
            return typed;
        }
        switch (vk)
        {
            case VK_INSERT:
                if (free && !shift) _over = _over == window ? 0 : window;
                Cut(Edge.Unknown);
                return typed;

            case VK_BACK:
                if (ctrl && !alt && !win) { typing.Straighten(); Cut(Edge.Boundary); }   // MS: 2026-12-23: Ctrl+Retroceso también la endereza
                else if (!free || _dead != 0) Cut(Edge.Unknown);
                else
                {
                    var back = typing.Backspace(was);
                    if (back.Edit is { } undo) return new(true, Swallow: Put(undo, spot, k, start));
                    if (spot.Autocompletes && !typing.Formula) typing.Forget(Edge.Unknown);   // el primero saca solo lo que el programa completó
                }
                return typed;

            case VK_RETURN:
                if (!free || _dead != 0) Cut(Edge.Unknown);
                else if (shift && !spot.Sheet) return Type('\n', true);   // en una planilla confirma y sube una celda
                else
                {
                    _typedIn = 0;
                    var opens = typing.Text == "";
                    // MS: 2026-12-23: en una planilla, Enter acepta lo que completó sola (pago de telefo + nia), y corregir lo saca. MS: 2026-12-24: en Excel se puede ver.
                    if ((spot.Autocompletes && !typing.Completes) || _over == window) typing.Forget(Edge.Start);
                    else if (typing.Enter().Edit is { } last) Put(last, spot, k, start, Edge.Start);
                    // MS: 2026-12-23: en Google Sheets, Enter abre la celda elegida con lo que ya tiene. Si se escribió algo, la confirma y pasa a otra: mirar
                    // ahí confunde la primera letra de la que sigue con algo que ya estaba.
                    if (opens && spot.Sheet && spot.Exe != "excel.exe") Look();
                }
                return typed;

            case VK_PACKET:
                var sent = (char)k->Scan;
                if (free && _dead == 0 && !char.IsControl(sent)) return Type(sent, true);
                Cut(Edge.Unknown);
                return typed;
        }

        var altGr = ctrl && alt && !win;
        if (!free && !altGr)
        {
            // MS: 2026-12-23: Alt derecho + letra puede ser una tilde que pone un script de AutoHotkey: se espera a ver qué viene.
            if (alt && !ctrl && !win && Down(VK_RMENU)) { _altLetter = true; return default; }
            // MS: 2026-12-23: guardar, copiar o negrita no escriben nada en una celda vacía. Pegar, deshacer, rehacer y los que no son una letra pueden dejar una fórmula.
            var harmless = ctrl && !alt && !win && vk is >= 'A' and <= 'Z' and not ('V' or 'Y' or 'Z');
            Cut(harmless && typing.Fresh ? Edge.Start : Edge.Unknown);
            return typed;
        }

        var n = Translate(vk, k->Scan, window, shift, altGr, out var c);
        if (n < 0 && _dead == 0) { _dead = c; return typed; }
        if (n != 1 || char.IsControl(c)) { Cut(Edge.Unknown); return typed; }
        if (_dead == 0) return Type(c, !altGr);

        // MS: 2026-12-23: con una tecla muerta esperando no se manda nada: el programa la juntaría con lo nuestro.
        var dead = _dead;
        _dead = '\0';
        if (c == ' ') return Type(dead, false);
        if (Compose(dead, c) is { } one) return Type(one, false);
        Cut(Edge.Unknown);
        return typed;

        Act Type(char letter, bool can)
        {
            if (char.IsLetterOrDigit(letter)) return new(true, letter);
            // MS: 2026-12-23: en una caja con lista que está llena, la letra que suelta lo completado no entra y su Retroceso borra una de verdad (mas quedaba ás).
            if (typing.Char(letter, can && _over != window && !spot.List).Edit is { } edit) Put(edit, spot, k, start);
            return typed;
        }
    }

    // Esperar al hilo del campo, entre todo lo de una misma tecla no más de SeeMs: a que muestre shot o, sin shot, a que se sepa cuál es.
    // No cuenta para apartarse: depende de otros y ya tiene límite.
    bool Wait(Shot? shot)
    {
        var began = Stopwatch.GetTimestamp();
        // MS: 2026-12-24: con una mantenida, muchas esperas que no vencen también se suman, y al soltarla seguía borrando. Windows no dice cuánto viene atrasada: le pone la hora recién al atenderla.
        var left = began < _again ? 0 : Math.Max(0, (_repeats ? HeldMs : SeeMs) - (int)_waitMs);
        try { return shot == null ? Settled(left) : Check(shot, left) && ReferenceEquals(Now(), _spot); }   // y que mientras tanto no haya pasado a ser otro
        finally
        {
            var ms = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            _waitMs += ms;
            // MS: 2026-12-23: venció. Con una tecla mantenida llegan 30 por segundo: esperando en cada una, el teclado se atrasa cada vez más.
            if (left > 0 && ms >= left - 1) _again = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
        }
    }

    void Cut(Edge edge)
    {
        typing.Forget(edge);
        if (_dead != 0) _dead = LostDead;
        _altLetter = false;
    }

    // Modificadores, bloqueos, volumen y las que AutoHotkey usa de relleno: solas no cambian el texto.
    static bool Silent(uint vk) => vk is (>= 0x10 and <= 0x12) or 0x14 or 0x5B or 0x5C or 0x90 or 0x91
        or (>= 0xA0 and <= 0xA5) or (>= 0xAD and <= 0xB3) or 0xE8 or 0xFF;
    static bool IsAltOrWin(uint vk) => vk is VK_LWIN or VK_RWIN or VK_LMENU or VK_RMENU;

    // Solo las que combinan igual en todas las distribuciones: con las otras (´ + m) no se sabe si entra una letra o dos.
    static char? Compose(char dead, char c)
    {
        var (mark, letters) = dead switch
        {
            '´' or '\'' => ('\u0301', "aeiou"), '`' => ('\u0300', "aeiou"), '^' or 'ˆ' => ('\u0302', "aeiou"),
            '¨' or '"' => ('\u0308', "aeiou"), '~' or '˜' => ('\u0303', "nao"), _ => ('\0', ""),
        };
        return letters.Contains(char.ToLowerInvariant(c)) ? new string([c, mark]).Normalize(NormalizationForm.FormC)[0] : null;
    }

    // ---- Mandar ----

    // Manda la corrección ahora, antes de la tecla. Si no se puede, olvida: el recuerdo ya la daba por hecha.
    bool Put(Edit edit, Spot spot, KBDLLHOOKSTRUCT* k, long start, Edge after = Edge.Unknown)
    {
        // MS: 2026-12-23: si se tardó, Windows pudo entregar la tecla sin esperarnos y la corrección caería después de ella.
        var late = Stopwatch.GetElapsedTime(start).TotalMilliseconds > LateMs || (k->Time != 0 && (int)((uint)Environment.TickCount - k->Time) > LateMs);
        if (late || Foreground() != spot.Window)
        {
            typing.Forget(after);
            return false;
        }
        bool some, all;
        _sending = true;
        try
        {
            var (box, kind) = Focused(spot.Window);
            if (kind == "RichEditD2DPT") (some, all) = Swap(box, edit, spot.Window, start);
            else if (spot.Exe == "notepad.exe" && kind != "Edit") some = all = false;   // la caja Buscar del nuevo, o no se supo: ahí tampoco van teclas
            else (some, all) = Press(edit, spot.Autocompletes, start);
        }
        finally { _sending = false; }

        if (_held.Count > 0)
        {
            _replaying = true;
            try { Send(CollectionsMarshal.AsSpan(_held)); }
            finally { _replaying = false; _held.Clear(); }
            typing.Forget(Edge.Unknown);
        }
        else if (!all || Stopwatch.GetElapsedTime(start).TotalMilliseconds > DoneMs) typing.Forget(after);   // no entró todo, o tardó tanto que la tecla pudo colarse

        if (Log.On)
        {
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Later(() => Log.Line(string.Create(CultureInfo.InvariantCulture, $"{(all ? "edicion" : "sin hacer")} salto={edit.Skip} borra={edit.Back} escribe={edit.Insert.Length} ms={ms:0.00}")));
        }
        return some;
    }

    // Some: quedó hecho. All: entraron todas las teclas.
    (bool Some, bool All) Press(Edit edit, bool autocompletes, long start)
    {
        bool left = Down(VK_LSHIFT), right = Down(VK_RSHIFT);
        Build(_keys, edit, autocompletes, left, right, typing.Completes);
        var keys = CollectionsMarshal.AsSpan(_keys);
        var sent = 0;
        double best, last = double.MaxValue;
        var began = Stopwatch.GetTimestamp();
        try
        {
            // MS: 2026-12-23: ir lejos son cientos de teclas, y si no llegan a tiempo Windows entrega la original en el medio. Se va de a pocas letras y se
            // mide: si no alcanza, se vuelve con otras tantas y queda como estaba. Lo que falta se calcula con la más rápida de las dos últimas tandas: una demora suelta no
            // dice nada del resto, y si la PC se pone lenta se nota; pero si la primera fue muy lenta se vuelve enseguida, que seguir midiendo ya sería tardar demasiado.
            var far = edit.Skip > 0 ? edit.Skip : edit.Back;
            for (var n = Few; far > Probe && n <= far; n += Few)
            {
                var goal = (left ? 1 : 0) + (right ? 1 : 0) + (autocompletes ? 4 : 0) + 2 * n;
                int some = goal - sent;
                var at = Stopwatch.GetTimestamp();
                sent += Send(keys[sent..goal]);
                if (sent < goal) break;
                best = Math.Min(last, last = Stopwatch.GetElapsedTime(at).TotalMilliseconds / some);
                var ms = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                if ((n >= Probe || ms > (n == Few ? 30 : 10)) && Stopwatch.GetElapsedTime(start).TotalMilliseconds + best * (keys.Length - sent) > DoneMs)
                {
                    if (edit.Skip > 0) Send(keys[^goal..]);
                    else
                    {
                        Build(_keys, new(0, 0, edit.Before[^n..], ""), false, left, right);   // lo que se borró
                        Send(CollectionsMarshal.AsSpan(_keys));
                    }
                    return default;
                }
            }
            for (var i = 0; i < 2 && sent < keys.Length; i++) sent += Send(keys[sent..]);   // la segunda, para que no quede Shift suelto ni media palabra
            return (sent > 0, sent == keys.Length);
        }
        finally { _waitMs += Stopwatch.GetElapsedTime(began).TotalMilliseconds; }
    }

    // MS: 2026-12-23: el Bloc de notas nuevo saca varias teclas juntas de su cola, y la letra y el Shift los toma de la última: "¿Cómo va?" quedaba
    // "aaaaaaaa?". Ahí el mismo cambio se pide con mensajes de edición, que llegan al campo antes que la tecla frenada.
    // Some: se pidió. All: y contestó que lo hizo.
    (bool Some, bool All) Swap(nint box, Edit edit, nint window, long start)
    {
        // MS: 2026-12-23: si no está lo que recordamos, puede ser que le falte atender las últimas letras: se vuelve a mirar un rato y si no, no se toca.
        // Que esté no alcanza: si repitió una palabra, lo que ya estaba es igual a lo que falta atender. Mientras haya teclas en la cola, el cursor se mueve.
        var began = Stopwatch.GetTimestamp();   // y no la tecla: pudo haber esperado antes a que Field lo viera
        int end;
        do
        {
            if (Left(began, CheckMs) <= 0) return default;
            end = Caret(box, edit.Before.AsSpan(Math.Max(0, edit.Before.Length - Math.Max(MinCheck, edit.Skip + edit.Back))), began);
            Thread.SpinWait(20_000);   // menos de 1 ms; Sleep(1) son 15
        }
        while (end < 0 || Caret(box, default, began) != end);
        if (Left(began, CheckMs) <= 0 || Left(start, DoneMs) is not (> 0 and var left) || paused() || Foreground() != window) return default;

        var at = end - edit.Skip - edit.Back;
        if (!Select(box, at, at + edit.Back)) return default;
        bool done;
        fixed (char* p = edit.Insert) done = Ask(box, EM_REPLACESEL, 1, (nint)p, left, out _);
        // MS: 2026-12-23: si venció, puede que no lo haga o que lo haga tarde, y la tecla de la persona pisaría lo que quedó seleccionado. -1 lo suelta en
        // su final y sirve para los dos casos. Salteando se va al más lejano de los dos lugares: al final de la nota, que es donde se suele escribir, son el mismo.
        if (done || edit.Insert.Length > edit.Back) end += edit.Insert.Length - edit.Back;
        if (edit.Skip == 0) Select(box, -1, 0);
        else Select(box, end, end);
        return (true, done);

        static int Left(long since, int limit) => limit - (int)Stopwatch.GetElapsedTime(since).TotalMilliseconds;
    }

    // Dónde está el cursor, si justo antes está text; si no, si hay algo seleccionado o si no contestan a tiempo, -1. Lo leído no se guarda.
    // MS: 2026-12-23: el Bloc de notas también corrige solo (opcion pasa a opción). Mientras ocupe lo mismo, vale.
    int Caret(nint box, ReadOnlySpan<char> text, long start)
    {
        int from, to;
        if (!Get(EM_GETSEL, (nint)(&from), (nint)(&to), out _) || from != to) return -1;
        var row = stackalloc char[MaxRow];
        for (var at = to; !text.IsEmpty;)
        {
            *row = (char)MaxRow;   // EM_GETLINE se fija ahí cuánto entra
            // Con ajuste de línea, un párrafo son varios renglones.
            if (at == 0 || !Get(EM_LINEFROMCHAR, at - 1, 0, out var line) || !Get(EM_LINEINDEX, line, 0, out var first) || !Get(EM_GETLINE, line, (nint)row, out var got)) break;
            int n = at - (int)first, take = Math.Min(n, text.Length);
            if (n <= 0 || n > got) break;   // un renglón larguísimo: lo leído no llega al cursor
            var read = new Span<char>(row + n - take, take);
            read.Replace('\r', '\n');
            read.Replace('\v', '\n');
            if (!Shot.Alike(text[^take..], read)) break;
            text = text[..^take];
            at = (int)first;
        }
        new Span<char>(row, MaxRow).Clear();
        return text.IsEmpty ? to : -1;

        bool Get(uint message, nint w, nint l, out nint answer)
        {
            answer = 0;
            var left = CheckMs - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return left > 0 && Ask(box, message, w, l, left, out answer);
        }
    }

    // El control con el cursor y su clase, vacía si no se sabe.
    internal static (nint Box, string Class) RealFocused(nint window)
    {
        var info = new GUITHREADINFO { Size = sizeof(GUITHREADINFO) };
        var thread = GetWindowThreadProcessId(window, null);
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info)) return (0, "");   // con 0 contestaría por la ventana que esté adelante
        var name = stackalloc char[32];
        return (info.Focus, new(name, 0, GetClassName(info.Focus, name, 32)));
    }

    internal static void Build(List<INPUT> keys, Edit edit, bool autocompletes, bool leftShift, bool rightShift, bool closes = false)
    {
        keys.Clear();
        if (leftShift) Add(VK_LSHIFT, 0x2A, KEYEVENTF_KEYUP);
        if (rightShift) Add(VK_RSHIFT, 0x36, KEYEVENTF_KEYUP);
        if (autocompletes)
        {
            // MS: 2026-12-24: una letra que acá no se usa: ninguna sugerencia sigue con ella. Con un signo o un espacio raro, Excel da la palabra por terminada
            // y la corrige él con su lista antes que nosotros: aora quedaba ahhora.
            Tap(0, 'ŧ', KEYEVENTF_UNICODE);
            Tap(VK_BACK, 0x0E, 0);
        }
        for (var i = 0; i < edit.Skip; i++) Tap(VK_LEFT, 0x4B, KEYEVENTF_EXTENDEDKEY);
        for (var i = 0; i < edit.Back; i++) Tap(VK_BACK, 0x0E, 0);
        foreach (var c in edit.Insert) Tap(0, c, KEYEVENTF_UNICODE);
        for (var i = 0; i < edit.Skip; i++) Tap(VK_RIGHT, 0x4D, KEYEVENTF_EXTENDEDKEY);
        if (closes) Tap(VK_DELETE, 0x53, KEYEVENTF_EXTENDEDKEY);   // MS: 2026-12-24: lo corregido puede hacer que Excel complete otra cosa, y nadie llegaría a verla antes del Enter
        if (leftShift) Add(VK_LSHIFT, 0x2A, 0);
        if (rightShift) Add(VK_RSHIFT, 0x36, 0);

        void Tap(uint vk, uint scan, uint flags)
        {
            Add(vk, scan, flags);
            Add(vk, scan, flags | KEYEVENTF_KEYUP);
        }
        void Add(uint vk, uint scan, uint flags) =>
            keys.Add(new() { Type = 1, Vk = (ushort)vk, Scan = (ushort)scan, Flags = flags, ExtraInfo = Mark });
    }

    static INPUT Copy(KBDLLHOOKSTRUCT* k, bool down)
    {
        var letter = k->Vk == VK_PACKET;
        return new()
        {
            Type = 1, Vk = letter ? (ushort)0 : (ushort)k->Vk, Scan = (ushort)k->Scan, ExtraInfo = k->ExtraInfo,
            Flags = (down ? 0 : KEYEVENTF_KEYUP) | (letter ? KEYEVENTF_UNICODE : k->Flags & KEYEVENTF_EXTENDEDKEY),
        };
    }

    static int RealChar(uint vk, uint scan, nint window, bool shift, bool altGr, out char c)
    {
        var state = stackalloc byte[256];
        new Span<byte>(state, 256).Clear();
        if (shift) state[VK_SHIFT] = 0x80;
        if (altGr) state[VK_CONTROL] = state[VK_MENU] = 0x80;
        if ((GetKeyState(VK_CAPITAL) & 1) != 0) state[VK_CAPITAL] = 1;
        var text = stackalloc char[8];
        // 4: no altera el estado del teclado, que es del programa de adelante.
        var n = ToUnicodeEx(vk, scan, state, text, 8, 4, GetKeyboardLayout(GetWindowThreadProcessId(window, null)));
        c = n != 0 ? text[0] : '\0';
        return n;
    }

    // ---- Tiempos y freno ----

    void Measure(double ms)
    {
        _count++;
        _worst = Math.Max(_worst, ms);
        _times[(int)Math.Min(ms * 100, _times.Length - 1)]++;
        // MS: 2026-12-23: sin contar lo que esperó: mandar depende de los demás ganchos de la PC, y tiene su propio límite en Put.
        if (ms - _waitMs <= SlowMs || _exe == "") return;
        var now = Environment.TickCount64;
        if (_exe != _slowExe) (_slowExe, _slow1, _slow2) = (_exe, long.MinValue / 2, long.MinValue / 2);
        if (now - _slow1 < 60_000) Brake(_exe);
        (_slow1, _slow2) = (_slow2, now);
    }

    internal string Times()
    {
        return string.Create(CultureInfo.InvariantCulture, $"tiempos teclas={_count} p50={Of(0.5):0.00} p99={Of(0.99):0.00} max={_worst:0.00}");

        double Of(double part)
        {
            int left = (int)Math.Ceiling(_count * part), i = 0;
            while (i < _times.Length && (left -= _times[i]) > 0) i++;
            return i / 100.0;
        }
    }

    // Se aparta en ese programa: acá, en el momento; Field y la pantalla se enteran por otro hilo.
    void Brake(string exe)
    {
        if (exe == "" || exe == _braked) return;
        _braked = exe;
        Later(() => { Block(exe); Braked?.Invoke(exe); });
    }

    // ---- El hilo que mira de afuera ----

    // MS: 2026-12-23: cuenta vueltas y no horas: al volver de suspender el reloj salta y no es que el gancho se haya colgado.
    internal void Watch()
    {
        int entry = -1, same = 0, lost = 0;
        var hung = long.MinValue / 2;
        while (!_stop.WaitOne(100))
        {
            if (_inside && _entry == entry) same++;
            else (same, entry) = (0, _entry);
            if (same == HungLooks)
            {
                var exe = _exe;
                if (Unhook?.Invoke() != true) Kill();   // Windows saca los ganchos de un programa que termina
                // MS: 2026-12-23: una vez le pasa a cualquiera (la PC estaba trayendo memoria del disco); dos en diez minutos ya no.
                if (Environment.TickCount64 - hung < 600_000) Brake(exe);
                hung = Environment.TickCount64;
                Reinstall?.Invoke();   // lo atiende el propio hilo, si vuelve
            }
            if (same == DeadLooks)
            {
                // El teclado ya está libre desde los 300 ms: se puede avisar y dejar anotado antes de terminar.
                Errors.Log(new TimeoutException());
                Errors.Safe(() => Died?.Invoke());
                _stop.WaitOne(1000);
                Kill();
            }

            // En una ventana de administrador hay actividad que los ganchos nunca ven.
            lost = (int)(LastInput() - _seen) > 100 && Now().Why != Why.Elevated ? lost + 1 : 0;
            if (lost == LostLooks)
            {
                lost = 0;
                Reinstall?.Invoke();
            }
        }
    }

    // ---- Hilos y ganchos ----

    readonly ManualResetEvent _stop = new(false);
    internal readonly BlockingCollection<Action> _later = [];   // lo que no puede hacerse adentro del gancho
    readonly CountdownEvent _ready = new(2);
    readonly List<Thread> _threads = [];
    HookProc? _keyProc, _mouseProc;   // Windows guarda el puntero: que no los junte la basura
    uint _keyThread, _mouseThread;

    void Later(Action action) { try { _later.Add(action); } catch (InvalidOperationException) { } }   // ya se está cerrando
    void Fail(Exception e) => Later(() => Errors.Log(e));

    public void Start()
    {
        typing.Failed = Fail;
        Unhook ??= () => UnhookWindowsHookEx(Interlocked.Exchange(ref _keyHook, 0)) || Marshal.GetLastPInvokeError() == 1404;   // Windows ya lo había sacado
        Reinstall ??= () =>
        {
            _seen = (uint)Environment.TickCount;
            PostThreadMessage(_keyThread, WM_APP, 0, 0);
            PostThreadMessage(_mouseThread, WM_APP, 0, 0);
        };
        Warm();
        _keyProc = (code, message, data) => code < 0 ? CallNextHookEx(0, code, message, data) : Key(message, (KBDLLHOOKSTRUCT*)data);
        _mouseProc = (code, message, data) =>
        {
            if (code >= 0) Mouse(message);
            return CallNextHookEx(0, code, message, data);
        };
        Run("Corrector tareas", ThreadPriority.Normal, () => { foreach (var action in _later.GetConsumingEnumerable()) Errors.Safe(action); });
        Run("Corrector teclado", ThreadPriority.Highest, () => Hook(WH_KEYBOARD_LL, _keyProc, ref _keyHook, ref _keyThread));
        Run("Corrector mouse", ThreadPriority.Highest, () => Hook(WH_MOUSE_LL, _mouseProc, ref _mouseHook, ref _mouseThread));
        _ready.Wait(2000);
        if (_keyHook != 0 && _mouseHook != 0) Later(() => Log.Line(PauseKeyWorks ? "listo" : "listo, sin el atajo de pausar"));
        Run("Corrector vigía", ThreadPriority.AboveNormal, Watch);
        SystemEvents.SessionSwitch += Unlocked;
        SystemEvents.PowerModeChanged += Resumed;

        void Run(string name, ThreadPriority priority, Action body)
        {
            var thread = new Thread(() => body()) { Name = name, IsBackground = true, Priority = priority };
            _threads.Add(thread);
            thread.Start();
        }
    }

    void Unlocked(object sender, SessionSwitchEventArgs e) { if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock) Reinstall?.Invoke(); }
    void Resumed(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Reinstall?.Invoke(); }

    // El mismo hilo pone el gancho, lo atiende y lo repone.
    void Hook(int kind, HookProc proc, ref nint hook, ref uint thread)
    {
        MSG m;
        PeekMessage(&m, 0, 0, 0, 0);   // crea la cola: sin ella se perdería el aviso de terminar
        thread = GetCurrentThreadId();
        // MS: 2026-12-23: en este hilo y no en el de la pantalla, que puede quedar 20 segundos esperando a un Explorador colgado.
        if (kind == WH_MOUSE_LL) PauseKeyWorks = RegisterHotKey(0, 1, 0x4000 | 0x0008 | 0x0004, 'O');   // sin repetir, Windows, Mayús; la C ya la usa Windows 11
        Install(ref hook);
        if (kind == WH_KEYBOARD_LL) Fresh();
        _ready.Signal();
        while (GetMessage(&m, 0, 0, 0) > 0)
        {
            if (m.Message == WM_HOTKEY) Errors.Safe(() => PauseKey?.Invoke());
            if (m.Message != WM_APP) continue;
            UnhookWindowsHookEx(Interlocked.Exchange(ref hook, 0));
            Install(ref hook);
            if (kind == WH_KEYBOARD_LL) Fresh();
        }
        UnhookWindowsHookEx(Interlocked.Exchange(ref hook, 0));

        void Install(ref nint hook)
        {
            hook = SetWindowsHookEx(kind, proc, GetModuleHandle(null), 0);
            if (hook == 0) Fail(new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    // Mientras el gancho no estuvo se pudo escribir cualquier cosa.
    internal void Fresh()
    {
        Cut(Edge.Unknown);
        _typedIn = Foreground();
        Array.Clear(_down);
        _sent = _lone = 0;
    }

    // Corre en su propio hilo: no toca el recuerdo, solo cuenta para que el teclado sepa que hay que olvidar.
    internal void Mouse(nuint message)
    {
        _seen = (uint)Environment.TickCount;
        _moves++;
        var click = message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN;
        if (!click && message is not (WM_MOUSEWHEEL or WM_MOUSEHWHEEL)) return;
        if (click) _clicks++;
        _mouse++;
        if (!click) return;
        try { Look(); } catch (Exception e) { Fail(e); }
    }

    // MS: 2026-12-23: deja compilado lo que corre con cada tecla: que la primera no espere.
    internal static void Warm()
    {
        foreach (var type in new[] { typeof(Keyboard), typeof(Typing) })
            foreach (var m in type.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                RuntimeHelpers.PrepareMethod(m.MethodHandle);
    }

    public void Dispose()
    {
        if (_stop.WaitOne(0)) return;
        _stop.Set();
        if (_threads.Count > 0)
        {
            SystemEvents.SessionSwitch -= Unlocked;
            SystemEvents.PowerModeChanged -= Resumed;
            PostThreadMessage(_keyThread, WM_QUIT, 0, 0);
            PostThreadMessage(_mouseThread, WM_QUIT, 0, 0);
            foreach (var thread in _threads.Skip(1)) thread.Join(1000);
            Later(() => Log.Line(Times()));
        }
        _later.CompleteAdding();
        _threads.FirstOrDefault()?.Join(1000);
    }

    // ---- Windows ----

    internal const uint WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_APP = 0x8000, WM_QUIT = 0x12, WM_HOTKEY = 0x312,
        WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207, WM_MOUSEWHEEL = 0x20A, WM_XBUTTONDOWN = 0x20B, WM_MOUSEHWHEEL = 0x20E;
    internal const uint VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B,
        VK_PRIOR = 0x21, VK_LEFT = 0x25, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_INSERT = 0x2D, VK_DELETE = 0x2E, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_F2 = 0x71,
        VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_LMENU = 0xA4, VK_RMENU = 0xA5, VK_PACKET = 0xE7;
    internal const uint KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4, LLKHF_INJECTED = 0x10;
    internal const uint EM_GETSEL = 0xB0, EM_SETSEL = 0xB1, EM_LINEINDEX = 0xBB, EM_REPLACESEL = 0xC2, EM_GETLINE = 0xC4, EM_LINEFROMCHAR = 0xC9;
    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, VK_CAPITAL = 0x14;
    const uint SMTO_BLOCK = 1, SMTO_ABORTIFHUNG = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct KBDLLHOOKSTRUCT { public uint Vk, Scan, Flags, Time; public nuint ExtraInfo; }

    // La unión de Windows mide lo que su parte más grande (el mouse): 40 bytes en total.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct INPUT
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(16)] public uint Time;
        [FieldOffset(24)] public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint Size, Time; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public nint Window; public uint Message; public nuint W; public nint L; public uint Time; public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO { public int Size, Flags; public nint Active, Focus, Capture, Menu, MoveSize, Caret; public int X1, Y1, X2, Y2; }

    delegate nint HookProc(int code, nuint message, nint data);

    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookEx(int kind, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint window, int id, int modifiers, int key);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT* keys, int size);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, uint* process);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, char* name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint SendMessageTimeout(nint window, uint message, nint w, nint l, uint flags, uint ms, out nint answer);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SendNotifyMessage(nint window, uint message, nint w, nint l);
    [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] static extern int ToUnicodeEx(uint vk, uint scan, byte* state, char* text, int size, uint flags, nint layout);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out long point);
    [DllImport("user32.dll")] static extern int GetMessage(MSG* m, nint window, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PeekMessage(MSG* m, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint message, nuint w, nint l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
}
