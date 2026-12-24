using System.Text;
using static Corrector.Keyboard;

namespace Corrector;

static partial class SelfTest
{
    // ---- Un campo de mentira: letras, cursor y lo que mandamos ----

    sealed class FakeField(bool smart = false)
    {
        public readonly StringBuilder Text = new();
        public int Cursor;
        public string Before => Text.ToString(0, Cursor);
        public string After => Text.ToString(Cursor, Text.Length - Cursor);

        public void Type(char c)
        {
            Text.Insert(Cursor++, c);
            if (!smart) return;
            // Lo que cambian solos Word y los chats.
            Swap("...", "…"); Swap(":)", "☺"); Swap(":D", "😃"); Swap("(c)", "©"); Swap("1/2 ", "½ "); Swap("--", "–");
        }

        void Swap(string from, string to)
        {
            if (Cursor < from.Length || Text.ToString(Cursor - from.Length, from.Length) != from) return;
            Text.Remove(Cursor - from.Length, from.Length).Insert(Cursor - from.Length, to);
            Cursor += to.Length - from.Length;
        }

        public void Back()
        {
            if (Cursor == 0) return;
            var n = Cursor > 1 && char.IsLowSurrogate(Text[Cursor - 1]) ? 2 : 1;
            Text.Remove(Cursor -= n, n);
        }

        public void Move(int by) => Cursor = Math.Clamp(Cursor + by, 0, Text.Length);

        public void Do(Edit e)
        {
            Move(-e.Skip);
            for (var i = 0; i < e.Back; i++) Back();
            foreach (var c in e.Insert) Type(c);
            Move(e.Skip);
        }
    }

    // ---- Motores de mentira ----

    static string FakeAccents(string text, char key, Edge edge, int frozen) => Change(text, edge, frozen, s =>
        s.Replace("mas", "más").Replace("como", "cómo").Replace("podes", "podés"));

    static string FakeSpaces(string text, char key, Edge edge, int frozen) => Change(text, edge, frozen, s =>
    {
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        return key is ',' or '.' or '?' ? s.TrimEnd(' ') : s;
    });

    static string FakeOpening(string text, char key, Edge edge, int frozen) => key != '?' ? text : Change(text, edge, frozen, s =>
    {
        var at = s.LastIndexOfAny(['.', '?', '!', '\n']) + 1;
        while (at < s.Length && s[at] == ' ') at++;
        return at < s.Length && s[at] != '¿' ? s.Insert(at, "¿") : s;
    });

    // Respeta lo congelado y la palabra partida, como tiene que hacer el motor.
    static string Change(string text, Edge edge, int frozen, Func<string, string> change)
    {
        var keep = frozen;
        if (keep > 0 ? char.IsLetterOrDigit(text[keep - 1]) : edge == Edge.Unknown) while (keep < text.Length && char.IsLetterOrDigit(text[keep])) keep++;
        return text[..keep] + change(text[keep..]);
    }

    static void T_Typing_listas_abiertas()
    {
        foreach (var (text, open) in new[] { ("mas pan @juan", true), ("mas pan @", true), ("mas pan :son", true), ("mas pan :D", false), ("mas pan :)", false), ("mas pan a@b", false), ("mas pan #123", false),
            ("mas @juan perez", true), ("mas\n@juan", true), ("@juan\nmas pan", false), ("@juan ya te mando mas", false), ("mas pan (ema", true), ("mas pan (ema)", false) })
        {
            Edge? edge = null;
            var t = new Typing((s, key, e, f) => { edge = e; return key == '\n' ? FakeAccents(s, key, e, f) : s; });
            t.Forget(Edge.Start);
            foreach (var c in text) t.Char(c);
            Check(!(t.Enter().Edit != null && open), text + ": corregir cierra la lista y el Enter manda el mensaje");
            t.Char('a'); t.Char(' ');
            Equal(open ? Edge.Boundary : Edge.Start, edge!.Value, text + ": lo que sigue");
        }
    }

    static string TypeAll(Typing t, FakeField f, string text)
    {
        foreach (var c in text)
        {
            if (t.Char(c).Edit is { } e) f.Do(e);
            f.Type(c);
            Look(t, f);
        }
        return f.Text.ToString();
    }

    static void Look(Typing t, FakeField f) => t.Shoot()?.Compare(f.Before, true);

    static Typing NewTyping(Fix fix, Edge edge = Edge.Start)
    {
        var t = new Typing(fix);
        t.Forget(edge);
        return t;
    }

    // ---- Casos con nombre ----

    static void T_Typing_corrige_y_recuerda()
    {
        var (t, f) = (NewTyping(FakeAccents), new FakeField());
        Equal("más pan y más ", TypeAll(t, f, "mas pan y mas "), "campo");
        Equal("más pan y más ", t.Text, "recuerdo");
        Equal(new Reply(false, new Edit(0, 2, "ás", "mas")), NewTypingWith("mas").Enter(), "Enter corrige y sigue de largo");
        t = NewTypingWith("mas");
        t.Enter();
        Equal("", t.Text, "Enter empieza de nuevo");

        static Typing NewTypingWith(string text) { var t = NewTyping(FakeAccents); foreach (var c in text) t.Char(c); return t; }
    }

    static void T_Typing_saltea_o_reescribe()
    {
        var (t, f) = (NewTyping(FakeOpening), new FakeField());
        TypeAll(t, f, "como va");
        Equal(new Edit(0, 7, "¿como va", "como va"), t.Char('?').Edit!.Value, "corto: se reescribe");

        (t, f) = (NewTyping(FakeOpening), new FakeField());
        TypeAll(t, f, "hola. como va todo por la oficina");
        Equal(new Edit(27, 0, "¿", "hola. como va todo por la oficina"), t.Char('?').Edit!.Value, "largo: se saltea");

        t = NewTyping(FakeOpening);
        t.NoArrows = true;
        TypeAll(t, new(), "como va todo por la oficina");
        Equal(new Edit(0, 27, "¿como va todo por la oficina", "como va todo por la oficina"), t.Char('?').Edit!.Value, "sin flechas: se reescribe");

        t = NewTyping(FakeOpening);
        t.NoArrows = true;
        TypeAll(t, new(), "como va todo por la oficina y por la casa y por la calle y por el barrio y por el centro y por");
        Equal(null, t.Char('?').Edit, "sin flechas y más de 90: no se toca");

        t = NewTyping(FakeOpening);
        TypeAll(t, new(), new string('a', 160));
        Equal(null, t.Char('?').Edit, "más de 150 para saltear: no se toca");
    }

    static void T_Typing_signos_que_cambian_solos()
    {
        foreach (var text in new[] { "como va... todo bien", "como va :) todo", "como va (c) todo", "como va 1/2 todo", "como va *hola* todo", "a @ana como va", "a ж como", "a\ncomo -- va" })
        {
            var t = NewTyping((s, key, edge, frozen) => key == '?' ? Change(s, edge, frozen, x => "¿" + x) : s);
            TypeAll(t, new(), text);
            Equal(null, t.Char('?').Edit, $"'{text}'");
        }
        // Lo del final sí, aunque lo del principio no se pueda.
        var last = NewTyping((s, key, edge, frozen) => key == '?' ? FakeAccents(frozen == 0 ? "¿" + s : s, key, edge, frozen) : s);
        TypeAll(last, new(), "hola... queres mas");
        Equal(new Edit(0, 2, "ás", "hola... queres mas"), last.Char('?').Edit!.Value, "solo la última palabra");
        // Retroceso sobre algo que pudo cambiar: no se sabe cuánto borró.
        last = NewTyping(FakeAccents);
        TypeAll(last, new(), "hola...");
        last.Backspace();
        Equal("", last.Text, "olvida");
    }

    static void T_Typing_deshacer()
    {
        var (t, f) = (NewTyping((s, key, edge, frozen) => Change(s, edge, frozen, x => x.Replace("nose", "no sé").Replace("cual", "cuál"))), new FakeField());
        var told = new List<string>();
        t.Undone += (from, to) => told.Add(from + ">" + to);
        TypeAll(t, f, "yo nose");
        Equal("yo no sé ", TypeAll(t, f, " "), "corregido");
        var undo = t.Backspace();
        Check(undo.Swallow, "se traga el Retroceso");
        f.Do(undo.Edit!.Value);
        Equal("yo nose ", f.Text.ToString(), "queda lo que se escribió, con el espacio");
        Equal("nose>no sé", string.Join("|", told), "avisa");
        TypeAll(t, f, "cual ");
        Equal("yo nose cuál ", f.Text.ToString(), "lo deshecho queda; lo nuevo se corrige");
        TypeAll(t, f, "x");
        Equal(new Reply(), t.Backspace(), "con otra tecla en el medio ya no deshace");
        Equal("yo nose cuál ", t.Text, "borra una letra");

        // Una frase entera, salteando letras, y la tecla que cerró.
        (t, f) = (NewTyping((s, key, edge, frozen) => key == '?' ? Change(s, edge, frozen, x => "¿" + x.Replace("como", "Cómo")) : s), new FakeField());
        told.Clear();
        t.Undone += (from, to) => told.Add(from + ">" + to);
        TypeAll(t, f, "como va todo por la oficina?");
        Equal("¿Cómo va todo por la oficina?", f.Text.ToString(), "corregida");
        f.Do(t.Backspace().Edit!.Value);
        Equal("como va todo por la oficina?", f.Text.ToString(), "deshecha");
        Equal("como>Cómo", string.Join("|", told), "sin signos");

        // Después de un renglón nuevo no se deshace: habría que mandar un Enter.
        t = NewTyping(FakeAccents);
        TypeAll(t, new(), "mas\n");
        Equal(new Reply(), t.Backspace(), "renglón");
        Equal("", t.Text, "borró el renglón: del anterior no se sabe si cambió");
    }

    // Desde dónde coincide lo recordado con lo que hay antes del cursor. -1: todavía no se sabe; "nada": ni la última palabra.
    static void T_Typing_comparar_con_el_campo()
    {
        foreach (var (text, before, first, last) in new[]
        {
            ("hola mas ", "hola mas ", 0, 0), ("hola mas ", "hola mas co", -1, 9),                     // esas letras nadie las escribió: el cursor no está ahí
            ("hola mas ", "Hola más ", 0, 0), ("va, \"si\" ", "va, “si”\u00A0", 0, 0),                 // cambió, pero ocupa lo mismo
            ("hola mas ", "hola mas", -1, 9), ("una opcion mas ", "una opcion ", -1, 15),              // no llegó, o no entra más
            ("a visto ", "ha visto ", 1, 1), ("acer ", "hacer ", 4, 4), ("hola comistes ", "hola comiste ", -1, 14),
            ("hola comistes tanto ", "hola comiste tanto ", 13, 13), ("(email) ya ", "☺ ya ", 7, 7), ("vas ", "nuevas ", 3, 3),
            ("yo nose si ", "yo no sé si ", 7, 7), ("¿porque no ", "¿por qué no ", 7, 7),           // la partió el programa: el final de nose no es sé
            ("hola ", "", -1, -1),                                                                     // no muestra lo que tiene
        })
        {
            var shot = new Shot(text);
            Equal(first >= 0, shot.Compare(before, false), $"{text}/{before}");
            Equal(first, shot.From, $"{text}/{before}");
            shot.Compare(before, true);
            Equal(last, shot.From, $"{text}/{before}, último intento");
        }
    }

    // Lo que ya se escribió de la palabra siguiente, y si está todo: en un campo con máximo hace falta hasta la última letra.
    // Firefox pega los renglones: "hola" en el segundo se lee "...ultimahola". Solo vale si lo que se recuerda empieza ahí.
    static void T_Typing_comparar_renglones_pegados()
    {
        foreach (var (text, open, line, before, all, from) in new[]
        {
            ("", "hola", true, "la ultima\nhola", true, -1), ("", "hola", true, "la ultima\nhol", false, -1), ("", "hola", false, "la ultima\nhola", false, 0),
            ("hola ", "ma", true, "la ultima\nhola ma", true, 0), ("hola ", "ma", false, "la ultima\nhola ma", true, 4),
            ("mal hola ", "", true, "la ultima\nhola ", false, 4),
            ("acer ", "ma", true, "la ultima\nhacer ma", true, 4), ("acer ", "ma", true, "hacer ma", true, 4),   // la cambió la página: no es una h del renglón de arriba
            // Un texto de la página pegado al campo, en el mismo renglón.
            ("mas ", "ma", true, new string('j', 99) + " mas ma", true, 0), ("mas ", "ma", true, new string('j', 99) + "mas ma", true, 3),
        })
        {
            var shot = new Shot(text, line).Next(new(text + open), text.Length);
            Field.Matches(new FakeChosenField(before, "", glued: true), El(26, framework: "Gecko"), shot, 9, 0, true);
            Equal((all, from), (shot.Known(true), shot.From), $"[{text}|{open}] renglón={line} en [{before}]");
        }
        // Con role hace falta ver todo, y para Firefox el renglón empieza después de una carita con un bloque adentro.
        foreach (var (before, all) in new[] { ("la ultima\nhola \uFFFC\v como va", true), ("la ultima\nhola \uFFFC\v como v", false), ("la ultima\nchau \uFFFC\v como va", true) })
        {
            var shot = new Shot("hola :) como ", true).Next(new("hola :) como va"), 13);
            Field.Matches(new FakeChosenField(before, "", glued: true), El(26, framework: "Gecko") with { ValueReadOnly = false }, shot, 9, 2, true);
            Equal((all, all ? 7 : 13), (shot.Known(true), shot.From), before);
        }
        var chrome = new Shot("acer ", true);
        chrome.Compare("hacer ", true, 0);
        Equal(4, chrome.From, "sin pegar, hacer no es acer");
        var t = new Typing(FakeAccents);
        t.Forget(Edge.Start);
        foreach (var c in "hola") t.Char(c);
        var first = t.Shoot()!;
        Field.Matches(new FakeChosenField("ultima\nhola", "", glued: true), El(26, framework: "Gecko"), first, 9, 0, true);
        Check(first.Known(true), "después de un Enter empieza un renglón");
    }

    // MS: 2026-12-24: si en el campo no hay nada más que lo recordado, empieza ahí. Tiene que verse una letra de después: si no, puede ser lo mismo que ya estaba.
    static void T_Typing_empieza_donde_empieza_el_campo()
    {
        foreach (var (text, open, before, starts) in new[]
        {
            ("nos ", "v", "nos v", true), ("nos ", "ve", "Nos v", true), ("nos ", "v", "nos v\n", true), ("nos ", "", "nos ", false), ("nos ", "v", "nos ", false), ("", "v", "v", false),
            ("nos ", "v", "y nos v", false), ("nos ", "v", "enos v", false), ("nos ", "v", "\uFFFCnos v", false), ("nos ", "v", "nos x", false), ("nos ", "v", "\nnos v", false),
        })
        {
            var shot = new Shot(text).Next(new(text + open), text.Length);
            shot.Compare(before, true);
            Equal(starts, shot.Starts, $"{text}{open}/{before}");
        }
        // Escribir "mas mas" atrás de "mas ": una mirada atrasada muestra solo dos y parece el comienzo. La que sigue muestra las tres.
        var again = new Shot("mas ").Next(new("mas mas"), 4);
        foreach (var (before, starts) in new[] { ("mas mas", true), ("mas mas mas", false), ("mas mas", true) })
        {
            again.Compare(before, true);
            Equal(starts, again.Starts, "atrasada: " + before);
        }
        // Una risa larga: lo que trae Field puede empezar justo ahí porque lo cortó, y no porque antes no haya nada.
        foreach (var (was, end) in new[] { ("Gracias por avisar, ", ""), ("Gracias por avisar, ", "\n"), ("", "") })
            for (var i = 1; i < 60; i++)
            {
                var risa = "que bueno " + new string('j', i);
                var shot = new Shot("que bueno ").Next(new(risa), 10);
                Field.Matches(new FakeChosenField(was + risa + end, ""), El(Element.Edit, framework: "Chrome"), shot, 9);
                if (was != "" || i < 25) Equal(was == "", shot.Starts, $"[{was}] y {i} letras");
            }
        // MS: 2026-12-24: un editor sin role no tiene valor, y antes del cursor viene también lo que la página muestra antes (Mensaje): no se sabe si el campo empieza ahí.
        foreach (var framework in new[] { "Chrome", "Gecko" })
        {
            var mute = new Shot("nos ") { First = true }.Next(new("nos v"), 4);
            Field.Matches(new FakeChosenField("Mensaje\nnos v", ""), El(26, framework: framework), mute, 9);
            Equal((0, false), (mute.From, mute.Starts), framework);
            // Sin cursor (Firefox a veces) no se da por visto nada: la página puede haber cambiado la palabra o movido el cursor.
            foreach (var line in new[] { false, true })
                for (var look = 0; look < 6; look++)
                {
                    var blind = new Shot("nos ", line) { First = true }.Next(new("nos v"), 4);
                    Equal(false, Field.Matches(new FakeChosenField("nos v", "", caret: false), El(26, framework: framework), blind, look, 0, framework == "Gecko"), "sin cursor");
                    Equal((-1, false), (blind.From, blind.Starts), $"{framework} sin cursor {line} {look}");
                }
            var moved = new Shot("nos ") { First = true }.Next(new("nos v"), 4);
            Equal(false, Field.Matches(new FakeChosenField("Mensaje\n", "", "nos v"), El(26, framework: framework), moved, 0), "la página movió el cursor al principio");
            Equal((-1, false), (moved.From, moved.Starts), "cursor al principio");
        }
        // Lo que se recuerda empieza antes que lo que se compara, que es solo el último renglón: de ahí no se sabe nada.
        foreach (var (typed, edge) in new[] { ("mas pan ", Edge.Start), ("a mas\nmas pan ", Edge.Unknown) })
        {
            var seen = Edge.Boundary;
            var t = new Typing((s, _, e, _) => { seen = e; return s; });
            t.Forget(Edge.Unknown);
            foreach (var c in typed)
            {
                t.Char(c);
                var shot = t.Shoot();
                if (t.Text.LastIndexOf('\n') == typed.LastIndexOf('\n')) shot?.Compare(t.Text[(t.Text.LastIndexOf('\n') + 1)..], true);
            }
            Equal(edge, seen, typed);
        }
    }

    static void T_Typing_comparar_letras_nuevas()
    {
        foreach (var (text, open, before, there, all) in new[]
        {
            ("hola mas ", "co", "hola mas ", true, false), ("hola mas ", "co", "hola mas c", true, false), ("hola mas ", "co", "hola mas co", true, true),
            ("hola mas ", "co", "hola mas ca", false, false), ("hola mas ", "co", "hola mas com", false, false), ("", "co", "co", true, true), ("", "co", "c", true, false),
            ("hola :) ", "co", "hola ☺ co", true, true),               // lo que cambió la página queda atrás
            ("que mas que mas ", "que", "que mas que", true, false),   // no entró nada desde el segundo "que", o se ve atrasado: no es el tercero
        })
        {
            var shot = new Shot(text).Next(new(text + open), text.Length);
            Equal(there, shot.Compare(before, false, 0), $"{text}{open}/{before}");
            Equal((there, all), (shot.Known(false), shot.Known(true)), $"{text}{open}/{before}");
            shot.Next(new(text + open[..1]), text.Length);
            Check(!shot.Known(true), "se borró una letra: hay que mirar de nuevo");
        }
    }

    // Lo que no se vio en el campo no se toca: queda la palabra que se está cerrando.
    static void T_Typing_campo_que_no_se_puede_leer()
    {
        var w = new FakeWindows((s, key, edge, frozen) => FakeAccents(frozen == 0 ? FakeOpening(s, key, edge, 0) : s, key, edge, frozen)) { Reads = false };
        w.Write("como va mas?");
        Equal("cómo va más?", w.Text, "sin el ¿ del principio");
        w.Tap(VK_BACK);
        Equal("cómo va mas?", w.Text, "deshacer la última");
        w.Reads = true;
        w.Write("\ncomo va mas?");
        Equal("cómo va mas?\n¿cómo va más?", w.Text, "cuando se puede leer, entera");
    }

    // Qué se avisa al deshacer: solo lo que cambió, aunque una palabra pase a ser dos y además cambie una letra.
    static void T_Typing_deshacer_avisa_lo_justo()
    {
        foreach (var (from, to, wanted) in new[]
        {
            ("haber si mañana llevo los análisis", "¿A ver si mañana llevo los análisis", "haber>A ver"),
            ("vino derrepente", "vino de repente", "derrepente>de repente"),
            ("xq no vino", "Por qué no vino", "xq>Por qué"),
            ("de echo vino tambien", "De hecho vino también", "de>De|echo>hecho|tambien>también"),
            ("el porgrama tambien anda", "El programa también anda", "el>El|porgrama>programa|tambien>también"),
            ("porfavor nose", "Por favor no sé", "porfavor>Por favor|nose>no sé"),
            ("a cerca de todo", "Acerca de todo", "a cerca>Acerca"),
            ("uno dos tres cuatro cinco", "seis siete ocho nueve diez", ""),
        })
            Equal(wanted, string.Join('|', Typing.Changes(from, to).Select(p => p.From + ">" + p.To)), from);
    }

    static void T_Typing_contrato_roto()
    {
        var failed = 0;
        foreach (var bad in new Fix[] { (_, _, _, _) => null!, (_, _, _, _) => throw new InvalidOperationException(), (s, _, _, _) => s + "\n", (s, _, _, _) => s + "😃",
            (s, _, _, _) => s + new string('a', 500), (s, _, _, f) => f > 0 ? "X" + s : s })
        {
            var t = NewTyping(bad);
            t.Failed = _ => failed++;
            TypeAll(t, new(), "hola");
            Equal(new Reply(), t.Char(' '), "sin corrección");
            Equal("hola ", t.Text, "recuerda igual");
        }
        Equal(1, failed, "avisó la excepción");
        // La primera palabra puede estar a medias.
        var half = NewTyping((s, _, _, _) => s.Replace("mas", "más"), Edge.Unknown);
        TypeAll(half, new(), "mas");
        Equal(null, half.Char(' ').Edit, "a medias no se toca");
        // Congelada: ni aunque el motor insista.
        var stubborn = NewTyping((s, _, _, _) => s.Replace("mas", "más"));
        TypeAll(stubborn, new(), "mas ");
        Check(stubborn.Backspace().Swallow, "deshizo");
        Equal(null, stubborn.Char(' ').Edit, "congelada");
        stubborn.Backspace(); stubborn.Backspace(); stubborn.Char('a');
        Equal(null, stubborn.Char(' ').Edit, "partida por lo congelado");
    }

    static void T_Typing_no_insiste()
    {
        var (t, f) = (NewTyping(FakeAccents), new FakeField());
        var edits = 0;
        for (var i = 0; i < 5; i++)
        {
            if (TypeAll(t, f, "mas ") == "más ") edits++;
            TypeAll(t, f, "x");
            for (var n = 0; n < 5; n++) { t.Backspace(); f.Back(); Look(t, f); }
        }
        Equal(2, edits, "dos veces en el mismo lugar y basta");
    }

    // MS: 2026-12-24: el campo no toma lo que se escribe y ya se vio. Al mirar de nuevo no se puede olvidar: la última palabra se corregía a ciegas, borrando letras ajenas.
    static void T_Typing_mirar_de_nuevo_y_que_no_este()
    {
        foreach (var arrows in new[] { false, true })
        {
            var t = new Typing((s, _, _, frozen) => s[..frozen] + s[frozen..].Replace("mas", "más")) { NoArrows = arrows, Check = shot => { shot.Compare("a x", false); return true; } };
            t.Forget(Edge.Boundary);
            foreach (var c in "mas mas") { t.Char(c); t.Shoot()?.Compare("a x", true); }
            Equal(null, t.Char(' ').Edit, $"no está lo escrito, {arrows}");
        }
    }

    // MS: 2026-12-24: Word cambia la palabra en el momento del espacio: lo que ya se vio alcanza. Mirando de nuevo, con Word ocupado se perdían el ¿, la tilde de atrás y el deshacer.
    static void T_Typing_fuera_de_las_paginas_alcanza_con_lo_visto()
    {
        foreach (var page in new[] { false, true })
        {
            var looks = 0;
            var t = new Typing((s, _, _, _) => s.EndsWith("va") ? s.Replace("como", "cómo") : s) { NoArrows = page, Check = _ => { looks++; return true; } };   // no llega a contestar
            t.Forget(Edge.Start);
            foreach (var c in "como va") { t.Char(c); t.Shoot()?.Compare(t.Text, false); }
            Equal((!page, page ? 1 : 0), (t.Char(' ').Edit != null, looks), $"página: {page}");
            if (page) continue;
            t.Shoot()?.Compare(t.Text, false);
            Check(t.Backspace().Swallow && t.Text == "como va " && looks == 0, "deshacer: " + t.Text);
        }
    }

    // MS: 2026-12-24: con la página atrasada, "mas m" puede ser lo recién escrito o un "mas " que ya estaba y la primera letra. Se decide con lo que se ve al corregir.
    static void T_Typing_el_comienzo_se_mira_en_el_momento()
    {
        foreach (var (now, want) in new[] { ("mas mas", "Mas mas"), ("mas mas mas", null) })
        {
            var t = new Typing((s, _, edge, _) => edge == Edge.Start ? "M" + s[1..] : s) { NoArrows = true, Check = shot => { shot.Compare(now, false); return true; } };
            Shot? shot = null;
            foreach (var c in "mas mas") { t.Char(c); shot = t.Shoot() ?? shot; if (t.Text == "mas m") shot!.Compare("mas m", true); }
            Check(shot!.Starts, "la mirada atrasada");
            Equal(want, t.Char(' ').Edit?.Insert, now);
        }
        // Y si esa mirada no llega a tiempo, la atrasada tampoco vale para la palabra que sigue.
        var late = new Typing((s, _, edge, _) => edge == Edge.Start ? "M" + s[1..] : s) { NoArrows = true, Check = _ => true };
        foreach (var c in "mas mas") { late.Char(c); if (late.Shoot() is { } shot && late.Text == "mas m") shot.Compare("mas m", true); }
        Equal(null, late.Char(' ').Edit, "sin mirar no se toca lo de antes");
        late.Check = shot => { shot.Compare("mas mas mas pan", false); return true; };
        foreach (var c in "pan") { late.Char(c); late.Shoot(); }
        Equal(null, late.Char(' ').Edit, "no era el comienzo");
    }

    // MS: 2026-12-24: con el Retroceso mantenido, esperar al campo en cada palabra se nota. Se mira cuando se aprieta, no cuando se repite solo.
    static void T_Typing_retroceso_mantenido_no_espera()
    {
        var pc = new FakePc((s, _, _, _) => s, new FakeApp()).Write("hola que tal va todo ");
        var looks = 0;
        pc.Keys.Check = (shot, _) => { looks++; return shot.Compare(pc.App.Before, true); };
        pc.Hold(VK_BACK, 12);
        Equal((1, "hola que ", "hola que "), (looks, pc.App.ToString(), pc.Typing.Text), "mantenido");
        pc.Write("\b");
        Equal((2, "hola que", "hola que"), (looks, pc.App.ToString(), pc.Typing.Text), "de a uno");
    }

    // MS: 2026-12-24: muchas esperas que no vencen se suman, y al soltar el Retroceso seguía borrando: la que se repite sola espera menos de lo que tarda en repetirse.
    static void T_Typing_repetida_espera_menos()
    {
        var pc = new FakePc((s, _, _, _) => s, new FakeApp());
        var spot = pc.Keys.Now() with { Limited = true };
        pc.Keys.Now = () => spot;
        pc.Write("hola       ");
        pc.Keys.See = _ => { };   // la página todavía no mostró nada
        var waits = new List<int>();
        pc.Keys.Check = (shot, left) => { waits.Add(left); return shot.Compare(pc.App.Before, true); };
        pc.Hold(VK_BACK, 5);
        Check(waits.Count > 2 && waits.All(ms => ms == 20), $"esperas: {string.Join(", ", waits)}");
        pc.Hold(VK_BACK, 1);
        Equal(60, waits[^1], "de a uno");
    }

    static void T_Typing_olvida()
    {
        foreach (var strange in new[] { "😃", "e\u0301", "a\u200D" })
        {
            var t = NewTyping(FakeAccents);
            foreach (var c in "hola " + strange) t.Char(c);
            Equal("", t.Text, "olvida");
        }
        Edge? seen = null;
        var spy = NewTyping((s, _, edge, _) => { seen = edge; return s; });
        spy.Backspace();
        TypeAll(spy, new(), "a ");
        Equal(Edge.Unknown, seen!.Value, "Retroceso con el recuerdo vacío");
        spy.Enter();
        TypeAll(spy, new(), "a ");
        Equal(Edge.Start, seen!.Value, "después de Enter");
        for (var i = 0; i < 300; i++) { spy.Char('a'); spy.Char(' '); }
        Equal(Edge.Boundary, seen!.Value, "después de cortar");
        Check(spy.Text.Length is > 390 and <= 400 && spy.Text[0] == 'a', "cortó en un espacio: " + spy.Text.Length);
        for (var i = 0; i < 401; i++) spy.Char('a');
        Equal("", spy.Text, "sin espacios no hay dónde cortar");
    }

    // ---- Al azar ----

    const int RandomSeed = 20261223;

    static void T_Typing_al_azar()
    {
        _edits = _undos = 0;
        for (var i = 0; i < 100_000; i++)
            try { RandomTyping(RandomSeed + i); }
            catch (Exception e) { throw new InvalidOperationException($"semilla {RandomSeed + i}: {e.Message}"); }
        Check(_edits > 50_000 && _undos > 5_000, $"hubo pocas correcciones ({_edits}) o deshacer ({_undos})");
    }

    static readonly string[] Pieces = ["mas", "como", "podes", "hola", "ñandú", "a", "ex-jefe", "3.5", "1/2", "10:30", "...", ":)", ":D", "(c)", "--", "ж", "😃", "e\u0301", "\"si\"", "todo bien por la oficina", "nose que hacer", "la opcion", "porgrama", "buenos aires", "hola , che", "queres venir"];

    static void RandomTyping(int seed)
    {
        var r = new Random(seed);
        var kind = r.Next(6);   // 3: un motor que contesta cualquier cosa; 5: el de verdad
        var smart = r.Next(3) == 0;
        string? asked = null; List<string> answers = [];   // lo que el motor contestó para la última tecla
        Fix fix = (text, key, edge, frozen) =>
        {
            Check(text.Length <= 400 && frozen <= text.Length, "pedido fuera de lo acordado");
            asked = text;
            var to = kind switch
            {
                0 => FakeAccents(text, key, edge, frozen),
                1 => FakeOpening(text, key, edge, frozen),
                2 => FakeSpaces(text, key, edge, frozen),
                3 => Nonsense(r, text),
                5 => TheEngine.Value.Fix(text, key, edge, frozen),
                _ => r.Next(3) == 0 ? throw new InvalidOperationException() : FakeAccents(FakeOpening(text, key, edge, frozen), key, edge, frozen),
            };
            answers.Add(to!);
            return to!;
        };
        var t = new Typing(fix) { NoArrows = r.Next(4) == 0 };
        t.Forget((Edge)r.Next(3));
        var f = new FakeField(smart);
        var fresh = false;         // se acaba de corregir
        string? typed = null;      // cómo quedaría el campo si se deshace ahora

        for (int step = 0, steps = r.Next(5, 25); step < steps; step++)
        {
            switch (r.Next(20))
            {
                case < 9: foreach (var c in Pieces[r.Next(Pieces.Length)]) Press(c); break;
                case < 14: Press(' '); break;
                case 14: Press(",.?!;:\n/@"[r.Next(9)]); break;
                case < 17:
                    for (var n = r.Next(1, 4); n > 0; n--) Back();
                    break;
                case 17: End(t.Enter(), '\n'); break;
                case 18: t.Forget(Edge.Unknown); f.Type('\t'); typed = null; fresh = false; break;   // Tab
                default:
                    f.Cursor = r.Next(f.Text.Length + 1);
                    if (f.Cursor > 0 && char.IsHighSurrogate(f.Text[f.Cursor - 1])) f.Cursor--;
                    t.Forget(Edge.Unknown);
                    typed = null;
                    break;
            }
            if (fresh && r.Next(3) == 0) Back();
        }

        void Press(char c)
        {
            answers.Clear();
            End(t.Char(c), c);
        }

        void End(Reply reply, char key)
        {
            Check(!reply.Swallow, "se tragó una tecla");
            string before = f.Before, after = f.After;
            typed = null;
            fresh = reply.Edit != null;
            if (reply.Edit is { } e)
            {
                _edits++;
                Before(e);
                f.Do(e);
                Equal(after, f.After, "lo que está después del cursor");
                if (!smart) Check(answers.Any(a => a != null && f.Before == before[..^asked!.Length] + a), "el campo no quedó como dijo el motor");
                if (kind is not (3 or 5)) Equal(Plain(before), Plain(f.Before), "letras");
                Check(e.Back <= 90 && e.Skip <= 150 && !(t.NoArrows && e.Skip > 0), "edición fuera de lo acordado");
                if (!smart) typed = before + key;
            }
            f.Type(key);
            Read();
            answers.Clear();
            Remembers();
        }

        // A veces el campo no se puede leer.
        void Read() { if (t.Shoot() is { } shot && r.Next(8) != 0) shot.Compare(f.Before, true); }

        void Back()
        {
            string before = f.Before, after = f.After;
            var reply = t.Backspace();
            Check(reply.Swallow == (reply.Edit != null), "deshacer y tragar van juntos");
            if (reply.Edit is { } e)
            {
                _undos++;
                Before(e);
                f.Do(e);
                if (!smart) Equal(typed!, f.Before, "deshacer");
                if (kind is not (3 or 5)) Equal(Plain(before), Plain(f.Before), "letras al deshacer");
                Equal(after, f.After, "lo que está después del cursor al deshacer");
            }
            else f.Back();
            Read();
            typed = null;
            Remembers();
        }

        void Remembers() => Check(t.Formula || (smart ? Plain(f.Before).EndsWith(Plain(t.Text), StringComparison.Ordinal) : f.Before.EndsWith(t.Text, StringComparison.Ordinal)), "el recuerdo no es el final del campo");

        void Before(Edit e) => Check(e.Before.Length >= e.Skip + e.Back && (smart || f.Before.EndsWith(e.Before, StringComparison.Ordinal)), "Before no es lo que hay antes del cursor");

        // Lo que ningún motor de estos puede cambiar.
        string Plain(string s)
        {
            var b = new StringBuilder(s).Replace("…", "...").Replace("☺", ":)").Replace("😃", ":D").Replace("©", "(c)").Replace("½", "1/2").Replace("–", "--");
            b.Replace('á', 'a').Replace('ó', 'o').Replace('é', 'e').Replace("¿", "");
            if (kind == 2) b.Replace(" ", "");
            return b.ToString();
        }
    }

    static int _edits, _undos;

    static string? Nonsense(Random r, string text) => r.Next(8) switch
    {
        0 => null,
        1 => "",
        2 => text + "\n",
        3 => new string([.. text.Reverse()]),
        4 => text.Insert(r.Next(text.Length + 1), "😃"),
        5 => text[..r.Next(text.Length + 1)],
        6 => text.Insert(r.Next(text.Length + 1), "zz"),
        _ => throw new FormatException(),
    };
}
