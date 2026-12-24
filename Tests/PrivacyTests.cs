using System.Reflection;
using Microsoft.Win32;

namespace Corrector;

// Contraseñas y privacidad. Cada una falló antes del arreglo.

static partial class SelfTest
{
    // Inicio de sesión en dos pasos: la página pasa el mismo <input> a contraseña sin mover el foco, antes de la primera letra o recién después.
    static async Task T_Privacidad_mismo_campo_pasa_a_contrasena()
    {
        foreach (var late in (bool[])[false, true])
        {
            var user = El(Element.Edit, framework: "Chrome") with { Key = "1", ValueReadOnly = false, Writes = true };
            var secret = Reply(Why.Password, user with { Password = true }, exe: "chrome.exe");
            var answer = Reply(Why.On, user, Edge.Start, "chrome.exe");
            using var field = new Field(() => Volatile.Read(ref answer));
            field.Start();
            await Until(() => field.Now.Why == Why.On, "el usuario");
            await Task.Delay(500);   // que termine de repasar
            var pc = new FakeWindows((s, key, _, _) => key == '!' ? "¡" + s : s);
            (pc.Keys.Now, pc.Keys.Look, pc.Keys.See) = (() => field.Now, field.Look, field.See);
            pc.Write("usuario\n");
            await Task.Delay(1500);
            if (!late) Volatile.Write(ref answer, secret);
            pc.Write("p");
            if (late) await Task.Delay(200);
            Volatile.Write(ref answer, secret);
            await Until(() => field.Now.Why == Why.Password, $"contraseña, tarde={late}", 700);
            pc.Write("erro");
            Equal("", pc.Typing.Text, "lo que se recuerda");
            pc.Packet('!');
            Equal("usuario\nperro!", pc.Text, "la contraseña");
        }
    }

    // La caja del nombre y la de la ruta en Abrir y Guardar, que corren adentro de cualquier programa.
    static void T_Privacidad_abrir_y_guardar()
    {
        foreach (var id in (string[])["1148", "1001", "1152", "41477"])
            Decides("chrome.exe", El(Element.Edit, "Edit", id, "Win32") with { ValueReadOnly = false, Edge = Edge.Start }, Why.Address);
        Decides("algo.exe", El(Element.Edit, "Edit", "1002", "Win32") with { ValueReadOnly = false, Edge = Edge.Start }, Why.On, Edge.Start);
        Decides("chrome.exe", El(Element.Edit, "", "1001", "Chrome") with { ValueReadOnly = false, Edge = Edge.Start }, Why.On, Edge.Start);
    }

    // Un campo de Chrome que contesta lo que se le pone.
    sealed class FakeElement(int type, string label, bool lines, string framework = "Chrome", bool? password = false) : Field.IElement
    {
        public void _VtblGap1_7() { }
        public void _VtblGap2_1() { }
        public void _VtblGap3_2() { }
        public int GetCurrentPropertyValue(int id, out Field.Variant value) { value = default; return 1; }
        public object? GetCurrentPropertyValueEx(int id, bool ignoreDefault) => id == 30005 ? label : null;
        public object? GetCachedPropertyValueEx(int id, bool ignoreDefault) => id switch
        {
            30003 => type, 30024 => framework, 30019 => password, 30046 => false, 30043 or 30149 => true, 30102 => $"multiline={(lines ? "true" : "false")}", _ => null,
        };
        public object? GetCurrentPattern(int id) => null;
    }

    static Why Labelled(string label, int type = Element.Edit, bool lines = false) =>
        Field.Decide("chrome.exe", new Field().Examine(new FakeElement(type, label, lines), 1, "chrome.exe")).Why;

    static void T_Privacidad_clave_en_varios_renglones()
    {
        foreach (var label in (string[])["Puntos clave de la reunión", "¿Cuál fue la clave del éxito?", "Escribe un mensaje para Grupo Clave"])
            Equal(Why.On, Labelled(label, lines: true), label);
        Equal(Why.Password, Labelled("Clave"), "en un renglón");
        Equal(Why.Password, Labelled("Pegá tu contraseña", lines: true), "contraseña, siempre");
    }

    static void T_Privacidad_etiquetas_de_contrasena()
    {
        foreach (var label in (string[])["Contraseña", "Contraseña1", "Contrasen\u0303a", "Contrasena", "Tus claves", "Clave2", "Pass", "Usuario / Pass:", "Pwd", "Passwd", "Password2", "confirm_password", "Passphrase", "Frase secreta de recuperación", "Secret Recovery Phrase"])
            foreach (var type in (int[])[Element.Edit, Element.ComboBox])
                Equal(Why.Password, Labelled(label, type), $"{label}, tipo {type}");
        foreach (var label in (string[])["Escribe a Ana Clavero", "Compass", "Passenger", "Pasaje", "Autoclave", "Código", "Buscar", ""])
            foreach (var type in (int[])[Element.Edit, Element.ComboBox])
                Equal(Why.On, Labelled(label, type), $"{label}, tipo {type}");
    }

    // Terminada la comparación, el hilo del campo no se queda con lo escrito.
    static async Task T_Privacidad_la_foto_se_suelta()
    {
        using var field = new Field(() => Reply(Why.On, El(Element.Edit) with { Key = "1" })) { FakeText = () => "algo privado " };
        field.Start();
        await Until(() => field.Now.Why == Why.On, "el campo");
        int Kept() => new[] { "_shot", "_comparing" }.Sum(name => (typeof(Field).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(field) as Shot)?.Text.Length ?? 0);
        foreach (var (text, from) in new[] { ("algo privado ", 0), ("otra cosa ", 10) })
        {
            var shot = new Shot(text);
            field.See(shot);
            await Until(() => shot.From == from, "la comparación");
            await Until(() => Kept() == 0, "que suelte " + text, 1800);
        }
    }

    // Al bloquear, lo que se recuerda se olvida en el momento y no con la próxima tecla.
    static void T_Privacidad_al_bloquear_olvida()
    {
        var asked = 0;
        var pc = new FakeWindows((s, _, _, _) => s);
        pc.Keys.Reinstall = () => asked++;   // le avisa al hilo del gancho, que olvida en Fresh
        var on = typeof(Keyboard).GetMethod("Unlocked", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var reason in (SessionSwitchReason[])[SessionSwitchReason.SessionLock, SessionSwitchReason.SessionUnlock, SessionSwitchReason.RemoteConnect])
            on.Invoke(pc.Keys, [null, new SessionSwitchEventArgs(reason)]);
        Equal(2, asked, "al bloquear y al desbloquear");
    }
}
