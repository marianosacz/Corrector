using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Prueba;

// La página propia, servida solo en esta PC, y las órdenes que se le dan.
sealed class PageServer : IDisposable
{
    readonly HttpListener _listener = new();
    readonly BlockingCollection<string> _orders = [];
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _answers = new();
    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _id;
    public string Url { get; }

    public PageServer()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Url = $"http://localhost:{port}/";
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _ = Accept();
    }

    async Task Accept()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            _ = Task.Run(() => Serve(context));
        }
    }

    void Serve(HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url!.AbsolutePath;
            var body = new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEnd();
            var (type, answer) = ("application/json", "{}");
            if (path == "/") (type, answer) = ("text/html; charset=utf-8", Cases.Resource("page.html"));
            else if (path == "/orden") { if (_orders.TryTake(out var order, 500)) answer = order; }
            else if (path == "/listo") _ready.TrySetResult();
            else if (path == "/respuesta")
            {
                var reply = JsonDocument.Parse(body).RootElement;
                if (_answers.TryRemove(reply.GetProperty("id").GetInt32(), out var waiting)) waiting.TrySetResult(reply);
            }
            else context.Response.StatusCode = 404;
            var bytes = Encoding.UTF8.GetBytes(answer);
            context.Response.ContentType = type;
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.OutputStream.Write(bytes);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    public bool WaitReady(int ms) => _ready.Task.Wait(ms);

    public JsonElement Ask(string order, string field = "", string text = "", int n = 0)
    {
        var id = Interlocked.Increment(ref _id);
        var waiting = _answers[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _orders.Add(JsonSerializer.Serialize(new { id, orden = order, campo = field, texto = text, n }));
        if (!waiting.Task.Wait(5000)) throw new NotTested($"la página no contestó \"{order}\"");
        var reply = waiting.Task.Result;
        if (reply.TryGetProperty("error", out var error)) throw new NotTested($"la página: {error.GetString()}");
        return reply.GetProperty("valor");
    }

    public void Dispose() => _listener.Close();
}

// Chrome o Firefox con un perfil nuevo en una carpeta temporal, nunca el de la persona.
sealed class BrowserProcess : IDisposable
{
    public readonly Job Job = new();
    public readonly string Profile = Directory.CreateTempSubdirectory("PruebaCorrector-").FullName;
    public readonly Process Process;

    public static string Find(string program)
    {
        var relative = program == "chrome" ? @"Google\Chrome\Application\chrome.exe" : @"Mozilla Firefox\firefox.exe";
        return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), relative)).FirstOrDefault(File.Exists) ?? throw new NotTested(program + " no está instalado");
    }

    public BrowserProcess(string program, string url, params string[] extra)
    {
        var start = new ProcessStartInfo(Find(program)) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        string[] arguments;
        if (program == "chrome")
        {
            Directory.CreateDirectory(Path.Combine(Profile, "Default"));
            // Sin sugerencias de búsqueda (lo escrito en la barra no sale), sin ofrecer guardar claves ni traducir.
            File.WriteAllText(Path.Combine(Profile, "Default", "Preferences"),
                """{"search":{"suggest_enabled":false},"credentials_enable_service":false,"translate":{"enabled":false},"profile":{"password_manager_enabled":false}}""");
            arguments = ["--user-data-dir=" + Profile, "--no-first-run", "--no-default-browser-check", "--disable-search-engine-choice-screen", "--disable-sync",
                "--window-position=40,90", "--window-size=1000,700", .. extra, url];
        }
        else
        {
            File.WriteAllText(Path.Combine(Profile, "user.js"), FirefoxPrefs);
            arguments = ["-no-remote", "-wait-for-browser", "-profile", Profile, "-width", "1000", "-height", "700", .. extra, url];
        }
        foreach (var a in arguments) start.ArgumentList.Add(a);
        start.Environment["MOZ_CRASHREPORTER_DISABLE"] = "1";   // si se cae, que no mande nada a Mozilla
        // MS: 2026-12-23: arranca quieto: Firefox abre otro proceso enseguida, y el que nace antes de entrar al trabajo queda afuera y abierto.
        start.StartSuspended = true;
        Process = System.Diagnostics.Process.Start(start)!;
        Job.Add(Process);
        Process.SafeHandle.Resume();
        // Hay que leer lo que escriben, o se traban cuando se llena el caño.
        Process.BeginErrorReadLine();
        Process.BeginOutputReadLine();
    }

    static readonly string FirefoxPrefs = string.Concat(new (string Name, string Value)[]
    {
        ("browser.shell.checkDefaultBrowser", "false"), ("browser.startup.homepage_override.mstone", "\"ignore\""),
        ("browser.startup.firstrunSkipsHomepage", "true"), ("startup.homepage_welcome_url", "\"\""), ("startup.homepage_override_url", "\"\""),
        ("browser.aboutwelcome.enabled", "false"), ("trailhead.firstrun.didSeeAboutWelcome", "true"), ("browser.preonboarding.enabled", "false"),
        ("termsofuse.bypassNotification", "true"), ("datareporting.policy.dataSubmissionEnabled", "false"),
        ("datareporting.policy.dataSubmissionPolicyBypassNotification", "true"), ("toolkit.telemetry.reportingpolicy.firstRun", "false"),
        ("browser.tabs.warnOnClose", "false"), ("browser.warnOnQuit", "false"), ("browser.sessionstore.resume_from_crash", "false"),
        ("app.update.disabledForTesting", "true"), ("signon.rememberSignons", "false"), ("browser.translations.enable", "false"),
        ("browser.search.suggest.enabled", "false"), ("browser.urlbar.suggest.searches", "false"),
    }.Select(p => $"user_pref(\"{p.Name}\", {p.Value});\n"));

    public void Dispose()
    {
        Job.Dispose();   // cierra todo lo que abrió, hijos incluidos
        try { Process.WaitForExit(3000); } catch (InvalidOperationException) { }
        for (var i = 0; i < 20; i++)
        {
            try { Directory.Delete(Profile, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }
}
