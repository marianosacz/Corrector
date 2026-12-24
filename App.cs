using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Corrector;

// --render también crea una App, para tener los estilos, pero nunca la abre.
public partial class App : Application
{
    [DllImport("user32.dll", EntryPoint = "ShowWindow")] static extern bool Restore(nint window, int how);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint orElse);

    // El ícono de la bandeja y la ventana de Ajustes sobre un mismo Hub. alone = lo que impide abrir el programa dos veces.
    internal void Open(bool hidden, IDisposable alone, WaitHandle show, WaitHandle exit)
    {
        var hub = new Hub(Dispatcher);
        SettingsWindow? window = null;
        var quitting = false;
        Tray tray = null!;
        tray = new Tray(hub, ShowWindow, Quit);

        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.BeginInvoke(() => { if (!quitting) ShowWindow(); }), null, Timeout.Infinite, false);
        ThreadPool.RegisterWaitForSingleObject(exit, (_, _) =>
        {
            Dispatcher.BeginInvoke(Quit);
            // MS: 2026-12-23: pase lo que pase, antes de 5 segundos no queda nada: install.ps1 necesita reemplazar el programa.
            Thread.Sleep(4000);
            Environment.Exit(0);
        }, null, Timeout.Infinite, true);
        hub.Start();
        if (!hidden) ShowWindow();

        void ShowWindow()
        {
            if (window == null)
            {
                // MS: 2026-12-23: recién acá porque el tema y la ventana llevan más memoria que todo lo demás, y casi siempre está en la bandeja.
                InitializeComponent();
                window = new SettingsWindow(hub);
                window.Closing += (_, e) =>
                {
                    if (quitting) return;
                    e.Cancel = true;
                    window.Hide();
                    if (hub.Store.TrayNoticeShown) return;
                    hub.Store.TrayNoticeShown = true;
                    hub.Save();
                    tray.Say("Corrector sigue abierto", "Queda al lado del reloj, corrigiendo lo que escribís. Para cerrarlo del todo: clic derecho en el ícono y Salir.");
                };
            }
            // MS: 2026-12-23: escondida en un monitor que ya no está, volvía a aparecer afuera de la pantalla.
            if (new WindowInteropHelper(window).Handle is not 0 and var handle && MonitorFromWindow(handle, 0) == 0)
                (window.Left, window.Top) = (SystemParameters.WorkArea.Left + 40, SystemParameters.WorkArea.Top + 40);
            window.Show();
            if (window.WindowState == WindowState.Minimized) Restore(new WindowInteropHelper(window).Handle, 9);   // SW_RESTORE
            window.Activate();
        }

        void Quit()
        {
            if (quitting) return;
            quitting = true;
            hub.Dispose();     // lo primero: que el teclado vuelva a ser el de siempre
            alone.Dispose();   // desde acá ya se puede abrir de nuevo
            tray.Dispose();
            window?.Hide();
            Dispatcher.InvokeShutdown();
        }
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);

    [STAThread]
    static int Main(string[] args)
    {
        // MS: 2026-12-23: si el programa se cae, que Windows no arme un informe con su memoria: ahí está lo último que se escribió.
        SetErrorMode(3);   // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        if (args is ["--selftest", ..])
        {
            var lines = new List<string>();
            var failures = SelfTest.Run(lines.Add, args.ElementAtOrDefault(2)).GetAwaiter().GetResult();
            if (args.Length > 1) File.WriteAllLines(args[1], lines);
            return failures;
        }
        if (args is ["--render", var folder, ..]) return Render.Run(folder, args.ElementAtOrDefault(2));

        // install.ps1 conoce estos nombres. Con --data llevan también la carpeta, así una prueba no se cruza con el programa instalado.
        var name = @"Local\Corrector-7b3e51";
        if (args.Contains("--data"))
        {
            DataFolder.Path = Path.GetFullPath(args[Array.IndexOf(args, "--data") + 1]);
            name += "-" + DataFolder.Path.Replace('\\', '_');
        }
        Log.On = args.Contains("--log");
        var hidden = args.Contains("--tray");
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
        using var exit = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-exit");
        using var alone = new Mutex(false, name, out var first);
        if (!first)
        {
            if (hidden) return 0;
            AllowSetForegroundWindow(-1);   // Windows solo deja ponerse adelante al programa que abrió la persona, que es este
            show.Set();
            return 0;
        }

        ExceptionHandling.SetUnhandledExceptionHandler(e => { Errors.Log(e); return true; });
        ApplicationConfiguration.Initialize();
        return Run(hidden, alone, show, exit);
    }

    // MS: 2026-12-23: aparte de Main porque, apenas se usa algo de WPF, ya no se puede elegir cómo se escala el programa.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(bool hidden, IDisposable alone, WaitHandle show, WaitHandle exit)
    {
        // MS: 2026-12-23: sin la placa de video lleva la mitad de memoria, y acá no hay nada pesado para dibujar.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        // MS: 2026-12-23: que ninguna recolección de memoria frene una tecla.
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        var app = new App();
        app.DispatcherUnhandledException += (_, e) => { Errors.Log(e.Exception); e.Handled = true; };
        System.Windows.Forms.Application.ThreadException += (_, e) => Errors.Log(e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Errors.Log(e.Exception);
        try { app.Open(hidden, alone, show, exit); }
        catch (Exception e)
        {
            // MS: 2026-12-23: si no, quedaba abierto sin ícono y no se lo podía cerrar ni volver a abrir.
            Errors.Log(e);
            System.Windows.Forms.MessageBox.Show("No pude arrancar. Probá abrirme de nuevo; si sigue igual, volvé a instalarme.", "Corrector");
            Environment.Exit(1);
        }
        // MS: 2026-12-23: con app.Run, si la persona cancelaba el apagado de Windows, quedaba cerrado sin decir nada.
        System.Windows.Threading.Dispatcher.Run();
        return 0;
    }
}

// Dónde guarda sus cosas el programa. Las pruebas la cambian para no tocar la real.
static class DataFolder
{
    public static string Path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Corrector");
    public static string File(string name) => System.IO.Path.Combine(Path, name);

    // Primero a un archivo nuevo y después el cambio: si se corta la luz, queda el viejo entero.
    public static void Write(string name, string text)
    {
        Directory.CreateDirectory(Path);
        System.IO.File.WriteAllText(File(name) + ".nuevo", text);
        System.IO.File.Move(File(name) + ".nuevo", File(name), true);
    }
}

// Solo con --log, para la prueba en vivo: programa, tipo de campo y tiempos. Nunca lo que se escribe.
static class Log
{
    static readonly Lock Gate = new();
    public static bool On;

    public static void Line(string text)
    {
        if (!On) return;
        lock (Gate)
        {
            Directory.CreateDirectory(DataFolder.Path);
            File.AppendAllText(DataFolder.File("registro.txt"), $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
        }
    }
}

// Lo que nadie esperaba: qué falló y en qué método. Nunca el mensaje ni una ruta, que pueden traer datos de la persona.
static class Errors
{
    const string FileName = "errores.txt";
    const int Max = 50_000;   // letras: lo más viejo se pierde
    static readonly Lock Gate = new();
    static string _last = "";

    // Para lo que no puede frenar a lo demás.
    public static void Safe(Action action)
    {
        try { action(); } catch (Exception e) { Log(e); }
    }

    public static void Log(Exception error)
    {
        var text = new StringBuilder();
        for (var e = error; e != null; e = e.InnerException) text.Append($"{e.GetType()} 0x{e.HResult:X8}\n{new StackTrace(e)}");
        lock (Gate)
        {
            if (text.ToString() == _last) return;   // uno que se repite en cada tecla taparía a los demás
            _last = text.ToString();
            try
            {
                var file = DataFolder.File(FileName);
                var all = $"{(File.Exists(file) ? File.ReadAllText(file) : "")}{DateTime.Now:yyyy-MM-dd HH:mm:ss} {_last}\n";
                DataFolder.Write(FileName, all[Math.Max(0, all.Length - Max)..]);
            }
            catch (Exception) { }   // no poder anotarlo no puede ser un error más
        }
    }
}
