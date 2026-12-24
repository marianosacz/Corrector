using System.Text;
using static Corrector.Keyboard;

namespace Corrector;

// Un campo lleno, fórmulas largas, páginas que cambian tarde y la PC ocupada.
static partial class SelfTest
{
    // El campo se llena justo antes de la palabra que se corrige.
    static void T_Letras_maximo_de_letras() =>
        SameLetters(fix => new FakePc(fix, new FakeShort(20)).Write("necesito una opcion mas ").App, FakeAccents);

    static void T_Letras_maximo_a_mitad_de_palabra() =>
        SameLetters(fix => new FakePc(fix, new FakeShort(21)).Write("necesito una opcion mas ").App, FakeAccents);

    // Se llenó antes de la coma: el espacio de antes de "opcion" no es el que se escribió después.
    static void T_Letras_maximo_antes_de_una_coma() =>
        SameLetters(fix => new FakePc(fix, new FakeShort(18)).Write("necesito una opcion, mas ").App, FakeAccents);

    // Lo mismo sin nada antes: la primera palabra ya no entra entera.
    static void T_Letras_maximo_en_la_primera_palabra() =>
        SameLetters(fix => new FakePc(fix, new FakeShort(2)).Write("mas ").App, FakeAccents);

    // El hilo de verdad y el ritmo de una persona: lento o rápido, el campo lleno se nota; y en uno común que muestra las letras 35 ms tarde, se corrige igual.
    static async Task T_Letras_maximo_con_el_hilo()
    {
        foreach (var (max, gap) in new[] { (20, 160), (21, 160), (22, 90), (20, 90), (20, 30), (1000, 90), (1000, 30) })
        {
            var answer = Reply(Why.On, El(Element.Edit) with { Key = "1", ValueReadOnly = false });
            var app = new FakeShort(max);
            var past = new List<(long At, string Text)> { (0, "") };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var field = new Field(() => answer) { FakeText = () => { lock (past) return past.Last(p => p.At <= Math.Max(0, clock.ElapsedMilliseconds - 35)).Text; } };
            field.Start();
            await Until(() => field.Now.Why == Why.On, "la primera respuesta");
            var pc = new FakePc(FakeAccents, app).With(field);
            foreach (var c in "necesito una opcion mas ")
            {
                pc.Write(c.ToString());
                lock (past) past.Add((clock.ElapsedMilliseconds, app.ToString()));
                if (app.Text.Length > 17) await Task.Delay(gap);
            }
            Equal(max < 1000 ? "necesito una opcion mas "[..max] : "necesito una opcion más ", app.ToString(), $"máximo {max}, cada {gap} ms");
        }
    }

    // Una fórmula de más de 400 letras: al recortar el recuerdo se olvidaba el =.
    static void T_Letras_formula_larga()
    {
        var keys = "=" + string.Concat(Enumerable.Repeat("a1; ", 105)) + "mision; ";
        var w = new FakeWindows((s, _, e, f) => Change(s, e, f, x => x.Replace("mision", "misión"))) { Spot = new(1, "excel.exe", "Excel", Why.On, Edge.Start, true, true) { Sheet = true } };
        foreach (var c in keys) if (c is '=' or ';') w.Packet(c); else w.Write(c.ToString());
        Equal(keys, w.Text, "la fórmula");
    }

    // Un Retroceso adentro de una fórmula olvida el = del principio, y lo que sigue ya no parece fórmula.
    static void T_Letras_formula_con_retroceso()
    {
        var bad = new List<string>();
        foreach (var keys in new[] { "=suma(enero!a12\b1; mision!a1; opcion!a1)\n", "=a12\b1 + opcion - mision \n" })
        {
            var w = new FakeWindows(TheEngine.Value.Fix) { Spot = new(1, "excel.exe", "Excel", Why.On, Edge.Start, true, true) { Sheet = true } };
            var plain = new StringBuilder();
            foreach (var c in keys)
            {
                if (c == '\b') { w.Tap(VK_BACK); plain.Length--; continue; }
                plain.Append(c);
                if ("=()*+;<>!-".Contains(c)) w.Packet(c); else w.Write(c.ToString());
            }
            if (w.Text != plain.ToString()) bad.Add($"[{plain}] quedó [{w.Text}]".Replace("\n", ""));
        }
        Check(bad.Count == 0, string.Join(" | ", bad));
    }

    // Un programa que corrige solo un rato después del espacio (Gmail, con su Autocorrección): la foto ya dijo "coincide" y no se vuelve a mirar.
    static async Task T_Letras_cambio_que_llega_tarde()
    {
        var answer = Reply(Why.On, El(Element.Edit) with { Key = "1" });
        string? text = "Hola. como comistes ";
        using var field = new Field(() => Volatile.Read(ref answer)) { FakeText = () => Volatile.Read(ref text) };
        field.Start();
        await Until(() => field.Now.Why == Why.On, "la primera respuesta");
        await Task.Delay(400);
        var app = new FakeApp();
        var pc = new FakePc((s, key, edge, frozen) => key != '?' ? s : Change(s, edge, frozen, x => x.Replace("como", "¿Cómo")), app);
        Shot? last = null;
        pc.Keys.See = s => { last = s; field.See(s); };
        pc.Write("Hola. como comistes ");
        await Until(() => last!.From == 0, "coincide", 400);
        await Task.Delay(150);                                    // recién ahora el programa cambia comistes por comiste
        app.Text.Clear().Append("Hola. como comiste "); app.Cursor = app.Text.Length;
        Volatile.Write(ref text, app.ToString());
        await Task.Delay(1300);                                   // y la persona sigue escribiendo, con tiempo de sobra
        pc.Write("tanto?");
        Equal("Hola. como comiste tanto?", app.ToString().Replace("¿C", "c").Replace("ó", "o"), "letras");
    }

    // Donde no se puede leer el campo, una palabra que pasa a ser dos no se puede deshacer.
    static void T_Letras_deshacer_dos_palabras_sin_leer()
    {
        var w = new FakeWindows((s, _, e, f) => Change(s, e, f, x => x.Replace("nose", "no sé"))) { Reads = false };
        w.Write("yo nose "); w.Tap(VK_BACK);
        Equal("yo nose ", w.Text, "deshacer");
    }

    // Una demora suelta al medir no dice nada del resto: con el campo de WhatsApp y con Word, un salto largo que entraba de sobra se abandonaba.
    static void T_Letras_salto_con_un_tropiezo()
    {
        foreach (var (exe, text) in new[] { ("x.exe", "como hacemos para que el informe de la oficina de la vuelta llegue a tiempo a la reunion del martes a la tarde"),
            ("chrome.exe", "como hacemos para que el informe de la oficina de la vuelta llegue a tiempo a la reunion") })
        {
            var pc = new FakePc(FakeOpening, new FakeApp(), exe).Write(text);
            (pc.MsPerKey, pc.Slip) = (0.1, 9);
            Equal("¿" + text + "?", pc.Write("?").App.ToString()!, exe);
        }
    }

    // La PC está tan ocupada que medir ya tarda más de lo que Windows espera: 20 flechas de ida y 20 de vuelta son 80 teclas.
    static void T_Letras_medir_tarda_demasiado()
    {
        foreach (var exe in new[] { "x.exe", "chrome.exe" }) foreach (var ms in new[] { 0.3, 1, 2, 4, 6, 10 }) SameLetters(fix =>
        {
            var pc = new FakePc(fix, new FakeApp(), exe).Write("como va todo por la oficina hoy");
            pc.MsPerKey = ms;
            return pc.Write("?").App;
        }, FakeOpening);
    }
}
