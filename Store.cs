using System.IO;
using System.Text.Json;

namespace Corrector;

// Lo que la persona eligió y lo que deshizo tres veces. Es lo único que se guarda, en ajustes.json.
sealed class Store
{
    const string FileName = "ajustes.json";
    public const int Enough = 3;   // veces que hay que deshacer lo mismo para que no se corrija más
    const int MaxUndone = 500;

    public sealed record Pair(string From, string To, int Times);
    public sealed record App(string Exe, string Name, bool On, bool Mute = false);   // exe en minúscula; On = la persona quiere que ahí se corrija; Mute = no dijo en qué campo está el cursor

    public bool Capitals { get; set; } = true;
    public bool Accents { get; set; } = true;
    public bool Spaces { get; set; } = true;
    public bool Marks { get; set; } = true;
    public bool Typos { get; set; } = true;
    public List<string> Words { get; set; } = [];                  // mis palabras, en minúscula
    public List<Pair> Undone { get; set; } = [];                   // lo último deshecho, al final
    public List<App> Programs { get; set; } = [];                  // elegidos a mano, uno por uno; mandan sobre los grupos
    public List<string> Groups { get; set; } = [];                 // grupos apagados de fábrica que la persona prendió
    public bool TrayNoticeShown { get; set; }

    public static Store Load()
    {
        var file = DataFolder.File(FileName);
        for (var tries = 0; ; tries++) try
        {
            if (!File.Exists(file)) return new();
            var s = JsonSerializer.Deserialize<Store>(File.ReadAllText(file)) ?? throw new JsonException();
            s.Words ??= []; s.Undone ??= []; s.Programs ??= []; s.Groups ??= [];
            s.Undone.RemoveAll(p => p is null or { From: null } or { To: null });
            s.Programs.RemoveAll(p => p is null or { Exe: null } or { Name: null });
            return s;
        }
        catch (JsonException)
        {
            Errors.Safe(() => File.Copy(file, file + ".roto", true));
            return new();
        }
        // MS: 2026-12-23: un antivirus o una copia de seguridad lo pueden tener abierto un instante, justo al arrancar.
        catch (IOException) when (tries < 20) { Thread.Sleep(100); }
    }

    // Lo deshecho una o dos veces solo se cuenta en memoria: puede ser un apellido o una clave, y en Ajustes no se vería.
    public void Save()
    {
        var saved = (Store)MemberwiseClone();
        saved.Undone = Undone.FindAll(p => p.Times >= Enough);
        var text = JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true });
        // MS: 2026-12-23: igual que al leer: otro programa lo puede tener abierto un instante. Reemplazar uno en uso da "acceso denegado".
        for (var tries = 0; ; tries++) try { DataFolder.Write(FileName, text); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 10) { Thread.Sleep(100); }
    }

    // La persona deshizo from -> to. Verdadero si con esta ya no se corrige más.
    public bool Undo(string from, string to)
    {
        (from, to) = Key(from, to);
        var times = (Undone.Find(p => p.From == from && p.To == to)?.Times ?? 0) + 1;
        Undone.RemoveAll(p => p.From == from && p.To == to);
        Undone.Add(new(from, to, times));
        // Las que ya no se corrigen se quedan; de las demás se olvidan las más viejas.
        while (Undone.Count > MaxUndone && Undone.FindIndex(p => p.Times < Enough) is >= 0 and var old) Undone.RemoveAt(old);
        return times == Enough;
    }

    public void Forgive(Pair pair) => Undone.Remove(pair);

    // "Tambien" y "tambien" son la misma corrección. Si lo único que cambia es la mayúscula, no: ahí es lo que importa.
    static (string, string) Key(string from, string to) =>
        from.Equals(to, StringComparison.OrdinalIgnoreCase) ? (from, to) : (from.ToLowerInvariant(), to.ToLowerInvariant());

    public Options ToOptions() => new()
    {
        Capitals = Capitals, Accents = Accents, Spaces = Spaces, Marks = Marks, Typos = Typos,
        Words = Words.ToHashSet(),
        Never = Undone.Where(p => p.Times >= Enough).Select(p => (p.From, p.To)).ToHashSet(),
    };
}
