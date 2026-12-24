using static Corrector.Keyboard;

namespace Corrector;

// Un cambio que llega tarde en un campo con valor, un cuadro lleno donde no entra ni el Enter, y un igual en un párrafo largo.
static partial class SelfTest
{
    // Un campo Edit con valor y el hilo de Field de verdad. Se escribe a ese ritmo, y el campo muestra cada letra enseguida.
    static async Task Falla3_Escribir(FakeApp app, Fix fix, string keys, int gap, Func<Action<string>, Action, Task>? then = null)
    {
        var answer = Reply(Why.On, El(Element.Edit) with { Key = "1", ValueReadOnly = false });
        string? text = "";
        using var field = new Field(() => answer) { FakeText = () => Volatile.Read(ref text) };
        field.Start();
        await Until(() => field.Now.Why == Why.On, "la primera respuesta");
        await Task.Delay(400);
        var pc = new FakePc(fix, app).With(field);
        void Show() => Volatile.Write(ref text, app.ToString());
        void Write(string s) { pc.Write(s); Show(); }
        foreach (var c in keys) { Write(c.ToString()); await Task.Delay(gap); }
        if (then != null) await then(Write, Show);
    }

    // La página cambia comistes por comiste cuando ya se vio la palabra siguiente: antes se dejaba de mirar ahí.
    static async Task T_Falla3_cambio_tarde_en_campo_con_valor()
    {
        var app = new FakeApp();
        await Falla3_Escribir(app, (s, key, edge, frozen) => key != '?' ? s : Change(s, edge, frozen, x => x.Replace("como", "¿Cómo")), "Hola. como comistes vos", 100, async (write, show) =>
        {
            await Task.Delay(150);
            app.Text.Clear().Append("Hola. como comiste vos"); app.Cursor = app.Text.Length;
            show();
            await Task.Delay(1500);
            write("?");
        });
        Equal("Hola. como comiste vos?", app.ToString().Replace("¿C", "c").Replace("ó", "o"), "letras");
    }

    // El cuadro está lleno y no entra ni el Enter: las letras de antes del cursor son de otra palabra, más larga, más corta o igual de larga.
    static void T_Falla3_lleno_y_enter()
    {
        foreach (var (max, keys) in new[] { (15, "quiero una opci\nmas "), (15, "quiero una opcion\ncomo "), (15, "quiero mas opcion\nmas como "), (15, "quiero una masa\nmas ") })
            SameLetters(fix => new FakePc(fix, new FakeShort(max)).Write(keys).App, FakeAccents);
    }

    static async Task T_Falla3_lleno_y_enter_con_el_hilo()
    {
        foreach (var gap in new[] { 130, 55 })
        {
            var app = new FakeShort(13);
            await Falla3_Escribir(app, (s, _, e, f) => Change(s, e, f, x => x.Replace("el", "él")), "quiero pan de\nel ", gap);
            Equal("quiero pan de", app.ToString(), $"el campo lleno, cada {gap} ms");
        }
    }

    // Y si el Enter entra, la primera palabra del renglón se corrige como siempre.
    static async Task T_Falla3_enter_que_entra()
    {
        var app = new FakeApp();
        await Falla3_Escribir(app, FakeAccents, "quiero una opci\nmas ", 100);
        Equal("quiero una opci\nmás ", app.ToString(), "letras");
    }

    // Al recortar el recuerdo quedaba empezando con el igual del medio, y desde ahí todo parecía una fórmula.
    static void T_Falla3_igual_en_un_parrafo_largo()
    {
        var text = "el dolar = mil pesos " + string.Concat(Enumerable.Repeat("algo de texto comun ", 60)) + "y mas pan ";
        var app = new FakePc(FakeAccents, new FakeApp()).Write(text).App;
        Check(app.ToString().EndsWith("y más pan "), "no corrige más: [" + app.ToString()[^12..] + "]");
    }
}
