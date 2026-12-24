using System.Diagnostics;
using System.Net.Http;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Prueba;

// MS: 2026-12-23: nada de acá instala ganchos, manda teclas ni muestra ventanas: los navegadores van sin ventana.
static class SelfTest
{
    static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }

    static void Equal<T>(T expected, T actual, string what) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: esperaba '{expected}', dio '{actual}'");

    static void Throws<T>(Action action, string what) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException(what + ": no saltó " + typeof(T).Name);
    }

    public static int Run(Action<string> print, string? only = null)
    {
        int ok = 0, bad = 0;
        foreach (var m in typeof(SelfTest).GetMethods(BindingFlags.Static | BindingFlags.NonPublic))
        {
            if (!m.Name.StartsWith("T_") || (only != null && !m.Name.Contains(only, StringComparison.OrdinalIgnoreCase))) continue;
            var clock = Stopwatch.StartNew();
            string? error = null;
            try { m.Invoke(null, null); }
            catch (TargetInvocationException e) { error = $"{e.InnerException!.GetType().Name}: {e.InnerException.Message}"; }
            if (error == null) ok++; else bad++;
            print($"{(error == null ? "OK   " : "FALLA")} {m.Name[2..]} ({clock.ElapsedMilliseconds} ms){(error == null ? "" : ": " + error)}");
        }
        print($"{ok} bien, {bad} mal");
        return bad;
    }

    static void T_Comandos()
    {
        var steps = Typist.Parse("a ?{Enter}{Shift+Enter}{Back}{Tab}{Izq}{Pausar}{Pausa 300}{Clic}{Clic 6}{AltGr+n}{AltGr+E}{Habia la pre}");
        Equal("char,char,char,enter,shiftenter,back,tab,left,hotkey,pause,click,click,altgr,altgr,before", string.Join(",", steps.Select(s => s.Kind)), "órdenes");
        Equal(300, steps[9].N, "pausa");
        Equal(-1, steps[10].N, "clic sin posición");
        Equal(6, steps[11].N, "clic");
        Equal('E', steps[13].C, "AltGr con mayúscula");
        Equal("la pre", steps[14].Text, "lo que había");
        Throws<FormatException>(() => Typist.Parse("a{Entr}"), "orden mal escrita");
        Throws<FormatException>(() => Typist.Parse("a{Enter"), "sin cerrar");
    }

    static void T_Casos_se_leen()
    {
        var cases = Cases.Load(Cases.Resource("casos-prueba.txt"));
        var layout = Native.GetKeyboardLayout(0);
        Equal(cases.Count, cases.Select(c => c.Name).Distinct().Count(), "nombres repetidos");
        foreach (var c in cases)
        {
            Check(c.Fields.Count > 0, c.Name + " sin campos");
            foreach (var s in c.Steps.Where(s => s.Kind is "char" or "altgr"))
                Check(Typist.Key(s.Kind == "altgr" ? char.ToLower(s.C) : s.C, layout) != null, $"{c.Name}: la distribución no tiene '{s.C}'");
            // Excel solo deja leer la celda cuando ya se confirmó.
            if (c.Fields.Any(f => f.Program == "excel")) Check(c.Steps[^1].Kind is "enter" or "tab" or "shiftenter", c.Name + " en Excel termina en Enter o Tab");
        }
        var largo = cases.First(c => c.Name == "largo-60");
        Check(largo.Expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 40, "el texto largo tiene 40 palabras");
        Equal("[Hola equipo\nVa la opción]", cases.First(c => c.Name == "chat-shift").Expected, "salto de línea en lo esperado");
        Equal(20, cases[0].Fields.Count, "campos del primer caso");
    }

    static void T_Casos_entran_en_el_tope()
    {
        // MS: 2026-12-24: la corrida entera ya no entra de una vez: va en estas partes, cada una con su --tope.
        foreach (var (only3, limit) in new[] { ("ventana,chrome", 420), ("word,excel", 300), ("notas,firefox", 420) })
        {
            var part = Args.Parse(["--corrector", "c.exe", "--salida", "s", "--solo", only3]);
            var runs = part.Plan(Cases.Load(Cases.Resource("casos-prueba.txt"))).SelectMany(g => g).ToList();
            var typing = runs.Sum(r => r.Case.Steps.Where(s => s.Kind != "before").Sum(s => (r.Case.Ms ?? part.Ms) + 4)) / 1000.0;
            // Por corrida: cambiar de ventana, esperar el aviso, asentar y leer (cerca de 0,9 s). Más 20 s para abrir los programas.
            var total = typing + runs.Count * 0.9 + 20;
            Console.WriteLine($"{only3}: {runs.Count} corridas, {total:F0} s");
            Check(total < limit * 0.9, $"{only3}: {runs.Count} corridas, {typing:F0} s de tecleo, {total:F0} s en total: no entra con margen en --tope {limit}");
        }
        var args = Args.Parse(["--corrector", "c.exe", "--salida", "s"]);
        var plan = args.Plan(Cases.Load(Cases.Resource("casos-prueba.txt"))).ToList();
        Equal("barra", plan.First(g => g.Key == "chrome").Last().Field, "la barra va al final");
        Equal("ventana,chrome,word,excel,notas,firefox", string.Join(",", plan.Select(g => g.Key)), "orden de programas");
        var only = Args.Parse(["--corrector", "c", "--salida", "s", "--solo", "word,notas", "--casos", "rafaga", "--ritmo", "5"]);
        Equal("word,notas", string.Join(",", only.Plan(Cases.Load(Cases.Resource("casos-prueba.txt"))).Select(g => g.Key)), "--solo y --casos");
        Throws<ArgumentException>(() => Args.Parse(["--corrector", "c"]), "falta --salida");
        Throws<ArgumentException>(() => Args.Parse(["--corrector", "c", "--salida", "s", "--solo", "edge"]), "programa que no está");
    }

    static void T_No_espera_si_ya_contesto_otra_cosa()
    {
        var folder = Directory.CreateTempSubdirectory("PruebaCorrector-").FullName;
        try
        {
            var file = Path.Combine(folder, "registro.txt");
            var log = new CorrectorLog(file);
            File.WriteAllText(file, "10:00:00.000 listo\n10:00:01.000 campo chrome NoField Unknown\n10:00:01.100 campo explorer On Start\n");
            var clock = Stopwatch.StartNew();
            Check(log.Wait("chrome", "On", 0) is { } note && note.Contains("contestó: chrome NoField"), "el aviso dice qué contestó");
            Check(clock.ElapsedMilliseconds is >= 700 and < 2000, "700 ms quieto y listo, tardó " + clock.ElapsedMilliseconds);
            foreach (var lines in new[] { "10:00:01.000 campo chrome Looking Unknown\n", "10:00:01.000 campo explorer NoField Unknown\n" })
            {
                File.WriteAllText(file, lines);
                clock.Restart();
                Check(log.Wait("chrome", "On", 0, 1500) != null, "sin respuesta");
                Check(clock.ElapsedMilliseconds >= 1500, "con Looking o sin línea de ese programa se espera todo");
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    static void T_Sin_casos_y_tope()
    {
        var cases = Cases.Load("uno | chrome.input word | \"a\" | \"a\"\ndos | word notas.buscar | \"a\" | \"a\"\ntres | aca word | \"a\" | \"a\"");
        string Plan(params string[] extra) => string.Join(" ", Args.Parse(["--corrector", "c", "--salida", "s", .. extra]).Plan(cases)
            .SelectMany(g => g.Select(i => $"{i.Case.Name}:{g.Key}/{i.Field}")));
        Equal("uno:word/doc dos:word/doc tres:word/doc dos:notas/buscar", Plan("--sin", "chrome/input"), "--sin");
        Equal("uno:chrome/input uno:word/doc tres:word/doc", Plan("--casos", "uno,tre"), "varias partes");
        Equal("tres:aca/aca", Plan("--solo", "aca"), "aca solo si se lo nombra");
        Equal(360, Args.Parse(["--corrector", "c", "--salida", "s"]).Limit, "tope de fábrica");
        Equal(900, Args.Parse(["--corrector", "c", "--salida", "s", "--tope", "900"]).Limit, "--tope");
        Throws<ArgumentException>(() => Plan("--sin", "chrome"), "--sin sin campo");
        Throws<ArgumentException>(() => Plan("--solo", "aca,word"), "aca va solo");
    }

    static void T_Aca_solo_en_una_caja_vacia()
    {
        Check(!HereTarget.Chosen(1000, 0, 0, 90_000), "sin clic no se elige");
        Check(!HereTarget.Chosen(1000, 2000, 4000, 6000), "se movió hace 2 s");
        Check(HereTarget.Chosen(1000, 2000, 2500, 5500), "clic y 3 s quieta");
        Equal(null, HereTarget.Refuse(true, false, true, "\n", ""), "vacía");
        Equal(null, HereTarget.Refuse(true, false, true, null, "\u200b"), "solo ValuePattern");
        foreach (var why in new[] { HereTarget.Refuse(false, false, true, ""), HereTarget.Refuse(true, true, true, ""), HereTarget.Refuse(true, false, false, ""),
            HereTarget.Refuse(true, false, true, null, null), HereTarget.Refuse(true, false, true, "hola", ""), HereTarget.Refuse(true, false, true, "", " ") })
            Check(why != null, "acá no se escribe");
        var box = "abc";
        var backs = 0;
        Check(HereTarget.Erase(() => box, () => { backs++; box = box[..^1]; }, 10) && backs == 3, "borra lo justo");
        Check(!HereTarget.Erase(() => "x", () => backs++, 5) && backs == 8, "con tope");
    }

    static void T_Casos_nuevos()
    {
        var cases = Cases.Load(Cases.Resource("casos-prueba.txt"));
        Case One(string name) => cases.Single(c => c.Name == name);
        Equal("ctrlz", One("ctrl-z").Steps[^1].Kind, "Ctrl+Z");
        Check(Cases.Matches(One("ctrl-z").Expected, "tambien ") && Cases.Matches(One("ctrl-z").Expected, "También ") && !Cases.Matches(One("ctrl-z").Expected, "Tambiénn "), "dos finales válidos");
        Equal(100, string.Concat(One("cien").Steps.Where(s => s.Kind == "char").Select(s => s.C)).Split(' ').Count(w => w.Any(char.IsLetter)), "cien palabras");
        Equal(5, One("cien").Fields.Count, "campos de cien");
        Equal("asi ~Asi ", One("deshacer-word").Expected, "Word pone su mayúscula");
        var burst = One("rafaga-notas");
        var typed = string.Concat(burst.Steps.Select(s => s.C));
        Check(Cases.Matches(burst.Expected, typed) && Cases.Matches(burst.Expected, burst.Expected[1..]), "corregida o no");
        Check(!Cases.Matches(burst.Expected, typed[1..]) && !Cases.Matches(burst.Expected, "a" + typed) && !Cases.Matches(burst.Expected, typed.Replace("nose", "noes")), "ni una letra de menos, de más o cambiada de lugar");
        // A la tercera vez que se deshace una palabra el corrector no insiste más: hasta tres por palabra, y en ningún otro caso.
        string Typed(Case c) => string.Concat(c.Steps.Where(s => s.Kind == "char").Select(s => s.C));
        foreach (var undo in cases.Where(c => c.Name.StartsWith("deshacer")))
            Check(undo.Fields.Count <= 3 && !cases.Any(c => c != undo && Typed(c).Contains(Typed(undo).Trim())), undo.Name + ": se deshace de más o la palabra está en otro caso");
        Check(One("excel-completa").Steps.SequenceEqual(One("excel-completa-bis").Steps), "el primero de Excel, dos veces");
        var aca = cases.Where(c => c.Fields.Any(f => f.Program == "aca")).ToList();
        Check(aca.Count(c => c.Steps[^1].Kind == "enter") <= 2, "como mucho dos mensajes");
        Check(aca.Any(c => c.Steps.All(s => s.Kind is not ("enter" or "shiftenter"))) && aca.Any(c => c.Steps.Any(s => s.Kind == "shiftenter")), "uno sin mandar y uno con Shift+Enter");
    }

    static void T_Freno_otra_ventana()
    {
        var real = Guard.Foreground;
        try
        {
            Guard.Reset();
            (Guard.Target, Guard.Foreground) = (5, () => 5);
            Guard.BeforeSend();
            Guard.Foreground = () => 6;
            Throws<Stopped>(Guard.BeforeSend, "otra ventana adelante");
            Equal(3, Guard.Code, "código");
            Guard.Foreground = () => 5;
            Throws<Stopped>(Guard.BeforeSend, "una vez frenado no sigue");
            Guard.Abort(2, "otra cosa");
            Equal(3, Guard.Code, "queda el primer motivo");
            Guard.Reset();
            Guard.Foreground = () => 0;
            Throws<Stopped>(Guard.BeforeSend, "sin ventana propia no se escribe");
            Guard.Reset();
            (Guard.Target, Guard.TargetTitle, Guard.Foreground) = (5, "no-esta-en-el-titulo", () => 5);
            Throws<Stopped>(Guard.BeforeSend, "la pestaña no es la nuestra");
        }
        finally { Guard.Reset(); Guard.Foreground = real; }
    }

    static void T_Freno_tecla_fisica()
    {
        Check(Watch.PhysicalKey(0x100, 0) && Watch.PhysicalKey(0x104, 0x20), "tecla y tecla con Alt");
        Check(!Watch.PhysicalKey(0x100, 0x10), "la simulada no cuenta");
        Check(!Watch.PhysicalKey(0x101, 0), "soltar no cuenta");
        Check(Watch.PhysicalMouse(0) && !Watch.PhysicalMouse(1), "mouse");
        Watch.Armed = false;
    }

    static void T_Sin_habilitar_no_sale_ninguna_tecla()
    {
        var real = Guard.Foreground;
        try
        {
            Guard.Reset();
            (Guard.Target, Guard.Foreground) = (5, () => 5);
            Equal(false, Typist.Armed, "apagado de entrada");
            Throws<InvalidOperationException>(() => Typist.Press(0x41), "tecla");
            Throws<InvalidOperationException>(() => Typist.Press(0x41, 0xA0), "con Shift");
        }
        finally { Guard.Reset(); Guard.Foreground = real; }
        Equal(40, Marshal.SizeOf<Native.Input>(), "tamaño de INPUT en 64 bits");
    }

    static void T_Registro()
    {
        var folder = Directory.CreateTempSubdirectory("PruebaCorrector-").FullName;
        try
        {
            var log = new CorrectorLog(Path.Combine(folder, "registro.txt"));
            Equal(0, log.Lines().Length, "sin archivo");
            File.WriteAllText(Path.Combine(folder, "registro.txt"), "10:00:00.000 listo\n10:00:01.000 campo chrome On Start\n10:00:02.000 gancho 1,5 ms\n");
            Equal(null, log.Wait("chrome", "On", 0), "línea nueva");
            Equal(null, log.Wait("chrome", "On", 3), "sin línea nueva pero el último coincide");
            Check(log.Wait("chrome", "Password", 0, 200) is { } note && note.Contains("chrome On"), "el aviso dice lo último");
            File.AppendAllText(Path.Combine(folder, "registro.txt"), "10:00:03.000 campo WINWORD.exe Password\n");
            Equal(null, log.Wait("winword", "Password", 3), "con .exe y mayúsculas");
            Check(log.Wait("chrome", "On", 3, 1000) != null, "otro campo después: no vale el viejo");
            Equal(1, log.Times().Count, "tiempos");
        }
        finally { Directory.Delete(folder, true); }
    }

    static void T_Resultado()
    {
        var folder = Directory.CreateTempSubdirectory("PruebaCorrector-").FullName;
        try
        {
            Cases.Write(folder, [new("uno", "chrome", "input", "bien"), new("dos", "chrome", "input", "mal", "También ", "tambien "),
                new("uno", "word", "doc", "no probado", Note: "word no está instalado")], ["nota"], ["gancho 2 ms"]);
            var text = File.ReadAllText(Path.Combine(folder, "resultado.txt"));
            foreach (var part in new[] { "bien 1, mal 1, no probado 1", "chrome/input            ok   MAL", "word/doc                np   .", "esperaba \"También \", quedó \"tambien \"", "word no está instalado: uno en word/doc", "gancho 2 ms" })
                Check(text.Contains(part), "falta en resultado.txt: " + part + "\n" + text);
            Equal(3, JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "resultado.json"))).RootElement.GetProperty("results").GetArrayLength(), "json");
        }
        finally { Directory.Delete(folder, true); }
        Equal("a b\nc ", Cases.Clean("a\u00a0b\vc \r\n"), "espacios y saltos de los editores");
    }

    // Le escribe a la página por el protocolo de depuración de Chrome: teclas adentro de ese Chrome, ninguna en Windows.
    sealed class Devtools : IDisposable
    {
        readonly ClientWebSocket _socket = new();
        int _id;

        public Devtools(string profile)
        {
            var portFile = Path.Combine(profile, "DevToolsActivePort");
            var clock = Stopwatch.StartNew();
            string port = "";
            string? address = null;
            using var http = new HttpClient();
            while (address == null)
            {
                Check(clock.ElapsedMilliseconds < 10_000, "Chrome no abrió la depuración");
                Thread.Sleep(100);
                try
                {
                    port = File.ReadAllLines(portFile)[0];
                    address = JsonDocument.Parse(http.GetStringAsync($"http://127.0.0.1:{port}/json/list").Result).RootElement.EnumerateArray()
                        .Where(t => t.GetProperty("type").GetString() == "page" && t.GetProperty("url").GetString()!.Contains("localhost"))
                        .Select(t => t.GetProperty("webSocketDebuggerUrl").GetString()).FirstOrDefault();
                }
                catch (Exception e) when (e is IOException or IndexOutOfRangeException or AggregateException) { }
            }
            _socket.ConnectAsync(new(address), default).Wait(5000);
        }

        void Send(string method, object parameters)
        {
            var id = ++_id;
            _socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters }), WebSocketMessageType.Text, true, default).Wait(5000);
            var buffer = new byte[65536];
            using var cancel = new CancellationTokenSource(5000);
            while (true)
            {
                var message = new MemoryStream();
                ValueWebSocketReceiveResult part;
                do
                {
                    part = _socket.ReceiveAsync(buffer.AsMemory(), cancel.Token).AsTask().Result;
                    message.Write(buffer, 0, part.Count);
                } while (!part.EndOfMessage);
                var reply = JsonDocument.Parse(message.ToArray()).RootElement;
                if (reply.TryGetProperty("id", out var got) && got.GetInt32() == id)
                {
                    Check(!reply.TryGetProperty("error", out var error), method + ": " + (reply.TryGetProperty("error", out error) ? error.ToString() : ""));
                    return;
                }
            }
        }

        public void Type(string text)
        {
            foreach (var c in text)
            {
                Send("Input.dispatchKeyEvent", new { type = "keyDown", key = c.ToString(), text = c.ToString() });
                Send("Input.dispatchKeyEvent", new { type = "keyUp", key = c.ToString() });
            }
        }

        public void Enter(bool shift = false)
        {
            var modifiers = shift ? 8 : 0;
            Send("Input.dispatchKeyEvent", new { type = "keyDown", key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, text = "\r", modifiers });
            Send("Input.dispatchKeyEvent", new { type = "keyUp", key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, modifiers });
        }

        public void Click(double x, double y)
        {
            Send("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
            Send("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", clickCount = 1 });
            Send("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", clickCount = 1 });
        }

        public void Dispose() => _socket.Dispose();
    }

    static (string Text, string Sent) Read(PageServer page, string field)
    {
        var value = page.Ask("leer", field);
        var sent = value.GetProperty("enviados");
        return (Cases.Clean(value.GetProperty("texto").GetString()!),
            sent.ValueKind == JsonValueKind.Null ? "" : string.Concat(sent.EnumerateArray().Select(s => $"[{Cases.Clean(s.GetString()!)}]")));
    }

    static void T_Pagina_en_Chrome_sin_ventana()
    {
        using var page = new PageServer();
        var browser = new BrowserProcess("chrome", page.Url, "--headless=new", "--remote-debugging-port=0");
        var pid = browser.Process.Id;
        var failures = new List<string>();
        try
        {
            Check(browser.Job.Contains(pid) && !browser.Job.Contains(Environment.ProcessId), "el trabajo tiene lo abierto y nada más");
            Check(page.WaitReady(35_000), "la página no terminó de cargar");
            var state = page.Ask("estado");
            Equal("{}", state.GetProperty("fallas").GetRawText(), "editores que no cargaron");
            using var chrome = new Devtools(browser.Profile);
            void Expect(string field, string what, string expected, string sent = "")
            {
                Thread.Sleep(80);
                var got = Read(page, field);
                if (got != (expected, sent)) failures.Add($"{field} {what}: esperaba '{expected}' {sent}, dio '{got.Text}' {got.Sent}".Replace("\n", "\\n"));
            }
            foreach (var field in Cases.Editors.Concat(Cases.Chats).Append("clave"))
            {
                page.Ask("vaciar", field, "antes ");
                Expect(field, "con texto previo", "antes ");
                chrome.Type("hola, como? ");
                Expect(field, "escribir al final", "antes hola, como? ");
                page.Ask("vaciar", field);
                Expect(field, "vaciar", "");
                page.Ask("enfocar", field);
                chrome.Type("x");
                Expect(field, "enfocar", "x");
                if (field != "clave")
                {
                    page.Ask("vaciar", field, "la pre de hoy");
                    var point = page.Ask("punto", field, n: 6);
                    chrome.Click(point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble());
                    Thread.Sleep(50);
                    chrome.Type("X");
                    Expect(field, "clic en el medio", "la preX de hoy");
                }
                if (!field.StartsWith("chat-")) continue;
                page.Ask("vaciar", field);
                chrome.Type("nos vemos");
                chrome.Enter();
                Expect(field, "Enter manda", "", "[nos vemos]");
                page.Ask("vaciar", field);
                chrome.Type("uno");
                chrome.Enter(shift: true);
                chrome.Type("dos");
                Expect(field, "Shift+Enter no manda", "uno\ndos");
                chrome.Enter();
                Expect(field, "manda las dos líneas", "", "[uno\ndos]");
            }
            page.Ask("vaciar", "salta");
            chrome.Type("juanptambien ");
            Expect("salta", "salta solo a la clave", "juanp/tambien ");
            page.Ask("vaciar", "mismo");
            chrome.Type("juanp");
            chrome.Enter();
            chrome.Type("tambien ");
            Expect("mismo", "pasa a ser la clave", "juanp/tambien ");
        }
        finally { browser.Dispose(); }
        Check(Process.GetProcesses().All(p => p.Id != pid), "Chrome quedó abierto");
        Check(!Directory.Exists(browser.Profile), "quedó el perfil temporal");
        Check(failures.Count == 0, failures.Count + " fallas: " + string.Join(" | ", failures));
    }

    static void T_Pagina_en_Firefox_sin_ventana()
    {
        using var page = new PageServer();
        var browser = new BrowserProcess("firefox", page.Url, "-headless");
        try
        {
            Check(page.WaitReady(35_000), "la página no terminó de cargar");
            Equal("{}", page.Ask("estado").GetProperty("fallas").GetRawText(), "editores que no cargaron");
            var failures = new List<string>();
            foreach (var field in Cases.Editors.Concat(Cases.Chats).Append("clave"))
            {
                page.Ask("vaciar", field, "antes ");
                Thread.Sleep(80);
                var (text, _) = Read(page, field);
                page.Ask("vaciar", field);
                Thread.Sleep(80);
                var (empty, _) = Read(page, field);
                if (text != "antes " || empty != "") failures.Add($"{field}: '{text}' / '{empty}'");
            }
            Check(failures.Count == 0, string.Join(" | ", failures));
        }
        finally { browser.Dispose(); }
        Check(!Directory.Exists(browser.Profile), "quedó el perfil temporal (¿quedó algo de Firefox abierto?)");
    }
}
