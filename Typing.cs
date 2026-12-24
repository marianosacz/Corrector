using System.Globalization;
using System.Text;

namespace Corrector;

// Correr el cursor Skip a la izquierda, borrar Back, escribir Insert y volver. Before: lo que tiene que haber antes del cursor, para comprobarlo donde se puede.
readonly record struct Edit(int Skip, int Back, string Insert, string Before);
readonly record struct Reply(bool Swallow, Edit? Edit);

// Lo escrito hasta la última tecla que cierra, para que Field lo compare con lo que hay de verdad en el campo. Un programa puede cambiarlo solo
// (Word: acer por hacer) o no dejar entrar más letras, y el recuerdo no se entera. Vive solo en memoria.
// line: empieza donde empieza un renglón.
sealed class Shot(string text, bool line = false)
{
    public const int Max = 230;   // más atrás no llega ninguna corrección
    public string Text => text;
    public bool Line => line;
    public bool First { get; init; }   // empieza donde empieza lo recordado: puede ser el comienzo de un renglón sin que se sepa
    public bool Styled;           // el renglón está en negrita, cursiva o subrayado. Se escribe antes de comparar: cuando la foto vale, ya se sabe
    public int From => _from;     // desde ahí hasta el final el campo dice lo mismo; Text.Length: ni la última palabra está; -1: no se sabe
    volatile int _from = -1;
    public volatile int Open;     // letras de la palabra siguiente que ya se escribieron: un campo lleno no las deja entrar
    readonly char[] _next = new char[16];   // y cuáles son las primeras
    volatile int _letters = -1;   // y cuántas de esas se vieron en el campo, después de la última palabra cerrada; -1: no se vio
    volatile int _in = -1;        // hasta cuántas entraron: a diferencia de _letters, una mirada atrasada no lo hace mentir
    public bool Seen;             // solo del hilo de Field: ya la empezó a comparar
    public volatile bool Shown;   // alguna vez se la comparó con algo: el campo deja ver lo que tiene
    public volatile bool Exact;   // la última tecla que cierra se ve tal cual, y no solo parecida
    // MS: 2026-12-24: antes de lo recordado no hay nada: Field trae por lo menos Extra letras más, y lo que hay no llega a eso.
    public volatile bool Starts;
    public const int Extra = 25;

    // MS: 2026-12-24: Excel completa solo con lo que ya hay en la columna, y Enter y Tab lo aceptan (pago de telefo + nia). Whole: hace falta ver en la celda todo lo escrito
    // y nada más. Alone: 1 es así, -1 completó algo, 0 todavía no se miró. Se anota antes de comparar: cuando se ven todas las letras, ya se sabe.
    public volatile bool Whole;
    public volatile int Alone;
    public bool Ready(bool limited) => Whole ? Alone != 0 && Known(true) : Known(limited);
    public bool Allows(bool limited) => Whole ? Alone > 0 && Known(true) : !limited || Known(true);

    // Se vio en el campo la última palabra cerrada. all: y todas las letras de la que sigue.
    public bool Known(bool all) => all ? _letters >= Open : text == "" || (_from >= 0 && _from < text.Length);

    // Lo que se vio ya no vale: hay que mirar de nuevo. Que la última palabra no está sí vale: el campo no toma lo que se escribe, y corregirla borra letras ajenas.
    public void Old()
    {
        Starts = false;
        if (_from != text.Length) (_from, _letters) = (-1, -1);
    }

    // Todo lo escrito se vio en el campo alguna vez: entró, así que un Retroceso borra la última letra que se recuerda.
    public bool Entered => _in >= Open;

    // all: lo que se recuerda; desde last, la palabra siguiente.
    public Shot Next(StringBuilder all, int last)
    {
        if (all.Length - last < Open) _letters = -1;   // se borró: lo que se vio ya no vale
        all.CopyTo(last, _next, Math.Min(all.Length - last, _next.Length));
        Open = all.Length - last;
        _in = Math.Min(_in, Open);
        return this;
    }

    // before: lo que hay antes del cursor, que ya puede traer letras de la palabra siguiente. Falso: la última palabra no está o todavía no llegó.
    public bool Compare(string before, bool lastTry) => Compare(before, lastTry, Open);
    public bool Compare(string before, bool lastTry, int open)
    {
        var shown = before.Length;
        before = before.TrimEnd('\n', '\r', '\u200B', '\uFEFF', '\uFFFC');   // los editores web le agregan un renglón al final
        _letters = -1;
        Exact = false;
        if (before == "") return false;   // Google Docs: el campo con el foco está siempre vacío
        Shown = true;
        int end = before.Length, same = 0, word = Math.Max(0, text.Length - 1);
        while (end > 0 && char.IsLetterOrDigit(before[end - 1])) end--;
        while (same < Math.Min(text.Length, end) && Alike(text[^(same + 1)], before[end - 1 - same])) same++;
        while (word > 0 && text[word - 1] is ' ' or ',') word--;   // con "opcion, " no alcanza con el espacio: puede ser el de antes de opcion
        while (word > 0 && char.IsLetterOrDigit(text[word - 1])) word--;
        var from = text.Length - same;
        // Palabras enteras: si en el campo sigue para atrás (hacer), acer no es la misma.
        // MS: 2026-12-24: y si sigue en lo que se recuerda, la partió el programa (nose por no sé): esa y lo de antes ya no están.
        if ((same < end && char.IsLetterOrDigit(before[end - 1 - same])) || (from > 0 && char.IsLetterOrDigit(text[from - 1]))) while (from < text.Length && char.IsLetterOrDigit(text[from])) from++;
        // MS: 2026-12-23: las letras del final tienen que ser las que se escribieron: en un cuadro lleno tampoco entra el Enter, y ahí hay otra palabra.
        int next = before.Length - end, some = Math.Min(next, _next.Length);
        var fits = same >= text.Length - word && next <= Open && Alike(before.AsSpan(end, some), _next.AsSpan(0, some));
        // MS: 2026-12-23: lo de más atrás puede no ser igual solo donde la página puso algo suyo: cambia :) por una carita, y no se corregiría nada más hasta el Enter.
        // Si corta otra cosa puede ser una mirada atrasada: con "mas mas mas" en un cuadro lleno, la segunda se confunde con la que no entró.
        var whole = same == text.Length || (same < end && before[end - 1 - same] > 'ɏ' && !Typing.Sure(new(text), text.Length - 1 - same));
        Exact = fits && whole && end > 0 && text != "" && before[end - 1] == text[^1];   // MS: 2026-12-23: entero: una mirada atrasada mostraba la comilla que abre
        if (fits && whole && before.Length == shown) (_letters, _in) = (next, Math.Max(_in, next));
        // Con una letra de después a la vista: sin eso, puede ser lo mismo que ya estaba y no lo que se acaba de escribir. Vale lo de la última mirada: una atrasada confunde "mas mas" con "mas mas mas".
        if (fits && next > 0 && text != "" && same == text.Length && (end > same || shown < end + Extra)) Starts = end == same;
        var there = fits && next >= open;
        if (there || lastTry) _from = !there ? text.Length : text == "" ? -1 : from;   // sin nada cerrado, que esté no dice nada de lo de antes
        return there;
    }

    // Importa que ocupen lo mismo: Word pone solo mayúsculas, tildes y comillas inclinadas, y las páginas cambian algunos espacios.
    static bool Alike(char a, char b) => a == b || Simple(a) == Simple(b);
    public static bool Alike(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++) if (!Alike(a[i], b[i])) return false;
        return true;
    }
    static char Simple(char c) => c switch
    {
        '\u00A0' => ' ', '“' or '”' or '«' or '»' => '"', '‘' or '’' => '\'', _ => Spanish.Strip(char.ToLowerInvariant(c)),
    };
}

// Recuerda lo escrito desde el último corte, decide qué borrar y qué escribir, y deshace. No conoce Windows.
sealed class Typing(Fix fix)
{
    const int Max = 400;        // letras que se recuerdan
    const int MaxBack = 90;     // letras que se borran de una vez. MS: 2026-12-24: con 150, en Chrome una de cada tres no llegaba a tiempo y las otras tardaban más de un segundo en verse rehechas
    const int MaxTail = 12;     // hasta acá conviene reescribir el final en lugar de saltearlo
    const int MaxSkip = 150;    // cada letra salteada son cuatro teclas mandadas, y la original no puede esperar

    readonly StringBuilder _text = new(2 * Max);
    readonly Dictionary<(int, string, string), int> _done = [];   // cuántas veces se hizo cada corrección en cada lugar
    Edge _edge = Edge.Unknown;
    int _frozen;
    int _cut;       // letras que ya se olvidaron del principio: da a cada lugar un número que no cambia
    (Edit Edit, string From, string To)? _undo;
    Shot? _shot;
    int _shotEnd;   // dónde termina, contando lo que ya se olvidó del principio

    public string Text => _text.ToString();
    public bool NoArrows { get; set; }              // en el campo las flechas no sirven (Excel, una página)
    public bool Limited { get; set; }               // puede tener un máximo de letras: la que no se vio, puede no haber entrado
    public bool Straightens { get; set; }           // en este campo ya hubo un Retroceso justo después de una comilla
    public bool Completes { get; set; }             // esta tecla acepta lo que el programa completó solo (Enter y Tab en Excel)
    public Func<Shot, bool>? Check;                 // espera un momento a que el campo muestre lo escrito. Falso: mejor no tocar nada
    public object? Cell { get; set; }               // en una planilla, la celda, que empezó vacía
    object? _plain;                                 // la celda donde se vio que lo primero que se escribió no es una fórmula

    // MS: 2026-12-23: una fórmula no se toca: RAIZ, INDICE y CODIGO van sin tilde. En una celda hay que haber visto cómo empezó: con la rueda, al pegar o si Excel
    // tarda en contestar se olvida lo escrito, pero sigue siendo una fórmula.
    public bool Formula => Cell != null ? Cell != _plain : _cut == 0 && _text.Length > 0 && _text[0] == '=';
    public bool Fresh => Cell != null && _text.Length == 0 && _edge == Edge.Start;   // una celda vacía donde todavía no se escribió
    // MS: 2026-12-23: Excel atendió tarde el Enter: lo primero de esta celda se escribió cuando todavía parecía la de antes.
    public void Late(object from, object? to) { if (_plain == from) _plain = to; }
    public event Action<string, string>? Undone;    // se avisa desde adentro del gancho: quien escuche no puede demorar
    public Action<Exception>? Failed;               // el motor tiró una excepción

    // can = false: se recuerda pero no se corrige, porque en ese momento no se puede mandar nada.
    public Reply Char(char c, bool can = true)
    {
        _undo = null;
        if (_text.Length == 0)
        {
            if ("=+-*/^&<>,;:)%@".Contains(c)) _plain = null;   // al elegir otra celda con el mouse, lo que sigue de la fórmula empieza con un signo
            else if (_edge == Edge.Start) _plain = Cell;
        }
        // MS: 2026-12-23: un emoji o una tilde suelta ocupan más de una unidad y no se sabe cuánto borra un Retroceso.
        if (c != '\n' && char.GetUnicodeCategory(c) is UnicodeCategory.Surrogate or UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
        {
            Forget(Edge.Unknown);
            return default;
        }
        var edit = can && !char.IsLetterOrDigit(c) ? Correct(c) : null;
        _text.Append(c);
        if (_text.Length > Max) Trim();
        return new(false, edit);
    }

    // MS: 2026-12-23: un editor que inclina solo las comillas toma el primer Retroceso que viene después como "dejala como estaba", y no borra ninguna letra.
    // Desde ahí tampoco alcanza con verla derecha: con la página atrasada, puede ser la que se enderezó antes y no la que se acaba de escribir.
    bool Curled => NoArrows && _text.Length > 0 && _text[^1] is '"' or '\'' && (Straightens || !(_shot is { Exact: true } && _shotEnd == _cut + _text.Length));

    // Se borra con una comilla al final: puede que la enderece en vez de borrarla.
    public void Straighten() => Straightens |= _text.Length > 0 && _text[^1] is '"' or '\'';

    // held: sigue apretado y se repite solo.
    public Reply Backspace(bool held = false)
    {
        if (_undo is (var edit, var from, var to) && edit.Skip + edit.Back <= _text.Length && Same(_text.Length - edit.Skip - edit.Back, true, edit.Skip <= 1))
        {
            _undo = null;
            Apply(edit);
            _frozen = _text.Length;
            Tell(from, to);
            return new(true, edit);
        }
        _undo = null;
        var n = _text.Length;
        if (Formula && n > 1) { _text.Length--; return default; }   // no se corrige nada: alcanza con recordar cómo empieza
        // MS: 2026-12-23: si lo último pudo cambiar solo (... por …, :D por una cara), un Retroceso borra más de una letra.
        var curled = Curled;
        Straighten();
        if (n == 0 || curled || !Single(n - 1) || (n > 1 && !Single(n - 2)))
        {
            Forget(Edge.Unknown);
            return default;
        }
        // Se borra la tecla que cerraba: la palabra queda abierta de nuevo, pero el programa ya la pudo cambiar.
        if (n > 1 && !char.IsLetterOrDigit(_text[n - 1]) && char.IsLetterOrDigit(_text[n - 2]) && !Same(n - 2, false, false))
        {
            Forget(Edge.Unknown);
            return default;
        }
        // MS: 2026-12-23: en un campo con máximo, si no se vio entrar todo no se sabe qué letra borra. Mirar después no alcanza: lo que mostraba antes de borrar
        // puede ser igual a lo que se recuerda.
        if (Limited && _shot is not { Entered: true } && (_shot == null || Check?.Invoke(_shot) != true))
        {
            Forget(Edge.Unknown);
            return default;
        }
        _text.Length--;
        _frozen = Math.Min(_frozen, _text.Length);
        return default;

        bool Single(int i) => _text[i] == '\n' || char.IsLetter(_text[i]) || Sure(_text, i);

        // Desde ahí el campo sigue diciendo lo mismo. guess: si no se puede leer, creerlo de la última palabra, o de las dos si las acabamos de escribir (no sé).
        bool Same(int start, bool guess, bool ours)
        {
            // MS: 2026-12-24: con el Retroceso mantenido no se espera en cada palabra: alcanza con lo último que se vio, de hace un momento.
            if ((guess || !held) && !There(0)) return false;
            int last = Last(), word = Math.Max(0, last - 1), seen = Seen(last);
            while (word > 0 && char.IsLetterOrDigit(_text[word - 1])) word--;
            return seen < 0 ? guess && _shot is not { Shown: true } && (ours || start >= word) : seen <= Math.Min(start, word);
        }
    }

    public Reply Enter()
    {
        // MS: 2026-12-23: con @mar, :son o (ema a medio escribir hay una lista abierta, y Enter elige de ahí: ni se corrige ni empieza otro mensaje.
        // La de nombres sigue abierta después de un espacio: @juan mas puede ser Juan Massa.
        var line = _text.ToString();
        line = line[(line.LastIndexOf('\n') + 1)..];
        var last = line[(line.LastIndexOf(' ') + 1)..];
        var name = line.LastIndexOf('@');
        var picks = (name >= 0 && (name == 0 || line[name - 1] == ' ') && line.AsSpan(name).Count(' ') < 3)
            || (last.Length > 2 && last[0] is ':' or '(' && last.Skip(1).All(char.IsLetter));
        var edit = picks ? null : Correct('\n');
        Forget(picks ? Edge.Boundary : Edge.Start);
        return new(false, edit);
    }

    // Una foto nueva para comparar con el campo, si la que hay ya no sirve.
    public Shot? Shoot()
    {
        var last = Last();
        var open = _text.Length - last;
        if (_shot != null && _shotEnd == _cut + last)
            return _shot.Open == open ? null : _shot.Next(_text, last);
        var from = last;
        while (from > Math.Max(0, last - Shot.Max) && _text[from - 1] != '\n') from--;
        _shotEnd = _cut + last;
        // MS: 2026-12-23: con la primera letra ya va una, vacía, para que Field vuelva a mirar qué campo es: una página puede convertir el campo del usuario
        // en el de la contraseña sin mover el foco, y de eso nadie avisa.
        return _shot = from == last && open == 0 ? null : new Shot(_text.ToString(from, last - from), from > 0 ? _text[from - 1] == '\n' : _cut == 0 && _edge == Edge.Start) { First = from == 0 }.Next(_text, last);
    }

    // Dónde empieza lo que se escribió después de la última tecla que cierra.
    int Last()
    {
        var at = _text.Length;
        while (at > 0 && char.IsLetterOrDigit(_text[at - 1])) at--;
        return at;
    }

    // MS: 2026-12-23: desde dónde se puede corregir. La palabra que se está cerrando, siempre: todavía nadie pudo cambiarla.
    // Lo de antes, solo si Field vio que el campo dice lo mismo. Y si ni la última palabra cerrada está, el campo no toma lo que se escribe: nada.
    int Free()
    {
        int last = Last(), seen = Seen(last);
        return seen < 0 ? last : seen == last ? _text.Length : seen;
    }

    // MS: 2026-12-23: se puede escribir más rápido de lo que el campo tarda en mostrarlo, y el Enter sale pegado a la última letra. Si el cambio depende de lo que hay
    // de verdad (algo de antes de la última tecla que cierra o, en un campo con máximo, lo que sea), se mira en el momento. from: desde dónde cambia.
    // MS: 2026-12-24: en una página y en Excel, lo de antes de esa palabra se mira siempre, aunque ya se haya visto: Gmail corrige una palabra bastante después de escrita,
    // y el ¿ caía en el medio. Word la cambia en el momento del espacio: ahí alcanza con lo visto, y si está ocupado no se pierde la corrección.
    // MS: 2026-12-24: en Excel, antes de corregir con Enter o Tab se mira siempre: si completó algo, la persona lo está aceptando.
    bool There(int from)
    {
        if (!Completes)
        {
            if (_shot is not { } shot || Check == null || (from >= Last() && (!Limited || shot.Known(true)))) return true;
            if (!NoArrows && shot.Known(Limited)) return true;
            if (from < Last()) shot.Old();
            return Check(shot);
        }
        if (_shot is not { } cell) return false;
        (cell.Alone, cell.Whole) = (0, true);
        try { return Check?.Invoke(cell) == true; }
        finally { cell.Whole = false; }
    }

    // Desde dónde se vio que el campo dice lo mismo, hasta la última tecla que cierra. last: nada; -1: no se sabe.
    int Seen(int last) => _shot is { From: >= 0 } shot && _shotEnd == _cut + last ? last - shot.Text.Length + shot.From : -1;

    public void Forget(Edge edge)
    {
        if (edge == Edge.Start) _plain = null;
        _text.Clear();
        _shot = null;
        _edge = edge;
        _frozen = 0;
        _undo = null;
        _done.Clear();
        _cut = 0;
    }

    // Pregunta al motor y deja el recuerdo como va a quedar el campo antes de la tecla.
    Edit? Correct(char key)
    {
        _undo = null;
        if (_text.Length == 0 || Formula) return null;
        // MS: 2026-12-24: en el campo no hay nada más que esto, así que empieza acá. Pasa al borrar de más, al borrar un mensaje más largo que Max o al escribir encima de todo.
        // Se mira en el momento: una mirada atrasada confunde lo recién escrito con algo igual que ya estaba.
        if (_edge != Edge.Start && Begins() && There(0) && Begins()) _edge = Edge.Start;
        var text = _text.ToString();
        if (Ask(text, key, _frozen) is not { } to || !There(text.AsSpan().CommonPrefixLength(to)) || Curled) return null;
        var free = Free();
        // MS: 2026-12-24: CKEditor (Teams) y Quill (Slack) olvidan la negrita si el renglón queda vacío: ahí la primera letra no se borra.
        if (_shot is { Styled: true }) free = Math.Max(free, text.LastIndexOf('\n') + 2);
        var edit = Cut(text, to);
        if (edit == null || text.Length - edit.Value.Skip - edit.Value.Back < free)
        {
            // MS: 2026-12-23: el cambio del principio no se puede hacer sin riesgo; se le pide al motor solo lo que está a mano.
            var from = text.Length;
            while (from > Math.Max(free, text.Length - MaxBack) && Sure(_text, from - 1)) from--;
            if (from <= _frozen || Ask(text, key, from) is not { } near) return null;
            // Tiene que ser el final de lo mismo: si no, el ¿ del principio terminaría en el medio de la frase.
            if (!to.EndsWith(near[from..], StringComparison.Ordinal)) return null;
            to = near;
            edit = Cut(text, to);
        }
        if (edit is not { } e) return null;

        var at = text.Length - e.Skip - e.Back;
        var old = text.Substring(at, e.Back);
        if (_done.Count > 100) _done.Clear();
        var times = _done.GetValueOrDefault((_cut + at, old, e.Insert));
        if (times >= 2) return null;   // alguien la vuelve atrás una y otra vez: no insistir
        _done[(_cut + at, old, e.Insert)] = times + 1;

        Apply(e);
        if (key != '\n')
        {
            _text.Append(key);   // se saca abajo: hace falta para saber si esa tecla pudo cambiar sola
            var sure = true;
            for (var i = at; i < at + e.Insert.Length; i++) sure &= Sure(_text, i);
            if (sure && Sure(_text, _text.Length - 1))
                // MS: 2026-12-23: la tecla se saltea en vez de escribirla otra vez: con un espacio nuevo, Word vuelve a cambiar la palabra.
                _undo = (NoArrows ? new Edit(0, e.Insert.Length + 1, old + key, to + key) : new Edit(e.Skip + 1, e.Insert.Length, old, to + key), text, to);
            _text.Length--;
        }
        return e;

        bool Begins() => _shot is { Starts: true } seen && _shotEnd - seen.Text.Length == _cut;
    }

    // Lo que contesta el motor, o null si no hay cambios o no cumple lo acordado.
    string? Ask(string text, char key, int frozen)
    {
        string? to;
        try { to = fix(text, key, _edge, frozen); }
        catch (Exception e) { Failed?.Invoke(e); return null; }
        if (to == null || to == text || to.Length > text.Length + MaxBack) return null;
        // Ni lo congelado, ni la palabra que quedó partida ahí, ni la primera si puede estar a medias.
        var keep = frozen;
        if (keep > 0 ? char.IsLetterOrDigit(text[keep - 1]) : _edge == Edge.Unknown)
            while (keep < text.Length && char.IsLetterOrDigit(text[keep])) keep++;
        return to.AsSpan().StartsWith(text.AsSpan(0, keep)) ? to : null;
    }

    // De un texto a otro con un solo cambio, o null si no se puede hacer con seguridad.
    Edit? Cut(string text, string to)
    {
        var start = text.AsSpan().CommonPrefixLength(to);
        var tail = 0;
        while (tail < Math.Min(text.Length, to.Length) - start && text[^(tail + 1)] == to[^(tail + 1)]) tail++;
        for (var i = start; i < to.Length - tail; i++) if (!Common(to[i])) return null;

        var skip = tail > 0 && tail <= MaxSkip && !NoArrows && Can(text.Length - tail - start);
        for (var i = text.Length - tail; skip && i < text.Length; i++) skip = Plain(text[i]) && Sure(_text, i);
        var whole = Can(text.Length - start);
        if (skip && (tail > MaxTail || !whole)) return new(tail, text.Length - tail - start, to[start..^tail], text);
        return whole ? new(0, text.Length - start, to[start..], text) : null;

        bool Can(int back)
        {
            if (back > MaxBack) return false;
            for (var i = start; i < start + back; i++) if (!Sure(_text, i)) return false;
            return true;
        }
    }

    void Apply(Edit e)
    {
        var at = _text.Length - e.Skip - e.Back;
        _text.Remove(at, e.Back).Insert(at, e.Insert);
        _shot = null;
    }

    void Trim()
    {
        if (Formula) { _text.Length = Max; return; }   // que no se olvide cómo empieza
        var at = _text.Length - Max;
        while (at < _text.Length && _text[at - 1] != ' ') at++;
        if (at == _text.Length && _text[at - 1] != ' ') { Forget(Edge.Unknown); return; }
        _text.Remove(0, at);
        _edge = Edge.Boundary;
        _frozen = Math.Max(0, _frozen - at);
        _cut += at;
    }

    // Letra latina, número, espacio o coma: ningún programa las cambia solo.
    static bool Plain(char c) => c is ' ' or ',' || (c <= 'ɏ' && char.IsLetterOrDigit(c));
    static bool Common(char c) => Plain(c) || ".?!¿¡;:\"'()-".Contains(c);

    // Si en el campo esa letra sigue siendo una sola letra. Word y los chats cambian "...", ":)", "(email)", "1/2", "*así*", "a) " y "www.algo.com".
    internal static bool Sure(StringBuilder text, int i)
    {
        var c = text[i];
        if (c is ' ' or ',') return true;
        if (!Common(c)) return false;
        char before = i > 0 ? text[i - 1] : ' ', after = i + 1 < text.Length ? text[i + 1] : ' ';
        if (Plain(c)) return before == '\n' || (Common(before) && before is not (':' or ';'));
        if ((!Plain(before) && before != '\n') || (!Plain(after) && after != '\n')) return false;
        return c switch
        {
            ':' or ';' => after is ' ' or '\n',
            '-' => char.IsLetterOrDigit(before) && char.IsLetterOrDigit(after),
            '(' or ')' => false,
            '.' when char.IsLetterOrDigit(before) && char.IsLetterOrDigit(after) => char.IsDigit(before) && char.IsDigit(after),
            '.' => !(char.IsDigit(before) && after == ' ' && i + 1 < text.Length),
            _ => true,
        };
    }

    void Tell(string from, string to)
    {
        foreach (var (x, y) in Changes(from, to))
            try { Undone?.Invoke(x, y); } catch (Exception e) { Failed?.Invoke(e); }
    }

    // Qué palabras cambiaron, cada una con su corrección. Hasta donde se sabe: con las cuentas corridas se diría la frase entera.
    internal static List<(string From, string To)> Changes(string from, string to)
    {
        List<string> a = Words(from), b = Words(to);
        List<(string, string)> changes = [];
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            var (m, n) = j + 1 < b.Count && Same(a[i], b[j] + b[j + 1]) ? (1, 2)              // nose, no sé
                : i + 1 < a.Count && Same(a[i] + a[i + 1], b[j]) ? (2, 1) : Next(i, j);
            if (m == 0 || n == 0) break;
            if (m == n) for (; m > 0; m--) changes.Add((a[i++], b[j++]));
            else
            {
                changes.Add((string.Join(' ', a[i..(i + m)]), string.Join(' ', b[j..(j + n)])));   // haber, a ver
                i += m;
                j += n;
            }
        }
        return changes;

        // Cuántas palabras de cada lado hay hasta la próxima que quedó igual, o hasta el final.
        (int, int) Next(int i, int j) => (
            from x in Enumerable.Range(1, 3)
            from y in Enumerable.Range(1, 3)
            where i + x < a.Count && j + y < b.Count ? a[i + x] == b[j + y] : i + x == a.Count && j + y == b.Count
            orderby x + y
            select (x, y)).FirstOrDefault();

        static bool Same(string x, string y) =>
            string.Compare(x, y, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;

        static List<string> Words(string s)
        {
            var words = new List<string>();
            for (int i = 0, start; i < s.Length; i++)
            {
                for (start = i; i < s.Length && char.IsLetterOrDigit(s[i]); i++) { }
                if (i > start) words.Add(s[start..i]);
            }
            return words;
        }
    }
}
