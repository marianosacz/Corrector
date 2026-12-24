using System.Windows.Controls;

namespace Corrector;

// Ajustes decía una cosa y el programa hacía otra. Cada una falló antes del arreglo.
static partial class SelfTest
{
    // La página atrasada todavía muestra la comilla que un Retroceso enderezó. La que se acaba de escribir está inclinada, y borrarla no la borra.
    static void T_Falla9_comilla_enderezada()
    {
        var typing = new Typing(FakeOpening) { NoArrows = true };
        void Write(string text) { foreach (var c in text) if (c == '\b') typing.Backspace(); else typing.Char(c); }
        Write("s\"\b\b\bs\"");   // la endereza, y con los otros dos la borra
        typing.Shoot()!.Compare("s\"", true);
        Check(typing.Char('?').Edit == null, "corrigió sobre una comilla que puede estar inclinada");
    }

    // Lo mismo con Ctrl+Retroceso, en una página que muestra lo de cinco teclas antes.
    static void T_Falla9_comilla_enderezada_con_control()
    {
        for (var late = 0; late < 9; late++)
        {
            var app = new FakeQuotes(2);
            var pc = new FakePc(FakeOpening, app);
            var spot = new Spot(1, "chrome.exe", "Chrome", Why.On, Edge.Start, false, true);
            var shown = new List<string> { "" };
            var (ctrl, down, shot) = (false, pc.Keys.Down, (Shot?)null);
            string View() => shown[Math.Max(0, shown.Count - 1 - late)];
            (pc.Keys.Now, pc.Keys.See, pc.Keys.Down) = (() => spot, s => shot = s, vk => down(vk) || (ctrl && vk == 0x11));
            pc.Keys.Check = (s, _) => { s.Compare(View(), false, s.Open); return true; };
            void Write(string text) { foreach (var c in text) { pc.Write(c.ToString()); shown.Add(app.ToString()!); shot?.Compare(View(), false, shot.Open); } }
            void Word() { ctrl = true; pc.Press(0x08); ctrl = false; shown.Add(app.ToString()!); }
            Write("dijo \"s\"");
            Word();                                    // la endereza
            app.Back(); Word();                        // la segunda borra la palabra: s\"
            Write("s\"?");
            var text = app.ToString()!.Replace("¿", "").Replace('“', '"').Replace('”', '"');
            Equal("dijo \"s\"?", text, $"{late} teclas atrás");
        }
    }

    // En Word se apartó. Para ver por qué, la persona abre Ajustes: antes de la ventana quedan adelante la barra de tareas o el buscador.
    static void T_Falla9_ajustes_desde_el_icono() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        string After(string exe, Why why)
        {
            hub.Show(On("winword.exe", "Word", Why.Slow));
            hub.Show(On(exe, "Windows", why));
            hub.Show(On("corrector.exe", "Corrector", Why.NoField));
            window.Refresh();
            return window.StatusTitle.Text;
        }
        var button = Field.Decide("explorer.exe", El(50000, "SystemTray.NormalButton", "", "XAML")).Why;
        foreach (var (exe, why) in new[] { ("explorer.exe", button), ("startmenuexperiencehost.exe", Why.Silent), ("searchhost.exe", Why.On) }) Equal("Me aparté en Word", After(exe, why), exe);
        Equal("Acá no corrijo: es una dirección o un archivo", After("explorer.exe", Why.Address), "un nombre de archivo");
        Equal("Acá no corrijo: es una contraseña", After("explorer.exe", Why.Password), "la clave del Wi-Fi");
    });

    // En el buscador de Inicio sí se corrige, y el ícono seguía diciendo que no por el programa de antes. Al salir vuelve lo de antes.
    static void T_Falla9_buscador_de_inicio() => OnScreen(() =>
    {
        var search = Field.Decide("searchhost.exe", El(Element.Edit, "TextBox", "SearchTextBox", "XAML") with { ValueReadOnly = false }).Why;
        Equal(Why.On, search, "el buscador");
        foreach (var why in new[] { Why.Excluded, Why.Password, Why.Slow, Why.On })
            foreach (var (exe, next) in new[] { ("explorer.exe", Why.NoField), ("corrector.exe", Why.NoField), ("startmenuexperiencehost.exe", Why.Silent) })
            {
                var hub = NewHub();
                hub.Show(On("winword.exe", "Word", why));
                var before = hub.Status;
                hub.Show(On("startmenuexperiencehost.exe", "Inicio", Why.Silent));
                Equal(before, hub.Status, $"{why}: Inicio");
                for (var i = 0; i < 2; i++) hub.Show(On("searchhost.exe", "Buscar", search));
                Equal((true, "Corrigiendo en Buscar"), (hub.Status.On, hub.Status.Title), $"{why}: el buscador");
                hub.Show(On(exe, "Windows", next));
                Equal(before, hub.Status, $"{why}: después, {exe}");
                Equal("winword.exe", hub.Program!.Exe, "el del menú");
            }
    });

    // Una vez no contestó y la persona lo prendió; ahora contesta y se corrige solo. Al quitarlo de la lista sigue igual.
    static void T_Falla9_quitar_uno_que_ahora_contesta() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub) { Focusing = _ => { } };
        hub.Show(On("winword.exe", "Word", Why.Silent));
        hub.Set("winword.exe", "Word", true);
        hub.Show(On("winword.exe", "Word"));
        window.Refresh();
        Click(ButtonOf(window.Programs, 0));
        Equal((0, true, "Corrigiendo en Word"), (hub.Store.Programs.Count, hub.CorrectsIn("winword.exe"), window.StatusTitle.Text), "después de Quitar");
    });

    // La fila quedaba con una copia vieja del programa y su botón no encontraba qué quitar.
    static void T_Falla9_quitar_no_quitaba() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub) { Focusing = _ => { } };
        void Toggle(Why why) { hub.Show(On("raro.exe", "Raro", why)); hub.Set("raro.exe", "Raro", !hub.CorrectsIn("raro.exe")); }
        Toggle(Why.On);
        window.Refresh();
        Toggle(Why.Excluded);
        Toggle(Why.Silent);
        Toggle(Why.On);
        window.Refresh();
        Click(ButtonOf(window.Programs, 0));
        Equal(0, hub.Store.Programs.Count, "la lista");
    });

    // Un escritorio remoto a pantalla completa, y se prende su grupo.
    static void T_Falla9_grupo_prendido_a_pantalla_completa() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        hub.Show(On("mstsc.exe", "Escritorio remoto", Why.FullScreen));
        var at = Hub.Groups.ToList().FindIndex(g => g.Exes.Contains("mstsc.exe"));
        ((CheckBox)Rows(window.Groups)[at].Content).IsChecked = true;
        Equal((true, "Listo para corregir"), (hub.CorrectsIn("mstsc.exe"), window.StatusTitle.Text), "prendido");
        ((CheckBox)Rows(window.Groups)[at].Content).IsChecked = false;
        Equal((false, "Apagado en Escritorio remoto"), (hub.CorrectsIn("mstsc.exe"), window.StatusTitle.Text), "apagado");
    });
}
