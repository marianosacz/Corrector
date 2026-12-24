using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Corrector;

// La única ventana: estado y ajustes, en una sola página. Todo lo que se toca se guarda en el momento.
partial class SettingsWindow : Window
{
    // Una fila de una lista. Key identifica lo que muestra; Spoken es el nombre de su botón para el lector de pantalla.
    sealed record Item(string Key, string Text, string? Detail, string Button, string Spoken, Action Remove);

    readonly Hub _hub;
    readonly List<(CheckBox Box, Func<bool> Get)> _switches = [];
    bool _loading;   // se están volcando los datos del Hub a los controles: no es la persona

    // Las pruebas lo cambian: poner el foco de verdad necesita una ventana a la vista.
    internal Action<UIElement> Focusing = target => target.Focus();

    public SettingsWindow(Hub hub)
    {
        _hub = hub;
        InitializeComponent();
        // En una notebook con la escala alta no entra, y centrada dejaría afuera la barra de título.
        var area = SystemParameters.WorkArea;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, area.Width), Math.Min(MinHeight, area.Height));
        (Width, Height) = (Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        using (var icon = typeof(SettingsWindow).Assembly.GetManifestResourceStream("corrige.ico")!)
            Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Version.Text = $"Corrector {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}";

        var store = hub.Store;
        Switch(Accents, () => store.Accents, on => { store.Accents = on; hub.Save(); });
        Switch(Capitals, () => store.Capitals, on => { store.Capitals = on; hub.Save(); });
        Switch(Marks, () => store.Marks, on => { store.Marks = on; hub.Save(); });
        Switch(Spaces, () => store.Spaces, on => { store.Spaces = on; hub.Save(); });
        Switch(Typos, () => store.Typos, on => { store.Typos = on; hub.Save(); });
        Switch(Startup, () => hub.StartWithWindows, on => hub.StartWithWindows = on);
        foreach (var group in Hub.Groups.Where(g => !g.Locked))
        {
            var box = new CheckBox { Style = (Style)FindResource("Switch"), Content = "No corrige", Tag = "Corrige" };
            // Prendido = ahí sí corrige: el nombre lo dice, y la palabra de al lado también.
            AutomationProperties.SetName(box, "Corregir en " + char.ToLower(group.Name[0]) + group.Name[1..]);
            AutomationProperties.SetHelpText(box, group.Detail);
            Switch(box, () => hub.IsOn(group), on => hub.Set(group, on));
            Groups.Children.Add(Row(group.Name, group.Detail, box, first: Groups.Children.Count == 0));
        }

        Pause.Click += (_, _) => { hub.Paused = !hub.Paused; Refresh(); };
        Add.Click += (_, _) => AddWord();
        NewWord.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            AddWord();
        };
        NewWord.TextChanged += (_, _) => Say(WordNote, "");

        // Solo mientras está a la vista: en la bandeja no hay nada que dibujar.
        IsVisibleChanged += (_, _) =>
        {
            hub.Changed -= Refresh;
            if (!IsVisible) return;
            hub.Changed += Refresh;
            Refresh();
        };
        Refresh();
    }

    // Cambia textos y marcas en el lugar; las listas se rearman solo si cambiaron, así no se pierden el foco ni el desplazamiento.
    public void Refresh()
    {
        var (_, title, help) = _hub.Status;
        Say(StatusTitle, title);
        StatusHelp.Text = help;
        StatusMark.Content = Tray.FaceOf(_hub);
        Pause.Content = _hub.Paused ? "Seguir" : "Pausar";
        PauseHint.Text = _hub.PauseKeysWork
            ? $"Para pausar o seguir desde cualquier programa: {Hub.PauseKeys}."
            : $"Otro programa ya usa el atajo {Hub.PauseKeys}. Podés pausar desde acá o desde el ícono al lado del reloj.";

        _loading = true;
        foreach (var (box, get) in _switches) box.IsChecked = get();
        _loading = false;

        var store = _hub.Store;
        // Lo último agregado va arriba, así se ve apenas entra.
        Fill(Programs, (UIElement)((HeaderedContentControl)Groups.Children[^1]).Content,
            [.. store.Programs.AsEnumerable().Reverse().Select(p => new Item($"{p.Exe}\n{p.Name}\n{p.On}", p.Name, p.On ? "Corrige" : "No corrige",
                "Quitar", $"Quitar {p.Name}", () => _hub.Remove(p)))]);
        NoPrograms.Visibility = Visible(store.Programs.Count == 0);
        Fill(Words, NewWord,
            [.. store.Words.AsEnumerable().Reverse().Select(w => new Item(w, w, null, "Quitar", $"Quitar {w}", () => store.Words.Remove(w)))]);
        Fill(Undone, Startup,
            [.. store.Undone.Where(p => p.Times >= Store.Enough).Reverse().Select(p => new Item($"{p.From}\n{p.To}\n{p.Times}", $"{p.From} → {p.To}", null,
                "Volver a corregir", $"Volver a corregir {p.From} a {p.To}", () => store.Forgive(p)))]);
        UndoneSection.Visibility = Visible(Undone.Children.Count > 0);
    }

    void Switch(CheckBox box, Func<bool> get, Action<bool> set)
    {
        _switches.Add((box, get));
        // Checked y no Click: el lector de pantalla cambia la marca sin hacer clic.
        RoutedEventHandler changed = (_, _) =>
        {
            if (_loading) return;
            set(box.IsChecked == true);
            Refresh();
        };
        box.Checked += changed;
        box.Unchecked += changed;
    }

    void AddWord()
    {
        var word = NewWord.Text.Trim().ToLowerInvariant();
        if (word == "") return;
        if (word.Any(char.IsWhiteSpace))
        {
            Say(WordNote, "Poné una palabra por vez, sin espacios.");
            return;
        }
        NewWord.Clear();
        if (_hub.Store.Words.Contains(word))
        {
            Say(WordNote, "Esa palabra ya está en la lista.");
            return;
        }
        _hub.Store.Words.Add(word);
        _hub.Save();
        Refresh();
    }

    // ---------- Listas ----------

    // empty: a dónde va el foco cuando la lista se queda sin nada.
    void Fill(Panel list, UIElement empty, List<Item> items)
    {
        var rows = list.Children.OfType<HeaderedContentControl>().ToList();
        if (rows.Select(r => r.Uid).SequenceEqual(items.Select(i => i.Key))) return;

        var had = rows.FindIndex(r => r.IsKeyboardFocusWithin);
        var key = had < 0 ? "" : rows[had].Uid;
        list.Children.Clear();
        foreach (var item in items)
        {
            var button = new Button { Content = item.Button, MinWidth = 96 };
            AutomationProperties.SetName(button, item.Spoken);
            // Arriba de la primera palabra está el cuadro para agregar; en las otras listas, el borde de la tarjeta.
            var row = Row(item.Text, item.Detail, button, first: list.Children.Count == 0 && list != Words);
            row.Uid = item.Key;
            row.MinHeight = 52;
            button.Click += (_, _) =>
            {
                var at = list.Children.IndexOf(row);
                if (at < 0) return;
                item.Remove();
                _hub.Save();
                Refresh();
                FocusRow(list, at, empty);
            };
            list.Children.Add(row);
        }
        if (had < 0) return;
        var now = items.FindIndex(i => i.Key == key);
        FocusRow(list, now < 0 ? had : now, empty);
    }

    // El botón de la fila que quedó en ese lugar, o el de la última.
    void FocusRow(Panel list, int at, UIElement empty)
    {
        list.UpdateLayout();   // una fila recién puesta todavía no puede tomar el foco
        Focusing(list.Children.Count == 0 ? empty : (UIElement)((HeaderedContentControl)list.Children[Math.Min(at, list.Children.Count - 1)]).Content);
    }

    HeaderedContentControl Row(string text, string? detail, object control, bool first) => new()
    {
        Style = (Style)FindResource("Line"), Header = text, Tag = detail, Content = control, BorderThickness = new(0, first ? 0 : 1, 0, 0),
    };

    // ---------- Comunes ----------

    // Un texto que además se anuncia cuando cambia.
    static void Say(TextBlock block, string text)
    {
        block.Visibility = Visible(text != "");
        if (block.Text == text) return;
        block.Text = text;
        UIElementAutomationPeer.CreatePeerForElement(block)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    static Visibility Visible(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
}
