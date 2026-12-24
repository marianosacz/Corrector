using System.IO;
using System.Text;
using static Corrector.Lexicon;

namespace Corrector;

// Qué hay antes de la primera letra que se recuerda.
enum Edge
{
    Start,      // el principio del campo, de un mensaje o de un renglón: la primera palabra lleva mayúscula
    Boundary,   // un espacio o un signo, pero no se sabe qué hay antes: se corrige, sin mayúscula ni ¿
    Unknown,    // puede ser la mitad de una palabra: la primera no se toca
}

// text: lo escrito hasta el cursor, sin la tecla. key: la tecla (' ', '.', '?', '\n' = Enter, '\t').
// frozen: hasta esa posición la persona ya deshizo algo y no se cambia nada.
// Devuelve cómo tiene que quedar el texto antes de la tecla, o el mismo si no hay nada que corregir.
delegate string Fix(string text, char key, Edge edge, int frozen);

// Lo que la persona eligió en Ajustes. Inmutable: al cambiar algo se arma otro.
sealed record Options
{
    public bool Capitals { get; init; } = true;
    public bool Accents { get; init; } = true;
    public bool Spaces { get; init; } = true;
    public bool Marks { get; init; } = true;   // ¿ ¡
    public bool Typos { get; init; } = true;
    public IReadOnlySet<string> Words { get; init; } = new HashSet<string>();                     // mis palabras, en minúscula
    public IReadOnlySet<(string From, string To)> Never { get; init; } = new HashSet<(string, string)>();   // deshechas tres veces
}

// Corrige solo lo seguro. Cada regla se midió en oraciones apartadas (datos/README.md); ante la duda, no toca.
sealed class Engine
{
    const int MaxText = 1000, MaxTokens = MaxText + 8, MaxWord = 40;
    const double OpenSure = 0.55;   // seguridad para poner el ¿ o el ¡ en un lugar

    volatile Options _options = new();
    public Options Options { get => _options; set => _options = value; }
    readonly Lexicon _lex;
    [ThreadStatic] static Work? _work;

    Engine(Lexicon lex) => _lex = lex;

    public static Engine Load()
    {
        using var data = typeof(Engine).Assembly.GetManifestResourceStream("es.bin") ?? throw new FileNotFoundException("es.bin");
        var engine = new Engine(new Lexicon(data));
        // MS: 2026-12-23: la primera corrección tarda unos 20 ms porque .NET compila el código. Se paga acá y no con una tecla.
        engine.Fix("hola , la opcion de  windows no fucniona, venis", '?', Edge.Start, 0);
        return engine;
    }

    // Los signos van con el mismo carácter que en datos/corpus.mjs. Fixed: números, rutas, siglas y código, que no se tocan.
    enum Part : byte { Word, Fixed, End = (byte)'.', Ask = (byte)'?', Shout = (byte)'!', Comma = (byte)',', Other = (byte)':', OpenAsk = (byte)'<', OpenShout = (byte)'>' }

    struct Token
    {
        public Part Part;
        public int At, Length, Hash, Tail;   // Hash y Tail: la palabra y sus tres últimas letras, sin tildes
        public bool Capital, Upper;
        public sbyte Side;   // 1: solo es de acá; -1: solo es de afuera
        public Kind Kind;
        public readonly int EndAt => At + Length;
        public readonly bool Core => Part <= Part.Fixed;
        public readonly bool Closes => Part is Part.End or Part.Ask or Part.Shout;
    }

    // Lo que Fix necesita para trabajar, una vez por hilo: así casi no pide memoria.
    sealed class Work
    {
        public readonly Token[] Tokens = new Token[MaxTokens];
        public bool First;   // la frase es lo primero que se recuerda
        public bool Pending, Settled;   // queda algo que depende de cómo salga el resto; el resto ya no cambia
        public int Count, Native, Foreign;   // cuántas palabras son solo de acá y cuántas solo de afuera
        public readonly int[] Places = new int[MaxTokens];
        public readonly double[] Scores = new double[MaxTokens];
        public readonly StringBuilder Out = new(MaxText);
    }

    // Lo que no cambia mientras se resuelve una tecla.
    readonly record struct Job(char Key, Edge Edge, int Frozen, int From, Options Options)
    {
        public bool Enter => Key is '\n' or '\t';
    }

    internal static bool Loud;   // en las pruebas, que una falla de adentro se vea

    public string Fix(string text, char key, Edge edge, int frozen)
    {
        try { return Run(text, key, edge, Math.Max(0, frozen)); }
        catch (Exception) when (!Loud) { return text; }   // lo llama el gancho del teclado: antes que fallar, no corregir
    }

    string Run(string text, char key, Edge edge, int frozen)
    {
        // MS: 2026-12-23: con los demás signos no se hace nada todavía, porque "mision:" o "mision/" pueden seguir. Se mira al llegar el espacio.
        if (key is not (' ' or '\n' or '\t' or '.' or '?' or '!') || text.Length is 0 or > MaxText || frozen >= text.Length) return text;
        if (key == ' ' && char.IsWhiteSpace(text[^1])) return text;
        if (key is '?' or '!' && text[^1] is '?' or '!' or '¿' or '¡') return text;
        if (key is '?' or '!' && text[^1] == ' ') return text;   // "a != b", "termina en ?id=5" o "hola !": se decide con la tecla siguiente
        if (key is '\n' or '\t' && edge == Edge.Start && !text.AsSpan().Trim().ContainsAny(" \n\t")) return text;   // un usuario, un archivo, una celda

        if (LooksLikeCode(text.AsSpan(SentenceStart(text)))) return text;

        var work = _work ??= new Work();
        Split(text, work);
        if (work.Count == 0) return text;
        // Con un espacio se tocan la última palabra y la anterior; si se cerró la frase, toda.
        int from = SentenceStart(text);
        if (key == ' ' && !EndsSentence(text))
        {
            int i = work.Count - 1, cores = 0;
            for (; i > 0; i--) if (work.Tokens[i].Core && ++cores == 2) break;
            if (cores == 2 && i > 0 && (Slow.Contains(At(work, i - 1)) || At(work, i - 1) == Hash("y") && (At(work, i) == Hash("ase") || At(work, i) == Hash("ano")))) i--;   // MS: 2026-12-24: "nose la puedo pasar", "ay que ir" e "y ase fue" se saben recién con la tercera
            if (cores >= 2) from = work.Tokens[i].At;
        }
        var job = new Job(key, edge, frozen, from, _options);
        work.Settled = work.Pending = false;
        for (int round = 0; round < 24; round++)   // un cambio puede aclarar lo de al lado: se repite hasta que no quede nada
        {
            if (round > 0) Split(text, work);
            // MS: 2026-12-24: el ¿ se pone con las palabras ya corregidas: en "el build fallo te sirve?" falta saber que "falló" es un verbo.
            var next = Spaces(text, job, work) ?? Words(text, job, work);
            if (next == null && work.Pending && !work.Settled) { work.Settled = true; continue; }   // lo demás ya no cambia: ahora sí, lo que dependía del resto
            next ??= Open(text, job, work);
            if (next == null) break;
            text = next;
        }
        return text;
    }

    // ---- Partir el texto ----

    // "select nombre, direccion from..." o "if (numero != 0)".
    static bool LooksLikeCode(ReadOnlySpan<char> text)
    {
        foreach (var sign in (ReadOnlySpan<string>)[" = ", "==", "=>", "!=", "&&", "||", "()", "{", "}"]) if (text.Contains(sign, StringComparison.Ordinal)) return true;
        text = text.TrimStart();
        int end = text.IndexOfAny(" (");
        if (end < 0) end = text.Length;
        if (end is < 2 or > 8) return false;
        Span<char> first = stackalloc char[end];
        text[..end].ToLowerInvariant(first);
        return Code.Contains(first);
    }
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Code = new HashSet<string>("select insert delete alter exec declare const let var function return public private using if else for while foreach switch def sudo sed echo cd mkdir grep curl ssh chmod chown cat ls rm touch".Split(' ')).GetAlternateLookup<ReadOnlySpan<char>>();

    static bool EndsSentence(ReadOnlySpan<char> text) => text.TrimEnd().TrimEnd("\"”»)") is [.., '.' or '?' or '!' or '…'] and var all && !Named(all, all.Length);

    // MS: 2026-12-23: "apretá ? para ver la ayuda", "el operador ?? devuelve", "#REF! en la planilla", "Yahoo! es": el signo es parte de lo que se nombra, no el final de la frase.
    // end: hasta dónde mirar, con el signo o sin él.
    static bool Named(ReadOnlySpan<char> text, int end)
    {
        while (end > 0 && text[end - 1] is '?' or '!') end--;
        bool loose = end > 0 && text[end - 1] == ' ';
        text = text[..end].TrimEnd(' ');
        text = text[(text.LastIndexOfAny(" \n\t") + 1)..].TrimStart("¿¡(\"");
        if (!loose) return text.Equals("yahoo", StringComparison.OrdinalIgnoreCase) || text is ['#', ..] && text.ContainsAnyInRange('A', 'Z') && !text.ContainsAnyInRange('a', 'z');
        return text.Length < 2 || Naming.Contains(Bare(text));
    }
    static readonly HashSet<int> Naming = [.. "el la los las un una unos unas en de del con por para a al signo signos simbolo simbolos operador operadores tecla teclas caracter comodin apreta presiona pulsa tipea".Split(' ').Select(w => Hash(w))];

    static int Bare(ReadOnlySpan<char> w)
    {
        if (w.Length > MaxWord) return 0;
        Span<char> bare = stackalloc char[w.Length];
        for (int i = 0; i < w.Length; i++) bare[i] = Spanish.Strip(char.ToLowerInvariant(w[i]));
        return Hash(bare);
    }

    // Dónde empieza la frase que se está escribiendo. Un punto recién escrito todavía es de esta frase.
    static int SentenceStart(ReadOnlySpan<char> text)
    {
        int end = text.TrimEnd().TrimEnd(".?!…\"”») ").Length;
        for (int i = end - 1; i >= 0; i--)
        {
            if (text[i] == '\n') return i + 1;
            if (text[i] is '.' or '?' or '!' or '…' && char.IsWhiteSpace(text[i + 1]) && !(text[i] == '.' ? Abbreviated(text, i) : Named(text, i + 1))) return i + 1;
        }
        return 0;
    }

    void Split(string text, Work work)
    {
        work.Count = work.Native = work.Foreign = 0;
        var tokens = work.Tokens;
        int at = SentenceStart(text), ticks = 0;
        work.First = at == 0;
        Part close = 0, open = 0;   // los signos vistos desde la última palabra

        void Sign(Part part) { if (part != 0) { var c = part == Part.OpenAsk ? '¿' : part == Part.OpenShout ? '¡' : (char)part; tokens[work.Count++] = new Token { Part = part, Hash = Hash([c]), Tail = Hash([c], '~') }; } }
        void Signs(ReadOnlySpan<char> run)
        {
            if (run.ContainsAny(".…?!")) close = run.Contains('?') ? Part.Ask : run.Contains('!') ? Part.Shout : Part.End;
            else if (close == 0 || close == Part.Other) foreach (var c in run) if (c == ',') close = Part.Comma; else if (c is not ('¿' or '¡') && close == 0) close = Part.Other;
            if (run.Contains('¿')) open = Part.OpenAsk; else if (run.Contains('¡')) open = Part.OpenShout;
        }

        while (true)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            if (at == text.Length) break;
            int stop = at; while (stop < text.Length && !char.IsWhiteSpace(text[stop])) stop++;
            var chunk = text.AsSpan(at, stop - at);
            bool code = ticks % 2 == 1; ticks += chunk.Count('`'); code |= ticks % 2 == 1 || chunk.Contains('`');
            int a = at, b = stop;
            while (a < b && "¿¡(\"«“'‘[".Contains(text[a])) a++;
            while (b > a && ",;:.?!…)\"»”'’]".Contains(text[b - 1])) b--;
            Signs(text.AsSpan(at, a - at));
            var core = text.AsSpan(a, b - a);
            if (!core.ContainsAnyExcept(Symbols)) Signs(core);
            else { Sign(close); Sign(open); close = open = 0; tokens[work.Count++] = Read(core, a, code, work); }
            if (!(stop - b == 1 && text[b] == '.' && stop < text.Length && Abbreviated(text, b) || stop > b && text[stop - 1] is '?' or '!' && Named(text, stop))) Signs(text.AsSpan(b, stop - b));
            at = stop;
        }
        Sign(close); Sign(open);
    }

    static readonly System.Buffers.SearchValues<char> Symbols = System.Buffers.SearchValues.Create("-–—*+=<>|/\\~^·•&%$#@_()[]{}:;,.?!…¿¡\"'«»“”‘’" + "`");

    Token Read(ReadOnlySpan<char> core, int at, bool code, Work work)
    {
        var token = new Token { Part = Part.Fixed, At = at, Length = core.Length, Hash = Hash("_"), Tail = Hash("_", '~') };
        if (!core.ContainsAnyExcept("0123456789.,:")) { token.Hash = Hash("#"); token.Tail = Hash("#", '~'); return token; }
        if (core.Length > MaxWord) return token;
        int upper = 0;
        Span<char> lower = stackalloc char[core.Length], bare = stackalloc char[core.Length];
        for (int i = 0; i < core.Length; i++)
        {
            char c = core[i], l = char.ToLowerInvariant(c);
            if (l is not (>= 'a' and <= 'z' or 'á' or 'é' or 'í' or 'ó' or 'ú' or 'ü' or 'ñ')) return token;
            if (l != c) upper++;
            lower[i] = l; bare[i] = Spanish.Strip(l);
        }
        // MS: 2026-12-23: "xq no vino?", "q haces?": para saber qué hay al lado, valen por lo que quieren decir.
        ReadOnlySpan<char> said = bare switch { "q" => "que", "xq" or "pq" or "porq" => "porque", "x" => "por", "dnd" => "donde", "cdo" => "cuando", "cmo" => "como", _ => bare };
        var kind = _lex.Look(lower);
        if ((kind & ~Kind.English) == 0 && Calm(bare) is { Length: > 1 } calm && calm.Length != bare.Length) { said = calm; kind = _lex.Look(said); }
        token.Hash = Hash(said); token.Tail = Hash(Tail(said), '~');
        if (code) return token;
        token.Capital = upper > 0 && core[0] != lower[0];
        token.Upper = upper > 1 && upper == core.Length;
        if (upper == 0 || upper == 1 && token.Capital || token.Upper) token.Part = Part.Word;
        token.Kind = kind;
        // MS: 2026-12-23: los nombres no dicen en qué idioma está la frase: "seba y checho" o "españa y mexico" no son inglés.
        if ((kind & (Kind.Spanish | Kind.English | Kind.Bare | Kind.Name)) == Kind.English) { work.Foreign++; token.Side = -1; }
        else if ((kind & Kind.English) == 0 && (kind & ~Kind.Name) != 0) { work.Native++; token.Side = 1; }
        return token;
    }

    // MS: 2026-12-24: "holaaa" vale por "hola" y "jajaj" por "ja": se deja así, pero se sabe qué es.
    static ReadOnlySpan<char> Calm(Span<char> w)
    {
        if (w.Contains('j') && (!w.ContainsAnyExcept("ja") || !w.ContainsAnyExcept("je") || !w.ContainsAnyExcept("ji") || !w.ContainsAnyExcept("js"))) return "ja";
        int n = 0;
        for (int i = 0, run; i < w.Length; i += run)
        {
            for (run = 1; i + run < w.Length && w[i + run] == w[i]; run++) { }
            char c = w[i];
            for (int k = run > 2 ? 1 : run; k > 0; k--) w[n++] = c;
        }
        return w[..n];
    }

    // Como tail() en datos/comun.mjs: "ejecutandose" termina como cualquier gerundio.
    static ReadOnlySpan<char> Tail(ReadOnlySpan<char> w)
    {
        foreach (var p in (ReadOnlySpan<string>)["me", "te", "se", "nos", "la", "le", "lo", "las", "les", "los"])
            if (w.EndsWith(p) && w[..^p.Length] is [.., 'a' or 'e', 'n', 'd', 'o']) return "ndo";
        return w[Math.Max(0, w.Length - 3)..];
    }

    // ---- Espacios ----

    static string? Spaces(string text, in Job job, Work work)
    {
        if (!job.Options.Spaces) return null;
        int floor = Math.Max(job.From, job.Frozen);
        for (int a = Math.Max(floor, 1); a < text.Length; a++)
        {
            if (text[a] is ',' or '?' or '!' && MissingSpace(text, a, work)) return text.Insert(a + 1, " ");
            if (text[a] != ' ' || text[a - 1] == ' ') continue;
            int b = a; while (b < text.Length && text[b] == ' ') b++;
            if (b == text.Length || b - a > 2) { a = b - 1; continue; }   // tres o más son a propósito
            char left = text[a - 1], right = text[b];
            int stop = b; while (stop < text.Length && !char.IsWhiteSpace(text[stop])) stop++;
            var chunk = text.AsSpan(b, stop - b);
            // Un punto solo puede ser el principio de ".json" o de "...", y "git add ." también termina en uno.
            bool alone = chunk is "." && stop == text.Length && job.Key != '.' || !chunk.ContainsAnyExcept("?!");
            var before = Before(a, work);
            bool named = Naming.Contains(before.Hash) || chunk is "," && before.Hash == Is || chunk is "." && before.Side < 0;   // "la tecla . del teclado", "el separador es ,", "usá git add ."
            if (Closing(left) && !named && right == ',' && chunk.Length > 2 && char.IsLetter(chunk[1])) return text.Remove(a, b - a).Insert(a + 1, " ");   // MS: 2026-12-24: "listo ,gracias"
            if (Closing(left) && !named && (chunk is "," || alone && (work.Native > work.Foreign || left == '"'))) return text.Remove(a, b - a);
            if (b - a == 2 && (Closing(left) || ",;:.?!".Contains(left)) && (char.IsLetterOrDigit(right) || "¿¡(\"«".Contains(right))) return text.Remove(a, 1);
        }
        return null;
    }

    static readonly int Is = Hash("es");
    static readonly HashSet<int> Joining = [.. "pero y que porque aunque asi como cuando entonces sino".Split(' ').Select(w => Hash(w))];   // MS: 2026-12-23: con una de estas no es una lista: "es fácil,pero", "las pruebas,y"
    static readonly HashSet<int> Listing = [.. "es son campos columnas valores por formato parametros".Split(' ').Select(w => Hash(w))];

    // La última palabra que termina antes de ese lugar.
    static Token Before(int at, Work work)
    {
        int k = work.Count - 1;
        while (k >= 0 && !(work.Tokens[k].Core && work.Tokens[k].EndAt <= at)) k--;
        return k < 0 ? default : work.Tokens[k];
    }

    static bool Closing(char c) => char.IsLetterOrDigit(c) || c is '"' or ')' or '»' or '”';

    // "hola,como": una sola coma y una palabra a cada lado. "nombre,apellido,edad", "el encabezado es fecha,importe" o "separá con coma: nombre,apellido" son listas y "1,5" un número.
    static bool MissingSpace(string text, int comma, Work work)
    {
        int left = comma, b = comma + 1;
        if (text[comma] != ',') while (left > 0 && text[left - 1] is '?' or '!') left--;   // MS: 2026-12-24: "hola!!como estas?"
        int a = left;
        while (a > 0 && char.IsLetter(text[a - 1])) a--;
        while (b < text.Length && char.IsLetter(text[b])) b++;
        if (comma > 1 && char.IsLetterOrDigit(text[comma - 1]) && char.IsLetterOrDigit(text[comma - 2]) && (b == text.Length || text[b] == ' ') && Joining.Contains(Bare(text.AsSpan(comma + 1, b - comma - 1)))) return true;
        return left - a > 1 && b - comma > 2 && (a == 0 || char.IsWhiteSpace(text[a - 1]) || text[a - 1] is '¿' or '¡')
            && (b == text.Length || char.IsWhiteSpace(text[b]) || text[b] is '.' or '?' or '!' && b == text.Length - 1) && work.Native > 0 && !Listing.Contains(Before(a, work).Hash) && !text.AsSpan(0, a).TrimEnd().EndsWith(":");
    }

    // ---- ¿ ¡ ----

    static readonly HashSet<int> Asking = [.. "que como cuando donde adonde quien quienes cual cuales cuanto cuanta cuantos cuantas".Split(' ').Select(w => Hash(w))];

    static readonly char[] Quotes = ['"', '“', '”', '«', '»'];

    string? Open(string text, in Job job, Work work)
    {
        var trimmed = text.AsSpan().TrimEnd();
        char mark = job.Key is '?' or '!' ? job.Key : trimmed[^1];
        int start = SentenceStart(text);
        if (!job.Options.Marks || mark is not ('?' or '!') || start == 0 && job.Edge != Edge.Start || work.Foreign > work.Native || work.Native == 0) return null;
        var tokens = work.Tokens;
        int count = 0, min = start, paren = text.LastIndexOf('(');
        if (paren > start && text.IndexOf(')', paren) < 0) min = paren;
        // MS: 2026-12-23: 'preguntó "venís?" y me fui': con la comilla abierta, la pregunta empieza adentro.
        int quote = text.LastIndexOfAny(Quotes);
        bool quoted = quote >= start && text[quote] != '”' && text[quote] != '»' && (text[quote] != '"' || text.AsSpan(start).Count('"') % 2 == 1);
        if (quoted) min = Math.Max(min, quote);
        if (Named(text, text.Length)) return null;
        for (int i = 0; i < work.Count; i++)
        {
            if (tokens[i].Part is Part.OpenAsk or Part.OpenShout || tokens[i].Part == Part.Fixed && text[tokens[i].At] is '?' or '!') return null;   // MS: 2026-12-24: "hola !como estas?": no se sabe dónde empieza
            if (!tokens[i].Closes && !(tokens[i].Core && tokens[i].At < min)) work.Places[count++] = i;
        }
        while (count > 0 && !tokens[work.Places[count - 1]].Core) count--;
        if (count == 0) return null;
        if (quoted) { int side = 0; for (int i = 0; i < count; i++) side += tokens[work.Places[i]].Side; if (side <= 0) return null; }   // "are you sure?"
        ref var final = ref tokens[work.Places[count - 1]];
        if (final.Part == Part.Fixed && text.AsSpan(final.At, final.Length).ContainsAny("/=&\\@")) return null;   // una dirección

        // El mismo cálculo que en datos/signos.mjs: un puntaje por cada lugar donde podría empezar.
        int end = mark == '?' ? 1 : 2, e = end * 7919, later = 0, best = -1, dot = Hash(".");
        double top = double.MinValue, sum = 0;
        int At(int j) => j < 0 || j >= count ? dot : tokens[work.Places[j]].Hash;
        for (int g = count - 1; g >= 0; g--)
        {
            work.Scores[g] = double.NegativeInfinity;
            ref var t = ref tokens[work.Places[g]];
            if (!t.Core || Excuse(work.Places[g], text, work)) continue;
            if (Asking.Contains(t.Hash)) later++;
            int l1 = At(g - 1), l2 = At(g - 2), r1 = t.Hash, r2 = At(g + 1), r3 = At(g + 2), sep = g > 0 && !tokens[work.Places[g - 1]].Core ? 1 : 0, place = (g == 0 ? 2 : 0) + sep;
            int s = W(e + place, 1) + W(Mix(r1, e), 2) + W(Mix(r1, r2), 3 + e) + W(Mix(l1, e), 4) + W(Mix(l1, r1), 5 + e) + W(Mix(l2, l1), 6 + e) + W(Mix(r1, place), 7 + e)
                + W(place * 8 + Math.Min(later, 3), 8 + e) + W(Math.Min(count - g, 9) * 8 + place, 9 + e) + W(Math.Min(g, 9), 10 + e) + W(Mix(Mix(r1, r2), r3), 11 + e) + W(Mix(l2, sep), 12 + e)
                + W(Mix(At(0), Math.Min(g, 4)), 13 + e) + W(Mix(r1, Math.Min(later, 2)), 14 + e);
            work.Scores[g] = s / 20.0;
            if (work.Scores[g] > top) { top = work.Scores[g]; best = g; }
        }
        // MS: 2026-12-24: "el rumor es verdad?", "la respuesta es no?", "el build dio ok?": sin eso la frase queda cortada; en "es lindo ¿verdad?", no.
        if (mark == '?' && best > 0 && best == count - 1 && tokens[work.Places[best] - 1].Core && (At(best) == Hash("ok") ? Okay.Contains(At(best - 1)) : (At(best) == Hash("verdad") || At(best) == Hash("no") || At(best) == Hash("cierto")) && Linking.Contains(At(best - 1))))
        {
            work.Scores[best] = top = double.NegativeInfinity;
            for (int g = 0; g < count; g++) if (work.Scores[g] > top) { top = work.Scores[g]; best = g; }
        }
        for (int g = 0; g < count; g++) sum += Math.Exp(work.Scores[g] - top);
        // MS: 2026-12-23: "ya lo subí, ¿podés probar?", "una consulta, ¿el total incluye IVA?": el modelo no mira si lo de antes de la coma cuenta algo.
        bool told = false, two = false;
        if (mark == '?' && !quoted) for (int g = At(best) == Hash("o") ? 1 : Math.Max(1, best > 2 && At(best - 2) == Hash("a") && Persons.Contains(At(best - 1)) ? best - 2 : best); g < count && !told; g++)   // "ya es tarde, venís o no?", "perdón que insista a vos te anda?"
        {
            int i = work.Places[g];
            if (!tokens[i].Core) continue;
            // MS: 2026-12-24: "me voy al super necesitas algo?", sin coma.
            if (tokens[i - 1].Part != Part.Comma)
            {
                int part = i - 1;
                while (part > work.Places[0] && tokens[part - 1].Part != Part.Comma) part--;
                int cut = Split(part, i, text, work);
                told = cut > 0; two |= cut < 0;
            }
            else
            {
                if (Replied(work.Places[0], i - 1, work) && !(Reply.Contains(At(g)) && g < count - 1) && (g < count - 1 || Persons.Contains(At(g)) || Asking.Contains(At(g)) || Plain.Contains(At(g)) || At(g) == Hash("por") || At(g) == Hash("para") || At(g) == Hash("no") || Text(i, text, work) is [.., 'á' or 'é' or 'í', 's'])) { told = true; best = g; break; }
                bool tells = Tells(work.Places[0], i - 1, text, work, out var mine);
                told = Ahead.Contains(At(g - 2)) || tells && (Anew(i, text, work) || g == count - 1 && Text(i, text, work).EndsWith("s") && !Joins.Contains(At(g)) && !Asides.Contains(At(g)) || At(count - 1) == Hash("tambien") || At(count - 1) == Hash("tampoco"));
                // "no me funciona, alguna idea?": lo de antes seguro que no se pregunta y no se sabe si lo que sigue sí.
                if (!told && best == 0 && tells && mine && !Places.Contains(At(g)) && !Article(At(g)) && !Things.Contains(At(g)) && !Joins.Contains(At(g)) && At(g) != Hash("no")) return null;
            }
            if (told) best = g;
        }
        // MS: 2026-12-24: "che estas?", "boludo venis hoy?", "dale venis?": lo primero es para llamar a alguien.
        if (mark == '?' && !quoted && !told && !two && best == 0 && count > 1 && Hails.Contains(At(0)) && work.Places[1] == work.Places[0] + 1 && (At(0) == Hash("che") || Does(work.Places[1], text, work) == Who.You)) { told = true; best = count > 2 && (What(work, work.Places[1]) & Kind.Name) != 0 && (Does(work.Places[2], text, work) == Who.You || At(2) == Hash("estas")) ? 2 : 1; }
        // "me lo mandás hoy, porque mañana viajo?": la pregunta empieza antes.
        if (mark == '?' && !quoted && best > 0 && best < count - 1 && At(best) == Hash("porque") && !Knowing.Contains(At(best - 1)) && Causes(work.Places[best], work))
        {
            int cause = best;
            told = true; best = 0;
            for (int g = 1; g < cause; g++) if (work.Scores[g] > work.Scores[best]) best = g;
        }
        if (!told && (1 / sum < OpenSure || two && best == 0)) return null;
        int at = tokens[work.Places[best]].At;
        while (!quoted && at > start && text[at - 1] is '"' or '“' or '«') at--;
        if (at < Math.Max(job.From, job.Frozen)) return null;
        var sign = mark == '?' ? "¿" : "¡";
        ref var first = ref tokens[work.Places[best]];
        if (job.Options.Never.Count > 0) { var word = text.Substring(first.At, first.Length); if (Banned(job.Options, word, sign + word)) return null; }
        return text.Insert(at, sign);

        int W(int a, int b) => _lex.OpenWeight(Mix(a, b));
    }

    static readonly HashSet<int> Strong = Set("vino hizo quiso pudo puso supo tuvo estuvo anduvo dijo trajo hubo"), Ahead = Set("consulta pregunta duda consultita preguntita"), ToYou = Set("te vos usted ustedes alguien alguno alguna algun sos vas estas has");

    // ¿Esa parte cuenta algo, sin preguntarle nada a nadie? "el build pasó", "te mandé la plata"; pero no "te llegó el mail" ni "subiste los cambios".
    // mine: y lo cuenta de sí mismo ("perdí el link", "no encuentro las llaves", "me sale un error").
    static bool Tells(int from, int to, string text, Work work, out bool mine)
    {
        bool acts = false, you = false, me = false;
        mine = false;
        for (int k = from; k < to; k++)
        {
            int w = At(work, k);
            if (Asking.Contains(w) && w != Hash("que")) return false;
            you |= ToYou.Contains(w);
            mine |= w == Hash("me");
            var said = Text(k, text, work);
            if (said.Length < 2) continue;
            bool verb = (What(work, k) & Kind.Verb) != 0, not = verb && (At(work, k - 1) == Hash("no") || Clitics.Contains(At(work, k - 1)) && At(work, k - 2) == Hash("no"));
            if (Being.Contains(w) || not || verb && (Verb(k, work) || said[^1] is 'ó' or 'é' or 'í' || k == from && Article(At(work, k + 1)) || Asides.Contains(At(work, k - 1)))) acts = true;   // "no contesta nadie", "vino el técnico", "hoy cobro"
            mine |= not && said[^1] == 'o' && !Strong.Contains(w) || verb && said.EndsWith("oy");
            if (verb && said[^1] is 'é' or 'í') me = true;
            if (verb && w != Hash("es") && (said[^1] == 's' && (Verb(k, work) || said[^2] is 'á' or 'é' or 'í') && !said.EndsWith("mos") || said.EndsWith("aste") || said.EndsWith("iste") && w != Hash("existe"))) you = true;
        }
        mine = me || mine && !you;
        return acts && (!you || me);
    }

    // MS: 2026-12-23: ¿después de la coma ya empieza otra pregunta? "las viste?", "pagas vos?", "igual vamos?", "a vos te anda?"; "el de ayer", "a las 5" o "cuando pueda" son parte de la misma.
    bool Anew(int i, string text, Work work)
    {
        while (Asides.Contains(At(work, i)) && At(work, i) != Hash("no")) i++;
        int w = At(work, i), next = At(work, i + 1);
        if (w == 0) return false;
        var said = Text(i + 1, text, work);
        return w == Hash("alguien") || Asking.Contains(w) && w != Hash("como") && next != Hash("siempre") && (!Wish(said) || next == Hash("podes")) || Places.Contains(w) && Asking.Contains(next) || Persons.Contains(w) && (What(work, i + 1) & Kind.Verb) != 0 || w == Hash("a") && (next == Hash("vos") || next == Hash("ustedes") || next == Hash("alguien")) || w == Hash("todo") && next == Hash("bien") || w == Hash("estas") && (said.EndsWith("ndo") || Places.Contains(next) || Here.Contains(next))
            || (What(work, i) & Kind.Verb) != 0 && Persons.Contains(next) || Things.Contains(w) && (What(work, i + 1) & Kind.Verb) != 0 && (said.EndsWith("s") || said.EndsWith("ste")) || Acts(i, text, work) && !Text(i, text, work).EndsWith("r");
    }

    static readonly HashSet<int> Plain = Set("es son hay era eran fue fueron sera voy va van estoy soy doy doy hice fui puse tuve pude quise anduve traje dije supe vine estuve he ha sos vas das ves queres podes tenes venis sabes"),
        Did1 = Set("hice fui puse tuve pude quise anduve traje dije supe vine estuve he"), Sorry = Set("perdon disculpa disculpame disculpen disculpas perdona perdoname gracias"), Lead = Set("ya no todavia nunca igual"),
        Mild = Set("rapida rapidita tonta cortita boba"), Hedge = Set("creo digo supongo pienso calculo imagino"),
        Since = Set("un una unos unas mucho poco rato tiempo dias meses cuanto solo como mas anos semanas horas bastante"), Back = Set("ademas jamas detras atras quizas demas"),
        Offers = Set("llevo compro voy hago traigo pongo pido mando subo bajo paso espero llamo aviso arranco sigo preparo reviso salgo entro vuelvo puedo tengo debo necesito dejo cierro apago borro pruebo mergeo pago saco llego uso agrego cargo cambio hablo copio reinicio instalo cocino reservo"),
        Runs = Set("hay es esta puede falta sobra sirve alcanza conviene queda anda funciona vale sale va viene llega era fue sera tiene sigue cuesta duele importa molesta entra abre cierra pasa existe vino llego estaba habia hubo podria seria"),
        Tu = Set("necesitas puedes quieres tienes vienes crees piensas eres haces dices prefieres recuerdas entiendes conoces vives trabajas usas llegas sales vuelves"), Which = Set("donde adonde quien quienes cual cuales cuanto cuanta cuantos cuantas"), Together = Set("hacemos seguimos pedimos"), Also = Set("y e o u pero ni");

    enum Who { None, I, You, It, We, They }

    // Quién hace lo que dice ese verbo, si es uno conjugado: "tengo", "se cayó", "ya está"; en "la cena" o "para comprar", nadie.
    Who Does(int k, string text, Work work)
    {
        int w = At(work, k), b = At(work, k - 1);
        var said = Text(k, text, work);
        if (said.Length < 2 || Clitics.Contains(w)) return Who.None;
        if (w == Hash("esta") || w == Hash("estas") || w == Hash("estan"))
        {
            if (w != Hash("estan") && !said.Contains('á') && !Asides.Contains(b) && !Persons.Contains(b) && !(w == Hash("estas") && (Places.Contains(At(work, k + 1)) || Here.Contains(At(work, k + 1)) || Text(k + 1, text, work) is "libre" or "bien" or "listo" or "lista" or "solo" or "sola" or [.., 'n', 'd', 'o'] or [.., 'a' or 'i', 'd', 'o' or 'a']))) return Who.None;
            return w == Hash("esta") ? Who.It : w == Hash("estas") ? Who.You : Who.They;
        }
        if (w == Hash("es") || Itself.Contains(w)) return Who.It;
        if (w == Hash("hace") && (Since.Contains(At(work, k + 1)) || Loose.Contains(At(work, k + 1))) || Back.Contains(w) || said.EndsWith("án") && !said.EndsWith("rán")) return Who.None;   // "hace un rato", "además"
        bool clitic = Clitics.Contains(b) && b != Hash("la") && b != Hash("las") && b != Hash("los");   // detrás de "te", "se" o "lo" no va otra cosa
        if (!Plain.Contains(w))
        {
            bool verb = (What(work, k) & Kind.Verb) != 0;
            if (!verb && (said[^1] == 'i' && Past1(said) || said.Length > 3 && said[^1] is 'é' or 'í' && (What(work, k) & Kind.Noun) == 0 && !Here.Contains(w) && w != Hash("alli"))) return Who.I;   // "ya sali"
            if (!verb && (!clitic || b == Hash("lo") && !Clitics.Contains(At(work, k - 2))) || said.EndsWith("r") || said.EndsWith("ndo") || !clitic && Finished.Contains(Hash(said.Length > 3 ? said[^3..] : said, '~'))) return Who.None;
            if (said[..^2].IndexOfAny("áéóú") >= 0 && !said.EndsWith("mos")) return Who.None;   // "las máscaras"
            if (!clitic && Article(b) && b != Hash("la") && !(b == Hash("esta") && Asides.Contains(At(work, k - 2)))) return Who.None;
            if ((What(work, k) & Kind.Noun) != 0 && !clitic && b != Hash("no") && !Asides.Contains(b) && !Persons.Contains(b) && said[^1] is not ('ó' or 'é' or 'í') && !(b == Hash("la") && said[^1] == 'o' && !Feminine.Contains(w))) return Who.None;
        }
        if (Did1.Contains(w) || said.EndsWith("oy") || said[^1] is 'é' or 'í' || said[^1] == 'o' && !Strong.Contains(w)) return Who.I;
        if (said.EndsWith("mos")) return Who.We;
        if (said.EndsWith("aste") || said.EndsWith("iste") && w != Hash("existe")) return Who.You;
        if (said[^1] == 's') return clitic || Things.Contains(b) || Plain.Contains(w) || said[^2] is 'á' or 'é' or 'í' || Tu.Contains(w) ? Who.You : Who.None;   // "hay apuestas"
        if (said[^1] == 'n') return Who.They;
        // "te mande el archivo", "ya sali", todavía sin su tilde
        int s = k - 1; while (Clitics.Contains(At(work, s)) || Asides.Contains(At(work, s))) s--;
        return At(work, s) == 0 && (said[^1] == 'i' || said[^1] == 'e' && Wish(said)) ? Who.I : Who.It;
    }

    bool Past1(ReadOnlySpan<char> said)
    {
        if (said.Length is < 4 or > MaxWord) return false;
        Span<char> c = stackalloc char[said.Length];
        said.CopyTo(c); c[^1] = 'í';
        return (_lex.Look(c) & Kind.Verb) != 0;
    }

    static bool Asks(int from, int to, Work work) { for (int k = from; k < to; k++) if (Knowing.Contains(At(work, k)) || Asking.Contains(At(work, k)) && !Sorry.Contains(At(work, k - 1)) || At(work, k) == Hash("es") || At(work, k) == Hash("fue")) return true; return false; }

    // MS: 2026-12-24: "perdón que te moleste", "gracias que me avisaste"; pero "perdón, ¿qué dijiste?".
    bool Excuse(int i, string text, Work work)
    {
        if (At(work, i) != Hash("que") || !Sorry.Contains(At(work, i - 1))) return false;
        int k = i + 1; while (Clitics.Contains(At(work, k)) || At(work, k) == Hash("no")) k++;
        var said = Text(k, text, work);
        return said.Length > 0 && (Wish(said) || At(work, i + 1) == Hash("no") || At(work, i - 1) == Hash("gracias") && (said.EndsWith("ste") || k > i + 1) || k > i + 1 && said[^1] is 'é' or 'í');
    }

    static readonly HashSet<int> Reply = Set("no nada si ok oka dale bien mal bueno ya se jaja jajaja ah uh che todavia aun nunca tampoco tambien nah sip nop obvio claro perfecto genial listo joya");

    // MS: 2026-12-24: "no, ¿por?", "nada, ¿vos?", "no sé, ¿por?": lo de antes de la coma ya contestó.
    static bool Replied(int from, int to, Work work) { for (int k = from; k < to; k++) if (work.Tokens[k].Core && !Reply.Contains(At(work, k))) return false; return true; }

    static readonly HashSet<int> Objects = Set("el los las un una unos unas todo todos mi mis tu tus su sus"), Felt = Set("esta estas estaba estabas estoy estar estuvo ando anda andas andaba andar vino viene quedo queda quede quedaste puso pone puse noto note notas vi veo viste ves vio re muy tan medio bastante demasiado sigue seguia mas"), Hours = Set("una dos tres cuatro cinco seis siete ocho nueve diez once doce mediodia medianoche");
    static readonly HashSet<int> Linking = Set("es era fue sera seria sea son"), Okay = Set("es era fue sera seria sea son esta estaba estan todo quedo salio dio da dice dijo pongo pone marca sale anda va");

    static readonly HashSet<int> Ayer = Set("ayer lugar mujer hogar celular taller alquiler primer tercer similar cualquier mejor bar mar par popular familiar particular");
    static bool Raw(int k, string text, Work work) => Text(k, text, work) is [_, .., 'a' or 'e' or 'i', 'r'] && (What(work, k) & Kind.Noun) == 0 && !Ayer.Contains(At(work, k));

    // ¿Lo que hay antes de i ya es de la primera frase? "compré pan | falta algo", "estoy en la reunión | es urgente"; en "no puedo el jefe | viene" no se sabe.
    bool Closed(int from, int i, string text, Work work)
    {
        int k = i - 1, w = At(work, k);
        if (Loose.Contains(w) || Here.Contains(w) || Asides.Contains(w) || Does(k, text, work) != Who.None || Raw(k, text, work)) return true;
        bool Ends(int j) => j < from || Places.Contains(At(work, j)) || At(work, j) == Hash("no") || Does(j, text, work) != Who.None || Raw(j, text, work);
        while (k > from && !Article(At(work, k)) && !Things.Contains(At(work, k)) && !Ends(k - 1)) k--;
        return Ends(k - 1) && k > from;
    }

    // MS: 2026-12-24: dos frases pegadas sin coma, como se escribe en un chat: "te mandé el archivo te llegó?", "no puedo hablar es urgente?".
    // 1, la pregunta empieza en i; -1, son dos, pero no se sabe dónde se cortan; 0, es una sola ("¿la remera que me compré te gusta?").
    int Split(int from, int i, string text, Work work)
    {
        int before = At(work, i - 1);
        if (before == 0 || Joins.Contains(before) || Asking.Contains(before) || Clitics.Contains(before) || Lead.Contains(before) || Places.Contains(before) || Persons.Contains(before) || before == Hash("solo") || before == Hash("hace")
            || Asides.Contains(before) && Joins.Contains(At(work, i - 2)) || (Article(before) || Pointing.Contains(before)) && Does(i - 1, text, work) == Who.None) return 0;
        int Past(int p) { while (Clitics.Contains(At(work, p)) || Asides.Contains(At(work, p))) p++; return p; }

        // Lo que sigue: "te llegó", "ya arrancaron", "a vos te anda", "alguien sabe", "a qué hora salís", "qué hacemos".
        int j = i; while (Lead.Contains(At(work, j))) j++;
        int v = j, next = At(work, j), second = At(work, j + 1); bool you = false, noun = (What(work, i - 1) & Kind.Noun) != 0 || Article(At(work, i - 2));
        while (Clitics.Contains(At(work, v))) you |= At(work, v++) == Hash("te");
        if (next == Hash("usted") && Does(i - 1, text, work) != Who.None) return 0;   // "¿puede usted?"
        var does = Does(v, text, work);
        int ask = Which.Contains(next) ? j + 1 : !Places.Contains(next) || !Asking.Contains(second) ? 0 : At(work, j + 2) == Hash("hora") ? j + 3 : second != Hash("que") || next == Hash("por") ? j + 2 : 0;
        if (ask > 0) does = !Asks(from, i, work) && Does(Past(ask), text, work) is Who.You or Who.We ? Who.You : Who.None;
        else if (next == Hash("que") || next == Hash("como")) does = Together.Contains(At(work, Past(j + 1))) ? Who.You : Who.None;
        else if (next == Hash("a") && (second == Hash("vos") || second == Hash("ustedes") || second == Hash("alguien"))) does = Does(Past(j + 2), text, work) != Who.None ? Who.You : Who.None;
        else if (Persons.Contains(next)) does = Does(Past(j + 1), text, work) != Who.None ? Who.You : Who.None;
        int ahead = Mild.Contains(before) ? i - 2 : i - 1;
        if (Ahead.Contains(At(work, ahead)) && (At(work, ahead - 1) == Hash("una") || At(work, ahead - 1) == Hash("otra")) && (does == Who.You || !Places.Contains(At(work, i)) && !Asking.Contains(At(work, i))))
            for (int k = i; k < work.Count; k++) if (Does(k, text, work) != Who.None) return 1;   // "una consulta el server de QA anda?"
        if (does == Who.None || does == Who.I && Hedge.Contains(At(work, v)) || i == work.Count - 1 && does == Who.You && !Plain.Contains(next) && Text(v, text, work).IndexOfAny("áéí") < 0) return 0;

        // Lo de antes: quién lo cuenta. El primer verbo después de "que", "si" o "donde" es de otra cosa.
        var who = Who.None; int inner = 0; bool to = false, are = false;
        for (int k = from; k < i; k++)
        {
            int w = At(work, k);
            if (w == Hash("se") && At(work, k - 1) == Hash("no") && (Joins.Contains(At(work, k + 1)) || Asking.Contains(At(work, k + 1)))) { who = Who.I; continue; }   // "no sé si llego"
            if (Sorry.Contains(w) && At(work, k + 1) == Hash("que")) { who = Who.I; inner++; k++; continue; }
            if (w == Hash("que") || w == Hash("si") || w == Hash("porque") || w == Hash("aunque") || Asking.Contains(w)) { if (!Raw(k + 1, text, work)) inner++; continue; }
            are |= w == Hash("es") || w == Hash("son") || w == Hash("era");   // "¿esta es la lista que hacemos siempre?"
            to |= w == Hash("te") || w == Hash("vos") || w == Hash("usted") || w == Hash("ustedes");
            var one = Does(k, text, work);
            if (one == Who.None) continue;
            if (inner > 0) { inner--; continue; }
            if (one == Who.You) return 0;
            if (who != Who.I) who = one;
        }
        if (inner > 0 || who == Who.None || who != Who.I && to || who == Who.We && does != Who.You) return 0;
        if (noun && (next == Hash("donde") || next == Hash("quien") || next == Hash("que") && are)) return who == Who.I ? -1 : 0;   // "estoy en el súper donde estás"
        if (does == Who.You || you || does == Who.We) return 1;
        // Sin "lo" ni "te" delante, solo lo que de verdad se pregunta así: "llevo campera?", "hay lugar?"; "hubo contacto?" es una sola.
        bool bare = v == j;
        if (does == Who.I) return !bare || Offers.Contains(At(work, v)) ? 1 : 0;
        if (Also.Contains(At(work, i - 2)) || Also.Contains(At(work, i - 3)) || does == Who.It && bare && !Runs.Contains(At(work, v))) return 0;
        return At(work, v) == Hash("hay") || Closed(from, i, text, work) ? 1 : -1;
    }

    // ---- Palabras ----

    string? Words(string text, in Job job, Work work)
    {
        if (work.Foreign > work.Native && work.Foreign > 1) return null;   // una frase en inglés
        var tokens = work.Tokens;
        int last = work.Count - 1, copied = 0;
        while (last >= 0 && !tokens[last].Core) last--;
        bool full = job.Key != ' ' || EndsSentence(text);
        work.Out.Clear();
        Span<char> letters = stackalloc char[MaxWord];
        (int Out, int Copied) here = default, one = default, two = default;   // cómo venía antes de esta palabra, de la anterior y de la otra
        for (int i = 0; i <= last; i++)
        {
            ref var t = ref tokens[i];
            two = one; one = here; here = (work.Out.Length, copied);
            if (t.Part != Part.Word || t.Upper || t.At < Math.Max(job.From, job.Frozen) || t.At == 0 && job.Edge == Edge.Unknown) continue;
            if (job.Key == '.' && i == last) continue;   // "mision." puede ser "mision.txt": se corrige con la tecla que sigue al punto
            var lower = letters[..t.Length];
            text.AsSpan(t.At, t.Length).ToLowerInvariant(lower);
            if (job.Options.Words.Count > 0 && job.Options.Words.Contains(lower.ToString())) continue;
            int at = t.At;
            var fixedWord = job.Options.Typos || job.Options.Capitals ? TwoWords(text, i, lower, job, work, ref at) : null;
            fixedWord ??= OneWord(text, i, i >= last - 1, last, lower, full, job, work);
            // MS: 2026-12-24: lo que se decide de a dos vale más que lo que ya se corrigió de la primera sola: "tengoq ue" es "tengo que" y no "tengo ue".
            if (fixedWord != null && at < copied && (at == tokens[i - 1].At ? one : two) is var was && was.Copied <= at) (work.Out.Length, copied) = was;
            if (fixedWord == null || at < copied) continue;
            work.Out.Append(text, copied, at - copied).Append(fixedWord);
            copied = t.EndAt;
            if (fixedWord.Contains(' ') != text.AsSpan(at, copied - at).Contains(' ')) break;   // "nose genero": "genero" se mira en la otra vuelta, con "no se" ya separado
        }
        return copied == 0 ? null : work.Out.Append(text, copied, text.Length - copied).ToString();
    }

    static bool Banned(Options options, string from, string to) =>
        options.Never.Count > 0 && (options.Never.Contains((from, to)) || options.Never.Contains((from.ToLowerInvariant(), to.ToLowerInvariant())) && !from.Equals(to, StringComparison.OrdinalIgnoreCase));

    static string Capitalize(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    // "buenos aires", "de echo", "haber si".
    string? TwoWords(string text, int i, ReadOnlySpan<char> lower, in Job job, Work work, ref int at)
    {
        Span<char> room = stackalloc char[work.Tokens[i].EndAt - work.Tokens[Math.Max(0, i - 3)].At + 1];
        for (int first = i - 1; first >= Math.Max(0, i - 3); first--)   // MS: 2026-12-24: de a dos, de a tres ("mar del plata") y de a cuatro ("río de la plata")
        {
            ref var a = ref work.Tokens[first];
            if (a.Part != Part.Word || a.Upper || a.At < Math.Max(job.From, job.Frozen) || work.Tokens[first + 1].At != a.EndAt + 1 || a.At == 0 && job.Edge == Edge.Unknown) return null;
            var from = text.AsSpan(a.At, work.Tokens[i].EndAt - a.At);
            var all = room[..(from.Length + 1)];
            all[0] = '^';
            from.ToLowerInvariant(all[1..]);
            string? to = null, whole = null;
            if (job.Options.Capitals && _lex.PairsBy.TryGetValue(all[1..], out var name) && (name[0] != '^' || At(work, i + 1) != 0 || job.Key != ' ' || EndsSentence(text)) && NameFits(ref name, first, work)) to = a.Capital ? Capitalize(name) : name;   // "juega Boca", pero "Juega Boca" al empezar; "vivo en la falda" espera lo que sigue: puede ser "de la colina"
            else if (job.Options.Typos && (!a.Capital || first == 0 || !work.Tokens[first - 1].Core || _lex.GluedBy.TryGetValue(all[1..], out var named) && char.IsUpper(named[0])) && ((_lex.GluedBy.TryGetValue(all[1..], out whole) || Opens(first, work) && _lex.GluedBy.TryGetValue(all, out whole)) && NameFits(ref whole, first, work) || first == i - 1 && !work.Tokens[i].Capital && (whole = Already(all[1..], i, text, work) ?? Moved(all[1..], a.Length)) != null)) to = a.Capital ? Capitalize(whole) : whole;
            if (whole is "que se dé" && (Things.Contains(At(work, first - 1)) || !(job.Key != ' ' || EndsSentence(text)) || At(work, i + 1) != 0 && !Turns.Contains(At(work, i + 1)))) continue;   // MS: 2026-12-24: "que se dé cuenta", pero "creeme que sé de lo que hablo"
            if (whole is "sí o sí" && At(work, first - 1) == Hash("si")) continue;   // MS: 2026-12-24: "no sé si sí o si no"
            if (to == null || from.SequenceEqual(to) || Banned(job.Options, from.ToString(), to)) continue;
            at = a.At;
            return to;
        }
        return null;
    }

    // MS: 2026-12-24: "y ase fue", "y ano quiero" son "ya se fue", "ya no quiero"; pero "y ase calor" es "y hace" y "mes y ano", "año".
    static string? Already(ReadOnlySpan<char> both, int i, string text, Work work)
    {
        if (both is not ("y ase" or "y ano")) return null;
        int after = At(work, i + 1);
        return Clitics.Contains(after) || after == Hash("hay") || after == Hash("termino") || after == Hash("que") && both is "y ase" || Verb(i + 1, work) && after != Hash("falta") ? both is "y ase" ? "ya se" : "ya no" : null;
    }

    // MS: 2026-12-23: "graciasp or": la barra se apretó una letra tarde o una antes. Solo si corriendo la letra salen dos palabras de todos los días.
    // MS: 2026-12-24: alcanza con que una de las dos no sea nada o sea mucho más rara: "la scuentas", "n opuede", "est abien", "archivod el cliente", "el sistem ano responde". Si ninguna es nada, también de a dos letras ("graci aspor") o un espacio de más ("fun ciona").
    string? Moved(ReadOnlySpan<char> both, int space)
    {
        const Kind Real = Kind.Spanish | Kind.Bare;
        ReadOnlySpan<char> before = both[..space], after = both[(space + 1)..];
        double one = Rank(before, out bool a), two = Rank(after, out bool b);
        var kin = _lex.Look(after);
        // MS: 2026-12-24: "un apavada", "un amano", "un acosa": "una pavada"; "par aella": "para ella". Si con la "a" ya es una cosa, queda: "un amigo", "un águila", "un par amigos".
        if (after.Length > 2 && after[0] == 'a' && after is not ("agila" or "agata") && (_lex.Look(after[1..], out var rest, out _) & Real) != 0 && (before is "un" && Hers(after[1..]) && ((kin & (Real | Kind.English | Kind.Name)) == 0 || (kin & (Kind.Noun | Kind.Verb | Kind.English)) == Kind.Verb && rest > two + 4 || rest > two + 4 && ((kin & (Kind.Spanish | Kind.Name)) == 0 || two < 1 && (kin & (Kind.Noun | Kind.Name)) == 0))
            || before is "par" && (after is "ami" || (kin & (Real | Kind.Direct | Kind.Doubtful)) == 0))) return $"{before}a {after[1..]}";
        Span<char> c = stackalloc char[both.Length];
        bool valid = (_lex.Look(before) & Kind.Spanish) != 0;   // aunque casi no se vea escrita: "celu", "cuil"
        if (after is "mos")   // MS: 2026-12-24: "tené mos", "subi mos"
        {
            Spanish.Strip(both, c); after.CopyTo(c[space..]);
            return (_lex.Look(c[..^1]) & Real) != 0 ? c[..^1].ToString() : null;
        }
        if (a && (b || (kin & Kind.Spanish) != 0 || Known(both[(space + 1)..])) || b && Known(both[..space]) && both[(space + 1)..] is not ("ano" or "ose") || (both[..space] is "i" ? Known(both[(space + 1)..]) : both[(space + 1)..] is "i" && Known(both[..space])) || a && _lex.GluedBy.ContainsKey(both[(space + 1)..])) return null;   // "y achica", "un ala", "me llama nuno", "y asino", "se apersona"
        // Un espacio de más: "fun ciona", "de spues"; pero "el celu las tiene" no son células.
        if (!(space == 1 && a) && both.Length > space + 2 && both.Length > 5 && !((a || valid) && (b || two > 6.5)) && !((b || (kin & Real) != 0) && one > 4.5))
        {
            both[..space].CopyTo(c); after.CopyTo(c[space..]);
            var kind = _lex.Look(c[..^1], out var whole, out _);
            if ((kind & Real) != 0 && whole > 8 || !a && !b && (kind & Kind.Spanish) != 0 && whole > 6.5) return c[..^1].ToString();   // "na ciera"
        }
        // "lo savés", "no sentro": con otra letra que suena igual ya es una palabra, no se corrió el espacio.
        if (a)
        {
            var ear = new Search(_lex, stackalloc char[both.Length + 4], false, true);
            Sounds(both[(space + 1)..], 0, 0, ref ear);
            if (ear.Top > 5) return null;
        }
        string? found = null;
        double most = one + two == 0 ? 6 : 8;
        foreach (int by in (ReadOnlySpan<int>)[-1, 1, -2, 2])
        {
            int to = space + by;
            if (to < 1 || to >= both.Length - 1 || Math.Abs(by) == 2 && (a || b || space == 1)) continue;
            Spanish.Strip(both, c);   // "algún aidea"
            if (by < 0) both[to..space].CopyTo(c[(to + 1)..]); else both[(space + 1)..(to + 1)].CopyTo(c[space..]);
            c[to] = ' ';
            ReadOnlySpan<char> x = c[..to], y = c[(to + 1)..];
            if (x.Length == 1 && (one + two > 0 || x is not ("a" or "y" or "o")) || y.Length == 1 && (one + two > 0 || y is not ("a" or "y" or "o"))) continue;
            if ((_lex.Look(x, out var left, out _) & Real) == 0 || (_lex.Look(y, out var right, out _) & Real) == 0) continue;
            // "la scasa", "un aotro", "un ala" y "cad ano" no son "las casa", "una otro", "una la" ni "cada no".
            if (x is "una" && !Hers(y)) continue;   // "un amail"
            if (x is "las" or "los" or "unas" or "unos" or "mis" or "tus" or "sus" && y[^1] != 's' || x is "una" or "la" && (y.Length < 3 || y[^1] == 'o' && !Feminine.Contains(Hash(y))) || x is "cada" && y is "no") continue;
            if (y.Length == 2 && right < 11 || x.Length == 2 && left < 11) continue;   // "había sdo" no es "habías do" ni "but i" es "bu ti"
            if (by < 0 && a && left - one < 4) continue;   // "misa migos", pero "del aboratorio" puede ser "del laboratorio"
            // "tiempop ara": "ara" existe, pero "para" es muchísimo más común.
            if (b && !(right > 11 && right - two > 5) && !(by < 0 ? both[(space + 1)..] is "el" or "a" or "o" or "e" or "as" or "os" : both[(space + 1)..] is "ano" or "ose")) continue;
            if ((Math.Min(left, right) > most || found == null && !a && !valid && Math.Min(left, right) > 6 && Math.Max(left, right) > 13) && left + right - one - two > 7 && !(a && left < one - 5))   // "de scon" no es "des con"
                { most = Math.Min(left, right); found = c.ToString(); }
        }
        return found;

        bool Known(ReadOnlySpan<char> w) => (_lex.Look(w) & (Kind.English | Kind.Name)) != 0;
        static bool Hers(ReadOnlySpan<char> w) => w[^1] == 'a' && !w.EndsWith("ma") || w.EndsWith("cion") || w.EndsWith("sion") || w.EndsWith("dad") || w.EndsWith("tad") || w.EndsWith("tud") || w.EndsWith("umbre") || Feminine.Contains(Hash(w)) || Female.Contains(Hash(w));

        // Qué tan común es, y si es una palabra y no un error que se ve seguido ("omo", "ias").
        double Rank(ReadOnlySpan<char> w, out bool word)
        {
            if (w.Length == 1) { word = "aeouy".Contains(w[0]); return word ? 14 : 0; }
            var kind = _lex.Look(w, out var rank, out _);
            word = (kind & (space == 1 ? Real : Kind.Spanish)) != 0 && rank > 3 || (kind & Real) != 0 && rank > 8.5;
            return rank;
        }
    }

    string? OneWord(string text, int i, bool fresh, int last, ReadOnlySpan<char> lower, bool full, in Job job, Work work)
    {
        ref var t = ref work.Tokens[i];
        var options = job.Options;
        var original = text.AsSpan(t.At, t.Length);
        string? word = null;   // en minúscula
        bool Take(string? to, ReadOnlySpan<char> from) { if (to == null || from.SequenceEqual(to) || Banned(options, from.ToString(), to)) return false; word = to; return true; }

        bool starts = i == 0 || i > 0 && !work.Tokens[i - 1].Core && work.Tokens[i - 1].Part != Part.Comma;
        bool plain = !lower.ContainsAny("áéíóúüñ"), open = !lower.ContainsAny("áéíóú");   // MS: 2026-12-24: "compañia" y "averigüe" ya tienen la ñ y la ü: todavía les puede faltar la tilde
        if (options.Typos && lower is "nose" && i >= last - 2)
        {
            var knows = Knows(i, text, full, work);
            if (knows == null) return null;
            Take(knows == true ? "no sé" : "no se", lower);
        }
        else if (options.Typos && lower is "ahy" or "ay" && i >= last - 2)
        {
            var there = There(lower is "ay", i, text, full, work);
            if (there == null) return null;
            if (there != "") Take(there, lower);
        }
        else if (options.Typos && !full && i == last && (lower is "cunado" or "acces" || lower is "ase" or "ano" && At(work, i - 1) == Hash("y"))) return null;
        else if (options.Typos && lower is "acces" && Take(At(work, i - 1) == Hash("en") ? "Access" : (What(work, i + 1) & (Kind.English | Kind.Spanish)) == Kind.English ? "access" : "acceso", lower)) { }   // "acces token", "no tengo acces"
        else if (options.Typos && lower is "cunado" && i == last && Take("cuñado", lower)) { }   // MS: 2026-12-24: "feliz cumple cunado"; si sigue algo es "cuando"
        else if (options.Typos && fresh && (!t.Capital || starts) && _lex.GluedBy.TryGetValue(lower, out var parts) && NameFits(ref parts, i, work) && Take(parts, lower)) { }
        else if (options.Accents && open && Take(Accented(text, lower, i, last, full, t.Capital && !starts, job, work), lower)) { }
        else if (options.Typos && fresh && lower.Length > 3 && (!t.Capital || starts) && !lower.ContainsAny("áéíóúü"))
        {
            Span<char> bare = stackalloc char[lower.Length];
            Spanish.Strip(lower, bare);
            int before = Text(i - 1, text, work).ContainsAny("éúÉÚ") ? 0 : At(work, i - 1);   // "él", "tú", "sé"
            var to = ((_lex.Look(lower) | t.Kind) & (Kind.Spanish | Kind.English | Kind.Direct | Kind.Doubtful)) == 0 ? Retyped(bare, lower, Owners.Contains(before), Whom.Contains(before)) : null;
            // MS: 2026-12-24: "tengoq" o "cuand" pueden seguir con "ue" o con "ollegas": la letra que sobra o que falta es de la barra corrida. Se corrige con la palabra que sigue.
            if (to != null && !full && i + 1 == work.Count && (to.Length == lower.Length + 1 && Bared(to).StartsWith(bare) || (_lex.Look(bare[..^1], out var less, out _) & (Kind.Spanish | Kind.Bare)) != 0 && less > 5.5)) return null;
            if (to == null && options.Accents && open && lower.Length > 5 && lower.EndsWith("cion") && (_lex.Look(lower) & (Kind.Spanish | Kind.English | Kind.Name)) == 0) to = $"{lower[..^2]}ón";   // "refacturacion"; "desicion" es "decisión"
            if (plain || to?.Contains('ñ') == true) Take(to, lower);   // la ñ que la persona escribió no se saca
        }

        var now = word ?? lower;
        if (_lex.NamesBy.TryGetValue(now, out var name) && NameFits(ref name, i, work))
        {
            bool sameLetters = name.AsSpan().Equals(now, StringComparison.OrdinalIgnoreCase);
            if ((sameLetters || options.Accents) && !(sameLetters && t.Capital && word == null))
            {
                var to = options.Capitals || t.Capital ? name : name.ToLowerInvariant();
                if (!original.SequenceEqual(to) && !Banned(options, original.ToString(), to)) return to;
            }
        }
        bool item = t.Length == 1 && t.EndAt < text.Length && text[t.EndAt] is ')' or '.';   // "a) revisar"
        bool capital = t.Capital || options.Capitals && !item && StartsSentence(text, t.At, i, job.Edge) && ((_lex.Look(now) | t.Kind) & (Kind.Spanish | Kind.Name)) != 0 | word?.Contains(' ') == true;
        if (word == null && capital == t.Capital) return null;
        var result = word ?? lower.ToString();
        if (capital) result = Capitalize(result);
        return Banned(options, original.ToString(), result) ? null : result;
    }

    static readonly HashSet<int> Turns = Set("cuenta vuelta por la el un una los las bien mal asi cuando prisa a con en tiempo lugar aviso prioridad");

    static string Bared(string word) => string.Concat(word.Select(Spanish.Strip));

    // MS: 2026-12-24: "nose puede entrar", "eso nose toca" y "nose te ocurra" son "no se"; "nose que hacer", "nose si viene", "nose hacer eso" y "la verdad nose", "no sé". null: falta ver qué sigue.
    static bool? Knows(int i, string text, bool full, Work work)
    {
        if (!full && i + 1 >= work.Count) return null;
        int after = At(work, i + 1);
        if (Whom.Contains(after)) return false;
        bool thing = Things.Contains(after), esta = after == Hash("esta") || after == Hash("estan");
        if ((thing || esta) && !full && i + 2 >= work.Count) return null;
        if (after == Hash("lo")) return At(work, i + 2) == Hash("que");
        if (thing) return !Verb(i + 2, work);
        var said = Text(i + (esta ? 2 : 1), text, work);
        if (esta) return !said.EndsWith("ndo");
        return !Strong.Contains(after) && after != Hash("ve") && after != Hash("ven") && ((What(work, i + 1) & Kind.Verb) == 0 || Asking.Contains(after) || Unsaid.Contains(after) || said is [.., 'a' or 'e' or 'i', 'r'] || said[^1] == 's' || said.EndsWith("oy"));
    }
    // MS: 2026-12-24: "ahy que ir", "no ay nada" y "ay un lugar" son "hay"; "ahy voy" es "ahí". "ay que lindo" y "ahy dios" quedan: "". null: falta ver qué sigue.
    string? There(bool ay, int i, string text, bool full, Work work)
    {
        int before = At(work, i - 1), after = At(work, i + 1);
        if ((i + 1 >= work.Count || after == Hash("muchas") && i + 2 >= work.Count) && !full) return null;
        if (!ay && (Goes.Contains(after) || before == Hash("por") || before == Hash("de") || before == Hash("desde") || before == Hash("hasta"))) return "ahí";
        if (before == Hash("no") || Some.Contains(after) && At(work, i + 2) != Hash("gracias") || !ay && (Exists.Contains(before) || More.Contains(after))) return "hay";
        if (after != Hash("que")) return "";
        if (i + 2 >= work.Count) return full ? "" : null;
        var said = Text(i + 2, text, work);
        int r = said is [.., 'a' or 'e' or 'i', 'r'] ? said.Length : said is [.., 'a' or 'e' or 'i', 'r', 'l' or 'm' or 't' or 's', 'a' or 'e' or 'o'] ? said.Length - 2 : said is [.., 'a' or 'e' or 'i', 'r', 'l' or 'n', 'a' or 'e' or 'o', 's'] ? said.Length - 3 : 0;
        return r > 1 && ((What(work, i + 2) & (Kind.Noun | Kind.Verb)) != Kind.Noun || said is "ver" or "decir") && (_lex.Look(said[..r]) & Kind.Spanish) != 0 ? "hay" : "";
    }
    static readonly HashSet<int> Slow = Set("nose ahy ay"), Some = Set("un una unos unas muchos muchas varios varias gente"), Exists = Set("no que si donde cuanto cuanta cuantos cuantas nunca siempre tambien tampoco todavia aun aca"),
        More = Set("mucho mucha poco poca pocos pocas algo alguien nadie nada tanto tanta tantos tantas mas menos otro otra otros otras algun alguna lugar # cosas veces dias tiempo luz agua internet problemas"),
        Goes = Set("va van voy vamos vas viene vienen vengo esta estan estas estoy te le les lo la los las me se nos nomas mismo andan ando anda fue fueron quedo quedan");

    static readonly HashSet<int> Unsaid = Set("nada para sobre entre bajo segun puedo quiero tengo creo digo hago vengo pongo salgo");

    // ~ solo después de una preposición (la economía argentina); ! nunca después de un artículo (pasame el excel).
    // MS: 2026-12-24: los nombres que también son palabras: @ y & personas ("hable con lucia", "le dije a franco", pero "estoy de franco"); * las que además son cosas ("hable con marcos", pero "un cuadro con marcos");
    // % solo al saludar ("hola sol"); ^ lugares, solo si alguien vive o va ("vivo en flores", "viajo a la plata").
    const string Signs = "~!@&*%^";
    bool NameFits(ref string name, int i, Work work)
    {
        if (!Signs.Contains(name[0])) return true;
        int before = At(work, i - 1), two = At(work, i - 2);
        string bare = name.TrimStart(Signs.ToCharArray());
        int last = bare.Count(x => x == ' '), next = At(work, i + last + 1);
        // "la terminal de caseros", "en colonia uruguay"; nunca "en la falda de la colina"
        bool place = last > 0 && (next == Hash("de") || next == Hash("del")) ? false : before == Hash("de") && Located.Contains(two) || Prepositions.Contains(before) && next != 0 && (work.Tokens[i + last + 1].Kind & (Kind.Name | Kind.Person)) == Kind.Name;
        bool fits = false;
        foreach (char when in name.AsSpan(0, name.Length - bare.Length)) fits |= when switch
        {
            '!' => !Articles.Contains(before),
            '%' => Hello.Contains(before) || Someone(bare, i, true, work),
            '^' => place || !(last > 0 && (next == Hash("de") || next == Hash("del"))) && (Toward.Contains(before) && Lives.Contains(two) || before == Hash("en") && Sits.Contains(two)),
            '@' => Called(before) || Someone(bare, i, false, work) || before == Hash("con") || Prepositions.Contains(before),
            '&' => Called(before) || With.Contains(before) || Someone(bare, i, false, work),
            '*' => Called(before) || Someone(bare, i, false, work) || With.Contains(before) && two != 0 && !Smells.Contains(two) && (What(work, i - 2) & Kind.Noun) == 0,
            _ => Prepositions.Contains(before) || before == Hash("contra") || before == 0 && bare.Contains(' '),
        };
        name = bare;
        return fits;
        static bool Called(int before) => Hello.Contains(before) || before == Hash("che");
    }

    // MS: 2026-12-24: alguien, sin duda: "en lo de flor", "avisale a caro", "hablé con luz", "mi tía rosa", "la doctora gallardo", "Diego romero".
    bool Someone(string bare, int i, bool thing, Work work)
    {
        int before = At(work, i - 1), two = At(work, i - 2);
        bool month = bare is "Julio" or "Abril";   // "en lo de abril", "pasale la fecha a julio"
        if (before == Hash("de")) return !month && two == Hash("lo") && Nearby.Contains(At(work, i - 3));
        if (before == Hash("con")) return Talks.Contains(two);
        if (before == Hash("a"))
        {
            if (month || Smells.Contains(two) || Scents.Contains(two)) return false;
            for (int k = i - 2; k >= Math.Max(0, i - 8) && At(work, k) is var w && w != 0 && w != Hash("a") && w != Hash("que"); k--) if (Telling.Contains(w)) return true;
            return false;
        }
        if (bare is "Vale" or "Pinto" or "Vera" or "Viera" or "Armando" or "Lucho") return false;   // "mi amiga vale mucho", "Juan pinto la pared", "que Juan viera esto"
        if (Kin.Contains(before)) return (_lex.Look(bare.ToLowerInvariant()) & Kind.Person) != 0;   // "mi vecino moreno" no es un apellido
        if (thing) return before == Hash("maria") || before == Hash("ana");
        if (bare is "Lucía") return false;   // "el profesor lucía cansado"
        return Titles.Contains(before) || i > 0 && work.Tokens[i - 1] is { Core: true, Capital: true } first && (first.Kind & Kind.Person) != 0;
    }
    static readonly HashSet<int> Nearby = Set("en a por para desde hasta"), Scents = Set("olor gusto sabor perfume aroma color alergia miedo"), Talks = Set("hable hablo hablaste hablamos hablar habla hablando hablen charle charlo charlamos charlar junto juntamos juntarme juntarnos coordine coordina coordinar arregle"),
        Telling = Set("le les avisale decile preguntale mandale pasale pedile contale escribile dejale llevale dale comprale explicale mostrale prestale respondele contestale enviale deciles avisales dile pidele decirle avisarle preguntarle mandarle pasarle pedirle escribirle darle contarle"),
        Kin = Set("tia tio abuela abuelo prima primo sobrina sobrino hermana hermano cunada cunado suegra suegro hija hijo amiga amigo esposa marido novia novio madrina padrino vecina vecino"),
        Titles = Set("doctor doctora senor senora ingeniero ingeniera licenciado licenciada contador contadora profe profesor profesora abogado abogada diputado diputada senador senadora arquitecto arquitecta ministro ministra gobernador gobernadora intendente"),
        Located = Set("sede terminal estacion barrio termas municipalidad municipio aeropuerto ciudad provincia pueblo localidad partido intendente");
    static readonly HashSet<int> With = Set("a con para"), Toward = Set("en a de desde hacia hasta por"), Hello = Set("hola chau gracias querido querida estimado estimada don doña sr sra"), Smells = Set("huele huelen sabe saben"),
        Sits = Set("casa depto departamento local sucursal oficina deposito terreno trabajo trabaja trabajan trabajamos trabajaba juntamos juntarnos juntan encontramos vemos vernos"),
        Lives = Set("vivo vivis vives vive vivimos viven vivi vivio vivia vivian vivir viviendo naci nacio nacimos nacieron nacido nacida creci crecio estoy estas esta estan estamos estaba estaban estuve estuvo estuvimos estuvieron estar queda quedan quedaba alquilo alquila voy vas va vamos van fui fue fuimos fueron iba ibamos iban ir yendo viajo viajas viaja viajamos viajan viaje viajar viajaba viajaron llego llega llegue llegamos llegan llegaron llegar vuelvo vuelve volvi volvio volvimos volver mudo muda mude mudamos mudar mudarme mudarse vuelo vuelos pasaje pasajes micro tren excursion soy sos somos vengo venis viene venimos vienen vine vino vinimos vinieron salgo sale salimos sali salio paso pasamos pase");
    static readonly HashSet<int> Owners = [.. "un una el del al mi tu su ese este cada ningun algun".Split(' ').Select(w => Hash(w))];
    static readonly HashSet<int> Prepositions = [.. "en a de desde hacia para por hasta".Split(' ').Select(w => Hash(w))];
    static readonly HashSet<int> Articles = [.. "un unos el los del al mi tu su mis tus sus este ese otro algun cada ningun nuestro una la las".Split(' ').Select(w => Hash(w))];

    static readonly HashSet<string> Short = new("amb dir at atte etc sr sra srta sres dr dra ing lic arq prof av avda pag pág art nro num núm tel cel ej aprox depto dpto vs ud uds jr gral cap vol ed cia cía esq min seg hs kg km cm mm máx max mín cant pto ptos obs ref adm sdo fac fact dto fs cte cta pje pct prom prov loc int dom cód cod unid mts hab resp venc vto trim sem bs as pcia hno hnos lun mar mié mie jue vie sáb sab ene feb abr may jun jul ago sep sept oct nov dic pte gte cnel tte mons sto vdo vda cda cdas cdta cdtas cdita cditas grs kgs expte exptes soc ctro mun cdor cdra apdo fig figs cc comp amp".Split(' '));

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> ShortBy = Short.GetAlternateLookup<ReadOnlySpan<char>>();

    static bool StartsSentence(string text, int at, int i, Edge edge)
    {
        int k = at; while (k > 0 && text[k - 1] is '¿' or '¡') k--;
        int space = k; while (k > 0 && text[k - 1] is ' ' or '\t') k--;
        if (k == 0) return edge == Edge.Start;
        if (text[k - 1] == '\n') return true;
        if (k == space || text[k - 1] is not ('.' or '?' or '!')) return false;
        int dot = k - 1;
        if (dot == 0) return false;
        char before = text[dot - 1];
        if (text[dot] != '.') return (char.IsLetterOrDigit(before) || before is '?' or '!' or ')' or '"') && !Named(text, k);
        // Después de una abreviatura, un número ("1. ") o puntos suspensivos no se sabe.
        if (before is ')' or '"' or '»') return true;
        return !Abbreviated(text, dot) && char.IsLetter(before);
    }

    // El punto de "Sr.", "a.m." o "J." no cierra nada.
    static bool Abbreviated(ReadOnlySpan<char> text, int dot)
    {
        int w = dot; while (w > 0 && char.IsLetter(text[w - 1])) w--;
        if (dot - w is 0 or > 6) return false;
        if (dot - w == 1 || w > 0 && text[w - 1] == '.' || dot - w == 2 && text[w] == text[w + 1] && char.IsUpper(text[w])) return true;   // "J.", "a.m.", "EE. UU."
        Span<char> lower = stackalloc char[dot - w];
        text[w..dot].ToLowerInvariant(lower);
        return ShortBy.Contains(lower);
    }

    // ---- Tildes, ñ y diéresis ----

    [System.Runtime.CompilerServices.InlineArray(4)] struct Four<T> { T _; }

    // La forma con tilde, o null si no hay o no es segura.
    static readonly (string Tail, int At)[] Tails = [("isimo", 5), ("isima", 5), ("isimos", 6), ("isimas", 6), ("ologo", 5), ("ologa", 5), ("ologos", 6), ("ologas", 6), ("ologico", 5), ("ologica", 5), ("ologicos", 6), ("ologicas", 6), ("ologia", 2), ("ologias", 3), ("grafia", 2), ("grafias", 3)];

    string? Accented(string text, ReadOnlySpan<char> w, int i, int last, bool full, bool name, in Job job, Work work)
    {
        if (w.Length < 2) return null;
        var self = _lex.Look(w);
        bool spelled = (self & Kind.Spanish) != 0 && w.ContainsAny('ñ', 'ü');   // "enseño", "averigüe": pueden estar bien así
        if (_lex.NamesBy.TryGetValue(w, out var called) && Signs.Contains(called[0]) ? NameFits(ref called, i, work) : (self & Kind.Name) != 0 && i > 0 && Calling.Contains(work.Tokens[i - 1].Hash) || name && w is "debian") return null;   // "voy a gales", pero "el galés"   // "hola vivi", "la colo", "uso Debian"
        Span<char> v = stackalloc char[w.Length], options = stackalloc char[w.Length * 4];
        w.CopyTo(v);
        Four<double> sure = default;
        int count = 0;
        // Cada ñ (o ü) posible, con ninguna tilde o con una.
        for (int n = -1; n < w.Length; n++)
        {
            if (n >= 0) { if (w[n] == 'n') v[n] = 'ñ'; else if (w[n] == 'u' && n > 0 && w[n - 1] == 'g') v[n] = 'ü'; else continue; }
            for (int a = -1; a < w.Length; a++)
            {
                if (a == n) { if (a >= 0) continue; if (n < 0) continue; }
                char accent = a < 0 ? '\0' : Spanish.Accent(w[a]);
                if (a >= 0 && accent == '\0') continue;
                if (a >= 0) v[a] = accent;
                var kind = _lex.Look(v, out _, out var need);
                // MS: 2026-12-24: "que quede sequito" es de seco y "no va a cesar" no es un nombre.
                if (w is "sequito" or "sequitos" && !Articles.Contains(At(work, i - 1)) || w is "cesar" && !work.Tokens[i].Capital) return null;
                if (w is "ano" && i > 1 && work.Tokens[i - 1].Capital && work.Tokens[i - 1].Core && !work.Tokens[i].Capital) return null;   // "a Luci ano"
                if (w is "pedia" && At(work, i - 1) is var sick && (Determiners.Contains(sick) || (sick == Hash("la") || sick == Hash("el")) && (i + 1 >= work.Count || Verb(i + 1, work)))) return null;   // "mi pedia", "la pedia dijo"
                if (spelled && (kind & Kind.Direct) != 0) { kind = Kind.Doubtful; need = .97; }
                if ((kind & Kind.Direct) != 0) return w is "apreta" && At(work, i - 1) is not 0 and var who0 && (who0 == Hash("no") || who0 == Hash("si") || !Links.Contains(who0) && !Asides.Contains(who0)) ? null : v.ToString();   // "el usuario apreta el botón"
                if ((kind & Kind.Doubtful) != 0 && count < 4) { v.CopyTo(options[(count * w.Length)..]); sure[count++] = need; }
                if (a >= 0) v[a] = w[a];
            }
            if (n >= 0) v[n] = w[n];
        }
        // MS: 2026-12-24: hay terminaciones que siempre llevan tilde, esté o no la palabra en el diccionario: "carisimo", "traumatologo", "refacturacion".
        if (count == 0 && (self & (Kind.Spanish | Kind.English | Kind.Name)) == 0)
            foreach (var (tail, at) in Tails)
                if (w.EndsWith(tail) && w.Length > tail.Length + 1) { v[^at] = Spanish.Accent(w[^at]); return v.ToString(); }
        // MS: 2026-12-23: con "vos" a la vista, "opinas" es "opinás": "¿vos qué opinas?". Sin él se respeta: puede ser de tú.
        if (count == 0 && w.Length > 3 && w[^1] == 's' && w[^2] is 'a' or 'e' && ((What(work, i) & Kind.Verb) != 0 || Doing.Contains(work.Tokens[i].Hash)) && AfterVos(i, work))
        {
            v[^1] = 'r';
            bool now = (_lex.Look(v) & Kind.Spanish) != 0;   // de "opinar"; "que vos tengas" va sin tilde
            v[^1] = 's'; v[^2] = Spanish.Accent(w[^2]);
            if (now && (_lex.Look(v) & Kind.Spanish) != 0) return v.ToString();
        }
        if (count == 0 || name || BeforeTea(text, i, work) || w is "que" && At(work, i - 1) == Hash("ay") && There(true, i - 1, text, full, work) != ""   // MS: 2026-12-24: "ay que hacer algo" quiso decir "hay que"
            || w is "aun" && At(work, i + 1) == Hash("asi")
            || w is "se" && At(work, i + 1) == Hash("a") && !Asking.Contains(At(work, i + 2)) && At(work, i - 1) is var who && who != Hash("no") && who != Hash("yo")   // "se a cortado" quiso decir "se ha"
            || !full && (i == 0 || !work.Tokens[i - 1].Core) && Asking.Contains(work.Tokens[i].Hash)   // "Como te dije" o "¿Cómo te fue?": hay que ver cómo termina
            || i == last && !full && i + 1 == work.Count) return null;   // falta ver qué sigue

        bool own = (self & Kind.Spanish) != 0;
        if ((self & Kind.English) != 0 && (i > 0 && work.Tokens[i - 1].Side < 0 || i + 1 < work.Count && work.Tokens[i + 1].Side < 0)) return null;   // "cannot continue"
        if (!own && !work.Settled && Waits(w, i, work)) { work.Pending = full; return null; }   // MS: 2026-12-24: "ni bien envie el mensaje me arrepenti": primero "arrepentí"
        Span<int> x = stackalloc int[20];
        Context(x, i, full, job, work, w is "que" && Opens(i, work));
        bool asks = x[13] == 13 || x[8] == Mix(Hash("?"), 8);
        Four<double> score = default;
        double stay = 0, sum = 0;
        if (spelled) { int one = Hash(w), group = Group(w), s = 0; foreach (var f in x) s += _lex.Weight(Mix(one, f)) + _lex.Weight(Mix(group, f)); stay = s / 20.0; }   // sin la ñ no es una palabra: aprendió las dos formas por separado
        double max = own ? stay : double.MinValue;
        int best = 0;
        bool he = false;
        for (int k = 0; k < count; k++) he |= options[k * w.Length + w.Length - 1] == 'ó';
        if (he) { if (He(i, w, text, full, work) is not { } sure0) return null; he = sure0; }
        for (int k = 0; k < count; k++)
        {
            var form = options.Slice(k * w.Length, w.Length);
            int one = Hash(form), group = Group(form), s = 0;
            foreach (var f in x) s += _lex.Weight(Mix(one, f)) + _lex.Weight(Mix(group, f));
            score[k] = he ? form[^1] == 'ó' ? s / 20.0 : double.NegativeInfinity : own && (Clashes(form, i, text, full, asks, work) || !Fits(form, i, text, (self & Kind.Thing) != 0, full, asks, work, ref sure[k])) || !own && Barred(form, i, text, work) ? double.NegativeInfinity : s / 20.0;
            max = Math.Max(max, score[k]);
            if (score[k] > score[best]) best = k;
        }
        if (double.IsNegativeInfinity(score[best])) return null;
        if (he) sure[best] = 0;
        for (int k = 0; k < count; k++) sum += Math.Exp(score[k] - max);
        if (own) sum += Math.Exp(stay - max);
        // MS: 2026-12-23: después de "sé", "decime" o "preguntale" siempre se pregunta algo ("sé cuál es"); "que" y "cuando" no entran: "sé que vino" y "decime cuando llegues" van sin tilde.
        int before = At(work, i - 1), seen = Places.Contains(before) ? i - 2 : i - 1, knows = At(work, seen);
        bool lost = knows == Hash("acuerdo") && seen == i - 1 && At(work, seen - 2) == Hash("no") || knows == Hash("idea") && Without.Contains(At(work, seen - 1)) || knows == Hash("se") && text.AsSpan(0, work.Tokens[i].At).TrimEnd().EndsWith("é", StringComparison.OrdinalIgnoreCase);   // "no me acuerdo cuándo vence"
        bool wonders = Knowing.Contains(knows) || Letting.Contains(knows) && Clitics.Contains(At(work, seen - 1)) && (w is not "como" || Shows(i + 1, text, work)) || asks && knows == Hash("decir") || w is not "como" && Deciding.Contains(knows) || lost;
        if (Asking.Contains(work.Tokens[i].Hash))
        {
            if (w is "que" && before == Hash("por") && !asks && !wonders && !Having.Contains(knows) && knows != Hash("se")) return null;   // "lo hago por que quiero" quiso decir "porque"
            if (wonders && w is not "que" && (w is not "cuando" || lost) && !(w is "como" && At(work, i + 1) == Hash("si"))) sure[best] = w is "cuando" ? 0.02 : 0.25;
            else if (!asks && Places.Contains(before) && i > 1 && !work.Tokens[i - 2].Core) return null;   // "el cliente, con quien hablé ayer"
            else if (asks && Persons.Contains(before) && (At(work, i - 2) == 0 || Joins.Contains(At(work, i - 2)) || Places.Contains(At(work, i - 2))))   // "¿y vos cómo estás?", pero "¿sabe usted que ahora...?" ni "¿ustedes como equipo...?"
                sure[best] = Math.Min(sure[best], w is "que" ? 0.55 : Clitics.Contains(At(work, i + 1)) || Doing.Contains(At(work, i + 1)) ? 0.15 : 1);
            else if (asks && w is not "que" and not "como" && Pointing.Contains(before) && (At(work, i - 2) == 0 || Links.Contains(At(work, i - 2)))) sure[best] = 0.4;   // "¿este cuándo llega?"
            else if (asks && w is "como" && Doing.Contains(At(work, i + 1)) && ((What(work, i - 1) & (Kind.Noun | Kind.Name)) != 0 || Article(At(work, i - 2)))) sure[best] = 0.05;   // "¿y tu vieja cómo está?"
        }
        else if (w is "porque" && asks && i + 1 < work.Count && !wonders && Causes(i, work)) return null;   // MS: 2026-12-23: "¿te enojaste porque no te avisé?"
        else if (w is "porque" && !asks) sure[best] = Math.Max(sure[best], 0.97);   // "no entendí porque hablaban en alemán"
        else if (w is "se" && (At(work, i + 1) == Hash("yo") || before == Hash("no") && (Persons.Contains(At(work, i + 1)) || Bids(Text(i + 1, text, work))))) sure[best] = 0;   // MS: 2026-12-24: "qué sé yo", "no sé vos", "no sé decime"
        else if (w is "este" && text.AsSpan(work.Tokens[i].EndAt).Trim() is var rest && (rest.IndexOf(' ') is > 0 and var cut ? rest[..cut] : rest).Contains("ndo", StringComparison.OrdinalIgnoreCase)) sure[best] = 0.5;   // "mientras este ejecutándose"
        else if (w.StartsWith("ultim") && i + 1 < work.Count && work.Tokens[i + 1].Core && !Article(At(work, i + 1)) && w[^1] == 's' == (text[work.Tokens[i + 1].EndAt - 1] == 's')) sure[best] = 0.35;   // "ultimo día", "ultimas noticias", pero "ultimo detalles"
        else if (w is "esta" && (before == 0 || Links.Contains(before)) && Article(At(work, i + 2)) && (What(work, i + 3) & Kind.Noun) != 0) sure[best] = 0.4;   // "esta rota la compu"
        else if (w is "esta" or "estas" && Here.Contains(before) || w is "estas" && asks && i == last && (Greeted(before) || (What(work, i - 1) & Kind.Name) != 0 && Greeted(At(work, i - 2)))) sure[best] = 0.4;   // "acá está el link"
        else if (w is "esta" && At(work, i + 1) == 0 && (before == Hash("como") && asks || before == Hash("que") && At(work, i - 3) == Hash("que"))) sure[best] = 0.4;   // "¿y tu vieja cómo está?", "¡qué lindo que está!"
        else if (w is "este" && (At(work, i + 1) == 0 && (Until.Contains(before) || before == Hash("que") && !Compared(i, work)) || Maybe.Contains(before) && (What(work, i + 1) & Kind.Noun) == 0)) sure[best] = before == Hash("que") ? 0.1 : 0.4;   // "avisame cuando esté", "ojalá esté todo bien", "pero que esté"
        else if (w is "el" && Text(i + 1, text, work) is [.., 'ó'] && Verb(i + 1, work) && !Stressed.Contains(At(work, i + 1))) sure[best] = 0;   // MS: 2026-12-24: "el depositó la plata"
        else if (w is "el" && Gone.Contains(At(work, i + 1)) && Places.Contains(before)) sure[best] = 0.3;   // "hablé con él ayer"
        else if (w is "el" && At(work, i + 1) == Hash("no") && Acts(i + 2, text, work)) sure[best] = 0.2;   // "el martes él no está"
        else if (w is "el" && (At(work, i + 1) == Hash("por") || At(work, i + 1) == Hash("a")) && before == 0) sure[best] = 0.6;   // "él por suerte llegó bien"
        else if (w is "se" && before == Hash("no") && (At(work, i + 1) == Hash("la") || At(work, i + 1) == Hash("las")) && (At(work, i + 2) == Hash("clave") || At(work, i + 2) == Hash("fecha") || (What(work, i + 2) & (Kind.Noun | Kind.Verb)) == Kind.Noun && !Wish(Text(i + 2, text, work)))) sure[best] = 0.2;   // "no sé la respuesta", pero "yo no se la pasé"
        else if (w[^1] == 's' && AfterVos(i, work)) sure[best] = 0.1;   // "¿vos qué opinás?"
        if (w is "que" && i + 1 < work.Count)
        {
            int after = At(work, i + 1), later = At(work, i + 2);
            bool known = full || i + 2 < work.Count, opens = Opens(i, work), comma = i > 0 && work.Tokens[i - 1].Part == Part.Comma && later != 0 && later != Hash("que") && !Places.Contains(later);
            if (after == Hash("tal") && known && later != Hash("vez") || before == Hash("a") && Clitics.Contains(after) && Text(i + 2, text, work).EndsWith("s")) sure[best] = 0.3;   // "contame que tal anda", pero "creo que tal vez"; "a qué te referís"
            else if (opens && known && later == 0 && (What(work, i + 1) & Kind.Noun) != 0 && !Loose.Contains(after) && !Wish(Text(i + 1, text, work))) sure[best] = (What(work, i + 1) & Kind.Verb) != 0 ? 0.3 : 0.2;   // "que sueño", "que bronca"
            else if (opens && known && !comma && later != Hash("no") && !Things.Contains(later) && !Wish(Text(i + 2, text, work)) && ((What(work, i + 1) & (Kind.Noun | Kind.Verb | Kind.Name)) == Kind.Noun && !Loose.Contains(after) && !Asides.Contains(after) && after != Hash("dios") && !char.IsUpper(text[work.Tokens[i + 1].At]) || after == Hash("ganas") && later == Hash("de"))) sure[best] = 0.2;   // "que bronca", "que ganas de irme", pero "que mañana venga", "que Dios te oiga", "que Boca gane"
            else if ((Knowing.Contains(before) || lost) && known && (later == 0 || Places.Contains(later) || Joins.Contains(later) && later != Hash("asi")) && Text(i + 1, text, work) is var act && (act.EndsWith("ar") || act.EndsWith("er") || act.EndsWith("ir"))) sure[best] = 0.6;   // MS: 2026-12-23: "sabés que hacer en estos casos"
            else if (Tell.Contains(before) && Clitics.Contains(after) && Told.Contains(later) && later != Hash("falta") && At(work, i + 3) != Hash("que")) sure[best] = 0.3;   // "decime que te parece"
            else if ((Tell.Contains(before) || before == Hash("fijate") || before == Hash("idea")) && Wants.Contains(after) && known && (later == 0 || Places.Contains(later) || Gone.Contains(later))) sure[best] = 0.3;   // "decime que necesitás", "contame que pasó con el ticket"
        }
        if (w is "que" && before == Hash("para") && !asks) sure[best] = Math.Max(sure[best], 0.95);   // "para que conecte bien"
        if (i > 0 && work.Tokens[i - 1].Part == Part.OpenAsk && Asking.Contains(work.Tokens[i].Hash)) sure[best] = Math.Min(sure[best], 0.6);
        return Math.Exp(score[best] - max) / sum >= (own ? sure[best] : 0.6) ? Apart(options.Slice(best * w.Length, w.Length), i, work) : null;
    }

    // MS: 2026-12-24: "el envio los datos", "el calculo mal el total", "el termino temprano": eso no sigue a "el envío", así que es "él envió".
    // null: falta ver qué sigue.
    static bool? He(int i, ReadOnlySpan<char> w, string text, bool full, Work work)
    {
        int before = At(work, i - 2), after = At(work, i + 1), later = At(work, i + 2);
        if (At(work, i - 1) != Hash("el") || w is "solo" or "segundo" or "medio" || before != 0 && !Joins.Contains(before) && !Gone.Contains(before)) return false;
        bool term = w is "termino", also = after == Hash("mal") || after == Hash("bien");
        if (!full && i + 2 >= work.Count && (also || after == Hash("todo") || Takers.Contains(after) || term && (after == Hash("a") || after == Hash("por") || after == Hash("de")))) return null;
        if (also) return term || Article(later) || Takers.Contains(later);
        if (after == Hash("todo") && (later == 0 || Gone.Contains(later) || later == Hash("mal") || later == Hash("bien"))) return true;
        if (Takers.Contains(after) && (Things.Contains(after) && !term ? (What(work, i + 2) & (Kind.Noun | Kind.Verb)) == Kind.Noun : (What(work, i + 2) & Kind.Noun) != 0) && !Loose.Contains(later)) return true;   // "el médico la llama"
        if (!term) return false;
        var next = Text(i + 1, text, work);
        return Ends.Contains(after) || next.EndsWith("ando") || next.EndsWith("iendo") || after == Hash("a") && (Article(later) || Takers.Contains(later)) || (after == Hash("por") || after == Hash("de")) && Text(i + 2, text, work) is [.., 'a' or 'e' or 'i', 'r'];
    }
    static readonly HashSet<int> Folks = Set("medico tecnico musico mecanico politico quimico fisico critico publico psicologo abogado");   // "el médico la llama"
    static readonly HashSet<int> Stressed = Set("bordo capo domino buro paleto bongo popo rondo");   // "el bordó me gusta"
    static readonly HashSet<int> Takers = Set("la los las un una unos unas"), Ends = Set("temprano tarde muy ayer anoche hoy antes despues rapido recien hace ultimo primero segundo tercero cansado enojado harto agotado mejor peor");

    static readonly HashSet<int> Pointing = Set("este esta ese esa eso esto");
    static readonly HashSet<int> Calling = Set("hola gracias che chau buenas dale a con de para por la el don");   // lo que va antes de un nombre

    // MS: 2026-12-23: los textos de los que aprende cuentan en tercera persona y en un chat manda la primera: "ya termino" salía "Ya terminó".
    // Donde la gramática no deja dudas manda ella. Cada seguridad salió de probar ese caso en las oraciones apartadas.
    static readonly HashSet<int> Clitics = Set("me te se nos le les lo la los las"), Things = Set("lo la los las"), Persons = Set("yo vos usted ustedes ella ellos nosotros quien alguien nadie"),
        Asides = Set("no ya nunca siempre tampoco tambien recien ahi ahora hoy ayer anoche primero despues luego igual manana"),   // caben entre el sujeto y el verbo
        Joins = Set("y e o u ni pero que si porque cuando como donde mientras aunque entonces asi pues sino"),
        Places = Set("a de con en por para desde hasta sin sobre entre al del"),
        Times = Set("lunes martes miercoles jueves viernes sabado domingo dia mes ano semana finde sprint verano invierno otono primavera feriado navidad trimestre cuatrimestre semestre quincena tarde noche manana mediodia rato momento vez veces hora minuto segundo #"),   // #: "el 24 ceno con mi vieja"
        Loose = [.. Times, .. Set("fin proximo proxima verdad final poco resto medio amor vida cielo corazon toque consulta pregunta")],   // no hacen nada: "el lunes arranco", "mi amor llego tarde"
        Topics = Set("toque consulta pregunta quincena"),   // "la consulta quedó para el jueves", pero "una consulta te molesto"
        Determiners = Set("un una del al este esta ese esa aquel aquella mi tu su nuestro nuestra otro otra cada ningun ninguna algun alguna primer"),
        Follows = Set("los las unos unas mis tus sus todo todos toda todas mal bien ayer anoche hoy"),
        Again = Set("nuevo vuelta a una uno todo mas menos golpe"),
        Doing = Set("estas esta estan andas andan vas va van haces hacen sos es son quedo ves ven"),
        Being = Set("es esta son estan era fue tiene se"),
        Verbal = Set("si mientras cuando donde ahi ya ahora primero despues luego siempre nunca tampoco tambien"),
        Gone = Set("ayer anoche anteayer"),
        Happened = Set("algo lo eso esto un"),
        Past = Set("lo te le les ya yo ayer anoche anteayer recien todavia aun"),
        Never = Set("yo todavia aun ayer anoche anteayer"),   // "todavía no llegué"
        Maybe = Set("capaz quiza quizas ojala probablemente posiblemente"),
        Doubts = Set("dios que cuando aunque mientras hasta para sin ojala quiza quizas vez talvez capaz acaso donde como quien cuanto apenas antes salvo ni favor solicito ruego pido agradezco"),
        Deciding = Set("definir confirmar consultar chequear verificar calcular decidir elegir pasame"),   // sin "como": "elegir como proveedor"
        Knowing = Set("idea confirmame saber sabes sabe saben sabemos sabia sabias decime dime digame decile decirme decirte preguntar pregunto preguntale preguntame averigua averiguar cuentame entiendo entiende entender entendes explicame explicar explicarme expliques explique contame contale cuento cuentes cuente decis dices contar contarte digas diga digan descifrar avisame avisale fijate mostrame ver veremos"),
        Having = Set("tiene tienes tenes tengo tenemos hay veo"),   // "no hay por qué", pero "hay como veinte"
        Itself = Set("funciono fallo exploto costo gusto encanto importo resulto sobro colapso crasheo estallo"), Alone = Set("funciono crasheo"), Bursts = Set("exploto colapso estallo"),   // nadie lo dice de sí mismo; "colapsó la base", pero "si no duermo, colapso"
        Coming = Set("llego falto fallo quedo sobro llamo exploto funciono"),   // el que lo hizo suele ir detrás: "llego el paquete"
        Masculine = Set("el un este ese aquel del al otro ningun eso esto aquello"),
        Links = Set("y e o pero si"), Whom = Set("me te se nos le les"), Along = Set("ya si tambien tampoco y o"), Here = Set("arriba abajo aca alla aqui ahi al"),
        AfterYou = Set("no ya me te se nos lo la los las le les y o que tambien tampoco siempre nunca solo sola mismo misma si como en con por de a para mas ahora hoy aca aqui ahi alla casi aun todavia cuando donde quien cual cuanto primero tranquilo tranquila di ve ven haz pon sal ten"),
        Hows = Set("haces hacen hace decis dices dicen dice pasa paso queres quieres quiere sos es son fue buscas"),
        Looking = Set("mira mire miren"),
        Without = Set("ni tengo tenes tienes tiene tenemos tienen alguna"),   // "no tengo idea cuándo"
        Tell = Set("dime decime digame contame cuentame"),
        Told = Set("paso pasa dijo dijeron dice dicen hizo hicieron contesto contestaron conto pidio pidieron pregunto preguntaron respondio trajo gusta gusto conviene falta parece molesta preocupa duele sirve"),
        Said = Set("dije dijo dijeron comente conte explique"),
        Letting = Set("aviso avisamos digo decimos muestro mostramos"),   // MS: 2026-12-24: "te aviso cómo me fue", pero "puse el aviso como dijiste"
        Quoting = Set("dije dijo dijeron dice dicen decia decian diria dirian habia habiamos"),   // "te digo como decía mi abuelo"
        Feels = Set("duele falta gusta gusto molesta preocupa conviene sirve"),
        Wants = Set("necesitas necesita necesito hago haces hace hacen hiciste hizo hicieron hacemos queres quieres quiere paso pasa pensas piensas opinas preferis prefieres buscas dijo dijeron"),
        Whoever = Set("sepa corresponda pregunte necesite consulte quiera pueda tenga pida venga sea"),   // "preguntale a quien sepa", "consultar donde corresponda"
        // Lo que rodea a "esta" cuando es una cosa ("dame esta en talle L", "esta de Laura es mejor") y no "está".
        Picks = Set("dame pasame pasale mandame mandale dejame dejale probate comprame comprate elegime guardame guardale mostrame mostrale traeme llevate llevame llevale poneme ponele cambiame cambiale pago"),
        Looks = Set("fijate mira mire espera espero dice dicen creo parece veo digo sabes viste"),
        Usual = Set("siempre nunca casi solo recien igual hoy ahora mejor todavia"), Middle = Set("cambio menos ejemplo particular mi vos"), When = Set("hoy ahora primero despues manana"),
        States = Set("vacaciones viaje licencia moda mas acuerdo diez paso guardia novio novia franco visita vuelta baja regreso luto fiesta joda turno buen mal mala compras camino oferta lujo locos terror pie pedo parto examen examenes onda noche dia cumple cumpleanos campamento gira paseo remate testigo orto carajo reunion mudanza obra obras paro"),
        Moves = Set("veni aviso dijo llamo conto escribio contesto respondio publica practica medica critica valida especifica hay anda andaba funciona funcionaba corre sale salio viene vino llega llego iba fue entra entro cae cayo"),   // no se llevan nada: "funciona, está bien"
        Feminine = Set("mano foto moto radio modelo"), Female = Set("vez voz luz red clase calle noche tarde parte llave clave base frase nube serie sede flor mujer senal carcel miel piel ley imagen orden paz cruz raiz leche nave torre fuente fiebre suerte muerte corriente carne"),
        Wishes = Set("sea vaya tenga haga pueda quiera sepa venga salga vea diga este haya ponga traiga siga pida corra entienda vuelva revuelva elija");

    static HashSet<int> Set(string words) => [.. words.Split(' ').Select(w => Hash(w))];
    static int At(Work work, int i) => i >= 0 && i < work.Count && work.Tokens[i].Core ? work.Tokens[i].Hash : 0;
    static bool Article(int hash) => Determiners.Contains(hash) || hash == Hash("el") || hash == Hash("la");

    // ¿Antes de "porque" ya hay algo que pasa? Entonces es la causa y no otra pregunta.
    static bool Causes(int i, Work work) { while (--i >= 0) if (Verb(i, work) || Doing.Contains(At(work, i))) return true; return false; }

    // Quién lo hizo: 1, está a la vista ("el cliente no me mando", "se corto"); 2, también, con una palabra en el medio ("el servidor nuevo"); -1, no hay nadie y puede ser yo ("ya termino", "el lunes arranco", "no llego"); 0, no se sabe ("me mando", "Juan mando").
    static int Subject(int i, string text, Work work)
    {
        int k = i - 1, near = At(work, k), open = near == Hash("me") ? 0 : -1;
        if (near == Hash("se") || At(work, k - 1) == Hash("se") && Clitics.Contains(near) && !Things.Contains(near)) return 1;   // "se me complico"
        bool thing = false;
        for (; Clitics.Contains(At(work, k)) || Asides.Contains(At(work, k)); k--) thing |= Things.Contains(At(work, k));
        if (At(work, k) == Hash("#") && (What(work, k - 1) & Kind.Noun) != 0 && !Loose.Contains(At(work, k - 1))) k--;   // MS: 2026-12-23: "la tarea 5 quedó pendiente"
        int who = At(work, k);
        if (who == 0 || who == Hash("yo") || Joins.Contains(who) || At(work, k - 1) == Hash("que") && At(work, k - 2) == Hash("yo")) return open;   // "yo que vos no compro nada"
        if (near == Hash("me") && (At(work, k - 1) == Hash("con") || Article(At(work, k - 1)) && At(work, k - 2) == Hash("con"))) return -1;   // MS: 2026-12-23: "con mi hermano no me hablo"
        if (Persons.Contains(who)) return Free(k - 1, work) ? 1 : open;   // "¿a quién le mando el mail?", "si no hay nadie entro"
        for (; At(work, k - 1) == Hash("de") || At(work, k - 1) == Hash("del") || At(work, k - 2) == Hash("de") && Article(At(work, k - 1)); k--) k -= At(work, k - 1) == Hash("de") || At(work, k - 1) == Hash("del") ? 1 : 2;   // "la chica de ventas"
        bool The(int j) => Article(At(work, j)) && Text(j, text, work).IndexOfAny('á', 'é') < 0;   // "si está abierto compro pan"
        int a = The(k - 1) ? k - 1 : The(k - 2) ? k - 2 : k;   // "el servidor", "el servidor nuevo"
        if (thing || Loose.Contains(At(work, k)) && !(At(work, k) == Hash("#") && (At(work, a) == Hash("la") || work.Tokens[k].Length > 2)) && !(Topics.Contains(At(work, k)) && a == k - 1 && At(work, a) != Hash("un") && At(work, a) != Hash("una")) || a < k - 1 && Loose.Contains(At(work, a + 1)) && At(work, a + 1) != Hash("segundo") || Places.Contains(At(work, a)) || !Free(a - 1, work)) return open;   // "el auto lo dejo en el taller"
        if (a == k) return (What(work, k) & Kind.Name) != 0 || who == Hash("mama") || who == Hash("papa") ? near == Hash("me") && Article(At(work, i + 1)) ? 1 : 0 : open;   // "Juan mando el mail", pero no "apenas termino"
        return k - a > 1 && (What(work, k) & Kind.Verb) != 0 ? open : k - a;   // "cuando el jefe pregunta le contesto"
    }

    // MS: 2026-12-23: lo que puede ir antes de quien lo hizo: nada, "que", "y", cuándo u otra cosa. Un verbo se lo lleva: "si contesta el cliente te llamo", "cuando termino la reunión te aviso".
    static bool Free(int i, Work work) => At(work, i) is var w && (w == 0 || Joins.Contains(w) || Asides.Contains(w) || Loose.Contains(w) || (What(work, i) & (Kind.Noun | Kind.Verb)) == Kind.Noun);

    // MS: 2026-12-23: "vos qué opinás", "vos no trabajás"; pero "vos tenés ganas" y "vos con dudas" son cosas, y "que vos vengas" o "vos eras" van sin tilde.
    static bool AfterVos(int i, Work work)
    {
        if (Unlike.Contains(At(work, i)) || At(work, i) == Hash("ganas") && (At(work, i + 1) == Hash("de") || At(work, i + 1) == Hash("no") || i + 1 >= work.Count)) return false;
        int k = i - 1;
        for (; Clitics.Contains(At(work, k)) || Asides.Contains(At(work, k)) || Asking.Contains(At(work, k)) || At(work, k) == Hash("si"); k--)
            if ((At(work, k) == Hash("que") || At(work, k) == Hash("cuantas") || At(work, k) == Hash("cuantos")) && (What(work, i) & Kind.Noun) != 0 && !Doing.Contains(At(work, i))) return false;   // "vos qué marcas usás"
        return At(work, k) == Hash("vos") && !Verb(k - 1, work) && !Places.Contains(At(work, k - 1)) && At(work, k - 1) != Hash("menos");
    }
    static readonly HashSet<int> Unlike = Set("eras creas vengas salgas");

    static ReadOnlySpan<char> Text(int i, string text, Work work) => i >= 0 && i < work.Count && work.Tokens[i].Core ? text.AsSpan(work.Tokens[i].At, work.Tokens[i].Length) : default;

    static readonly HashSet<int> Finished = [.. "ado ido dos ada ida das cho cha".Split(' ').Select(w => Hash(w, '~'))];
    static bool Verb(int i, Work work) => (What(work, i) & (Kind.Noun | Kind.Verb)) == Kind.Verb;

    // ¿Desde acá sigue un verbo? "no anda", "me gusta", "la dejo", "sirve"; "la mesa" no.
    static bool Acts(int i, string text, Work work)
    {
        int w = At(work, i);
        if (w == Hash("no")) return At(work, i + 1) != 0;
        if (Whom.Contains(w)) return true;
        if (!Things.Contains(w)) return Verb(i, work);
        return Verb(i + 1, work) || Persons.Contains(At(work, i + 2)) && At(work, i + 1) != Hash("que") || (w == Hash("la") || w == Hash("las")) && Text(i + 1, text, work).EndsWith("o") && !Feminine.Contains(At(work, i + 1)) || w == Hash("lo") && (What(work, i + 1) & Kind.Verb) != 0;
    }

    static Kind What(Work work, int i) => i >= 0 && i < work.Count && work.Tokens[i].Core ? work.Tokens[i].Kind : Kind.None;

    // "ayer me mando un audio", "el mail que mande ayer": con eso al lado no puede ser "yo mando" ni "que mande". No cuenta "desde ayer espero" ni "mando el informe de ayer".
    static bool Yesterday(int i, Work work)
    {
        for (int k = i - 1; k >= i - 4 && At(work, k) != 0 && !Joins.Contains(At(work, k)); k--)
            if (Over(k, work)) return !Verb(k - (Gone.Contains(At(work, k)) ? 1 : Article(At(work, k - 2)) ? 3 : 2), work);   // MS: 2026-12-23: "lo que me pediste ayer lo mando hoy"
        for (int k = i + 1; k <= i + 6 && At(work, k) != 0 && !Joins.Contains(At(work, k)); k++) if (Over(k, work)) return true;   // "hable con Juan ayer"
        return false;
    }

    // "ayer", "el lunes pasado", pero no "desde ayer" ni "el informe de la semana pasada".
    static bool Over(int k, Work work) => Gone.Contains(At(work, k)) ? !Places.Contains(At(work, k - 1)) && !(k > 0 && Finished.Contains(work.Tokens[k - 1].Tail) && At(work, k - 1) != Hash("mucho"))   // "reviso los cambios subidos ayer"
        : (At(work, k) == Hash("pasado") || At(work, k) == Hash("pasada")) && Times.Contains(At(work, k - 1)) && !Places.Contains(At(work, k - 2)) && !Places.Contains(At(work, k - 3));

    // 1: "ya lo revise", "ayer termine tarde" solo pueden ser "revisé", "terminé". -1: después de "que", "cuando" o "no" también puede ser "que lo revise". 0: no se sabe.
    static int Did(int i, Work work)
    {
        bool mine = false;
        for (int k = i - 1, verb = i; k >= 0; k--)
        {
            int w = At(work, k);
            if (w == Hash("que") && (Things.Contains(At(work, k - 1)) || Article(At(work, k - 2)) && !Loose.Contains(At(work, k - 1)))) return 0;   // "lo que te mande", "el mail que te mande"
            if (Doubts.Contains(w) || w == Hash("no") && k == verb - 1 && !Never.Contains(At(work, k - 1))) return -1;
            if (k == verb - 1 && (Clitics.Contains(w) || w == Hash("no"))) verb = k;
            mine |= k >= verb - 1 && Past.Contains(w);
        }
        return mine ? 1 : 0;
    }

    // "hice el envio": después de un artículo no va un verbo. Con "el" al empezar puede ser "él envió".
    static bool Noun(int i, Work work) => Determiners.Contains(At(work, i - 1)) || At(work, i - 1) == Hash("el") && (At(work, i - 2) != 0 || !Article(At(work, i + 1)) || Loose.Contains(At(work, i + 2)));   // "el envío el lunes"

    static readonly HashSet<int> Greets = Set("dale ok oka okey listo bueno perfecto genial che gracias joya buenisimo hola obvio claro");

    // MS: 2026-12-24: ¿La frase empieza acá? "uh qué garrón" y "jaja qué boludo", como "qué garrón". Sin "ay", que puede ser "hay" ("ay que comprar pan").
    static bool Opens(int i, Work work) => At(work, i - 1) is var w && (w == 0 || Cries.Contains(w) && At(work, i - 2) == 0);
    static readonly HashSet<int> Cries = Set("uh uy ah eh uf ufa che epa opa wow ja jaja jajaja jajajaja jeje");

    static bool Greeted(int w) => Greets.Contains(w) || Hails.Contains(w);   // "hola juan estas?"

    // MS: 2026-12-24: "envio", "envie", "evaluo", "actue": sin tilde no existen y hay que elegir entre "envío" y "envió" o entre "envíe" y "envié". Quién lo hizo o qué pasa después se ve recién al cerrar la frase.
    static bool Waits(ReadOnlySpan<char> w, int i, Work work) => w[^1] is 'o' or 'e' && w[^2] is 'i' or 'u' && (Article(At(work, i + 1)) || Whenever(i, work));

    // "cuando envio", "si le envio", "cada vez que lo envio".
    static bool Whenever(int i, Work work)
    {
        if (At(work, i - 1) == Hash("me") && At(work, i - 2) == Hash("si")) return false;   // "si me envió la factura": nadie se la envía a sí mismo
        int k = i - 1; while (Clitics.Contains(At(work, k)) || Asides.Contains(At(work, k))) k--;
        return Whens.Contains(At(work, k)) || At(work, k) == Hash("bien") && At(work, k - 1) == Hash("ni") || At(work, k) == Hash("que") && (At(work, k - 1) == Hash("vez") && At(work, k - 2) == Hash("cada") || At(work, k - 1) == Hash("siempre"));
    }
    static readonly HashSet<int> Whens = Set("cuando si apenas mientras");

    bool Barred(ReadOnlySpan<char> form, int i, string text, Work work)
    {
        char last = form[^1];
        if (form[^2] is not ('i' or 'í' or 'u' or 'ú')) return last == 'ó' && (Noun(i, work) || Me(form, i, text, work));   // "cuando sonó el teléfono"
        if (last is not ('ó' or 'é') && form[^2] is not ('í' or 'ú') || last is not ('ó' or 'é' or 'o' or 'e')) return false;
        bool when = Whenever(i, work), once = when && Once(text, i, work);
        bool gone = Yesterday(i, work);
        // MS: 2026-12-24: "si ya envié todo", "recién envié el mail", "cuando envié el mail anoche": nunca "envíe".
        if (last is 'é' or 'e') return gone || Done(i, work) ? last == 'e' : when && once == (last == 'e');   // "cuando envíe el mail te aviso", "cuando envié el form se rompió todo"
        bool behind = Behind(i, text, work), ago = Ago(work);
        if (last == 'o') return !Noun(i, work) && (behind || ago || when && once || gone && (Clitics.Contains(At(work, i - 1)) || Asides.Contains(At(work, i - 1))));   // "ayer no evaluó nada"
        return Noun(i, work) || Titled(i, work) || !behind && !ago && (when || Me(form, i, text, work));
    }

    // MS: 2026-12-24: "Fecha envio", "Costo flete envio": el título de una columna. Una fecha no envía nada.
    static bool Titled(int i, Work work)
    {
        int k = i - 1;
        while (Labels.Contains(At(work, k))) k--;
        return k < i - 1 && At(work, k) == 0 && Mailed.Contains(At(work, i));   // "Precio varió mucho", "Estado cambió a cerrado"
    }
    static readonly HashSet<int> Mailed = Set("envio reenvio desvio"), Labels = Set("fecha fechas hora dia plazo tiempo costo costos precio precios valor valores tarifa tarifas gasto gastos flete monto total importe peso cantidad nro numero num codigo cod id tipo tipos estado metodo metodos forma modo medio zona zonas direccion domicilio datos detalle detalles descripcion observacion observaciones comentario comentarios motivo guia etiqueta etiquetas comprobante remito orden seguimiento mail correo porcentaje concepto origen destino");

    // "si ya lo envié", "recién envié".
    static bool Done(int i, Work work)
    {
        int k = i - 1;
        for (; Clitics.Contains(At(work, k)) || Asides.Contains(At(work, k)); k--) if (At(work, k) == Hash("recien")) return true;
        return At(work, k) == Hash("si");
    }

    // Quién lo hizo, detrás: "ya lo envió soporte", "se lo envió Pablo", "me lo envió el cliente", "recién envió el pedido el vendedor". En "lo envío el lunes" no hay nadie.
    static bool Behind(int i, string text, Work work)
    {
        int k = i + 1, w = At(work, k);
        if ((What(work, k) & (Kind.Name | Kind.Verb)) == Kind.Name && !Loose.Contains(w)) return true;
        bool given = Things.Contains(At(work, i - 1));
        if (Desks.Contains(w) && (given || Owns.Contains(At(work, k + 1)))) return true;
        bool The(int j) => Owns.Contains(At(work, j)) && At(work, j + 1) != 0 && !Loose.Contains(At(work, j + 1)) && !Loose.Contains(At(work, j + 2)) && (Text(j, text, work)[^1] == 's' || Text(j + 1, text, work)[^1] != 's');   // en "si te envío la factura, la pagás" no hay nadie
        return The(k) && (given || The(k + 2) || !Places.Contains(At(work, k + 2)) && !Joins.Contains(At(work, k + 2)) && The(k + 3));
    }
    static readonly HashSet<int> Owns = Set("el la los las un una mi tu su mis tus sus"), Desks = Set("soporte ventas compras sistemas contaduria contabilidad logistica rrhh deposito administracion finanzas legales facturacion cobranzas tesoreria marketing gerencia recepcion infra desarrollo calidad auditoria");

    // "hace una hora", "hace un rato"; pero no "hace una hora que espero".
    static bool Ago(Work work)
    {
        for (int k = 0; k < work.Count - 2; k++)
            if (At(work, k) == Hash("hace") && (Times.Contains(At(work, k + 2)) || Since.Contains(At(work, k + 2))) && At(work, k + 3) != Hash("que")) return true;
        return false;
    }

    // MS: 2026-12-24: "le envio el presupuesto", "vacio la tabla y pruebo": sin nadie a la vista es de uno, "envío" y no "envió", como en "ya termino". En "el link que te envio" no se sabe.
    bool Me(ReadOnlySpan<char> form, int i, string text, Work work)
    {
        int k = i - 1;
        if (At(work, k) == Hash("nos") || Yesterday(i, work) || Subject(i, text, work) >= 0 || !Mine(form, i, work)) return false;
        while (Clitics.Contains(At(work, k)) || Asides.Contains(At(work, k))) k--;
        int w = At(work, k);
        return w == 0 || w == Hash("yo") || Loose.Contains(w) || Greets.Contains(w) || Verb(k, work) || w == Hash("y") && (What(work, k - 1) & Kind.Verb) != 0 && Text(k - 1, text, work).EndsWith("o");   // "adjunto y envío"
    }

    // Falso si esa forma no puede ir en ese lugar. Si puede, ajusta la seguridad que se le pide. thing: sin la tilde también es una cosa o cómo es ("cambio", "fijo", "corte").
    bool Fits(ReadOnlySpan<char> form, int i, string text, bool thing, bool full, bool asks, Work work, ref double sure)
    {
        if (form.Length < 4 && form[^1] != 'ó') return true;
        int before = At(work, i - 1), after = At(work, i + 1);
        bool verb = Clitics.Contains(before) || Asides.Contains(before) || Persons.Contains(before);
        char last = form[^1];
        bool gone = last is 'ó' or 'é' && !Places.Contains(before) && Yesterday(i, work);   // después de "con" o "de" no va un verbo
        if (last == 'ó')
        {
            if (thing && Persons.Contains(before) && after == Hash("no") || form is "creó" && after == Hash("que")) return false;   // MS: 2026-12-24: "ella trabajo no tiene", "ella creo que viene"
            if (sure >= 1 && before != Hash("ayer") && (What(work, i - 1) & Kind.Noun) == 0 && Text(i - 1, text, work) is [.., 'a' or 'e' or 'i', 'r']) return false;   // MS: 2026-12-24: "tu idea de agregar voseo"
            if (thing && !verb && (Being.Contains(after) || before == Hash("que") && Places.Contains(At(work, i - 2)))) return false;   // "el menú inicio está vacío", "¿en qué paso falla?"
            int self = work.Tokens[i].Hash, who = form is "bajó" or "salvó" ? 0 : Subject(i, text, work);   // "bajo la mesa", "salvo el lunes"
            // MS: 2026-12-23: "me paso que", "me fallo el deploy": eso no lo dice nadie de sí mismo.
            bool other = (before == Hash("me") || before == Hash("nos")) && form is "falló" or "avisó" or "contestó" or "confirmó" or "gustó" or "encantó"
                || before == Hash("nos") && Ours.Contains(self)   // MS: 2026-12-24: "nos mando el mail", "nos acompaño el jefe"; "nos saco una foto" sí puede ser "yo"
                || form is "pasó" && (after == Hash("que") && Clitics.Contains(before) || before == Hash("me") && Happened.Contains(after) || after == Hash("nada") && At(work, i + 2) != Hash("mas"))
                || after == Hash("nadie") || after == Hash("alguien")   // "no llamo nadie"
                || Alone.Contains(self) && after != Hash("de") && after != Hash("si") || Bursts.Contains(self) && (Article(after) || after == Hash("todo") || before == Hash("ya")) || after == Hash("nada") && At(work, i + 2) != Hash("mas") && (full || At(work, i + 2) != 0) && Coming.Contains(self) || form is "llegó" && (before == Hash("te") && asks || before != Hash("te") && Whom.Contains(before))
                || form is "llamó" && before == Hash("me") && Article(after) && after != Hash("el") && after != Hash("la")   // "me llamo mi vieja"
                || (after == Hash("error") || At(work, i + 2) == Hash("error")) && (Whom.Contains(before) && before != Hash("se") || form is "tiró" or "saltó" && before == 0 && (i == 0 || work.Tokens[i - 1].Closes));   // "me tiro un error", pero "si no valida, tiro un error"; "funciono bien", "no me llego nada", "¿te llego?"
            if (who < 0 && !Mine(form, i, work)) who = 0;
            // MS: 2026-12-23: sin nadie a la vista puede ser "yo", y en un chat casi siempre lo es ("no llego", "¿le paso el ticket?", "aguantá que ya termino"). Quedan los que una persona no dice de sí misma y los que tienen al que lo hizo detrás ("llego el paquete").
            if (who < 0 && !other && !gone)
            {
                bool there = Coming.Contains(self) && (What(work, i + 1) & Kind.Name) != 0 && !Whom.Contains(before) || Coming.Contains(self) && Article(after) && after != Hash("al") && after != Hash("del") && At(work, i + 2) != 0 && !Loose.Contains(At(work, i + 2)) && (self != Hash("llamo") || !Clitics.Contains(before) || after != Hash("el") && after != Hash("la")) && (self != Hash("quedo") || before != Hash("me") || after != Hash("el") && after != Hash("la"));
                bool what = form is "pasó" && (before == Hash("que") ? i - 2 : Clitics.Contains(before) && At(work, i - 2) == Hash("que") ? i - 3 : -9) is > -9 and var q && (Opens(q + 1, work) || Things.Contains(At(work, q)) || Knowing.Contains(At(work, q)) || At(work, q) == Hash("se")) && (What(work, i + 1) & Kind.Verb) == 0;   // "que te paso?", "lo que paso", pero "¿qué paso falta?"
                if (!there && !what && !(asks && before == Hash("ya")) && !Itself.Contains(self)) return false;
                if (there) sure = Math.Min(sure, 0.9);
                if (what && before == Hash("que") && Knowing.Contains(At(work, i - 2))) sure = 0.8;   // "no tengo idea qué pasó"
                if (there || what || asks || Clitics.Contains(before) || before == Hash("no")) return true;
            }
            sure = gone && before == Hash("me") ? 0.1 : other || gone && (!thing || verb) ? 0.4 : who < 0 ? Loose.Contains(before) ? 1 : Math.Max(sure, 0.998) : who == 0 && before == Hash("me") ? Math.Max(sure, 0.985) : who > 0 && (!thing || verb || form is "pasó" || who == 1 && (Article(after) || Follows.Contains(after) || Itself.Contains(self))) ? 0.4 : sure;   // "el menú inicio", pero "el cliente mando un mail"
        }
        else if (last == 'é')
        {
            if (before == Hash("se")) return false;
            // MS: 2026-12-23: "capaz me compre otra", "te llame quien te llame"; y si la frase sigue con otra orden, es de usted: "entre a la web y haga clic".
            int from = i - 1; while (Clitics.Contains(At(work, from)) || At(work, from) == Hash("no")) from--;
            if (form is not "esté")
            {
                if (At(work, from) == Hash("cuando") && !gone && !Forgets(from, work) && !(full && Once(text, i, work))) return false;   // "cuando entre a la oficina avisame", pero "cuando entré no había nadie"
                if (Maybe.Contains(At(work, from)) || At(work, from) == Hash("vez") && At(work, from - 1) == Hash("tal") || !full && from == i - 1 && At(work, from) == 0) return false;
            for (int k = i + 1; k < work.Count; k++) if (At(work, k) == work.Tokens[i].Hash && (Doubts.Contains(At(work, k - 1)) || Doubts.Contains(At(work, k - 2)) || At(work, k - 1) == Hash("no")) || At(work, k) != Hash("este") && At(work, from) == 0 && (At(work, k - 1) == 0 || At(work, k - 1) == Hash("y")) && (Wishes.Contains(At(work, k)) || (What(work, k) & Kind.Verb) != 0 && Wish(Text(k, text, work))) || At(work, from) == 0 && ((At(work, k) == Hash("su") || At(work, k) == Hash("sus")) && before != Hash("me") || At(work, k) == Hash("favor"))) return false; }
            bool sole = !Clitics.Contains(before) && before != Hash("yo") && !Article(after);   // "ayer corte de luz"
            int did = gone ? 1 : Did(i, work);
            if (form is not ("bebé" or "esté")) sure = Forgets(from, work) ? 0.3 : At(work, from) == Hash("cuando") ? 0.5 : did > 0 ? sole && thing ? 0.9 : At(work, from) is var not && (not == Hash("todavia") || not == Hash("aun")) ? 0.2 : sole && sure < 1 ? 0.5 : 0.05 : Math.Max(sure, did < 0 ? 0.98 : Verbal.Contains(before) ? 0.99 : before == 0 ? full ? 0.9 : 0.97 : 0);   // "luego ingrese la clave": puede ser usted
            if ((!thing || Article(after) || Clitics.Contains(before)) && Sent(form, i, work)) sure = 0.05;
            if (full && before == 0 && form is not ("bebé" or "esté")) sure = Math.Min(sure, Story(i, text, thing, work));
            // MS: 2026-12-24: "me loguee y no anda": con "me" o "lo" delante no es una orden, y sin "que" tampoco un deseo; "me cueste lo que me cueste", sí.
            if (sure >= 1 && Clitics.Contains(before) && (What(work, i) & Kind.Noun) == 0 && from >= -1 && (At(work, from) == 0 || At(work, from) == Hash("y") || At(work, from) == Hash("pero")) && i + 1 < work.Count && after != Hash("o") && after != Hash("lo") && after != Hash("a") && after != Hash("quien")) sure = 0.5;
        }
        else if (form.IndexOfAny("áéíóú") is >= 0 and var tilde && form.Length - tilde > 3 && !Asking.Contains(work.Tokens[i].Hash))   // "número", "pública"; pero no "dónde": "no sé dónde está"
        {
            if (last == 'a' && !form.StartsWith("últim") && form is not "lástima" && (before == 0 || (What(work, i - 1) & Kind.Noun) != 0 || Article(At(work, i - 2))) && ((before == 0 || form is "válida" && At(work, i - 2) == Hash("la")) && (after == Hash("que") || after == Hash("si") || after == Hash("al") || after == Hash("solo")) || before == 0 && after == Hash("por") && At(work, i + 2) != Hash("#") || (What(work, i + 1) & Kind.Noun) != 0)) return false;   // MS: 2026-12-23: "la función valida datos", "valida que exista"
            if (before == Hash("el") && last == 'o' && (after == Hash("la") && ((What(work, i + 2) & (Kind.Noun | Kind.Verb)) == Kind.Noun || !Verb(i + 2, work) && !Folks.Contains(work.Tokens[i].Hash)) && !Loose.Contains(At(work, i + 2)) || Objects.Contains(after))) return false;   // MS: 2026-12-24: "el termino la tarea"
            if (before == Hash("no") || before == 0 && after == 0 || last == 'a' && (Masculine.Contains(before) || Masculine.Contains(At(work, i - 2)))) return false;   // MS: 2026-12-23: "no valida", "¿valida?", "eso valida", "el back valida"
            if (before == Hash("la") && Her(form, i, full, work)) return false;
            bool of = after == Hash("de") || after == Hash("del"), again = Again.Contains(At(work, i + 2)), que = before == Hash("que") && (Things.Contains(At(work, i - 2)) || At(work, i - 2) == Hash("el"));
            if (of && (i + 2 >= work.Count || again && !Article(before) && before != Hash("lo")) || que && last != 'o') return false;   // "publico de nuevo", "lo que publicas"
            if (before == Hash("lo") ? last != 'o' : before == Hash("la") ? last == 'o' : before == Hash("los") || before == Hash("las") ? last != 's' : Clitics.Contains(before) || Persons.Contains(before) || Verbal.Contains(before) || Maybe.Contains(before) || Times.Contains(before) && !(before == Hash("#") && last == 's')) return false;   // "los valida", "te publico", "ojalá celebre", pero "3 máquinas"
            if (form is "página" && ((What(work, i - 1) & Kind.Noun) != 0 && Article(At(work, i - 2)) || before == Hash("que") && (What(work, i - 2) & Kind.Noun) != 0 && Article(At(work, i - 3)))) return false;   // "la grilla pagina mal"
            sure = last == 'o' && Plenty.Contains(before) && (What(work, i) & Kind.Noun) == 0 ? 0 : of && !again && last != 'a' ? 0.35 : before == 0 ? Math.Max(sure, 0.985) : before == Hash("lo") && !form.StartsWith("últim") ? Math.Max(sure, 0.97) : Determiners.Contains(before) && last != 's' || before == Hash("el") && last != 'a' ? 0.35 : Article(after) || Follows.Contains(after) || after == Hash("lo") ? Math.Max(sure, 0.97) : sure;
        }
        return true;
    }

    static readonly HashSet<int> Ours = Set("mando aviso llamo cobro paso ayudo acompano engano conto toco falto quedo llego costo alcanzo sobro invito confirmo contesto explico pregunto mato canso presto regalo dejo hablo trato complico salvo recomendo saludo echo rechazo aprobo atraso supero informo ensalzo enseno mostro presento entrego asigno");
    static readonly HashSet<int> Plenty = Set("mucho poco tanto demasiado hay sin con");   // MS: 2026-12-24: "hay mucho tránsito", "sin público"
    static readonly HashSet<int> Daily = Set("los las unos unas mis tus sus todo todos toda todas cada ayer anoche hoy manana siempre nunca mucho");

    // MS: 2026-12-24: "el sp la valida", "no la critica nunca", "la practica todos los días": "la" es lo que se valida o se practica. En "la fábrica cerró" o "leí la crítica del libro" es un artículo.
    static bool Her(ReadOnlySpan<char> form, int i, bool full, Work work)
    {
        int prior = At(work, i - 2), after = At(work, i + 1);
        if (form is "válida" or "íntegra" or "líquida") return !Being.Contains(prior) && !Places.Contains(prior) && !Being.Contains(after);
        if (form is not ("pública" or "práctica" or "crítica" or "fábrica" or "fórmula") || Being.Contains(prior) || Verb(i - 2, work) || after == Hash("este")) return false;   // "¿esta es la fábrica?", "que la fábrica esté cerrada"
        if (after == Hash("de") || after == Hash("del") || after == Hash("que") || after == Hash("no") || Clitics.Contains(after) && !Article(after) && !Follows.Contains(after) || Being.Contains(after) || after != 0 && !Daily.Contains(after) && (Asides.Contains(after) || (What(work, i + 1) & Kind.Verb) != 0 && !Article(after))) return false;
        if (prior == Hash("si")) return true;
        if (prior == 0 || Joins.Contains(prior)) return Article(after) && after != Hash("al") || Daily.Contains(after) && after != Hash("siempre") && after != Hash("nunca") && (What(work, i + 2) & Kind.Verb) == 0 || after == Hash("en") && (form is "pública" || !full && i + 3 >= work.Count || Owns.Contains(At(work, i + 2)) && At(work, i + 3) == Hash("casa"));
        return !Places.Contains(prior) && (Asides.Contains(prior) || Persons.Contains(prior) || Article(At(work, i - 3)) || (What(work, i - 2) & Kind.Verb) == 0 && (What(work, i - 2) & (Kind.Noun | Kind.Name)) != 0);
    }

    // "no sé dónde dejé las llaves", "no me acuerdo cuándo lo compré".
    static bool Forgets(int i, Work work) => Asking.Contains(At(work, i)) && At(work, i) != Hash("que") && (At(work, i - 1) == Hash("se") && At(work, i - 2) == Hash("no") || At(work, i - 1) == Hash("acuerdo") || At(work, i - 1) == Hash("idea"));

    // MS: 2026-12-23: "hablé con Juan y me dijo que sí", "busqué en Google y no aparece nada": con eso detrás no es una orden de usted.
    double Story(int i, string text, bool thing, Work work)
    {
        for (int k = i + 1; k < work.Count; k++)
        {
            if (At(work, k) != Hash("y") && At(work, k) != Hash("pero")) continue;
            int v = k + 1;
            bool not = false;
            for (; Clitics.Contains(At(work, v)) || Asides.Contains(At(work, v)) || At(work, v) == Hash("no") || At(work, v) == Hash("ahora"); v++) not |= At(work, v) == Hash("no");
            if (v >= work.Count || (What(work, v) & Kind.Noun) != 0) continue;
            var w = Text(v, text, work);
            if (w.EndsWith("ó") || w.EndsWith("aron") || w.EndsWith("ieron") || w.EndsWith("aba") || w.EndsWith("aban") || w.EndsWith("ía") || w.EndsWith("ían") || Passed.Contains(At(work, v)) || (What(work, v) & Kind.Verb) != 0 && (w.EndsWith("é") || w.EndsWith("í"))) return thing ? 0.5 : 0.1;
            if (not && !thing && (What(work, v) & Kind.Verb) != 0 && !Wish(w)) return 0.5;
        }
        return 1;
    }

    // MS: 2026-12-24: lugares donde no puede ir "mande" y sí "mandé": "no sé si mandé el mail", "creo que dejé la luz prendida", "porque pagué tarde", "desde que actualicé no anda", "mirá lo que compré", "yo no toqué nada", "no me animé a preguntarle".
    // No entran "espero que sí mande", "no creo que mande" ni lo que hacen las cosas ("no sé si funcione", "no sé si llegue").
    bool Sent(ReadOnlySpan<char> form, int i, Work work)
    {
        int self = work.Tokens[i].Hash, from = i - 1;
        if (form is "esté" || Happens.Contains(self) || !Regular(form)) return false;
        bool me = false;
        for (; Past.Contains(At(work, from)) || Clitics.Contains(At(work, from)) || At(work, from) == Hash("no"); from--) me |= At(work, from) == Hash("yo");
        int w = At(work, from), prior = At(work, from - 1);
        if (w == Hash("si")) return prior != Hash("que") && !Neutral.Contains(self);
        if (w == Hash("porque")) return prior != Hash("no");
        if (w != Hash("que")) return !Doubts.Contains(w) && (me || At(work, i - 1) == Hash("me") && At(work, i - 2) == Hash("no") && Selfish.Contains(self));
        if (prior == Hash("desde")) return true;
        if (Things.Contains(prior)) return Looking.Contains(At(work, from - 2));
        int k = prior == Hash("de") ? from - 2 : from - 1, thinks = At(work, k);
        if (!Thinks.Contains(thinks) && !(thinks == Hash("siento") && At(work, i - 1) == Hash("me")) && !(thinks == Hash("mal") && At(work, k - 1) == Hash("menos"))) return false;
        for (k--; Clitics.Contains(At(work, k)); k--) { }
        return At(work, k) != Hash("no") && At(work, k) != Hash("tampoco");
    }
    static readonly HashSet<int> Happens = Set("funcione alcance falte resulte importe baste dure entre sobre"), Neutral = Set("llegue pase quede aplique"),
        Thinks = Set("creo parece pienso supongo calculo se cuenta vi viste veo noto resulta obvio seguro segura claro cierto verdad conte sabes sabias recuerdo acuerdo imagino juro"),
        Selfish = Set("anime entere equivoque quede olvide levante bañe queje case mude acostumbre adapte contagie enferme presente anote registre"), Until = Set("cuando apenas mientras donde quien aunque");

    // "mandé", "saqué", "pagué", "crucé": de un verbo en -ar, y no "vendé", "salé" ni "creé", que sin tilde son de "vender", "salir" y "creer".
    bool Regular(ReadOnlySpan<char> form)
    {
        var stem = form[..^1].ToString();
        return !Is(stem + "er") && !Is(stem + "ir") && (Is(stem + "ar") || stem.EndsWith("gu") && Is(stem[..^1] + "ar") || stem.EndsWith("qu") && Is(stem[..^2] + "car") || stem.EndsWith('c') && Is(stem[..^1] + "zar"));
        bool Is(string verb) => (_lex.Look(verb) & Kind.Spanish) != 0;
    }

    // "es más lindo que este", "lo mismo que este".
    static bool Compared(int i, Work work)
    {
        for (int k = i - 2; k >= 0 && At(work, k) != 0; k--) if (Compares.Contains(At(work, k))) return true;
        return false;
    }
    static readonly HashSet<int> Compares = Set("mas menos mejor mejores peor peores mayor mayores menor menores igual iguales mismo misma mismos mismas otro otra otros otras antes primero distinto distinta diferente prefiero doble");

    // ¿Hay otra cosa en la frase que ya pasó? "no había nadie", "me saludó".
    bool Once(string text, int i, Work work)
    {
        for (int k = 0; k < work.Count; k++)
            if (k != i && (What(work, k) & Kind.Noun) == 0 && Text(k, text, work) is var w && ((w.EndsWith("ó") || w.EndsWith("aste") || w.EndsWith("iste") && w is not "existe" || w.EndsWith("aron") || w.EndsWith("ieron") || w.Length > 3 && w[^1] == 'é' && (What(work, k) & Kind.Verb) != 0 || w.EndsWith("io") && Slid(w) || w.EndsWith("aba") || w.EndsWith("aban") || w.EndsWith("ía") || w.EndsWith("ían") || w is [.., 'í'] && Clitics.Contains(At(work, k - 1)) && (What(work, k) & Kind.Verb) != 0) && w is not "todavía" and not "día" || Passed.Contains(At(work, k))) && !Later(w)) return true;
        return false;
    }
    // "ganaré", "te daré", "importaría": todavía no pasó.
    bool Later(ReadOnlySpan<char> said)
    {
        Span<char> w = stackalloc char[said.Length];
        said.ToLowerInvariant(w);   // "Consideraré"
        int r = w.LastIndexOfAny("éí") - 1;
        return r > 1 && w[r] == 'r' && (r > 2 && w[r - 1] is 'a' or 'e' or 'i' && (_lex.Look(w[..(r + 1)]) & Kind.Spanish) != 0 || Futures.Contains(Hash(w[..(r + 1)])));
    }
    static readonly HashSet<int> Futures = Set("dar ver ser har dir tendr vendr pondr saldr podr querr sabr habr valdr");
    // "rompio", "salio": todavía sin su tilde.
    bool Slid(ReadOnlySpan<char> w)
    {
        Span<char> c = stackalloc char[w.Length];
        w.ToLowerInvariant(c);
        bool raw = _lex.Look(c) == Kind.None;
        c[^1] = 'ó';
        return raw && (_lex.Look(c) & (Kind.Direct | Kind.Doubtful | Kind.Spanish)) != 0;
    }
    static readonly HashSet<int> Passed = Set("vio vieron di fui hice puse tuve pude quise anduve traje dije supe vine era eran fue fueron vi dijo dijeron hizo hicieron tuvo puso vino pudo quiso estuvo hubo dio");

    // ¿Hay un "yo" con esas letras? "quedo" es de "quedar", pero nadie dice "yo cayo".
    bool Mine(ReadOnlySpan<char> form, int i, Work work)
    {
        if ((What(work, i) & Kind.Verb) != 0) return true;
        Span<char> c = stackalloc char[form.Length + 1];
        form.CopyTo(c);
        c[^2] = 'a'; c[^1] = 'r';
        return (_lex.Look(c) & Kind.Spanish) != 0;
    }

    // MS: 2026-12-23: lo que no puede ir delante de la palabra que sigue, opine lo que opine el modelo. "está" no va antes de un sustantivo ni de un verbo ("¿esta almohada sirve?", "¿esta va?"), y "mí", "tú" y "él" tampoco antes de un sustantivo ("a mi torta le falta azúcar", "tu oferta", "el nene").
    // Si para saberlo falta una palabra que todavía no se escribió, tampoco: al cerrar la frase se vuelve a mirar.
    bool Clashes(ReadOnlySpan<char> form, int i, string text, bool full, bool asks, Work work)
    {
        if (form is "cambiaría" or "cambiarías") return !(Article(At(work, i + 1)) && At(work, i + 1) != Hash("al") && At(work, i + 1) != Hash("del") || At(work, i + 1) == Hash("todo") || At(work, i + 1) == Hash("mucho")) && Text(i - 1, text, work) is [.., 'a' or 'n' or 's' or 'd'] and var what && ((What(work, i - 1) & Kind.Noun) != 0 || what.StartsWith("pol"));   // MS: 2026-12-24: "la política cambiaria", pero "tu idea cambiaría todo"
        int before = At(work, i - 1), after = At(work, i + 1), later = At(work, i + 2);
        var next = What(work, i + 1);
        bool noun = (next & Kind.Noun) != 0, verb = (next & Kind.Verb) != 0, starts = before == 0 || Links.Contains(before);
        bool more = !full && i + 2 >= work.Count, nominal = before == 0 || before == Hash("y") || before == Hash("o") || Verb(i - 1, work);   // "el por mayor", "prefiero el para llevar"; pero "un artista como él por haber ganado"
        var said = i + 1 < work.Count ? text.AsSpan(work.Tokens[i + 1].At, work.Tokens[i + 1].Length) : default;
        switch (form)
        {
            // MS: 2026-12-24: "el por qué", "el para llevar", "el cómo", "el a favor y el en contra", "el no sé qué", "que dé el ok".
            case "él" or "tú" when after == Hash("no") && later == Hash("se") && Asking.Contains(At(work, i + 3)): return true;
            case "él" when Asking.Contains(after) && (said.IndexOfAny("áéíóú") >= 0 || before == 0 && !asks && after != Hash("que")) || nominal && (after == Hash("por") || after == Hash("para")) && (Asking.Contains(later) || before == 0 && Raw(i + 2, text, work)) || nominal && (after == Hash("por") || after == Hash("a") || after == Hash("en")) && Deals.Contains(later) || before == Hash("de") && At(work, i - 2) == Hash("que") && Grants.Contains(after): return true;
            case "él" or "tú" when nominal && more && (after == Hash("por") || after == Hash("para") || after == Hash("a") || after == Hash("en")): return true;
            case "tú" when !asks && (after == Hash("por") || after == Hash("para")) && Asking.Contains(later): return true;
            case "sí" when Notes.Contains(after): return true;
            case "mamá": return before == Hash("de") && Scans.Contains(At(work, i - 2)) || after == Hash("izquierda") || after == Hash("derecha");
            case "río": return Persons.Contains(before) && before != Hash("yo") || Text(i - 1, text, work) is "él" or "Él" || People.Contains(before);   // "ella rio", "el abuelo rio"
            case "continúa": return Flows.Contains(before);   // "mejora continua"
            case "él" when after == Hash("si") && (more || later == Hash("de") || later == Hash("del") || later == Hash("al")): return true;   // MS: 2026-12-23: "El sí del cliente llegó ayer"
            case "mí" or "él" when after == Hash("mismo") || after == Hash("misma"): return more || (What(work, i + 2) & Kind.Noun) != 0;   // "vi que el mismo modelo", pero "lo hizo él mismo"
            case "sé" when after == Hash("libre"): return more || (What(work, i + 2) & Kind.Noun) != 0;   // "se libre oficio"
            case "sé": return (after == Hash("la") || after == Hash("las")) && (more || Acts(i + 1, text, work));   // MS: 2026-12-23: "yo no se la di"
            case "él" when said is [.., 'í' or 'ú', 'o'] || (next & Kind.Spanish) == 0 && said is [.., 'i' or 'u', 'o']: return true;   // MS: 2026-12-24: "el envío a la casa": con "envió" se vuelve a mirar
            case "término": return after == Hash("de") && (more || Raw(i + 2, text, work) || Text(i + 2, text, work) is [.., 'a' or 'e' or 'i', 'r', _, _]);   // MS: 2026-12-24: "- termino de probar y subo"
            case "sería": return Felt.Contains(before) && !(before == Hash("vino") && At(work, i - 2) != Hash("la") && Article(At(work, i - 2))) && (before != Hash("esta") || after == 0 || Joins.Contains(after) || Asides.Contains(after) || Prepositions.Contains(after) || Places.Contains(after)) || before == 0 && (after == Hash("y") || i + 1 < work.Count && work.Tokens[i + 1].Part == Part.Comma);   // "está seria hoy", "seria y callada"
            case "sabía": return verb && !Raw(i + 1, text, work) && !Clitics.Contains(after) && said[^1] is 'ó' or 'a' or 'e' or 'ú' && !said.EndsWith("nte");   // "la abuela sabia sonrió"
            case "sí":
                if (before == Hash("o") && (after == Hash("no") || more) && At(work, i - 2) == Hash("si") && At(work, i - 3) == Hash("si")) return true;   // "si sí o si no"
                if (!Persons.Contains(before) || !Verb(i + 1, work)) return false;
                if (!full) return true;
                for (int k = i + 2; At(work, k) != 0 && !Joins.Contains(At(work, k)); k++) if (Verb(k, work)) return true;   // "yo si puedo te ayudo"
                return false;
            case "él" when after == Hash("no") || after == Hash("solo"): return more || (What(work, i + 2) & Kind.Verb) == 0 && Text(i + 2, text, work) is [.., 'a' or 'e' or 'i', 'r'] || after == Hash("solo") && noun | (What(work, i + 2) & Kind.Noun) != 0;   // "el no poder dormir", "el solo hecho"
            case "mí": return noun;
            case "él": return noun && !verb;
            case "tú": return after != 0 && !AfterYou.Contains(after) && (noun && !verb || !(said.EndsWith("s") || said.EndsWith("ste")));
            case "está" or "estás" or "esté" or "estés":
                if (before == Hash("no") || Things.Contains(after) && (before == Hash("como") || before == Hash("donde") || before == Hash("cuando"))) return false;   // "si no está lo dejo", "así como está lo dejo"
                if (before == Hash("ya") && (said.EndsWith("ada") || said.EndsWith("ida")) && !Loose.Contains(after)) return false;   // "ya esta subida la app"
                if (noun || verb || more && (Things.Contains(after) || after == Hash("no") || starts && (Places.Contains(after) || Asking.Contains(after) || Usual.Contains(after))) || Acts(i + 1, text, work)) return true;   // "esta me gusta", "esta la vi", "la mina esta no contesta", pero "está la mesa puesta"
                // MS: 2026-12-24: "creo que este de acá es mejor", pero "no creo que esté de acuerdo" y "ojalá esté de ese lado".
                if (form is "esté" && (before == Hash("que") || before == Hash("aunque")) && (after == Hash("de") || after == Hash("del")) && !States.Contains(later))
                {
                    if (more) return true;
                    for (int k = i + 3; k < work.Count && !Joins.Contains(At(work, k)); k++) if (Does(k, text, work) != Who.None || Acts(k, text, work)) return true;
                }
                bool pair = (What(work, i - 1) & Kind.Noun) != 0 && Article(At(work, i - 2)) && At(work, i - 2) != Hash(form.StartsWith("está") ? "el" : "la"), shown = pair && (Verb(i - 3, work) || Picks.Contains(At(work, i - 3)) || Text(i - 3, text, work) is [.., 'á' or 'é' or 'í'] && (What(work, i - 3) & Kind.Verb) != 0 || after == 0 && Places.Contains(At(work, i - 3)) && At(work, i - 3) != Hash("en") && !Times.Contains(before) || Looks.Contains(At(work, i - 3))), takes = Takes(i, text, work);   // "mirá la foto esta"
                if (after == 0 ? !full && When.Contains(before) || starts || shown || takes || (What(work, i - 1) & Kind.Verb) != 0 && before != Hash("hay") && !(Things.Contains(At(work, i - 2)) && Verb(i - 1, work)) || before == Hash("mas") || before == Hash("solo") || before == Hash("primero")   // "la otra no, esta", "¿uso esta?"
                    : takes && (said.Length < 3 || !said.EndsWith("o") && !said.EndsWith("os")) || shown && (after == Hash("de") || after == Hash("para"))   // "dame esta en talle L"
                    || before == Hash("mas") && after == Hash("que") || before == Hash("ni") && after == Hash("ni") && !Verb(i + 2, work)   // "ni esta ni la otra"
                    || pair && after == Hash("ya") && (more || Acts(i + 2, text, work))) return true;   // "la factura esta ya la pagué"
                if (starts || When.Contains(before)) for (int k = i + 2; k < work.Count; k++)
                    if ((What(work, k + 1) & Kind.Noun) == 0 && (At(work, k) == Hash("esa") || At(work, k) == Hash("ese") || (At(work, k) == Hash("otra") || At(work, k) == Hash("otro")) && Article(At(work, k - 1))))
                        if (At(work, k - (Article(At(work, k - 1)) ? 2 : 1)) is var glue && (glue == 0 || glue == Hash("y") || When.Contains(glue))) return true;   // "esta con papas y la otra con ensalada"
                return starts && (Usual.Contains(after) && before != Hash("si") && (more || Acts(i + 2, text, work) || (What(work, i + 2) & Kind.Verb) != 0)   // "esta siempre falla"
                    || Middle.Contains(later) && Acts(i + 3, text, work) || Middle.Contains(At(work, i + 3)) && Acts(i + 4, text, work)   // "esta en cambio no falla", "esta por lo menos anda"
                    || (after == Hash("de") || after == Hash("del")) && !States.Contains(later) && (Acts(i + 3, text, work) || At(work, i + 3) != 0 && Acts(i + 4, text, work))   // "esta de Laura es mejor", pero "está de vacaciones, vuelve el lunes"
                    || asks && Places.Contains(after) && Asking.Contains(later))   // "¿esta para qué sirve?"
                    || starts && (more ? after == Hash("de") || Along.Contains(after) || said.EndsWith("a") : said.EndsWith("a") && ((What(work, i + 2) & (Kind.Noun | Kind.Verb)) == Kind.Verb || before != Hash("si") && said.Length > 2 && said is not "hecha" && ((What(work, i + 2) & (Kind.Noun | Kind.Verb)) == Kind.Noun && !When.Contains(later) && !Times.Contains(later) || (What(work, i + 2) & Kind.Noun) != 0 && Acts(i + 3, text, work))))   // "esta sola alcanza", "esta sola consulta tarda"
                    || (after == Hash("de") ? Here.Contains(later) || Asking.Contains(later) : Asking.Contains(after) && (asks || after == Hash("que") || said.IndexOfAny("áéíóú") >= 0) || Along.Contains(after) && !(after == Hash("o") && later == Hash("no"))) && starts;   // "¿esta cuánto sale?", "esta de arriba no anda", "esta ya la vi", pero "¿está o no?"
            case "qué":
                if (Excuse(i, text, work)) return true;
                // MS: 2026-12-24: "¿que vos no sabías?", "¿que mañana es feriado?", "¿que la reunión es hoy?": pregunta si es cierto.
                if (before == 0 && asks && (Persons.Contains(after) && after != Hash("quien") || Asides.Contains(after) && later != 0 || (after == Hash("la") || after == Hash("las") || after == Hash("los")) && later != 0 && (What(work, i + 2) & Kind.Verb) == 0 || i + 1 < work.Count && work.Tokens[i + 1].Capital && (What(work, i + 2) & Kind.Verb) != 0)) return true;
                if (Looking.Contains(before) && (after == Hash("tipo") && (more || later == Hash("#") || Hours.Contains(later)) || (after == Hash("hora") || after == Hash("dia")) && (more || later == Hash("y") || later == Hash("por")))) return true;   // "mirá que tipo 5 me voy"
                if (i > 0 && work.Tokens[i - 1].Part == Part.OpenShout) return (verb || Wish(said)) && !Hows.Contains(after);   // "¡que descanses!", pero "¡qué hacés!"
                if (Asking.Contains(after) && after != Hash("como") || after == Hash("por") && later == Hash("que")) return true;   // MS: 2026-12-23: "¿que cuándo vuelvo?"
                // MS: 2026-12-23: "va a haber que hacer algo"; "sabés que hacer eso está prohibido", "no saben que fumar mata", pero "no sé qué hacer con esto" ni "qué hacer el lunes".
                bool to = said.EndsWith("ar") || said.EndsWith("er") || said.EndsWith("ir");
                if (to && (before == Hash("haber") || before == Hash("haya"))) return true;
                if (to && (Knowing.Contains(before) || Looking.Contains(before) || before == Hash("acuerdo") || Text(i - 1, text, work).EndsWith("sé", StringComparison.OrdinalIgnoreCase)))
                {
                    bool one = Article(later) && later != Hash("al") && later != Hash("del") || Pointing.Contains(later);
                    int what = one ? i + 3 : i + 2, thing = At(work, what);
                    if (more || later != 0 && !Places.Contains(later) && !Loose.Contains(thing) && (one || !Asides.Contains(later) && !Here.Contains(later) && ( (What(work, what) & Kind.Noun) != 0 || Verb(what, work) && !Text(what, text, work).EndsWith("me") && !Text(what, text, work).EndsWith("r")))) return true;
                }
                if (Looking.Contains(before)) return (verb && !noun || Clitics.Contains(after) || after == Hash("no") || after == Hash("hay") || after == Hash("ya")) && !Told.Contains(after);   // "mirá que cierra a las 8"
                if (after == Hash("tal") && later == Hash("vez") || before == Hash("a") && At(work, i - 2) == 0 && !asks && Clitics.Contains(after) && (more || !Text(i + 2, text, work).EndsWith("s")) || before == 0 && !asks && (noun ? more : Wish(said)) || before == 0 && !asks && (Wish(Text(i + 2, text, work)) || Clitics.Contains(later) && Wish(Text(i + 3, text, work)))) return true;   // MS: 2026-12-23: "que tal vez no venga", "a que te gano", "que firme Laura"
                if (Knowing.Contains(before) && Clitics.Contains(after)) return more || !Told.Contains(later) || At(work, i + 3) == Hash("que") || Feels.Contains(later) && Article(At(work, i + 3));   // "¿sabés que me compré un auto?", pero "¿sabés qué me dijo?"
                if (before != Hash("para") && before != Hash("con")) return false;
                int j = i + 1; while (Clitics.Contains(At(work, j)) || At(work, j) == Hash("no")) j++;
                return At(work, j) == 0 ? !full && (asks || before == Hash("con")) : (What(work, j) & (Kind.Noun | Kind.Verb)) != Kind.Noun && !(asks && before == Hash("con") && j == i + 1) && Wish(Text(j, text, work));   // "¿para que quede igual?", "con que me avises alcanza", pero "¿con qué base?"
            case "cómo":
                if ((after == Hash("nadie") || after == Hash("ninguno") || after == Hash("ninguna")) && (!asks || later == 0) || before == Hash("ver") && (noun && !verb || i + 1 < work.Count && work.Tokens[i + 1].Upper && (What(work, i + 2) & Kind.Verb) == 0 || after == Hash("lista"))
                    || asks && before == 0 && later == 0 && (Persons.Contains(after) || Gone.Contains(after))) return true;   // MS: 2026-12-23: "sabe como nadie", "ver como PDF", "¿como vos?"
                return Clitics.Contains(after) && (more || Said.Contains(later)) && !asks || asks && Things.Contains(after) && later == Hash("otra") || Asking.Contains(after == Hash("para") ? later : after) && (after == Hash("para") || said.IndexOfAny("áéíóú") >= 0);   // "fijate como te dije", "¿como la otra vez?", "¿como qué?"
            // MS: 2026-12-24: "el DNI de quien va a retirar", "dirigida a quien va a resolver", "avisale a quien va a cubrir", "contra quien reveló el secreto": es la persona que, sin preguntar nada.
            case "quién" when !asks && after != 0 && !Joins.Contains(after) && (Places.Contains(before) || before == Hash("contra")) && At(work, i - 2) is var whose && (before == Hash("a") && whose != Hash("preguntale") && Text(i - 2, text, work).EndsWith("ale") || Given.Contains(whose)
                || !Doubted.Contains(whose) && !Knowing.Contains(whose) && !Deciding.Contains(whose) && ((What(work, i - 2) & (Kind.Noun | Kind.Verb)) == Kind.Noun || Article(At(work, i - 3)) || before == Hash("contra") && Text(i - 2, text, work).EndsWith("ó"))): return true;
            case "quién": return !Knowing.Contains(before) && before != Hash("se") && before != Hash("importa") && (Clitics.Contains(after) ? more || Whoever.Contains(later) : Whoever.Contains(after));   // "preguntale a quien sepa"
            case "cuándo": return Wish(said);   // "¿cuando puedas lo mirás?"
            case "dónde": return Whoever.Contains(after) || before == Hash("fijate") && after == Hash("dice") || after == Hash("siempre");   // "fijate donde dice total", "¿donde siempre?"
        }
        return false;
    }

    static readonly HashSet<int> Deals = Set("ciento mayor menor hora dia mes unidad kilo metro favor domicilio pagar cobrar contra vivo cuotas efectivo"), Grants = Set("ok okey go alta aviso visto permiso"), Notes = Set("bemol menor mayor sostenido"), Scans = Set("ecografia biopsia cirugia protesis cancer tumor nodulo control ecografias biopsias"),
        Flows = Set("mejora entrega integracion linea corriente formacion atencion jornada memoria forma manera educacion capacitacion fiebre prueba carga evaluacion actualizacion cinta supervision presencia"),
        Given = Set("dirigida dirigido dirigidas dirigidos destinada destinado entregada entregado asignada asignado enviada enviado firmada firmado pagada pagado hecha hecho reservada reservado"), People = Set("abuelo abuela gente nena nene chica chico hermana hermano jefe jefa mina flaco flaca vieja viejo madre padre mama papa hija hijo senora senor profe"), Doubted = Set("idea duda dudas pregunta preguntas tema depende acuerdo cuestion discusion claro seguro decir"), Hails = Set("che boludo boluda dale ok ey genio genia hermano hermana amiga gordo gorda loco loca flaco flaca");

    // MS: 2026-12-23: ¿lo de antes es un verbo que se lleva "esta"? "mandale esta a Juan", "me gusta esta más que la otra". Con "que" antes, o en "no anda, está en mantenimiento", es otra cosa.
    static bool Takes(int i, string text, Work work)
    {
        int v = i - 1, w = At(work, v), had = At(work, v - 1);
        if (w == Hash("si") || Moves.Contains(w) || Things.Contains(had) || Looks.Contains(w) || Asking.Contains(w) || !Verb(v, work) && !Whom.Contains(had) && !Picks.Contains(w)) return false;   // "no sé si está bien", "anda, está bien", "lo revisé, está bien"
        if (At(work, v - 1) == Hash("no") && Text(v, text, work) is var said && (said.EndsWith("a") || said.EndsWith("e") || said.EndsWith("n"))) return false;
        for (int k = v - 1; At(work, k) != 0; k--) if (Asking.Contains(At(work, k)) || At(work, k) == Hash("si")) return false;
        return true;
    }

    // MS: 2026-12-24: "te aviso cómo sigue", pero "te digo como amigo", "como sea" o "como te lo diría mi vieja".
    bool Shows(int i, string text, Work work)
    {
        while (Clitics.Contains(At(work, i))) i++;
        return Verb(i, work) && !Quoting.Contains(At(work, i)) && !Wish(Text(i, text, work));
    }

    // "quede", "llegue", "vea": lo que va después de "para que".
    // "fijate", "decime", "preguntale": se lo pide a alguien. "instala" y "regale" no: son de instalar y regalar.
    bool Bids(ReadOnlySpan<char> said)
    {
        if (said.Length is < 4 or > MaxWord) return false;
        Span<char> c = stackalloc char[said.Length + 1];
        said.ToLowerInvariant(c);
        c[^1] = 'r';
        foreach (var v in "aei") { c[^2] = v; if (Is(c)) return false; }
        said.ToLowerInvariant(c);
        foreach (var p in (ReadOnlySpan<string>)["me", "te", "nos", "le", "les", "lo", "la", "los", "las"])
        {
            int n = said.Length - p.Length;
            if (n < 2 || !c[..^1].EndsWith(p) || c[n - 1] is not ('a' or 'e' or 'i')) continue;
            c[n] = 'r';
            return Is(c[..(n + 1)]);
        }
        return false;
        bool Is(ReadOnlySpan<char> verb) => (_lex.Look(verb) & Kind.Spanish) != 0;
    }

    bool Wish(ReadOnlySpan<char> w)
    {
        if (w.Length < 3 || w.Length > MaxWord) return false;
        Span<char> c = stackalloc char[w.Length + 1];
        w = w.TrimEnd("sn");
        w.ToLowerInvariant(c);
        if (Wishes.Contains(Hash(c[..w.Length]))) return true;
        if (w.Length < 3 || c[w.Length - 1] is not ('e' or 'a')) return false;
        int n = w.Length - 1;
        if (c[n] == 'a')   // MS: 2026-12-23: "defina", "corresponda": de definir y corresponder, y no hay un "definar"
        {
            bool Real(Span<char> c, char v) { c[n] = v; c[n + 1] = 'r'; return (_lex.Look(c[..(n + 2)]) & Kind.Spanish) != 0; }
            return !Real(c, 'a') && (Real(c, 'e') || Real(c, 'i'));
        }
        if (w is "que" or "Que" or "sale") return false;
        if (c[..n].EndsWith("qu")) c[--n - 1] = 'c'; else if (c[..n].EndsWith("gu")) n--; else if (c[n - 1] == 'c') c[n - 1] = 'z';
        c[n] = 'a'; c[n + 1] = 'r';
        return (_lex.Look(c[..(n + 2)]) & Kind.Spanish) != 0;
    }

    // "el té", "tu té": con esa tilde ya escrita, lo de antes no es "él" ni "tú".
    static bool BeforeTea(string text, int i, Work work) =>
        i + 1 < work.Count && work.Tokens[i + 1].Core && text.AsSpan(work.Tokens[i + 1].At, work.Tokens[i + 1].Length).Equals("té", StringComparison.OrdinalIgnoreCase);

    // "porque no viniste?": son dos palabras, salvo después de un artículo ("el porqué").
    static string Apart(ReadOnlySpan<char> word, int i, Work work) =>
        word is "porqué" && !(i > 0 && Articles.Contains(work.Tokens[i - 1].Hash)) ? "por qué" : word.ToString();

    // La clase de la tilde, como cls() en datos/pares.mjs: "ó", "ía"; o la vocal y la última letra si cae lejos del final.
    static int Group(ReadOnlySpan<char> w)
    {
        int at = w.IndexOfAny("áéíóúüñ");
        return w.Length - at <= 3 ? Hash(w[at..], '/') : Hash(['E', w[at], w[^1]], '/');
    }

    // Las palabras de al lado, sin tildes para que no importe si ya se corrigieron. Igual que features() en datos/pares.mjs.
    static void Context(Span<int> x, int i, bool full, in Job job, Work work, bool opens = false)
    {
        var tokens = work.Tokens;
        var dot = new Token { Part = Part.End, Hash = Hash("."), Tail = Hash(".", '~') };
        var unknown = new Token { Part = Part.Fixed, Hash = Hash("_"), Tail = Hash("_", '~') };
        var blind = job.Edge != Edge.Start && work.First ? unknown : dot;
        Token At(int j) => j < 0 ? blind : j >= work.Count || tokens[j].Closes ? dot : tokens[j];

        Token p1 = opens ? dot : At(i - 1), p2 = p1.Closes ? dot : At(i - 2), p3 = p2.Closes ? dot : At(i - 3), p4 = p3.Closes ? dot : At(i - 4);
        Token n1 = At(i + 1), n2 = !full ? unknown : n1.Closes ? dot : At(i + 2);
        int end = unknown.Hash;
        if (full)
        {
            int k = i; while (k < work.Count && !tokens[k].Closes) k++;
            end = Hash([k < work.Count ? (char)tokens[k].Part : job.Key is '?' or '!' ? job.Key : '.']);
        }
        bool open = false;
        for (int k = 0; k < i; k++) open |= tokens[k].Part == Part.OpenAsk;
        x[0] = 1; x[1] = Mix(p1.Hash, 1); x[2] = Mix(n1.Hash, 2); x[3] = Mix(p2.Hash, 3); x[4] = Mix(n2.Hash, 4);
        x[5] = Mix(Mix(p2.Hash, p1.Hash), 5); x[6] = Mix(Mix(n1.Hash, n2.Hash), 6); x[7] = Mix(Mix(p1.Hash, n1.Hash), 7); x[8] = Mix(end, 8); x[9] = Mix(Mix(end, p1.Hash), 9);
        x[10] = Mix(p1.Tail, 10); x[11] = Mix(n1.Tail, 11); x[12] = Mix(Mix(p1.Tail, n1.Tail), 12); x[13] = open ? 13 : 113; x[14] = Mix(p3.Hash, 14);
        x[15] = Mix(p4.Hash, 14); x[16] = Mix(Mix(p1.Hash, n1.Tail), 16); x[17] = Mix(Mix(p1.Tail, n1.Hash), 17); x[18] = Mix(Mix(end, n1.Hash), 18); x[19] = Mix(Mix(p2.Hash, n1.Hash), 19);
    }

    // ---- Errores de tipeo ----

    // Se queda con los dos mejores: solo sirve si el primero gana por mucho.
    // MS: 2026-12-24: lo de antes ayuda a elegir: después de "un" no va un verbo ni "pero" ("un prro" es perro) y después de "me" va un verbo ("me qued" no es "me que").
    ref struct Search(Lexicon lex, Span<char> best, bool thing, bool acts)
    {
        // Las que nunca van después de "un" ni de "me": "el pero", "me que".
        static readonly HashSet<int> Loners = Set("pero que de y o si no por para con en porque creo sin es son esta estan era fue hay asi cuando como donde nada nunca algo bien muy tan ya aca alla");
        readonly Lexicon _lex = lex;
        readonly Span<char> _best = best;
        int _length;
        public double Top = -99, Second = -99, Cost;
        public readonly ReadOnlySpan<char> Best => _best[.._length];

        public void Try(scoped ReadOnlySpan<char> w, double cost)
        {
            var kind = _lex.Look(w, out var log, out _);
            if ((kind & (Kind.Spanish | Kind.Bare)) == 0 || (thing || acts) && Loners.Contains(Hash(w))) return;
            double s = log - cost - (thing && (kind & (Kind.Verb | Kind.Noun)) == Kind.Verb && (w.Length < 6 || w[^1] is not ('o' or 'e')) || acts && (kind & (Kind.Verb | Kind.Noun)) == Kind.Noun && w[^1] != 'o' ? Odd : 0);   // "numero" y "tramite" pueden ser "número" y "trámite"
            if (w.SequenceEqual(Best)) { Top = Math.Max(Top, s); return; }
            if (s <= Top) { Second = Math.Max(Second, s); return; }
            Second = Top; Top = s; Cost = cost;
            w.CopyTo(_best); _length = w.Length;
        }
    }

    // Cuánto cuesta cada error (en logaritmos, como la frecuencia): los comunes, poco.
    const double Sound = 2, Swap = 2.5, Twice = 2.5, Missing = 2.5, Near = 4.3, Beside = 5.4, Extra = 7, First = 2, Last = 1, Odd = 3, Margin = 2.5;

    // typed: como se escribió, con su ñ si la tenía: "mañna" no es "manna".
    string? Retyped(ReadOnlySpan<char> w, ReadOnlySpan<char> typed, bool thing, bool acts)
    {
        var kind = _lex.Look(typed, out var seen, out _);
        bool marked = !w.SequenceEqual(typed);
        if ((kind & (Kind.Spanish | Kind.English | Kind.Bare | Kind.Name)) != 0 || !marked && Built(w)) return null;
        var search = new Search(_lex, stackalloc char[w.Length + 4], thing, acts);
        if (marked) search.Try(w, Swap);   // "manaña"
        Span<char> c = stackalloc char[w.Length + 1];
        for (int i = 0; i < w.Length; i++)
        {
            double edge = i == 0 ? First : i == w.Length - 1 ? Last : 0;
            char left = i > 0 ? w[i - 1] : '\0', right = i + 1 < w.Length ? w[i + 1] : '\0';
            // Letra de más.
            w[..i].CopyTo(c); w[(i + 1)..].CopyTo(c[i..]);
            search.Try(c[..^2], w[i] == left ? Twice : (AreNear(w[i], left) || AreNear(w[i], right) ? Beside : Extra) + edge);
            // Dos letras dadas vuelta.
            if (right != '\0' && right != w[i]) { w.CopyTo(c); c[i] = right; c[i + 1] = w[i]; search.Try(c[..^1], Swap + (i == 0 ? First : 0)); }
            // Letra cambiada por la vecina del teclado.
            w.CopyTo(c);
            foreach (var n in Neighbors(w[i])) { c[i] = n; search.Try(c[..^1], Near + edge); }
        }
        // Letra de menos.
        for (int i = 0; i <= w.Length; i++)
        {
            w[..i].CopyTo(c); w[i..].CopyTo(c[(i + 1)..]);
            for (char l = 'a'; l <= 'z'; l++) { c[i] = l; search.Try(c, (i > 0 && l == w[i - 1] ? Twice : Missing) + (i == 0 ? First : i == w.Length ? Last : 0)); }
        }
        Sounds(w, 0, 0, ref search);
        if (w.EndsWith("stes")) search.Try(w[..^1], Sound);   // "dijistes"
        double least = w.Length switch { 4 => 7.5, 5 => 5.5, 6 => 4, 7 => 2, _ => 0 };
        if (search.Top < least || search.Top - search.Second < (search.Cost <= Sound ? 1.5 : w.Length switch { 4 => 4.5, 5 => 3.5, _ => Margin })) return null;   // una corta se parece a muchas, pero "hase" o "presio" son errores de oído
        // La "y" o la "a" de una punta suele ser otra palabra pegada ("yahora", "vamosa"): sacarla cambia lo dicho.
        if (w[0] == 'y' && search.Best.SequenceEqual(w[1..]) || w[^1] is 'y' or 'a' && w[^1] != w[^2] && search.Best.SequenceEqual(w[..^1])) return null;
        _lex.Look(search.Best, out var common, out _);
        if (common - seen < 4.5) return null;   // se ve escrita así demasiado seguido para ser un error
        return Written(search.Best);
    }

    // Errores de oído: s/c/z, b/v, h, ll/y, g/j. Suelen venir de a dos ("desicion"), así que se prueban juntos.
    static void Sounds(scoped ReadOnlySpan<char> w, int from, double cost, ref Search search)
    {
        if (cost > 0) search.Try(w, cost);
        if (cost >= 3 * Sound || w.Length > MaxWord) return;
        Span<char> c = stackalloc char[w.Length + 1];
        for (int i = from; i <= w.Length; i++)
        {
            char x = i < w.Length ? w[i] : '\0', next = i + 1 < w.Length ? w[i + 1] : '\0';
            bool soft = next is 'e' or 'i';
            foreach (var y in x switch { 's' => soft ? "cz" : "z", 'c' => soft ? "s" : "", 'z' => soft ? "cs" : "s", 'b' => "v", 'v' => "b", 'g' => soft ? "j" : "", 'j' => soft ? "g" : "", 'n' => next is 'b' or 'p' ? "m" : "", 'm' => next is 'b' or 'v' ? "n" : "", _ => "" })
            {
                w.CopyTo(c); c[i] = y; Sounds(c[..w.Length], i + 1, cost + Sound, ref search);
            }
            void Join(scoped ReadOnlySpan<char> w, int skip, scoped ReadOnlySpan<char> with, ref Search search)
            {
                Span<char> d = stackalloc char[w.Length + with.Length - skip];
                w[..i].CopyTo(d); with.CopyTo(d[i..]); w[(i + skip)..].CopyTo(d[(i + with.Length)..]);
                Sounds(d, i + with.Length, cost + Sound, ref search);
            }
            if (x == 'h' && (i == 0 || "aeiou".Contains(w[i - 1]))) Join(w, 1, "", ref search);   // MS: 2026-12-24: "carha" no es una h de más, es "carga"
            if ("aeiou".Contains(x) && (i == 0 || w[i - 1] is not ('h' or 'c'))) Join(w, 0, "h", ref search);
            if (x == 'l' && next == 'l') Join(w, 2, "y", ref search);
            if (x == 'y') Join(w, 1, "ll", ref search);
            if (x == 'c' && next == 'c') Join(w, 2, "x", ref search);
            if (x == 'x') { Join(w, 1, "cc", ref search); Join(w, 1, "s", ref search); if (soft) Join(w, 1, "xc", ref search); }
            if (x == 'k') Join(w, 1, soft ? "qu" : "c", ref search);
        }
    }

    static readonly string[] Rows = ["qwertyuiop", "asdfghjkl", "zxcvbnm"];
    static readonly string[] Near26 = [.. Enumerable.Range('a', 26).Select(c =>
    {
        int row = Array.FindIndex(Rows, r => r.Contains((char)c)), at = Rows[row].IndexOf((char)c);
        // Las de al lado y las que tocan en la fila de arriba y en la de abajo.
        (int Row, int At)[] around = [(row, at - 1), (row, at + 1), (row - 1, at), (row - 1, at + 1), (row + 1, at - 1), (row + 1, at)];
        return string.Concat(around.Where(p => p.Row is >= 0 and < 3 && p.At >= 0 && p.At < Rows[p.Row].Length).Select(p => Rows[p.Row][p.At]));
    })];
    static string Neighbors(char c) => c is >= 'a' and <= 'z' ? Near26[c - 'a'] : "";
    static bool AreNear(char a, char b) => Neighbors(a).Contains(b);

    // Cómo se escribe de verdad: con su tilde si la lleva siempre, o si sin ella no existe.
    string Written(ReadOnlySpan<char> bare)
    {
        var kind = _lex.Look(bare);
        Span<char> v = stackalloc char[bare.Length];
        bare.CopyTo(v);
        string? best = null; double most = -1;
        for (int n = -1; n < bare.Length; n++)
        {
            if (n >= 0) { if (bare[n] == 'n') v[n] = 'ñ'; else if (bare[n] == 'u') v[n] = 'ü'; else continue; }
            for (int a = -1; a < bare.Length; a++)
            {
                if (a == n) continue;
                char accent = a < 0 ? '\0' : Spanish.Accent(bare[a]);
                if (a >= 0) { if (accent == '\0') continue; v[a] = accent; }
                var k = _lex.Look(v, out var log, out _);
                if ((k & Kind.Direct) != 0 || (k & Kind.Doubtful) != 0 && (kind & Kind.Spanish) == 0) if (log > most) { most = log; best = v.ToString(); }
                if (a >= 0) v[a] = bare[a];
            }
            if (n >= 0) v[n] = bare[n];
        }
        return best ?? bare.ToString();
    }

    static readonly string[] Prefixes = ["super", "hiper", "ultra", "mega", "mini", "auto", "anti", "multi", "semi", "micro", "macro", "inter", "contra", "tele", "post", "pre", "sub", "des", "re", "co", "ex", "bio", "tri", "bi"];
    static readonly string[] Endings = ["ear", "eo", "ea", "eas", "ean", "eamos", "eando", "eado", "eada", "eados", "eadas", "easte", "earon", "eame", "eate", "ealo", "eala", "earlo", "earla", "ar", "ando", "ado", "ada", "ados", "adas", "aste", "aron", "amos", "arlo", "arla", "alo", "ala", "ero", "era", "eros", "eras", "ista", "istas", "es", "s", "o", "a", "as", "an"];

    // Palabras armadas que ningún diccionario trae: "mergeado", "reinstalalo", "cafecito". No son errores.
    bool Built(ReadOnlySpan<char> w)
    {
        Span<char> c = stackalloc char[w.Length + 1];
        if (w.EndsWith("ais") || w.EndsWith("eis")) return true;   // de vosotros: acá no se usa y se confunde con la de tú
        foreach (var p in Prefixes) if (w.StartsWith(p) && w.Length - p.Length > 4 && (_lex.Look(w[p.Length..]) & (Kind.Spanish | Kind.Bare)) != 0) return true;
        foreach (var e in Endings)
        {
            if (!w.EndsWith(e) || w.Length - e.Length < (e.Length > 2 ? 3 : 4)) continue;
            var stem = w[..^e.Length];
            if (English(stem) || stem[^1] == stem[^2] && English(stem[..^1])) return true;
            stem.CopyTo(c); c[stem.Length] = 'e';
            if (English(c[..(stem.Length + 1)])) return true;
        }
        var one = w[^1] == 's' ? w[..^1] : w;
        foreach (var e in (ReadOnlySpan<string>)["cito", "cita", "ito", "ita", "azo", "aza", "isimo", "isima", "ote", "ota", "mente"])
        {
            if (!one.EndsWith(e) || one.Length - e.Length < 3) continue;
            var stem = one[..^e.Length]; stem.CopyTo(c);
            foreach (var v in "oae") { c[stem.Length] = v; if ((_lex.Look(c[..(stem.Length + 1)]) & (Kind.Spanish | Kind.Bare)) != 0) return true; }
            if ((_lex.Look(stem) & (Kind.Spanish | Kind.Bare)) != 0) return true;
        }
        return false;
    }
    bool English(ReadOnlySpan<char> w) => w.Length > 2 && (_lex.Look(w) & (Kind.English | Kind.Spanish)) == Kind.English;
}
