using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Com = System.Runtime.InteropServices.ComTypes;

namespace Corrector;

static partial class SelfTest
{
    static Element El(int type, string cls = "", string id = "", string framework = "", bool? password = false) => new(type, cls, id, framework, password);

    static void Decides(string exe, Element? e, Why why, Edge edge = Edge.Unknown) => Equal((why, edge), Field.Decide(exe, e), $"{exe} {e}");

    static void T_Campo_navegadores()
    {
        var chrome = El(Element.Edit, "gLFyf", "APjFqb", "Chrome") with { ValueReadOnly = false, Writes = true };
        Decides("chrome.exe", chrome with { Edge = Edge.Start }, Why.On, Edge.Start);
        Decides("chrome.exe", chrome, Why.On);
        Decides("chrome.exe", chrome with { Type = Element.ComboBox }, Why.On);                          // el buscador de Google
        Decides("chrome.exe", chrome with { Type = Element.ComboBox, Chooses = true }, Why.NoField);     // un <select>
        Decides("chrome.exe", chrome with { Type = Element.Group }, Why.On);                             // contenteditable sin rol
        Decides("chrome.exe", chrome with { ValueReadOnly = true }, Why.NoField);
        Decides("chrome.exe", chrome with { ValueReadOnly = null }, Why.NoField);
        // Un contenteditable sin rol: sin ValuePattern, lo delatan los patrones de texto.
        foreach (var type in (int[])[Element.Group, Element.Document, Element.Text, Element.List, Element.ListItem, Element.DataItem])
        {
            var bare = chrome with { Type = type, ValueReadOnly = null, Box = [10, 10, 300, 20] };
            Decides("chrome.exe", bare, Why.On);
            foreach (var no in (Element[])[bare with { Box = [10, 10, 1, 20] }, bare with { Writes = false }, bare with { ValueReadOnly = true }, bare with { Enabled = false }])
                Check(Field.Decide("chrome.exe", no).Why != Why.On, "ahí no se escribe: " + no);
        }
        Decides("chrome.exe", chrome with { Enabled = false }, Why.NoField);
        Decides("chrome.exe", El(50000, "btn", "", "Chrome"), Why.NoField);
        Decides("chrome.exe", El(Element.DataItem, "zA", "", "Chrome"), Why.NoField);                    // un correo de la lista de Gmail
        Decides("msedge.exe", El(Element.Edit, "OmniboxViewViews", "view_1022", "Chrome") with { ValueReadOnly = false }, Why.Address);
        Decides("firefox.exe", El(Element.ComboBox, "urlbar-input", "urlbar-input", "Gecko") with { ValueReadOnly = false }, Why.Address);
        Decides("firefox.exe", El(Element.Edit, "", "mensaje", "Gecko") with { ValueReadOnly = false, Edge = Edge.Start }, Why.On, Edge.Start);
        Decides("whatsapp.root.exe", chrome with { Type = Element.Group, Edge = Edge.Start }, Why.On, Edge.Start);
    }

    static void T_Campo_respuestas_a_medias()
    {
        Decides("chrome.exe", null, Why.Looking);
        Decides("chrome.exe", El(Element.Document, "", "RootWebArea", "Chrome") with { ValueReadOnly = true }, Why.Looking);
        Decides("chrome.exe", El(Element.Pane, "Chrome_WidgetWin_1", "", "Win32"), Why.Looking);
        Decides("ms-teams.exe", El(Element.Pane, "Chrome_RenderWidgetHostHWND"), Why.Looking);
        Decides("firefox.exe", El(Element.Window, "MozillaWindowClass"), Why.Looking);
        Decides("chrome.exe", El(0, "", "", "Chrome"), Why.Looking);
        // Parece un campo perfecto, pero no dijo si es una contraseña.
        Decides("chrome.exe", El(Element.Edit, "", "", "Chrome", null) with { ValueReadOnly = false, Edge = Edge.Start }, Why.Looking);
        Decides("notepad.exe", El(Element.Document, "RichEditD2DPT", "", "Win32", null) with { ValueReadOnly = false }, Why.Looking);
    }

    static void T_Campo_programas()
    {
        var word = El(Element.Document, "_WwG", "", "Win32");
        Decides("winword.exe", word with { Edge = Edge.Boundary }, Why.On, Edge.Boundary);
        Decides("winword.exe", word with { Password = null, TextReadOnly = false }, Why.On);
        Decides("winword.exe", word with { TextReadOnly = true }, Why.NoField);
        Decides("outlook.exe", word, Why.Silent);
        Decides("outlook.exe", word with { TextReadOnly = false }, Why.On);
        Decides("outlook.exe", word with { TextReadOnly = true }, Why.NoField);
        Decides("notepad.exe", El(Element.Document, "RichEditD2DPT", "", "Win32") with { ValueReadOnly = false, Edge = Edge.Start }, Why.On, Edge.Start);
        Decides("notepad.exe", El(Element.Document, "RichEditD2DPT", "", "Win32") with { TextReadOnly = false }, Why.On);
        Decides("notepad.exe", El(Element.Edit, "TextBox", "TextBox", "XAML") with { ValueReadOnly = false }, Why.NoField);   // su caja Buscar: ahí tampoco van teclas
        Decides("algo.exe", El(Element.Edit, "Edit", "1001", "Win32") with { ValueReadOnly = false, TextReadOnly = true }, Why.NoField);
        Decides("algo.exe", El(Element.Edit, "Edit", "1001", "Win32") with { ValueReadOnly = true }, Why.NoField);
        Decides("algo.exe", El(Element.Edit), Why.Silent);
        Decides("algo.exe", El(Element.ComboBox, "ComboBox", "", "WPF") with { ValueReadOnly = false }, Why.NoField);
        Decides("juego.exe", El(Element.Window, "UnityWndClass"), Why.Silent);
        Decides("explorer.exe", El(50007, "UIItem", "0", "DirectUI"), Why.NoField);
        Decides("explorer.exe", El(50008, "SysListView32", "1", "Win32"), Why.NoField);
        Decides("explorer.exe", El(Element.Pane, "Progman"), Why.NoField);
        Decides("explorer.exe", El(Element.Edit, "Edit", "1001", "Win32") with { ValueReadOnly = false, Edge = Edge.Start }, Why.Address);   // Ejecutar, la barra, cambiar un nombre

        Decides("excel.exe", El(Element.DataItem, "", "B12", "", null), Why.On, Edge.Start);
        Decides("excel.exe", El(Element.DataItem, "XLSpreadsheetCell", ""), Why.On, Edge.Start);
        Decides("excel.exe", El(Element.Pane, "EXCEL7", "", "Win32", null), Why.On, Edge.Start);
        Decides("excel.exe", El(Element.Edit, "EXCEL6", "", "Win32", null), Why.On);
        Decides("excel.exe", El(50000, "NetUIRibbonButton"), Why.NoField);
        Decides("calc.exe", El(Element.DataItem, "", "B12"), Why.NoField);
    }

    static void T_Campo_contrasenas()
    {
        (string, Element)[] all =
        [
            ("chrome.exe", El(Element.Edit, "", "pw", "Chrome", true) with { ValueReadOnly = false }),
            ("firefox.exe", El(Element.Edit, "", "", "Gecko", true) with { ValueReadOnly = false }),
            ("winword.exe", El(Element.Edit, "_WwG", "", "Win32", true) with { TextReadOnly = false }),
            ("excel.exe", El(Element.Edit, "EXCEL6", "", "Win32", true)),
            ("excel.exe", El(Element.DataItem, "XLSpreadsheetCell", "A1", "", true)),
            ("notepad.exe", El(Element.Document, "RichEditD2DPT", "", "Win32", true) with { ValueReadOnly = false }),
            ("explorer.exe", El(Element.Edit, "PasswordBox", "", "XAML", true) with { ValueReadOnly = false }),
            ("chrome.exe", El(0, "", "", "Chrome", true)),
            ("chrome.exe", El(Element.Edit, "OmniboxViewViews", "", "Chrome", true)),
        ];
        foreach (var (exe, e) in all)
        {
            Decides(exe, e, Why.Password);
            Decides(exe, e with { Password = false, Revealed = true, Edge = Edge.Start }, Why.Password);
            Decides(exe, e with { Password = null, Revealed = true }, Why.Password);
        }
        // Se muestra desde el principio, pero el nombre interno la delata.
        foreach (var id in (string[])["password", "new-password", "txtPass", "login_pass", "Contraseña", "contrasenia", "userPwd", "claveFiscal", "PASSWORD_1"])
        {
            Decides("chrome.exe", El(Element.Edit, "", id, "Chrome") with { ValueReadOnly = false }, Why.Password);
            Decides("algo.exe", El(Element.Edit, "input " + id, "", "WPF") with { ValueReadOnly = false }, Why.Password);
        }
        foreach (var id in (string[])["compass", "passenger", "bypass-note", "passive", "mensaje", "pasaje"])
            Decides("chrome.exe", El(Element.Edit, "", id, "Chrome") with { ValueReadOnly = false }, Why.On);
    }

    static void T_Campo_ojito()
    {
        var hidden = El(Element.Edit, "a", "x1", "Chrome", true) with { Key = "42.1.7", Box = [100, 200, 300, 40] };
        Check(Field.SameField(hidden, hidden with { Password = false, Id = "", Box = [] }), "el mismo elemento");
        Check(Field.SameField(hidden, hidden with { Password = false, Key = "42.1.9", Box = [] }), "otro elemento, el mismo id");
        Check(Field.SameField(hidden, hidden with { Password = false, Key = "42.1.9", Id = "x2", Box = [101, 200, 298, 40] }), "otro elemento, el mismo lugar");
        Check(!Field.SameField(hidden, hidden with { Key = "42.1.9", Id = "x2", Box = [100, 140, 300, 40] }), "el usuario, arriba, es otro");
        Check(!Field.SameField(El(0) with { Box = [0, 0, 0, 0] }, El(0) with { Box = [0, 0, 0, 0] }), "sin datos no son el mismo");
        Check(!Field.SameField(El(0), El(0)), "sin nada no son el mismo");
    }

    static void T_Campo_codigo()
    {
        foreach (var cls in (string[])["inputarea monaco-mouse-cursor-text", "native-edit-context", "cm-content cm-lineWrapping", "CodeMirror-code", "ace_text-input"])
            Decides("chrome.exe", El(Element.Edit, cls, "", "Chrome") with { ValueReadOnly = false }, Why.Code);
        Decides("chrome.exe", El(Element.Edit, "chat-inputarea", "", "Chrome") with { ValueReadOnly = false }, Why.On);
        // La terminal de la app de Claude es un <textarea> siempre vacío, también cuando sudo o ssh piden la clave.
        Decides("claude.exe", El(Element.Edit, "xterm-helper-textarea", "", "Chrome") with { ValueReadOnly = false, Edge = Edge.Start }, Why.Code);
    }

    // Nunca se vio tapada: solo la delata la etiqueta. Un Edit como el de 7-Zip con "Mostrar contraseña" marcado, y campos con el nombre o la ayuda puestos.
    static void T_Campo_contrasena_a_la_vista()
    {
        var keep = new List<HwndSource>();
        nint Box(string id, string name, string help)
        {
            var box = new TextBox();
            AutomationProperties.SetAutomationId(box, id);
            AutomationProperties.SetName(box, name);
            AutomationProperties.SetHelpText(box, help);
            keep.Add(new HwndSource(new HwndSourceParameters("prueba", 200, 30) { WindowStyle = 0 }) { RootVisual = box });
            return keep[^1].Handle;
        }
        WithWindows(() =>
        {
            var dialog = CreateWindowEx(0, "Static", "Añadir al archivo", 0, 0, 0, 300, 200, 0, 0, 0, 0);   // nada de esto se muestra
            CreateWindowEx(0, "Static", "Ingresar contraseña:", 0x50000000, 5, 5, 200, 20, dialog, 3801, 0, 0);
            var edit = CreateWindowEx(0, "Edit", "", 0x50010020, 5, 30, 200, 22, dialog, 120, 0, 0);          // ES_PASSWORD
            SendMessage(edit, 0xCC, 0, 0);                                                                    // EM_SETPASSWORDCHAR 0, antes de mostrarse
            return [edit, Box("input", "Contraseña", ""), Box("input", "", "Tu clave"), Box("input", "Usuario", "Tu correo"), Box("", "Escribe a Ana Clavero", "")];
        }, windows =>
        {
            var (uia, cache) = Field.Automation();
            Why Of(int i) => Field.Decide("a.exe", new Field().Examine(uia.ElementFromHandleBuildCache(windows[i], cache)!, windows[i], "a.exe")).Why;
            Equal("Password Password Password On On", string.Join(' ', Enumerable.Range(0, 5).Select(Of)), "7-Zip, por el nombre, por la ayuda, el usuario y un chat");
        });
    }

    // Prendido a mano y todavía sin contestar nada (null): puede estar arrancando con el cursor en una contraseña.
    static void T_Campo_prendido_a_mano()
    {
        Check(!Field.Trust(Why.Looking, null), "sin respuesta no se sabe si es una contraseña");
        Check(Field.Trust(Why.Silent, El(Element.Pane, "SunAwtFrame")) && Field.Trust(Why.Looking, El(Element.Edit, "Edit", password: null)), "si contestó y no lo dice, vale lo que eligió la persona");
        Check(!Field.Trust(Why.Password, El(Element.Edit, password: true)) && !Field.Trust(Why.Looking, El(Element.Pane, "Chrome_WidgetWin_1")), "ni en una contraseña ni en una página");
    }

    // Teams cambia :) por una imagen: lo que sigue se corrige igual, y no es el principio de una oración.
    static void T_Campo_carita_que_es_una_imagen()
    {
        var shot = new Shot("Hola :) necesito mas ").Next(new("Hola :) necesito mas pan"), 21);
        shot.Compare("Hola \n\n necesito mas pan", false);
        Check(!shot.Known(true), "el valor no dice qué hay en ese lugar");
        shot.Compare(Field.Inline("Hola \n\uFFFC\n necesito mas pan")!, false);
        Check(shot.Known(true) && shot.From == 7, "el texto antes del cursor, sí");
        Equal("a\uFFFC\uFFFCb\n\nc", Field.Inline("a\n\uFFFC\n\uFFFC\nb\n\nc"), "dos seguidas, y un renglón de verdad");
        Equal((Edge.Boundary, Edge.Start), (Field.EdgeOf(Field.Inline("hola \n\uFFFC\n "), false), Field.EdgeOf(Field.Inline("hola\n"), false)), "dónde está el cursor");
    }

    static void T_Campo_planillas()
    {
        static Spot At(string exe, Element? e) => Field.Place(0, new(exe, exe, false), Why.On, Edge.Start, e);
        var grid = At("excel.exe", null);
        Check(grid is { Autocompletes: true, NoArrows: true, Sheet: true }, "Excel");
        var cell = El(Element.Edit, "EXCEL6", "", "Win32", null);
        Check(!Field.Reopened(cell, Edge.Unknown, grid), "recién empezada en la grilla");
        Check(!Field.Reopened(cell, Edge.Start, grid with { Why = Why.Looking }), "abierta con F2, pero vacía");
        Check(Field.Reopened(cell, Edge.Unknown, grid with { Why = Why.Looking }), "abierta con F2: puede ser una fórmula");
        Check(Field.Reopened(cell, Edge.Boundary, grid with { Edge = Edge.Unknown }), "de otra celda que tampoco se vio empezar");
        foreach (var id in (string[])["waffle-rich-text-editor", "gridKeyboardContentEditable", "m_excelWebRenderer_ewaCtl_gridKeyboardInput"])
        {
            var web = El(Element.Edit, "cell-input", id, "Chrome") with { ValueReadOnly = false };
            Check(At("chrome.exe", web) is { Autocompletes: true, NoArrows: true, Sheet: true, Limited: false }, id + ": las flechas pasan a otra celda");
            Check(Field.Reopened(web, Edge.Unknown, grid with { Why = Why.Looking }) && !Field.Reopened(web, Edge.Unknown, grid), id);
        }
        Check(At("chrome.exe", El(Element.ComboBox, "", "", "Chrome")) is { Autocompletes: true, NoArrows: true, Sheet: false }, "un ComboBox puede completar solo");
        foreach (var marco in new[] { "Chrome", "Gecko" })
            Check(At("x.exe", El(Element.Group, "", "", marco)) is { Autocompletes: false, NoArrows: true, Sheet: false }, marco + ": las flechas no siempre mueven el cursor");
        Check(At("winword.exe", El(Element.Document, "_WwG", "", "Win32")) is { Autocompletes: false, NoArrows: false, Sheet: false }, "Word");
        Check(!Field.Reopened(El(Element.ComboBox, "", "", "Chrome"), Edge.Unknown, grid with { Why = Why.Looking }), "en un buscador no hay fórmulas");
        Check(Field.Limits(El(Element.Edit) with { ValueReadOnly = false }) && Field.Limits(El(Element.ComboBox) with { ValueReadOnly = false }), "pueden tener un máximo");
        // MS: 2026-12-24: los de varios renglones (Edit, RichEdit) dicen que son un documento. Word y el Bloc de notas no tienen máximo.
        var lines = El(Element.Document, "RichEdit20W", "", "Win32") with { ValueReadOnly = false };
        Check(Field.Limits(lines) && !Field.Limits(lines with { Class = "_WwG" }) && !Field.Limits(lines with { Class = "RichEditD2DPT" }) && !Field.Limits(lines with { Framework = "Chrome" }), "de varios renglones");
        Check(!Field.Limits(null) && !Field.Limits(El(Element.Edit)) && !Field.Limits(El(Element.Document)) && !Field.Limits(cell with { ValueReadOnly = false }), "no tienen máximo");
    }

    // WPF le avisa a Windows que el foco cambió solo si alguien está suscripto por UI Automation. Acá no cambia el foco: es un aviso sobre una ventana nuestra que no se ve.
    static void T_Campo_wpf_avisa_el_foco()
    {
        HwndSource source = null!;
        WithWindows(() => [(source = new HwndSource(new HwndSourceParameters("prueba", 200, 30) { WindowStyle = 0 }) { RootVisual = new Button() }).Handle], windows =>
        {
            new Field().Connect();   // lo que hace el hilo del campo al arrancar
            var told = false;
            for (var i = 0; i < 40 && !told; i++)
            {
                if (i % 10 == 0) NotifyWinEvent(0x8005, windows[0], -4, 0);          // EVENT_OBJECT_FOCUS
                Thread.Sleep(50);
                told = source.Dispatcher.Invoke(() => AutomationPeer.ListenerExists(AutomationEvents.AutomationFocusChanged));
            }
            Check(told, "nadie suscripto: el paso de usuario a contraseña con Enter o Alt + letra no avisa");
        });
    }

    [DllImport("user32.dll")] static extern void NotifyWinEvent(uint what, nint window, int item, int child);

    static void T_Campo_antes_del_cursor()
    {
        void Is(Edge edge, string? before, bool all = false) => Equal(edge, Field.EdgeOf(before, all), $"antes '{before}' {all}");
        Is(Edge.Unknown, null);
        Is(Edge.Start, "", true);
        Is(Edge.Unknown, "", false);   // dice que retrocedió pero no trae nada
        foreach (var s in (string[])["hola\r", "hola\n", "hola\r\n  ", "hola\v", "a\a", "Ya está. ", "¿Venís? ", "¡Dale! ", "(Ya está.) ", "Dijo \"no quiero.\" "]) Is(Edge.Start, s);
        Is(Edge.Start, "  ", true);
        Is(Edge.Boundary, "  ", false);
        foreach (var s in (string[])["hola ", "hola, ", "hola\u00A0", "(", "hola,", "¿", "etc. ", "la Av. ", "1. ", "bueno... ", "bueno… ", "hola: "]) Is(Edge.Boundary, s);
        foreach (var s in (string[])["hol", "á", "3", "www.", "juan@", "C:\\", "c/", "ex-", "a_"]) Is(Edge.Unknown, s);

        Check(Field.Empty("") && Field.Empty("\n") && Field.Empty("\uFEFF\n") && Field.Empty(" \u200B"), "vacío");
        Check(Field.Empty("Enviar mensaje a #general\n", null, "Enviar mensaje a #general"), "texto de ayuda como contenido");
        Check(!Field.Empty("hola", null, "Mensaje") && !Field.Empty("hola", "", null), "con texto");
    }

    static void T_Campo_programa_apagado()
    {
        Why Of(string exe, Exclusions? x = null, bool elevated = false, bool slow = false, bool full = false) => Field.Gate(new(exe, "", elevated), x ?? Exclusions.None, slow, () => full);
        Exclusions With(string[] added, string[] allowed) => new(added.ToHashSet(), allowed.ToHashSet());
        Equal(Why.On, Of("winword.exe"), "Word");
        Equal(Why.Looking, Of(""), "todavía no se sabe");
        foreach (var exe in (string[])["windowsterminal.exe", "code.exe", "ssms.exe", "notepad++.exe", "devenv.exe", "mstsc.exe", "vmconnect.exe", "keepass.exe"]) Equal(Why.Excluded, Of(exe), exe);
        Equal(Why.On, Of("code.exe", With([], ["Code.exe"])), "vuelto a prender");
        Equal(Why.Excluded, Of("winword.exe", With(["WINWORD.EXE"], [])), "agregado");
        foreach (var (exe, _) in Field.Vaults) Equal(Why.Excluded, Of(exe, With([], [exe])), "un administrador de contraseñas no se prende: " + exe);
        Equal(Why.Elevated, Of("code.exe", elevated: true), "elevado va primero");
        Equal(Why.Slow, Of("winword.exe", slow: true), "apartado");
        Equal(Why.FullScreen, Of("juego.exe", full: true), "juego");
        var names = Field.Excluded.SelectMany(g => g.Programs).Concat(Field.Vaults).ToList();
        Check(names.All(p => p.Exe == p.Exe.ToLowerInvariant() && p.Exe.EndsWith(".exe") && p.Name != ""), "nombres en minúscula y con .exe");
        Equal(names.Count, names.Select(p => p.Exe).Distinct().Count(), "sin repetidos");
    }

    static void T_Campo_este_proceso()
    {
        var host = Field.HostOfProcess(Environment.ProcessId);
        Equal(Path.GetFileName(Environment.ProcessPath)!.ToLowerInvariant(), host.Exe, "exe");
        Check(host.Name != "" && !host.Elevated, "nombre y no elevado");
        Equal("", Field.HostOfProcess(int.MaxValue - 3).Exe, "un proceso que no existe");
    }

    // ---- El hilo, contestando nosotros en lugar de Windows ----

    static Field.Answer Reply(Why why, Element? e, Edge edge = Edge.Unknown, string exe = "a.exe") => new(Field.Place(1, new(exe, "A", false), why, edge, e), e);

    static async Task Until(Func<bool> done, string what, int milliseconds = 3000)
    {
        for (var clock = Stopwatch.StartNew(); !done(); await Task.Delay(1)) Check(clock.ElapsedMilliseconds < milliseconds, "no llegó: " + what);
    }

    static async Task T_Campo_hilo_mismo_campo()
    {
        var user = El(Element.Edit) with { Key = "1" };
        var secret = El(Element.Edit, password: true) with { Key = "2" };
        var answer = Reply(Why.On, user, Edge.Start);
        int asked = 0, changes = 0;
        using var field = new Field(() => { Interlocked.Increment(ref asked); return Volatile.Read(ref answer); });
        field.Changed += _ => Interlocked.Increment(ref changes);
        Equal(Why.Looking, field.Now.Why, "antes de saber");
        field.Start();
        await Until(() => field.Now.Why == Why.On, "la primera respuesta");
        await Task.Delay(500);
        Equal(2, asked, "pregunta una vez y repasa otra, nada más");
        Equal(1, changes, "avisa una vez");

        // Avisó el foco, pero es el mismo: vuelve el mismo objeto.
        var before = field.Now;
        field.Exclusions = Exclusions.None;
        await Until(() => field.Now.Why == Why.On, "el mismo campo");
        Check(ReferenceEquals(before, field.Now), "tiene que ser el mismo objeto");
        await Task.Delay(400);

        // Tab: el programa tarda 50 ms en pasar a la contraseña y mientras tanto contesta por el campo viejo. Nunca puede verse On.
        field.Look();
        Equal(Why.Looking, field.Now.Why, "Look apaga en el momento");
        for (var clock = Stopwatch.StartNew(); field.Now.Why != Why.Password; Thread.Sleep(1))
        {
            Check(field.Now.Why == Why.Looking, $"se vio {field.Now.Why} a los {clock.ElapsedMilliseconds} ms");
            Check(clock.ElapsedMilliseconds < 2000, "no llegó la contraseña");
            if (clock.ElapsedMilliseconds >= 50) Volatile.Write(ref answer, Reply(Why.Password, secret));
        }

        // Y si tarda más todavía y no avisa, el repaso lo encuentra.
        Volatile.Write(ref answer, Reply(Why.On, user));
        field.Look();
        await Until(() => field.Now.Why == Why.On, "el usuario otra vez");
        Volatile.Write(ref answer, Reply(Why.Password, secret));
        await Until(() => field.Now.Why == Why.Password, "el repaso", 600);
    }

    static async Task T_Campo_hilo_respuesta_vieja()
    {
        using var inside = new SemaphoreSlim(0);
        using var go = new SemaphoreSlim(0);
        var answers = new ConcurrentQueue<Field.Answer>([Reply(Why.On, El(Element.Edit) with { Key = "1" }), Reply(Why.Password, El(Element.Edit) with { Key = "2" })]);
        var last = Reply(Why.Password, El(Element.Edit) with { Key = "2" });
        using var field = new Field(() => { inside.Release(); go.Wait(); return answers.TryDequeue(out var a) ? a : last; });
        var seen = new ConcurrentQueue<Why>();
        field.Changed += spot => seen.Enqueue(spot.Why);
        field.Start();
        await inside.WaitAsync(2000);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++) field.Look();   // mientras el otro programa no contesta
        Check(clock.ElapsedMilliseconds < 100, $"Look tardó {clock.ElapsedMilliseconds} ms en mil llamadas");
        go.Release(100);
        await Until(() => !seen.IsEmpty, "la respuesta nueva");
        Equal("Password", string.Join(' ', seen), "la respuesta vieja no se publica");
        await Task.Delay(500);
        Check(inside.CurrentCount <= 4, $"mil pedidos se juntan: hubo {inside.CurrentCount} preguntas más");
    }

    static async Task T_Campo_hilo_sin_respuesta()
    {
        int asked = 0;
        var answer = Reply(Why.Looking, null);
        using var field = new Field(() => { Interlocked.Increment(ref asked); return Volatile.Read(ref answer); });
        field.Start();
        await Until(() => field.Now.Why == Why.Silent, "se da por vencido", 6000);
        await Task.Delay(500);
        Check(asked <= 10, $"preguntó {asked} veces");
        // Un programa que contesta tarde: el próximo clic lo destraba.
        Volatile.Write(ref answer, Reply(Why.On, El(Element.Edit) with { Key = "1" }));
        field.Look();
        await Until(() => field.Now.Why == Why.On, "vuelve a andar");
    }

    static async Task T_Campo_hilo_excel()
    {
        var answer = Reply(Why.On, El(Element.DataItem, "", "A1") with { Key = "1" }, Edge.Start, "excel.exe");
        using var field = new Field(() => Volatile.Read(ref answer));
        field.Start();
        await Until(() => field.Now.Why == Why.On, "la celda");
        var cell = field.Now;
        // Con la primera letra se abre el editor de la celda: sigue siendo el principio.
        field.See(new Shot(""));
        Volatile.Write(ref answer, Reply(Why.On, El(Element.Edit, "EXCEL6") with { Key = "9" }, Edge.Unknown, "excel.exe"));
        await Task.Delay(450);
        Check(ReferenceEquals(cell, field.Now), "el editor de la celda no es otro campo");
        field.Exclusions = Exclusions.None;   // y si de paso avisó el foco de otra ventana de Excel, se pregunta y sigue siendo la misma celda
        await Until(() => field.Now.Why != Why.Looking, "la celda, con otro aviso");
        Check(ReferenceEquals(cell, field.Now), $"un aviso cualquiera no es otra celda: {field.Now}");
        field.Look();                          // F2 o doble clic: ahí puede haber una fórmula
        await Until(() => field.Now.Why != Why.Looking, "la celda abierta de nuevo");
        Equal(Why.Filled, field.Now.Why, "una celda que ya tenía algo");
        Volatile.Write(ref answer, Reply(Why.On, El(Element.DataItem, "", "A2") with { Key = "2" }, Edge.Start, "excel.exe"));
        field.Look();
        await Until(() => field.Now.Why == Why.On, "la otra celda");
        Check(!ReferenceEquals(cell, field.Now) && field.Now is { Edge: Edge.Start, Autocompletes: true, NoArrows: true }, "otra celda, desde cero");
    }

    static async Task T_Campo_hilo_compara()
    {
        var answer = Reply(Why.On, El(Element.Edit) with { Key = "1" });
        string? text = "hola";
        int changes = 0;
        using var field = new Field(() => Volatile.Read(ref answer)) { FakeText = () => Volatile.Read(ref text) };
        field.Changed += _ => Interlocked.Increment(ref changes);
        field.Start();
        await Until(() => field.Now.Why == Why.On, "la primera respuesta");
        await Task.Delay(400);   // que termine de repasar
        var spot = field.Now;
        Shot See(string s) { var shot = new Shot(s); field.See(shot); return shot; }

        var shot = See("hola mas ");
        await Task.Delay(50);
        Equal(-1, shot.From, "todavía no llegó");
        Volatile.Write(ref text, "hola mas ");
        await Until(() => shot.From == 0, "se ve tarde", 300);

        shot = See("hola comistes ");
        await Until(() => shot.From == 14, "la última palabra no está", 400);
        Volatile.Write(ref text, "hola comistes ");
        await Until(() => shot.From == 0, "un programa lento", 1000);

        var old = See("uno ");
        shot = See("hola comistes ");
        await Until(() => shot.From == 0, "vale la última foto", 300);
        Equal(-1, old.From, "la vieja no se mira");

        Volatile.Write(ref text, null);
        shot = See("hola comistes ");
        await Task.Delay(400);
        Equal(-1, shot.From, "no deja leer");
        Volatile.Write(ref answer, Reply(Why.Looking, null));   // ocupado
        See("hola comistes ");
        await Task.Delay(200);
        Check(ReferenceEquals(spot, field.Now) && changes == 1, "comparar no se nota");

        // El foco pasó solo a la contraseña y nadie avisó.
        Volatile.Write(ref answer, Reply(Why.Password, El(Element.Edit, password: true) with { Key = "2" }));
        See("hola ");
        await Until(() => field.Now.Why == Why.Password, "contraseña", 300);
    }

    static async Task T_Campo_hilo_errores_y_cierre()
    {
        int asked = 0;
        var field = new Field(() => Interlocked.Increment(ref asked) == 1 ? throw new InvalidDataException("secreto") : Reply(Why.On, El(Element.Edit) with { Key = "1" }));
        field.Start();
        await Until(() => field.Now.Why == Why.On, "sigue después de un error");
        Check(!File.ReadAllText(DataFolder.File("errores.txt")).Contains("secreto"), "el error no lleva el mensaje");
        field.Dispose();
        Equal(Why.Looking, field.Now.Why, "cerrado no corrige");
        field.Look();
        field.Dispose();
        int after = asked;
        await Task.Delay(100);
        Equal(after, asked, "cerrado no pregunta");
    }

    // ---- UI Automation de verdad, contra ventanas propias que nunca se muestran ----

    // Los métodos en el orden del archivo, con los huecos: por reflexión no se ven.
    static unsafe List<string> Declared(Type type)
    {
        // MS: 2026-12-23: de memoria: publicado en un solo exe no hay ninguna dll para abrir, y el instalador prueba ese exe.
        type.Assembly.TryGetRawMetadata(out var start, out var length);
        var data = new MetadataReader(start, length);
        return [.. data.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(type.MetadataToken)).GetMethods().Select(m => data.GetString(data.GetMethodDefinition(m).Name))];
    }

    // Los lugares de cada método, comparados con la biblioteca de tipos de Windows: uno corrido llamaría a otra función.
    static void T_Campo_interfaces()
    {
        LoadTypeLibEx("UIAutomationCore.dll", 2, out var library);
        (Type Ours, string Theirs)[] pairs =
        [
            (typeof(Field.IAutomation), "IUIAutomation"), (typeof(Field.IAutomation), "IUIAutomation2"), (typeof(Field.ICacheRequest), "IUIAutomationCacheRequest"),
            (typeof(Field.ITreeWalker), "IUIAutomationTreeWalker"), (typeof(Field.IFocusHandler), "IUIAutomationFocusChangedEventHandler"),
            (typeof(Field.IElement), "IUIAutomationElement"), (typeof(Field.ITextPattern), "IUIAutomationTextPattern"),
            (typeof(Field.ITextRanges), "IUIAutomationTextRangeArray"), (typeof(Field.ITextRange), "IUIAutomationTextRange"),
        ];
        int found = 0;
        foreach (var (ours, theirs) in pairs)
        {
            var info = Enumerable.Range(0, library.GetTypeInfoCount()).Select(i => { library.GetTypeInfo(i, out var t); return t; })
                .First(t => { t.GetDocumentation(-1, out var n, out _, out _, out _); return n == theirs; });
            info.GetTypeAttr(out var pointer);
            var attributes = Marshal.PtrToStructure<Com.TYPEATTR>(pointer);
            info.ReleaseTypeAttr(pointer);
            var real = new Dictionary<int, string>();
            for (int i = 0; i < attributes.cFuncs; i++)
            {
                info.GetFuncDesc(i, out var f);
                var function = Marshal.PtrToStructure<Com.FUNCDESC>(f);
                info.ReleaseFuncDesc(f);
                info.GetDocumentation(function.memid, out var name, out _, out _, out _);
                real[function.oVft / IntPtr.Size] = (function.invkind == Com.INVOKEKIND.INVOKE_PROPERTYPUT ? "Set" : "") + name;
            }
            int slot = 3;
            foreach (var name in Declared(ours))
                if (name.StartsWith("_VtblGap")) slot += int.Parse(name.Split('_')[^1]);
                else if (real.TryGetValue(slot++, out var expected)) { Equal(expected, name, theirs); found++; }
        }
        Equal(28, found, "métodos comparados");
    }

    // Abre las ventanas en otro hilo, que atiende mensajes hasta que termina la prueba.
    static void WithWindows(Func<nint[]> create, Action<nint[]> test)
    {
        nint[] windows = [];
        Dispatcher? loop = null;
        Exception? error = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try { windows = create(); loop = Dispatcher.CurrentDispatcher; } catch (Exception e) { error = e; }
            ready.Set();
            if (loop != null) Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Check(ready.Wait(5000) && error == null, "no se pudieron crear las ventanas: " + error?.Message);
        try { Task.Run(() => test(windows)).GetAwaiter().GetResult(); }   // Task.Run: sin apartamento, como el hilo del campo
        finally { loop!.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(2000); }
    }

    static nint Hidden(string cls, string text, int style)
    {
        var window = CreateWindowEx(0, cls, text, style, 0, 0, 200, 30, 0, 0, 0, 0);   // sin WS_VISIBLE
        Check(window != 0, "no se creó " + cls);
        return window;
    }

    static void T_Campo_controles_de_windows() => WithWindows(() =>
    {
        NativeLibrary.Load("msftedit.dll");
        return [Hidden("Edit", "", 0), Hidden("Edit", "Hola. ", 4), Hidden("Edit", "abc", 0x20), Hidden("Edit", "abc", 0x800),
                Hidden("RICHEDIT50W", "hola\rchau", 4), Hidden("RICHEDIT50W", "abc", 0x20), Hidden("Button", "abc", 0)];
    }, windows =>
    {
        foreach (var w in windows[1..5]) SendMessage(w, 0xB1, 99, 99);   // el cursor al final
        SendMessage(windows[4], 0xB1, 5, 5);                            // después del renglón
        var (uia, cache) = Field.Automation();
        var field = new Field();
        (Element, Why, Edge) Of(int i)
        {
            var e = field.Examine(uia.ElementFromHandleBuildCache(windows[i], cache)!, windows[i], "a.exe");
            var (why, edge) = Field.Decide("a.exe", e);
            return (e, why, edge);
        }
        void Is(int i, Why why, Edge edge) { var got = Of(i); Equal((why, edge), (got.Item2, got.Item3), $"ventana {i} {got.Item1}"); }
        Is(0, Why.On, Edge.Start);
        Is(1, Why.On, Edge.Start);
        Is(2, Why.Password, Edge.Unknown);
        Is(3, Why.NoField, Edge.Unknown);
        Is(4, Why.On, Edge.Start);
        Is(5, Why.Password, Edge.Unknown);
        Is(6, Why.NoField, Edge.Unknown);
        // Lo que hay de verdad antes del cursor.
        void Sees(int i, string text, int from)
        {
            var element = uia.ElementFromHandleBuildCache(windows[i], cache)!;
            var shot = new Shot(text);
            Field.Matches(element, field.Examine(element, windows[i], "a.exe"), shot, 9);
            Equal(from, shot.From, $"ventana {i}, '{text}'");
        }
        Sees(1, "Hola. ", 0);
        Sees(1, "chau hola. ", 5);
        Sees(1, "ola. ", 3);
        Sees(4, "hola ", 5);   // el cursor está en un renglón vacío: eso no está
        Sees(0, "hola ", -1);
        // El ojito: el mismo control deja de ser de contraseña y sigue sin corregirse.
        SendMessage(windows[2], 0xCC, 0, 0);
        Check(Of(2).Item2 == Why.Password, "una contraseña que se muestra sigue siendo contraseña");
    });

    static void T_Campo_controles_de_wpf()
    {
        var keep = new List<HwndSource>();
        nint Host(System.Windows.Media.Visual visual)
        {
            var source = new HwndSource(new HwndSourceParameters("prueba", 200, 30) { WindowStyle = 0 }) { RootVisual = visual };
            keep.Add(source);
            return source.Handle;
        }
        WithWindows(() => [Host(new TextBox()), Host(new TextBox { Text = "hola ", CaretIndex = 5 }), Host(new PasswordBox()), Host(new TextBox { IsReadOnly = true })], windows =>
        {
            var (uia, cache) = Field.Automation();
            var field = new Field();
            void Is(int i, Why why, Edge edge)
            {
                var e = field.Examine(uia.ElementFromHandleBuildCache(windows[i], cache)!, windows[i], "a.exe");
                Equal((why, edge), Field.Decide("a.exe", e), $"ventana {i} {e}");
            }
            Is(0, Why.On, Edge.Start);
            Is(1, Why.On, Edge.Boundary);
            Is(2, Why.Password, Edge.Unknown);
            Is(3, Why.NoField, Edge.Unknown);
        });
    }

    // Un programa colgado no puede frenar al hilo más que el límite puesto.
    static void T_Campo_programa_colgado()
    {
        using var release = new ManualResetEventSlim();
        nint window = 0;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { window = Hidden("Edit", "", 0); ready.Set(); release.Wait(20000); }) { IsBackground = true };
        thread.Start();
        ready.Wait(5000);
        Task.Run(() =>
        {
            var (uia, cache) = Field.Automation();
            var clock = Stopwatch.StartNew();
            string result;
            try { result = "contestó " + new Field().Examine(uia.ElementFromHandleBuildCache(window, cache)!, window, "a.exe"); }
            catch (Exception e) { result = e.GetType().Name + " " + e.HResult.ToString("X8"); }
            Check(clock.ElapsedMilliseconds < 4000, $"tardó {clock.ElapsedMilliseconds} ms: {result}");
        }).GetAwaiter().GetResult();
        release.Set();
        thread.Join(2000);
    }

    // Y si se cuelga después de haber dicho qué campo es, no se llegó a ver la etiqueta: cuenta como sin respuesta, y se vuelve a preguntar.
    static void T_Campo_programa_colgado_a_mitad()
    {
        HwndSource? source = null;
        WithWindows(() =>
        {
            source = new HwndSource(new HwndSourceParameters("prueba", 200, 30) { WindowStyle = 0 }) { RootVisual = new TextBox() };
            return [source.Handle];
        }, windows =>
        {
            using var release = new ManualResetEventSlim();
            using var stuck = new ManualResetEventSlim();
            var (uia, cache) = Field.Automation();
            var element = uia.ElementFromHandleBuildCache(windows[0], cache)!;
            source!.Dispatcher.BeginInvoke(() => { stuck.Set(); release.Wait(20000); });
            stuck.Wait(5000);
            var clock = Stopwatch.StartNew();
            Exception? said = null;
            try { new Field().Examine(element, windows[0], "a.exe"); } catch (Exception x) { said = x; }
            release.Set();
            Check(said is COMException or TimeoutException, $"podría ser una contraseña a la vista: {said}");
            Check(clock.ElapsedMilliseconds is > 200 and < 4000, $"tardó {clock.ElapsedMilliseconds} ms");
        });
    }

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void LoadTypeLibEx(string file, int kind, out Com.ITypeLib library);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateWindowEx(int ex, string cls, string text, int style, int x, int y, int w, int h, nint parent, nint menu, nint module, nint data);
    [DllImport("user32.dll")] static extern nint SendMessage(nint window, uint message, nint w, nint l);
}
