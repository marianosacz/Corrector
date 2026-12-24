using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Corrector;

// PNG de la ventana y del menú sin mostrar nada: Corrector.exe --render carpeta [parte del nombre]
static class Render
{
    const double Dpi = 144;
    // Lo que queda adentro de una ventana de 720 x 760 y de la más chica, sin el borde ni la barra de título.
    const double Width = 704, Height = 721, Narrow = 544;
    static string _folder = "", _only = "", _theme = "";

    public static int Run(string folder, string? only)
    {
        _folder = Directory.CreateDirectory(folder).FullName;
        _only = only ?? "";
        var data = Directory.CreateTempSubdirectory("corrector-render-");
        DataFolder.Path = data.FullName;   // nunca la carpeta real
        var app = new App();
        app.InitializeComponent();
        try
        {
            foreach (var (name, mode) in new[] { ("oscuro", ThemeMode.Dark), ("claro", ThemeMode.Light) })
            {
                app.ThemeMode = mode;
                _theme = name;
                Screens();
            }
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(_folder, "error.txt"), e.ToString());
            return 1;
        }
        finally { data.Delete(true); }
    }

    static Hub New(Why why = Why.NoField, string exe = "", string name = "")
    {
        var hub = new Hub(Dispatcher.CurrentDispatcher);
        hub.Show(new Spot(1, exe, name, why, Edge.Start, false, false));
        return hub;
    }

    static Hub Chrome(Why why = Why.On) => New(why, "chrome.exe", "Google Chrome");

    static Hub Full()
    {
        var hub = Chrome();
        var s = hub.Store;
        s.Programs.AddRange([
            new("chrome.exe", "Google Chrome", false),
            new("windowsterminal.exe", "Terminal", true),
            new("gestion.exe", "Sistema de Gestión Integral de Facturación y Stock para Comercios Minoristas (Edición Profesional)", false),
            new("largo.exe", "ProgramaConUnNombreLarguisimoSinNingunEspacioParaCortarEnNingunLadoDeLaPantalla.exe", false),
        ]);
        s.Words.AddRange(["martina", "telgopor", "supercalifragilisticoespialidosoexpialidocioso", "pepito"]);
        s.Undone.AddRange([
            new("tambien", "también", Store.Enough),
            new("como estas?", "¿cómo estás?", Store.Enough),
            new("el porgrama de la compu que usamos todos los dias en la oficina", "el programa de la compu que usamos todos los días en la oficina", Store.Enough),
        ]);
        s.Groups.Add(Hub.Groups[0].Name);
        hub.StartWithWindows = true;
        return hub;
    }

    static void Screens()
    {
        Shot("nuevo", New());
        Shot("nuevo-entero", New(), height: 0);
        Shot("chrome", Chrome());
        var paused = Chrome();
        paused.Paused = true;
        Shot("pausa", paused);
        Shot("contrasena", Chrome(Why.Password));
        Shot("listas", Full(), height: 0);
        Shot("angosta", Full(), Narrow, height: 0);
        Shot("angosta-arriba", Chrome(Why.Silent), Narrow, 441);
        Shot("texto150", Full(), scale: 1.5);
        Shot("texto150-entero", Full(), height: 0, scale: 1.5);
        var taken = New();
        typeof(Hub).GetProperty(nameof(Hub.PauseKeysWork))!.SetValue(taken, false);
        Shot("avisos", taken, height: 0, after: w =>
        {
            w.NewWord.Text = "dos palabras";
            w.Add.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        });
        Menu("menu", Chrome());
        Menu("menu-largo", New(Why.On, "gestion.exe", "Gestión & Stock para Comercios Minoristas (Edición Profesional)"));
    }

    // height 0 = la página entera. scale: 1.5 = texto un 50 % más grande. after: para escribir algo antes de la foto.
    static void Shot(string name, Hub hub, double width = Width, double height = Height, double scale = 1, Action<SettingsWindow>? after = null)
    {
        name = $"{name}-{_theme}";
        if (!name.Contains(_only)) return;
        var window = new SettingsWindow(hub);
        after?.Invoke(window);
        var back = Stage(window, width, height, scale);
        var map = new RenderTargetBitmap((int)Math.Ceiling(back.ActualWidth * Dpi / 96), (int)Math.Ceiling(back.ActualHeight * Dpi / 96), Dpi, Dpi, PixelFormats.Pbgra32);
        map.Render(back);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(map));
        using var file = File.Create(Path.Combine(_folder, name + ".png"));
        png.Save(file);
    }

    static void Menu(string name, Hub hub)
    {
        name = $"{name}-{_theme}";
        if (!name.Contains(_only)) return;
        using var tray = new Tray(hub, () => { }, () => { }, visible: false);
        tray.Fill();
        tray.Dress(_theme == "oscuro");
        var menu = tray.Menu;
        menu.PerformLayout();
        menu.Size = menu.GetPreferredSize(System.Drawing.Size.Empty);
        using var map = new System.Drawing.Bitmap(menu.Width, menu.Height);
        menu.DrawToBitmap(map, new System.Drawing.Rectangle(0, 0, menu.Width, menu.Height));
        map.Save(Path.Combine(_folder, name + ".png"));
    }

    // La ventana ya dibujada, sin mostrarla.
    public static FrameworkElement Stage(SettingsWindow window, double width = Width, double height = Height, double scale = 1)
    {
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        if (scale != 1) content.LayoutTransform = new ScaleTransform(scale, scale);
        var back = new Border { Child = content };
        back.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        back.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        VisualTreeHelper.SetRootDpi(back, new DpiScale(Dpi / 96, Dpi / 96));   // redondeo a píxeles como en una pantalla al 150 %
        void Layout(double tall)
        {
            var size = new Size(width, tall);
            for (var i = 0; i < 2; i++)
            {
                back.Measure(size);
                back.Arrange(new Rect(size));
                back.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(30));
            }
        }
        Layout(height > 0 ? height : Height);
        if (height == 0) Layout(Math.Ceiling(window.Scroll.ExtentHeight * scale));
        return back;
    }

    // Colgado de una ventana de mensajes, que nunca se ve ni toma el foco: suelto, WPF da todo por escondido.
    public static HwndSource Hidden(FrameworkElement root)
    {
        var source = new HwndSource(new("prueba", (int)root.ActualWidth, (int)root.ActualHeight) { ParentWindow = -3, WindowStyle = 0 }) { RootVisual = root };
        root.UpdateLayout();
        return source;
    }

    // Lo que encuentra un lector de pantalla, en su orden.
    public static List<string> Spoken(FrameworkElement root)
    {
        using var source = Hidden(root);
        var said = new List<string>();
        void Walk(AutomationPeer peer)
        {
            if (peer is UIElementAutomationPeer { Owner.IsVisible: false }) return;
            if (peer.IsControlElement() && peer.GetName() != "") said.Add($"{peer.GetAutomationControlType()}: {peer.GetName()}");
            foreach (var child in peer.GetChildren() ?? []) Walk(child);
        }
        Walk(new FrameworkElementAutomationPeer(root));
        return said;
    }

    static void Pump(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(time, DispatcherPriority.ApplicationIdle, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
}
