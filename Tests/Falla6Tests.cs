using static Corrector.Keyboard;

namespace Corrector;

// Planillas: qué hace que una celda que empezó vacía se siga corrigiendo, y que una fórmula no.
static partial class SelfTest
{
    static Spot Falla5_Celda(string exe) => new(1, exe, exe, Why.On, Edge.Start, true, true) { Sheet = true };

    // Guardar, copiar o la rueda antes de escribir la celda: sigue vacía. Con Ctrl + V, Z o ' puede haber quedado una fórmula.
    static void T_Falla6_atajo_antes_de_escribir()
    {
        foreach (var exe in new[] { "excel.exe", "chrome.exe" })
            foreach (var key in new uint[] { 'G', 'C', 'N', 0, 'V', 'Y', 'Z', 0xDE })
            {
                var w = new FakeWindows(FakeAccents) { Spot = Falla5_Celda(exe) };
                w.Write("uno\n");
                if (exe == "excel.exe") w.Spot = w.Spot with { };   // en Google Sheets es siempre el mismo elemento
                if (key == 0) w.Keys.Mouse(WM_MOUSEWHEEL); else w.Tap(key, 0xA2);
                w.Write("a mas b mas ");
                Equal(key is 'V' or 'Y' or 'Z' or 0xDE ? "uno\na mas b mas " : "uno\na más b más ", w.Text, $"{exe}, {key:X}");
            }
        foreach (var key in new uint[] { 'G', 0 })   // en el medio de una fórmula
        {
            var w = new FakeWindows(FakeAccents) { Spot = Falla5_Celda("excel.exe") };
            w.Packet('=');
            if (key == 0) w.Keys.Mouse(WM_MOUSEWHEEL); else w.Tap(key, 0xA2);
            w.Write("mas y mas ");
            Equal("=mas y mas ", w.Text, $"fórmula, {key:X}");
        }
    }

    // Un campo de una planilla que ya tenía algo (la barra de fórmulas, un editor que se abrió con el "=") puede ser una fórmula: no se corrige hasta el Enter.
    static void T_Falla6_sin_ver_como_empezo()
    {
        foreach (var edge in new[] { Edge.Unknown, Edge.Boundary })
        {
            var w = new FakeWindows(FakeAccents) { Spot = Falla5_Celda("chrome.exe") with { Edge = edge } };
            w.Write("1 mas mas \na mas ");
            Equal("1 mas mas \na más ", w.Text, $"{edge}");
        }
        Equal((Edge.Unknown, Edge.Start, Edge.Start), (Field.EdgeOf("si(a1;\n", false, true), Field.EdgeOf("", true, true), Field.EdgeOf("hola\n", false)), "un renglón de una fórmula");
    }

    // Mayús + Enter confirma y sube: lo que sigue es otra celda. En un buscador o un chat es un renglón.
    static void T_Falla6_mayus_enter_y_formula()
    {
        foreach (var exe in new[] { "excel.exe", "chrome.exe" })
        {
            var w = new FakeWindows(FakeAccents) { Spot = Falla5_Celda(exe) };
            w.Write("hola");
            w.Tap(VK_RETURN, 0xA0);
            w.Packet('=');
            if (exe == "excel.exe") w.Spot = w.Spot with { };   // Excel atiende tarde
            w.Write("mas y mas ");
            Equal("hola\n=mas y mas ", w.Text, exe);
        }
        var chat = new FakeWindows(FakeAccents) { Spot = Falla5_Celda("chrome.exe") with { Sheet = false } };
        chat.Write("hola");
        chat.Tap(VK_RETURN, 0xA0);
        Equal("hola\n", chat.Typing.Text, "un renglón");
    }

    // Excel atiende el Enter cuando ya se escribió la primera letra de la celda que sigue.
    static void T_Falla6_excel_ocupado()
    {
        foreach (var first in new[] { 'a', '=' })
        {
            var w = new FakeWindows(FakeAccents) { Spot = Falla5_Celda("excel.exe") };
            w.Write("uno\n");
            w.Packet(first);
            w.Spot = w.Spot with { };
            w.Write(" ver mas y mas ");
            Equal(first == 'a' ? "uno\na ver más y más " : "uno\n= ver mas y mas ", w.Text, "la celda");
        }
    }

    // Excel, Tab y enseguida la primera letra de la celda que sigue: se espera a saber cuál es. Y si ya tenía algo (F2), no se corrige.
    static async Task T_Falla6_lista_con_tab()
    {
        foreach (var key in new[] { VK_TAB, VK_F2 })
        {
            var answer = Reply(Why.On, El(Element.DataItem, "", "A1") with { Key = "1" }, Edge.Start, "excel.exe");
            var open = Reply(Why.On, El(Element.Edit, "EXCEL6", password: null) with { Key = "9" }, Edge.Unknown, "excel.exe");
            using var field = new Field(() => Volatile.Read(ref answer));
            var app = new FakeApp();
            var pc = await Falla4_Pc(field, app, FakeAccents, "excel.exe");
            pc.Write("uno");
            pc.Press(key);
            Volatile.Write(ref answer, key == VK_F2 ? open : Reply(Why.On, El(Element.DataItem, "", "B1") with { Key = "2" }, Edge.Start, "excel.exe"));
            await Task.Delay(15);
            pc.Write("a");
            Volatile.Write(ref answer, open);
            field.Exclusions = Exclusions.None;   // lo mismo que un aviso de Windows
            await Task.Delay(400);
            pc.Write(" mas b ");
            Equal(key == VK_TAB, app.ToString().EndsWith("a más b "), $"{key:X}: {app}");
        }
    }

    // Se pega en un buscador vacío y se sigue escribiendo: ahí no hay celdas.
    static void T_Falla6_pegar_en_un_buscador()
    {
        foreach (var combo in new[] { true, false })
        {
            var w = new FakeWindows(FakeAccents) { Spot = Falla5_Celda("chrome.exe") with { Sheet = !combo } };
            w.Tap('V', 0xA2);
            w.Write(" que mas hay ");
            Equal(combo ? " que más hay " : " que mas hay ", w.Text, "después de pegar");
        }
    }
}
