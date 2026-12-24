using System.Windows.Threading;
using Microsoft.Win32;

namespace Corrector;

// Programas donde de fábrica no se corrige. Locked = no se puede prender.
sealed record Group(string Name, string Detail, string[] Exes, bool Locked = false);

// Une las partes: ajustes, motor, memoria de lo escrito, ganchos y campo. Todo lo de acá corre en el hilo de la interfaz;
// lo que llega de los otros hilos entra por el Dispatcher.
sealed class Hub(Dispatcher ui) : IDisposable
{
    public const string PauseKeys = "Windows + Mayús + O";

    readonly Field _field = new();
    Engine? _engine;
    Keyboard? _keyboard;
    volatile bool _paused;
    bool _live;   // Start corrió: las fotos de pantalla y las pruebas usan el mismo Hub sin tocar Windows

    public Store Store { get; } = Store.Load();

    // Lo último firme. Looking dura un parpadeo y no se muestra: el ícono titilaría con cada clic.
    public Spot Spot { get; private set; } = new(0, "", "", Why.NoField, Edge.Unknown, false, false);

    // El último programa de verdad: al abrir el menú del ícono, adelante queda la barra de tareas.
    public Spot? Program { get; private set; }

    public bool PauseKeysWork { get; private set; } = true;
    public event Action? Changed;
    public event Action<string, string>? Notice;

    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            Changed?.Invoke();
        }
    }

    public void Start()
    {
        _live = true;
        Apply();
        _field.Changed += spot => ui.BeginInvoke(() => Show(spot));
        _field.Start();
        // MS: 2026-12-23: el diccionario tarda unas décimas; mientras tanto el ícono ya está y el teclado sigue como siempre.
        Task.Run(() =>
        {
            var engine = Engine.Load();
            // MS: 2026-12-23: las primeras veces cualquier código tarda más; que no sea con una tecla esperando.
            for (var i = 0; i < 40; i++) foreach (var key in " ,.?\n") engine.Fix("hola , como estas? yo nose si podes venir tambien", key, Edge.Start, 0);
            return engine;
        }).ContinueWith(t => ui.BeginInvoke(() =>
        {
            if (!_live) return;
            if (t.Exception is { } error)
            {
                Errors.Log(error);
                Notice?.Invoke("Corrector no pudo arrancar", "Falta el diccionario. Volvé a instalarlo.");
                return;
            }
            _engine = t.Result;
            Apply();
            var typing = new Typing(_engine.Fix);
            typing.Undone += (from, to) => ui.BeginInvoke(() => Learn(from, to));
            _keyboard = new Keyboard(typing, _field, () => _paused);
            _keyboard.Braked += exe =>
            {
                var name = NameOf(_field.Now, exe);   // MS: 2026-12-23: acá mismo: cuando la pantalla lo atienda puede haber otro programa adelante
                ui.BeginInvoke(() => Notice?.Invoke("Me aparté por las dudas", $"En {name} las teclas estaban tardando de más. Para que vuelva a intentar: clic derecho en el ícono, Salir, y abrime de nuevo."));
            };
            _keyboard.Died += () => ui.BeginInvoke(() => Notice?.Invoke("Me colgué y me cierro", "Abrime de nuevo desde Inicio."));
            _keyboard.PauseKey += () =>
            {
                _paused = !_paused;   // acá mismo: la pantalla se entera cuando pueda
                ui.BeginInvoke(() =>
                {
                    Changed?.Invoke();
                    Notice?.Invoke(Paused ? "En pausa" : "Corrigiendo de nuevo", Paused ? $"{PauseKeys} para seguir." : "");
                });
            };
            _keyboard.Start();
            PauseKeysWork = _keyboard.PauseKeyWorks;
            Changed?.Invoke();
        }));
    }

    public void Dispose()
    {
        _live = false;
        _keyboard?.Dispose();
        _field.Dispose();
    }

    Spot? _aside;   // lo que se mostraba al entrar al buscador de Windows

    internal void Show(Spot spot)
    {
        if (spot.Why == Why.Looking) return;
        // Con Ajustes adelante se sigue mostrando el programa de antes: es del que la persona quiere saber.
        // MS: 2026-12-23: el clic en el ícono y abrir desde Inicio pasan antes por la barra de tareas o el buscador: no tapan lo que pasaba en el programa de antes.
        // En el buscador sí se corrige: mientras se escribe ahí se muestra eso, y al salir vuelve lo de antes.
        var shell = spot.Exe is "explorer.exe" or "shellexperiencehost.exe" or "startmenuexperiencehost.exe" or "searchhost.exe";
        if (spot.Exe == "corrector.exe" || shell && Program != null && spot.Why is not (Why.On or Why.Address or Why.Password))
        {
            if (_aside == null) return;
            (Spot, _aside) = (_aside, null);
        }
        else
        {
            _aside = shell && spot.Why == Why.On ? _aside ?? Spot : null;
            Spot = spot;
            if (!shell && spot.Exe != "") Program = spot;
        }
        Changed?.Invoke();
    }

    internal static string NameOf(Spot now, string exe) => now.Exe == exe && now.Name != "" ? now.Name : exe;

    // ---------- Ajustes ----------

    // Después de tocar algo de Store.
    public void Save()
    {
        try { if (_live) Store.Save(); }
        catch (Exception e)
        {
            Errors.Log(e);
            Notice?.Invoke("No pude guardar el cambio", "Vale hasta que me cierres. Probá de nuevo en un rato.");
        }
        Apply();
        // MS: 2026-12-23: con Ajustes adelante el campo no vuelve a contestar por el programa de antes: lo que se muestra se corrige acá.
        if (CorrectsIn(Spot.Exe)) { if (Spot.Why is Why.Excluded or Why.Silent or Why.FullScreen) Spot = Spot with { Why = Why.NoField }; }
        else if (Spot.Why is not (Why.Elevated or Why.Silent)) Spot = Spot with { Why = Why.Excluded };
        Changed?.Invoke();
    }

    void Apply()
    {
        if (_engine != null) _engine.Options = Store.ToOptions();
        _field.Exclusions = new(Store.Programs.Where(p => !p.On).Select(p => p.Exe).ToHashSet(),
            Store.Programs.Where(p => p.On).Select(p => p.Exe).Concat(Groups.Where(IsOn).SelectMany(g => g.Exes)).ToHashSet());
    }

    // ---------- Dónde se corrige ----------

    public static IReadOnlyList<Group> Groups { get; } =
    [
        .. Field.Excluded.Select(g => new Group(g.Group, string.Join(", ", g.Programs.Select(p => p.Name).Distinct().Take(5)) + "…"
            + g.Group switch
            {
                Field.Consoles => " En la línea de comandos de PowerShell no corrijo, y otros programas que corren ahí pueden perder letras.",
                Field.Editors => "",
                _ => " Del otro lado, las letras que corrijo pueden llegar cambiadas.",
            }, [.. g.Programs.Select(p => p.Exe)])),
        new("Barra de direcciones", "La de Chrome, Edge, Firefox…", [Field.Bar]),
        new("Administradores de contraseñas", "", [.. Field.Vaults.Select(p => p.Exe)], Locked: true),
    ];

    public bool IsOn(Group group) => !group.Locked && Store.Groups.Contains(group.Name);

    public void Set(Group group, bool on)
    {
        Store.Groups.Remove(group.Name);
        if (on) Store.Groups.Add(group.Name);
        // MS: 2026-12-23: con Ajustes adelante la barra no vuelve a contestar, y arriba seguía diciendo lo de antes.
        if (group.Exes.Contains(Field.Bar) && Spot is { Why: Why.Address } or { Why: Why.On, Autocompletes: true, Sheet: false }) Spot = Spot with { Why = Why.NoField };
        Save();
    }

    static Group? GroupOf(string exe) => Groups.FirstOrDefault(g => g.Exes.Contains(exe));
    // Una terminal, un escritorio remoto o una máquina virtual: lo que pasa adentro no dice cuándo es una contraseña.
    static bool Blind(string exe) => GroupOf(exe) is { Locked: false, Name: not Field.Editors };
    public static bool Locked(string exe) => GroupOf(exe) is { Locked: true };
    // Un programa que no dice en qué campo está el cursor, o un juego a pantalla completa, queda apagado hasta que la persona lo prenda a mano.
    // MS: 2026-12-23: un navegador que no contesta, no: prenderlo no cambia nada, porque ahí hay contraseñas. Los de un grupo, según el grupo: con él prendido
    // también se corrige a pantalla completa.
    bool OnByDefault(string exe) => GroupOf(exe) is { } group ? IsOn(group) : !Quiet(exe);
    bool Quiet(string exe) => Program is { Why: Why.Silent, Page: false } or { Why: Why.FullScreen } && Program.Exe == exe;
    public bool CorrectsIn(string exe) => !Locked(exe) && (Store.Programs.Find(p => p.Exe == exe)?.On ?? OnByDefault(exe));

    // Elegir a mano lo mismo que ya sale solo no deja nada anotado.
    public void Set(string exe, string name, bool on)
    {
        // MS: 2026-12-23: en uno que no lo dijo se anota siempre: con la elección puesta ya no se ve cómo es de fábrica.
        var mute = Store.Programs.Find(p => p.Exe == exe)?.Mute ?? Quiet(exe);
        Store.Programs.RemoveAll(p => p.Exe == exe);
        if (mute || on != OnByDefault(exe)) Store.Programs.Add(new(exe, name, on, mute));
        Save();
        // MS: 2026-12-23: quien lo prende desde el ícono no ve la explicación de Ajustes.
        if (on && (mute || Blind(exe))) Notice?.Invoke($"Corrijo en {name}", $"Ahí {(Blind(exe) ? "se puede perder alguna letra, y " : "")}no siempre sé si es una contraseña. Antes de escribir una, pausame: {(PauseKeysWork ? PauseKeys : "clic derecho en el ícono")}.");
    }

    // Quitarlo de la lista. MS: 2026-12-23: con la marca Mute se iba también que ahí, de fábrica, no se corrige.
    public void Remove(Store.App app)
    {
        Store.Programs.RemoveAll(p => p.Exe == app.Exe);   // la fila puede tener una copia vieja
        // MS: 2026-12-23: solo si se corregía por haberlo prendido. En un campo que contesta, sin él se sigue corrigiendo, y decía que no.
        bool Mutes(Spot? last) => last is { Why: Why.On, Forced: true } && last.Exe == app.Exe && GroupOf(app.Exe) == null;
        if (Mutes(Program)) Program = Program! with { Why = Why.Silent };
        if (Mutes(Spot)) Spot = Spot with { Why = Why.Silent };
    }

    // ---------- Lo que la persona enseña ----------

    void Learn(string from, string to)
    {
        if (Store.Undo(from, to)) Notice?.Invoke("No lo corrijo más", "Lo deshiciste tres veces. Si cambiás de idea, está en Ajustes.");   // sin la palabra: Windows guarda los avisos
        Save();
    }

    // ---------- Iniciar con Windows ----------

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Corrector";
    // MS: 2026-12-23: lo que se apaga en Configuración o en el Administrador de tareas queda anotado aparte. Se mira y no se toca: es la configuración de Windows.
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    internal static bool TurnedOff(object? mark) => mark is byte[] { Length: > 0 } bytes && bytes[0] % 2 == 1;
    static string StartupCommand => $"\"{Environment.ProcessPath}\" --tray";
    bool _startup;   // para las fotos y las pruebas

    public bool StartWithWindows
    {
        get
        {
            if (!_live) return _startup;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return StartupCommand.Equals(key?.GetValue(RunName) as string, StringComparison.OrdinalIgnoreCase) && !TurnedOff(approved?.GetValue(RunName));
        }
        set
        {
            if (!_live) { _startup = value; return; }
            Errors.Safe(() =>
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) key.SetValue(RunName, StartupCommand);
                else key.DeleteValue(RunName, false);
            });
            if (value && !StartWithWindows) Notice?.Invoke("Windows no me deja arrancar solo", "Prendeme en Configuración de Windows, Aplicaciones, Inicio.");
            Changed?.Invoke();
        }
    }

    // ---------- Lo que se muestra ----------

    // Título corto y explicación, para el ícono y para Ajustes.
    public (bool On, string Title, string Help) Status => Paused
        ? (false, "En pausa", $"No corrijo en ningún lado. Para seguir, {(PauseKeysWork ? PauseKeys : "clic derecho en el ícono")}.") : Describe(Spot, CorrectsIn(Spot.Exe));

    // on: la persona ya lo tiene prendido.
    internal static (bool, string, string) Describe(Spot spot, bool on = false) => spot.Why switch
    {
        Why.On when spot.List => (false, "Acá no corrijo: este cuadro completa solo", "Corregir lo que completa puede romper una palabra."),
        Why.On => (true, $"Corrigiendo en {spot.Name}", "Si algo no te gusta, tocá Retroceso enseguida y vuelve como estaba."),
        Why.Password => (false, "Acá no corrijo: es una contraseña", "En las contraseñas no leo ni recuerdo nada."),
        Why.Address => (false, "Acá no corrijo: es una dirección o un archivo", "Una dirección corregida no llega a ningún lado."),
        Why.Code => (false, "Acá no corrijo: es código", "Cambiar una palabra lo puede romper."),
        Why.Filled => (false, "Acá no corrijo: la celda ya tenía algo", "Puede ser una fórmula. Las que empezás vacías, sí."),
        Why.Excluded when Locked(spot.Exe) => (false, $"Apagado en {spot.Name}", "Es para contraseñas: ahí no corrijo nunca."),
        Why.Excluded => (false, $"Apagado en {spot.Name}", "Lo podés prender en Ajustes o con clic derecho en el ícono" + (Blind(spot.Exe) ? ", pero ahí no siempre sé si lo que escribís es una contraseña." : ".")),
        Why.Elevated => (false, $"No puedo corregir en {spot.Name}", "Está abierto como administrador y Windows no me deja escribir ahí."),
        Why.FullScreen => (false, "Acá no corrijo: es pantalla completa", "Suele ser un juego, y puede no decirme si lo que escribís es una contraseña. Si igual querés, prendelo con clic derecho en el ícono."),
        Why.Silent when spot.Exe != "" && (on || spot.Page) => (false, $"No puedo corregir en {spot.Name}", "No me contesta en qué lugar estás escribiendo. Hacé clic de nuevo donde escribís."),
        Why.Silent when spot.Exe != "" => (false, $"No puedo corregir en {spot.Name}", "No me dice en qué lugar estás escribiendo, y podría ser una contraseña. Si igual querés, prendelo con clic derecho en el ícono."),
        Why.Slow => (false, $"Me aparté en {spot.Name}", "Las teclas estaban tardando de más. Para que vuelva a intentar: clic derecho en el ícono, Salir, y abrime de nuevo."),
        _ => (false, "Listo para corregir", "Hacé clic donde quieras escribir. Si ya estás escribiendo, acá no puedo."),
    };
}
