using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Corrector;

// Los datos de es.bin (los arma datos/armar.mjs): qué palabras existen, con qué frecuencia, y dos modelos chicos que miran las palabras de al lado.
sealed class Lexicon
{
    // Spanish: existe tal cual. English: existe en inglés o es técnica. Direct: la forma sin tilde siempre es esta.
    // Doubtful: depende de la frase. Bare: sin sus tildes, es alguna de las dos anteriores. Name: un nombre propio, un apodo o una marca.
    // MS: 2026-12-23: Thing: termina como un verbo pero también es sustantivo o adjetivo ("inicio", "fijo", "corte").
    // MS: 2026-12-24: Person: un nombre de pila ("Diego"): lo que sigue puede ser el apellido.
    // MS: 2026-12-23: Noun: sustantivo. Verb: verbo conjugado. "compra" es los dos; si además es adjetivo ("lista", "seca"), ninguno.
    [Flags] public enum Kind : ushort { None = 0, Spanish = 1, English = 2, Direct = 4, Doubtful = 8, Bare = 16, Name = 32, Thing = 64, Person = 128, Noun = 256, Verb = 512 }

    const int Slots = 1 << 21, Weights = 1 << 22, OpenWeights = 1 << 18;
    readonly ulong[] _keys = new ulong[Slots];
    readonly int[] _values = new int[Slots];   // marcas, frecuencia, seguridad y clase, de a un byte
    readonly sbyte[] _weights, _openWeights;

    public readonly Dictionary<string, string> Glued, Names, Pairs;
    public readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> GluedBy, NamesBy, PairsBy;

    public Lexicon(Stream packed)
    {
        using var raw = new BrotliStream(packed, CompressionMode.Decompress);
        var head = new byte[12];
        raw.ReadExactly(head);
        int n = BitConverter.ToInt32(head, 0), letters = BitConverter.ToInt32(head, 4), texts = BitConverter.ToInt32(head, 8);
        var data = new byte[6 * n + letters + texts];
        raw.ReadExactly(data);
        raw.ReadExactly(MemoryMarshal.AsBytes<sbyte>(_weights = new sbyte[Weights]));
        raw.ReadExactly(MemoryMarshal.AsBytes<sbyte>(_openWeights = new sbyte[OpenWeights]));

        Span<char> word = stackalloc char[64], plain = stackalloc char[64];
        for (int i = 0, at = 6 * n; i < n; i++)
        {
            int shared = data[i], rest = data[n + i];
            for (int k = 0; k < rest; k++) word[shared + k] = (char)data[at++];   // Latin-1
            var w = word[..(shared + rest)];
            var kind = (Kind)(data[2 * n + i] | data[5 * n + i] << 8);
            Set(w, kind, data[3 * n + i], data[4 * n + i]);
            if ((kind & (Kind.Direct | Kind.Doubtful)) == 0) continue;
            var bare = plain[..w.Length];
            Spanish.Strip(w, bare);
            bool own = (Look(bare) & Kind.Spanish) != 0;   // van en orden: "listo" ya pasó cuando llega "listó", y no por eso es un verbo
            Set(bare, own ? Kind.Bare : Kind.Bare | kind & (Kind.Noun | Kind.Verb), data[3 * n + i], 0);
        }
        var lists = Encoding.Latin1.GetString(data, 6 * n + letters, texts).Split('\n');
        Dictionary<string, string> Read(string list) => list.Split('|').Select(x => x.Split('=')).ToDictionary(x => x[0], x => x[1]);
        Glued = Read(lists[0]); Names = Read(lists[1]); Pairs = Read(lists[2]);
        GluedBy = Glued.GetAlternateLookup<ReadOnlySpan<char>>(); NamesBy = Names.GetAlternateLookup<ReadOnlySpan<char>>(); PairsBy = Pairs.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    void Set(ReadOnlySpan<char> w, Kind kind, int level, int sure)
    {
        int slot = Slot(w), old = _values[slot];
        _values[slot] = old & 0xFF | (int)kind & 0xFF | Math.Max(old >> 8 & 0xFF, level) << 8 | Math.Max(old >> 16 & 0xFF, sure) << 16 | (old >> 24 | (int)kind >> 8) << 24;
        _keys[slot] = Key(w);
    }

    static ulong Key(ReadOnlySpan<char> w)
    {
        ulong h = 14695981039346656037;
        foreach (var c in w) h = (h ^ c) * 1099511628211;
        return h | 1;   // 0 es un lugar vacío
    }

    int Slot(ReadOnlySpan<char> w)
    {
        ulong key = Key(w);
        int i = (int)((key ^ key >> 32) * 0x9E3779B97F4A7C15 >> 43);
        while (_keys[i] != 0 && _keys[i] != key) i = i + 1 & Slots - 1;
        return i;
    }

    // MS: 2026-12-23: se guarda un número de 64 bits por palabra en lugar del texto: ocupa menos y buscar no pide memoria.
    int Find(ReadOnlySpan<char> w) { int i = Slot(w); return _keys[i] == 0 ? 0 : _values[i]; }
    static Kind Marks(int v) => (Kind)(v & 0xFF | v >> 24 << 8);
    public Kind Look(ReadOnlySpan<char> w) => Marks(Find(w));
    public Kind Look(ReadOnlySpan<char> w, out double log, out double sure)
    {
        int v = Find(w);
        log = (v >> 8 & 0xFF) / 12.0;   // logaritmo de cuántas veces se vio
        sure = (v >> 16 & 0xFF) / 100.0;
        return Marks(v);
    }

    public int Weight(int feature) => _weights[feature & Weights - 1];
    public int OpenWeight(int feature) => _openWeights[feature & OpenWeights - 1];

    // Estas dos dan lo mismo que en datos/comun.mjs: con ellas se numeran los pesos.
    public static int Hash(ReadOnlySpan<char> w, char first = '\0')
    {
        uint h = 0x811c9dc5;
        if (first != '\0') h = (h ^ first) * 0x01000193;
        foreach (var c in w) h = (h ^ c) * 0x01000193;
        return (int)h;
    }

    public static int Mix(int a, int b)
    {
        uint h = (uint)(a ^ b) * 0x5bd1e995;
        h ^= h >> 15;
        return (int)(h * 0x27d4eb2f ^ h >> 13);
    }
}

static class Spanish
{
    public static char Strip(char c) => c switch { 'á' => 'a', 'é' => 'e', 'í' => 'i', 'ó' => 'o', 'ú' or 'ü' => 'u', 'ñ' => 'n', _ => c };
    public static char Accent(char c) => c switch { 'a' => 'á', 'e' => 'é', 'i' => 'í', 'o' => 'ó', 'u' => 'ú', _ => '\0' };
    public static void Strip(ReadOnlySpan<char> w, Span<char> to) { for (int i = 0; i < w.Length; i++) to[i] = Strip(w[i]); }
}
