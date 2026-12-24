using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Forms;

namespace Prueba;

// Un programa donde se escribe. Window es el único lugar donde la prueba puede mandar teclas mientras lo usa.
abstract class Target(string exe) : IDisposable
{
    public readonly string Exe = exe;
    public nint Window;
    public virtual string TitleMustContain => "";

    public virtual void Open() { }
    public abstract void Prepare(string field, string before);   // vaciar, dejar "before" y el cursor al final
    public virtual void Focus(string field) => Front();
    public virtual Point PointOf(string field, int n) => throw new NotTested("sin clic en este programa");
    public abstract string Read(string field);
    public virtual void Dispose() { }

    public void Front()
    {
        Guard.Sleep(0);
        if (!Typist.BringFront(Window)) throw new NotTested("no se pudo traer la ventana al frente");
        Guard.Target = Window;
        Guard.TargetTitle = TitleMustContain;
    }

    protected static nint WaitWindow(Func<nint, bool> match, int ms = 15000)
    {
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Guard.Sleep(100))
        {
            nint found = 0;
            Native.EnumWindows((w, _) => { if (Native.IsWindowVisible(w) && match(w)) found = w; return found == 0; }, 0);
            if (found != 0) return found;
        }
        throw new NotTested("no apareció la ventana");
    }
}

sealed class BrowserTarget(string program) : Target(program)
{
    PageServer? _page;
    BrowserProcess? _browser;
    Point _origin;      // dónde cae en la pantalla el punto (0, 0) de la página
    double _dpr = 1;
    JsonElement _failed;

    public override void Open()
    {
        _page = new PageServer();
        _browser = new BrowserProcess(Exe, _page.Url);
        Window = WaitWindow(w => _browser.Job.Contains(Native.Pid(w)) && Native.Title(w).Contains("PruebaCorrector"));
        // Cargar los editores de internet puede tardar.
        for (var i = 0; !_page.WaitReady(100); i++)
        {
            Guard.Sleep(0);
            if (i > 1000) throw new NotTested("la página no terminó de cargar");
        }
        _failed = _page.Ask("estado").GetProperty("fallas");
        Front();
        Calibrate();
    }

    // Se mueve el mouse a un lugar vacío de la página y se le pregunta dónde lo vio.
    void Calibrate()
    {
        Native.GetWindowRect(Window, out var r);
        var p = new Point(r.Right - 80, (r.Top + r.Bottom) / 2);
        _page!.Ask("olvidar_raton");
        Typist.Move(p with { X = p.X - 10 });
        Guard.Sleep(100);
        Typist.Move(p);
        Guard.Sleep(200);
        var seen = _page.Ask("raton");
        if (seen.ValueKind == JsonValueKind.Null) return;   // sin esto solo se pierden los casos con clic
        _dpr = seen.GetProperty("dpr").GetDouble();
        _origin = new(p.X - (int)Math.Round(seen.GetProperty("x").GetDouble() * _dpr), p.Y - (int)Math.Round(seen.GetProperty("y").GetDouble() * _dpr));
        Typist.Click(p);    // deja el foco en la página
    }

    public override void Prepare(string field, string before)
    {
        if (field == "barra") return;
        if (_failed.TryGetProperty(field, out var why)) throw new NotTested("el editor no cargó: " + why.GetString());
        _page!.Ask("vaciar", field, before);
    }

    public override void Focus(string field)
    {
        Front();
        if (field != "barra") { _page!.Ask("enfocar", field); return; }
        Typist.Press((ushort)'L', 0xA2);   // Ctrl+L
    }

    public override Point PointOf(string field, int n)
    {
        if (_origin == default) throw new NotTested("no se pudo ubicar la página en la pantalla");
        var p = _page!.Ask("punto", field, n: n);
        return new(_origin.X + (int)Math.Round(p.GetProperty("x").GetDouble() * _dpr), _origin.Y + (int)Math.Round(p.GetProperty("y").GetDouble() * _dpr));
    }

    public override string Read(string field)
    {
        if (field == "barra") return ReadAddress();
        var value = _page!.Ask("leer", field);
        var text = Cases.Clean(value.GetProperty("texto").GetString()!);
        var sent = value.GetProperty("enviados");
        if (sent.ValueKind == JsonValueKind.Null) return text;
        return string.Concat(sent.EnumerateArray().Select(s => $"[{Cases.Clean(s.GetString()!)}]")) + text;
    }

    string ReadAddress()
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (!_browser!.Job.Contains(focused.Current.ProcessId) || !focused.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
                throw new NotTested("no se pudo leer la barra de direcciones");
            var text = ((ValuePattern)pattern).Current.Value;
            // Sin navegar: se borra todo y se sale.
            Typist.Press((ushort)'A', 0xA2);
            Typist.Press(0x08);
            Typist.Press(0x1B);
            Typist.Press(0x1B);
            return text;
        }
        catch (Exception e) when (e is ElementNotAvailableException or COMException) { throw new NotTested("no se pudo leer la barra de direcciones"); }
    }

    public override void Dispose()
    {
        _browser?.Dispose();
        _page?.Dispose();
    }
}

// La ventana propia: también es adonde se va entre caso y caso, para que el corrector olvide.
sealed class OwnForm : Form
{
    public readonly TextBox Plain = new() { Left = 20, Top = 20, Width = 560 };
    public readonly RichTextBox Rich = new() { Left = 20, Top = 60, Width = 560, Height = 160, DetectUrls = false };
    public readonly TextBox Password = new() { Left = 20, Top = 240, Width = 560, UseSystemPasswordChar = true };
    public readonly Button Neutral = new() { Left = 20, Top = 280, Width = 120, Text = "Prueba" };

    public OwnForm()
    {
        Text = "Prueba del corrector";
        ClientSize = new(600, 320);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.AddRange([Plain, Rich, Password, Neutral]);
    }

    protected override bool ShowWithoutActivation => true;

    public TextBoxBase Box(string field) => field switch { "texto" => Plain, "rich" => Rich, _ => Password };
}

// Cartel arriba de la pantalla que no toma el foco ni ataja el mouse.
sealed class Banner : Form
{
    public Banner()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        Opacity = 0.95;    // una ventana por capas sin esto no se ve
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(255, 214, 64);
        var label = _label = new Label { Text = Running, AutoSize = true, Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.Black, Padding = new(12, 6, 12, 6) };
        Controls.Add(label);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Center();
    }

    public const string Running = "Probando el corrector. Si tocás el mouse o el teclado, paro.";
    readonly Label _label;

    void Center()
    {
        var screen = Screen.PrimaryScreen!.WorkingArea;
        Location = new(screen.Left + (screen.Width - _label.PreferredWidth) / 2, screen.Top);
    }

    public void Say(string text)
    {
        _label.Text = text;
        Center();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80000 | 0x80 | 0x20 | 0x8;   // no activar, por capas, herramienta, atraviesa el mouse, arriba de todo
            return p;
        }
    }
}

// El hilo de las ventanas propias.
static class Ui
{
    static Banner _banner = null!;
    public static OwnForm Own = null!;

    public static void Start()
    {
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _banner = new Banner();
            _banner.Show();
            Own = new OwnForm();
            _ = Own.Handle;
            ready.Set();
            Application.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!ready.Wait(5000)) throw new InvalidOperationException("no se pudo crear la ventana propia");
    }

    public static T Get<T>(Func<T> read) => (T)_banner.Invoke(read)!;
    public static void Do(Action action) => _banner.Invoke(action);
    public static void Say(string text) => Do(() => _banner.Say(text));
}

sealed class OwnTarget() : Target("prueba")
{
    public override void Open() => Window = Ui.Get(() => { Ui.Own.Show(); return Ui.Own.Handle; });

    // Irse a otra ventana y hacer un clic, como la persona: el corrector tiene que olvidar lo del caso anterior.
    public void Neutral()
    {
        Front();
        Typist.Click(Ui.Get(() => Ui.Own.Neutral.PointToScreen(new Point(Ui.Own.Neutral.Width / 2, Ui.Own.Neutral.Height / 2))));
    }

    public override void Prepare(string field, string before) => Ui.Do(() =>
    {
        var box = Ui.Own.Box(field);
        box.Text = before;
        box.SelectionStart = before.Length;
    });

    public override void Focus(string field)
    {
        Front();
        Ui.Do(() => Ui.Own.Box(field).Focus());
    }

    public override Point PointOf(string field, int n) => Ui.Get(() =>
    {
        var box = Ui.Own.Box(field);
        var p = box.GetPositionFromCharIndex(n);
        return box.PointToScreen(new Point(p.X, p.Y + box.Font.Height / 2));
    });

    public override string Read(string field) => Cases.Clean(Ui.Get(() => Ui.Own.Box(field).Text));
}

// Word y Excel: una instancia nueva por COM, que se cierra sin guardar.
abstract class OfficeTarget(string exe, string progId) : Target(exe)
{
    protected dynamic? App;
    int _pid;

    protected void Create()
    {
        var type = Type.GetTypeFromProgID(progId) ?? throw new NotTested(Exe + " no está instalado");
        var already = Process.GetProcessesByName(Exe).Select(p => p.Id).ToHashSet();
        App = Activator.CreateInstance(type)!;
        var pid = Process.GetProcessesByName(Exe).Select(p => p.Id).Where(id => !already.Contains(id)).ToList();
        if (pid.Count != 1) { App = null; throw new NotTested("no se pudo tener una instancia nueva y propia"); }
        _pid = pid[0];
        App.Visible = true;
    }

    protected void Own(nint window)
    {
        if (Native.Pid(window) != _pid) { App = null; throw new NotTested("la ventana no es de la instancia nueva"); }
        Window = window;
    }

    // Office a veces contesta "estoy ocupado": se reintenta.
    protected static T Retry<T>(Func<T> call)
    {
        for (var i = 0; ; i++)
        {
            try { return call(); }
            catch (COMException) when (i < 20) { Guard.Sleep(150); }
        }
    }

    protected static void Retry(Action call) => Retry(() => { call(); return 0; });

    protected abstract void Quit();

    public override void Dispose()
    {
        if (App == null) return;
        // Quit puede quedarse esperando (una celda en edición, un aviso): no más de 6 s.
        var quit = Task.Run(() => { Quit(); Marshal.FinalReleaseComObject((object)App!); });
        try { quit.Wait(6000); } catch (AggregateException) { }
        App = null;
        try
        {
            using var process = Process.GetProcessById(_pid);
            if (!process.WaitForExit(4000)) process.Kill();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
    }
}

sealed class WordTarget() : OfficeTarget("winword", "Word.Application")
{
    dynamic? _doc;

    public override void Open()
    {
        Create();
        _doc = Retry<object>(() => App!.Documents.Add());
        Own((nint)Retry(() => (int)App!.ActiveWindow.Hwnd));
    }

    public override void Prepare(string field, string before)
    {
        Retry(() => { _doc!.Content.Text = before; });
        Retry(() => { App!.Selection.EndKey(6); });   // wdStory
    }

    public override string Read(string field) => Cases.Clean(Retry(() => (string)_doc!.Content.Text));

    protected override void Quit()
    {
        _doc?.Close(0);     // wdDoNotSaveChanges
        App!.Quit(0);
    }
}

sealed class ExcelTarget() : OfficeTarget("excel", "Excel.Application")
{
    public const int Bar = -2;   // un clic en la barra de fórmulas; cualquier otro va a la celda de arriba
    dynamic? _book, _sheet;
    int _column, _next = 1;
    Point _above, _bar;

    public override void Open()
    {
        Create();
        _book = Retry<object>(() => App!.Workbooks.Add());
        _sheet = Retry<object>(() => _book.Worksheets[1]);
        Own((nint)Retry(() => (int)App!.Hwnd));
    }

    public string AutoComplete() => Retry(() => (bool)App!.EnableAutoComplete) ? "prendido" : "apagado";

    // Una columna por caso: arriba lo que ya había, abajo lo que se escribe. MS: 2026-12-24: "llena": había algo en la misma celda; "hoja": cuatro columnas, para seguir con Tab y Enter.
    public override void Prepare(string field, string before)
    {
        (_column, _next) = (_next, _next + (field == "hoja" ? 4 : 1));
        if (before != "") Retry(() => { _sheet!.Cells[field == "llena" ? 2 : 1, _column].Value2 = before; });
        Retry(() => { _sheet!.Cells[2, _column].Select(); });
        // Dónde hacer clic se mide antes: con una celda abierta Excel no contesta.
        _above = Retry(() =>
        {
            dynamic cell = _sheet!.Cells[1, _column], pane = App!.ActiveWindow.ActivePane;
            return new Point((int)pane.PointsToScreenPixelsX((int)(cell.Left + cell.Width / 2)), (int)pane.PointsToScreenPixelsY((int)(cell.Top + cell.Height / 2)));
        });
        var bar = Native.FindWindowExW(Window, 0, "EXCEL<", null);
        _bar = bar != 0 && Native.GetWindowRect(bar, out var r) ? new(r.Right - 60, (r.Top + r.Bottom) / 2) : default;
    }

    public override Point PointOf(string field, int n) => n != Bar ? _above : _bar != default ? _bar : throw new NotTested("no se encontró la barra de fórmulas");

    string Cell(int row, int column) => Cases.Clean(Retry(() => Convert.ToString((object?)_sheet!.Cells[row, column].Value2) ?? ""));

    public override string Read(string field) => field != "hoja" ? Cell(2, _column)
        : string.Join("\n", Enumerable.Range(0, 16).Select(i => Cell(2 + i / 4, _column + i % 4)).Where(s => s != ""));

    protected override void Quit()
    {
        App!.DisplayAlerts = false;
        _book?.Close(false);
        App.Quit();
    }
}

// Bloc de notas: solo si no hay ninguno abierto, con un archivo temporal propio en su pestaña.
sealed class NotepadTarget : Target
{
    readonly string _file = Path.Combine(Path.GetTempPath(), $"prueba-corrector-{Guid.NewGuid():N}.txt");
    int _pid;
    bool _closedTab;

    public NotepadTarget() : base("notepad") { }

    public override string TitleMustContain => Path.GetFileNameWithoutExtension(_file);

    bool _find;                  // la caja de Buscar quedó abierta
    AutomationElement? _box;

    public override void Open()
    {
        if (Process.GetProcessesByName("Notepad").Length > 0) throw new NotTested("hay un Bloc de notas abierto y no se toca");
        File.WriteAllText(_file, "");
        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { _file } })!.Dispose();
        Window = WaitWindow(w => Native.Title(w).Contains(TitleMustContain) && IsNotepad(Native.Pid(w)));
        _pid = Native.Pid(Window);
    }

    static bool IsNotepad(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName.Equals("Notepad", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    public override void Focus(string field)
    {
        Front();
        if (field != "buscar") return;
        try
        {
            var doc = AutomationElement.FocusedElement.GetRuntimeId();
            Typist.Press((ushort)'F', 0xA2);   // Ctrl+F: Ctrl+B en algunas versiones es negrita
            _find = true;
            Guard.Sleep(500);
            var box = AutomationElement.FocusedElement;
            var info = box.Current;
            if (info.ProcessId != _pid || info.IsPassword || info.ControlType != ControlType.Edit || box.GetRuntimeId().SequenceEqual(doc)
                || !box.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                throw new NotTested("Ctrl+F no llevó el foco a la caja de buscar");
            ((ValuePattern)value).SetValue("");   // recuerda la búsqueda anterior
            _box = box;
        }
        catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { throw new NotTested("no se pudo usar la caja de buscar"); }
    }

    void CloseFind()
    {
        if (!_find) return;
        Front();
        Typist.Press(0x1B);
        _find = false;
        Guard.Sleep(200);
    }

    string ReadFind()
    {
        try
        {
            if (!AutomationElement.FocusedElement.GetRuntimeId().SequenceEqual(_box!.GetRuntimeId())) throw new NotTested("el foco se fue de la caja de buscar");
            var text = ((ValuePattern)_box.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
            CloseFind();
            return Cases.Clean(text);
        }
        catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { throw new NotTested("no se pudo leer la caja de buscar"); }
    }

    public override void Prepare(string field, string before)
    {
        if (before != "") throw new NotTested("sin texto previo en el Bloc de notas");
        CloseFind();    // si quedó abierta, el Ctrl+A de abajo iría ahí
        Front();
        Typist.Press((ushort)'A', 0xA2);
        Typist.Press(0x2E);
    }

    public override string Read(string field)
    {
        if (field == "buscar") return ReadFind();
        var mark = File.GetLastWriteTimeUtc(_file);
        Guard.Sleep(20);
        Typist.Press((ushort)'S', 0xA2);
        for (var i = 0; i < 30 && File.GetLastWriteTimeUtc(_file) == mark; i++) Guard.Sleep(100);
        if (File.GetLastWriteTimeUtc(_file) == mark) throw new NotTested("el Bloc de notas no guardó el archivo");
        Guard.Sleep(100);
        return Cases.Clean(File.ReadAllText(_file));
    }

    public override void Dispose()
    {
        if (_pid == 0) return;
        try
        {
            // Se cierra la pestaña solo si la prueba terminó sola y el archivo quedó guardado.
            if (!Guard.Stop.IsSet && !_closedTab)
            {
                Prepare("doc", "");
                Read("doc");
                Typist.Press((ushort)'W', 0xA2);
                _closedTab = true;
                Thread.Sleep(500);
            }
        }
        catch (Exception e) when (e is NotTested or Stopped or IOException) { }
        if (Native.IsWindow(Window) && Native.Pid(Window) == _pid) Native.PostMessageW(Window, 0x10, 0, 0);   // WM_CLOSE
        if (_closedTab) try { File.Delete(_file); } catch (IOException) { }
    }
}

// MS: 2026-12-23: el chat de la persona consigo misma (WhatsApp Web, Teams), sin saber nada de la página.
// Solo escribe en una caja vacía que no es contraseña, borra lo suyo con Retroceso y manda como mucho dos mensajes.
sealed class HereTarget : Target
{
    readonly string _title;

    public HereTarget(nint window) : base(ExeOf(window))
    {
        Window = window;
        _title = Regex.Replace(Native.Title(window), @"^\(\d+\)\s*", "");   // el contador de no leídos cambia solo
    }

    int[] _box = [];
    int _sent;

    public override string TitleMustContain => _title;

    static string ExeOf(nint window)
    {
        try { using var p = Process.GetProcessById(Native.Pid(window)); return p.ProcessName.ToLowerInvariant(); }
        catch (ArgumentException) { return "?"; }
    }

    public static bool Chosen(long start, long click, long physical, long now) => click >= start && now - Math.Max(click, physical) >= 3000;

    // Por qué no se puede escribir en el elemento con foco, o null. "texts" son lo que dan TextPattern y ValuePattern.
    public static string? Refuse(bool inWindow, bool password, bool editable, params string?[] texts) =>
        !inWindow ? "el foco no está en la ventana de la prueba"
        : password ? "el foco está en una contraseña"
        : !editable || texts.All(t => t == null) ? "el elemento con foco no es una caja de texto"
        : texts.Any(t => t != null && Cases.Clean(t) != "") ? "la caja no está vacía"
        : null;

    // Retroceso de a uno hasta que quede vacía, sin Ctrl+A.
    public static bool Erase(Func<string> read, Action back, int max)
    {
        for (var i = 0; i < max && read() != ""; i++) back();
        return read() == "";
    }

    // Nunca se trae la ventana al frente: si la persona se fue a otra, se frena.
    public override void Focus(string field)
    {
        Guard.Target = Window;
        Guard.TargetTitle = TitleMustContain;
        Guard.BeforeSend();
    }

    public override void Prepare(string field, string before)
    {
        if (before != "") throw new NotTested("sin texto previo en el chat");
        Focus(field);
        _box = Box(empty: true).Id;
    }

    public override string Read(string field) => Box(empty: false).Text;

    // MS: 2026-12-24: cómo se llama la caja con foco, para decirlo en el cartel, o por qué ahí no se escribe.
    public (string? Why, string Name) Look()
    {
        try { return (null, Box(empty: true).Name); }
        catch (NotTested e) { return (e.Message, ""); }
    }

    (int[] Id, string Text, string Name) Box(bool empty)
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            var inside = Inside(element);
            var info = element.Current;
            // La contraseña se descarta antes de pedirle el texto.
            if (!inside || info.IsPassword) throw new NotTested(Refuse(inside, info.IsPassword, false)!);
            var value = element.TryGetCurrentPattern(ValuePattern.Pattern, out var v) ? (ValuePattern)v : null;
            var editable = value?.Current.IsReadOnly != true && (info.ControlType == ControlType.Edit || (info.ControlType == ControlType.Document && value != null));
            var text = editable && element.TryGetCurrentPattern(TextPattern.Pattern, out var t) ? ((TextPattern)t).DocumentRange.GetText(-1) : null;
            var plain = editable ? value?.Current.Value : null;
            if ((empty || !editable) && Refuse(true, false, editable, text, plain) is { } why) throw new NotTested(why);
            return (element.GetRuntimeId(), Cases.Clean(text ?? plain ?? ""), info.Name);
        }
        catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { throw new NotTested("no se pudo leer la caja de texto"); }
    }

    bool Inside(AutomationElement? element)
    {
        for (; element != null && element != AutomationElement.RootElement; element = TreeWalker.RawViewWalker.GetParent(element))
            if (element.Current.NativeWindowHandle is not 0 and var handle) return Native.GetAncestor(handle, 2) == Window;
        return false;
    }

    // Borra solo en la misma caja donde escribió.
    bool Clear(int typed) => Erase(() => Box(empty: false).Text, () =>
    {
        if (!Box(empty: false).Id.SequenceEqual(_box)) throw new NotTested("el foco se fue a otra caja: quedó texto de la prueba sin borrar");
        Typist.Press(0x08);
        Guard.Sleep(typed > 60 ? 25 : 150);   // el primero deshace una corrección, y eso tarda más; con cien palabras no se nota
    }, typed + 10);

    // Lo leído solo se compara: nunca se guarda.
    public Result Play(Case test, int ms, string? note)
    {
        var sends = test.Steps.Count > 0 && test.Steps[^1].Kind == "enter";
        var steps = sends ? test.Steps[..^1] : test.Steps;
        if (steps.Any(s => s.Kind is not ("char" or "altgr" or "shiftenter" or "back" or "pause"))) throw new NotTested("en el chat solo se escribe, y el Enter va al final");
        if (sends && _sent >= 2) throw new NotTested("ya se mandaron dos mensajes");
        var expected = Cases.Clean(sends ? test.Expected.Trim('[', ']') : test.Expected);
        foreach (var step in steps) Typist.Type(step, ms);
        Guard.Sleep(ms == 0 ? 800 : 300);
        var typed = $"se escribió \"{string.Concat(steps.Select(s => s.Kind == "shiftenter" ? "\\n" : s.Kind is "char" or "altgr" ? s.C.ToString() : ""))}\"; lo leído no se guarda";
        var ok = Cases.Matches(expected, Read("aca"));
        if (ok && sends)
        {
            _sent++;
            Typist.Type(test.Steps[^1], ms);
            Guard.Sleep(1500);
            if (Read("aca") == "") return new(test.Name, "aca", "aca", "bien", test.Expected, Note: $"mandado: mirá en el chat que diga \"{expected.Replace("\n", "\\n")}\"");
            (ok, typed) = (false, "después del Enter la caja no quedó vacía");
        }
        if (!Clear(steps.Count)) return new(test.Name, "aca", "aca", "mal", test.Expected, Note: "no se pudo borrar todo lo escrito");
        return new(test.Name, "aca", "aca", ok ? "bien" : "mal", test.Expected, Note: ok ? note : typed);
    }
}
