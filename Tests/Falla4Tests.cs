using static Corrector.Keyboard;

namespace Corrector;

// Planillas y fórmulas, con el gancho y el hilo de Field de verdad.
static partial class SelfTest
{
    static Field.Answer Falla4_Celda(Edge edge) =>
        new(new(1, "chrome.exe", "Chrome", Why.On, edge, true, true) { Sheet = true }, El(Element.Edit, "cell-input", "waffle-rich-text-editor", "Chrome") with { Key = "5", ValueReadOnly = false });

    static async Task<FakePc> Falla4_Pc(Field field, FakeApp app, Fix fix, string exe)
    {
        field.Start();
        await Until(() => field.Now.Why == Why.On, "la celda");
        await Task.Delay(400);   // que termine de repasar
        return new FakePc(fix, app, exe, true).With(field);
    }

    // Google Sheets, una lista: la primera letra viene 60 ms después del Enter y todas las celdas empiezan vacías.
    // Y después de abrir una que ya tenía algo, la siguiente se corrige.
    static async Task T_Falla4_lista_en_una_planilla()
    {
        var app = new FakeApp();
        var edge = Edge.Start;
        using var field = new Field(() => { lock (app) return Falla4_Celda(edge); });
        var pc = await Falla4_Pc(field, app, FakeAccents, "chrome.exe");
        void Set(Edge to) { lock (app) edge = to; }
        async Task Cell(string text, bool busy = false)   // busy: la página todavía no vació la celda cuando llega la letra que sigue
        {
            foreach (var c in text) { pc.Write(c.ToString()); Set(c == '\n' && !busy ? Edge.Start : Edge.Unknown); await Task.Delay(60); }
        }
        await Cell("uno mas aca\n", true);
        await Cell("dos mas aca\n");
        Equal("uno más aca\ndos más aca\n", app.ToString(), "la lista");
        pc.Write("\n");
        Set(Edge.Unknown);
        await Task.Delay(300);
        Equal(Why.Filled, field.Now.Why, "se abrió una que ya tenía algo");
        await Cell("mas de lo mismo\n");
        await Task.Delay(300);
        await Cell("tres mas aca\n");
        Equal("uno más aca\ndos más aca\n\nmas de lo mismo\ntres más aca\n", app.ToString(), "la que sigue");
    }

    // La página tarda 120 ms en mostrar lo que la celda ya tenía.
    static async Task T_Falla4_celda_que_abre_tarde()
    {
        var opened = false;
        using var field = new Field(() => Falla4_Celda(Volatile.Read(ref opened) ? Edge.Unknown : Edge.Start));
        var pc = await Falla4_Pc(field, new FakeApp(), FakeAccents, "chrome.exe");
        pc.Write("\n");
        await Until(() => field.Now.Why == Why.On, "todavía parece vacía");
        Volatile.Write(ref opened, true);
        await Task.Delay(600);
        Equal(Why.Filled, field.Now.Why, "la celda ya tenía algo");
    }

    // Excel, una fórmula a medias. Aparece otra ventana y se vuelve sin clic ni Tab: una que nunca contestó qué campo tenía, o un buscador donde se escribió.
    static async Task T_Falla4_formula_y_otra_ventana()
    {
        foreach (var other in new Field.Answer[]
        {
            new(new(2, "excel.exe", "Excel", Why.Looking, Edge.Unknown, true, true), El(50000, "NetUISimpleButton", password: null) with { Key = "7" }),
            new(new(2, "chrome.exe", "Chrome", Why.On, Edge.Start, true, true), El(Element.ComboBox, "", "q", "Chrome") with { Key = "7", ValueReadOnly = false }),
        })
        {
            var answer = Reply(Why.On, El(Element.DataItem, "", "A1") with { Key = "1" }, Edge.Start, "excel.exe");
            var open = Reply(Why.On, El(Element.Edit, "EXCEL6", password: null) with { Key = "9" }, Edge.Unknown, "excel.exe");
            nint front = 1;
            using var field = new Field(() => Volatile.Read(ref answer));
            var app = new FakeApp();
            var pc = await Falla4_Pc(field, app, (s, _, e, f) => Change(s, e, f, x => x.Replace("raiz", "raíz")), "excel.exe");
            pc.Keys.Foreground = () => front;
            void Go(Field.Answer to) { Volatile.Write(ref answer, to); front = to.Spot.Window; field.Exclusions = Exclusions.None; }   // lo mismo que un aviso de Windows
            pc.Write("=si(a1,raiz(9),b");
            Volatile.Write(ref answer, open);
            await Task.Delay(100);
            Go(other);
            await Task.Delay(300);
            Falla4_Lejos(pc, "a\n");
            Go(open);
            await Task.Delay(700);
            pc.Write("1,raiz(4),raiz(5))");
            Equal("=si(a1,raiz(9),b1,raiz(4),raiz(5))", app.ToString(), $"{other.Spot.Why}, con {field.Now.Why} {field.Now.Edge}");
        }
    }

    // Avisa el foco en el medio de la celda y Excel tarda en contestar: esas letras no se ven, pero la celda es la misma y se sabe cómo empezó.
    static async Task T_Falla4_aviso_lento()
    {
        foreach (var (start, end, want) in new[] { ("=si(a1,", "raiz(9),raiz(4))", "=si(a1,zzraiz(9),raiz(4))"), ("todo ", " de raiz ", "todo zz de raíz ") })
        {
            var answer = Reply(Why.On, El(Element.DataItem, "", "A1") with { Key = "1" }, Edge.Start, "excel.exe");
            var slow = 0;
            using var field = new Field(() => { Thread.Sleep(Volatile.Read(ref slow)); return Volatile.Read(ref answer); });
            var app = new FakeApp();
            var pc = await Falla4_Pc(field, app, (s, _, e, f) => Change(s, e, f, x => x.Replace("raiz", "raíz")), "excel.exe");
            pc.Write(start);
            Volatile.Write(ref answer, Reply(Why.On, El(Element.Edit, "EXCEL6", password: null) with { Key = "9" }, Edge.Unknown, "excel.exe"));
            await Task.Delay(100);
            Volatile.Write(ref slow, 200);
            field.Exclusions = Exclusions.None;   // lo mismo que un aviso de Windows
            pc.Write("zz");
            Volatile.Write(ref slow, 0);
            await Until(() => field.Now.Why == Why.On, "de nuevo la celda");
            pc.Write(end);
            Equal(want, app.ToString(), "la celda");
        }
    }

    // Teclas que van a la otra ventana: el gancho las ve, y a esta no llegan.
    static unsafe void Falla4_Lejos(FakePc pc, string keys)
    {
        var app = pc.App.ToString();
        pc.Write(keys);
        pc.App.Text.Clear().Append(app);
        pc.App.Cursor = app.Length;
    }

    // En el medio de una fórmula se mueve la rueda: sigue siendo una fórmula. En otra celda, o en otro programa, ya no.
    static void T_Falla4_formula_y_rueda()
    {
        var excel = new Spot(1, "excel.exe", "Excel", Why.On, Edge.Start, true, true) { Sheet = true };
        var w = new FakeWindows(FakeAccents) { Spot = excel };
        w.Packet('=');
        w.Write("si ");
        w.Keys.Mouse(WM_MOUSEWHEEL);
        w.Write("mas y mas ");
        Equal("=si mas y mas ", w.Text, "la fórmula");
        w.Write("\nmas ");
        Equal("=si mas y mas \nmás ", w.Text, "la celda que sigue");

        w.Write("\n");
        w.Packet('-');
        w.Keys.Mouse(WM_MOUSEWHEEL);
        w.Write("mas y mas ");
        Check(w.Text.EndsWith("\n-mas y mas "), "empieza con otro signo: " + w.Text);

        // Se escribió algo, se borró y ahí empezó la fórmula.
        w = new(FakeAccents) { Spot = excel };
        w.Write("m\b");
        w.Packet('=');
        w.Keys.Mouse(WM_MOUSEWHEEL);
        w.Write("mas y mas ");
        Equal("=mas y mas ", w.Text, "después de borrar");

        // En la celda que sigue, el signo se escribió mientras no se sabía qué campo era.
        w = new(FakeAccents) { Spot = excel };
        w.Write("mas\n");
        w.Spot = excel with { Why = Why.Looking };
        w.Packet('=');
        w.Spot = excel;
        w.Write("mas y mas ");
        Equal("más\n=mas y mas ", w.Text, "no se vio cómo empezó");

        foreach (var spot in new[] { excel with { Edge = Edge.Start }, new Spot(2, "winword.exe", "Word", Why.On, Edge.Boundary, false, false) })
        {
            w = new(FakeAccents) { Spot = excel };
            w.Packet('=');
            w.Write("a ");
            w.Keys.Mouse(WM_LBUTTONDOWN);
            (w.Spot, w.Front) = (spot, spot.Window);
            w.Write("mas ");
            Equal("=a más ", w.Text, spot.Exe);
        }
    }

    // Un cuadro lleno, con signos que una página puede cambiar sola: quedan las mismas letras.
    static void T_Falla4_azar_lleno_con_signos()
    {
        var edits = 0;
        Parallel.For(0, 40_000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var r = new Random(i);
            var max = r.Next(3, 30);
            FakeApp app = new FakeShort(max);
            var pc = new FakePc(FakeAccents, app);
            var spot = new Spot(1, "x.exe", "X", Why.On, (Edge)r.Next(3), false, i % 2 == 0) { Limited = true };
            pc.Keys.Now = () => spot;
            pc.Keys.Check = (s, _) => { s.Compare(app.Before, false, 0); return s.Known(true); };
            string keys = "", want = "";
            for (var step = r.Next(3, 12); step > 0; step--)
                keys += new[] { "mas", "mas ", "como ", "podes,", ":", ") ", "(", "...", ". ", ".", "1", " ", "mas:", "mas) ", "mas?", "-" }[r.Next(16)];
            var twin = new FakeShort(max);
            foreach (var c in keys) twin.Type(c);
            want = twin.ToString()!;
            var got = pc.Write(keys).App.ToString()!;
            if (got != want) Interlocked.Increment(ref edits);
            Equal(want, got.Replace('á', 'a').Replace('ó', 'o').Replace('é', 'e'), $"semilla {i}, máximo {max}, [{keys}]");
        });
        Check(edits > 2_000, $"poco: {edits}");
    }
}
