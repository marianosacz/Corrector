using System.Diagnostics;
using static Corrector.Keyboard;

namespace Corrector;

// El gancho espera un momento a que el campo muestre lo escrito cuando la corrección depende de eso. El caso apareció en la prueba en vivo, a 40 ms por tecla.
static partial class SelfTest
{
    static readonly Fix FakeOpcion = (s, _, e, f) => Change(s, e, f, x => x.Replace("opcion", "opción"));
    // El punto puede ser de una dirección: recién lo decide la tecla que sigue.
    static readonly Fix FakeSesion = (s, _, e, f) => Change(s, e, f, x => x.EndsWith("sesion.") ? x.Replace("sesion", "sesión") : x);

    // Una persona que escribe una tecla cada gap ms, el hilo del campo de verdad y un programa que muestra todo lag ms después (-1: nunca).
    // before: lo que pasa justo antes de cada tecla. Devuelve cómo quedó y cuánto tardó la tecla más lenta.
    static async Task<(string Text, double Worst)> Late(FakeApp app, Fix fix, string keys, int gap, int lag, bool limited, Action<Field, int>? before = null, Func<Field.Answer, Field.Answer>? ask = null)
    {
        var answer = Reply(Why.On, El(Element.Edit) with { Key = "1", ValueReadOnly = limited ? false : null }, Edge.Start);
        var past = new List<(long At, string Text)> { (0, "") };
        var clock = Stopwatch.StartNew();
        using var field = new Field(() => ask?.Invoke(answer) ?? answer)
        {
            FakeText = () => { lock (past) return lag < 0 ? "" : past.Last(p => p.At <= Math.Max(0, clock.ElapsedMilliseconds - lag)).Text; },
        };
        field.Start();
        await Until(() => field.Now.Why == Why.On, "la primera respuesta");
        await Task.Delay(400);   // que termine de repasar
        var pc = new FakePc(fix, app).With(field);
        pc.Keys.Block = exe => throw new InvalidOperationException("se apartó");
        var worst = 0.0;
        var due = clock.ElapsedMilliseconds;
        for (var i = 0; i < keys.Length; i++, due += gap)
        {
            while (clock.ElapsedMilliseconds < due) Thread.SpinWait(100);   // Sleep y Delay se pasan hasta 15 ms
            before?.Invoke(field, i);
            var start = Stopwatch.GetTimestamp();
            pc.Write(keys[i].ToString());
            worst = Math.Max(worst, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            lock (past) past.Add((clock.ElapsedMilliseconds, app.ToString()));
        }
        return (app.ToString()!, worst);
    }

    static async Task T_Espera_lo_que_decide_la_tecla_siguiente()
    {
        foreach (var limited in new[] { false, true })
            foreach (var lag in new[] { 5, 35 })
                Equal("vi la sesión. y listo ", (await Late(new FakeApp(), FakeSesion, "vi la sesion. y listo ", 40, lag, limited)).Text, $"a los {lag} ms, máximo={limited}");
    }

    // Las dos últimas letras no entraron y el Enter viene pegado: "Quiero una opci" quedaba "Quiero una opón".
    static async Task T_Espera_campo_lleno_y_enter()
    {
        foreach (var (gap, lag) in new[] { (40, 35), (40, 5), (25, 35), (10, 35), (0, 20) })
            Equal("Quiero una opci", (await Late(new FakeShort(15), FakeOpcion, "Quiero una opcion\n", gap, lag, true)).Text, $"cada {gap} ms, se ve a los {lag}");
    }

    // Lo mismo después de borrar: lo que se había visto de la palabra ya no vale.
    static async Task T_Espera_campo_lleno_y_borrar()
    {
        foreach (var gap in new[] { 40, 10 })
            Equal("Quiero una opon", (await Late(new FakeShort(15), FakeOpcion, "Quiero una opcion\b\bon ", gap, 35, true)).Text, $"cada {gap} ms");
    }

    // La letra de más no entró, el Retroceso borró una de verdad y el campo todavía muestra lo de antes de borrar: igual a lo que se recuerda.
    static async Task T_Espera_campo_lleno_y_borrar_la_que_no_entro()
    {
        foreach (var (gap, lag) in new[] { (60, 80), (100, 115), (25, 35) })
            Equal("necesito ma ", (await Late(new FakeShort(12), FakeAccents, "necesito mass\b ", gap, lag, true)).Text, $"cada {gap} ms, se ve a los {lag}");
        // Las que entraron se pueden borrar y corregir, aunque el Retroceso llegue antes que la mirada: se espera a verlas.
        foreach (var (gap, lag) in new[] { (20, 15), (60, 35) })
            Equal("necesito más ", (await Late(new FakeShort(20), FakeAccents, "necesito maa\bs ", gap, lag, true)).Text, $"cada {gap} ms");
    }

    // Una página ocupada tarda en mostrar la primera letra: parece uno de los que nunca dejan leer.
    static async Task T_Espera_campo_lleno_que_parece_mudo()
    {
        Equal("mas opci", (await Late(new FakeShort(8), FakeOpcion, "mas opcion ", 60, 700, true)).Text, "se ve a los 700");
        Equal("ma", (await Late(new FakeShort(2), FakeAccents, "mas ", 40, 80, true)).Text, "se ve a los 80");
    }

    // El espacio no entró: deshacer salteándolo rompía la palabra.
    static async Task T_Espera_campo_lleno_y_deshacer()
    {
        foreach (var gap in new[] { 40, 10 })
            Equal("necesito una opció", (await Late(new FakeShort(19), FakeOpcion, "necesito una opcion \b", gap, 35, true)).Text, $"cada {gap} ms");
    }

    // Más rápido que nadie: se corrige igual, y ninguna tecla espera más de la cuenta.
    static async Task T_Espera_escribir_muy_rapido()
    {
        foreach (var gap in new[] { 0, 8, 20 })
        {
            var (text, worst) = await Late(new FakeApp(), FakeAccents, "necesito una cosa mas como siempre podes ", gap, 20, true);
            Equal("necesito una cosa más cómo siempre podés ", text, $"cada {gap} ms");
            Check(worst < 130, $"una tecla tardó {worst:0} ms");
        }
    }

    // Nunca deja leer lo que tiene, como Google Docs: después de la primera mirada no se espera más. Donde puede haber un máximo no se corrige.
    static async Task T_Espera_campo_que_no_se_puede_leer()
    {
        foreach (var limited in new[] { false, true })
        {
            var (text, worst) = await Late(new FakeApp(), FakeAccents, "bueno mas como siempre ", 60, -1, limited);
            Equal(limited ? "bueno mas como siempre " : "bueno más cómo siempre ", text, $"máximo={limited}");
            Check(worst < 40, $"una tecla tardó {worst:0} ms");
        }
    }

    // La página cambió algo por su cuenta: lo que sigue se corrige igual. Los cuadros de WhatsApp y de Teams cuentan como campos con máximo.
    static async Task T_Espera_despues_de_una_carita()
    {
        foreach (var limited in new[] { false, true })
            Equal("hola ☺ más pan y más agua ", (await Late(new FakeCodes(true), FakeAccents, "hola :) mas pan y mas agua ", 60, 20, limited)).Text, $"máximo={limited}");
    }

    // El programa se colgó: cada tecla vuelve enseguida, no se aparta por eso y, donde puede haber un máximo, no se toca nada.
    static async Task T_Espera_programa_colgado()
    {
        foreach (var limited in new[] { false, true })
        {
            using var go = new ManualResetEventSlim(true);
            var (text, worst) = await Late(new FakeApp(), FakeAccents, "hola mas mas mas mas y", 5, 5, limited, (_, i) => { if (i == 5) go.Reset(); if (i == 21) go.Set(); }, a => { go.Wait(5000); return a; });
            Equal(limited ? "hola mas mas mas mas y" : "hola más más más más y", text, $"máximo={limited}");
            Check(worst < 130, $"una tecla tardó {worst:0} ms");
        }
    }

    // El punto apretado, 30 por segundo, en un programa que no llega a mostrarlo a tiempo: si cada uno espera, el teclado se atrasa cada vez más.
    static async Task T_Espera_tecla_mantenida()
    {
        foreach (var limited in new[] { false, true })
        {
            var clock = Stopwatch.StartNew();
            long first = 0, late = 0;
            await Late(new FakeApp(), FakeOpcion, "la opcion" + new string('.', 40), 33, 100, limited, (_, i) =>
            {
                if (i == 0) first = clock.ElapsedMilliseconds;
                late = Math.Max(late, clock.ElapsedMilliseconds - first - 33 * i);
            });
            Check(late < 200, $"máximo={limited}: {late} ms de atraso");
        }
    }

    // Mientras se espera, el cursor pasó solo a la contraseña.
    static async Task T_Espera_y_el_campo_cambia()
    {
        var secret = Reply(Why.Password, El(Element.Edit, password: true) with { Key = "2" });
        var moved = false;
        var asked = 0;
        var (text, worst) = await Late(new FakeApp(), FakeSesion, "vi la sesion. y ", 40, -1, false, (_, i) => moved = i == 13, a => Volatile.Read(ref moved) && ++asked > 3 ? secret : a);
        Equal("vi la sesion. y ", text, "no se manda nada");
        Check(worst < 40, $"tenía que cortar al enterarse: {worst:0} ms");
    }

    // El foco avisa en el medio de una palabra y es el mismo campo: el programa tarda 15 ms en contestar y la persona sigue escribiendo.
    static async Task T_Espera_un_aviso_del_mismo_campo()
    {
        var (text, _) = await Late(new FakeApp(), FakeAccents, "necesito mas ", 40, 5, false, (field, i) => { if (i == 10) field.Exclusions = Exclusions.None; }, a => { Thread.Sleep(15); return a; });
        Equal("necesito más ", text, "no se olvida de la palabra");
    }

    // Campos con máximo, muchos Retrocesos y lo que se ve atrasado hasta tres teclas, nunca para atrás: quedan las mismas letras que sin el corrector.
    static void T_Espera_azar_campo_lleno()
    {
        int edits = 0, undos = 0;
        Parallel.For(0, 60_000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var r = new Random(RandomSeed + i);
            var max = r.Next(3, 40);
            var app = new FakeShort(max);
            var pc = new FakePc(FakeAccents, app);
            var spot = new Spot(1, "x.exe", "X", Why.On, (Edge)r.Next(3), false, i % 2 == 0) { Limited = true };
            var past = new List<string> { "" };
            Shot? shot = null;
            var last = 0;
            string Seen() => past[last = r.Next(Math.Max(last, past.Count - 4), past.Count)];
            pc.Keys.Now = () => spot;
            pc.Keys.See = s => shot = s;
            pc.Keys.Check = (s, _) => { if (r.Next(3) > 0) s.Compare(Seen(), false, s.Open); return s.Known(true); };
            var keys = "";
            for (var step = r.Next(3, 14); step > 0; step--)
                foreach (var c in new[] { "mas ", "mas", "como ", "podes,", "todo ", "a", "s", "\b", "\b\b", "\b\b\b", " ", "que mas?", "como podes\n", "mas \b" }[r.Next(14)])
                {
                    keys += c;
                    var before = app.ToString()!;
                    var twin = new FakeShort(max);
                    twin.Put(before);
                    if (c == '\b') twin.Back(); else twin.Type(c);
                    pc.Write(c.ToString());
                    var now = app.ToString()!;
                    past.Add(now);
                    if (now.Any(x => x is 'á' or 'ó' or 'é')) Interlocked.Increment(ref edits);
                    var undone = c == '\b' && now.Length == before.Length && now != before;
                    if (undone) Interlocked.Increment(ref undos);
                    Check(Plain(now) == Plain(undone ? before : twin.ToString()!), $"semilla {RandomSeed + i}, máximo {max}, [{keys}]: de [{before}] pasó a [{now}]");
                    var view = Seen();
                    if (r.Next(3) == 0) shot?.Compare(view, view == now);   // que no está recién se sabe mirando lo de ahora
                }
        });
        Check(edits > 10_000 && undos > 500, $"poco: {edits} con corrección, {undos} deshechas");

        static string Plain(string s) => s.Replace('á', 'a').Replace('ó', 'o').Replace('é', 'e');
    }
}
