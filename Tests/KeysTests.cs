using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static Corrector.Keyboard;

namespace Corrector;

static unsafe partial class SelfTest
{
    // ---- Un Windows de mentira: cadena de ganchos, estado de las teclas, un script de AutoHotkey para las tildes y un programa con un campo ----

    sealed class FakeWindows
    {
        const nuint AhkMark = 0xFFC3D44F;
        public const uint A = 'A', Space = ' ', Question = 0xBF, Comma = 0xBC, Dead = 0xDE;

        public readonly FakeField Field = new();
        public readonly Typing Typing;
        public readonly Keyboard Keys;
        public readonly bool[] Down = new bool[256];
        public readonly List<INPUT> Sent = [];
        public Spot Spot = new(1, "bloc.exe", "Bloc", Why.On, Edge.Start, false, false);
        public nint Front = 1;
        public bool Paused, Ahk, AhkFirst, Latin, AhkDuring;   // AhkDuring: su SendInput entra antes de que su gancho conteste
        public bool Reads = true;                              // el campo deja ver lo que tiene escrito
        public int Looks, SendAtMost = int.MaxValue;
        public char Intruder, IntruderInNext;    // letra de otro programa que cae en el medio
        public readonly List<string> Blocked = [];
        // El Bloc de notas nuevo: de una tanda de letras salen todas iguales a la última, pero atiende los mensajes de edición.
        public bool Notepad, Anyway;          // Anyway: lo que venció se hace igual, tarde
        public int Wrap = 1000, Behind;       // letras por renglón; cuántos mensajes contesta antes de atender las teclas que ya tiene
        public uint Expires;                  // el mensaje que no contesta a tiempo
        public string Focus = "Edit";         // la clase del control con el cursor, si no es el del Bloc de notas nuevo
        public int Edits;
        public Action? OnAsk;
        readonly Queue<Action> _waiting = [];
        (int From, int To)? _picked;
        bool _ralt;
        char _dead, _accent;
        Shot? _shot;

        public FakeWindows(Fix fix)
        {
            Typing = new(fix);
            Keys = new(Typing, null!, () => Paused)
            {
                Next = (message, k) => AhkFirst ? 0 : OtherHook(*k, message is WM_KEYDOWN or WM_SYSKEYDOWN) ? 1 : 0,
                Down = vk => vk switch
                {
                    0x10 => Down[0xA0] || Down[0xA1], 0x11 => Down[0xA2] || Down[0xA3], 0x12 => Down[0xA4] || Down[0xA5],
                    _ => Down[vk],
                },
                Foreground = () => Front, Now = () => Spot, Look = () => Looks++, Block = Blocked.Add, See = shot => _shot = shot, Settled = _ => true,
                Check = (shot, _) => { shot.Alone = 1; if (Reads) shot.Compare(Field.Before, false, 0); return (!Reads && !shot.Whole) || shot.Allows(Spot.Limited); },
                Translate = ToChar, Pointer = () => 0, LastInput = () => (uint)Environment.TickCount, Kill = () => { },
                Send = Send, Focused = _ => Notepad ? (9, "RichEditD2DPT") : (8, Focus), Ask = Ask, Select = Select,
            };
        }

        int Send(ReadOnlySpan<INPUT> keys)
        {
            var n = Math.Min(keys.Length, SendAtMost);
            ushort last = 0;
            foreach (var k in keys) if ((k.Flags & KEYEVENTF_UNICODE) != 0) last = k.Scan;
            for (var i = 0; i < n; i++)
            {
                if (keys[i].ExtraInfo == Mark) Sent.Add(keys[i]);
                if (i == n / 2 && Intruder != 0)
                {
                    var c = Intruder;
                    Intruder = '\0';
                    Packet(c);
                }
                Inject(Notepad && (keys[i].Flags & KEYEVENTF_UNICODE) != 0 ? keys[i] with { Scan = last } : keys[i]);
            }
            return n;
        }

        bool Ask(nint box, uint message, nint w, nint l, int ms, out nint answer)
        {
            Check(box == 9 && ms > 0 && ms <= (message == EM_REPLACESEL ? 160 : 30), $"{message:X} espera {ms} ms");
            OnAsk?.Invoke();
            if (Behind > 0 && --Behind == 0) CatchUp();
            answer = 0;
            if (message == Expires && !Anyway) return false;
            var (from, to) = _picked ?? (Field.Cursor, Field.Cursor);
            var rows = new List<int> { 0 };   // dónde empieza cada renglón
            for (var i = 0; i < Field.Text.Length; i++) if (Field.Text[i] == '\n' || i + 1 - rows[^1] == Wrap) rows.Add(i + 1);
            switch (message)
            {
                case EM_GETSEL: (*(int*)w, *(int*)l) = (from, to); break;
                case EM_LINEFROMCHAR: answer = rows.FindLastIndex(r => r <= w); break;
                case EM_LINEINDEX: answer = rows[(int)w]; break;
                case EM_GETLINE:
                    var row = Field.Text.ToString()[rows[(int)w]..(w + 1 < rows.Count ? rows[(int)w + 1] : Field.Text.Length)].Replace('\n', '\r');
                    answer = Math.Min(row.Length, *(ushort*)l);
                    row.AsSpan(0, (int)answer).CopyTo(new((char*)l, (int)answer));
                    break;
                case EM_REPLACESEL:
                    Field.Text.Remove(from, to - from).Insert(from, new string((char*)l));
                    (Field.Cursor, _picked) = (from + new string((char*)l).Length, null);
                    Edits++;
                    break;
            }
            return message != Expires;
        }

        bool Select(nint box, int from, int to)
        {
            if (from == -1) from = to = _picked?.To ?? Field.Cursor;
            to = Math.Min(to, Field.Text.Length);   // más allá del final es el final
            (Field.Cursor, _picked) = (to, from < to ? (from, to) : null);
            return true;
        }

        public void CatchUp() { Behind = 0; while (_waiting.TryDequeue(out var key)) key(); }

        void Inject(INPUT k) => Event((k.Flags & KEYEVENTF_UNICODE) != 0 ? VK_PACKET : k.Vk, (k.Flags & KEYEVENTF_KEYUP) == 0, k.Scan, LLKHF_INJECTED, k.ExtraInfo);

        public void Packet(char c, nuint extra = 7) { Event(VK_PACKET, true, c, LLKHF_INJECTED, extra); Event(VK_PACKET, false, c, LLKHF_INJECTED, extra); }

        // Una tecla recorre los ganchos y, si nadie se la queda, llega al programa. Devuelve si llegó.
        public bool Event(uint vk, bool down, uint scan = 0, uint flags = 0, nuint extra = 0, uint? time = null)
        {
            var k = new KBDLLHOOKSTRUCT { Vk = vk, Scan = scan, Flags = flags, ExtraInfo = extra, Time = time ?? (uint)Environment.TickCount };
            var eaten = (AhkFirst && OtherHook(k, down)) || Keys.Key(down ? WM_KEYDOWN : WM_KEYUP, &k) != 0;
            if (!eaten)
            {
                Down[vk] = down;
                if (down) Deliver(vk, (char)scan, extra == Mark);
            }
            if (_accent != 0) SendAccent();
            if (Reads) _shot?.Compare(Field.Before, true);
            _shot = null;
            return !eaten;
        }

        // El script de tildes: se queda con Alt derecho y con sus letras, y después manda la tilde.
        bool OtherHook(KBDLLHOOKSTRUCT k, bool down)
        {
            if (IntruderInNext != 0 && down && k.ExtraInfo == 0)
            {
                var c = IntruderInNext;
                IntruderInNext = '\0';
                Packet(c);
            }
            if (!Ahk || (k.Flags & LLKHF_INJECTED) != 0) return false;
            if (k.Vk == VK_RMENU) { _ralt = down; return true; }
            var at = "AEIOUN".IndexOf((char)k.Vk);
            if (!_ralt || at < 0) return false;
            if (down) _accent = "áéíóúñ"[at];
            if (AhkDuring && down) SendAccent();
            return true;
        }

        void SendAccent()
        {
            var c = _accent;
            _accent = '\0';
            // A veces rodeada de Alt y Ctrl.
            Event(0xA4, false, 0, LLKHF_INJECTED, AhkMark);
            Event(0xA2, true, 0, LLKHF_INJECTED, AhkMark);
            Event(0xA2, false, 0, LLKHF_INJECTED, AhkMark);
            Packet(c, AhkMark);
        }

        int ToChar(uint vk, uint scan, nint window, bool shift, bool altGr, out char c)
        {
            c = altGr ? vk switch { 'Q' => '@', 'E' => 'é', _ => '\0' }
                : vk switch
                {
                    >= 'A' and <= 'Z' => (char)(shift ? vk : vk + 32),
                    >= '0' and <= '9' or ' ' => (char)vk,
                    Comma => ',', Question => shift ? '?' : '/', 0xBE => '.', 0xBA => shift ? ':' : ';',
                    Dead => Latin ? '´' : '\'',
                    _ => '\0',
                };
            return c == 0 ? 0 : Latin && vk == Dead ? -1 : 1;
        }

        void Deliver(uint vk, char scan, bool ours)
        {
            bool shift = Down[0xA0] || Down[0xA1], ctrl = Down[0xA2] || Down[0xA3], alt = Down[0xA4] || Down[0xA5];
            if (ours && vk is not (0xA0 or 0xA1)) Check(!shift && !ctrl && !alt && _dead == 0, "mandó con Shift, Ctrl, Alt o una tecla muerta esperando");
            if (vk is >= 0xA0 and <= 0xA5 or VK_LWIN) return;
            if (Behind > 0) { _waiting.Enqueue(() => Deliver(vk, scan, ours)); return; }
            if (_picked is var (from, to))   // la tecla pisa lo seleccionado
            {
                Field.Text.Remove(from, to - from);
                (Field.Cursor, _picked) = (from, null);
                if (vk == VK_BACK) return;
            }
            if (vk == VK_PACKET) { Field.Type(scan); return; }
            if (vk == VK_BACK && !ctrl && !alt) { Field.Back(); return; }
            if (vk == VK_LEFT) { Field.Move(-1); return; }
            if (vk == VK_RIGHT) { Field.Move(1); return; }
            if (vk == VK_RETURN) { Field.Type('\n'); return; }
            if (vk == VK_TAB) { Field.Type('\t'); return; }
            if (ctrl != alt || Down[VK_LWIN]) return;
            var n = ToChar(vk, 0, 0, shift, ctrl && alt, out var c);
            if (n < 0) { _dead = c; return; }
            if (n == 0) return;
            if (_dead == 0) { Field.Type(c); return; }
            var at = "aeiou".IndexOf(c);
            if (at >= 0) Field.Type("áéíóú"[at]);
            else { Field.Type(_dead); if (c != ' ') Field.Type(c); }
            _dead = '\0';
        }

        public void Tap(uint vk, uint with = 0, uint with2 = 0)
        {
            if (with != 0) Event(with, true);
            if (with2 != 0) Event(with2, true);
            Event(vk, true);
            Event(vk, false);
            if (with2 != 0) Event(with2, false);
            if (with != 0) Event(with, false);
        }

        public void Write(string text)
        {
            foreach (var c in text)
                switch (c)
                {
                    case '?': Tap(Question, VK_LSHIFT); break;
                    case ',': Tap(Comma); break;
                    case '.': Tap(0xBE); break;
                    case '\n': Tap(VK_RETURN); break;
                    case >= 'A' and <= 'Z': Tap(c, VK_RSHIFT); break;
                    default: Tap(char.ToUpperInvariant(c)); break;
                }
        }

        public void Accent(char letter, uint with = 0) { Event(VK_RMENU, true); Tap(char.ToUpperInvariant(letter), with); Event(VK_RMENU, false); }
        public void Drain() { while (Keys._later.TryTake(out var action)) action(); }
        public string Text => Field.Text.ToString();
    }

    // ---- Lo que se manda ----

    static void T_Keys_arreglo()
    {
        Check(sizeof(INPUT) == 40, "tamaño de INPUT");
        var keys = new List<INPUT>();
        Build(keys, new(2, 1, "é¿", ""), true, true, true);
        string One(INPUT k) => ((k.Flags & 4) != 0 ? $"'{(int)k.Scan:X4}" : $"{k.Vk:X2}/{k.Scan:X2}{((k.Flags & 1) != 0 ? "e" : "")}") + ((k.Flags & 2) != 0 ? "-" : "+");
        Equal("A0/2A- A1/36- '0167+ '0167- 08/0E+ 08/0E- 25/4Be+ 25/4Be- 25/4Be+ 25/4Be- 08/0E+ 08/0E- '00E9+ '00E9- '00BF+ '00BF- 27/4De+ 27/4De- 27/4De+ 27/4De- A0/2A+ A1/36+",
            string.Join(" ", keys.Select(One)), "orden");
        Check(keys.All(k => k.Type == 1 && k.ExtraInfo == Mark && k.Time == 0), "marca");
        Build(keys, new(0, 1, "a", ""), false, false, false);
        Equal("08/0E+ 08/0E- '0061+ '0061-", string.Join(" ", keys.Select(One)), "sin nada de más");
    }

    static void T_Keys_corrige_antes_de_la_tecla()
    {
        var w = new FakeWindows(FakeAccents);
        w.Write("mas pan");
        Equal("más pan", w.Text, "espacio");
        w = new(FakeOpening);
        w.Write("Como va?");
        Equal("¿Como va?", w.Text, "con Shift apretado");
        Check(!w.Down[VK_LSHIFT] && w.Sent[0] is { Vk: 0xA0, Flags: 2 } && w.Sent[^1] is { Vk: 0xA0, Flags: 0 }, "soltó y repuso Shift");
        w = new(FakeAccents);
        w.Write("mas\nhola");
        Equal("más\nhola", w.Text, "un solo Enter, detrás de la corrección");
        Equal("hola", w.Typing.Text, "mensaje nuevo");
        w = new(FakeAccents);
        w.Write("mas"); w.Tap(VK_RETURN, VK_LSHIFT);
        Equal("más\n", w.Typing.Text, "Shift + Enter es un renglón del mismo mensaje");
        w.Write("mas "); w.Tap(VK_BACK);
        Equal("más\nmas ", w.Text, "deshacer");
        Check(w.Event(VK_BACK, true) && w.Text == "más\nmas", "el segundo Retroceso borra");
    }

    static void T_Keys_atajos_y_flechas()
    {
        Edge? edge = null;
        var w = new FakeWindows((s, _, e, _) => { edge = e; return s; });
        void Forgets(string what, Edge expected, int looks, Action act)
        {
            w.Write("hola");
            Check(w.Typing.Text.EndsWith("hola"), what + ": no estaba recordando");
            var before = w.Looks;
            act();
            Equal("", w.Typing.Text, what);
            Equal(looks, w.Looks - before, what + ": volver a mirar el campo");
            w.Write("a ");
            Equal(expected, edge!.Value, what + ": borde");
        }
        Forgets("Ctrl + V", Edge.Unknown, 0, () => w.Tap('V', 0xA2));
        Forgets("Ctrl + Retroceso", Edge.Boundary, 0, () => w.Tap(VK_BACK, 0xA2));
        Forgets("Alt + F", Edge.Unknown, 0, () => w.Tap('F', VK_LMENU));
        Forgets("Win + V", Edge.Unknown, 0, () => w.Tap('V', VK_LWIN));
        Forgets("Alt solo", Edge.Unknown, 0, () => { w.Event(VK_LMENU, true); w.Event(VK_LMENU, false); });
        Forgets("Ctrl + Alt + letra sin carácter", Edge.Unknown, 0, () => w.Tap('X', 0xA2, VK_RMENU));
        Forgets("flecha", Edge.Unknown, 1, () => w.Tap(VK_LEFT));
        Forgets("Esc", Edge.Unknown, 1, () => w.Tap(VK_ESCAPE));
        Forgets("Inicio", Edge.Unknown, 1, () => w.Tap(0x24));
        Forgets("F5", Edge.Unknown, 0, () => w.Tap(0x74));
        Forgets("clic", Edge.Unknown, 1, () => { w.Keys.Mouse(WM_LBUTTONDOWN); w.Tap(VK_BACK); });
        Forgets("rueda", Edge.Unknown, 0, () => { w.Keys.Mouse(WM_MOUSEWHEEL); w.Tap(VK_BACK); });
        Forgets("Tab", Edge.Unknown, 1, () => w.Tap(VK_TAB));
        Forgets("una tecla que no vimos bajar", Edge.Unknown, 0, () => w.Event('S', false));
        Forgets("una que no llegó", Edge.Unknown, 0, () => { w.Event('S', true); w.Down['S'] = false; w.Event(VK_LSHIFT, true); w.Event(VK_LSHIFT, false); w.Event('S', false); });
        w.Write("hola"); w.Tap(0x14); w.Tap(VK_LSHIFT); w.Tap(0xAF); w.Tap(0xA2);
        Check(w.Typing.Text.EndsWith("hola"), "Bloq Mayús, Shift, Ctrl solo y volumen no olvidan");
        // Con Ctrl apretado no se manda.
        w = new(FakeAccents);
        w.Write("mas"); w.Tap(' ', 0xA2);
        Equal(0, w.Sent.Count, "Ctrl + espacio");
    }

    static void T_Keys_altgr_y_muertas()
    {
        var w = new FakeWindows(FakeAccents) { Latin = true };
        w.Write("caf"); w.Tap('E', 0xA2, VK_RMENU);
        Equal("café", w.Typing.Text, "AltGr + letra es una letra");
        w.Write(" mas"); w.Tap('Q', 0xA2, VK_RMENU);
        Equal("café mas@", w.Typing.Text, "AltGr + signo se recuerda y no corrige");
        Equal(0, w.Sent.Count, "no mandó con AltGr apretado");

        w = new(FakeAccents) { Latin = true };
        w.Write("est"); w.Tap(FakeWindows.Dead); w.Tap('A');
        Equal("está", w.Typing.Text, "´ + a");
        w.Write(" mas"); w.Tap(FakeWindows.Dead); w.Tap(' ');
        Equal("está mas´", w.Text, "´ + espacio: no se corrige con la muerta esperando");
        Equal(w.Text, w.Typing.Text, "y se recuerda");
        w.Tap(FakeWindows.Dead); w.Tap('M');
        Equal("", w.Typing.Text, "´ + m: no se sabe si son una o dos");
        w.Write("hola"); w.Tap(FakeWindows.Dead); w.Tap(VK_BACK);
        Equal("", w.Typing.Text, "muerta y Retroceso: no se sabe");
        w.Tap('A'); w.Tap('B');
        Equal("b", w.Typing.Text, "la que sigue pudo combinarse");
        Equal(0, w.Sent.Count, "no mandó nada");
    }

    static void T_Keys_acentos_ahk()
    {
        foreach (var first in new[] { false, true })
            foreach (var during in new[] { false, true })
            {
                var w = new FakeWindows(FakeAccents) { Ahk = true, AhkFirst = first, AhkDuring = during };
                w.Write("mas est"); w.Accent('a'); w.Write(" m"); w.Accent('a'); w.Write("s mas ");
                Equal("más está más más ", w.Text, $"campo, primero={first} durante={during}");
                Equal(w.Text, w.Typing.Text, $"recuerdo, primero={first} durante={during}");
                w.Tap(VK_BACK);
                Equal("más está más mas ", w.Text, "deshacer");
                // Cambia de lugar con Alt apretado: no vemos soltarlo.
                w.Event(VK_RMENU, true); w.Event('O', true); w.AhkFirst = !first; w.Event('O', false); w.Event(VK_RMENU, false);
                w.Write(" mas ");
                Equal("más está más mas ó más ", w.Text, "cambió el orden en el medio");
                Check(w.Text.EndsWith(w.Typing.Text), "recuerdo después del cambio");
            }
        // Si el Alt sí llega: una tilde después no corta la palabra; otra tecla sí.
        var alt = new FakeWindows(FakeAccents);
        alt.Write("est"); alt.Event(VK_RMENU, true); alt.Event('A', true); alt.Event(VK_RMENU, false); alt.Packet('á');
        Equal("está", alt.Typing.Text, "Alt + a y después la tilde");
        alt.Tap('F', VK_RMENU); alt.Write("s");
        Equal("s", alt.Typing.Text, "Alt + F y otra letra: era un atajo");
    }

    static void T_Keys_otro_programa_en_el_medio()
    {
        var w = new FakeWindows(FakeAccents);
        w.Write("mas"); w.Intruder = 'z'; w.Write(" ");
        Equal("mász ", w.Text, "la ajena espera a que termine la corrección");
        Equal("", w.Typing.Text, "y se olvida");
        w = new(FakeAccents);
        w.Write("hola"); w.IntruderInNext = 'z'; w.Write("b");
        Equal("holazb", w.Text, "durante el gancho siguiente");
        Equal(w.Text, w.Typing.Text, "en el mismo orden");
        w.IntruderInNext = 'z'; w.Write(" ");
        Equal("holazbz ", w.Text, "con un espacio");
        Equal("", w.Typing.Text, "olvida");
    }

    // ---- El Bloc de notas nuevo ----

    static void T_Keys_bloc_sin_teclas()
    {
        foreach (var wrap in new[] { 1000, 7 })   // con ajuste de línea, lo recordado ocupa varios renglones
        {
            var w = new FakeWindows(FakeAccents) { Notepad = true, Wrap = wrap };
            w.Write("mas pan como ");
            Equal("más pan cómo ", w.Text, "espacio");
            w.Tap(VK_BACK);
            Equal("más pan como ", w.Text, "deshacer");
            w.Write("mas"); w.Tap(VK_RETURN, VK_LSHIFT); w.Write("mas\nmas,");
            Equal("más pan como más\nmás\nmás,", w.Text, "Shift + Enter y Enter");
            w.Field.Cursor = 3; w.Keys.Mouse(WM_LBUTTONDOWN);
            w.Write(" mas ");
            Equal("más más  pan como más\nmás\nmás,", w.Text, "en el medio");
            Equal(8, w.Field.Cursor, "el cursor detrás de la tecla");

            var q = new FakeWindows(FakeOpening) { Notepad = true, Wrap = wrap };
            q.Write("Hola. Como va todo por la oficina?");
            Equal("Hola. ¿Como va todo por la oficina?", q.Text, "salteando, con Shift apretado");
            q.Tap(VK_BACK);
            Equal("Hola. Como va todo por la oficina?", q.Text, "deshacer salteando");
            q.Write(" va?");
            Equal("Hola. Como va todo por la oficina? ¿va?", q.Text, "el cursor volvió al final");
            Equal(0, w.Sent.Count + q.Sent.Count, "sin una sola tecla");
        }
    }

    static void T_Keys_bloc_atrasado_o_distinto()
    {
        // Todavía no atendió las últimas letras: se espera a que estén.
        // MS: 2026-12-23: con la PC muy ocupada puede no llegar a tiempo, y no tocar también está bien: alcanza con que llegue una de cinco veces.
        static FakeWindows Soon(string want, Func<FakeWindows> run)
        {
            var w = run();
            for (var i = 0; i < 4 && w.Text != want; i++) w = run();
            return w;
        }
        var w = Soon("más ", () =>
        {
            var w = new FakeWindows(FakeAccents) { Notepad = true, Behind = 9 };
            w.Write("mas ");
            return w;
        });
        Equal("más ", w.Text, "se puso al día"); Equal("más ", w.Typing.Text, "recuerdo");
        // La misma palabra dos veces: lo que ya estaba es igual a lo que falta atender.
        for (var behind = 1; behind < 6; behind++)
        {
            var late = behind;
            w = Soon("hola mas más ", () =>
            {
                var w = new FakeWindows(FakeAccents) { Notepad = true, Behind = late, Spot = new(1, "bloc.exe", "Bloc", Why.On, Edge.Unknown, false, false) };
                w.Field.Text.Append("hola mas"); w.Field.Cursor = 8;
                w.Write(" mas ");
                return w;
            });
            Equal("hola mas más ", w.Text, $"repetida, atrasado {behind}");
        }
        // No llega a tiempo, o cambió el texto solo: no se toca.
        w = new(FakeAccents) { Notepad = true, Behind = int.MaxValue };
        w.Write("mas "); w.CatchUp();
        Equal("mas ", w.Text, "atrasado de más"); Equal("", w.Typing.Text, "olvida");
        var fastest = double.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            w = new(FakeAccents) { Notepad = true };
            w.Write("hola mas"); w.Field.Text[0] = 'c';
            var start = Stopwatch.GetTimestamp();
            w.Write(" ");
            fastest = Math.Min(fastest, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Equal("cola mas ", w.Text, "una letra distinta alcanza"); Equal("", w.Typing.Text, "olvida");
        }
        Check(fastest is > 25 and < 45, $"insistió {fastest:0} ms: tiene que ser menos que el freno");
        w.Write("y mas ");
        Equal("cola mas y más ", w.Text, "lo que sigue se corrige");
        // Contestó bien, pero cuando ya no quedaba tiempo.
        var asked = 0;
        w = new(FakeAccents) { Notepad = true, OnAsk = () => { if (++asked == 5) Thread.Sleep(35); } };
        w.Write("mas ");
        Equal("mas ", w.Text, "contestó tarde"); Equal("", w.Typing.Text, "olvida");
        // Con algo seleccionado la tecla lo va a pisar.
        w = new(FakeAccents) { Notepad = true };
        w.Write("mas"); w.Keys.Select(9, 0, 3); w.Write(" ");
        Equal(" ", w.Text, "seleccionado");
        // Un renglón que no entra en lo que se lee.
        w = new(FakeAccents) { Notepad = true, Wrap = int.MaxValue };
        w.Field.Text.Append('a', 5000); w.Field.Cursor = 5000;
        w.Write(" mas ");
        Check(w.Text.EndsWith("a mas "), "renglón larguísimo");
    }

    static void T_Keys_bloc_colgado()
    {
        foreach (var message in new[] { EM_GETSEL, EM_LINEFROMCHAR, EM_LINEINDEX, EM_GETLINE, EM_REPLACESEL })
            foreach (var late in new[] { false, true })
            {
                var done = late && message == EM_REPLACESEL;   // venció cuando ya lo estaba haciendo
                var w = new FakeWindows(FakeAccents) { Notepad = true, Expires = message, Anyway = late };
                w.Write("hola mas b");
                Equal(done ? "hola más b" : "hola mas b", w.Text, $"{message:X} tarde={late}: la tecla pasa y no pisa nada");
                Equal("b", w.Typing.Text, "olvidó");
                w = new(FakeAccents) { Notepad = true };
                w.Write("mas "); w.Expires = message; w.Anyway = late; w.Tap(VK_BACK);
                Equal(done ? "mas " : message == EM_REPLACESEL ? "más " : "más", w.Text, $"{message:X} tarde={late}: borra solo si es seguro que no deshizo");
            }
        foreach (var late in new[] { false, true })
        {
            var q = new FakeWindows(FakeOpening) { Notepad = true, Expires = EM_REPLACESEL, Anyway = late };
            q.Write("como va todo por la oficina? si");
            Equal(late ? "¿como va todo por la oficina? si" : "como va todo por la oficina? si", q.Text, $"tarde={late}: salteando, el cursor vuelve al final");
            q = new(FakeOpening) { Notepad = true };
            q.Write("como va todo por la oficina?"); (q.Expires, q.Anyway) = (EM_REPLACESEL, late); q.Tap(VK_BACK); q.Write(" si");
            Equal(late ? "como va todo por la oficina? si" : "¿como va todo por la oficina? si", q.Text, $"tarde={late}: al deshacer también");
        }
    }

    static void T_Keys_bloc_otro_campo()
    {
        // En la caja Buscar, o si Windows no dice qué control tiene el cursor, no van teclas. El Bloc de notas viejo es un Edit común.
        foreach (var (focus, text) in new[] { ("Microsoft.UI.Content.DesktopChildSiteBridge", "mas "), ("", "mas "), ("Edit", "más ") })
        {
            var w = new FakeWindows(FakeAccents) { Focus = focus };
            w.Spot = w.Spot with { Exe = "notepad.exe" };
            w.Write("mas ");
            Equal(text, w.Text, $"'{focus}'"); Equal(focus == "Edit", w.Sent.Count > 0, $"'{focus}' teclas"); Equal(focus == "Edit" ? "más " : "", w.Typing.Text, $"'{focus}' recuerdo");
        }
    }

    static void T_Keys_bloc_pausa_y_ajenas()
    {
        foreach (var other in new[] { false, true })
        {
            var w = new FakeWindows(FakeAccents) { Notepad = true };
            w.Write("mas");
            w.OnAsk = () => { if (other) w.Front = 2; else w.Paused = true; };
            w.Write(" ");
            Equal("mas ", w.Text, other ? "otra ventana pasó adelante" : "pausa en el medio");
        }
        // Una letra de otro programa mientras tanto: espera, y entra antes que la tecla.
        var z = new FakeWindows(FakeAccents) { Notepad = true };
        z.Write("mas");
        z.OnAsk = () => { z.OnAsk = null; z.Packet('z'); };
        z.Write(" ");
        Equal("mász ", z.Text, "ajena en el medio"); Equal("", z.Typing.Text, "olvida");
    }

    static void T_Keys_pausa_y_campo()
    {
        Edge? edge = null;
        var w = new FakeWindows((s, key, e, f) => { edge = e; return FakeAccents(s, key, e, f); });
        void Same(string what) { w.Write("mas "); Equal("", w.Typing.Text, what + ": no recuerda"); Equal(0, w.Sent.Count, what + ": no manda"); }
        w.Write("mas"); w.Paused = true;
        Same("pausa");
        w.Paused = false;
        w.Write("mas ");
        Equal(Edge.Unknown, edge!.Value, "después de la pausa no se sabe qué hay antes");
        w.Sent.Clear();
        foreach (var why in Enum.GetValues<Why>().Where(y => y != Why.On)) { w.Spot = w.Spot with { Why = why }; Same(why.ToString()); }
        w.Spot = w.Spot with { Why = Why.On, Window = 2 };
        Same("la ventana de adelante es otra");

        // Al entrar a un campo nuevo manda lo que averiguó Field, salvo que ya se haya escrito sin saberlo.
        w.Front = 2;
        w.Spot = w.Spot with { Edge = Edge.Start };
        w.Write("a ");
        Equal(Edge.Start, edge!.Value, "otra ventana");
        w.Spot = w.Spot with { };
        w.Write("a ");
        Equal(Edge.Unknown, edge!.Value, "se escribió antes de la respuesta");
        w.Keys.Mouse(WM_LBUTTONDOWN);
        w.Spot = w.Spot with { Edge = Edge.Boundary };
        w.Write("a ");
        Equal(Edge.Boundary, edge!.Value, "clic y respuesta nueva");

        // Excel.
        w = new(FakeAccents) { Spot = w.Spot with { Autocompletes = true, NoArrows = true, Sheet = true, Edge = Edge.Start }, Front = 2 };
        w.Write("mas ");
        // MS: 2026-12-24: con un signo, aunque sea un espacio raro, Excel da la palabra por terminada y la corrige él antes que nosotros: hoy aora quedaba hoy ahhora.
        Check(w.Sent[0].Scan == 'ŧ' && char.IsLetter((char)w.Sent[0].Scan), "suelta lo que completó");
        w.Write("ho"); w.Tap(VK_BACK);
        Equal("", w.Typing.Text, "ahí un Retroceso no se sabe qué borra");
        Check(w.Typing.NoArrows, "sin flechas");
    }

    static void T_Keys_envio_fallido_y_tarde()
    {
        var w = new FakeWindows(FakeAccents);
        w.Write("mas"); w.SendAtMost = 0; w.Write(" ");
        Equal("mas ", w.Text, "Windows no dejó mandar"); Equal("", w.Typing.Text, "olvida");
        w = new(FakeOpening);
        w.Write("va"); w.SendAtMost = 3; w.Write("?");
        Check(!w.Down[VK_LSHIFT], "Shift no queda trabado");
        w = new(FakeAccents);
        w.Write("mas "); w.SendAtMost = 0;
        Check(w.Event(VK_BACK, true) && w.Text == "más", "si no se pudo deshacer, el Retroceso pasa");
        w = new(FakeAccents);
        w.Write("mas"); w.Event(' ', true, time: (uint)Environment.TickCount - 200);
        Equal("mas ", w.Text, "tarde no se manda"); Equal("", w.Typing.Text, "olvida");
        foreach (uint? time in new uint?[] { null, 0 })
        {
            w = new((s, key, e, f) => { Thread.Sleep(130); return FakeAccents(s, key, e, f); });
            w.Write("mas"); w.Event(' ', true, time: time);
            Equal("mas ", w.Text, "el motor tardó de más");
        }
        w = new((_, _, _, _) => throw new InvalidOperationException("texto"));
        w.Write("mas ");
        Equal("mas ", w.Text, "excepción del motor");
    }

    static void T_Keys_freno()
    {
        var w = new FakeWindows((s, key, e, f) => { if (key != '.') Thread.Sleep(55); return FakeAccents(s, key, e, f); });
        var braked = new List<string>();
        w.Keys.Braked += braked.Add;
        w.Write("mas mas "); w.Drain();
        Equal(0, braked.Count, "dos demoras no alcanzan");
        w.Write("mas ");
        w.Write("mas ");
        Equal("más más más mas ", w.Text, "a la tercera se aparta en el momento");
        w.Drain();
        Equal("bloc.exe bloc.exe", $"{string.Join(",", braked)} {string.Join(",", w.Blocked)}", "avisa una vez");
        w.Front = 2; w.Spot = new(2, "otro.exe", "Otro", Why.On, Edge.Start, false, false);
        w.Write("mas.");
        Check(w.Text.EndsWith("más."), "en otro programa sigue");
    }

    // Volver hasta el principio de una pregunta larga son cientos de teclas mandadas: no es que el programa esté lento.
    static void T_Keys_pregunta_larga_no_frena()
    {
        var w = new FakeWindows(FakeOpening);
        var send = w.Keys.Send;
        w.Keys.Send = keys => { if (keys.Length > 300) Thread.Sleep(60); return send(keys); };
        var question = "como va " + string.Join(' ', Enumerable.Repeat("palabra", 13)) + "?";
        for (var i = 0; i < 4; i++) w.Write(question + "\n");
        w.Drain();
        Equal(string.Concat(Enumerable.Repeat("¿" + question + "\n", 4)), w.Text, "las cuatro");
        Equal(0, w.Blocked.Count, "sigue corrigiendo ahí");
    }

    // RAIZ, INDICE, CODIGO, DIAS.LAB: en Excel van sin tilde. Tampoco lo que sigue después de elegir otra celda con el mouse.
    static void T_Keys_formulas()
    {
        var w = new FakeWindows((s, key, edge, frozen) => Change(s, edge, frozen, x => x.Replace("dias", "días").Replace("raiz", "raíz")));
        w.Spot = new(1, "excel.exe", "Excel", Why.On, Edge.Start, true, true) { Sheet = true };
        void Formula(string text) { foreach (var c in text) if ("=()*".Contains(c)) w.Packet(c); else w.Write(c.ToString()); }
        Formula("=raiz(a1)");
        w.Keys.Mouse(WM_LBUTTONDOWN);
        Formula("*raiz(dias.lab(b1))\n");
        Equal("=raiz(a1)*raiz(dias.lab(b1))\n", w.Text, "la fórmula");
        w.Write("faltan dias, no ");
        Check(w.Text.EndsWith("faltan días, no "), "un texto común se sigue corrigiendo: " + w.Text);
    }

    // Main apaga el informe de errores de Windows: si el programa se cae, no sale lo último que se escribió.
    static void T_Keys_sin_informe_de_errores() => Check((GetErrorMode() & 2) != 0, "Windows puede armar un informe con la memoria del programa");

    [DllImport("kernel32.dll")] static extern uint GetErrorMode();

    static void T_Keys_motor_colgado()
    {
        // times: la primera vez se repone solo; si se repite, se aparta de ese programa.
        foreach (var (unhooks, times) in new[] { (true, 1), (true, 2), (false, 1) })
        {
            using var hang = new ManualResetEvent(false);
            var w = new FakeWindows((s, key, e, f) => { if (s == "mas") hang.WaitOne(); return FakeAccents(s, key, e, f); });
            int unhooked = 0, killed = 0, reinstalled = 0;
            w.Keys.Unhook = () => { unhooked++; return unhooks; };
            w.Keys.Kill = () => killed++;
            w.Keys.Reinstall = () => reinstalled++;
            var watch = new Thread(w.Keys.Watch);
            watch.Start();
            for (var time = 1; time <= times; time++)
            {
                hang.Reset();
                var hook = new Thread(() => w.Write("mas b"));
                var clock = Stopwatch.StartNew();
                hook.Start();
                while (unhooked < time && clock.ElapsedMilliseconds < 5000) Thread.Sleep(5);
                var took = clock.ElapsedMilliseconds;
                while (reinstalled < time && clock.ElapsedMilliseconds < 5000) Thread.Sleep(5);
                hang.Set();
                hook.Join();
                Check(took is >= 280 and < 1500, $"tardó {took} ms");
                w.Write("\n");
                Thread.Sleep(150);   // que el vigía vea que volvió
            }
            w.Keys.Dispose();
            watch.Join();
            w.Drain();
            Equal((times, unhooks ? 0 : 1, times), (unhooked, killed, reinstalled), "desengancha; si no puede, termina");
            Equal(times == 1 ? "" : "bloc.exe", string.Join(",", w.Blocked), "se aparta si se repite");
            Equal(string.Concat(Enumerable.Repeat("mas b\n", times)), w.Text, "al volver no manda nada");
        }
    }

    static void T_Keys_ganchos_perdidos()
    {
        var w = new FakeWindows(FakeAccents);
        var reinstalled = 0;
        var extra = 5000u;
        w.Keys.LastInput = () => (uint)Environment.TickCount + extra;
        w.Keys.Reinstall = () => reinstalled++;
        var watch = new Thread(w.Keys.Watch);
        watch.Start();
        var clock = Stopwatch.StartNew();
        while (reinstalled == 0 && clock.ElapsedMilliseconds < 6000) Thread.Sleep(10);
        Check(reinstalled == 1 && clock.ElapsedMilliseconds > 1800, $"repone a los 2 segundos: {clock.ElapsedMilliseconds} ms");
        w.Keys.Dispose();
        watch.Join();
    }

    static void T_Keys_registro()
    {
        var w = new FakeWindows(FakeAccents);
        Log.On = true;
        try
        {
            w.Write("mas "); w.Tap(VK_BACK);
            Check(!File.Exists(DataFolder.File("registro.txt")), "adentro del gancho no se escribe en disco");
            w.Drain();
            Log.Line(w.Keys.Times());
        }
        finally { Log.On = false; }
        var lines = File.ReadAllLines(DataFolder.File("registro.txt"));
        Check(Regex.IsMatch(lines[0], @"edicion salto=0 borra=2 escribe=2 ms=\d+\.\d\d$"), lines[0]);
        Check(Regex.IsMatch(lines[1], @"edicion salto=1 borra=2 escribe=2 ms=\d+\.\d\d$"), lines[1]);
        Check(Regex.IsMatch(lines[2], @"tiempos teclas=5 p50=\d+\.\d\d p99=\d+\.\d\d max=\d+\.\d\d$"), lines[2]);
    }

    // El Bloc de notas corrige por su cuenta las palabras que conoce: opcion ya dice opción, y ocupa lo mismo.
    static void T_Keys_bloc_de_notas_que_corrige_solo()
    {
        var w = new FakeWindows(FakeAccents) { Notepad = true };
        w.Write("una opcion,");
        w.Field.Text.Replace("opcion", "opción");
        w.Write(" mas ");
        Equal("una opción, más ", w.Text, "la palabra de al lado");
    }

    // En Google Sheets, Enter confirma la celda o abre la elegida, que puede tener una fórmula: hay que volver a mirar. En Excel solo confirma, y avisa el foco.
    static void T_Keys_enter_en_una_planilla()
    {
        foreach (var (exe, keys, looks) in new[] { ("chrome.exe", "\n", 1), ("chrome.exe", "mas\n", 0), ("excel.exe", "\n", 0) })
        {
            var w = new FakeWindows(FakeAccents) { Spot = new(1, exe, exe, Why.On, Edge.Start, true, true) { Sheet = true } };
            w.Write(keys);
            Equal(looks, w.Looks, exe + " " + keys);
        }
    }

    static void T_Keys_windows_de_verdad()
    {
        Warm();
        // Solo consultas: nada de ganchos ni de mandar teclas.
        using var keys = new Keyboard(new((s, _, _, _) => s), null!, () => false);
        Equal(1, keys.Translate('A', 0x1E, 0, false, false, out var c), "ToUnicodeEx");
        Equal('a', char.ToLowerInvariant(c), "letra");
        Equal(1, keys.Translate(' ', 0x39, 0, false, false, out c), "ToUnicodeEx");
        Equal(' ', c, "espacio");
        Check(keys.LastInput() != 0, "GetLastInputInfo");
    }

    static void T_Keys_sin_basura()
    {
        var typing = new Typing((s, _, _, _) => s);
        var spot = new Spot(1, "x", "x", Why.On, Edge.Start, false, false);
        uint held = 0;
        var keys = new Keyboard(typing, null!, () => false)
        {
            Next = (_, _) => 0, Now = () => spot, Foreground = () => 1, Down = vk => vk == held, Look = () => { }, See = _ => { }, Pointer = () => 0, LastInput = () => 0,
            Translate = (uint vk, uint _, nint _, bool _, bool _, out char c) => { c = (char)vk; return 1; },
        };
        void Some(int n)
        {
            for (var i = 0; i < n; i++)
            {
                var k = new KBDLLHOOKSTRUCT { Vk = (uint)('A' + i % 26) };
                keys.Key(WM_KEYDOWN, &k); held = k.Vk;
                keys.Key(WM_KEYUP, &k); held = 0;
                if (i % 300 == 0) typing.Forget(Edge.Start);
            }
        }
        Some(1000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Some(2000);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(bytes < 2000, $"{bytes} bytes en 2000 letras");
    }

    // ---- Al azar, con todo junto ----

    static void T_Keys_al_azar()
    {
        var sent = 0;
        for (var i = 0; i < 20_000; i++)
            try { sent += RandomKeys(RandomSeed + i); }
            catch (Exception e) { throw new InvalidOperationException($"semilla {RandomSeed + i}: {e.Message}"); }
        Check(sent > 100_000, $"mandó poco: {sent}");
    }

    static int RandomKeys(int seed)
    {
        var r = new Random(seed);
        var opening = r.Next(3) == 0;
        var w = new FakeWindows((s, key, e, f) => opening ? FakeOpening(s, key, e, f) : FakeAccents(s, key, e, f))
        {
            Ahk = r.Next(2) == 0, AhkFirst = r.Next(2) == 0, AhkDuring = r.Next(2) == 0, Latin = r.Next(3) == 0,
            Notepad = r.Next(4) == 0, Wrap = r.Next(3, 40),
        };
        string? typed = null;
        for (int step = 0, steps = r.Next(5, 30); step < steps; step++)
        {
            var clicked = false;
            if (r.Next(12) == 0) w.AhkFirst = !w.AhkFirst;
            if (r.Next(8) == 0) w.Intruder = 'z';
            if (r.Next(8) == 0) w.IntruderInNext = 'y';
            // Salteando en el medio del texto, si el cambio vence no se sabe a qué lugar volver.
            w.Expires = r.Next(8) == 0 && (!opening || w.Field.After == "") ? EM_REPLACESEL : 0;
            w.Anyway = r.Next(2) == 0;
            switch (r.Next(16))
            {
                case < 6: foreach (var c in new[] { "mas", "como", "podes", "hola va" }[r.Next(4)]) Press(c, () => w.Write(c.ToString())); break;
                case < 9: Press(' ', () => w.Tap(' ')); break;
                case 9: Press('?', () => w.Tap(FakeWindows.Question, r.Next(2) == 0 ? VK_LSHIFT : VK_RSHIFT)); break;
                case 10: Press('\n', () => w.Tap(VK_RETURN, r.Next(2) == 0 ? VK_LSHIFT : 0)); break;
                case 11 when w.Ahk: Press("áéíóúñ"[1], () => w.Accent('e')); break;
                case 12 when w.Latin: Press('á', () => { w.Tap(FakeWindows.Dead); w.Tap('A'); }); break;
                case 13:
                    w.Field.Cursor = r.Next(w.Field.Text.Length + 1);
                    w.Keys.Mouse(WM_LBUTTONDOWN);
                    if (r.Next(2) == 0) w.Spot = w.Spot with { Edge = Edge.Boundary };
                    clicked = true;
                    typed = null;
                    break;
                default:
                    w.Intruder = w.IntruderInNext = '\0';
                    var before = w.Field.Before;
                    var undo = typed;
                    var count = w.Sent.Count + w.Edits;
                    w.Tap(VK_BACK);
                    if (w.Sent.Count + w.Edits > count) Equal(undo!, w.Field.Before, "deshacer");
                    else if (undo == null || w.Expires == 0 || w.Field.Before != before) Equal(before.Length > 0 ? before[..^1] : "", w.Field.Before, "Retroceso");   // si deshacer venció, no borra
                    typed = null;
                    break;
            }
            // El clic se atiende recién con la próxima tecla.
            if (!clicked) Check(w.Field.Before.EndsWith(w.Typing.Text, StringComparison.Ordinal), $"el recuerdo no es el final del campo, paso {step}: campo [{w.Field.Before}] recuerdo [{w.Typing.Text}] ahk={w.Ahk} primero={w.AhkFirst} durante={w.AhkDuring} latino={w.Latin} intruso={(int)w.Intruder},{(int)w.IntruderInNext}");
            Check(!w.Down.Any(d => d), "quedó una tecla apretada");
        }
        return w.Sent.Count + w.Edits;

        void Press(char c, Action act)
        {
            string before = w.Field.Before, after = w.Field.After;
            char inside = w.Intruder, next = w.IntruderInNext;
            var count = w.Sent.Count + w.Edits;
            act();
            var foreign = (inside != 0 && w.Intruder == 0 ? inside.ToString() : "") + (next != 0 && w.IntruderInNext == 0 ? next.ToString() : "");
            string expected = Plain(before + foreign + c), got = Plain(w.Field.Before);
            // Dos ajenas a la vez: cuál entra primero depende del orden de los ganchos.
            if (got == Plain(before + new string([.. foreign.Reverse()]) + c)) expected = got;
            // La ajena puede caer antes o después de una tilde de dos pasos: lo que importa es que esté una vez y no parta nada.
            if (foreign != "" && c is 'á' or 'é') Equal(string.Concat(expected.Order()), string.Concat(got.Order()), "letras");
            else Equal(expected, got, "letras");
            Equal(after, w.Field.After, "lo que está después del cursor");
            typed = w.Sent.Count + w.Edits > count ? before + foreign + c : null;
        }

        static string Plain(string s) => s.Replace('á', 'a').Replace('ó', 'o').Replace('é', 'e').Replace("¿", "");
    }
}
