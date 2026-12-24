using System.Diagnostics;
using System.Windows.Forms;

namespace Prueba;

sealed record Args(string Corrector, string Output, IReadOnlySet<string> Only, string? Match, int Ms, string? File, IReadOnlySet<string> Without, int Limit, bool Follows)
{
    public string Chat { get; init; } = "";   // MS: 2026-12-24: cómo lo nombra el cartel

    public static Args Parse(string[] args)
    {
        var values = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--corrector" or "--salida" or "--solo" or "--casos" or "--ritmo" or "--archivo" or "--sin" or "--tope" or "--seguida" or "--chat") || i + 1 >= args.Length)
                throw new ArgumentException("argumento de más o sin valor: " + args[i]);
            values[args[i]] = args[i + 1];
        }
        if (!values.TryGetValue("--corrector", out var corrector) || !values.TryGetValue("--salida", out var output))
            throw new ArgumentException("uso: Prueba.exe --corrector <Corrector.exe> --salida <carpeta> [--solo chrome,firefox,word,excel,notas,ventana | aca] [--sin programa/campo,...] [--casos parte,...] [--ritmo ms] [--tope segundos] [--archivo casos.txt] [--seguida 1] [--chat \"tu chat de Teams\"]");
        var only = values.TryGetValue("--solo", out var solo) ? solo.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet() : [.. Cases.Programs.Where(p => p != "aca")];   // "aca" pide un clic: solo si se lo nombra
        if (only.Except(Cases.Programs).FirstOrDefault() is { } unknown) throw new ArgumentException("programa desconocido: " + unknown);
        if (only.Contains("aca") && only.Count > 1) throw new ArgumentException("\"aca\" va solo: --solo aca");
        var without = values.GetValueOrDefault("--sin", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (without.FirstOrDefault(w => w.Split('/') is not [var p, _] || !Cases.Programs.Contains(p)) is { } bad) throw new ArgumentException("en --sin va programa/campo: " + bad);
        return new(Path.GetFullPath(corrector), Path.GetFullPath(output), only, values.GetValueOrDefault("--casos"), values.TryGetValue("--ritmo", out var ms) ? int.Parse(ms) : 60, values.GetValueOrDefault("--archivo"),
            without, values.TryGetValue("--tope", out var limit) ? int.Parse(limit) : 360, values.ContainsKey("--seguida")) { Chat = values.GetValueOrDefault("--chat", "el chat con vos mismo") };
    }

    // Qué se corre y en qué orden: agrupado por programa, así cada uno se abre una sola vez.
    public IEnumerable<IGrouping<string, (Case Case, string Field)>> Plan(IEnumerable<Case> cases) => cases
        .Where(c => Match == null || Match.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(part => c.Name.Contains(part, StringComparison.OrdinalIgnoreCase)))
        .SelectMany(c => c.Fields.Where(f => Only.Contains(f.Program) && !Without.Contains($"{f.Program}/{f.Field}")).Select(f => (f.Program, Item: (c, f.Field))))
        .OrderBy(x => Array.IndexOf(Cases.Programs, x.Program))
        .ThenBy(x => x.Item.Field == "barra")   // después de la barra el foco no vuelve solo a la página
        .GroupBy(x => x.Program, x => x.Item);
}

static class Program
{
    static int Main(string[] args)
    {
        if (args is ["--selftest", ..])
        {
            var lines = new List<string>();
            var failures = SelfTest.Run(lines.Add, args.ElementAtOrDefault(2));
            if (args.Length > 1) File.WriteAllLines(args[1], lines);
            return failures;
        }
        Args options;
        try { options = Args.Parse(args); }
        catch (Exception e) when (e is ArgumentException or FormatException) { Console.Error.WriteLine(e.Message); return 1; }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        return new Run(options).Execute();
    }

    sealed class Run(Args options)
    {
        readonly List<Result> _results = [];
        readonly List<string> _notes = [$"{DateTime.Now:yyyy-MM-dd HH:mm}"];
        readonly List<(string Program, Case Case, string Field)> _pending = [];
        readonly CorrectorLog _log = new(Path.Combine(options.Output, "datos", "registro.txt"));
        readonly Job _job = new();
        readonly List<(string Program, Stopwatch Clock)> _clocks = [];
        HereTarget? _here;
        int _finished;
        readonly ManualResetEventSlim _done = new();
        Process? _corrector;
        Target? _target;
        OwnTarget? _own;
        nint _previous;
        bool _started;     // ya se pasó la espera: recién ahí se abre algo y hay algo que devolver

        public int Execute()
        {
            _previous = Native.GetForegroundWindow();
            var cursor = Cursor.Position;
            try
            {
                var cases = Cases.Load(options.File is { } file ? File.ReadAllText(file) : Cases.Resource("casos-prueba.txt"));
                foreach (var group in options.Plan(cases)) _pending.AddRange(group.Select(i => (group.Key, i.Case, i.Field)));
                CheckStart();
                Watch.Start();
                Ui.Start();
                if (options.Only.Contains("aca"))
                {
                    // Sin ventana propia ni volver a la de antes: la persona se queda mirando su chat.
                    StartCorrector();
                    Watch.MoveToFront();
                    _here = new HereTarget(Choose());
                    Watch.Armed = Typist.Armed = true;
                    new Thread(Supervise) { IsBackground = true }.Start();
                }
                else
                {
                    WaitQuiet();
                    _started = Watch.Armed = Typist.Armed = true;
                    new Thread(Supervise) { IsBackground = true }.Start();
                    StartCorrector();
                    Watch.MoveToFront();
                    _own = new OwnTarget();
                    _own.Open();
                }
                foreach (var group in _pending.GroupBy(p => p.Program).ToList())
                    RunProgram(group.Key, [.. group]);
            }
            catch (Stopped) { }
            catch (Exception e) { Guard.Abort(1, $"error de la prueba: {e.GetType().Name}: {e.Message}"); }
            finally
            {
                Finish();
                _done.Set();
                if (_started && Guard.Code != 2) Cursor.Position = cursor;
            }
            return Guard.Code;
        }

        void CheckStart()
        {
            if (!File.Exists(options.Corrector)) throw new FileNotFoundException("no está " + options.Corrector);
            // El evento lo tiene solo el que corrige de verdad: uno que esté corriendo sus pruebas (--selftest) no molesta.
            if (EventWaitHandle.TryOpenExisting(@"Local\Corrector-7b3e51-show", out _)) throw new InvalidOperationException("ya hay un Corrector abierto: hay que cerrarlo antes");
            if ((Native.GetKeyState(0x14) & 1) != 0) throw new InvalidOperationException("Bloq Mayús está prendido");
            var data = Path.Combine(options.Output, "datos");
            Directory.CreateDirectory(data);
            File.Delete(Path.Combine(data, "registro.txt"));
            File.Delete(Path.Combine(data, "errores.txt"));
            _notes.Add(Process.GetProcesses().Any(p => p.ProcessName.StartsWith("AutoHotkey", StringComparison.OrdinalIgnoreCase))
                ? "AutoHotkey está corriendo" : "AutoHotkey NO está corriendo: los casos con AltGr no se prueban");
        }

        // Antes de abrir nada: tres segundos sin que la persona toque, para que alcance a soltar el mouse.
        void WaitQuiet()
        {
            var start = Environment.TickCount64;
            while (Environment.TickCount64 - Math.Max(start, Watch.LastPhysical) < 3000)
            {
                // MS: 2026-12-23: entre una parte y la que sigue la persona ve que terminó: si toca algo, volvió.
                if (options.Follows && Watch.LastPhysical > 0) { Guard.Abort(2, "la persona volvió"); throw new Stopped(); }
                if (Environment.TickCount64 - start > 30_000) { Guard.Abort(2, "la persona seguía usando la PC"); throw new Stopped(); }
                Thread.Sleep(100);
            }
        }

        // MS: 2026-12-23: la ventana la elige la persona con un clic; recién después de 3 s quieta se arma el freno.
        nint Choose()
        {
            // MS: 2026-12-24: si en la caja ya hay algo, espera a que la persona la vacíe. Antes de escribir dice en cuál y cuenta 5 segundos:
            // WhatsApp Web no pone el nombre del chat en el título, y así el que no era se frena moviendo el mouse.
            var start = Environment.TickCount64;
            for (; ; Thread.Sleep(200))
            {
                var now = Environment.TickCount64;
                var left = 600 - (now - start) / 1000;
                if (left <= 0) { Guard.Abort(2, "no hubo un clic en una caja vacía en 10 minutos"); throw new Stopped(); }
                var window = Native.GetForegroundWindow();
                if (window == 0 || Native.Pid(window) == Environment.ProcessId || !HereTarget.Chosen(start, Watch.LastClick, Watch.LastPhysical, now))
                {
                    // MS: 2026-12-24: el clic que se hizo antes de que apareciera el cartel no cuenta, y hay que decirlo: si no, se queda esperando sin que se sepa por qué.
                    Ui.Say($"Hacé un clic AHORA donde se escribe en {options.Chat}, con la caja vacía, y soltá todo. Si ya lo habías hecho, hacelo de nuevo ({left} s)");
                    continue;
                }
                var (why, name) = new HereTarget(window).Look();
                var wait = 5 - (now - Math.Max(Watch.LastClick, Watch.LastPhysical) - 3000) / 1000;
                if (why == null && wait <= 0) { Ui.Say(Banner.Running); return window; }
                Ui.Say(why != null ? $"No escribo: {why}. Vaciala, hacé un clic ahí y soltá todo ({left} s)"
                    : $"En {wait} s escribo en «{name}». Si no es {options.Chat}, mové el mouse");
            }
        }

        // Tope de tiempo, y por si al frenar algo quedó trabado (un COM que no contesta): cerrar igual y salir.
        void Supervise()
        {
            var clock = Stopwatch.StartNew();
            var stop = Guard.Stop;
            while (!stop.Wait(200))
            {
                if (_done.IsSet) return;
                if (clock.ElapsedMilliseconds > options.Limit * 1000L) Guard.Abort(3, $"se llegó al tope de {options.Limit} segundos");
            }
            if (_done.Wait(15_000)) return;
            Finish();
            _done.Wait(5000);
            Environment.Exit(Guard.Code);
        }

        void StartCorrector()
        {
            var start = new ProcessStartInfo(options.Corrector) { UseShellExecute = false };
            foreach (var a in new[] { "--data", Path.Combine(options.Output, "datos"), "--log" }) start.ArgumentList.Add(a);
            _corrector = Process.Start(start)!;
            _job.Add(_corrector);
            for (var clock = Stopwatch.StartNew(); !_log.Lines().Any(l => l.Contains(" listo")); Guard.Sleep(100))
                if (_corrector.HasExited || clock.ElapsedMilliseconds > 15_000)
                    throw new InvalidOperationException(_corrector.HasExited ? "el corrector se cerró al arrancar" : "el corrector no anotó \"listo\" en 15 s");
        }

        void RunProgram(string program, List<(string Program, Case Case, string Field)> items)
        {
            string? failed = null;
            Guard.Sleep(0);
            var clock = Stopwatch.StartNew();
            _clocks.Add((program, clock));
            try
            {
                _target = program switch
                {
                    "ventana" => _own,
                    "aca" => _here,
                    "chrome" or "firefox" => new BrowserTarget(program),
                    "word" => new WordTarget(),
                    "excel" => new ExcelTarget(),
                    _ => new NotepadTarget(),
                };
                if (program != "ventana") _target!.Open();
                if (_target is ExcelTarget excel) _notes.Add("Excel: autocompletar valores de celdas " + excel.AutoComplete());
                if (program == "word") _notes.Add("Word tiene además su propia autocorrección: un \"ok\" ahí puede ser en parte suyo");
            }
            catch (Stopped) { throw; }
            catch (Exception e) { failed = e is NotTested ? e.Message : $"no se pudo abrir: {e.GetType().Name}: {e.Message}"; }

            foreach (var item in items)
            {
                var (_, test, field) = item;
                var result = failed != null ? new Result(test.Name, program, field, "no probado", Note: failed) : One(program, test, field);
                _results.Add(result);
                _pending.Remove(item);
                Console.WriteLine($"{result.State,-10} {test.Name} en {program}/{field}");
                Cases.Write(options.Output, _results, _notes, []);
                if (_corrector!.HasExited) { Guard.Abort(1, "el corrector se cerró en el medio de la prueba"); throw new Stopped(); }
            }
            if (program != "ventana") _target?.Dispose();
            _target = null;
            Guard.Target = 0;
            clock.Stop();
        }

        Result One(string program, Case test, string field)
        {
            string? note = null;
            try
            {
                Guard.Sleep(0);
                if (test.Steps.Any(s => s.Kind == "altgr") && _notes.Any(n => n.StartsWith("AutoHotkey NO"))) throw new NotTested("AutoHotkey no está corriendo");
                var target = _target!;
                var before = test.Steps.FirstOrDefault(s => s.Kind == "before").Text ?? "";
                target.Prepare(field, before);
                _own?.Neutral();   // después de vaciar: al volver, el corrector mira el campo como quedó
                Guard.Sleep(150);
                var why = field is "clave" ? "Password" : field == "barra" ? "Address" : field == "llena" ? "Filled" : "On";
                var mark = _log.Lines().Length;
                target.Focus(field);
                note = _log.Wait(target.Exe, why, mark);
                Guard.Sleep(150);
                var ms = test.Ms ?? options.Ms;
                if (target is HereTarget here) return here.Play(test, ms, note);
                foreach (var step in test.Steps.Where(s => s.Kind != "before"))
                {
                    if (step.Kind != "click") { Typist.Type(step, ms); continue; }
                    Typist.Click(target.PointOf(field, step.N == -1 ? before.Length : step.N));   // sin número: después de lo que había
                    Guard.Sleep(400);
                }
                Guard.Sleep(ms == 0 ? 800 : 300);
                var got = target.Read(field);
                var expected = Cases.Clean(test.Expected);
                return new(test.Name, program, field, Cases.Matches(expected, got) ? "bien" : "mal", expected, got, note);
            }
            catch (Stopped) { throw; }
            catch (NotTested e) { return new(test.Name, program, field, "no probado", Note: e.Message); }
            catch (Exception e) { return new(test.Name, program, field, "no probado", Note: $"error de la prueba: {e.GetType().Name}: {e.Message}"); }
        }

        // Cierra solo lo que abrió, devuelve la ventana de adelante y deja escrito el resultado.
        void Finish()
        {
            if (Interlocked.Exchange(ref _finished, 1) == 1) return;
            if (Guard.Code != 0) _notes.Add("Frenada: " + Guard.Reason);
            foreach (var (program, test, field) in _pending) _results.Add(new(test.Name, program, field, "no probado", Note: Guard.Reason));
            _pending.Clear();
            if (_clocks.Count > 0) _notes.Add("Tiempo por programa: " + string.Join(", ", _clocks.Select(c => $"{c.Program} {c.Clock.Elapsed.TotalSeconds:F0} s")));
            Safe(() => { if (_target != _own) _target?.Dispose(); });
            _target = null;
            // Se le pide que cierre, como hace el instalador: recién ahí anota los tiempos.
            Safe(() =>
            {
                if (_corrector is not { HasExited: false }) return;
                var name = @"Local\Corrector-7b3e51-" + Path.Combine(options.Output, "datos").Replace('\\', '_') + "-exit";
                if (EventWaitHandle.TryOpenExisting(name, out var exit)) using (exit) exit.Set();
                if (_corrector.WaitForExit(6000)) return;
                _notes.Add("El corrector no cerró cuando se le pidió");
                _corrector.Kill();
                _corrector.WaitForExit(3000);
            });
            var times = new List<string>();
            Safe(() => times = _log.Times());
            if (File.Exists(Path.Combine(options.Output, "datos", "errores.txt")) && !_notes.Any(n => n.StartsWith("El corrector anotó")))
                _notes.Add("El corrector anotó errores: datos\\errores.txt");
            var front = Native.GetForegroundWindow();
            // Si frenó porque la persona se puso a usar otra cosa, no se le saca el foco.
            var ours = front == 0 || Native.Pid(front) == Environment.ProcessId || !Native.IsWindow(front);
            Safe(() => { if (_started && _previous != 0 && Native.IsWindow(_previous) && (Guard.Code != 2 || ours)) Typist.BringFront(_previous); });
            Watch.Armed = Typist.Armed = false;
            Safe(() => { if (_own != null) Ui.Do(() => Ui.Own.Hide()); });
            Safe(() => Cases.Write(options.Output, _results, _notes, times));
        }

        static void Safe(Action action)
        {
            try { action(); } catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + ": " + e.Message); }
        }
    }
}
