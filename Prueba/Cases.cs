using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Prueba;

sealed record Case(string Name, IReadOnlyList<(string Program, string Field)> Fields, List<Step> Steps, string Expected, int? Ms);

sealed record Result(string Case, string Program, string Field, string State, string? Expected = null, string? Got = null, string? Note = null);

static class Cases
{
    // En este orden se corren: si se llega al tope, lo que queda afuera es lo repetido en Firefox.
    public static readonly string[] Programs = ["ventana", "chrome", "word", "excel", "notas", "firefox", "aca"];
    public static readonly string[] Editors = ["input", "textarea", "editable", "lexical", "ckeditor", "tiptap", "quill", "slate"];
    public static readonly string[] Chats = ["chat-lexical", "chat-ckeditor", "chat-tiptap", "chat-quill", "chat-slate"];
    static readonly string[] Browser = [.. Editors, .. Chats, "clave", "salta", "mismo", "corto", "lleno", "barra"];

    public static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(Cases).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    // Una línea: nombre | campos | "teclas" | "esperado" | ms (opcional)
    public static List<Case> Load(string text) => [.. text.Split('\n').Select(l => l.Trim()).Where(l => l != "" && l[0] != '#').Select(Line)];

    static Case Line(string line)
    {
        var part = line.Split('|');
        if (part.Length is < 4 or > 5) throw new FormatException("columnas de más o de menos: " + line);
        static string Quoted(string s)
        {
            s = s.Trim();
            return s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : throw new FormatException("van entre comillas las teclas y lo esperado: " + s);
        }
        return new(part[0].Trim(), [.. part[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(Expand)],
            Typist.Parse(Quoted(part[2])), Quoted(part[3]).Replace("\\n", "\n"), part.Length == 5 ? int.Parse(part[4]) : null);
    }

    static IEnumerable<(string, string)> Expand(string token)
    {
        if (token is "word" or "notas") return [(token, "doc")];
        if (token == "notas.buscar") return [("notas", "buscar")];
        if (token == "aca") return [("aca", "aca")];
        if (token == "excel") return [(token, "celda")];
        var dot = token.IndexOf('.');
        var (program, field) = (token[..Math.Max(0, dot)], token[(dot + 1)..]);
        if (program == "ventana" && field is "texto" or "rich" or "clave" || program == "excel" && field is "hoja" or "llena") return [(program, field)];
        string[] fields = field == "editores" ? Editors : field == "chats" ? Chats : Browser.Contains(field) ? [field] : [];
        string[] programs = program == "nav" ? ["chrome", "firefox"] : program is "chrome" or "firefox" ? [program] : [];
        if (fields.Length == 0 || programs.Length == 0) throw new FormatException("campo desconocido: " + token);
        return programs.SelectMany(p => fields.Select(f => (p, f)));
    }

    // MS: 2026-12-23: con Ctrl+Z hay dos finales válidos; van separados por ~, que ningún caso escribe. Con ≈ alcanza con que estén las mismas letras.
    public static bool Matches(string expected, string got) => expected.StartsWith('≈') ? Letters(expected[1..]) == Letters(got) : expected.Split('~').Contains(got);
    static string Letters(string text) => string.Concat(text.ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => char.IsLetterOrDigit(c) || c is '.' or ',' or '?' or '\n'));

    // Los editores cambian algunos espacios por el de no separar y agregan un salto al final.
    public static string Clean(string text) => text.Replace('\u00a0', ' ').Replace("\u200b", "").Replace("\ufeff", "").Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n').TrimEnd('\n');

    public static void Write(string folder, IReadOnlyList<Result> results, IReadOnlyList<string> notes, IReadOnlyList<string> times)
    {
        Directory.CreateDirectory(folder);
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(Path.Combine(folder, "resultado.json"), JsonSerializer.Serialize(new { notes, results, times }, options));
        File.WriteAllText(Path.Combine(folder, "resultado.txt"), Table(results, notes, times));
    }

    public static string Table(IReadOnlyList<Result> results, IReadOnlyList<string> notes, IReadOnlyList<string> times)
    {
        static string Show(string? s) => "\"" + s?.Replace("\n", "\\n") + "\"";
        var text = new StringBuilder($"bien {results.Count(r => r.State == "bien")}, mal {results.Count(r => r.State == "mal")}, no probado {results.Count(r => r.State == "no probado")}\n");
        foreach (var note in notes) text.AppendLine(note);
        var cases = results.Select(r => r.Case).Distinct().ToList();
        text.AppendLine().AppendLine("Casos:");
        for (var i = 0; i < cases.Count; i++) text.AppendLine($"  {i + 1} = {cases[i]}");
        text.AppendLine().Append($"{"programa/campo",-24}");
        for (var i = 0; i < cases.Count; i++) text.Append($"{i + 1,-5}");
        text.AppendLine();
        foreach (var row in results.GroupBy(r => $"{r.Program}/{r.Field}"))
        {
            text.Append($"{row.Key,-24}");
            foreach (var name in cases)
                text.Append($"{row.FirstOrDefault(r => r.Case == name)?.State switch { "bien" => "ok", "mal" => "MAL", "no probado" => "np", _ => "." },-5}");
            text.AppendLine();
        }
        text.AppendLine().AppendLine("Mal:");
        foreach (var r in results.Where(r => r.State == "mal"))
            text.AppendLine($"  {r.Case} en {r.Program}/{r.Field}: esperaba {Show(r.Expected)}{(r.Got == null ? "" : ", quedó " + Show(r.Got))}{(r.Note == null ? "" : $" ({r.Note})")}");
        text.AppendLine().AppendLine("No probado:");
        foreach (var group in results.Where(r => r.State == "no probado").GroupBy(r => r.Note))
            text.AppendLine($"  {group.Key}: {string.Join(", ", group.Select(r => $"{r.Case} en {r.Program}/{r.Field}"))}");
        text.AppendLine().AppendLine("Bien, pero con aviso:");
        foreach (var r in results.Where(r => r.State == "bien" && r.Note != null)) text.AppendLine($"  {r.Case} en {r.Program}/{r.Field}: {r.Note}");
        text.AppendLine().AppendLine("Tiempos del corrector (registro.txt):");
        foreach (var line in times) text.AppendLine("  " + line);
        return text.ToString();
    }
}

// Lo que el corrector anota con --log.
sealed partial class CorrectorLog(string path)
{
    [GeneratedRegex(@"\bcampo (.+?) (On|Paused|Looking|NoField|Password|Silent|Elevated|Excluded|FullScreen|Address|Code|Slow|Filled)\b")]
    private static partial Regex FieldLine();

    [GeneratedRegex(@"\d\s*(ms|µs)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TimeLine();

    public string[] Lines()
    {
        if (!File.Exists(path)) return [];
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    public List<string> Times() => [.. Lines().Where(l => TimeLine().IsMatch(l)).Select(l => l.TrimEnd()).TakeLast(200)];

    static (string Exe, string Why)? Field(string line)
    {
        var m = FieldLine().Match(line);
        return m.Success ? (Path.GetFileNameWithoutExtension(m.Groups[1].Value).ToLowerInvariant(), m.Groups[2].Value) : null;
    }

    // Espera "campo <exe> <why>" anotado después de mark. Devuelve el aviso, o null si llegó bien.
    public string? Wait(string exe, string why, int mark, int limit = 3000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = "nada";
        (string Line, long At)? stable = null;
        while (clock.ElapsedMilliseconds < limit)
        {
            var lines = Lines();
            var fresh = lines.Skip(mark).Select(Field).LastOrDefault(f => f != null);
            // MS: 2026-12-23: si el corrector ya contestó otra cosa (NoField) y se quedó ahí 700 ms, esperar más no la cambia.
            var mine = lines.Skip(mark).LastOrDefault(l => Field(l)?.Exe == exe);
            if (mine != null && Field(mine) is { } answer && answer.Why != why && answer.Why != "Looking")
            {
                if (stable?.Line != mine) stable = (mine, clock.ElapsedMilliseconds);
                else if (clock.ElapsedMilliseconds - stable.Value.At >= 700) return $"sin \"campo {exe} {why}\" (contestó: {exe} {answer.Why})";
            }
            else stable = null;
            if (fresh == (exe, why)) return null;
            // Por si el corrector solo anota los cambios.
            if (fresh == null && clock.ElapsedMilliseconds > 800 && lines.Select(Field).LastOrDefault(f => f != null) == (exe, why)) return null;
            if (fresh is { } f) last = $"{f.Exe} {f.Why}";
            Guard.Sleep(30);
        }
        return $"sin \"campo {exe} {why}\" en {limit / 1000} s (lo último: {last})";
    }
}
