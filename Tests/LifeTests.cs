using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Windows.Controls;

namespace Corrector;

// Arranque, ajustes y cierre. Cada una falló antes del arreglo.
static partial class SelfTest
{
    // Otro programa (antivirus, copia de seguridad) tiene abierto ajustes.json un instante, justo al arrancar.
    static void T_Vida_ajustes_en_uso()
    {
        Directory.CreateDirectory(DataFolder.Path);
        File.WriteAllText(DataFolder.File("ajustes.json"), "{ \"Words\": [\"locro\"] }");
        var busy = File.Open(DataFolder.File("ajustes.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        var free = Task.Delay(300).ContinueWith(_ => busy.Dispose());
        try { Equal("locro", string.Join(",", Store.Load().Words), "las palabras de la persona"); }
        catch (IOException e) { throw new InvalidOperationException("sin ajustes no hay ícono ni forma de cerrarlo: " + e.GetType().Name); }
        finally { free.Wait(); }
    }

    // La copia .roto de la vez anterior quedó de solo lectura (File.Copy copia también ese atributo).
    static void T_Vida_ajustes_rotos_dos_veces()
    {
        Directory.CreateDirectory(DataFolder.Path);
        var file = DataFolder.File("ajustes.json");
        File.WriteAllText(file, "");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            Store.Load();
            try { Store.Load(); }
            catch (UnauthorizedAccessException e) { throw new InvalidOperationException("la segunda vez no arranca: " + e.GetType().Name); }
        }
        finally { foreach (var f in Directory.GetFiles(DataFolder.Path)) File.SetAttributes(f, FileAttributes.Normal); }
    }

    // Lo deshecho una o dos veces puede ser un apellido o una clave: no llega al disco.
    static void T_Vida_deshecho_en_el_disco()
    {
        var store = new Store();
        string Saved() { store.Save(); return string.Join(",", Store.Load().Undone.Select(p => p.From)); }
        store.Undo("mariposa", "Mariposa"); store.Undo("mariposa", "Mariposa");
        Equal("", Saved(), "dos veces");
        Check(store.Undo("mariposa", "Mariposa"), "a la tercera avisa");
        Equal("mariposa", Saved(), "a la tercera se guarda, y se ve en Ajustes");
        Check(!store.Undo("mariposa", "Mariposa"), "no avisa otra vez");
        store.Forgive(store.Undone[0]);
        Equal("", Saved(), "olvidada");
        Check(!store.Undo("mariposa", "Mariposa"), "vuelve a contar de cero");
    }

    // Un clic en "Corregir en Raro" y lo que contestaría el campo después. own: cómo está ese programa si la persona no eligió nada.
    static bool MenuClick(Hub hub, Tray tray, Why own)
    {
        tray.Fill();
        tray.Menu.Items[1].PerformClick();
        hub.Show(On("raro.exe", "Raro", hub.Store.Programs.Find(p => p.Exe == "raro.exe")?.On switch { true => Why.On, false => Why.Excluded, null => own }) with { Forced = own != Why.On });
        return MenuCheck(tray);
    }

    static bool MenuCheck(Tray tray)
    {
        tray.Fill();
        return ((System.Windows.Forms.ToolStripMenuItem)tray.Menu.Items[1]).Checked;
    }

    // Un programa que no dice en qué campo está el cursor: prenderlo, apagarlo y volver a prenderlo desde el menú, con un clic cada vez.
    static void T_Vida_volver_a_prender_un_programa() => OnScreen(() =>
    {
        var hub = NewHub();
        using var tray = new Tray(hub, () => { }, () => { }, visible: false);
        hub.Show(On("raro.exe", "Raro", Why.Silent));
        bool Click() => MenuClick(hub, tray, Why.Silent);
        Equal((true, false, true), (Click(), Click(), Click()), "prender, apagar y volver a prender");

        hub.Store.Save();
        hub = NewHub();
        using var next = new Tray(hub, () => { }, () => { }, visible: false);
        hub.Show(On("raro.exe", "Raro"));
        Equal((false, true), (MenuClick(hub, next, Why.Silent), MenuClick(hub, next, Why.Silent)), "lo mismo si ya estaba prendido a mano desde antes de abrir Corrector");
    });

    // Word es mudo en un panel y contesta en la hoja: ahí el menú lo muestra prendido y un solo clic lo apaga, lo haya prendido a mano o no.
    static void T_Vida_apagar_uno_que_fue_mudo() => OnScreen(() =>
    {
        foreach (var byHand in (bool[])[false, true])
        {
            var hub = NewHub();
            using var tray = new Tray(hub, () => { }, () => { }, visible: false);
            hub.Show(On("raro.exe", "Raro", Why.Silent));
            if (byHand) MenuClick(hub, tray, Why.On);
            hub.Show(On("raro.exe", "Raro"));
            Equal(true, MenuCheck(tray), $"a mano {byHand}: ahí corrige y el menú lo dice");
            Equal(false, MenuClick(hub, tray, Why.On), $"a mano {byHand}: un clic lo apaga");
            Equal("raro.exe False", string.Join("|", hub.Store.Programs.Select(p => $"{p.Exe} {p.On}")), $"a mano {byHand}: queda anotado");
        }
    });

    // Por contrato, con Edge.Start la primera palabra lleva mayúscula.
    static string FakeCapital(string text, char key, Edge edge, int frozen) =>
        edge == Edge.Start && frozen == 0 && text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] : text;

    // Field miró el campo cuando estaba vacío (Edge.Start). Mientras el motor carga no hay ganchos y la persona ya escribe.
    static void T_Vida_arranca_a_mitad_de_palabra()
    {
        var w = new FakeWindows(FakeCapital);
        foreach (var c in "recet") w.Field.Type(c);   // todavía sin ganchos
        w.Keys.Fresh();                                // lo que hace el hilo apenas los pone
        w.Write("as ");
        Equal("recetas ", w.Text, "la palabra empezada antes de los ganchos no se toca");
    }

    // Un vigía de verdad mirando ganchos de mentira.
    static void Watching(FakeWindows w, Action test)
    {
        w.Keys.Reinstall ??= () => { };
        w.Keys.Unhook ??= () => true;
        var watch = new Thread(w.Keys.Watch);
        watch.Start();
        try { test(); }
        finally { w.Keys.Dispose(); watch.Join(); }
    }

    // Windows sacó en silencio el gancho del mouse, o nunca entró: el clic no pasa por Mouse. El puntero lo delata.
    static void T_Vida_clic_que_el_gancho_no_vio()
    {
        var w = new FakeWindows(FakeAccents);
        w.Keys.Pointer = () => 1;
        w.Write("uno dos mas");
        w.Field.Cursor = 7;   // clic justo después de "dos"
        w.Keys.Pointer = () => 2;
        w.Write(" ");
        Equal("uno dos  mas", w.Text, "hubo un clic que los ganchos no vieron: la corrección caería en otra palabra");
    }

    // El script de tildes de AutoHotkey, primero en la cadena: se queda con Alt derecho y con la letra, así que esas teclas tampoco las ven los ganchos.
    // No es un clic: después de una tilde y una pausa hay que seguir recordando la frase.
    static void T_Vida_una_tilde_no_es_un_clic()
    {
        var w = new FakeWindows(FakeAccents) { Ahk = true, AhkFirst = true };
        var last = (uint)Environment.TickCount;
        w.Keys.LastInput = () => Volatile.Read(ref last);
        w.Keys.Pointer = () => 1;
        Watching(w, () =>
        {
            w.Write("est");
            w.Accent('a');
            Thread.Sleep(130);                                      // lo que tarda la persona en soltar Alt
            Volatile.Write(ref last, (uint)Environment.TickCount);
            Thread.Sleep(500);                                      // y una pausa cualquiera
            w.Write(" mas ");
        });
        Equal("está más ", w.Typing.Text, "el recuerdo después de la tilde");
    }

    // El motor no vuelve: a los 5 segundos el programa se termina a sí mismo.
    static void T_Vida_se_termina_y_lo_dice()
    {
        using var hang = new ManualResetEvent(false);
        var w = new FakeWindows((s, _, _, _) => { if (s == "mas") hang.WaitOne(); return s; });
        var told = new List<string>();
        string? atKill = null;
        w.Keys.Died += () => told.Add("me cierro");
        w.Keys.Unhook = () => true;
        w.Keys.Reinstall = () => { };
        w.Keys.Kill = () =>
        {
            w.Drain();
            atKill = $"{string.Join(",", told)}, anotado: {File.Exists(DataFolder.File("errores.txt"))}";
            hang.Set();
        };
        var watch = new Thread(w.Keys.Watch);
        watch.Start();
        w.Write("mas ");
        w.Keys.Dispose();
        watch.Join();
        Equal("me cierro, anotado: True", atKill!, "avisa y lo deja anotado");
    }

    // Lo mismo que hacen Hub.Start y Hub.Show: el aviso llega al hilo de la pantalla y recién ahí se lee Now.
    static async Task T_Vida_icono_con_el_programa_anterior()
    {
        var answer = Reply(Why.On, El(Element.Edit) with { Key = "1" }, exe: "chrome.exe");
        using var field = new Field(() => Volatile.Read(ref answer));
        var ui = new ConcurrentQueue<Action>();
        var shown = "";
        field.Changed += spot => ui.Enqueue(() => { if (spot.Why != Why.Looking) shown = spot.Exe; });
        void Paint() { while (ui.TryDequeue(out var a)) a(); }

        field.Start();
        await Until(() => { Paint(); return shown == "chrome.exe"; }, "Chrome");
        await Task.Delay(500);

        // Alt + Tab a Word: cambió la ventana de adelante, y apenas contesta llega el aviso del foco de adentro.
        Volatile.Write(ref answer, Reply(Why.On, El(Element.Document, "_WwG") with { Key = "2" }, exe: "winword.exe"));
        field.Exclusions = Exclusions.None;                                  // Doubt(false), como un aviso de Windows
        await Until(() => field.Now is { Exe: "winword.exe", Why: Why.On }, "Word");
        field.Exclusions = Exclusions.None;                                  // el segundo aviso, antes de que la pantalla atienda
        Paint();
        await Until(() => field.Now is { Exe: "winword.exe", Why: Why.On }, "Word otra vez");
        await Task.Delay(700);
        Paint();
        Equal("winword.exe", shown, "el ícono y el menú quedan con el programa de antes");
    }

    // ---- Más casos, 2026-12-23: cada una falló antes del arreglo ----

    static void T_Vida_prender_con_ajustes_adelante() => OnScreen(() =>
    {
        var hub = NewHub();
        hub.Show(On("code.exe", "Visual Studio Code", Why.Excluded));
        var window = new SettingsWindow(hub);
        var box = (CheckBox)Rows(window.Groups)[Hub.Groups.ToList().FindIndex(g => g.Exes.Contains("code.exe"))].Content;
        box.IsChecked = true;
        hub.Show(On("corrector.exe", "Corrector", Why.NoField));   // es lo que contesta el campo con Ajustes adelante
        Equal("Listo para corregir", window.StatusTitle.Text, "prendido");
        box.IsChecked = false;
        Equal("Apagado en Visual Studio Code", window.StatusTitle.Text, "y vuelto a apagar");
    });

    static void T_Vida_quitar_un_mudo() => OnScreen(() =>
    {
        var hub = NewHub();
        using var tray = new Tray(hub, () => { }, () => { }, visible: false);
        hub.Show(On("raro.exe", "Raro", Why.Silent));
        Equal(true, MenuClick(hub, tray, Why.Silent), "prendido a mano");
        var window = new SettingsWindow(hub);
        Click(ButtonOf(window.Programs, 0));
        Equal(false, MenuCheck(tray), "quitado, el menú");
        Equal("No puedo corregir en Raro", window.StatusTitle.Text, "quitado, arriba en Ajustes");
        Equal(true, MenuClick(hub, tray, Why.Silent), "y se puede volver a prender con un clic");
    });

    static void T_Vida_boveda_no_se_puede_prender() =>
        Check(!Hub.Describe(On("keepass.exe", "KeePass", Why.Excluded)).Item3.Contains("prender"), "no hay dónde prenderlo");

    static void T_Vida_guardar_con_el_archivo_en_uso()
    {
        var store = new Store();
        store.Save();
        var busy = File.Open(DataFolder.File("ajustes.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var free = Task.Delay(300).ContinueWith(_ => busy.Dispose());
        store.Words.Add("locro");
        Errors.Safe(store.Save);
        free.Wait();
        Equal("locro", string.Join(",", Store.Load().Words), "la palabra agregada, al volver a abrir");
    }

    static void T_Vida_no_pude_guardar_y_lo_digo() => OnScreen(() =>
    {
        var hub = NewHub();
        hub.Store.Save();
        // Como si Start hubiera corrido, sin ganchos ni nada más: solo así Save escribe, y en la carpeta de la prueba.
        typeof(Hub).GetField("_live", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(hub, true);
        var said = "";
        hub.Notice += (title, _) => said = title;
        var file = DataFolder.File("ajustes.json");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try { hub.Save(); }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
        Equal("No pude guardar el cambio", said, "de solo lectura");
    });

    static void T_Vida_el_aviso_nombra_al_apartado()
    {
        Equal("winword.exe", Hub.NameOf(On("chrome.exe", "Google Chrome"), "winword.exe"), "ya hay otro adelante");
        Equal("Microsoft Word", Hub.NameOf(On("winword.exe", "Microsoft Word", Why.Looking), "winword.exe"), "sigue adelante");
    }

    static void T_Vida_apagado_desde_windows()
    {
        Equal((true, true), (Hub.TurnedOff(new byte[] { 3, 0, 0, 0 }), Hub.TurnedOff(new byte[] { 7 })), "apagado");
        Equal((false, false, false), (Hub.TurnedOff(new byte[] { 2, 0, 0, 0 }), Hub.TurnedOff(new byte[] { 6 }), Hub.TurnedOff(null)), "prendido o sin anotar");
    }
}
