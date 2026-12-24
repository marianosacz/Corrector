using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Corrector;

static partial class SelfTest
{
    static Dispatcher? _screen;

    // Las pantallas necesitan un hilo STA propio: después de una prueba que espera algo, las demás siguen en otro.
    static void OnScreen(Action test)
    {
        if (_screen == null)
        {
            var ready = new TaskCompletionSource<Dispatcher>();
            var thread = new Thread(() =>
            {
                new App().InitializeComponent();
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _screen = ready.Task.Result;
        }
        _screen.Invoke(test);
    }

    static Hub NewHub() => new(Dispatcher.CurrentDispatcher);

    static Spot On(string exe, string name, Why why = Why.On) => new(1, exe, name, why, Edge.Start, false, false);

    static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    static List<HeaderedContentControl> Rows(Panel list) => [.. list.Children.OfType<HeaderedContentControl>()];

    static Button ButtonOf(Panel list, int row) => (Button)Rows(list)[row].Content;

    static string Listed(Panel list) => string.Join("|", Rows(list).Select(r => (string)r.Header));

    static void T_Pantalla_interruptores() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        var store = hub.Store;
        foreach (var (box, get, set) in new (CheckBox, Func<bool>, Action<bool>)[]
        {
            (window.Accents, () => store.Accents, v => store.Accents = v),
            (window.Capitals, () => store.Capitals, v => store.Capitals = v),
            (window.Marks, () => store.Marks, v => store.Marks = v),
            (window.Spaces, () => store.Spaces, v => store.Spaces = v),
            (window.Typos, () => store.Typos, v => store.Typos = v),
            (window.Startup, () => hub.StartWithWindows, v => hub.StartWithWindows = v),
        })
        {
            var name = AutomationProperties.GetName(box);
            var first = get();
            Equal((bool?)first, box.IsChecked, $"{name}: al abrir");
            box.IsChecked = !first;
            Equal(!first, get(), $"{name}: tocar cambia el dato");
            box.IsChecked = first;
            Equal(first, get(), $"{name}: volver a tocar");
            set(!first);
            window.Refresh();
            Equal((bool?)!first, box.IsChecked, $"{name}: el dato cambia el interruptor");
        }
        Equal(false, new Store().Groups.Count > 0, "de fábrica no hay grupos prendidos");
        Equal(false, NewHub().StartWithWindows, "iniciar con Windows viene apagado");
    });

    static void T_Pantalla_palabras() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        UIElement? focused = null;
        window.Focusing = target => focused = target;
        void Add(string text)
        {
            window.NewWord.Text = text;
            Click(window.Add);
        }

        Add("   ");
        Equal(0, hub.Store.Words.Count, "vacía");
        Add("  Ñoqui ");
        Equal("ñoqui", string.Join("|", hub.Store.Words), "sin espacios a los costados y en minúscula");
        Equal("", window.NewWord.Text, "el cuadro queda vacío");
        Add("ÑOQUI");
        Equal(1, hub.Store.Words.Count, "repetida");
        Check(window.WordNote.Visibility == Visibility.Visible, "avisa que ya está");
        Add("dos palabras");
        Equal(1, hub.Store.Words.Count, "con espacios");
        Equal("dos palabras", window.NewWord.Text, "lo escrito no se pierde");
        Check(window.WordNote.Text.Contains("una palabra por vez"), "avisa ahí mismo");
        window.NewWord.Text = "dos";
        Equal(Visibility.Collapsed, window.WordNote.Visibility, "el aviso se va al corregir");
        Click(window.Add);
        Add("tres");
        Equal("tres|dos|ñoqui", Listed(window.Words), "lo último arriba");

        Click(ButtonOf(window.Words, 1));
        Equal("tres|ñoqui", Listed(window.Words), "quitar la del medio");
        Check(focused == ButtonOf(window.Words, 1), "el foco va a la siguiente");
        Click(ButtonOf(window.Words, 1));
        Check(focused == ButtonOf(window.Words, 0), "si era la última, a la anterior");
        Click(ButtonOf(window.Words, 0));
        Check(focused == window.NewWord, "sin palabras, al cuadro");
        Equal(0, hub.Store.Words.Count, "quitadas");
    });

    static void T_Pantalla_grupos() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        var groups = Hub.Groups.Where(g => !g.Locked).ToList();
        Equal(string.Join("|", groups.Select(g => g.Name)), Listed(window.Groups), "un renglón por grupo que se puede elegir");
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var box = (CheckBox)Rows(window.Groups)[i].Content;
            Equal((bool?)false, box.IsChecked, $"{group.Name}: de fábrica apagado");
            Equal(false, hub.CorrectsIn(group.Exes[0]), $"{group.Name}: apagado no corrige");
            box.IsChecked = true;
            Equal(true, hub.CorrectsIn(group.Exes[0]), $"{group.Name}: prendido corrige");
            box.IsChecked = false;
            Equal(false, hub.IsOn(group), $"{group.Name}: apagar");
            hub.Set(group, true);
            window.Refresh();
            Equal((bool?)true, box.IsChecked, $"{group.Name}: el dato cambia el interruptor");
        }
    });

    static void T_Pantalla_programas() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        UIElement? focused = null;
        window.Focusing = target => focused = target;
        Equal(Visibility.Visible, window.NoPrograms.Visibility, "sin programas explica cómo se agregan");

        hub.Set("chrome.exe", "Google Chrome", false);
        var terminal = Hub.Groups[0].Exes[0];   // de un grupo apagado de fábrica
        hub.Set(terminal, "Terminal", true);
        window.Refresh();
        Equal(Visibility.Collapsed, window.NoPrograms.Visibility, "con programas no");
        Equal("Terminal|Google Chrome", Listed(window.Programs), "la lista");
        Equal("Corrige|No corrige", string.Join("|", Rows(window.Programs).Select(r => (string)r.Tag)), "qué hace en cada uno");

        Click(ButtonOf(window.Programs, 0));
        Equal("Google Chrome", Listed(window.Programs), "quitar");
        Equal(false, hub.CorrectsIn(terminal), "vuelve a lo del grupo");
        Check(focused == ButtonOf(window.Programs, 0), "el foco va al siguiente");
        Click(ButtonOf(window.Programs, 0));
        Equal(true, hub.CorrectsIn("chrome.exe"), "quitado, corrige como siempre");
        Check(focused == (UIElement)Rows(window.Groups)[^1].Content, "sin programas, al último grupo");
        Equal(Visibility.Visible, window.NoPrograms.Visibility, "vuelve la explicación");
    });

    static void T_Pantalla_volver_a_corregir() => OnScreen(() =>
    {
        var hub = NewHub();
        for (var i = 0; i < Store.Enough; i++) hub.Store.Undo("tambien", "también");
        hub.Store.Undo("solo", "sólo");
        var window = new SettingsWindow(hub);
        UIElement? focused = null;
        window.Focusing = target => focused = target;
        Equal("tambien → también", Listed(window.Undone), "solo las que ya no hace");
        Equal(Visibility.Visible, window.UndoneSection.Visibility, "se ve");

        Click(ButtonOf(window.Undone, 0));
        Equal("solo", string.Join("|", hub.Store.Undone.Select(p => p.From)), "olvidada solo esa");
        Equal(Visibility.Collapsed, window.UndoneSection.Visibility, "sin nada, la sección no está");
        Check(focused == window.Startup, "el foco sigue para abajo");
    });

    static void T_Pantalla_estado() => OnScreen(() =>
    {
        var hub = NewHub();
        hub.Show(On("chrome.exe", "Google Chrome"));
        var window = new SettingsWindow(hub);
        Equal("Corrigiendo en Google Chrome", window.StatusTitle.Text, "título");
        Equal((object)Face.On, window.StatusMark.Content, "signo");
        Equal((object)"Pausar", window.Pause.Content, "botón");
        Check(window.PauseHint.Text.Contains(Hub.PauseKeys), "el atajo");

        Click(window.Pause);
        Equal(true, hub.Paused, "pausar");
        Equal("En pausa", window.StatusTitle.Text, "título en pausa");
        Equal((object)Face.Paused, window.StatusMark.Content, "signo en pausa");
        Equal((object)"Seguir", window.Pause.Content, "botón en pausa");
        Click(window.Pause);
        Equal(false, hub.Paused, "seguir");

        typeof(Hub).GetProperty(nameof(Hub.PauseKeysWork))!.SetValue(hub, false);
        hub.Show(On("chrome.exe", "Google Chrome", Why.Password));
        window.Refresh();
        Equal((object)Face.Off, window.StatusMark.Content, "signo en una contraseña");
        Check(window.PauseHint.Text.StartsWith("Otro programa ya usa"), "atajo ocupado");
    });

    // Sin mostrar la ventana: no escucha al Hub, y volver a dibujar no pisa lo que se está escribiendo ni rearma las listas.
    static void T_Pantalla_cambios() => OnScreen(() =>
    {
        var hub = NewHub();
        hub.Store.Words.Add("uno");
        var window = new SettingsWindow(hub);
        var row = Rows(window.Words)[0];
        var before = window.StatusTitle.Text;
        hub.Paused = true;
        Equal(before, window.StatusTitle.Text, "escondida no se actualiza");
        window.NewWord.Text = "a medio escr";
        window.Refresh();
        Equal("En pausa", window.StatusTitle.Text, "al volver a dibujar sí");
        Equal("a medio escr", window.NewWord.Text, "lo escrito queda");
        Check(ReferenceEquals(row, Rows(window.Words)[0]), "la lista que no cambió no se toca");
    });

    // Los eventos de tecla son de WPF, adentro de este proceso: a Windows no se le manda nada.
    static void T_Pantalla_teclado() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        using var source = Render.Hidden(Render.Stage(window));
        void Press(UIElement target, Key key) =>
            target.RaiseEvent(new KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });

        Press(window.Accents, Key.Enter);
        Equal(false, hub.Store.Accents, "Enter en un interruptor");
        window.NewWord.Text = "pepito";
        Press(window.NewWord, Key.Enter);
        Equal("pepito", string.Join("|", hub.Store.Words), "Enter en el cuadro");
        foreach (var control in new Control[] { window.Pause, window.Accents, window.NewWord, window.Add, window.Startup })
            Check(control.Focusable && control.IsTabStop, $"se llega con Tab a {control.Name}");
        Check(!window.Scroll.Focusable, "Tab no se frena en la página");
    });

    static void T_Pantalla_lector() => OnScreen(() =>
    {
        var hub = NewHub();
        hub.Store.Words.Add("pepito");
        hub.Set("chrome.exe", "Google Chrome", false);
        for (var i = 0; i < Store.Enough; i++) hub.Store.Undo("tambien", "también");
        var said = Render.Spoken(Render.Stage(new SettingsWindow(hub), height: 0));
        string[] expected =
        [
            "Button: Pausar",
            "CheckBox: Tildes y eñes", "CheckBox: Mayúsculas al empezar", "CheckBox: Signos ¿ y ¡", "CheckBox: Espacios", "CheckBox: Errores de tipeo",
            .. Hub.Groups.Where(g => !g.Locked).Select(g => "CheckBox: Corregir en " + g.Name.ToLower()),
            "Button: Quitar Google Chrome",
            "Edit: Palabra nueva", "Button: Agregar", "Button: Quitar pepito",
            "Button: Volver a corregir tambien a también",
            "CheckBox: Iniciar con Windows",
        ];
        // La barra de desplazamiento de WPF trae sus propios botones.
        var controls = said.Where(s => (s.StartsWith("Button:") || s.StartsWith("CheckBox:") || s.StartsWith("Edit:")) && !s.StartsWith("Button: Scroll")).ToList();
        Equal(string.Join("\n", expected), string.Join("\n", controls), "cada control con su nombre, en orden");
        foreach (var text in new[] { "Listo para corregir", "Qué corrige", "Google Chrome", "No corrige", "pepito", "tambien → también" })
            Check(said.Contains("Text: " + text), $"se lee '{text}'");
    });

    // El ícono no se muestra: se mira lo que tendría.
    static void T_Pantalla_bandeja() => OnScreen(() =>
    {
        var hub = NewHub();
        var shown = 0;
        using var tray = new Tray(hub, () => shown++, () => { }, visible: false);
        System.Windows.Forms.ToolStripItem Item(int i) => tray.Menu.Items[i];
        System.Windows.Forms.ToolStripMenuItem Here() => (System.Windows.Forms.ToolStripMenuItem)tray.Menu.Items[1];

        tray.Fill();
        Equal("Pausar", Item(0).Text, "pausar");
        Equal(false, Here().Available, "sin programa no aparece");
        Equal("Ajustes|Salir", $"{Item(2).Text}|{Item(4).Text}", "el resto");
        Item(2).PerformClick();
        Equal(1, shown, "abre Ajustes");

        var quiet = tray.Picture;
        hub.Show(On("chrome.exe", "Google Chrome"));
        Check(tray.Picture != quiet, "el ícono cambia al corregir");
        Equal("Corrigiendo en Google Chrome", tray.Tip, "al pasar el mouse");
        tray.Fill();
        Equal("Corregir en Google Chrome", Here().Text, "el programa");
        Equal(true, Here().Checked, "con tilde");
        Here().PerformClick();
        Equal(false, hub.CorrectsIn("chrome.exe"), "apaga");
        tray.Fill();
        Equal(false, Here().Checked, "sin tilde");
        Here().PerformClick();
        Equal(true, hub.CorrectsIn("chrome.exe"), "prende");

        var on = tray.Picture;
        Item(0).PerformClick();
        Equal(true, hub.Paused, "pausa");
        Check(tray.Picture != on && tray.Picture != quiet, "ícono de pausa");
        tray.Fill();
        Equal("Seguir corrigiendo", Item(0).Text, "seguir");
        Item(0).PerformClick();

        hub.Show(On("raro.exe", "Ventas & Compras " + new string('x', 200)));
        tray.Fill();
        Check(Here().Text!.StartsWith("Corregir en Ventas && Compras x") && Here().Text!.EndsWith('…') && Here().Text!.Length < 60, $"nombre largo y con &: {Here().Text}");
        Equal(127, tray.Tip.Length, "recortado a 127");

        hub.Show(On(Hub.Groups.First(g => g.Locked).Exes[0], "KeePass", Why.Excluded));
        tray.Fill();
        Equal(false, Here().Available, "en los de contraseñas no aparece");

        tray.Say("Corrigiendo de nuevo", "");   // sin texto Windows tiraría una excepción
    });
}
