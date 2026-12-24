using System.Text;
using static Corrector.Keyboard;

namespace Corrector;

// Teclas, clics, pausas, deshacer, un script de tildes de AutoHotkey y programas que cambian palabras solos, todo mezclado: 100.000 veces sin perder, repetir ni desordenar una letra.
static unsafe partial class SelfTest
{
    static int _mixEdits, _mixUndos, _mixSkips, _mixFar;

    static void T_Azar_todo_mezclado()
    {
        _mixEdits = _mixUndos = _mixSkips = _mixFar = 0;
        Parallel.For(0, 100_000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (i, all) =>
        {
            try { MixRandom(RandomSeed + i); }
            catch (Exception e) { all.Stop(); throw new InvalidOperationException($"semilla {RandomSeed + i}: {e.Message}"); }
        });
        Check(_mixEdits > 50_000 && _mixUndos > 5_000 && _mixSkips > 5_000 && _mixFar > 3_000, $"poco: {_mixEdits} correcciones, {_mixUndos} deshechas, {_mixSkips} salteando, {_mixFar} palabras de antes");
    }

    // Un motor raro que cumple el contrato: al cerrar palabra toca esa y la anterior; al cerrar frase, toda la frase; nunca lo congelado ni la primera a medias.
    static string MixEngine(string text, char key, Edge edge, int frozen, int salt)
    {
        var keep = frozen;
        if (keep > 0 ? char.IsLetterOrDigit(text[keep - 1]) : edge == Edge.Unknown) while (keep < text.Length && char.IsLetterOrDigit(text[keep])) keep++;
        var close = text.LastIndexOfAny(['.', '?', '!', '\n']) + 1;
        var from = Math.Max(keep, close);
        var ends = key is '.' or '?' or '!' or '\n';
        if (!ends)
        {
            var at = text.Length;
            for (var words = 0; words < 2; words++)
            {
                while (at > from && !char.IsLetterOrDigit(text[at - 1])) at--;
                while (at > from && char.IsLetterOrDigit(text[at - 1])) at--;
            }
            from = Math.Max(from, at);
        }
        if (from >= text.Length) return text;
        var b = new StringBuilder(text, 0, from, text.Length + 60);
        var tail = text[from..];
        if (ends && key != '\n' && (salt & 1) == 0 && !tail.Contains('¿'))
        {
            var lead = tail.Length - tail.TrimStart(' ').Length;
            tail = tail.Insert(lead, "¿");
        }
        for (var i = 0; i < tail.Length;)
        {
            if (!char.IsLetterOrDigit(tail[i])) { if (!(tail[i] == ' ' && i > 0 && tail[i - 1] == ' ' && (salt & 2) == 0)) b.Append(tail[i]); i++; continue; }
            var end = i;
            while (end < tail.Length && char.IsLetterOrDigit(tail[end])) end++;
            var word = tail[i..end];
            b.Append((word, (salt >> 2) % 3) switch
            {
                ("mas", _) => "más", ("como", 0) => "cómo", ("como", 1) => "Cómo", ("nose", _) => "no sé", ("xq", 0) => "por qué", ("xq", _) => "porque",
                ("ola", 0) => "hola", ("haber", _) => "a ver", ("tbn", 1) => "también", ("aa", 2) => "a", ("a", 1) => "ha", _ => word,
            });
            i = end;
        }
        return b.ToString();
    }

    static readonly string[] MixWords = ["mas", "como", "nose", "xq", "ola", "haber", "tbn", "aa", "a", "va", "si", "todo por la oficina", "mas mas", "esta semana en la casa"];

    static void MixRandom(int seed)
    {
        var r = new Random(seed);
        var salt = r.Next(64);
        string? asked = null;
        List<string> answers = [];
        var sheet = r.Next(6) == 0;
        var word = !sheet && r.Next(4) == 0;    // el programa también cambia palabras por su cuenta
        var w = new FakeWindows((s, key, e, f) => { asked = s; var to = MixEngine(s, key, e, f, salt); answers.Add(to); return to; })
        {
            Ahk = r.Next(2) == 0, AhkFirst = r.Next(2) == 0, AhkDuring = r.Next(2) == 0, Notepad = !sheet && !word && r.Next(5) == 0, Wrap = r.Next(3, 40),
        };
        w.Spot = new(1, "x.exe", "X", Why.On, (Edge)r.Next(3), sheet, sheet || r.Next(3) == 0) { Limited = r.Next(3) == 0, Sheet = sheet };
        if (r.Next(3) == 0) { w.Field.Text.Append(new[] { "ya habia algo mas ", "mas", "bien. ", "mas mas " }[r.Next(4)]); w.Field.Cursor = w.Field.Text.Length; }
        // La foto se compara cuando quiere: enseguida, tarde, dos veces, o nunca; siempre contra lo que haya en ese momento.
        Shot? shot = null;
        w.Keys.See = s => shot = s;
        w.Keys.Check = (s, _) => { if (r.Next(3) > 0) s.Compare(w.Field.Before, false, 0); return !w.Spot.Limited || s.Known(true); };
        long pointer = 0;
        w.Keys.Pointer = () => pointer;
        var real = w.Keys.Send;
        w.Keys.Send = keys =>
        {
            var skip = false;
            foreach (var k in keys) skip |= k.ExtraInfo == Mark && k.Vk == VK_LEFT;
            if (skip) Interlocked.Increment(ref _mixSkips);
            return real(keys);
        };
        string? typed = null;      // cómo tiene que quedar si se deshace ahora
        var history = new StringBuilder();
        try
        {
            for (int step = 0, steps = r.Next(4, 16); step < steps; step++)
            {
                switch (r.Next(24))
                {
                    case < 9: foreach (var c in MixWords[r.Next(MixWords.Length)]) Press(c, () => w.Write(c.ToString())); if (r.Next(2) == 0) Press(' ', () => w.Tap(' ')); break;
                    case < 13: Press(' ', () => w.Tap(' ')); break;
                    case 13: Press('?', () => w.Tap(FakeWindows.Question, r.Next(2) == 0 ? VK_LSHIFT : VK_RSHIFT)); break;
                    case 14: { var c = ",.;:"[r.Next(4)]; Press(c, () => { if (c is ',' or '.') w.Write(c.ToString()); else w.Packet(c); }); break; }
                    case 15: { var c = "!()-\"/@"[r.Next(7)]; Press(c, () => w.Packet(c)); break; }
                    case 16: Press('\n', () => w.Tap(VK_RETURN, r.Next(2) == 0 ? VK_LSHIFT : 0)); break;
                    case 17 when w.Ahk: Press('é', () => w.Accent('e')); break;
                    case 18:
                        history.Append("{clic}");
                        w.Field.Cursor = r.Next(w.Field.Text.Length + 1);
                        if (r.Next(3) == 0) pointer++;             // el gancho del mouse no lo vio, pero el puntero está en otro lado
                        else w.Keys.Mouse(WM_LBUTTONDOWN);
                        typed = null;
                        break;
                    case 19:
                        history.Append("{flecha}");
                        w.Tap(r.Next(2) == 0 ? VK_LEFT : VK_RIGHT);
                        typed = null;
                        break;
                    case 20: history.Append("{F2}"); w.Tap(VK_F2); if (r.Next(2) == 0) w.Spot = w.Spot with { Edge = Edge.Unknown }; typed = null; break;
                    case 21: history.Append("{pausa}"); w.Paused = !w.Paused; break;
                    default: for (var n = r.Next(1, 4); n > 0; n--) Back(); break;
                }
                if (r.Next(3) == 0 && typed != null) Back();
            }
        }
        catch (Exception e) { throw new InvalidOperationException($"{history.ToString().Replace("\n", "{enter}")} · sal={salt} planilla={sheet} word={word} bloc={w.Notepad} ahk={w.Ahk}: {e.Message}"); }

        void Look()
        {
            if (shot == null || r.Next(3) == 0) return;
            shot.Compare(w.Field.Before, r.Next(2) == 0);
        }

        void Press(char c, Action act)
        {
            history.Append(c);
            string before = w.Field.Before, after = w.Field.After;
            answers.Clear();
            var count = w.Sent.Count + w.Edits;
            act();
            var got = w.Field.Before;
            typed = null;
            if (w.Sent.Count + w.Edits == count) Equal(before + c, got, "sin corregir");
            else
            {
                Check(!w.Paused, "mandó en pausa");
                Interlocked.Increment(ref _mixEdits);
                typed = before + c;
                if (!word) Check(answers.Any(a => before.EndsWith(asked!) && got == before[..^asked!.Length] + a + c), $"antes [{before}] quedó [{got}] y el motor dijo [{string.Join("|", answers)}]");
                else Check(answers.Any(a => MixSuffix(before, asked!, a, got, c)), $"antes [{before}] recuerdo [{asked}] quedó [{got}] y el motor dijo [{string.Join("|", answers)}]");
                if (asked!.LastIndexOf(' ') is > 0 and var last && !got.EndsWith(asked[..last] + got[^1..]) && !got.Contains(asked[..last])) Interlocked.Increment(ref _mixFar);
            }
            Equal(after, w.Field.After, "lo que está después del cursor");
            if (!w.Paused && !word) Check(w.Field.Before.EndsWith(w.Typing.Text, StringComparison.Ordinal), $"campo [{w.Field.Before}] recuerdo [{w.Typing.Text}]");
            Check(!w.Down.Any(d => d), "quedó una tecla apretada");
            if (word && c is ' ' or ',' or '?')
                foreach (var (from, to) in new[] { ("ola", "hola"), ("aa", "a"), ("va", "vaa"), ("si", "is") })
                {
                    var end = w.Field.Cursor - 1;
                    if (end < from.Length || w.Field.Text.ToString(end - from.Length, from.Length) != from || (end > from.Length && char.IsLetterOrDigit(w.Field.Text[end - from.Length - 1]))) continue;
                    w.Field.Text.Remove(end - from.Length, from.Length).Insert(end - from.Length, to);
                    w.Field.Cursor += to.Length - from.Length;
                    typed = null;
                    break;
                }
            Look();
        }

        void Back()
        {
            history.Append('<');
            string before = w.Field.Before, after = w.Field.After;
            var count = w.Sent.Count + w.Edits;
            w.Tap(VK_BACK);
            if (w.Sent.Count + w.Edits > count) { Interlocked.Increment(ref _mixUndos); if (typed != null || !word) Equal(typed!, w.Field.Before, "deshacer"); }
            else Equal(before.Length > 0 ? before[..^1] : "", w.Field.Before, "Retroceso");
            Equal(after, w.Field.After, "lo que está después del cursor al deshacer");
            typed = null;
            Check(!w.Down.Any(d => d), "quedó una tecla apretada");
            Look();
        }
    }

    // Editores que inclinan las comillas: tiptap, cada una según lo que hay antes; CKEditor, las dos al cerrar. El Retroceso que sigue lo deshace y no borra nada.
    // how: 0, no las toca; 1, CKEditor; 2, tiptap.
    sealed class FakeQuotes(int how) : FakeApp
    {
        string? _was;
        public int Emptied;   // veces que un renglón quedó vacío

        public FakeQuotes Copy()
        {
            var copy = new FakeQuotes(how) { _was = _was };
            copy.Put(ToString()!);
            return copy;
        }

        public override void Type(char c)
        {
            _was = null;
            base.Type(c);
            if (how == 0 || c is not ('"' or '\'')) return;
            var (open, close) = c == '"' ? ('“', '”') : ('‘', '’');
            var s = Text.ToString();
            if (how == 2) Text[^1] = s.Length == 1 || " \n\"'“‘".Contains(s[^2]) ? open : close;
            else
            {
                var line = s.LastIndexOf('\n') + 1;
                var at = s.AsSpan(line..^1).LastIndexOf(c);
                if (at < 0 || (at > 0 && !char.IsWhiteSpace(s[line + at - 1]))) return;
                (Text[line + at], Text[^1]) = (open, close);
            }
            _was = s;
        }

        public override void Back()
        {
            var had = Text.Length > 0 && Text[^1] != '\n';
            if (_was != null) Text.Clear().Append(_was); else base.Back();
            _was = null;
            if (had && (Text.Length == 0 || Text[^1] == '\n')) Emptied++;
        }
    }

    static void T_Azar_comillas()
    {
        int edits = 0, undos = 0;
        int[] found = [77091379, 555166601, 123533428, 20332760];   // las que fallaron alguna vez
        string[] pieces = ["mas ", "\"mas\"", "'mas'", "como ", "don't ", "\"", "'", "s", "\b", "\b\b", "\b\"", "\b\b\b", " ", "?", "\"mas\"? ", "como podes\n", "mas \b", "dijo \"mas\" y ", "\"\b", "mas\" ", "."];
        Parallel.For(0, 100_000 + found.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var seed = i < found.Length ? found[i] : RandomSeed + i;
            var r = new Random(seed);
            bool limited = r.Next(2) == 0, styled = r.Next(4) == 0, shift = false;
            var app = new FakeQuotes(r.Next(3));
            var edge = Edge.Unknown;
            // Como el motor: con una comilla no cambia nada, y una comilla sola no la toca.
            var pc = new FakePc((s, key, e, f) =>
            {
                edge = e;
                return s.Trim('"', '\'', ' ') != "" && key is ' ' or '?' or '.' or '\n' ? FakeAccents(FakeOpening(s, key, e, f), key, e, f) : s;
            }, app);
            var spot = new Spot(1, "chrome.exe", "Chrome", Why.On, (Edge)r.Next(3), false, true) { Limited = limited };
            var shown = new List<string> { "" };
            var seen = 0;   // hasta dónde lo vio el hilo del campo: como mucho tres teclas atrás, y nunca retrocede
            Shot? shot = null;
            void Look(Shot s, bool late)
            {
                var text = shown[seen = r.Next(Math.Max(seen, shown.Count - 4), shown.Count)];
                if ((s.Line || s.First) && !s.Known(true)) s.Styled = styled;   // igual que Field
                s.Compare(text, late && text == app.ToString(), s.Open);
            }
            var down = pc.Keys.Down;
            (pc.Keys.Now, pc.Keys.See, pc.Keys.Down) = (() => spot, s => shot = s, vk => down(vk) || (shift && vk == VK_SHIFT));
            pc.Keys.Check = (s, _) => { if (r.Next(3) > 0) Look(s, false); return !limited || s.Known(true); };
            var typed = "";
            for (var n = r.Next(3, 14); n > 0; n--)
                foreach (var c in pieces[r.Next(pieces.Length)])
                {
                    typed += c == '\b' ? '<' : c;
                    var before = app.ToString()!;
                    var emptied = app.Emptied;
                    var alone = app.Copy();   // el mismo editor sin el corrector
                    if (c == '\b') alone.Back(); else alone.Type(c);
                    shift = c == '\n' && r.Next(3) > 0;
                    pc.Write(c.ToString());
                    shift = false;
                    string now = app.ToString()!, want = alone.ToString()!;
                    shown.Add(now);
                    var where = $"semilla {seed}, máximo={limited}, formato={styled}, [{typed}]: de [{before}] a [{now}], y solo [{want}]";
                    if (now != want) Interlocked.Increment(ref edits);
                    if (c == '\b' && now != want && Plain(now) == Plain(before)) Interlocked.Increment(ref undos);
                    else Check(Plain(now) == Plain(want), where);
                    Check(!(styled && limited && c != '\b' && (edge == Edge.Start || before.EndsWith('\n'))) || app.Emptied == emptied, "dejó vacío un renglón con formato: " + where);
                    if (r.Next(2) == 0 && shot != null) Look(shot, true);
                }
        });
        Check(edits > 100_000 && undos > 10_000, $"poco: {edits} correcciones, {undos} deshechas");

        static string Plain(string s) => s.ToLowerInvariant().Replace("¿", "").Replace('á', 'a').Replace('é', 'e').Replace('í', 'i').Replace('ó', 'o').Replace('“', '"').Replace('”', '"').Replace('‘', '\'').Replace('’', '\'');
    }

    // El campo ya no dice lo mismo que el recuerdo. Lo que cambió tiene que ser el mismo cambio que pidió el motor, sobre las mismas letras.
    static bool MixSuffix(string before, string asked, string answer, string got, char key)
    {
        var start = asked.AsSpan().CommonPrefixLength(answer);
        var rest = asked[start..];
        return before.EndsWith(rest, StringComparison.Ordinal) && got == before[..^rest.Length] + answer[start..] + key;
    }
}
