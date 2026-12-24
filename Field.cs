using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Corrector;

enum Why { On, Paused, Looking, NoField, Filled, Password, Silent, Elevated, Excluded, FullScreen, Address, Code, Slow }

sealed record Spot(nint Window, string Exe, string Name, Why Why, Edge Edge, bool Autocompletes, bool NoArrows)
{
    public bool Limited { get; init; }   // puede tener un máximo de letras
    public bool Sheet { get; init; }     // hay celdas: una fórmula no se toca, y Enter pasa a otra
    public bool Forced { get; init; }    // no dice en qué campo está el cursor, o es pantalla completa: se corrige solo porque la persona lo prendió
    public bool List => Autocompletes && Limited;   // una caja con lista de una página, como un buscador: ahí no se corrige
    public bool Page => NoArrows && !Sheet;   // una página o un programa hecho con una, como Teams
}

// Lo que la persona cambió de las listas de fábrica, por nombre de exe: los que agregó y los que volvió a prender.
sealed record Exclusions(IReadOnlySet<string> Added, IReadOnlySet<string> Allowed)
{
    public static readonly Exclusions None = new(new HashSet<string>(), new HashSet<string>());
}

// El programa de adelante. Exe va siempre en minúscula y con ".exe".
sealed record Host(string Exe, string Name, bool Elevated);

// Lo que el programa contó del elemento con el foco. Acá nunca va texto de la persona, ni siquiera por un momento.
sealed record Element(int Type, string Class, string Id, string Framework, bool? Password)
{
    public const int ComboBox = 50003, Edit = 50004, ListItem = 50007, List = 50008, Text = 50020, Custom = 50025, Group = 50026, DataItem = 50029, Document = 50030, Window = 50032, Pane = 50033;

    public string Key { get; init; } = "";          // el identificador que le da Windows mientras existe
    public double[] Box { get; init; } = [];        // izquierda, arriba, ancho, alto
    public bool Enabled { get; init; } = true;
    public bool? ValueReadOnly { get; init; }       // null: no lo dice
    public bool? TextReadOnly { get; init; }
    public bool Writes { get; init; }               // el navegador le da los patrones de texto que guarda para donde se escribe
    public bool Chooses { get; init; }              // se elige de una lista, no se escribe
    public bool Revealed { get; init; }             // antes fue una contraseña y ahora se muestra
    public Edge Edge { get; init; } = Edge.Unknown;

    public bool Web => Framework is "Chrome" or "Gecko" || Class.StartsWith("Chrome_") || Class.StartsWith("Mozilla");
}

// Qué programa y qué campo hay adelante. Un hilo hace todas las preguntas y deja la respuesta en Now.
//
// MS: 2026-12-23: se usa CUIAutomation8 a mano y no System.Windows.Automation porque esa no deja poner un límite de tiempo:
// un programa colgado frenaría al hilo hasta 20 segundos por pregunta. Con IUIAutomation2 cada pregunta vuelve sola.
sealed class Field : IDisposable
{
    // ---- Listas de fábrica ----

    public const string Consoles = "Terminales y consolas", Editors = "Editores de código";

    // Apagados de entrada; la persona los puede prender.
    public static readonly (string Group, (string Exe, string Name)[] Programs)[] Excluded =
    [
        (Consoles,
        [
            ("windowsterminal.exe", "Terminal de Windows"), ("openconsole.exe", "OpenConsole"), ("conhost.exe", "Consola de Windows"), ("cmd.exe", "Símbolo del sistema"),
            ("powershell.exe", "Windows PowerShell"), ("pwsh.exe", "PowerShell"), ("wsl.exe", "WSL"), ("mintty.exe", "Git Bash"),
            ("conemu.exe", "ConEmu"), ("conemu64.exe", "ConEmu"), ("cmder.exe", "Cmder"), ("alacritty.exe", "Alacritty"), ("wezterm-gui.exe", "WezTerm"),
            ("hyper.exe", "Hyper"), ("tabby.exe", "Tabby"), ("warp.exe", "Warp"), ("putty.exe", "PuTTY"), ("kitty.exe", "KiTTY"),
            ("mobaxterm.exe", "MobaXterm"), ("securecrt.exe", "SecureCRT"), ("xshell.exe", "Xshell"), ("termius.exe", "Termius"),
        ]),
        (Editors,
        [
            ("code.exe", "Visual Studio Code"), ("code - insiders.exe", "Visual Studio Code Insiders"), ("vscodium.exe", "VSCodium"), ("cursor.exe", "Cursor"),
            ("windsurf.exe", "Windsurf"), ("antigravity.exe", "Antigravity"), ("kiro.exe", "Kiro"), ("trae.exe", "Trae"), ("zed.exe", "Zed"),
            ("devenv.exe", "Visual Studio"), ("ssms.exe", "SQL Server Management Studio"), ("azuredatastudio.exe", "Azure Data Studio"),
            ("notepad++.exe", "Notepad++"), ("sublime_text.exe", "Sublime Text"), ("powershell_ise.exe", "PowerShell ISE"),
            ("idea64.exe", "IntelliJ IDEA"), ("pycharm64.exe", "PyCharm"), ("webstorm64.exe", "WebStorm"), ("phpstorm64.exe", "PhpStorm"), ("rider64.exe", "Rider"),
            ("clion64.exe", "CLion"), ("goland64.exe", "GoLand"), ("rubymine64.exe", "RubyMine"), ("rustrover64.exe", "RustRover"), ("datagrip64.exe", "DataGrip"),
            ("studio64.exe", "Android Studio"), ("eclipse.exe", "Eclipse"), ("netbeans64.exe", "NetBeans"), ("atom.exe", "Atom"), ("gvim.exe", "Vim"),
            ("nvim-qt.exe", "Neovim"), ("emacs.exe", "Emacs"), ("uedit64.exe", "UltraEdit"), ("editplus.exe", "EditPlus"), ("textpad.exe", "TextPad"),
            ("geany.exe", "Geany"), ("qtcreator.exe", "Qt Creator"), ("codeblocks.exe", "Code::Blocks"), ("bds.exe", "Delphi"), ("arduino ide.exe", "Arduino IDE"),
            ("rstudio.exe", "RStudio"), ("scite.exe", "SciTE"), ("linqpad8.exe", "LINQPad"), ("dbeaver.exe", "DBeaver"), ("heidisql.exe", "HeidiSQL"),
            ("postman.exe", "Postman"), ("insomnia.exe", "Insomnia"),
        ]),
        ("Escritorio remoto",
        [
            ("mstsc.exe", "Conexión a Escritorio remoto"), ("msrdc.exe", "Escritorio remoto"), ("msrdcw.exe", "Escritorio remoto"), ("rdclient.windows.exe", "Escritorio remoto"),
            ("windows365.exe", "Windows App"), ("quickassist.exe", "Asistencia rápida"), ("rdcman.exe", "RDCMan"), ("mremoteng.exe", "mRemoteNG"),
            ("remotedesktopmanager.exe", "Remote Desktop Manager"), ("teamviewer.exe", "TeamViewer"), ("anydesk.exe", "AnyDesk"), ("rustdesk.exe", "RustDesk"),
            ("parsecd.exe", "Parsec"), ("vncviewer.exe", "VNC Viewer"), ("tvnviewer.exe", "TightVNC"), ("supremo.exe", "Supremo"), ("strwinclt.exe", "Splashtop"),
            ("wfica32.exe", "Citrix"), ("cdviewer.exe", "Citrix"), ("vmware-view.exe", "Horizon"), ("scrcpy.exe", "scrcpy"),
        ]),
        ("Máquinas virtuales",
        [
            ("virtualboxvm.exe", "VirtualBox"), ("virtualbox.exe", "VirtualBox"), ("vmware.exe", "VMware Workstation"), ("vmplayer.exe", "VMware Player"),
            ("vmconnect.exe", "Hyper-V"), ("windowssandboxclient.exe", "Windows Sandbox"), ("windowssandboxremotesession.exe", "Windows Sandbox"),
            ("qemu-system-x86_64.exe", "QEMU"), ("remote-viewer.exe", "Virt Viewer"), ("hd-player.exe", "BlueStacks"),
        ]),
    ];

    // Acá no se corrige nunca y no se puede prender.
    public static readonly (string Exe, string Name)[] Vaults =
    [
        ("1password.exe", "1Password"), ("bitwarden.exe", "Bitwarden"), ("keepass.exe", "KeePass"), ("keepassxc.exe", "KeePassXC"), ("lastpass.exe", "LastPass"),
        ("dashlane.exe", "Dashlane"), ("nordpass.exe", "NordPass"), ("protonpass.exe", "Proton Pass"), ("enpass.exe", "Enpass"),
        ("keeperpasswordmanager.exe", "Keeper"), ("robotaskbaricon.exe", "RoboForm"), ("identities.exe", "RoboForm"), ("pwsafe.exe", "Password Safe"),
        ("buttercup.exe", "Buttercup"), ("credentialuibroker.exe", "Seguridad de Windows"), ("consent.exe", "Control de cuentas de usuario"),
        ("logonui.exe", "Inicio de sesión de Windows"), ("lockapp.exe", "Pantalla de bloqueo"),
    ];

    // MS: 2026-12-23: la barra de direcciones no es un programa, pero se prende igual que un grupo: este nombre va entre los que la persona prendió.
    public const string Bar = "barra de direcciones";
    static bool Omnibox(Element? e) => e is { Class: "OmniboxViewViews" } or { Id: "urlbar-input" };

    // ---- Decisiones, sin ventanas ----

    // Lo que ya se sabe antes de preguntar por el campo. On: hay que preguntar.
    public static Why Gate(Host host, Exclusions exclusions, bool slow, Func<bool> fullScreen)
    {
        bool In(IEnumerable<string> list) => list.Contains(host.Exe, StringComparer.OrdinalIgnoreCase);
        return host.Exe == "" ? Why.Looking
            : host.Elevated ? Why.Elevated
            : In(Vaults.Select(p => p.Exe)) ? Why.Excluded
            // MS: 2026-12-23: antes que lo apagado a mano: un juego apagado en su ventana necesitaba dos clics para prenderse a pantalla completa.
            : fullScreen() && !In(exclusions.Allowed) ? Why.FullScreen
            : In(exclusions.Added) ? Why.Excluded
            : In(Excluded.SelectMany(g => g.Programs).Select(p => p.Exe)) && !In(exclusions.Allowed) ? Why.Excluded
            : slow ? Why.Slow
            : Why.On;
    }

    // Una contraseña que se muestra desde el principio no se anuncia como tal; a veces el nombre interno del campo lo delata.
    static readonly Regex Secret = new("(?i:passw|passphrase|passcode|contrase|pwd|clave)|(?<![A-Za-z])(?i:pass)(?![A-Za-z])|[a-z]Pass(?![a-z])", RegexOptions.CultureInvariant);
    // En la etiqueta, la palabra entera: "Escribe a Ana Clavero" es un chat.
    static readonly Regex SecretLabel = new(@"(?i)contrase|passw|passphrase|passcode|pwd|(?<!\p{L})pass(?!\p{L})|frase (secreta|de recuperaci)|recovery phrase", RegexOptions.CultureInvariant);
    // MS: 2026-12-23: aparte, porque en un cuadro de varios renglones es otra cosa: "Puntos clave de la reunión".
    static readonly Regex KeyLabel = new(@"(?i)(?<!\p{L})claves?(?!\p{L})", RegexOptions.CultureInvariant);
    static readonly Regex Cell = new(@"^[A-Z]{1,3}\d{1,7}$", RegexOptions.CultureInvariant);

    // bar: la persona prendió la barra de direcciones.
    public static (Why Why, Edge Edge) Decide(string exe, Element? e, bool bar = false)
    {
        if (e == null) return (Why.Looking, Edge.Unknown);
        if (e.Password == true || e.Revealed || Secret.IsMatch(e.Id) || Secret.IsMatch(e.Class)) return (Why.Password, Edge.Unknown);

        // La grilla de Excel no es un campo de texto, pero lo que se escribe entra en la celda y empieza de cero.
        if (exe == "excel.exe")
        {
            if (e.Class == "EXCEL7" || e.Class.StartsWith("XLSpreadsheet") || (e.Type == Element.DataItem && Cell.IsMatch(e.Id))) return (Why.On, Edge.Start);
            if (e.Class == "EXCEL6") return (Why.On, e.Edge);   // la celda ya abierta
        }
        var word = e.Class == "_WwG";   // la hoja de Word y el cuerpo de los correos de Outlook
        if (e.Password == null && !word) return (Why.Looking, Edge.Unknown);

        // MS: 2026-12-23: en el Explorador se escriben rutas (Ejecutar, la barra) y nombres de archivo.
        if ((Omnibox(e) && !bar) || (exe == "explorer.exe" && e.Type == Element.Edit)) return (Why.Address, Edge.Unknown);
        // MS: 2026-12-23: la caja Buscar del Bloc de notas nuevo junta letras igual que la hoja, y no tiene cómo pedirle el cambio sin teclas.
        if (exe == "notepad.exe" && e.Framework == "XAML") return (Why.NoField, Edge.Unknown);
        foreach (var name in e.Class.Split(' '))
            if (name is "inputarea" or "native-edit-context" or "cm-content" or "ace_text-input" or "xterm-helper-textarea" || name.StartsWith("CodeMirror") || name.Contains("monaco"))
                return (Why.Code, Edge.Unknown);

        if (e.Web)
        {
            if (e.Type is Element.Edit or Element.Document or Element.Group or Element.ComboBox && e.ValueReadOnly == false && !e.Chooses && e.Enabled
                && (e.Writes || e.Type != Element.ComboBox)) return (Why.On, e.Edge);   // en un <select> una letra elige otra opción
            // MS: 2026-12-23: un contenteditable sin role="textbox" no trae ValuePattern; lo delatan los patrones de texto. Los enlaces y botones de adentro
            // también los tienen, por eso la lista de tipos. El que mide un par de píxeles es el que esconden las páginas que dibujan en un lienzo para
            // recibir las teclas: ahí una letra puede ser un atajo.
            if (e.Type is Element.Group or Element.Document or Element.Text or Element.List or Element.ListItem or Element.DataItem && e.Writes
                && e.ValueReadOnly != true && !e.Chooses && e.Enabled && e.Box is not ([_, _, <= 4, _] or [_, _, _, <= 4])) return (Why.On, e.Edge);
            // La página entera o la ventana: todavía no contestó por el campo.
            return (e.Type is 0 or Element.Document or Element.Pane or Element.Window ? Why.Looking : Why.NoField, Edge.Unknown);
        }

        if (!e.Enabled) return (Why.NoField, Edge.Unknown);
        if (word || e.Type is Element.Edit or Element.Document)
        {
            var locked = word ? e.TextReadOnly ?? e.ValueReadOnly : e.TextReadOnly == true ? true : e.ValueReadOnly ?? e.TextReadOnly;
            // En la lectura de un correo de Outlook, un Retroceso archiva: ahí hace falta que diga que se puede escribir.
            return locked switch
            {
                // MS: 2026-12-23: las ventanas Abrir, Guardar y Elegir carpeta corren adentro de cada programa. 1148, 1001 y 1152, el nombre; 41477, la ruta (mirado en Windows 11 26200).
                false => e is { Class: "Edit", Id: "1148" or "1001" or "1152" or "41477" } ? (Why.Address, Edge.Unknown) : (Why.On, e.Edge),
                true => (Why.NoField, Edge.Unknown),
                null => word && exe == "winword.exe" ? (Why.On, e.Edge) : (Why.Silent, Edge.Unknown),
            };
        }
        // MS: 2026-12-23: la Terminal de Windows es un texto y no avisa cuando se pide una clave: queda como los que no lo dicen, para que se pueda prender.
        return (exe != "explorer.exe" && e.Type is 0 or Element.Custom or Element.Pane or Element.Window || e.Class == "TermControl" ? Why.Silent : Why.NoField, Edge.Unknown);
    }

    // Si alcanza con que la persona haya prendido un programa que no dice en qué campo está el cursor.
    // MS: 2026-12-23: mientras no contestó nada, no: puede estar arrancando con el cursor en una contraseña.
    internal static bool Trust(Why why, Element? e) => why is Why.Silent or Why.Looking && e is { Web: false, Password: not true };

    // Una celda abierta en Excel, en Google Sheets o en Excel en la web. MS: 2026-12-23: la barra de fórmulas de Google Sheets es otro elemento: tiene la clase de la celda y no el id.
    static bool Sheet(Element e) => e.Class == "EXCEL6" || (e.Web && (e.Class.Split(' ').Contains("cell-input") || e.Id is "waffle-rich-text-editor" or "gridKeyboardContentEditable" || e.Id.EndsWith("gridKeyboardInput")));

    // MS: 2026-12-23: los ComboBox de las páginas, como el buscador de Google, pueden completar solos lo que se escribe, igual que las celdas.
    // Las flechas en Excel cambian de celda, y en una página no siempre mueven el cursor. Medido: Firefox se frena una vez en cada renglón partido, y
    // CKEditor (Teams) en Chrome borra antes de enterarse de que se movió. El cambio caía en otro lugar.
    internal static Spot Place(nint window, Host host, Why why, Edge edge, Element? e)
    {
        var cells = host.Exe == "excel.exe" || (e != null && Sheet(e));
        return new(window, host.Exe, host.Name, why, edge, cells || e is { Web: true, Type: Element.ComboBox } || Omnibox(e), cells || e is { Web: true } || Browser(window)) { Limited = Limits(e), Sheet = cells };
    }

    // Un cuadro de texto puede tener un máximo, y los de varios renglones que no son de una página dicen que son un documento. Las celdas no, y ahí la primera letra cambia el campo sin que sea otro. La barra de direcciones tampoco.
    // MS: 2026-12-23: en una terminal prendida a mano, ssh y sudo piden la clave sin mostrarla: igual que donde hay un máximo, se corrige solo lo que se ve.
    // TermControl es la Terminal de Windows, y Text Area la consola clásica.
    internal static bool Limits(Element? e) => Console(e) || e is { Type: Element.Edit or Element.ComboBox, ValueReadOnly: false } && !Sheet(e) && !Omnibox(e)
        || e is { Type: Element.Document, ValueReadOnly: false, Web: false } and not { Class: "_WwG" or "RichEditD2DPT" };

    static bool Console(Element? e) => e is { Class: "TermControl" } or { Id: "Text Area" };

    // MS: 2026-12-23: una celda que ya tenía algo puede ser una fórmula, y RAIZ o INDICE van sin tilde: solo se corrige la que se empezó a escribir vacía.
    // before: el campo de antes, si nadie movió nada.
    internal static bool Reopened(Element? e, Edge edge, Spot? before) =>
        e != null && Sheet(e) && edge != Edge.Start && before is not { Why: Why.On, Sheet: true, Edge: Edge.Start };

    // before: hasta 40 letras antes del cursor, o null si no se sabe. all: antes de eso no hay nada más.
    // cell: en una planilla, un renglón de una fórmula larga no es una celda vacía.
    public static Edge EdgeOf(string? before, bool all, bool cell = false)
    {
        if (before == null || (cell && before != "")) return Edge.Unknown;
        const string lines = "\n\r\v\f\a\u2028\u2029";   // \a: fin de celda en las tablas de Word
        var text = before.TrimEnd('\u200B', '\uFEFF');
        if (text == "") return all ? Edge.Start : Edge.Unknown;
        if (lines.Contains(text[^1])) return Edge.Start;
        if (!char.IsWhiteSpace(text[^1]))
            // Pegado a uno de estos puede ser la mitad de una dirección, un archivo o una palabra con guion.
            return char.IsLetterOrDigit(text[^1]) || char.IsSurrogate(text[^1]) || ".@/\\_-'’:#&+=~".Contains(text[^1]) ? Edge.Unknown : Edge.Boundary;

        int end = text.Length;
        while (end > 0 && char.IsWhiteSpace(text[end - 1])) if (lines.Contains(text[--end])) return Edge.Start;
        if (end == 0) return all ? Edge.Start : Edge.Boundary;
        text = text[..end].TrimEnd('"', '”', '»', ')', '\'');
        if (text.EndsWith('?') || text.EndsWith('!')) return Edge.Start;
        if (!text.EndsWith('.')) return Edge.Boundary;
        // "Av. ", "etc. ", "1. " y "... " no cierran seguro una oración.
        int letters = text.Reverse().Skip(1).TakeWhile(char.IsLetter).Count();
        return letters > 3 ? Edge.Start : Edge.Boundary;
    }

    // Vacío, o con el texto de ayuda informado como si fuera contenido.
    public static bool Empty(string value, params string?[] hints)
    {
        static string Bare(string s) => s.Trim().Trim('\u200B', '\uFEFF', '\uFFFC').Trim();
        var text = Bare(value);
        return text == "" || hints.Any(h => h != null && Bare(h) == text);
    }

    // MS: 2026-12-23: al mostrar una contraseña con el ojito, la página la convierte en un campo común, a veces en otro elemento.
    // Se la reconoce por el identificador, el nombre interno o porque está justo en el mismo lugar. Equivocarse acá solo cuesta no corregir.
    public static bool SameField(Element a, Element b) =>
        (a.Key != "" && a.Key == b.Key)
        || (a.Id != "" && a.Id == b.Id)
        || (a.Box is [_, _, > 0, > 0] && b.Box.Length == 4 && a.Box.Zip(b.Box).All(p => Math.Abs(p.First - p.Second) <= 3));

    // ---- El hilo que pregunta ----

    // MS: 2026-12-23: la tecla o el clic avisan ANTES de llegar al programa. Se espera un poco, y si la respuesta es "el mismo campo"
    // se confirma con otra pregunta: puede ser que el programa todavía no haya movido el foco a la contraseña.
    const int Settle = 40, Confirm = 60, Recheck = 300, Forever = -1;
    static readonly int[] Retries = [10, 20, 40, 80, 160, 320, 640, 1200];

    // Cuándo mirar si lo escrito quedó en el campo. MS: 2026-12-23: medido con editores de verdad, Chrome y Firefox lo muestran a los 10 a 40 ms y en el peor
    // caso a los 115. Desde la mirada Late, si no está, no está; se sigue mirando por si el programa anda lento.
    static readonly int[] Looks = [30, 40, 80, 160, 320, 640];
    static int Late(int open) => open > 0 ? 1 : 2;   // con una letra no se espera al peor caso: la tecla que cierra puede venir enseguida
    const int Urgent = -1;                           // en lugar de la vuelta: el gancho está esperando

    internal sealed record Answer(Spot Spot, Element? Element);
    sealed record State(Spot Spot, bool Moved);   // Moved: lo pidió Look, no alcanza con que el foco no haya cambiado

    static readonly Spot Nothing = new(0, "", "", Why.Looking, Edge.Unknown, false, false);

    volatile State _state = new(Nothing, false);
    volatile bool _stop, _doubt;   // _doubt: el pedido es de Doubt y no de See
    volatile Shot? _shot;
    volatile Exclusions _exclusions = Exclusions.None;
    volatile HashSet<string> _slow = [];   // no se modifica: se cambia entero
    volatile Shot? _urgent;                // la que el gancho está esperando que se vea
    volatile bool _mute;                   // el campo no deja ver lo que tiene
    volatile bool _wrote;                  // se escribió algo en esta ventana desde el último Look
    readonly AutoResetEvent _wake = new(false), _news = new(false);   // para este hilo, y para el gancho que espera
    readonly Func<Answer>? _fake;          // para las pruebas: contesta en lugar de Windows
    Thread? _thread;

    // Solo del hilo que pregunta.
    Answer _last = new(Nothing, null);
    Spot _announced = Nothing;
    Element? _seen;
    int _tries;
    bool _confirmed, _rechecked;
    readonly Stopwatch _clock = new();
    Shot? _comparing;
    int _look, _open;
    bool _matched;
    (nint Window, int Process, Host Host)? _host;
    readonly List<(nint Window, Element Element)> _passwords = [];
    IAutomation? _uia;
    ICacheRequest? _cache;
    ITreeWalker? _shown, _typed, _inside;  // para buscar algo escrito adentro de un campo, solo lo que se puede editar, y cualquier cosa en Firefox

    internal Func<string?>? FakeText;      // para las pruebas: lo que hay antes del cursor

    public Field() { }
    internal Field(Func<Answer> fake) => _fake = fake;

    public Spot Now => _state.Spot;

    // Desde el hilo del campo y solo cuando algo cambió de verdad: quien escuche no puede tardar.
    // MS: 2026-12-23: va con lo que cambió, porque cuando la pantalla lo atiende Now ya puede ser otra cosa.
    public event Action<Spot>? Changed;

    public Exclusions Exclusions
    {
        get => _exclusions;
        set { _exclusions = value; Doubt(false); }
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Campo" };
        _thread.SetApartmentState(ApartmentState.MTA);
        Doubt(false);   // antes de que el hilo pregunte: si no, su primera respuesta puede quedar tapada
        _thread.Start();
    }

    public void Look() => Doubt(true);

    // La tecla de esa foto está llegando al programa. MS: 2026-12-23: Word, Outlook, Excel y el Bloc de notas cambian palabras por su cuenta y hay campos
    // que no aceptan más letras: lo que no se vio en el campo no se toca.
    public void See(Shot shot)
    {
        _shot = shot;
        _wrote = true;
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    // Las dos que siguen son para el gancho, que puede esperar solo un momento.

    // Con una corrección lista y sin haber visto en el campo lo que hace falta: mirar ya. Falso: puede no haber entrado, así que no se corrige.
    public bool Check(Shot shot, int milliseconds)
    {
        var spot = Now;
        _urgent = shot;
        Until(() => _mute || shot.Ready(spot.Limited) || !ReferenceEquals(Now, spot), milliseconds);
        _urgent = null;
        return shot.Allows(spot.Limited);   // MS: 2026-12-23: aunque parezca mudo: una página ocupada también tarda en mostrar la primera letra
    }

    // El foco avisó y todavía no se sabe de qué campo. Si lo pidió Look (un clic, Tab) no se espera: lo de antes ya no sirve.
    // MS: 2026-12-23: en una planilla sí: si la primera letra se escribe sin saber qué celda es, después parece una que ya tenía algo.
    public bool Settled(int milliseconds) => Until(() => _state is not { Spot.Why: Why.Looking } s || (s.Moved && !s.Spot.Sheet), milliseconds) && Now.Why != Why.Looking;

    bool Until(Func<bool> done, int milliseconds)
    {
        if (done()) return true;
        var start = Stopwatch.GetTimestamp();
        try { _wake.Set(); } catch (ObjectDisposedException) { return false; }
        do
        {
            var left = milliseconds - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (left <= 0 || !_news.WaitOne(left)) return false;
        }
        while (!done());
        return true;
    }

    public void Block(string exe)
    {
        HashSet<string> old;
        do old = _slow; while (Interlocked.CompareExchange(ref _slow, [.. old, exe.ToLowerInvariant()], old) != old);
        Doubt(false);
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _state = new(Nothing, false);
        _wake.Set();
        // Si justo está esperando a otro programa, el hilo termina solo cuando venza la pregunta.
        if (_thread == null || (_thread != Thread.CurrentThread && _thread.Join(3000))) _wake.Dispose();
    }

    // Desde acá no se corrige hasta tener una respuesta posterior: la que esté en camino ya no vale, porque _state es otro.
    void Doubt(bool moved)
    {
        State old;
        do old = _state; while (Interlocked.CompareExchange(ref _state, new(old.Spot with { Why = Why.Looking, Edge = Edge.Unknown }, moved || old.Moved), old) != old);
        if (moved) _wrote = false;
        _doubt = true;
        _news.Set();
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    void Run()
    {
        nint front = 0, focus = 0;
        WinEvent heard = Heard;
        try
        {
            if (_fake == null)
            {
                Errors.Safe(Connect);
                front = SetWinEventHook(3, 3, 0, heard, 0, 0, 0);             // EVENT_SYSTEM_FOREGROUND, fuera de proceso
                focus = SetWinEventHook(0x8005, 0x8005, 0, heard, 0, 0, 0);   // EVENT_OBJECT_FOCUS
            }
            var time = Stopwatch.StartNew();
            long At(int wait) => wait == Forever ? long.MaxValue : time.ElapsedMilliseconds + wait;
            for (long step = 0, look = At(Forever); ;)   // cuándo toca preguntar por el campo y cuándo comparar lo escrito
            {
                var next = Math.Min(step, look);
                var urgent = _urgent;
                var asked = Wait(urgent != null ? 0 : next == long.MaxValue ? Forever : (int)Math.Max(0, next - time.ElapsedMilliseconds));
                if (_stop) return;
                if (asked)
                {
                    if (_doubt)
                    {
                        _doubt = false;   // antes de leer _state: si justo entra otro pedido, se ve el nuevo
                        _tries = 0;
                        _confirmed = _rechecked = false;
                        _clock.Restart();
                        step = At(_state.Moved ? Settle : 0);
                    }
                    // MS: 2026-12-23: se saca de acá: que lo escrito no quede hasta la próxima palabra, que pueden ser horas.
                    // Con la misma palabra se sigue esperando la letra más vieja que falta ver: así, escribir rápido no posterga la respuesta.
                    if (Interlocked.Exchange(ref _shot, null) is { } shot && Wanted(shot) && (shot != _comparing || _open == 0 || shot.Open < _open))
                    {
                        shot.Seen = true;
                        (_comparing, _open, _look) = (shot, Limits(_last.Element) ? shot.Open : 0, 0);
                        look = At(Looks[0]);
                    }
                    continue;
                }
                if (urgent != null)
                {
                    try { Glance(urgent); }
                    catch (Exception e) { Errors.Log(e); _urgent = null; }
                    continue;
                }
                var stepping = step <= look;
                int wait;
                try { wait = stepping ? Step() : Compare(); }
                catch (Exception e) { Errors.Log(e); wait = 1000; }
                if (stepping) { step = At(wait); continue; }
                look = At(wait);
                if (wait == Forever) _comparing = null;
            }
        }
        catch (Exception e) { Errors.Log(e); _state = new(Now with { Why = Why.Silent }, false); }
        finally
        {
            if (front != 0) UnhookWinEvent(front);
            if (focus != 0) UnhookWinEvent(focus);
            GC.KeepAlive(heard);
            if (_cache != null) Marshal.ReleaseComObject(_cache);
            if (_uia != null) Marshal.ReleaseComObject(_uia);
        }
    }

    // Verdadero: hay un pedido nuevo. Falso: venció el tiempo.
    bool Wait(int milliseconds)
    {
        var handle = _wake.SafeWaitHandle.DangerousGetHandle();
        while (true)
            switch (MsgWaitForMultipleObjectsEx(1, in handle, milliseconds, 0x4FF, 4))   // QS_ALLINPUT, MWMO_INPUTAVAILABLE
            {
                case 0: return true;
                case 1: Pump(); break;
                case 258: return false;
                default: throw new System.ComponentModel.Win32Exception();
            }
    }

    // Los avisos de Windows se entregan acá adentro, llamando a Heard.
    static void Pump() { while (PeekMessage(out var message, 0, 0, 0, 1)) DispatchMessage(in message); }

    void Heard(nint hook, uint what, nint window, int item, int child, uint thread, uint time) => Errors.Safe(() =>
    {
        // Al escribir la primera letra en una celda, Excel abre el editor de la celda: es el mismo lugar y no hay que olvidarla.
        // MS: 2026-12-23: avisa también por otras ventanas suyas; lo que vale es que el cursor haya quedado en ese editor.
        const string cell = "EXCEL6";
        if (what == 0x8005 && _wrote && Now is { Why: Why.On, Sheet: true, Edge: Edge.Start } spot && (ClassOf(window) == cell || Keyboard.RealFocused(spot.Window).Class == cell)) return;
        if (Corrector.Log.On) Corrector.Log.Line($"foco {what:X} clase={Short(ClassOf(window), 60)}");
        Doubt(false);
    });

    // Una pregunta. Devuelve cuánto esperar hasta la próxima si nadie pide nada antes.
    int Step()
    {
        var asking = _state;
        var quiet = asking.Spot.Why != Why.Looking;
        var answer = (_fake ?? Ask)();
        Pump();   // si el foco cambió mientras contestaban, el aviso está en la cola y esta respuesta ya no vale
        _seen = answer.Element;
        // MS: 2026-12-23: mientras se pregunta el estado es Looking; se compara con el último campo que se supo, que sigue siendo el mismo si nadie se movió.
        // Y que antes estuviera vacía vale solo si lo que hay ahora lo escribió la persona: la celda puede abrirse tarde, o venir de otra ventana.
        if (answer.Spot.Window != _last.Spot.Window) _wrote = false;
        if (answer.Spot.Why == Why.On && Reopened(answer.Element, answer.Spot.Edge, asking.Moved || !_wrote ? null : _last.Spot)) answer = answer with { Spot = answer.Spot with { Why = Why.Filled } };

        if (answer.Spot.Why == Why.Looking)
        {
            var giveUp = _tries == Retries.Length || _clock.ElapsedMilliseconds > 5000;
            // MS: 2026-12-23: si lo único que contesta es la página entera, el cursor no está en ningún campo: fue un clic en el fondo.
            var given = answer.Element is { Web: true } ? Why.NoField : Why.Silent;
            answer = answer with { Spot = answer.Spot with { Why = giveUp ? given : Why.Looking } };
            if (!giveUp)
            {
                Publish(answer.Spot, asking, asking.Moved);
                return Retries[_tries++];
            }
        }

        var same = Same(_last, answer);
        if (quiet && same) return Forever;
        // MS: 2026-12-23: después de Tab una planilla web puede tardar en vaciar la celda, y lo de la anterior parece algo que ya estaba: también se confirma.
        if (asking.Moved && (same || answer.Spot is { Sheet: true, Why: Why.Filled }) && !_confirmed) { _confirmed = true; return Confirm; }
        // El foco avisó pero es el mismo campo y nadie tocó nada: vuelve el mismo objeto, así no se pierde lo que se recordaba.
        if (same && !asking.Moved) answer = answer with { Spot = _last.Spot };
        else _mute = false;   // antes de publicar: el gancho ya lo va a usar
        if (!Publish(answer.Spot, asking, false)) return Forever;   // hay otro pedido esperando
        _last = answer;
        if (_rechecked) return Forever;
        _rechecked = true;
        return Recheck;   // una más, callada, por si el programa movió el foco tarde o sin avisar
    }

    // Cada foto se mira una vez, y con cada letra solo donde puede haber un máximo. La vacía, solo en las páginas: en Excel la primera letra abre la celda,
    // y ahí el campo cambia sin que sea otro.
    bool Wanted(Shot shot) => Limits(_last.Element) || !shot.Seen && (shot.Text != "" || _last.Element is { Web: true });

    // Compara lo que se recuerda con lo que hay antes del cursor. Pregunta otra vez por el campo: si el foco se movió sin avisar, acá se descubre. Falso: era otro.
    bool Read(Shot shot, int look, int open)
    {
        var asking = _state;
        _matched = false;
        if (asking.Spot.Why != Why.On) return true;
        var answer = _fake?.Invoke() ?? Ask(shot, look, open);
        if (FakeText != null) Judge(shot.Compare(FakeText() ?? "", look >= Late(open), open), shot, look, open);
        Pump();
        // Sin respuesta puede estar ocupado: eso no es otro campo.
        if (_state != asking || Same(_last, answer) || (answer.Element == null && answer.Spot.Window == _last.Spot.Window)) return true;
        Doubt(false);
        return false;
    }

    void Judge(bool matched, Shot shot, int look, int open)
    {
        _matched = matched;
        if (matched) _mute = false;
        else if (look >= Late(open) && shot.From < 0 && (shot.Text != "" || open > 0)) _mute = true;   // sin nada escrito, vacío es lo que tiene que estar
    }

    // El gancho espera: se mira ya, y otra vez cada 3 ms, hasta que esté o se canse. No toca las miradas de Compare, que siguen por su cuenta.
    void Glance(Shot shot)
    {
        Read(shot, Urgent, Limits(_last.Element) ? shot.Open : 0);
        _news.Set();
        for (var clock = Stopwatch.StartNew(); _urgent != null && clock.ElapsedMilliseconds < 3;) Thread.SpinWait(500);   // Sleep(1) son 15
    }

    int Compare()
    {
        if (!Read(_comparing!, _look, _open)) return Forever;
        if (_matched && _open > 0)
        {
            if (_comparing!.Open > _open)
            {
                (_open, _look) = (_comparing.Open, 0);   // las que se escribieron mientras tanto
                return Looks[0];
            }
            _open = 0;   // MS: 2026-12-23: ya se vieron todas, pero se sigue mirando igual que donde no se cuentan
        }
        return ++_look == Looks.Length ? Forever : Looks[_look];   // aunque ya coincida: una página puede cambiar la palabra un rato después
    }

    static bool Same(Answer a, Answer b) =>
        a.Spot.Window == b.Spot.Window && a.Spot.Exe == b.Spot.Exe && a.Spot.Why == b.Spot.Why
        && ((a.Element?.Key ?? "") == (b.Element?.Key ?? "")
            || (a.Spot is { Sheet: true, Edge: Edge.Start } && b.Element?.Class == "EXCEL6"));

    bool Publish(Spot spot, State asking, bool moved)
    {
        var done = Interlocked.CompareExchange(ref _state, new(spot, moved), asking) == asking;
        _news.Set();
        if (done && spot != _announced)
        {
            _announced = spot;
            Corrector.Log.Line($"campo {spot.Exe} {spot.Why} {spot.Edge} tipo={_seen?.Type} clase={Short(_seen?.Class, 60)} id={Short(_seen?.Id, 40)} marco={_seen?.Framework} ms={_clock.ElapsedMilliseconds}");
            Errors.Safe(() => Changed?.Invoke(spot));
        }
        return done;
    }

    static string Short(string? text, int max)
    {
        text = (text ?? "").ReplaceLineEndings(" ");
        return text.Length > max ? text[..max] : text;
    }

    // ---- Preguntas a Windows ----

    (Why Why, Edge Edge) Chosen(string exe, Element? e) => Decide(exe, e, _exclusions.Allowed.Contains(Bar));

    Answer Ask() => Ask(null, 0, 0);

    Answer Ask(Shot? shot, int look, int open)
    {
        var window = GetForegroundWindow();
        if (window == 0) return new(Nothing, null);
        var host = HostOf(window);
        Answer Reply(Why why, Edge edge = Edge.Unknown, Element? e = null) => new(Place(window, host, why, edge, e), e);

        GetWindowThreadProcessId(window, out var process);
        if (process == Environment.ProcessId) return Reply(Why.NoField);
        var forced = false;
        var why = Gate(host, _exclusions, _slow.Contains(host.Exe), () => forced = FullScreen());
        if (why != Why.On) return Reply(why);

        if (_uia == null) Connect();
        Element? e = null;
        IElement? element = null;
        try
        {
            element = _uia!.GetFocusedElementBuildCache(_cache!);
            if (element != null) e = Examine(element, window, host.Exe);
            // MS: 2026-12-23: también en uno que no dice qué campo es y la persona prendió, como la Terminal: ahí se corrige solo lo que se ve, y sin mirar no se corregía nada.
            if (shot != null && e != null && (shot.Text != "" || Limits(e) || Forgets.IsMatch(e.Class)) && (e.Key == _last.Element?.Key || e.Class == "EXCEL6")
                && Chosen(host.Exe, e).Why is var known && (known == Why.On || Trust(known, e)))
            {
                if ((shot.Line || shot.First) && !shot.Known(true) && Forgets.IsMatch(e.Class)) shot.Styled = Styled(element!);
                Judge(Matches(element!, e, shot, look, open, Glued(element!, e)), shot, look, open);
            }
        }
        catch (Exception x) when (Unanswered(x)) { }
        finally { if (element != null) Marshal.ReleaseComObject(element); }

        if (GetForegroundWindow() != window) return Reply(Why.Looking);
        (why, var edge) = Chosen(host.Exe, e);
        // MS: 2026-12-23: la persona prendió a mano un programa que no dice en qué campo está el cursor. En un navegador no vale: ahí hay contraseñas.
        if (Trust(why, e) && !Browser(window) && _exclusions.Allowed.Contains(host.Exe)) (why, forced) = (Why.On, true);
        var answer = Reply(why, edge, e);
        return answer with { Spot = answer.Spot with { Forced = forced } };
    }

    internal static (IAutomation, ICacheRequest) Automation()
    {
        var uia = (IAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("e22ad333-b25f-460c-83d0-0581107395c9"))!)!;
        uia.SetAutoSetFocus(false);
        uia.SetConnectionTimeout(500);
        uia.SetTransactionTimeout(1000);
        var cache = uia.CreateCacheRequest();
        // Ni Name ni Value: pueden traer texto de la persona. Tampoco nada de TextPattern: a Chrome le sale caro en memoria (saber si están TextEdit y Text2, no).
        foreach (var id in (int[])[RuntimeId, BoundingRectangle, ControlType, AutomationId, ClassName, IsEnabled, IsPassword, FrameworkId, IsSelectionPattern, IsValuePattern, ValueIsReadOnly,
            IsTextEditPattern, IsTextPattern2, AriaProperties])
            cache.AddProperty(id);
        return (uia, cache);
    }

    internal void Connect()
    {
        var (uia, cache) = Automation();
        ICondition Is(int id, object value) => uia.CreatePropertyCondition(id, value);
        ICondition Not(ICondition a) => uia.CreateNotCondition(a);
        ICondition And(ICondition a, ICondition b) => uia.CreateAndCondition(a, b);
        // Lo que tiene nombre y no es un salto de línea ni un grupo, que ahí lleva su etiqueta. Un texto sin nombre también cuenta: así contesta Firefox
        // la primera vez que se le pide.
        var shown = And(Not(Is(Name, "\n")), uia.CreateOrCondition(And(Not(Is(Name, "")), Not(Is(ControlType, Element.Group))), And(Is(ControlType, Element.Text), Is(IsTextPattern2, true))));
        _shown = uia.CreateTreeWalker(shown);
        _typed = uia.CreateTreeWalker(And(shown, Not(uia.CreatePropertyConditionEx(AriaProperties, "readonly=true", 2))));   // 2: que lo contenga
        _inside = uia.CreateTreeWalker(Is(FrameworkId, "Gecko"));
        // MS: 2026-12-23: WPF le avisa a Windows que el foco cambió solo si alguien está suscripto por UI Automation. Con estar suscripto alcanza: el aviso llega a Heard.
        uia.AddFocusChangedEventHandler(null, new Subscriber());
        (_uia, _cache) = (uia, cache);
    }

    sealed class Subscriber : IFocusHandler { public void HandleFocusChangedEvent(nint element) { } }

    // El otro programa cerró el campo, tardó de más o no contesta. No es una falla nuestra.
    static bool Unanswered(Exception e) => e is COMException or TimeoutException or InvalidOperationException or UnauthorizedAccessException
        or InvalidCastException or ArgumentException or NotImplementedException or NotSupportedException;

    internal Element Examine(IElement element, nint window, string exe)
    {
        var e = Read(element);
        e = e with { Revealed = _passwords.Any(p => p.Window == window && SameField(p.Element, e)) };
        var why = Chosen(exe, e).Why;
        if (why == Why.Password && !e.Revealed)
        {
            _passwords.Add((window, e));
            if (_passwords.Count > 32) _passwords.RemoveAt(0);
        }
        // MS: 2026-12-23: una contraseña que se muestra desde el principio (7-Zip, el administrador de Chrome) solo se reconoce por la etiqueta o la ayuda.
        // Se miran acá y no se guardan. Si no contesta, tampoco se sabe si es una contraseña: que falle todo.
        var lines = (element.GetCachedPropertyValueEx(AriaProperties, true) as string ?? "").Contains("multiline=true");
        if (why is Why.On or Why.Silent or Why.Looking && e.Type is Element.Edit or Element.ComboBox
            && new[] { Name, HelpText }.Any(id => element.GetCurrentPropertyValueEx(id, true) is string label && (SecretLabel.IsMatch(label) || !lines && KeyLabel.IsMatch(label)))) return e with { Revealed = true };
        try
        {
            if (e.Web)
            {
                if (why == Why.On) e = e with { Edge = e.ValueReadOnly == null || e.Type == Element.Document ? EdgeInside(element) : IsEmpty(element, e) ? Edge.Start : Edge.Unknown };
            }
            else if (why is Why.On or Why.Silent && (e.Type is Element.Edit or Element.Document || e.Class == "_WwG")) ReadCaret(element, ref e, exe == "excel.exe");
        }
        catch (Exception x) when (Unanswered(x)) { }   // sin saber qué hay antes del cursor también se puede corregir
        return e;
    }

    static Element Read(IElement element)
    {
        // Verdadero: si el programa no lo sabe, que no conteste el valor de fábrica.
        object? Get(int id) => element.GetCachedPropertyValueEx(id, true);
        return new(Get(ControlType) as int? ?? 0, Get(ClassName) as string ?? "", Get(AutomationId) as string ?? "", Get(FrameworkId) as string ?? "", Get(IsPassword) as bool?)
        {
            Key = Get(RuntimeId) is int[] key ? string.Join('.', key) : "",
            Box = Get(BoundingRectangle) as double[] ?? [],
            Enabled = Get(IsEnabled) as bool? ?? true,
            ValueReadOnly = Get(IsValuePattern) is true ? Get(ValueIsReadOnly) as bool? : null,
            Chooses = Get(IsSelectionPattern) is true,
            // TextEdit es de Chromium y Text2 de Firefox. En un documento hay que mirar más: Firefox viejo le da Text2 a cualquiera, y Chrome le da TextEdit a un PDF.
            Writes = (Get(IsTextEditPattern) is true || Get(IsTextPattern2) is true && Get(ControlType) is not Element.Document) && !(Get(AriaProperties) as string ?? "").Contains("readonly=true"),
        };
    }

    // MS: 2026-12-23: sin ValuePattern contesta "" aunque haya texto, y el valor de un documento es su dirección. Ahí se busca si hay algo escrito, sin traerlo.
    // Si lo único que hay no se puede editar, en Chrome es el texto de ayuda o una mención, y no se distinguen: se corrige, sin poner la mayúscula.
    Edge EdgeInside(IElement element) => _typed!.GetFirstChildElement(element) != null ? Edge.Unknown : _shown!.GetFirstChildElement(element) != null ? Edge.Boundary : Edge.Start;

    // Si un campo de una página está vacío. De lo escrito se mira el largo, y solo si son 40 letras o menos, si es el texto de ayuda.
    // MS: 2026-12-23: Name se pide solo acá y solo en un campo de texto, donde es la etiqueta: Discord muestra ahí mismo su texto de ayuda.
    static bool IsEmpty(IElement element, Element e) =>
        Value(element, 41) is { Length: <= 40 } text && (Empty(text) || Empty(text, element.GetCurrentPropertyValueEx(HelpText, true) as string,
            e.Type == Element.Edit ? element.GetCurrentPropertyValueEx(Name, true) as string : null));

    // Las últimas letras de lo escrito en un campo de una página, o null si no lo dice.
    static unsafe string? Value(IElement element, int max)
    {
        Variant value = default;
        try
        {
            if (element.GetCurrentPropertyValue(ValueValue, out value) != 0 || value.Type != 8) return null;   // VT_BSTR
            int length = value.Text == null ? 0 : (int)SysStringLen(value.Text), from = Math.Max(0, length - max);
            return new(value.Text, from, length - from);
        }
        finally
        {
            if (value.Type == 8 && value.Text != null) new Span<char>(value.Text, (int)SysStringLen(value.Text)).Clear();
            VariantClear(ref value);
        }
    }

    // MS: 2026-12-23: el valor entero cuesta medio milisegundo. Sirve si se escribe al final; en el medio, o sin valor, se pregunta por el cursor, que a Chrome
    // le sale más caro. Lo leído se compara acá mismo: no se guarda ni se anota.
    internal static bool Matches(IElement element, Element e, Shot shot, int look, int open = 0, bool glued = false)
    {
        var letters = shot.Text.Length + Shot.Extra + open + (Console(e) ? 300 : 0);   // y lo que ya se escribió de la palabra siguiente
        // MS: 2026-12-24: Firefox pega los renglones de un editor sin nada en el medio (Hola Juan + Enter + mas se lee Hola Juanmas). Lo que empieza un renglón se compara
        // solo con ese renglón: sin saber dónde empieza, hacer (lo cambió la página) no se distingue de una h del renglón de arriba y acer.
        if (glued && shot.Line && Caret(element)?.Clone() is { } line)
        {
            line.MoveEndpointByUnit(0, 4, -1);
            // Para Firefox el renglón puede empezar en otro lado que en la página: antes, en un texto pegado al campo, o después de una carita con un bloque adentro, y con role
            // hace falta ver todo. Ahí se sigue como en los demás.
            if (line.GetText(2 * letters + 1) is { } own && own.Length <= 2 * letters)
            {
                var there = shot.Compare(Inline(own)!, look >= Late(open), open);
                if (!there || shot.From <= 0 || e.ValueReadOnly == null || shot.Known(true)) return there;
            }
        }
        if (e.Web && e.ValueReadOnly == false && e.Type != Element.Document)
        {
            // MS: 2026-12-23: después de una carita que es una imagen, el valor no dice qué hay ahí. El texto antes del cursor, sí.
            if (shot.Compare(Value(element, letters) ?? "", false, open) && (look != Urgent || shot.Known(true))) return true;
            if (look != Urgent && look < Late(open)) return false;
        }
        // MS: 2026-12-23: si la página completa sola la palabra, lo que agregó queda seleccionado y el primer Retroceso borra eso. Contándolo no coincide, y no se
        // corrige. Donde Keyboard lo suelta antes (una celda, la barra de direcciones), no se cuenta.
        if (Caret(element) is not { } caret) return false;
        // MS: 2026-12-24: en Excel importa si algo sigue al cursor: seleccionado, lo completó solo; si no, se escribe al principio de una celda que ya tenía algo, y el Supr del final lo borraría.
        if (e.Class == "EXCEL6")
        {
            var rest = caret.Clone();
            rest.MoveEndpointByUnit(1, 0, 1);
            shot.Alone = string.IsNullOrEmpty(rest.GetText(1)) ? 1 : -1;
        }
        return Before(caret, letters, out _, e.Web && !Sheet(e) && !Omnibox(e)) is var before && !(Console(e) && Shell.IsMatch(before ?? ""))
            && shot.Compare(before ?? "", look >= Late(open), open);
    }

    // MS: 2026-12-23: la línea de comandos de PowerShell. La que trae Windows ignora las letras que le manda otro programa, como las tildes que pone un script de AutoHotkey:
    // corazon quedaba coraz. Ahí no se corrige nada, como si no se viera lo escrito.
    static readonly Regex Shell = new(@"(\bPS [^\n]*|(^|\n)>>?)> [^\n]*\z");

    // MS: 2026-12-23: medido con editores de verdad: en Chrome hay un salto entre renglones y en Firefox no. Un textarea lo tiene en los dos, y es el que no trae nada adentro.
    bool Glued(IElement element, Element e) => e.Framework == "Gecko" && (e.ValueReadOnly == null || _inside!.GetFirstChildElement(element) != null);

    // MS: 2026-12-24: los editores que olvidan el formato si el renglón queda vacío: CKEditor (Teams) y Quill (Slack).
    static readonly Regex Forgets = new(@"\b(ck-editor__editable|ql-editor)\b");

    // Lo que se está escribiendo sale en negrita, cursiva o subrayado.
    static bool Styled(IElement element) =>
        Caret(element) is { } caret && (caret.GetAttributeValue(40007) is int and > 500 || caret.GetAttributeValue(40014) is true || caret.GetAttributeValue(40030) is int and > 0);

    static ITextRange? Caret(IElement element) =>
        element.GetCurrentPattern(10014) is ITextPattern pattern && pattern.GetSelection() is { } selection && selection.Length() > 0 ? selection.GetElement(0) : null;

    // all: antes de eso no hay nada más. picked: también lo seleccionado.
    internal static string? Before(ITextRange caret, int letters, out bool all, bool picked = false)
    {
        var before = caret.Clone();
        if (!picked) before.MoveEndpointByRange(1, caret, 0);   // termina donde empieza lo seleccionado
        all = before.MoveEndpointByUnit(0, 0, -letters) > -letters;
        return Inline(before.GetText(2 * letters));   // una "letra" puede ocupar dos lugares
    }

    // Chrome dice que cada imagen está en un renglón aparte, aunque sea una carita en el medio de la frase.
    internal static string? Inline(string? text) => text == null ? null : Regex.Replace(text, "\n?\uFFFC\n?", "\uFFFC");

    // Si se puede escribir donde está el cursor y qué hay justo antes. El texto no sale de acá: queda solo el Edge.
    static void ReadCaret(IElement element, ref Element e, bool cell)
    {
        if (Caret(element) is not { } caret) return;
        e = e with { TextReadOnly = caret.GetAttributeValue(40015) as bool? };
        e = e with { Edge = EdgeOf(Before(caret, 20, out var all), all, cell) };
    }

    // ---- El programa de adelante ----

    Host HostOf(nint window)
    {
        GetWindowThreadProcessId(window, out var process);
        var real = ClassOf(window) switch
        {
            // Las aplicaciones de la Tienda viven en una ventana hija de otro proceso.
            "ApplicationFrameWindow" => FindWindowEx(window, 0, "Windows.UI.Core.CoreWindow", null),
            _ => window,
        };
        if (real == 0) return new("", "", false);   // todavía se está abriendo
        if (real != window) GetWindowThreadProcessId(real, out process);
        if (_host is { } known && known.Window == window && known.Process == process) return known.Host;
        var host = HostOfProcess(process);
        // Una consola clásica dice ser el programa que corre adentro, por ejemplo python.exe.
        if (ClassOf(window) == "ConsoleWindowClass") host = host with { Exe = "conhost.exe" };
        if (host.Exe != "") _host = (window, process, host);
        return host;
    }

    internal static Host HostOfProcess(int process)
    {
        var handle = OpenProcess(0x1000, false, process);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle == 0)
        {
            var denied = Marshal.GetLastPInvokeError() == 5;
            try { using var p = Process.GetProcessById(process); return new(p.ProcessName.ToLowerInvariant() + ".exe", p.ProcessName, denied); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return new("", "", false); }
        }
        try
        {
            var path = new StringBuilder(1024);
            int length = path.Capacity;
            if (!QueryFullProcessImageName(handle, 0, path, ref length)) return new("", "", false);
            var file = path.ToString();
            string? name = null;
            try { name = FileVersionInfo.GetVersionInfo(file).FileDescription?.Trim(); } catch (IOException) { }
            return new(Path.GetFileName(file).ToLowerInvariant(), string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(file) : name, Integrity(handle) > OurIntegrity);
        }
        finally { CloseHandle(handle); }
    }

    static readonly int OurIntegrity = Integrity(-1);   // -1: este proceso

    // Si no deja preguntar, es más que nosotros.
    static unsafe int Integrity(nint process)
    {
        if (!OpenProcessToken(process, 8, out var token)) return int.MaxValue;   // TOKEN_QUERY
        try
        {
            var data = stackalloc byte[256];
            if (!GetTokenInformation(token, 25, data, 256, out _)) return int.MaxValue;   // TokenIntegrityLevel
            var sid = *(nint*)data;
            return *GetSidSubAuthority(sid, *GetSidSubAuthorityCount(sid) - 1);
        }
        finally { CloseHandle(token); }
    }

    // MS: 2026-12-23: solo la pantalla completa exclusiva (3). La 2 y la 4 son también presentaciones y videos.
    static bool FullScreen() => SHQueryUserNotificationState(out var state) == 0 && state == 3;

    static bool Browser(nint window) => ClassOf(window) is var name && (name.StartsWith("Chrome_") || name.StartsWith("Mozilla"));

    static string ClassOf(nint window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    // ---- Windows ----

    const int RuntimeId = 30000, BoundingRectangle = 30001, ControlType = 30003, Name = 30005, AutomationId = 30011, ClassName = 30012, HelpText = 30013, IsEnabled = 30010,
        IsPassword = 30019, FrameworkId = 30024, IsSelectionPattern = 30037, IsValuePattern = 30043, ValueValue = 30045, ValueIsReadOnly = 30046,
        AriaProperties = 30102, IsTextPattern2 = 30119, IsTextEditPattern = 30149;

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct Variant { public ushort Type, A, B, C; public char* Text; public nint More; }

    // MS: 2026-12-23: solo los métodos que se usan. _VtblGapN_M le dice a .NET que ahí van M métodos sin declarar;
    // los lugares salen de la biblioteca de tipos de UIAutomationCore.dll y una prueba los vuelve a comparar.
    [ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAutomation
    {
        void _VtblGap1_7();
        IElement? ElementFromHandleBuildCache(nint window, ICacheRequest cache);
        void _VtblGap2_1();
        IElement? GetFocusedElementBuildCache(ICacheRequest cache);
        ITreeWalker CreateTreeWalker(ICondition condition);
        void _VtblGap3_6();
        ICacheRequest CreateCacheRequest();
        void _VtblGap4_2();
        ICondition CreatePropertyCondition(int id, [MarshalAs(UnmanagedType.Struct)] object value);
        ICondition CreatePropertyConditionEx(int id, [MarshalAs(UnmanagedType.Struct)] object value, int flags);
        ICondition CreateAndCondition(ICondition a, ICondition b);
        void _VtblGap5_2();
        ICondition CreateOrCondition(ICondition a, ICondition b);
        void _VtblGap6_2();
        ICondition CreateNotCondition(ICondition a);
        void _VtblGap7_7();
        void AddFocusChangedEventHandler(ICacheRequest? cache, IFocusHandler handler);
        void _VtblGap8_19();
        void SetAutoSetFocus([MarshalAs(UnmanagedType.Bool)] bool on);
        void _VtblGap9_1();
        void SetConnectionTimeout(uint milliseconds);
        void _VtblGap10_1();
        void SetTransactionTimeout(uint milliseconds);
    }

    [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICacheRequest { void AddProperty(int id); }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICondition { }

    [ComImport, Guid("c270f6b5-5c69-4290-9745-7a7f97169468"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFocusHandler { void HandleFocusChangedEvent(nint element); }

    [ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITreeWalker { void _VtblGap1_1(); IElement? GetFirstChildElement(IElement element); }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IElement
    {
        void _VtblGap1_7();
        [PreserveSig] int GetCurrentPropertyValue(int id, out Variant value);
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValueEx(int id, [MarshalAs(UnmanagedType.Bool)] bool ignoreDefault);
        void _VtblGap2_1();
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCachedPropertyValueEx(int id, [MarshalAs(UnmanagedType.Bool)] bool ignoreDefault);
        void _VtblGap3_2();
        [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCurrentPattern(int id);
    }

    [ComImport, Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITextPattern { void _VtblGap1_2(); ITextRanges? GetSelection(); }

    [ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITextRanges { int Length(); ITextRange GetElement(int index); }

    [ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITextRange
    {
        ITextRange Clone();
        void _VtblGap1_5();
        [return: MarshalAs(UnmanagedType.Struct)] object? GetAttributeValue(int id);
        void _VtblGap2_2();
        [return: MarshalAs(UnmanagedType.BStr)] string? GetText(int max);
        void _VtblGap3_1();
        int MoveEndpointByUnit(int endpoint, int unit, int count);
        void MoveEndpointByRange(int endpoint, ITextRange range, int rangeEndpoint);
    }

    delegate void WinEvent(nint hook, uint what, nint window, int item, int child, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    struct Message { nint _window; uint _what; nint _w, _l; uint _time; int _x, _y; uint _more; }

    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint min, uint max, nint module, WinEvent call, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll", SetLastError = true)] static extern int MsgWaitForMultipleObjectsEx(int count, in nint handles, int milliseconds, uint wake, uint flags);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] static extern nint DispatchMessage(in Message message);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint OpenProcess(uint access, bool inherit, int process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder path, ref int length);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll")] static extern unsafe bool GetTokenInformation(nint token, int kind, void* data, int size, out int needed);
    [DllImport("advapi32.dll")] static extern unsafe int* GetSidSubAuthority(nint sid, int index);
    [DllImport("advapi32.dll")] static extern unsafe byte* GetSidSubAuthorityCount(nint sid);
    [DllImport("oleaut32.dll")] static extern unsafe uint SysStringLen(char* text);
    [DllImport("oleaut32.dll")] static extern int VariantClear(ref Variant value);
}
