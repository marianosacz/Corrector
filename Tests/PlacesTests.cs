namespace Corrector;

// Dónde se corrige: se puede prender lo que viene apagado, y el ícono dice por qué no corrige.
static partial class SelfTest
{
    static readonly HashSet<string> Nothing = [];

    static void T_Donde_prender_la_terminal()
    {
        var e = El(Element.Text, "TermControl", "", "XAML");
        var why = Field.Decide("windowsterminal.exe", e).Why;
        Equal(Why.Silent, why, "no dice cuándo se pide una clave: apagada");
        Check(Field.Trust(why, e), "y prendida a mano, corrige");
    }

    static void T_Donde_prender_un_juego() => OnScreen(() =>
    {
        var hub = NewHub();
        using var tray = new Tray(hub, () => { }, () => { }, visible: false);
        hub.Show(On("juego.exe", "Juego", Why.FullScreen));
        Equal((false, true, false), (MenuCheck(tray), MenuClick(hub, tray, Why.On), MenuClick(hub, tray, Why.FullScreen)), "apagado de fábrica, un clic lo prende y otro lo apaga");
        Why Of(params string[] allowed) => Field.Gate(new("juego.exe", "Juego", false), new(Nothing, allowed.ToHashSet()), false, () => true);
        Equal((Why.FullScreen, Why.On), (Of(), Of("juego.exe")), "a pantalla completa");
    });

    static void T_Donde_prender_la_barra_de_direcciones() => OnScreen(() =>
    {
        var hub = NewHub();
        var bar = Hub.Groups.Single(g => g.Exes.Contains(Field.Bar));
        Equal((false, false), (hub.IsOn(bar), bar.Locked), "apagada, y se puede prender");
        foreach (var e in new[]
        {
            El(Element.Edit, "OmniboxViewViews", "", "Chrome") with { ValueReadOnly = false },
            El(Element.ComboBox, "", "urlbar-input", "Gecko") with { ValueReadOnly = false, Writes = true },
        })
        {
            Equal(Why.Address, Field.Decide("chrome.exe", e).Why, "apagada");
            Equal(Why.On, Field.Decide("chrome.exe", e, true).Why, "prendida");
            var spot = Field.Place(1, new("chrome.exe", "Chrome", false), Why.On, Edge.Start, e);
            Check(spot is { Autocompletes: true, NoArrows: true, Sheet: false, List: false }, "completa sola lo que se escribe, y no tiene máximo");
        }
        Equal(Why.Address, Field.Decide("explorer.exe", El(Element.Edit, "Edit", "", "Win32") with { ValueReadOnly = false }, true).Why, "las rutas del Explorador, no");
        Equal(Why.Address, Field.Decide("word.exe", El(Element.Edit, "Edit", "1148", "Win32") with { ValueReadOnly = false }, true).Why, "el nombre de un archivo, tampoco");
    });

    // Un navegador que no contesta: no se ofrece prenderlo, porque ahí la elección no cuenta.
    static void T_Donde_navegador_que_no_contesta() => OnScreen(() =>
    {
        var hub = NewHub();
        using var tray = new Tray(hub, () => { }, () => { }, visible: false);
        hub.Show(Field.Place(1, new("chrome.exe", "Chrome", false), Why.Silent, Edge.Unknown, El(Element.Pane, "Chrome_WidgetWin_1")));
        Check(!hub.Status.On && !hub.Status.Help.Contains("prendelo"), hub.Status.Help);
        Equal(true, MenuCheck(tray), "el menú no lo muestra apagado");
    });

    // Un buscador con lista: no se corrige, y el ícono lo dice.
    static void T_Donde_buscador_con_lista()
    {
        var spot = Field.Place(1, new("chrome.exe", "Chrome", false), Why.On, Edge.Start, El(Element.ComboBox, "", "", "Chrome") with { ValueReadOnly = false });
        Check(spot.List && !Hub.Describe(spot).Item1, Hub.Describe(spot).Item2);
        Check(!On("excel.exe", "Excel").List, "una celda no");
    }

    // Cada motivo por el que no se corrige tiene su explicación.
    static void T_Donde_dice_por_que_no()
    {
        var titles = Enum.GetValues<Why>().Where(w => w is not (Why.On or Why.Paused or Why.Looking)).Select(w => Hub.Describe(On("word.exe", "Word", w))).ToList();
        Check(titles.All(t => !t.Item1 && t.Item2 != "" && t.Item3 != ""), "título y explicación");
        Equal(titles.Count, titles.Distinct().Count(), "cada uno, el suyo");
    }
}
