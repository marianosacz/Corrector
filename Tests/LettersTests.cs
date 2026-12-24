using System.Diagnostics;
using System.Text;
using static Corrector.Keyboard;

namespace Corrector;

// Programas que cambian solos lo que se escribe, completan, eligen de una lista o tienen un máximo. Typing y Keyboard son los de verdad;
// lo de mentira es el programa de adelante, que hace lo que hace el real. Cada una falló antes del arreglo.
static unsafe partial class SelfTest
{
    class FakeApp
    {
        public readonly StringBuilder Text = new();
        public int Cursor;
        public string Before => Text.ToString(0, Cursor);
        public override string ToString() => Text.ToString();
        public FakeApp Put(string s) { Text.Insert(Cursor, s); Cursor += s.Length; return this; }
        public virtual void Type(char c) => Text.Insert(Cursor++, c);
        public virtual void Back() { if (Cursor > 0) Text.Remove(--Cursor, 1); }
        public virtual void Key(uint vk)
        {
            switch (vk)
            {
                case VK_BACK: Back(); break;
                case VK_LEFT: Cursor = Math.Max(0, Cursor - 1); break;
                case VK_RIGHT: Cursor = Math.Min(Text.Length, Cursor + 1); break;
                case VK_RETURN: Type('\n'); break;
                case VK_TAB: Type('\t'); break;
            }
        }

        // Cambia solo lo que está justo antes de la última tecla (keep letras).
        protected bool Swap(string from, string to, int keep, bool word)
        {
            var end = Cursor - keep;
            if (end < from.Length || !Text.ToString(0, end).EndsWith(from, StringComparison.OrdinalIgnoreCase)) return false;
            var at = end - from.Length;
            if (word && at > 0 && char.IsLetterOrDigit(Text[at - 1])) return false;
            Text.Remove(at, from.Length).Insert(at, to);
            Cursor += to.Length - from.Length;
            return true;
        }
    }

    // La persona, los ganchos y el programa. Cada tecla pasa por Keyboard.Key, como en Windows.
    sealed class FakePc
    {
        public readonly FakeApp App;
        public readonly Typing Typing;
        public readonly Keyboard Keys;
        public double MsPerKey;          // lo que tarda Windows en pasar cada tecla mandada por todos los ganchos
        public double Slip;              // y una demora suelta, en la primera
        Shot? _shot;
        const double Waits = 300;        // LowLevelHooksTimeout de fábrica
        readonly bool[] _pressed = new bool[256];
        (uint Vk, char C) _key;
        bool _entered;
        Stopwatch _clock = new();

        public FakePc(Fix fix, FakeApp app, string exe = "chrome.exe", bool excel = false)
        {
            App = app;
            var spot = new Spot(1, exe, exe, Why.On, Edge.Start, excel, excel || exe == "chrome.exe") { Sheet = excel };
            Typing = new(fix);
            Keys = new(Typing, null!, () => false)
            {
                Next = (_, _) => 0, Now = () => spot, Foreground = () => 1, Down = vk => _pressed[vk], Look = () => { }, See = shot => _shot = shot, Block = _ => { }, Settled = _ => true, Check = (shot, _) => { shot.Alone = App is FakeExcel { Completed: true } ? -1 : 1; shot.Compare(App.Before, false, 0); return shot.Allows(false); }, Pointer = () => 0, LastInput = () => 0, Kill = () => { }, Send = Send,
                Translate = (uint _, uint _, nint _, bool _, bool _, out char c) => { c = _key.C; return c == '\0' ? 0 : 1; },
            };
        }

        // Con el hilo del campo de verdad.
        public FakePc With(Field field)
        {
            (Keys.Now, Keys.See, Keys.Look, Keys.Block, Keys.Check, Keys.Settled) = (() => field.Now, field.See, field.Look, field.Block, field.Check, field.Settled);
            return this;
        }

        int Send(ReadOnlySpan<INPUT> keys)
        {
            foreach (var k in keys)
            {
                if (MsPerKey > 0)
                {
                    var until = _clock.Elapsed.TotalMilliseconds + MsPerKey + Slip;
                    Slip = 0;
                    while (_clock.Elapsed.TotalMilliseconds < until) { }
                    if (_clock.Elapsed.TotalMilliseconds > Waits) Enter();   // Windows se cansó de esperar al gancho y entrega la tecla
                }
                if ((k.Flags & KEYEVENTF_KEYUP) != 0) continue;
                if ((k.Flags & KEYEVENTF_UNICODE) != 0) App.Type((char)k.Scan); else App.Key(k.Vk);
            }
            return keys.Length;
        }

        void Enter()
        {
            if (_entered) return;
            _entered = true;
            if (_key.C is '\0' or '\n' or '\t' or '\b') App.Key(_key.Vk); else App.Type(_key.C);
        }

        public FakePc Press(uint vk, char c = '\0')
        {
            _key = (vk, c);
            _entered = false;
            _clock = Stopwatch.StartNew();
            var k = new KBDLLHOOKSTRUCT { Vk = vk };
            if (Keys.Key(WM_KEYDOWN, &k) == 0) { _pressed[vk] = true; Enter(); }
            Keys.Key(WM_KEYUP, &k);
            _pressed[vk] = false;
            _shot?.Compare(App.Before, true);
            _shot = null;
            return this;
        }

        // MS: 2026-12-24: una tecla que queda apretada: Windows repite la bajada, sin soltarla.
        public void Hold(uint vk, int times)
        {
            var k = new KBDLLHOOKSTRUCT { Vk = vk };
            for (; times > 0; times--)
            {
                (_key, _entered, _clock) = ((vk, '\0'), false, Stopwatch.StartNew());
                if (Keys.Key(WM_KEYDOWN, &k) == 0) { _pressed[vk] = true; Enter(); }
                _shot?.Compare(App.Before, true);
                _shot = null;
            }
            Keys.Key(WM_KEYUP, &k);
            _pressed[vk] = false;
        }

        public FakePc Write(string text)
        {
            foreach (var c in text)
                Press(c switch { '\n' => VK_RETURN, '\t' => VK_TAB, '\b' => VK_BACK, ' ' => 0x20, >= 'a' and <= 'z' => (uint)(c - 32), _ => 0xBF }, c);
            return this;
        }
    }

    // Con el corrector tienen que quedar las mismas letras que sin él, en el mismo orden: solo puede cambiar tildes, ¿ y mayúsculas.
    static void SameLetters(Func<Fix, object> run, Fix fix)
    {
        string without = run((s, _, _, _) => s).ToString()!, with = run(fix).ToString()!;
        Check(Bare(with) == Bare(without), $"sin el corrector queda [{without}] y con el corrector [{with}]");

        static string Bare(string s) => s.ToLowerInvariant().Replace("¿", "").Replace('á', 'a').Replace('é', 'e').Replace('í', 'i').Replace('ó', 'o');
    }

    // ---- Teams: (link), (email), (fax), (radio), (windows)… pasan a ser un emoji apenas se cierra el paréntesis, y no se puede apagar ----
    // Tabla oficial: web.archive.org/web/20241123050956/https://support.microsoft.com/en-us/office/objects-in-microsoft-teams-free-f9a74059-2136-400d-b2d8-597f6d0cdecf

    sealed class FakeTeams : FakeApp
    {
        static readonly string[] Codes = ["(link)", "(email)", "(fax)", "(dvd)", "(radio)", "(euro)", "(laptop)", "(windows)", "(win10)", "(linux)", "(graduate)"];
        public override void Type(char c)
        {
            base.Type(c);
            if (c == ')') foreach (var code in Codes) if (Swap(code, "☺", 0, false)) return;
        }
    }

    static void T_Letras_teams_parentesis_que_es_emoji() =>
        SameLetters(fix => new FakePc(fix, new FakeTeams()).Write("Hola Juan. Te llego lo que mande (email) o te lo paso de nuevo?").App, FakeOpening);

    // Lo mismo si la persona borra el emoji que no pidió: el recuerdo cree que quedó "(linu", y la corrección lo escribe de nuevo y come lo de antes.
    static void T_Letras_teams_borrar_el_emoji() =>
        SameLetters(fix => new FakePc(fix, new FakeTeams()).Write("Hola Juan. Esto anda (linux)\b\b mas o menos?").App, FakeOpening);

    // WhatsApp Web: 8) pasa a ser 😎 apenas se escribe el paréntesis. Sure lo tiene en cuenta solo si después viene un espacio.
    sealed class FakeWhatsApp : FakeApp
    {
        public override void Type(char c) { base.Type(c); if (c == ')') _ = Swap("8)", "☺", 0, true) || Swap("(y)", "☺", 0, false) || Swap(":)", "☺", 0, false); }
    }

    static void T_Letras_whatsapp_a_las_8() =>
        SameLetters(fix => new FakePc(fix, new FakeWhatsApp()).Write("Hola Juan. Venis hoy (a las 8)?").App, FakeOpening);

    // ---- Word, Excel, Outlook, Bloc de notas nuevo y Google Docs cambian una palabra por otra de distinto largo ----

    // Pares de la lista de fábrica de Office en español (root\Office16\3082\MSO.ACL); el corrector de Windows, que usa el Bloc de notas, trae los mismos.
    sealed class FakeOffice : FakeApp
    {
        public override void Type(char c)
        {
            base.Type(c);
            if (!char.IsLetterOrDigit(c)) _ = Swap("a visto", "ha visto", 1, true) || Swap("comistes", "comiste", 1, true) || Swap("acer", "hacer", 1, true) || Swap("costante", "constante", 1, true);
        }
    }

    static void T_Letras_word_cambia_el_largo() =>
        SameLetters(fix => new FakePc(fix, new FakeOffice(), "winword.exe").Write("Quien a visto mi cargador?").App,
            (s, key, edge, frozen) => key != '?' ? s : Change(s, edge, frozen, x => "¿" + x.Replace("Quien", "Quién")));

    static void T_Letras_bloc_de_notas_cambia_el_largo() =>
        SameLetters(fix => new FakePc(fix, new FakeOffice(), "notepad.exe").Write("dale. como comistes tanto?").App,
            (s, key, edge, frozen) => key != '?' ? s : Change(s, edge, frozen, x => x.Replace("como", "¿Cómo")));

    // MS: 2026-12-24: Gmail corrige una palabra bastante después de escrita, cuando acá ya se la había visto como se escribió. El ¿, la mayúscula del principio y
    // el Retroceso que deshace se apoyaban en esa mirada: [fin de sFinde que viene].
    static void T_Letras_la_pagina_corrige_tarde()
    {
        foreach (var limited in new[] { false, true })
            foreach (var (typed, was, now, then, fix) in new (string, string, string, string, Fix)[]
            {
                ("finde que viene", "finde", "fin de semana", "?", FakeOpening), ("acer mas", "acer", "hacer", "?", FakeOpening), ("tb mas", "tb", "también", " ", (s, _, _, _) => s.Replace("tb", "Tb")),
                ("como mas ", "mas", "masa", "\b", (s, _, edge, frozen) => Change(s, edge, frozen, x => x.Replace("como mas", "cómo más"))), ("esta costante ", "costante", "constante", "\b", (s, _, edge, frozen) => Change(s, edge, frozen, x => x.Replace("esta costante", "está costante"))),
            })
            {
                var app = new FakeApp();
                var pc = new FakePc(fix, app).Write(typed);
                pc.Typing.Limited = limited;
                var at = Letters(app.ToString()).LastIndexOf(was);
                app.Text.Remove(at, was.Length).Insert(at, now);
                app.Cursor += now.Length - was.Length;
                var left = app.ToString();
                pc.Write(then);
                Equal(Letters(then == "\b" ? left[..^1] : left + then), Letters(app.ToString()), $"{typed}, con máximo {limited}");
            }
        static string Letters(string s) => string.Concat(s.Where(c => c != '¿').Select(c => Spanish.Strip(char.ToLowerInvariant(c))));
    }

    // Sin frase larga ni ¿: alcanza con que el motor vuelva sobre la palabra anterior, que el contrato permite.
    static void T_Letras_word_palabra_anterior() =>
        SameLetters(fix => new FakePc(fix, new FakeOffice(), "winword.exe").Write("acer mas ").App,
            (s, key, edge, frozen) => Change(s, edge, frozen, x => x.Replace("acer mas", "hacer más")));

    static void T_Letras_word_deshacer()
    {
        var pc = new FakePc((s, key, edge, frozen) => Change(s, edge, frozen, x => x.Replace("esta costante", "está costante")), new FakeOffice(), "winword.exe").Write("esta costante \b");
        var got = pc.App.ToString();
        Check(got is "esta costante " or "está constante", $"deshacer dejó [{got}]");   // o deshace, o borra una letra como siempre
    }

    // Word y Outlook: www.algo.com pasa a ser un vínculo con el espacio. Un Retroceso justo después lo selecciona entero, y el siguiente lo borra entero.
    sealed class FakeLink : FakeApp
    {
        int _start = -1, _end = -1;
        bool _selected;
        public override void Type(char c)
        {
            if (_selected) Cut();
            base.Type(c);
            if (char.IsWhiteSpace(c) && Before[..^1].LastIndexOf("www.") is >= 0 and var at && !Before[at..^1].Any(char.IsWhiteSpace)) (_start, _end) = (at, Cursor - 1);
        }
        public override void Back()
        {
            if (_selected) Cut();
            else if (Cursor == _end) _selected = true;
            else base.Back();
        }
        void Cut()
        {
            Text.Remove(_start, _end - _start);
            Cursor = _start;
            (_start, _end, _selected) = (-1, -1, false);
        }
    }

    static void T_Letras_word_vinculo() =>
        SameLetters(fix => new FakePc(fix, new FakeLink(), "outlook.exe").Write("Hola Juan. Pudiste entrar a www.afip.gob.ar con tu clave?").App,
            (s, key, edge, frozen) => key != '?' ? s : Change(s, edge, frozen, x => x.Replace("Pudiste", "¿Pudiste")));

    // Word: "a) " al principio del renglón pasa a ser una lista. Ahí el primer Retroceso saca la lista y el segundo pega el párrafo con el de arriba.
    sealed class FakeList : FakeApp
    {
        int _list = -1;   // dónde empieza el párrafo que es lista
        public override void Type(char c)
        {
            base.Type(c);
            if (c == ' ' && Before.EndsWith("\na) ")) { Text.Remove(Cursor -= 3, 3); _list = Cursor; }
        }
        public override void Back() { if (Cursor == _list) _list = -1; else base.Back(); }
        public override string ToString() => Text.ToString().Replace("\na) ", "\n");   // con lista o sin ella, las letras son las mismas
    }

    static void T_Letras_word_lista_con_letra() =>
        SameLetters(fix => new FakePc(fix, new FakeList().Put("Preguntas para el martes\n"), "winword.exe").Write("a) como viene el informe?").App, FakeOpening);

    // La palabra que corregimos también está en la lista de Word: al deshacer se escribe de nuevo con su espacio, y Word la vuelve a cambiar.
    static void T_Letras_word_deshacer_la_misma()
    {
        var pc = new FakePc((s, key, edge, frozen) => Change(s, edge, frozen, x => x.Replace("acer", "hacer")), new FakeOffice(), "winword.exe");
        pc.Write("notebook acer \b");
        Check(pc.App.ToString() == "notebook acer ", $"deshacer dejó [{pc.App}]");
    }

    // ---- Excel: completa con lo que ya hay en la columna; Enter y Tab lo aceptan ----

    sealed class FakeExcel(params string[] column) : FakeApp
    {
        int _ghost;   // letras completadas y seleccionadas, después del cursor
        public bool Completed => _ghost > 0;

        public override void Type(char c)
        {
            Drop();
            base.Type(c);
            if (column.FirstOrDefault(e => e.Length > Cursor && e.StartsWith(ToString(), StringComparison.Ordinal)) is not { } entry) return;
            Text.Append(entry[Cursor..]);
            _ghost = entry.Length - Cursor;
        }
        public override void Back() { if (_ghost > 0) Drop(); else base.Back(); }
        public override void Key(uint vk) { if (vk is VK_RETURN or VK_TAB) _ghost = 0; else if (vk != VK_DELETE) base.Key(vk); else if (_ghost > 0) Drop(); else if (Cursor < Text.Length) Text.Remove(Cursor, 1); }   // la celda queda como se ve
        void Drop() { Text.Length -= _ghost; _ghost = 0; }
    }

    static readonly Fix FakeCredito = (s, key, edge, frozen) => Change(s, edge, frozen, x => x.Replace("credito", "crédito"));

    static void T_Letras_excel_pierde_lo_completado() =>
        SameLetters(fix => new FakePc(fix, new FakeExcel("cuota del credito hipotecario"), "excel.exe", true).Write("cuota del credito\n").App, FakeCredito);

    // Lo más común: escribir hasta que Excel completa y aceptar con Enter. La palabra quedó a medias y al motor le parece un error de tipeo.
    static void T_Letras_excel_palabra_a_medias() =>
        SameLetters(fix => new FakePc(fix, new FakeExcel("pago de telefonia"), "excel.exe", true).Write("pago de telefo\n").App,
            (s, key, edge, frozen) => Change(s, edge, frozen, x => x.EndsWith("telefo") ? x.Replace("telefo", "teléfono") : x));

    static void T_Letras_excel_agrega_palabras() =>
        SameLetters(fix => new FakePc(fix, new FakeExcel("cuota del crédito hipotecario"), "excel.exe", true).Write("cuota del credito\n").App, FakeCredito);

    // MS: 2026-12-24: la última palabra de la celda se corrige con Enter y con Tab, salvo que Excel haya completado algo. Lo que completa por lo corregido no se acepta: nadie lo vio.
    static void T_Letras_excel_ultima_palabra()
    {
        foreach (var close in "\n\t")
            foreach (var (above, typed, want) in new[]
            {
                ("", "cuota del credito", "cuota del crédito"), ("cuota del crédito hipotecario", "cuota del credito", "cuota del crédito"),
                ("cuota del credito hipotecario", "cuota del credito", "cuota del credito hipotecario"), ("", "=cuota del credito", "=cuota del credito"),
            })
                Equal(want, new FakePc(FakeCredito, new FakeExcel(above), "excel.exe", true).Write(typed + close).App.ToString(), $"[{typed}] con [{above}] arriba");
        // Sin poder mirar la celda no se corrige.
        var pc = new FakePc(FakeCredito, new FakeExcel(), "excel.exe", true);
        pc.Keys.Check = (_, _) => false;
        Equal("cuota del credito", pc.Write("cuota del credito\n").App.ToString(), "sin poder mirar");
    }

    // MS: 2026-12-24: escribiendo al principio de una celda que ya tenía algo (F2 e Inicio), el Supr del final borraba lo que seguía.
    static void T_Letras_excel_algo_despues()
    {
        var cell = El(Element.Edit, "EXCEL6", "", "Win32", null);
        foreach (var close in "\n\t")
            foreach (var (rest, want) in new[] { ("", "cuota del crédito"), (" de enero", "cuota del credito de enero"), ("\nenero", "cuota del credito\nenero"), ("(1)", "cuota del credito(1)") })
            {
                var edge = Field.EdgeOf(Field.Before(new FakeRange(rest, 0, 0), 20, out var all), all, true);
                Equal((Edge.Start, false), (edge, Field.Reopened(cell, edge, null)), "parece vacía");
                var app = new FakeExcel();
                app.Text.Append(rest);
                var pc = new FakePc(FakeCredito, app, "excel.exe", true);
                pc.Keys.Check = (shot, _) => { Field.Matches(new FakeChosenField(app.Before, "", app.ToString()[app.Cursor..]), cell, shot, 9); return shot.Allows(false); };
                Equal(want, pc.Write("cuota del credito" + close).App.ToString(), $"seguía [{rest}]");
            }
    }

    // ---- Planillas en una página: las flechas confirman la celda y pasan a la de al lado ----

    sealed class FakeGrid : FakeApp
    {
        public readonly string[] Cells = [.. Enumerable.Repeat("", 200)];
        public int At;
        bool _open;
        void Open() { if (!_open) Cells[At] = ""; _open = true; }   // escribir en una celda elegida reemplaza lo que tenía
        public override void Type(char c) { Open(); Cells[At] += c; }
        public override void Back() { Open(); if (Cells[At] != "") Cells[At] = Cells[At][..^1]; }
        public override void Key(uint vk)
        {
            if (vk == VK_BACK) Back();
            if (vk is not (VK_LEFT or VK_RIGHT)) return;
            _open = false;
            At = Math.Clamp(At + (vk == VK_LEFT ? -1 : 1), 0, Cells.Length - 1);
        }
        public override string ToString() => string.Join(" ", Cells.Select((c, i) => (c, i)).Where(p => p.c != "").Select(p => $"{p.i}:{p.c}"));
    }

    // Recién la tecla que sigue dice si el punto cerraba algo o es de una dirección, un archivo o un usuario.
    static void T_Motor_punto_en_el_medio()
    {
        static string Typed(string text, Edge edge)
        {
            var w = new FakeWindows(TheEngine.Value.Fix);
            w.Spot = w.Spot with { Edge = edge };
            var was = edge == Edge.Start ? "" : "dale, ";
            foreach (var c in was) w.Field.Type(c);
            w.Write(text);
            return w.Text[was.Length..];
        }
        foreach (var same in (string[])["mira configuracion.com.ar ", "entrar a usuario.perez\n"]) Equal(same, Typed(same, Edge.Boundary), "una dirección");
        foreach (var same in (string[])["usuario.perez\n", ".gitignore "]) Equal(same, Typed(same, Edge.Start), "un usuario o un archivo");
        foreach (var after in (string[])[" ", "\n"]) Equal("esto también." + after, Typed("esto tambien." + after, Edge.Boundary), "el que sí cierra");
    }

    // Field la reconoce y avisa que las flechas salen de la celda, igual que en Excel (T_Campo_planillas).
    static void T_Letras_planilla_en_la_web() =>
        SameLetters(fix => new FakePc(fix, new FakeGrid { Cells = { [0] = "enero" }, At = 1 }, excel: true).Write("en que mes arranca la cuota del auto?").App, FakeOpening);

    // ---- Gmail: Tab acepta lo sugerido en gris; sin nada sugerido va al botón Enviar, y ahí un espacio lo aprieta ----

    sealed class FakeGmail : FakeApp
    {
        public string Suggested = "";
        bool _onSend, _sent;
        public override void Type(char c)
        {
            if (_onSend) { _sent |= c == ' '; return; }
            Suggested = "";
            base.Type(c);
        }
        public override void Back() { Suggested = ""; if (!_onSend) base.Back(); }
        public override void Key(uint vk)
        {
            if (vk != VK_TAB) base.Key(vk);
            else if (Suggested != "") { Put(Suggested); Suggested = ""; }
            else _onSend = true;
        }
        public override string ToString() => Text + (_sent ? " <<ENVIADO>>" : "");
    }

    static void T_Letras_tab_acepta_lo_sugerido() => SameLetters(fix =>
    {
        var gmail = new FakeGmail();
        var pc = new FakePc(fix, gmail).Write("necesito mas");
        gmail.Suggested = " información sobre el pedido";
        return pc.Write("\t y gracias por todo").App;
    }, FakeAccents);

    // ---- Un campo con máximo de letras ----

    sealed class FakeShort(int max) : FakeApp { public override void Type(char c) { if (Text.Length < max) base.Type(c); } }

    // ---- Menciones: la lista sigue abierta después de un espacio, y Enter elige; sin lista, Enter manda ----

    sealed class FakeChat(params string[] people) : FakeApp
    {
        string _sent = "";
        public override void Key(uint vk)
        {
            if (vk != VK_RETURN) { base.Key(vk); return; }
            var text = ToStringNow();
            var at = text.LastIndexOf('@');
            var who = at < 0 ? null : people.FirstOrDefault(p => p.StartsWith(text[(at + 1)..], StringComparison.OrdinalIgnoreCase));
            Text.Length = Cursor = who == null ? 0 : at;
            if (who != null) Put("[" + who + "] "); else _sent += "<<MANDADO: " + text + ">>";
        }
        string ToStringNow() => Text.ToString();
        public override string ToString() => _sent + Text;
    }

    static void T_Letras_mencion_con_apellido() =>
        SameLetters(fix => new FakePc(fix, new FakeChat("Juan Massa")).Write("hola @juan mas\n").App, FakeAccents);

    // ---- Insert: se escribe encima de lo que sigue ----

    sealed class FakeOver : FakeApp
    {
        bool _over;
        public override void Type(char c) { if (_over && Cursor < Text.Length) Text[Cursor++] = c; else base.Type(c); }
        public override void Key(uint vk) { if (vk == VK_INSERT) _over = !_over; else base.Key(vk); }
    }

    // MS: 2026-12-24: borrar de más, o un mensaje más largo que lo que se recuerda, y escribir otro: la primera palabra quedaba sin corregir y sin mayúscula.
    static void T_Letras_borrar_todo_y_escribir()
    {
        static string Fix(string s, char key, Edge edge, int frozen)
        {
            s = FakeAccents(s, key, edge, frozen);
            return edge == Edge.Start && frozen == 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
        }
        var large = string.Concat(Enumerable.Repeat("hola ", 100));
        foreach (var (first, erase) in new[] { ("hola", 4), ("hola", 5), ("hola", 40), (large, 500), (large, 530) })
            Equal("Más vale tarde ", new FakePc(Fix, new FakeApp()).Write(first + new string('\b', erase) + "mas vale tarde ").App.ToString()!, $"{first.Length} letras y {erase} Retrocesos");
        // Quedó algo: no es el comienzo, y la primera puede ser la mitad de otra palabra.
        foreach (var (was, want) in new[] { ("ho", "hmas vale más "), ("hola  ", "hola mas vale más "), ("hola\n\n", "hola\nmas vale más ") })
            Equal(want, new FakePc(Fix, new FakeApp().Put(was)).Write("x\b\bmas vale mas ").App.ToString()!, "quedó algo: " + was);
    }

    static void T_Letras_escribir_encima() => SameLetters(fix =>
    {
        var app = new FakeOver().Put("quiero ir a la playa hoy");
        app.Cursor = 7;
        return new FakePc(fix, app, "notepad.exe").Press(VK_INSERT).Write("ver mas ").App;
    }, FakeAccents);

    // ---- Windows deja de esperar al gancho ----

    // 0,6 ms por tecla mandada: cuatro ganchos, de cuatro procesos, en una PC ocupada. Nada en Put lo mide antes ni corta en el medio.
    static void T_Letras_windows_deja_de_esperar()
    {
        const string far = "en que momento del dia de manana puede pasar alguien por la oficina de la calle corrientes a buscar los papeles que deje ayer arriba del escritorio";
        Check(far.Length is > 140 and <= 150, "largo: " + far.Length);
        foreach (var (exe, text, ms) in new[] { ("x.exe", far, 0.6), ("chrome.exe", far[..86], 1) }) SameLetters(fix =>
        {
            var pc = new FakePc(fix, new FakeApp(), exe).Write(text);
            pc.MsPerKey = ms;
            return pc.Write("?").App;
        }, FakeOpening);
    }

    // En una página una flecha puede no mover el cursor (Firefox, en cada renglón partido) o moverlo tarde (CKEditor en Chrome).
    sealed class FakeStuck : FakeApp { public override void Key(uint vk) { if (vk is not (VK_LEFT or VK_RIGHT)) base.Key(vk); } }

    static void T_Letras_pagina_sin_flechas()
    {
        const string text = "hola juan, como va la configuracion del servidor nuevo que me dijiste ayer? ";
        SameLetters(fix => new FakePc(fix, new FakeStuck()).Write(text).App, FakeOpening);
        Equal("ver mas ", new FakePc(FakeAccents, new FakeStuck()).Write("ver mas \b").App.ToString(), "deshacer");
    }

    // Y con menos, el corrector se aparta solo de un programa que anda bien: el tiempo de mandar cuenta como demora del motor.
    static void T_Letras_freno_en_falso()
    {
        const string text = "en que momento del dia de manana puede pasar alguien por la oficina de la calle corrientes a buscar los papeles que deje ayer arriba del escritorio";
        var pc = new FakePc(FakeOpening, new FakeApp(), "x.exe");
        var braked = 0;
        pc.Keys.Braked += _ => braked++;
        for (var i = 0; i < 3; i++)
        {
            pc.MsPerKey = 0;
            pc.Write(text);
            pc.MsPerKey = 0.1;
            pc.Write("?");
        }
        while (pc.Keys._later.TryTake(out var action)) action();
        Equal(0, braked, "tres preguntas largas en un minuto");
    }

    // ---- Un deshacer que no salió se anota igual como deshecho ----


    // ---- Al azar, contra listas de verdad ----

    // Lista de WhatsApp Web según gist.github.com/sakehl/4a843a22f7cdb58942d635784e8152c7; cambian al escribir la última letra del código.
    static readonly string[] FakeWhatsAppCodes = ["(y)", "(n)", ":-)", ":)", ":-(", ":(", ":'(", ":-p", ":p", ":O", "8)", ":-|", ":|", ":-\\", ":\\", ":-D", ":D", ":-*", "<3", "^_^", ">_<", ";-)"];
    // Signos de la lista de fábrica de Office.
    static readonly (string, string)[] FakeOfficeSigns = [("(c)", "©"), ("(r)", "®"), ("(tm)", "™"), ("(e)", "€"), ("...", "…"), (":)", "☺"), (":-)", "☺"), (":(", "☹"), (":|", "☹"), ("-->", "→"), ("<--", "←"), ("==>", "⇒")];

    sealed class FakeCodes(bool whatsApp) : FakeApp
    {
        public override void Type(char c)
        {
            base.Type(c);
            if (whatsApp) { foreach (var code in FakeWhatsAppCodes) if (Swap(code, "☺", 0, true)) return; }
            else foreach (var (from, to) in FakeOfficeSigns) if (Swap(from, to, 0, false)) return;
        }
    }

    static string FakeSearch(Func<FakeApp> app, string[] pieces, Fix[] fixes, int rounds, Func<string, string>? normal = null)
    {
        normal ??= s => s;
        var found = new Dictionary<string, (string Keys, string Without, string With)>();
        for (var seed = 0; seed < rounds; seed++)
        {
            var r = new Random(seed);
            var keys = new StringBuilder("ayer fui. ");
            for (int i = 0, n = r.Next(2, 7); i < n; i++) keys.Append(pieces[r.Next(pieces.Length)]);
            keys.Append(r.Next(3) switch { 0 => "?", 1 => " ", _ => "." });
            var text = keys.ToString();
            foreach (var fix in fixes)
            {
                var undone = false; var pc = new FakePc(fix, app()); pc.Typing.Undone += (_, _) => undone = true;
                string without = new FakePc((s, _, _, _) => s, app()).Write(text).App.ToString(), with = pc.Write(text).App.ToString();
                if (undone) continue;   // deshacer cambia lo que hace esa tecla: no es comparable
                if (Bare(normal(without)) == Bare(normal(with))) continue;
                var kind = string.Concat(text.Where(c => !char.IsLetter(c) && c != ' '));
                if (!found.TryGetValue(kind, out var old) || old.Keys.Length > text.Length) found[kind] = (text, without, with);
            }
        }
        return string.Join("\n", found.Values.OrderBy(f => f.Keys.Length).Take(14).Select(f => $"   [{f.Keys.Replace("\b", "<")}] sin: [{f.Without}] con: [{f.With}]"));

        static string Bare(string s) => s.ToLowerInvariant().Replace("¿", "").Replace('á', 'a').Replace('é', 'e').Replace('í', 'i').Replace('ó', 'o');
    }

    static readonly Fix[] FakeFixes = [FakeOpening, FakeAccents, (s, key, edge, frozen) => FakeAccents(FakeOpening(s, key, edge, frozen), key, edge, frozen),
        (s, key, edge, frozen) => key is '.' or '?' ? FakeAccents(s, key, edge, frozen) : s];

    static readonly string[] FakePieces = ["mas", "como", "hola", "a", "y", "n", "8", "3", "p", " ", " ", " ", "(", ")", ":", ";", "-", "'", "\"", ".", ",", "...", "!", "\b", "\b", "8)", "(link)", "(email)"];

    static void T_Azar_whatsapp()
    {
        var bad = FakeSearch(() => new FakeCodes(true), FakePieces, FakeFixes, 4_000);
        Check(bad == "", "\n" + bad);
    }

    static void T_Azar_teams()
    {
        var bad = FakeSearch(() => new FakeTeams(), FakePieces, FakeFixes, 4_000);
        Check(bad == "", "\n" + bad);
    }

    static void T_Azar_office()
    {
        var bad = FakeSearch(() => new FakeCodes(false), FakePieces, FakeFixes, 4_000);
        Check(bad == "", "\n" + bad);
    }

    // Sin nada que cambie solo: tiene que aguantar siempre.
    static void T_Azar_comun()
    {
        var bad = FakeSearch(() => new FakeApp(), FakePieces, FakeFixes, 4_000);
        Check(bad == "", "\n" + bad);
    }

    // ---- Casos difíciles que ya pasaban ----

    static void T_Aguanta_los_dos_shift()
    {
        foreach (var (a, b) in new[] { (VK_LSHIFT, 0u), (VK_RSHIFT, 0u), (VK_LSHIFT, VK_RSHIFT), (VK_RSHIFT, VK_LSHIFT) })
        {
            var w = new FakeWindows(FakeOpening);
            w.Write("como va todo por la oficina"); w.Tap(FakeWindows.Question, a, b);
            Equal("¿como va todo por la oficina?", w.Text, $"{a:X}+{b:X}");
            Check(!w.Down.Any(d => d), "quedó una tecla apretada");
        }
    }

    // AutoHotkey manda algo suyo con Shift apretado (lo suelta, escribe y lo vuelve a apretar) justo mientras mandamos nosotros, en cualquier punto.
    // Una tecla física no puede: Windows no sigue con la próxima hasta que el gancho contesta.
    static void T_Aguanta_shift_en_el_medio()
    {
        for (var at = 0; at < 120; at++)
        {
            var w = new FakeWindows(FakeOpening);
            w.Write("como va todo por la oficina");
            var real = w.Keys.Send;
            var done = false;
            w.Keys.Send = keys =>
            {
                if (done || at >= keys.Length) return real(keys);
                done = true;
                var sent = real(keys[..at]);
                w.Event(VK_LSHIFT, false, 0, LLKHF_INJECTED, 0xFFC3D44F); w.Packet('b'); w.Event(VK_LSHIFT, true, 0, LLKHF_INJECTED, 0xFFC3D44F);
                return sent + real(keys[at..]);
            };
            w.Event(VK_LSHIFT, true); w.Event(FakeWindows.Question, true); w.Event(FakeWindows.Question, false); w.Event(VK_LSHIFT, false);
            if (done) Equal("¿como va todo por la oficinab?", w.Text, "en la tecla " + at);
            Check(!w.Down.Any(d => d), "quedó una tecla apretada, " + at);
            Check(w.Field.Before.EndsWith(w.Typing.Text), "recuerdo, " + at);
        }
    }

    static void T_Aguanta_retroceso_sostenido()
    {
        for (var times = 1; times < 14; times++)
        {
            var w = new FakeWindows(FakeAccents);
            w.Write("hola mas ");
            for (var i = 0; i < times; i++) w.Event(VK_BACK, true);
            w.Event(VK_BACK, false);
            Equal("hola mas "[..Math.Max(0, 9 - (times - 1))], w.Text, "Retroceso x" + times);
            Check(w.Text.EndsWith(w.Typing.Text), "recuerdo x" + times);
            w.Write("s como ");
            Check(w.Text.EndsWith("cómo "), "sigue corrigiendo: " + w.Text);
        }
    }

    // Espacio, coma y Enter sostenidos después de una palabra que se corrige: una sola corrección y ni una tecla de más.
    static void T_Aguanta_tecla_sostenida()
    {
        foreach (var (vk, c) in new[] { (0x20u, ' '), (0xBCu, ','), (VK_RETURN, '\n') })
        {
            var w = new FakeWindows(FakeAccents);
            w.Write("hola mas");
            for (var i = 0; i < 6; i++) w.Event(vk, true);
            w.Event(vk, false);
            Equal("hola más" + new string(c, 6), w.Text, "sostenida " + (int)c);
        }
    }

    static void T_Aguanta_antes_del_gancho_y_numerico()
    {
        // La "s" bajó antes de que existiera el gancho: solo vemos que se suelta.
        var w = new FakeWindows(FakeAccents);
        w.Write("ma"); w.Down['S'] = true; w.Field.Type('s'); w.Event('S', false);
        Equal("", w.Typing.Text, "no sabe qué hay");
        // Shift + 7 del teclado numérico con Bloq Num: Windows suelta Shift, manda Inicio y vuelve a apretar Shift.
        w = new(FakeAccents);
        w.Write("hola mas");
        w.Event(VK_LSHIFT, true); w.Event(VK_LSHIFT, false); w.Event(0x24, true); w.Event(0x24, false); w.Event(VK_LSHIFT, true); w.Event(VK_LSHIFT, false);
        Equal("", w.Typing.Text, "Inicio olvida");
        w.Write(" ");
        Equal(0, w.Sent.Count, "y no corrige lo que ya no está al lado del cursor");
    }

    // Dos correcciones seguidas, y deshacer las dos veces la que corresponde.
    static void T_Aguanta_dos_seguidas()
    {
        var w = new FakeWindows(FakeAccents);
        w.Write("mas como "); w.Tap(VK_BACK);
        Equal("más como ", w.Text, "deshace solo la última");
        w.Tap(VK_BACK);
        Equal("más como", w.Text, "el segundo Retroceso borra una letra");
        w.Write(" podes "); w.Tap(VK_BACK); w.Tap(VK_BACK);
        Equal("más como podes", w.Text, "y la siguiente");
        // Al límite de 400 letras, con saltos y con lo deshecho.
        w = new(FakeOpening);
        for (var i = 0; i < 70; i++) w.Write("hola va ");
        w.Write(". como va eso?");
        Check(w.Text.EndsWith(". ¿como va eso?") && w.Text.Length == 70 * 8 + 15, w.Text[^30..]);
    }
}
