using System.Reflection;
using System.Windows.Controls;

namespace Corrector;

// Lo que dicen el ícono y Ajustes es lo que de verdad pasa: recorridos al azar por programas que contestan, que no, contraseñas, grupos y la lista.
static partial class SelfTest
{
    static void T_Pantalla_dice_lo_que_hace() => OnScreen(() =>
    {
        var edit = El(Element.Edit, "Edit", "", "Win32") with { ValueReadOnly = false };
        var pane = El(Element.Pane, "Lienzo");
        var web = El(Element.Edit, "", "", "Chrome") with { ValueReadOnly = false, Writes = true };
        (string Exe, string Kind, Element? E, bool Full)[] places =
        [
            ("word.exe", "texto", edit, false), ("word.exe", "mudo", pane, false), ("word.exe", "nada", null, false), ("word.exe", "clave", edit with { Password = true }, false),
            ("raro.exe", "mudo", pane, false), ("raro.exe", "texto", edit, false), ("raro.exe", "clave", edit with { Password = true }, false),
            ("juego.exe", "lleno mudo", pane, true), ("juego.exe", "lleno nada", null, true), ("juego.exe", "lleno clave", edit with { Password = true }, true),
            ("juego.exe", "ventana texto", edit, false), ("juego.exe", "ventana mudo", pane, false),
            ("windowsterminal.exe", "renglón", El(Element.Text, "TermControl", "", "XAML"), false), ("windowsterminal.exe", "buscar", edit, false), ("windowsterminal.exe", "nada", null, false),
            ("mintty.exe", "mudo", pane, false), ("mstsc.exe", "lleno", pane, true), ("mstsc.exe", "mudo", pane, false),
            ("chrome.exe", "texto", web, false), ("chrome.exe", "clave", web with { Password = true }, false), ("chrome.exe", "barra", web with { Class = "OmniboxViewViews" }, false),
            ("chrome.exe", "ventana", El(Element.Pane, "Chrome_WidgetWin_1"), false), ("chrome.exe", "lista", web with { Type = Element.ComboBox }, false), ("chrome.exe", "lleno", web, true),
            ("code.exe", "texto", web, false), ("code.exe", "código", web with { Class = "native-edit-context" }, false),
            ("searchhost.exe", "buscar", El(Element.Edit, "TextBox", "SearchTextBox", "XAML") with { ValueReadOnly = false }, false),
            ("keepass.exe", "texto", edit, false), ("keepass.exe", "lleno", edit, true),
        ];
        var random = new Random(9);
        for (var run = 0; run < 1500; run++)
        {
            var hub = NewHub();
            var field = (Field)typeof(Hub).GetField("_field", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(hub)!;
            hub.Save();
            using var tray = new Tray(hub, () => { }, () => { }, visible: false);
            var window = new SettingsWindow(hub) { Focusing = _ => { } };
            var did = "";
            var at = places[random.Next(places.Length)];
            var settings = false;
            hub.Show(Real(at));

            // Lo mismo que hace Field.Ask con un campo de verdad.
            Spot Real((string Exe, string Kind, Element? E, bool Full) p)
            {
                var host = new Host(p.Exe, p.Exe, false);
                var forced = false;
                var why = Field.Gate(host, field.Exclusions, false, () => forced = p.Full);
                if (why != Why.On) return Field.Place(1, host, why, Edge.Unknown, null);
                why = Field.Decide(p.Exe, p.E, field.Exclusions.Allowed.Contains(Field.Bar)).Why;
                if (Field.Trust(why, p.E) && p.Exe != "chrome.exe" && field.Exclusions.Allowed.Contains(p.Exe)) (why, forced) = (Why.On, true);
                if (why == Why.Looking) why = p.E is { Web: true } ? Why.NoField : Why.Silent;
                return Field.Place(1, host, why, Edge.Unknown, p.E) with { Forced = forced };
            }

            for (var i = random.Next(2, 12); i > 0; i--)
            {
                switch (random.Next(6))
                {
                    case 0 or 1:
                        (settings, at) = (false, places[random.Next(places.Length)]);
                        did += $" / [{at.Exe} {at.Kind}]";
                        hub.Show(Real(at));
                        break;
                    case 2 or 3:
                        if (settings) hub.Show(Real(at));
                        settings = false;
                        tray.Fill();
                        if (!tray.Menu.Items[1].Available) break;
                        did += $" / ícono {hub.Program!.Exe}";
                        tray.Menu.Items[1].PerformClick();
                        hub.Show(Real(at));
                        break;
                    case 4:
                        settings = true;
                        hub.Show(On("corrector.exe", "Corrector", Why.NoField));
                        window.Refresh();
                        var group = random.Next(Hub.Groups.Count(g => !g.Locked));
                        var box = (CheckBox)Rows(window.Groups)[group].Content;
                        box.IsChecked = box.IsChecked != true;
                        did += $" / {Hub.Groups[group].Name}: {box.IsChecked}";
                        break;
                    default:
                        settings = true;
                        hub.Show(On("corrector.exe", "Corrector", Why.NoField));
                        window.Refresh();
                        var count = window.Programs.Children.Count;
                        if (count == 0) break;
                        var row = random.Next(count);
                        did += $" / quitar {Rows(window.Programs)[row].Header}";
                        Click(ButtonOf(window.Programs, row));
                        Equal(count - 1, window.Programs.Children.Count, "Quitar no quitó:" + did);
                        break;
                }
                var real = Real(at);
                var acts = real.Why == Why.On && !real.List;
                if (hub.Spot.Exe == at.Exe)
                {
                    Check(acts || !hub.Status.On, $"dice que corrige y no ({at.Exe} {at.Kind}: {real.Why}):{did}");
                    Check(!acts || hub.Status.On || hub.Status.Title == "Listo para corregir", $"dice «{hub.Status.Title}» y corrige ({at.Exe} {at.Kind}):{did}");
                    Check(!acts || hub.CorrectsIn(at.Exe), $"sin tilde en el menú y corrige ({at.Exe} {at.Kind}):{did}");
                }
                foreach (var p in places)
                {
                    if (Real(p).Why != Why.On) continue;
                    var chosen = hub.Store.Programs.Find(x => x.Exe == p.Exe)?.On;
                    var grouped = Hub.Groups.FirstOrDefault(g => g.Exes.Contains(p.Exe));
                    Check(p.E?.Password != true && !Hub.Locked(p.Exe) && chosen != false, $"corrige donde no debe ({p.Exe} {p.Kind}):{did}");
                    Check(chosen == true || (grouped != null ? hub.IsOn(grouped) : !p.Full && p.E?.Type is not (Element.Pane or Element.Text)), $"corrige sin que lo hayan prendido ({p.Exe} {p.Kind}):{did}");
                }
            }
        }
    });
}
