using static Corrector.Keyboard;

namespace Corrector;

static partial class SelfTest
{
    // Una caja con lista de una página (input list, maxlength) justo llena: la letra que suelta lo completado no entra, y su Retroceso borra una de verdad.
    static void T_Falla7_caja_con_lista_llena()
    {
        foreach (var (text, close, slow, fix) in new (string, char, double, Fix)[]
        {
            ("necesito mas", ' ', 0, FakeAccents),
            ("como va todo por la oficina de la calle corrientes", '?', 2, FakeOpening),   // y la que se vuelve atrás
        })
        {
            var pc = new FakePc(fix, new FakeShort(text.Length));
            var spot = Field.Place(1, new("chrome.exe", "Chrome", false), Why.On, Edge.Start, El(Element.ComboBox, "", "", "Chrome") with { ValueReadOnly = false });
            pc.Keys.Now = () => spot;
            pc.Keys.Check = (shot, _) => { shot.Compare(pc.App.Before, false, shot.Open); return shot.Known(true); };
            pc.Write(text);
            pc.MsPerKey = slow;
            var got = pc.Press(0xBF, close).App.ToString()!;
            Equal(text, got.Replace('á', 'a'), "las mismas letras");
        }
    }

    // La primera tanda sale rápido y después la PC se pone lenta: lo que falta no se puede calcular con aquella.
    static void T_Falla7_se_pone_lenta()
    {
        foreach (var undo in new[] { false, true })
        {
            var text = "en que momento del dia de manana puede pasar alguien por la oficina de la calle corrientes"[..88];
            var pc = new FakePc(FakeOpening, new FakeApp()).Write(text);
            if (undo) pc.Write("?");
            var send = pc.Keys.Send;
            var count = 0;
            pc.Keys.Send = keys =>
            {
                foreach (var k in keys)
                {
                    pc.MsPerKey = count++ < 10 ? 0.1 : count < 180 ? 0.45 : 1.5;
                    send([k]);
                }
                return keys.Length;
            };
            var got = pc.Press(undo ? VK_BACK : 0xBF, undo ? '\b' : '?').App.ToString();
            Equal(undo ? "¿" + text : text + "?", got, undo ? "no deshizo" : "no corrigió");
        }
    }

    // Un editor que inclina solo las comillas (CKEditor, tiptap): el Retroceso que viene después la endereza en vez de borrar una letra.
    sealed class FakeCurly(bool curls) : FakeApp
    {
        bool _fresh;
        public override void Type(char c)
        {
            _fresh = curls && c == '"';
            base.Type(!_fresh ? c : Cursor > 0 && Text[Cursor - 1] != ' ' ? '”' : '“');
        }
        public override void Back()
        {
            if (_fresh) Text[Cursor - 1] = '"'; else base.Back();
            _fresh = false;
        }
    }

    static void T_Falla7_comillas_que_se_inclinan()
    {
        static string Fix(string s, char key, Edge edge, int frozen) => key is ' ' or '?' or '\n' ? FakeAccents(FakeOpening(s, key, edge, frozen), key, edge, frozen) : s;   // como el motor: con la comilla, nada
        foreach (var (curls, text, want) in new[]
        {
            (true, "todo por \"mas\"? ", "todo por “mas”? "),
            (true, "dijo \"mas\"\n", "dijo “mas”\n"),
            (true, "dijo \"mas\"\b ", "dijo “mas\" "),                // el Retroceso de la persona tampoco la borró
            (true, "dijo \"mas\" y mas ", "dijo “más” y más "),       // con algo escrito después ya se puede
            (false, "todo por \"mas\"? ", "¿todo por \"más\"? "),     // un cuadro común no las toca
            (false, "dijo \"mas\"\b ", "dijo \"más "),
        })
        {
            var pc = new FakePc(Fix, new FakeCurly(curls));
            foreach (var c in text) if (c == '\n') pc.Press(VK_RETURN); else if (c == '\b') pc.Press(VK_BACK); else pc.Write(c.ToString());
            Equal(want, pc.App.ToString(), $"{curls}: {text}");
        }
        // Y si la tecla que sigue llega antes de que se vea lo que hizo ese Retroceso.
        var typing = new Typing(Fix) { NoArrows = true };
        foreach (var c in "dijo \"mas\"") typing.Char(c);
        typing.Shoot()!.Compare("dijo “mas”", true);
        typing.Backspace();
        Check(typing.Char(' ').Edit == null, "no se sabe qué borró");
    }

    // Un pedazo del texto de un campo, por posiciones. glued: como Firefox, no muestra dónde termina cada renglón, pero sabe dónde empieza. \v: Firefox corta ahí, y en pantalla es el mismo renglón.
    sealed class FakeRange(string text, int from, int to, bool glued = false) : Field.ITextRange
    {
        int _from = from, _to = to;
        public Field.ITextRange Clone() => new FakeRange(text, _from, _to, glued);
        public void _VtblGap1_5() { }
        public object? GetAttributeValue(int id) => null;
        public void _VtblGap2_2() { }
        public string? GetText(int max) => text[_from.._to] is var all && (glued ? all.Replace("\n", "").Replace("\v", "") : all) is var seen ? seen[..Math.Min(max, seen.Length)] : null;
        public void _VtblGap3_1() { }
        public int MoveEndpointByUnit(int endpoint, int unit, int count)
        {
            ref var end = ref endpoint == 0 ? ref _from : ref _to;
            var was = end;
            if (unit == 4) return end = end == 0 ? 0 : text.LastIndexOfAny(['\n', '\v'], Math.Max(0, end - 2)) + 1;   // al principio del renglón
            end = Math.Clamp(end + count, 0, text.Length);
            return end - was;
        }
        public void MoveEndpointByRange(int endpoint, Field.ITextRange range, int rangeEndpoint)
        {
            var other = (FakeRange)range;
            (endpoint == 0 ? ref _from : ref _to) = rangeEndpoint == 0 ? other._from : other._to;
        }
    }

    // Un campo sin valor que coincida: contesta con lo que hay antes del cursor y con lo elegido. caret: si dice dónde está el cursor.
    sealed class FakeChosenField(string before, string chosen, string after = "", bool caret = true, bool glued = false) : Field.IElement, Field.ITextPattern, Field.ITextRanges
    {
        public void _VtblGap1_7() { }
        public void _VtblGap2_1() { }
        public void _VtblGap3_2() { }
        public void _VtblGap1_2() { }
        public int GetCurrentPropertyValue(int id, out Field.Variant value) { value = default; return 1; }
        public object? GetCurrentPropertyValueEx(int id, bool ignoreDefault) => null;
        public object? GetCachedPropertyValueEx(int id, bool ignoreDefault) => null;
        public object? GetCurrentPattern(int id) => this;
        public Field.ITextRanges? GetSelection() => this;
        public int Length() => caret ? 1 : 0;
        public Field.ITextRange GetElement(int index) => new FakeRange(before + chosen + after, before.Length, before.Length + chosen.Length, glued);
    }

    // opcion|es, con "es" elegido porque lo completó la página: un Retroceso borra eso y no la última letra.
    static void T_Falla7_completado_y_elegido()
    {
        bool Known(int type, string id, string chosen, bool seen = false)
        {
            var shot = new Shot("la ") { Open = 6 }.Next(new("la opcion"), 3);
            if (seen) shot.Compare("la opcion", false, 6);
            Field.Matches(new FakeChosenField("la opcion", chosen), new(type, "", id, "Chrome", false) { ValueReadOnly = false }, shot, 9, 6);
            return shot.Known(true);
        }
        Equal(true, Known(Element.Edit, "", ""), "sin nada elegido");
        Equal(false, Known(Element.Edit, "", "es"), "completado");
        Equal(false, Known(Element.Edit, "", "es", true), "completado después de haberlo visto");
        // Acá Keyboard suelta antes lo completado.
        Equal(true, Known(Element.Edit, "waffle-rich-text-editor", "es"), "una celda");
        // MS: 2026-12-24: en Excel se anota, y con Enter o Tab no se corrige lo que se está aceptando.
        foreach (var (chosen, alone) in new[] { ("", true), ("es", false) })
        {
            var shot = new Shot("la ") { Open = 6, Whole = true }.Next(new("la opcion"), 3);
            Field.Matches(new FakeChosenField("la opcion", chosen), new(Element.Edit, "EXCEL6", "", "Win32", null), shot, 9);
            Equal((true, alone), (shot.Ready(false), shot.Allows(false)), $"Excel con [{chosen}] elegido");
        }
    }

    // CKEditor (Teams) olvida la negrita si el renglón queda vacío: con formato, la primera letra no se borra (ni se le pone un ¿ adelante) y el resto se corrige.
    static void T_Falla7_renglon_con_formato()
    {
        foreach (var (styled, want) in new[] { (true, "cómo va más? más y más\nmás y más "), (false, "¿cómo va más? más y más\nmás y más ") })
        {
            var pc = new FakePc((s, key, edge, frozen) => FakeAccents(FakeOpening(s, key, edge, frozen), key, edge, frozen), new FakeApp());
            var see = pc.Keys.See;
            pc.Keys.See = shot => { shot.Styled = styled; see(shot); };
            foreach (var c in "como va mas? mas y mas\nmas y mas ") if (c == '\n') pc.Press(VK_RETURN); else pc.Write(c.ToString());
            Equal(want, pc.App.ToString(), styled ? "con formato" : "sin formato");
        }
    }

    // La barra de fórmulas de Google Sheets es otro elemento, con la clase de la celda y sin su id: se sigue escribiendo una fórmula que ya estaba.
    static void T_Falla7_barra_de_formulas()
    {
        var bar = El(Element.ComboBox, "cell-input", "", "Chrome") with { ValueReadOnly = false, Writes = true };
        var spot = Field.Place(1, new("chrome.exe", "Chrome", false), Why.On, Edge.Unknown, bar);
        var pc = new FakePc(TheEngine.Value.Fix, new FakeApp().Put("=b2*c2"));
        pc.Keys.Now = () => spot;
        Equal("=b2*c2*numero + codigo + 1", pc.Write("*numero + codigo + 1").App.ToString(), "la fórmula");
        Check(Field.Reopened(bar, Edge.Unknown, null), "ya tenía algo");
    }

    // Google Sheets tarda en vaciar la celda después de Tab: lo que todavía se ve es de la de antes.
    static async Task T_Falla7_tab_y_la_celda_tarda()
    {
        var full = 0;
        using var field = new Field(() => Falla4_Celda(Volatile.Read(ref full) == 1 ? Edge.Unknown : Edge.Start));
        var app = new FakeApp();
        var pc = await Falla4_Pc(field, app, FakeAccents, "chrome.exe");
        pc.Write("u");
        Volatile.Write(ref full, 1);
        await Task.Delay(100);
        pc.Write("no");
        pc.Press(VK_TAB);
        await Task.Delay(65);
        Volatile.Write(ref full, 0);
        await Task.Delay(100);
        pc.Write("a");
        Volatile.Write(ref full, 1);
        await Task.Delay(100);
        pc.Write(" mas b ");
        Check(app.ToString().EndsWith("a más b "), app.ToString());
    }
}
