using System.Windows.Controls;

namespace Corrector;

// Lo que trae poder prender lo que viene apagado: contraseñas que no se anuncian, y lo que dice el ícono. Cada una falló antes del arreglo.
static partial class SelfTest
{
    // Una terminal: con la clave, el programa recibe las letras y no muestra ninguna. Shown es lo que se ve.
    sealed class FakeTerminal : FakeApp
    {
        public readonly System.Text.StringBuilder Shown = new("$ ");
        bool _hidden;
        public override void Type(char c)
        {
            base.Type(c);
            lock (Shown)
            {
                if (c == '\n') { Shown.Append(_hidden ? "\n$ " : "\nusuario@servidor's password: "); _hidden = !_hidden; }
                else if (!_hidden) Shown.Append(c);
            }
        }
        public override void Back() { base.Back(); if (!_hidden) lock (Shown) Shown.Length--; }
    }

    // La Terminal de Windows y la consola clásica, prendidas a mano. La primera palabra de la clave es la que se cambiaba: con las otras ya se notó que no se ven.
    static async Task T_Falla8_clave_en_una_terminal()
    {
        foreach (var (exe, e) in new[] { ("windowsterminal.exe", El(Element.Text, "TermControl", "", "XAML")), ("cmd.exe", El(Element.Document, "", "Text Area", password: null)) })
            foreach (var (keys, want) in new[] { ("ssh usuario@servidor\nmas de una\n", "ssh usuario@servidor\nmas de una\n"), ("# mas o menos mas ", "# más o menos más ") })
            {
                var why = Field.Decide(exe, e).Why;
                Check(Field.Trust(why, e), $"{exe}: {why}, y prendida corrige");
                var app = new FakeTerminal();
                using var field = new Field(() => Reply(Why.On, e with { Key = "1" }, Edge.Unknown, exe)) { FakeText = () => { lock (app.Shown) return app.Shown.ToString(); } };
                field.Start();
                await Until(() => field.Now.Why == Why.On, "la terminal");
                await Task.Delay(400);
                var pc = new FakePc(FakeAccents, app).With(field);
                foreach (var c in keys) { pc.Write(c.ToString()); await Task.Delay(60); }
                Equal(want, app.ToString(), exe);
            }
    }

    // PowerShell ignora las letras que le manda otro programa: en su línea de comandos se borraba y no se escribía nada.
    static void T_Falla8_linea_de_comandos_de_PowerShell()
    {
        foreach (var e in new[] { El(Element.Text, "TermControl", "", "XAML"), El(Element.Document, "", "Text Area", password: null) })
            foreach (var (before, corrects) in new[]
            {
                (@"PS C:\Users\usuario> ", false), ("Windows PowerShell   \r\n\r\n[servidor]: PS C:\\> git commit -m \"", false), ("(base) PS C:\\> ", false), ("PS C:\\> 'uno\r\n>> ", false),
                ("$ ", true), (@"C:\Users\usuario>", true), ("PS C:\\> claude\r\n> ", true), ("PS C:\\> ssh servidor\r\nusuario@servidor:~$ ", true),
            })
            {
                var shot = new Shot("hola mi corazon ");
                Field.Matches(new FakeChosenField(before + "hola mi corazon ", ""), e, shot, 9);
                Equal(corrects, shot.Known(true), $"{e.Class}{e.Id}: {before}");
            }
    }

    // Un programa prendido a mano que no contesta si el campo es de contraseña: si lo dice la etiqueta, alcanza.
    static void T_Falla8_no_dice_si_es_contrasena_pero_la_etiqueta_si()
    {
        foreach (var (label, trust) in new[] { ("Contraseña", false), ("Mensaje", true) })
        {
            var e = new Field().Examine(new FakeElement(Element.Edit, label, false, "Win32", null), 1, "raro.exe");
            Equal(trust, Field.Trust(Field.Decide("raro.exe", e).Why, e), label);
        }
    }

    // Quien prende uno donde no se distinguen las contraseñas se entera antes, en Ajustes, y también si lo prende desde el ícono.
    static void T_Falla8_avisa_de_las_contrasenas() => OnScreen(() =>
    {
        var hub = NewHub();
        var said = "";
        hub.Notice += (_, text) => said += text;
        foreach (var (exe, why, warns) in new[] { ("windowsterminal.exe", Why.Excluded, true), ("putty.exe", Why.Excluded, true), ("mstsc.exe", Why.Excluded, true), ("juego.exe", Why.FullScreen, true),
            ("raro.exe", Why.Silent, true), ("code.exe", Why.Excluded, false), ("word.exe", Why.Excluded, false) })
        {
            hub.Show(On(exe, "Raro", why));
            Equal(warns, hub.Status.Help.Contains("contraseña"), $"{exe}: {hub.Status.Help}");
            said = "";
            hub.Set(exe, "Raro", true);
            Equal(warns, said.Contains("contraseña"), $"{exe}, al prenderlo: {said}");
            said = "";
            hub.Set(exe, "Raro", false);
            Equal("", said, exe + ", al apagarlo");
        }
    });

    // Apagado a mano en una ventana y después a pantalla completa: un clic lo prende.
    static void T_Falla8_juego_apagado_en_ventana() => OnScreen(() =>
    {
        var hub = NewHub();
        using var tray = new Tray(hub, () => { }, () => { }, visible: false);
        HashSet<string> Chosen(bool on) => [.. hub.Store.Programs.Where(p => p.On == on).Select(p => p.Exe)];
        void Look(bool full) => hub.Show(On("juego.exe", "Juego", Field.Gate(new("juego.exe", "Juego", false), new(Chosen(false), Chosen(true)), false, () => full)));
        (Why, bool) Click(bool full) { Look(full); tray.Fill(); tray.Menu.Items[1].PerformClick(); Look(full); return (hub.Spot.Why, MenuCheck(tray)); }
        Equal((Why.Excluded, false), Click(false), "apagado en la ventana");
        Equal((Why.On, true), Click(true), "a pantalla completa, un clic lo prende");
        Equal((Why.FullScreen, false), Click(true), "y otro lo apaga");
    });

    // Ya está prendido y no contesta nada: ofrecer prenderlo hacía que el clic lo apagara.
    static void T_Falla8_prendido_y_no_contesta() => OnScreen(() =>
    {
        var hub = NewHub();
        using var tray = new Tray(hub, () => { }, () => { }, visible: false);
        hub.Show(On("raro.exe", "Raro", Why.Silent));
        Check(hub.Status.Help.Contains("prendelo"), "apagado: " + hub.Status.Help);
        tray.Fill();
        tray.Menu.Items[1].PerformClick();
        hub.Show(On("raro.exe", "Raro", Why.Silent));
        Check(MenuCheck(tray) && !hub.Status.Help.Contains("prendelo"), "prendido: " + hub.Status.Help);
    });

    // Con el cursor en la barra de direcciones se abre Ajustes y se la prende o se la apaga. En una página, lo que dice sigue valiendo.
    static void T_Falla8_la_barra_con_ajustes_adelante() => OnScreen(() =>
    {
        var hub = NewHub();
        var window = new SettingsWindow(hub);
        var box = (CheckBox)Rows(window.Groups)[Hub.Groups.ToList().FindIndex(g => g.Exes.Contains(Field.Bar))].Content;
        string Switch(Why why, string cls, bool on)
        {
            hub.Show(Field.Place(1, new("chrome.exe", "Chrome", false), why, Edge.Unknown, El(Element.Edit, cls, "", "Chrome") with { ValueReadOnly = false }));
            box.IsChecked = on;
            return window.StatusTitle.Text;
        }
        Equal("Listo para corregir", Switch(Why.Address, "OmniboxViewViews", true), "prendida");
        Equal("Listo para corregir", Switch(Why.On, "OmniboxViewViews", false), "apagada");
        Equal("Corrigiendo en Chrome", Switch(Why.On, "", true), "en una página");
    });
}
