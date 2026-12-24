namespace Corrector;

static partial class SelfTest
{
    // Un campo con máximo que muestra siempre lo que había behind teclas atrás. Sin hilos ni relojes. was: lo que ya tenía el campo.
    static string Behind(FakeApp app, string keys, int behind, string was = "")
    {
        if (was != "") app.Put(was);
        var pc = new FakePc(FakeAccents, app);
        var spot = new Spot(1, "x.exe", "X", Why.On, was == "" ? Edge.Start : Edge.Unknown, false, false) { Limited = true };
        var past = new List<string> { was };
        Shot? shot = null;
        string Seen() => past[Math.Max(0, past.Count - 1 - behind)];
        pc.Keys.Now = () => spot;
        pc.Keys.See = s => shot = s;
        pc.Keys.Check = (s, _) => { s.Compare(Seen(), false, s.Open); return s.Known(true); };
        foreach (var c in keys)
        {
            pc.Write(c.ToString());
            past.Add(app.ToString()!);
            shot?.Compare(Seen(), false);
        }
        return app.ToString()!;
    }

    // La palabra repetida no entró, y lo que se ve atrasado es la de antes: la corrección borraba letras de esa.
    static void T_Falla5_palabra_repetida_en_campo_lleno()
    {
        var bad = new List<string>();
        foreach (var (was, keys, max, behind, want) in new[]
        {
            ("", "mas mas mas ", 8, 4, "mas mas "), ("", "como ? \b\b? ", 6, 2, "como? "),
            ("", "hola\nmas mas mas ", 13, 4, "hola\nmas mas "),          // en el segundo renglón
            ("☺", " mas mas mas ", 10, 4, "☺ mas mas "),                    // después de una carita que ya estaba
        })
            if (Behind(new FakeShort(max), keys, behind, was) is var got && Bare5(got) != want) bad.Add($"[{keys.Replace("\b", "<")}]: quedó [{got}] y era [{want}]");
        Check(bad.Count == 0, string.Join("; ", bad));

        static string Bare5(string s) => s.Replace('á', 'a').Replace('ó', 'o').Replace('é', 'e');
    }

    // Lo que la página cambió sola queda atrás y no impide corregir.
    static void T_Falla5_despues_de_una_carita()
    {
        foreach (var face in new[] { ":)", ":D" })
            Equal("hola ☺ más pan ", Behind(new FakeCodes(true), $"hola {face} mas pan ", 0), face);
    }
}
