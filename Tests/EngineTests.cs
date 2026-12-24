using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace Corrector;

static partial class SelfTest
{
    static readonly Lazy<Engine> TheEngine = new(Engine.Load);

    // Como en la vida real: con cada tecla que no es letra ni número se llama a Fix con lo que hay hasta ahí, y al final con Enter.
    static string Typed(string text, Options? options = null, Edge edge = Edge.Start, char last = '\n')
    {
        var engine = TheEngine.Value;
        engine.Options = options ?? new();
        try
        {
            var done = "";
            foreach (var c in text)
            {
                if (!char.IsLetterOrDigit(c)) done = engine.Fix(done, c, edge, 0);
                done += c;
            }
            return engine.Fix(done, last, edge, 0);
        }
        finally { engine.Options = new(); }
    }

    static void Becomes(string from, string to, Options? options = null) => Equal(to, Typed(from, options), $"\"{from}\"");
    static void Stays(params string[] lines) { foreach (var line in lines) Becomes(line, line); }

    // {ideal|aceptable}: valen las dos.
    static bool Matches(string wanted, string got) =>
        Regex.IsMatch(got, "^" + string.Concat(Regex.Split(wanted, @"(\{[^}]*\})").Select(p => p.StartsWith('{') ? "(?:" + string.Join('|', p[1..^1].Split('|').Select(Regex.Escape)) + ")" : Regex.Escape(p))) + "$");

    static void T_Motor_casos()
    {
        using var reader = new StreamReader(typeof(SelfTest).Assembly.GetManifestResourceStream("casos.txt")!);
        var bad = new List<string>();
        int all = 0;
        foreach (var line in reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && l[0] != '#'))
        {
            var parts = line.Split(" => ");
            all++;
            var got = Typed(parts[0]);
            if (!Matches(parts[^1], got)) bad.Add($"\n  quería {parts[^1]}\n  salió  {got}");
        }
        Equal(56, all, "cantidad de casos");
        Check(bad.Count == 0, $"{bad.Count} de {all}:{string.Concat(bad)}");
    }

    // El motor de verdad con el recuerdo y un campo: en pantalla tiene que quedar lo mismo, y deshacer cualquier corrección tiene que devolver lo tecleado.
    static void T_Motor_tecleado()
    {
        TheEngine.Value.Options = new();
        using var reader = new StreamReader(typeof(SelfTest).Assembly.GetManifestResourceStream("casos.txt")!);
        var bad = new List<string>();
        int undone = 0;
        foreach (var line in reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && l[0] != '#'))
        {
            var parts = line.Split(" => ");
            foreach (var arrows in new[] { true, false })
            {
                var edits = 0;
                for (var stop = 0; stop <= edits; stop++)   // 0: hasta el final; n: deshacer la corrección número n
                {
                    var (t, f, n) = (NewTyping(TheEngine.Value.Fix), new FakeField(), 0);
                    t.NoArrows = !arrows;
                    foreach (var c in parts[0])
                    {
                        var before = f.Text.ToString();
                        var edit = t.Char(c).Edit;
                        if (edit is { } e) f.Do(e);
                        f.Type(c);
                        t.Shoot()?.Compare(f.Before, true);
                        if (t.Text != f.Text.ToString()) bad.Add($"\n  recuerda {t.Text}\n  hay      {f.Text}");
                        if (edit == null || ++n != stop) continue;
                        if (t.Backspace() is { Swallow: true, Edit: { } back }) { f.Do(back); undone++; if (f.Text.ToString() != before + c) bad.Add($"\n  había  {before + c}\n  volvió {f.Text}"); }
                        break;
                    }
                    if (stop > 0) continue;
                    edits = n;
                    if (t.Enter().Edit is { } last) f.Do(last);
                    if (arrows && !Matches(parts[^1], f.Text.ToString())) bad.Add($"\n  quería {parts[^1]}\n  quedó  {f.Text}");
                }
            }
        }
        Check(bad.Count == 0, $"{bad.Count}:{string.Concat(bad.Take(8))}");
        Check(undone > 80, $"deshizo solo {undone}");
    }

    static void T_Motor_tildes()
    {
        Becomes("la opcion de la cancion", "La opción de la canción");
        Becomes("el señor esta en la oficina", "El señor está en la oficina");
        Becomes("quiero que este listo", "Quiero que esté listo");
        Becomes("quiero este archivo", "Quiero este archivo");
        Becomes("no se como hacerlo", "No sé cómo hacerlo");
        Becomes("no se puede entrar", "No se puede entrar");
        Becomes("el año que viene hacia el sur", "El año que viene hacia el sur");
        Becomes("el pinguino nada", "El pingüino nada");
        Becomes("manana hay sueno", "Mañana hay sueño");
        Becomes("a mi me gusta mi casa", "A mí me gusta mi casa");
        Becomes("queres venir? podes traer algo", "¿Querés venir? Podés traer algo");
        // Con la palabra siguiente se corrige la anterior.
        Equal("la casa está cerrada", TheEngine.Value.Fix("la casa esta cerrada", ' ', Edge.Boundary, 0), "la anterior");
    }

    static void T_Motor_vos_y_tu_quedan()
    {
        Stays("Si necesitas algo, avisame", "Si necesitás algo, avisame", "Mira esto", "Mirá esto", "Puedes venir cuando quieras", "Fijate en la carpeta y dejalo ahí", "Vos sabés y tú sabes", "Mandale el mail", "Como te dije ayer, el que vino no era él",
            "Sé que vino", "Te llamo cuando llego a casa", "Dejo todo listo hoy", "Me la quedé, la uso siempre", "Tomo el té sin azúcar", "Aún no terminó y aun así lo usan", "Hacé lo que quieras");
    }

    static void T_Motor_preguntas()
    {
        Becomes("como andas?", "¿Cómo andas?");
        Becomes("hola, como estas?", "Hola, ¿cómo estás?");
        Becomes("que lindo dia!", "¡Qué lindo día!");
        Becomes("me voy a dormir, vos que haces?", "Me voy a dormir, ¿vos qué hacés?");
        Becomes("Ya está. donde queda?", "Ya está. ¿Dónde queda?");
        Becomes("porque no viniste?", "¿Por qué no viniste?");
        Stays("¿Ya está?", "¡Buenísimo!", "https://ejemplo.com/buscar?q=opcion", "¿En serio? ¡No!");
        // MS: 2026-12-24: sin el espacio después del signo, como con la coma.
        foreach (var (typed, want) in new[] { ("hola!como estas?", "¡Hola! ¿Cómo estás?"), ("gracias!!te debo una", "¡Gracias!! Te debo una"), ("viste?te lo dije", "¿Viste? Te lo dije"), ("como va?todo bien?", "¿Cómo va? ¿Todo bien?") })
            Check(Typed(typed) == want, $"\"{typed}\": esperaba '{want}', dio '{Typed(typed)}'");
        Stays("Usa !important en el css", "Escribí !help en el chat", "Entrá a https://ejemplo.com/buscar?q=opcion y fijate");
        Check(!Typed("hola !como estas?").Contains('¿'), "con el espacio del lado equivocado no se sabe dónde empieza la pregunta");
        Becomes("gracias !", "¡Gracias!");
        // Sin saber qué hay antes, ni ¿ ni mayúscula.
        Check(TheEngine.Value.Fix("como andas", '?', Edge.Boundary, 0) is "como andas" or "cómo andas", "sin principio conocido");
    }

    static void T_Motor_mayusculas()
    {
        Becomes("dale. nos vemos", "Dale. Nos vemos");
        Becomes("trabajo con windows y google en buenos aires", "Trabajo con Windows y Google en Buenos Aires");
        Becomes("prendo la pc", "Prendo la PC");
        Becomes("vivo en argentina", "Vivo en Argentina");
        Stays("La economía argentina crece", "Nos vemos el lunes de enero", "Traé pan, leche, etc. y volvé", "Bueno... después vemos", "A las 9 a.m. salimos", "El Sr. juez llegó");
        Equal("nos vemos", TheEngine.Value.Fix("nos vemos", ' ', Edge.Boundary, 0), "después de algo que no se conoce");
        Equal("hola a todos\nBuen día", TheEngine.Value.Fix("hola a todos\nbuen día", ' ', Edge.Boundary, 0), "renglón nuevo");
    }

    static void T_Motor_espacios()
    {
        Becomes("Hola  mundo", "Hola mundo");
        Becomes("Traé pan , leche y yerba .", "Traé pan, leche y yerba.");
        Becomes("Venís ?", "¿Venís?");
        Becomes("Traé pan,leche y yerba", "Traé pan, leche y yerba");
        Stays("Nombre   Apellido", "Sale 1,5 o 2,5", "El archivo .json está", "No sé ... puede ser", "Jaja :) nos vemos ;)", "id,nombre,direccion", "git add .");
    }

    static void T_Motor_pegadas()
    {
        Becomes("nose que hacer", "No sé qué hacer");
        Becomes("porfavor vení", "Por favor vení");
        Becomes("aveces pasa, osea seguido", "A veces pasa, o sea seguido");
        Becomes("haber si anda", "A ver si anda");
        Stays("Tiene que haber si o si un error".Replace("si o si", "sí o sí"));
    }

    static void T_Motor_tipeo()
    {
        Becomes("El porgrama se cierra", "El programa se cierra");
        Becomes("Hay que consutruir otro", "Hay que construir otro");
        Becomes("La imagen se distorciona", "La imagen se distorsiona");
        Becomes("Nesesito tiempo", "Necesito tiempo");
        Becomes("Cambié la contraceña", "Cambié la contraseña");
        Stays("Hacé un merge de la query", "El módulo usa dos interfaces", "El programa hace un reset", "Commiteé y deployé el backend", "Laburé con el chabón en el bondi", "Un cafecito y un asadito", "Hablé con Kowalczyk", "Probé el refactoreo del componente");
    }

    // ---- MS: 2026-12-23: regresiones. Cada una fallaba con una versión anterior del motor. ----

    static void T_Motor_apodos_y_lugares()
    {
        Stays("Gracias Seba, te debo una", "Seba llega tarde", "Le dije a checho que venga", "Lo hizo chicho", "Hola ezequias", "Hola vivi, gracias");
        Becomes("yo vivi en cordoba", "Yo viví en Córdoba");
        Becomes("el proveedor es de obera", "El proveedor es de Oberá");
    }

    static void T_Motor_voseo_con_pronombres()
    {
        Stays("Che, sugerime eso cuando puedas", "Transferime la plata hoy", "Desinstalalo y reinstalalo", "Dale, conseguilo", "Si no quiere, convertime el archivo");
    }

    static void T_Motor_dos_lecturas()
    {
        Stays("Comimos milanesas con puré de papa", "Compré un kilo de papa", "La campana de la iglesia", "Un mono en la jaula", "Dale, aun los nuevos deben firmar");
        Becomes("mi papa llega hoy", "Mi papá llega hoy");
        Becomes("la auditoria interna", "La auditoría interna");
    }

    // "Termino", "liquido", "publico": yo. "Terminó", "líquido", "público": otra persona o una cosa.
    static void T_Motor_quien_lo_hizo()
    {
        Stays("Yo lo liquido el viernes", "Primero numero las hojas", "Te lo publico mañana", "Lo deposito y te mando el comprobante", "Lo que critico es el proceso", "Este mes publico menos", "Publico de nuevo el aviso",
            "El lunes termino el informe", "El viernes entro a las nueve", "El menú inicio está vacío", "El gobierno gana impulso", "Mando el mail de ayer", "Desde ayer espero respuesta", "Dale, valido y vemos", "Lo que publicas ahí queda");
        Becomes("el cliente mando un mail", "El cliente mandó un mail");
        Becomes("el proceso fallo anoche", "El proceso falló anoche");
        Becomes("ayer me mando un audio", "Ayer me mandó un audio");
        Becomes("se me complico", "Se me complicó");
        Becomes("hice el envio ayer", "Hice el envío ayer");
        Becomes("numero de cliente", "Número de cliente");
        Becomes("ultimo dia para anotarse", "Último día para anotarse");
    }

    static void T_Motor_ya_lo_revise()
    {
        Stays("Luego ingrese la clave", "No lo cambie por ahora", "Espero que lo revise hoy", "Cuando termine te aviso", "Ayer corte de luz", "Para que conecte bien");
        Becomes("ya lo revise", "Ya lo revisé");
        Becomes("recien lo instale", "Recién lo instalé");
        Becomes("anoche termine tarde", "Anoche terminé tarde");
        Becomes("el mail que mande ayer", "El mail que mandé ayer");
    }

    static void T_Motor_se_pregunta_algo()
    {
        Stays("Tengo como 20 tickets", "Entrá como administrador", "Avisame cuanto antes", "Avisame cuando llegues", "¿Sabe usted que ahora es jueves?", "El cliente, con quien hablé ayer, dice que no", "El motivo por que lo hicimos es claro", "Lo hago por que quiero");
        Becomes("preguntale cuanto tarda", "Preguntale cuánto tarda");
        Becomes("tenes idea de cuanto sale?", "¿Tenés idea de cuánto sale?");
        Becomes("y ustedes como andan?", "¿Y ustedes cómo andan?");
        Becomes("no se por que falla", "No sé por qué falla");
    }

    static void T_Motor_lo_que_paso()
    {
        Stays("Me paso la vida esperando", "Te paso el archivo", "Te paso lo que me mandaron", "Se a cortado la luz");
        Becomes("me paso que no abre", "Me pasó que no abre");
        Becomes("me paso lo mismo", "Me pasó lo mismo");
        Becomes("me fallo el deploy", "Me falló el deploy");
        Becomes("me aviso el cliente", "Me avisó el cliente");
        Becomes("no se a que hora llega", "No sé a qué hora llega");
        Becomes("ya se a quien preguntarle", "Ya sé a quién preguntarle");
    }

    // "Uh, no llego" pasaba a "no llegó": sin nadie a la vista, en un chat habla uno mismo.
    static void T_Motor_habla_uno_mismo()
    {
        Stays("Uh, no llego", "Creo que no llego", "Avisale que no llego", "Todavía no termino", "A las 8 no llego", "Si salgo a las 6 no llego", "¿Por qué no llego?", "Aguantá que ya llego", "Decile que ya paso", "Cuando termino la reunión te llamo", "Si no contesta el cliente te llamo", "Cuando el jefe pregunta le contesto", "Mientras espero el deploy tomo un café", "Cuando baje el dólar viajo", "Si no hay nadie entro", "El que uso anda bien", "¿En qué paso falla?", "¿Qué paso falta?", "¿Le paso el ticket?", "¿A quién le mando el mail?", "En enero me obligo a salir", "Uso este teclado desde ayer", "Mando el informe de la semana pasada");
        Becomes("ya llego el paquete?", "¿Ya llegó el paquete?");
        Becomes("ayer llego el paquete", "Ayer llegó el paquete");
        Becomes("el paquete no llego", "El paquete no llegó");
        Becomes("no llego nadie", "No llegó nadie");
        Becomes("se me cayo la compu", "Se me cayó la compu");
        Becomes("cayo el server", "Cayó el server");
        Becomes("cuanto salio?", "¿Cuánto salió?");
        Becomes("no funciono", "No funcionó");
        Becomes("no me gusto", "No me gustó");
        Becomes("que paso con el deploy?", "¿Qué pasó con el deploy?");
        Becomes("hable con Juan ayer", "Hablé con Juan ayer");
        Becomes("el lunes pasado hable con el", "El lunes pasado hablé con él");
    }

    // "¿Esta almohada sirve?" pasaba a "¿Está almohada sirve?": hace falta saber si lo que sigue es una cosa o lo que hace.
    static void T_Motor_sustantivo_o_verbo()
    {
        Stays("¿Esta almohada sirve?", "¿Esta va?", "¿Esta cuánto sale?", "¿Esta consulta anda?", "Esta ya la vi", "Esta la hice yo", "Esta que te mando es la nueva", "Esta de arriba no anda", "Esta trae todos los registros", "Esta sola alcanza", "Me gusta más esta", "La otra no, esta", "Cuando esta termine arranca la otra", "Ya esta semana arranco", "Mandame la foto esta tarde",
            "El nene no anda", "Tu oferta me gusta", "¿Tu cadena sirve?", "A mi torta le falta azúcar", "Vi que el mismo modelo sirve", "El formulario no valida", "No valida", "El back valida", "El job no publica");
        Becomes("esta rota la compu", "Está rota la compu");
        Becomes("la app esta caida", "La app está caída");
        Becomes("ya esta subida la app", "Ya está subida la app");
        Becomes("esta lista la comida?", "¿Está lista la comida?");
        Becomes("a mi me gusta", "A mí me gusta");
        Becomes("lo hizo el mismo", "Lo hizo él mismo");
    }

    static void T_Motor_que_y_como()
    {
        Stays("¿Sabés que me compré un auto?", "Mirá que te llamo", "Mirá que cierra a las 8", "Mirá que hace frío", "Fijate donde dice total", "Fijate como te dije", "¿Como qué?", "¿Donde siempre?", "¿Para que quede igual?", "¡Que descanses!", "Que Dios te oiga", "Que Boca gane", "Que mañana venga", "Creo que tal vez viene", "Filtrá por estado,tipo", "Usá el formato nombre,apellido", "Separá con coma: nombre,apellido");
        Becomes("que ganas de irme", "Qué ganas de irme");
        Becomes("que bronca", "Qué bronca");
        Becomes("contame que tal anda", "Contame qué tal anda");
        Becomes("decime que te parece", "Decime qué te parece");
        Becomes("te cuento como me fue", "Te cuento cómo me fue");
        // MS: 2026-12-24: lo mismo con "te aviso", "te digo" y "te muestro".
        foreach (var (typed, want) in new[] { ("te aviso como me fue", "Te aviso cómo me fue"), ("te digo como es", "Te digo cómo es"), ("te muestro donde queda", "Te muestro dónde queda"),
            ("te aviso como siempre", "Te aviso como siempre"), ("te digo como amigo", "Te digo como amigo"), ("te digo como sea", "Te digo como sea"), ("te digo como te lo diría mi vieja", "Te digo como te lo diría mi vieja"), ("te muestro como queda", "Te muestro cómo queda"), ("te aviso cuando llegue", "Te aviso cuando llegue"), ("puse el aviso como me dijiste", "Puse el aviso como me dijiste") })
            Becomes(typed, want);
    }

    // MS: 2026-12-24: lo que se escribe en un chat: palabras estiradas, risas, "uh", "che" y "no sé" seguido de un pedido.
    static void T_Motor_de_chat()
    {
        foreach (var (typed, want) in new[] { ("holaaa como estas?", "Holaaa ¿cómo estás?"), ("siiii dale", "Siiii dale"), ("graciasss por todo", "Graciasss por todo"), ("diosss que calor", "Diosss que calor"),
            ("jajaj que boludo", "Jajaj qué boludo"), ("jsjsjs que bueno", "Jsjsjs qué bueno"), ("uh que garron", "Uh qué garrón"), ("che que paso con el auto", "Che qué pasó con el auto"), ("jaja haber si venis", "Jaja a ver si venís"), ("che tubo un problema", "Che tuvo un problema"),
            ("no se fijate en la pagina", "No sé fijate en la página"), ("no se decime vos", "No sé decime vos"), ("no se vos pero yo me voy", "No sé vos pero yo me voy"), ("no se dale", "No sé dale"),
            ("que se yo", "Qué sé yo"), ("che que se yo", "Che qué sé yo"), ("lo que se yo es distinto", "Lo que sé yo es distinto"), ("ay que hacer algo", "Hay que hacer algo"), ("ay que ver que pasa", "Hay que ver qué pasa"), ("ay que lindo", "Ay qué lindo"),
            ("mañna te llamo", "Mañana te llamo"), ("nos vemos mañan", "Nos vemos mañana"), ("te llamo manaña", "Te llamo mañana") })
            Becomes(typed, want);
        Stays("No se instala el driver", "Que no se regale nada", "No se revela el secreto", "Que no se remate la casa", "No se combate así", "Che que no se te olvide", "Uh que se rompa", "Jaja que Juan no viene", "El ají está caro", "El eje está roto");
    }

    // MS: 2026-12-23: "esta" cuando es una cosa, y "está" cuando de verdad falta la tilde.
    static void T_Motor_esta_o_la_otra()
    {
        Stays("Dame esta en talle L", "¿Te mando esta o la otra?", "Me gusta más esta que la otra", "Mandale esta a Juan", "Prefiero esta que es más barata", "Analiza esta lista de clientes", "Convierte esta lista en una tabla", "Dejá esta abierta y cerrá la otra",
            "Esta la pago yo, la próxima vos", "Esta la dejo para después", "Esta ya no sirve", "Esta siempre falla", "Esta en cambio no falla", "Esta de Laura es mejor", "Esta con papas y la otra con ensalada", "¿Esta para qué sirve?",
            "Mirá la foto esta", "La mina esta no contesta", "La factura esta ya la pagué", "No me gusta ni esta ni la otra", "Primero esta, después la otra");
        Becomes("aca esta el link", "Acá está el link");
        Becomes("la farmacia de la esquina esta de turno", "La farmacia de la esquina está de turno");
        Becomes("lo que compre esta en el placard", "Lo que compré está en el placard");
        Becomes("esta la mesa puesta", "Está la mesa puesta");
        Becomes("esta de vacaciones", "Está de vacaciones");
        Becomes("solo esta en prod", "Solo está en prod");
        Becomes("esta Juan?", "¿Está Juan?");
        Becomes("y tu vieja como esta?", "¿Y tu vieja cómo está?");
        Becomes("que lindo que esta", "Qué lindo que está");
        Becomes("avisame cuando este", "Avisame cuando esté");
    }

    static void T_Motor_fechas_y_ayer()
    {
        Stays("El 24 ceno con mi vieja", "Te aviso que el 15 no trabajo", "El 5 de enero viajo", "Lo que me pediste ayer lo mando hoy", "El mail que me mandaste ayer lo contesto a la tarde", "Lo que me prestaste el lunes pasado te lo llevo el sábado",
            "Reviso los cambios subidos ayer", "Con mi hermano no me hablo desde Navidad", "Si el campo viene vacío tiro un error y corto la ejecución", "Una consulta te molesto");
        Becomes("ayer me llamo Juan", "Ayer me llamó Juan");
        Becomes("juan me paso el link", "Juan me pasó el link");
        Becomes("me llamo mi vieja", "Me llamó mi vieja");
        Becomes("me tiro un error", "Me tiró un error");
        Becomes("el build fallo", "El build falló");
        Becomes("no me llego nada", "No me llegó nada");
        Becomes("te llego?", "¿Te llegó?");
        Becomes("cuando llego Juan?", "¿Cuándo llegó Juan?");
        Becomes("hable con el ayer", "Hablé con él ayer");
        Becomes("todavia no llegue", "Todavía no llegué");
    }

    static void T_Motor_ordenes_y_deseos()
    {
        Stays("La función valida datos", "La página publica noticias", "Valida que el campo exista", "La función valida si existe", "Que administración mande la factura", "Que tal vez no venga", "Que firme Laura", "A que te gano al truco",
            "Con que me mandes una captura me arreglo", "¿Sabés que me duele la rodilla?", "Ver como PDF", "Mi vieja sabe como nadie hacer empanadas", "Preguntale a quien sepa", "Consultar donde corresponda",
            "Capaz me quede en casa", "Reserve la preparación y siga con el relleno", "Entre a la web con su usuario", "Que vos vengas me alegra", "Claude Pro ahora sale veinte dólares por mes", "Los dtos se mapean en el service", "Pollo al ajillo con papas fritas");
        Becomes("lastima que no pudiste venir", "Lástima que no pudiste venir");
        Becomes("que sueño", "Qué sueño");
        Becomes("hola, que tal estas?", "Hola, ¿qué tal estás?");
    }

    // MS: 2026-12-23: lo que cuenta algo antes de la coma queda afuera de la pregunta.
    static void T_Motor_cuenta_y_pregunta()
    {
        Becomes("ya lo subi, podes probar?", "Ya lo subí, ¿podés probar?");
        Becomes("el build paso, hacemos el deploy?", "El build pasó, ¿hacemos el deploy?");
        Becomes("el cliente confirmo, avanzamos?", "El cliente confirmó, ¿avanzamos?");
        Becomes("la prueba paso", "La prueba pasó");
        Stays("Falta el cuarto paso", "Seguí la guía paso a paso", "Es el mismo paso", "Este es el siguiente paso");
        Becomes("te mande la plata, la recibiste?", "Te mandé la plata, ¿la recibiste?");
        Becomes("salio bien, seguimos?", "Salió bien, ¿seguimos?");
        Becomes("una consulta, el total incluye IVA?", "Una consulta, ¿el total incluye IVA?");
        Stays("¿Querés pan, queso o jamón?", "¿Hay que mandar el mail, avisar a Juan y cerrar el ticket?", "¿Me pasás la clave, Juan?", "¿Está Juan, el de sistemas?", "¿Tenés un cargador, uno que ande?");
        Becomes("queres pan, queso o jamon?", "¿Querés pan, queso o jamón?");
        Becomes("me pasas la clave, Juan?", "¿Me pasas la clave, Juan?");
    }

    // MS: 2026-12-23: con "vos" a la vista el verbo va en la forma de vos, pero no todo lo que le sigue es un verbo.
    static void T_Motor_vos_y_ganas()
    {
        Becomes("vos tenes ganas?", "¿Vos tenés ganas?");
        Becomes("vos no tenes dudas", "Vos no tenés dudas");
        Becomes("vos me ayudas con la mudanza", "Vos me ayudás con la mudanza");
        Becomes("vos no pagas nada", "Vos no pagás nada");
        Stays("Vos eras el que cocinaba", "Vos no creas todo lo que dicen", "Con vos no tengo dudas", "¿Vos qué marcas usás?", "Y vos ganas de salir", "Yo que vos no compro nada", "Yo que vos me compro otro");
    }

    static void T_Motor_esta_sin_coma()
    {
        Becomes("no se si esta bien", "No sé si está bien");
        Becomes("si no esta lo dejo en porteria", "Si no está lo dejo en portería");
        Becomes("lo revise esta bien", "Lo revisé está bien");
        Becomes("la vi esta buena", "La vi está buena");
        Becomes("funciona esta bien", "Funciona está bien");
        Becomes("me aviso esta en camino", "Me avisó está en camino");
        Becomes("esta de compras, vuelve a las 5", "Está de compras, vuelve a las 5");
        Becomes("esta en la oficina y ese dia no puede", "Está en la oficina y ese día no puede");
        Becomes("asi como esta lo dejo", "Así como está lo dejo");
        Becomes("hay esta el archivo", "Ahí está el archivo");
        Becomes("ojala este todo bien", "Ojalá esté todo bien");
        Becomes("avisame cuando este listo", "Avisame cuando esté listo");
        Stays("Pasame la tabla esta", "¿Cómo se llama la mina esta?", "¿Anda esta?", "Esta mejor me gusta", "Cuando esta termine arranca la otra");
    }

    static void T_Motor_cuando_entre()
    {
        Stays("Cuando entre a la oficina avisame", "Cuando me compre la compu nueva te vendo esta", "Cuando gane la lotería renuncio", "No me acuerdo de cuando vivíamos ahí", "No es mala idea cuando hace calor");
        Becomes("cuando llegue ya se habian ido", "Cuando llegué ya se habían ido");
        Becomes("no se donde deje las llaves", "No sé dónde dejé las llaves");
        Becomes("no me acuerdo cuando lo compre", "No me acuerdo cuándo lo compré");
        Becomes("no tengo idea cuando sale", "No tengo idea cuándo sale");
        Becomes("hable con el cliente", "Hablé con el cliente");
        Becomes("cocine para diez personas", "Cociné para diez personas");
        Stays("Entre a la página, busque el producto y agregue al carrito", "Ingrese a la web y complete el formulario", "Entre por la puerta de atrás, por favor");
    }

    static void T_Motor_la_tarea_5()
    {
        Becomes("la consulta quedo para el jueves", "La consulta quedó para el jueves");
        Becomes("la tarea 5 quedo pendiente", "La tarea 5 quedó pendiente");
        Becomes("el ticket 4520 quedo abierto", "El ticket 4520 quedó abierto");
        Becomes("la version 3 cambio la api", "La versión 3 cambió la api");
        Becomes("si esta abierto compro pan", "Si está abierto compro pan");
        Stays("El 24 ceno con mi vieja", "Una consulta te molesto", "Exploto de bronca", "Quedo nada más con una duda");
    }

    static void T_Motor_que_suerte_que_viniste()
    {
        Becomes("que suerte que viniste", "Qué suerte que viniste");
        Becomes("que calor que hace", "Qué calor que hace");
        Becomes("ay que lindo", "Ay qué lindo");
        Becomes("ay que ir a comprar", "Hay que ir a comprar");
        Becomes("con que clave entro?", "¿Con qué clave entro?");
        Becomes("como nadie me aviso?", "¿Cómo nadie me avisó?");
        Becomes("no se quien pueda ayudarte", "No sé quién pueda ayudarte");
        Becomes("a que te referis", "A qué te referís");
        Becomes("la API publica que usamos", "La API pública que usamos");
        Becomes("la orden medica que me dieron", "La orden médica que me dieron");
        Stays("Con que me avises alcanza", "Ay que me muero", "A que te gano al truco");
    }

    // MS: 2026-12-23: "porque" da la causa y "por qué" pregunta el motivo, también con los dos signos.
    static void T_Motor_porque_causa()
    {
        Becomes("te enojaste porque no te avise?", "¿Te enojaste porque no te avisé?");
        Becomes("me lo podes mandar hoy, porque mañana viajo?", "¿Me lo podés mandar hoy, porque mañana viajo?");
        Becomes("porque no viniste?", "¿Por qué no viniste?");
        Becomes("dale, porque no vamos juntos?", "Dale, ¿por qué no vamos juntos?");
        Becomes("sabes porque no vino?", "¿Sabes por qué no vino?");
    }

    static void T_Motor_yo_no_se_la_di()
    {
        Becomes("yo no se la di", "Yo no se la di");
        Becomes("la factura yo ya se la mande", "La factura yo ya se la mandé");
        Becomes("no se la verdad", "No sé la verdad");
        Becomes("no se la clave", "No sé la clave");
        Becomes("no se lo que pasa", "No sé lo que pasa");
        Becomes("yo si puedo te ayudo", "Yo si puedo te ayudo");
        Becomes("yo si quiero ir", "Yo sí quiero ir");
    }

    static void T_Motor_esta_cuanto_sale()
    {
        Becomes("esta cuanto sale?", "¿Esta cuánto sale?");
        Becomes("este donde lo compraste?", "¿Este dónde lo compraste?");
        Becomes("esta la podemos dejar para despues", "Esta la podemos dejar para después");
        Becomes("esta estaba en oferta", "Esta estaba en oferta");
        Becomes("esta sola consulta tarda 10 segundos", "Esta sola consulta tarda 10 segundos");
        Becomes("esta la mesa puesta", "Está la mesa puesta");
        Becomes("esta como nueva", "Está como nueva");
        Becomes("si esta vacia tira error", "Si está vacía tira error");
    }

    static void T_Motor_el_no_poder()
    {
        Becomes("el no poder dormir me esta matando", "El no poder dormir me está matando");
        Becomes("el solo hecho de pensarlo me cansa", "El solo hecho de pensarlo me cansa");
        Becomes("el no quiere venir", "Él no quiere venir");
        Becomes("el martes el no esta", "El martes él no está");
    }

    static void T_Motor_hable_y_me_dijo()
    {
        Becomes("hable con juan y me dijo que si", "Hablé con Juan y me dijo que sí");
        Becomes("mande el mail y no me contestaron", "Mandé el mail y no me contestaron");
        Becomes("busque en google y no aparece nada", "Busqué en Google y no aparece nada");
        Stays("Complete el formulario y no olvide firmarlo", "Revise el correo y no responda mensajes raros", "Llame al banco y pida un reclamo", "Corte de luz y no anda nada");
    }

    static void T_Motor_siglas_y_sueltas()
    {
        Stays("Los precios en EE. UU. están en dólares", "El área de RR. HH. aprobó la licencia", "¿Que cuándo vuelvo?", "La tabla pagina bien, pero no ordena", "Si me sacan el café, colapso", "Ojalá celebre muchos años más");
        Becomes("colapso la base", "Colapsó la base");
        Becomes("hay 3 maquinas", "Hay 3 máquinas");
        Becomes("el usuario apreta el boton", "El usuario apreta el botón");
        Becomes("apreta el boton verde", "Apretá el botón verde");
        Becomes("estoy en la puerta, bajas?", "Estoy en la puerta, ¿bajas?");
    }

    static void T_Motor_no_se_donde()
    {
        Becomes("no se donde esta el archivo", "No sé dónde está el archivo");
        Becomes("no se cuanto sale", "No sé cuánto sale");
        Becomes("no se cuando llega", "No sé cuándo llega");
        Becomes("no me acuerdo cuando vence", "No me acuerdo cuándo vence");
        Becomes("contame que paso", "Contame qué pasó");
        Becomes("decime que necesitas", "Decime qué necesitas");
        Becomes("vos que opinas?", "¿Vos qué opinás?");
        Becomes("yo tanbien", "Yo también");
        Becomes("hay te mando el archivo", "Ahí te mando el archivo");
        Becomes("iva a llamarte", "Iba a llamarte");
        Stays("¿Qué opinas?", "Pagué el IVA a fin de mes");
    }

    static void T_Motor_coma_pegada()
    {
        Stays("La cabecera es fecha,importe", "Las coordenadas x,y del punto", "Los campos son nombre,apellido y edad");
        Becomes("es facil,pero cuesta", "Es fácil, pero cuesta");
        Becomes("soporta WPA3,pero mi compu no", "Soporta WPA3, pero mi compu no");
        Becomes("corri las pruebas,y anduvo", "Corrí las pruebas, y anduvo");
    }

    // MS: 2026-12-23: lo de antes de la coma se cuenta: el ¿ iba al principio y lo volvía pregunta.
    static void T_Motor_cuenta_y_despues_pregunta()
    {
        Becomes("no encuentro las llaves, las viste?", "No encuentro las llaves, ¿las viste?");
        Becomes("me olvide la billetera, pagas vos?", "Me olvidé la billetera, ¿pagas vos?");
        Becomes("no contesta nadie, sigo llamando?", "No contesta nadie, ¿sigo llamando?");
        Becomes("se corto la luz, por tu casa tambien?", "Se cortó la luz, ¿por tu casa también?");
        Becomes("me sale error 500, a vos tambien?", "Me sale error 500, ¿a vos también?");
        Becomes("vino el tecnico, todo bien?", "Vino el técnico, ¿todo bien?");
        Becomes("van 2 a 0, estas mirando?", "Van 2 a 0, ¿estás mirando?");
        Becomes("esta lloviendo, igual vamos?", "Está lloviendo, ¿igual vamos?");
        Becomes("la reunion es a las 5, te sirve?", "La reunión es a las 5, ¿te sirve?");
        Becomes("hoy cobro, venis?", "Hoy cobro, ¿venís?");
        Becomes("se cayo el server, cuando podes?", "Se cayó el server, ¿cuándo podés?");
        Becomes("ya comi, a que hora salis?", "Ya comí, ¿a qué hora salís?");
        Becomes("me voy al super necesitas algo?", "Me voy al super ¿necesitas algo?");
        Becomes("salio el deploy, el de la tarde?", "¿Salió el deploy, el de la tarde?");
        Becomes("hay reunion hoy, a las 5?", "¿Hay reunión hoy, a las 5?");
        Becomes("ya comiste, o te espero?", "¿Ya comiste, o te espero?");
        Stays("¿Vino Juan, el de sistemas?", "¿Se puede pagar con tarjeta, cuando pueda?", "¿No sería mejor esperar, por las dudas?", "¿Llegué tarde, no?");
    }

    static void T_Motor_haber_que_hacer()
    {
        Stays("Va a haber que hacer algo.", "Ojalá no haya que hacer nada más.", "Vos ya sabés que hacer eso está prohibido.", "Ya sé que hacer esto lleva tiempo.", "No saben que fumar mata.", "El sí del cliente llegó ayer.");
        Becomes("no se que hacer", "No sé qué hacer");
        Becomes("no se que hacer con esto", "No sé qué hacer con esto");
        Becomes("no se que hacer el lunes", "No sé qué hacer el lunes");
        Becomes("vos sabés que hacer en estos casos", "Vos sabés qué hacer en estos casos");
        Becomes("el si vino ayer", "Él sí vino ayer");
    }

    static void T_Motor_palabras_de_aca()
    {
        foreach (var word in "sanata gurises laburador laburadores choreos cuetes chupines tocos coimeros percanta".Split(' ')) Stays($"Me habló de {word} todo el día.");
    }

    static void T_Motor_signos_que_se_nombran()
    {
        Stays("La query string empieza con ?", "Apretá ? para ver la ayuda", "El operador ?? devuelve el valor por defecto", "El símbolo ! niega la condición", "Yahoo! es una empresa", "Me salió #REF! en la planilla", "Usá la tecla . del teclado", "La cabecera del archivo es fecha,importe");
        Becomes("el mensaje \"desea continuar?\" no desaparece", "El mensaje \"¿desea continuar?\" no desaparece");
        Becomes("xq no vino Juan?", "¿xq no vino Juan?");
    }

    static void T_Motor_no_empieza_una_frase()
    {
        Stays("Cant. de bultos: 3", "Pto. de venta 3", "Obs. sin novedades", "Ref. su nota", "a) Revisar", "sudo apt update", "echo hola", "Me sale \"cannot continue\" al instalar");
    }

    static void T_Motor_lugares_de_dos_palabras()
    {
        Stays("Esos son buenos aires para el equipo", "Es una costa rica en peces");
        Becomes("viajo a mar del plata", "Viajo a Mar del Plata");
        Becomes("vivo en buenos aires", "Vivo en Buenos Aires");
    }

    static void T_Motor_mas_pegadas()
    {
        Stays("Mi cuñado viene", "Tiene un sobretodo gris", "La factura fue devuelta", "Lo que hay está bien", "Uso Windows 11 pro la mayor parte del tiempo", "Toda vía de acceso");
        Becomes("cunado puedas me avisas", "Cuando puedas me avisas");
        Becomes("mi cunado viene", "Mi cuñado viene");
        Becomes("sobretodo en los reportes", "Sobre todo en los reportes");
        Becomes("en ves de eso", "En vez de eso");
        Becomes("los datos delos clientes", "Los datos de los clientes");
        Becomes("voy ha revisar", "Voy a revisar");
        Becomes("si o si hoy", "Sí o sí hoy");
        Becomes("hay que canviar el cable", "Hay que cambiar el cable");
        Becomes("muchas gracis", "Muchas gracias");
        // La barra, una letra tarde o una antes.
        Becomes("Deja el más nuev ode cada cliente", "Deja el más nuevo de cada cliente");
    }

    // MS: 2026-12-24: dos frases seguidas sin coma. El ¿ caía mal en cuatro de cada cinco.
    static void T_Motor_dos_frases_sin_coma()
    {
        Becomes("no puedo hablar es urgente?", "No puedo hablar ¿es urgente?");
        Becomes("ya llegue donde estas?", "Ya llegué ¿dónde estás?");
        Becomes("no me anda el vpn que hacemos?", "No me anda el vpn ¿qué hacemos?");
        Becomes("no se si llego aceptan tarjeta?", "No sé si llego ¿aceptan tarjeta?");
        Becomes("una consulta te paso el ticket?", "Una consulta ¿te paso el ticket?");
        Becomes("perdon que te moleste tenes un segundo?", "Perdón que te moleste ¿tenés un segundo?");
        Becomes("perdon que insista a vos te anda?", "Perdón que insista ¿a vos te anda?");
        Becomes("disculpen que interrumpa alguien usa el server de qa?", "Disculpen que interrumpa ¿alguien usa el server de qa?");
        Becomes("perdon que dijiste?", "Perdón ¿qué dijiste?");
        Becomes("el rumor es verdad?", "¿El rumor es verdad?");
        Becomes("no, por?", "No, ¿por?");
        Becomes("nada, vos?", "Nada, ¿vos?");
        Becomes("si, vos?", "Sí, ¿vos?");
        Stays("¿El archivo que me mandaste lo viste?", "¿Esta es la lista que hacemos siempre?", "¿La torta que hacemos es para Juan?", "¿El mr que subiste ya está aprobado?", "¿Te paso a buscar o venís?", "¿No te molesta que fume?", "¿Le digo que venga?", "¿Hace cuánto dejaste París?", "¿Hay algún lugar donde podamos hablar?");
    }

    static void T_Motor_envio_y_termino()
    {
        Becomes("te envio el archivo", "Te envío el archivo");
        Becomes("le envio el informe al cliente", "Le envío el informe al cliente");
        Stays("- termino de armar la demo", "- Termino de armar la demo");
        Becomes("Ok, termino de comer y voy", "Ok, termino de comer y voy");
        Becomes("juan termino la tarea", "Juan terminó la tarea");
        Becomes("el termino medio es mejor", "El término medio es mejor");
        Becomes("el calculo del iva esta mal", "El cálculo del iva está mal");
        Becomes("el numero esta mal", "El número está mal");
        Becomes("el termino la tarea", "Él terminó la tarea");
        Stays("- Término de entrega: 30 días", "Lunes: Termino de armar la demo");
    }

    static void T_Motor_seria_sabia_y_este()
    {
        Becomes("esta seria la mejor opcion", "Esta sería la mejor opción");
        Becomes("creo que seria mejor así", "Creo que sería mejor así");
        Becomes("el vino seria mejor", "El vino sería mejor");
        Becomes("no creo que este de acuerdo", "No creo que esté de acuerdo");
        Becomes("la gente sabia eso", "La gente sabía eso");
        Stays("Está seria desde ayer.", "La noto seria.", "Vino seria de la reunión.", "Está re seria hoy.", "La abuela sabia sonrió.", "Fijate que este de acá está roto.", "Creo que este de Juan está mejor.", "Aunque este de cuero es caro, me lo llevo.", "Ella trabajo no tiene, pero ganas le sobran.", "Ella creo que viene mañana.");
    }

    static void T_Motor_que_de_sorpresa()
    {
        Stays("¿Que no vino nadie a la reunión?", "¿Que yo dije eso? Ni loco.", "¿Que mañana es feriado?", "¿Que la reunión es hoy?", "Mirá que tipo 5 me voy.", "Mirá que hora y media es un montón.", "Mirá qué hora es.", "Mirá qué lindo día.", "No sé si sí o si no.", "Voy a ir sí o sí.");
        Becomes("que hora es?", "¿Qué hora es?");
        Becomes("que te pasa?", "¿Qué te pasa?");
    }

    // Un error de tipeo no puede terminar en otra palabra: si hay dudas, queda como está.
    static void T_Motor_tipeos_que_eran_otra_cosa()
    {
        Stays("Revisa la tabl nueva", "El prro ladra", "Me qued sin luz", "Quiero exporar el reporte", "Cuando puedas avisamr", "La carha de datos falló", "El moduo de stock", "No es para atnto", "Me gustan los chipas y ya");
        Becomes("la mayora calidad posible", "La mayor calidad posible");
        Becomes("si qeres te ayudo", "Si querés te ayudo");
        Becomes("la estmacion esta mal", "La estimación está mal");
        Becomes("pasame el listdo de clientes", "Pasame el listado de clientes");
        Becomes("hay que facturat hoy", "Hay que facturar hoy");
        Becomes("falta valdar el formulario", "Falta validar el formulario");
        Becomes("el relaese sale el jueves", "El release sale el jueves");
        Becomes("tengo una reunio a las 3", "Tengo una reunión a las 3");
        Becomes("no lo izo nunca", "No lo hizo nunca");
        Becomes("del peido de ayer", "Del pedido de ayer");
    }

    static void T_Motor_errores_de_oido()
    {
        foreach (var pair in "hase=hace dise=dice presio=precio huvo=hubo senar=cenar abia=había haser=hacer desidir=decidir desicion=decisión tanbien=también imbierno=invierno jente=gente yave=llave vuelbo=vuelvo dijistes=dijiste hicistes=hiciste obio=obvio cabesa=cabeza".Split(' '))
        {
            var (bad, good) = (pair.Split('=')[0], pair.Split('=')[1]);
            Becomes($"bueno {bad} entonces", $"Bueno {good} entonces");
        }
        Becomes("a ver, aber si anda", "A ver, a ver si anda");
        Becomes("te embio el archivo", "Te envío el archivo");
    }

    // Terminaciones que siempre llevan tilde, esté o no la palabra en el diccionario.
    static void T_Motor_terminaciones_con_tilde()
    {
        Becomes("esta carisimo todo", "Está carísimo todo");
        Becomes("un tipo flaquisimo", "Un tipo flaquísimo");
        Becomes("el traumatologo dijo que no", "El traumatólogo dijo que no");
        Becomes("un dolor neurologico", "Un dolor neurológico");
        Becomes("hacemos la refacturacion hoy", "Hacemos la refacturación hoy");
        Becomes("renova el certificado vos", "Renová el certificado vos");
        Becomes("corre en debian", "Corre en Debian");
        Stays("La app no soporta suspicion", "Cargué nafta en la axion de la ruta", "Comimos marucha", "Me chocaron el paragolpe");
    }

    // MS: 2026-12-24: frases sueltas, cada una con su parecida que no hay que tocar al lado. Lo de la izquierda es lo que se escribe.
    static void T_Motor_frases_de_control()
    {
        foreach (var line in Control.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var (typed, right) = (line[..line.IndexOf(" => ")], line[(line.IndexOf(" => ") + 4)..]);
            if (typed == right) Stays(typed); else Becomes(typed, right);
        }
    }
    const string Control = """
        fecha envio => Fecha envío
        costo flete envio => Costo flete envío
        listo. metodo envio => Listo. Método envío
        fecha desvio => Fecha desvío
        juan envio => Juan envió
        soporte envio => Soporte envió
        el sp la valida y devuelve ok => El sp la valida y devuelve ok
        el sistema la valida contra afip => El sistema la valida contra AFIP
        laura la valida y yo la subo => Laura la valida y yo la subo
        tambien la valida contra el padron => También la valida contra el padrón
        despues la publica => Después la publica
        el pipeline la publica en el registry => El pipeline la publica en el registry
        la practica todos los dias => La practica todos los días
        la formula el area de costos => La formula el área de costos
        la fabrica en su casa => La fabrica en su casa
        la deuda la liquida en marzo => La deuda la liquida en marzo
        mi mamá la critica => Mi mamá la critica
        no la critica nunca => No la critica nunca
        si la critica, se enoja => Si la critica, se enoja
        la practica los martes => La practica los martes
        mi hija la practica desde chica => Mi hija la practica desde chica
        la pregunta la formula el juez => La pregunta la formula el juez
        la publica mañana => La publica mañana
        la fabrica cerro => La fábrica cerró
        la critica fue dura => La crítica fue dura
        lei la critica del libro => Leí la crítica del libro
        la practica es a las cinco => La práctica es a las cinco
        pasame la formula => Pasame la fórmula
        hoy la fabrica no abre => Hoy la fábrica no abre
        el lunes la practica empieza tarde => El lunes la práctica empieza tarde
        trabajo en la publica => Trabajo en la pública
        me gusta la practica => Me gusta la práctica
        fui a la fabrica => Fui a la fábrica
        cuando envio el formulario me tira error 500 => Cuando envío el formulario me tira error 500
        si envio el form sin fecha explota => Si envío el form sin fecha explota
        te aviso cuando envio el paquete => Te aviso cuando envío el paquete
        apenas envio el pedido se cuelga => Apenas envío el pedido se cuelga
        si le envio el parametro vacio trae todo => Si le envío el parámetro vacío trae todo
        cuando envio desde postman anda bien pero desde la app no => Cuando envío desde Postman anda bien pero desde la app no
        cuando lo envio me tira error => Cuando lo envío me tira error
        cada vez que envio el form se cierra => Cada vez que envío el form se cierra
        siempre que envio el form falla => Siempre que envío el form falla
        cuando envio un mail me rebota => Cuando envío un mail me rebota
        cuando juan envio el mail ya era tarde => Cuando Juan envió el mail ya era tarde
        el cliente envio los datos => El cliente envió los datos
        ayer envio el archivo => Ayer envió el archivo
        pablo me envio el archivo => Pablo me envió el archivo
        si te envio el archivo lo revisas => Si te envío el archivo lo revisas
        si lo envio hoy llega mañana => Si lo envío hoy llega mañana
        cuando llega el envio te aviso => Cuando llega el envío te aviso
        si el envio falla reintenta => Si el envío falla reintenta
        se lo envio pablo el lunes => Se lo envió Pablo el lunes
        ya lo envio soporte => Ya lo envió soporte
        recien envio el pedido el vendedor => Recién envió el pedido el vendedor
        ya envio el mail al proveedor hace una hora => Ya envió el mail al proveedor hace una hora
        ya lo envio el cliente => Ya lo envió el cliente
        nos lo envio el proveedor => Nos lo envió el proveedor
        hace un rato envio el archivo laura => Hace un rato envió el archivo Laura
        ya envio soporte la respuesta => Ya envío soporte la respuesta
        ya lo envio => Ya lo envío
        se lo envio mañana => Se lo envío mañana
        ahora se lo envio => Ahora se lo envío
        ya envio el mail => Ya envío el mail
        le envio el presupuesto => Le envío el presupuesto
        lo envio el lunes => Lo envío el lunes
        me lo envio ayer el cliente => Me lo envió ayer el cliente
        el cliente ya lo envio => El cliente ya lo envió
        cuando envie el mail te aviso => Cuando envíe el mail te aviso
        cuando envie el cliente los datos avanzamos => Cuando envíe el cliente los datos avanzamos
        cuando te envie el archivo revisalo => Cuando te envíe el archivo revisalo
        cuando me envie los datos lo cargo => Cuando me envíe los datos lo cargo
        cuando amplie el disco reinicio => Cuando amplíe el disco reinicio
        cuando confie en vos te cuento => Cuando confíe en vos te cuento
        cuando envie el form se rompio todo => Cuando envié el form se rompió todo
        cuando te envie el mail no me contestaste => Cuando te envié el mail no me contestaste
        cuando envie el mail ayer me dio error => Cuando envié el mail ayer me dio error
        ayer envie el mail => Ayer envié el mail
        ya envie el mail => Ya envié el mail
        te envie el archivo => Te envié el archivo
        hasta que envie el mail no cierro => Hasta que envíe el mail no cierro
        espero que envie los datos => Espero que envíe los datos
        usamos entrega continua con github actions => Usamos entrega continua con GitHub actions
        hay una perdida de memoria continua en el servicio => Hay una pérdida de memoria continua en el servicio
        usamos despliegue continuo y entrega continua => Usamos despliegue continuo y entrega continua
        la integracion continua falla en el paso de tests => La integración continua falla en el paso de tests
        la mejora continua en el equipo => La mejora continua en el equipo
        la falla continua en produccion => La falla continúa en producción
        el problema continua => El problema continúa
        el trabajo continua igual => El trabajo continúa igual
        la serie continua el lunes => La serie continúa el lunes
        adjunto el DNI de quien va a retirar el paquete => Adjunto el DNI de quien va a retirar el paquete
        la responsabilidad de quien conduce es indelegable => La responsabilidad de quien conduce es indelegable
        la carta está dirigida a quien va a resolver el caso => La carta está dirigida a quien va a resolver el caso
        pasame el mail de quien hizo el deploy => Pasame el mail de quien hizo el deploy
        avisale a quien va a cubrir la guardia => Avisale a quien va a cubrir la guardia
        se enojó contra quien reveló el secreto => Se enojó contra quien reveló el secreto
        no se de quien es el auto => No sé de quién es el auto
        no tengo idea de quien va a ir => No tengo idea de quién va a ir
        tengo la duda de quien va a pagar => Tengo la duda de quién va a pagar
        preguntale de quien fue la idea => Preguntale de quién fue la idea
        decime a quien va dirigido => Decime a quién va dirigido
        no me acuerdo de quien era el libro => No me acuerdo de quién era el libro
        de quien es esto? => ¿De quién es esto?
        el auto de quien es? => ¿El auto de quién es?
        el por qué de todo esto es un misterio => El por qué de todo esto es un misterio
        el por ciento que me toca es poco => El por ciento que me toca es poco
        el para qué está claro => El para qué está claro
        el cómo es lo difícil => El cómo es lo difícil
        el por mayor sale menos => El por mayor sale menos
        el para llevar es más barato => El para llevar es más barato
        tu por qué no me convence => Tu por qué no me convence
        el por suerte llego bien => Él por suerte llegó bien
        el a veces llega tarde => Él a veces llega tarde
        el no sabe nada => Él no sabe nada
        el no se queja => Él no se queja
        el no se va => Él no se va
        el no se que de la cosa => El no sé que de la cosa
        che estas? => Che ¿estás?
        che venis? => Che ¿venís?
        boludo venis hoy? => Boludo ¿venís hoy?
        dale venis? => Dale ¿venís?
        ok venis? => Ok ¿venís?
        hermano venis? => Hermano ¿venís?
        che como andas? => Che ¿cómo andas?
        che estas ahi? => Che ¿estás ahí?
        ya venis? => ¿Ya venís?
        quien viene? => ¿Quién viene?
        dale, venis? => Dale, ¿venís?
        ella rio => Ella rio
        el abuelo rio => El abuelo rio
        la gente rio => La gente rio
        el rio está crecido => El río está crecido
        vamos al rio => Vamos al río
        ya está sequito => Ya está sequito
        el sequito del rey => El séquito del rey
        la lluvia no va a cesar => La lluvia no va a cesar
        hacer una ecografía de mama => Hacer una ecografía de mama
        la mama izquierda => La mama izquierda
        mi mama viene mañana => Mi mamá viene mañana
        un regalo de mama => Un regalo de mamá
        toco en si bemol => Toco en si bemol
        volvio en si => Volvió en sí
        que de el ok el cliente antes de avanzar => Que de el ok el cliente antes de avanzar
        necesito que de el alta en el sistema => Necesito que de el alta en el sistema
        que de el depende todo => Que de él depende todo
        depende de el => Depende de él
        listo ,gracias => Listo, gracias
        ok ,dale => Ok, dale
        dale ,nos vemos => Dale, nos vemos
        compre pan ,leche y queso => Compré pan, leche y queso
        costo 1 ,5 => Costo 1 ,5
        nose la puedo pasar => No se la puedo pasar
        nose lo que quiere => No sé lo que quiere
        nose las llaves => No sé las llaves
        el a domicilio sale mas caro => El a domicilio sale más caro
        el por hora no me sirve => El por hora no me sirve
        el en cuotas sale mas => El en cuotas sale más
        me gusta lo de scon y ya => Me gusta lo de scon y ya
        centra el título y achica el margen => Centra el título y achica el margen
        decile a el que venga => Decile a él que venga
        le dije a el que no => Le dije a él que no
        decile a el para que venga => Decile a él para que venga
        la fabrica al lado => La fábrica al lado
        la fabrica ya cerro => La fábrica ya cerró
        hoy la fabrica ya abrio => Hoy la fábrica ya abrió
        la valida es esta => La válida es esta
        el como lo hizo es un misterio => El cómo lo hizo es un misterio
        no puedes juzgar a un artista como el por haber ojeado unas páginas => No puedes juzgar a un artista como él por haber ojeado unas páginas
        se dirigia hacia el en lugar de alejarse => Se dirigía hacia él en lugar de alejarse
        quiero saber con quien esta hablando => Quiero saber con quién está hablando
        cuando gane, ganaré de verdad => Cuando gane, ganaré de verdad
        y asino dejar los libros => Y así no dejar los libros
        esta es la fabrica? => ¿Esta es la fábrica?
        quiero que la fabrica este protegida => Quiero que la fábrica esté protegida
        cuando llegue a veinte, te daré un puñetazo => Cuando llegue a veinte, te daré un puñetazo
        le importaria si envio a mi doctor? => ¿Le importaría si envío a mi doctor?
        me tuvi eron esperando => Me tuvieron esperando
        mi vieja se olvido a quien invito => Mi vieja se olvidó a quien invito
        y el vacio está ganando terreno de nuevo => Y el vacío está ganando terreno de nuevo
        yo decido con quien va mi esposa => Yo decido con quién va mi esposa
        estaba comiendo cuando sono el telefono => Estaba comiendo cuando sonó el teléfono
        un gran rio atraviesa la ciudad => Un gran río atraviesa la ciudad
        vi un bote rio arriba del puente => Vi un bote río arriba del puente
        la gente me llama nuno => La gente me llama nuno
        en el espacio vacio está todo el futuro => En el espacio vacío está todo el futuro
        la practica en si misma es diferente => La práctica en sí misma es diferente
        la practica siempre vale la pena => La práctica siempre vale la pena
        la fabrica en nueva guinea cerro => La fábrica en Nueva Guinea cerro
        asi que creeme que se de lo que hablo => Así que creeme que sé de lo que hablo
        con esa portera insoportable y avida de amor => Con esa portera insoportable y ávida de amor
        quiero s alir con vida => Quiero salir con vida
        nadie me va a decir con quien puedo trabajar => Nadie me va a decir con quién puedo trabajar
        espero que se de cuenta => Espero que se dé cuenta
        antes de que se de vuelta => Antes de que se dé vuelta
        lo que se de eso es poco => Lo que sé de eso es poco
        quiero que se de => Quiero que se dé
        decile que se de prisa => Decile que se dé prisa
        si me envio una invitacion tengo que ir => Si me envió una invitación tengo que ir
        aquella vez que vacio la heladera entera => Aquella vez que vació la heladera entera
        cada vez que vacio el tacho se rompe => Cada vez que vacío el tacho se rompe
        si te envio la factura me la firmas? => Si te envío la factura ¿me la firmas?
        antes de que na ciera mi hija => Antes de que naciera mi hija
        misa migos vienen el sabado => Mis amigos vienen el sábado
        yan o voy mas => Ya no voy más
        ell ase puso mal => Ella se puso mal
        no tengo tiempop ara eso => No tengo tiempo para eso
        estoy motivadop ara seguir => Estoy motivado para seguir
        sale el tren del aboratorio => Sale el tren del laboratorio
        i run a messenger service => I run a messenger service
        lo savés vos => Lo savés vos
        no sentro ahora => No centro ahora
        la scuentas de este mes => Las cuentas de este mes
        el pedido nose genero => El pedido no se generó
        cuando envio soporte el mail nadie lo vio => Cuando envió soporte el mail nadie lo vio
        hola juan estas? => Hola Juan ¿estás?
        che juan estas? => Che Juan ¿estás?
        che juan venis? => Che Juan ¿venís?
        hola estas son las fotos => Hola estas son las fotos
        pasame el cuil o el dni => Pasame el cuil o el dni
        el celu las tiene guardadas => El celu las tiene guardadas
        ayer el termino temprano => Ayer él terminó temprano
        pero el termino pidiendo perdon => Pero él terminó pidiendo perdón
        el termino a las cinco => Él terminó a las cinco
        el termino muy cansado => Él terminó muy cansado
        el termino de comer => Él terminó de comer
        el termino por aceptar => Él terminó por aceptar
        el termino de la garantia vence hoy => El término de la garantía vence hoy
        el termino medio no existe => El término medio no existe
        el termino tecnico es otro => El término técnico es otro
        si ya envie todo que mas queres => Si ya envié todo que más querés
        si ya envie el pago => Si ya envié el pago
        si no envie nada => Si no envié nada
        si ya lo envie => Si ya lo envié
        si ya confie en vos una vez => Si ya confié en vos una vez
        si ayer envie todo => Si ayer envié todo
        recien envie el archivo => Recién envié el archivo
        recien envie la factura => Recién envié la factura
        recien envie todo => Recién envié todo
        ni bien envie el mensaje me arrepenti => Ni bien envié el mensaje me arrepentí
        ni bien envie eso me llamaron => Ni bien envié eso me llamaron
        ni bien envie el mail te aviso => Ni bien envíe el mail te aviso
        cuando envie el mail anoche me reboto => Cuando envié el mail anoche me rebotó
        cuando envie el mail ayer se colgo todo => Cuando envié el mail ayer se colgó todo
        cuando lo envie avisame => Cuando lo envíe avisame
        ayer no evaluo nada => Ayer no evaluó nada
        anoche no confio en mi => Anoche no confió en mí
        no confio en el => No confío en él
        el calculo mal el total => Él calculó mal el total
        el envio los datos mal => Él envió los datos mal
        el envio todo ayer => Él envió todo ayer
        el envio las fotos ayer => Él envió las fotos ayer
        el envio llega el lunes => El envío llega el lunes
        el envio a la casa sale caro => El envío a la casa sale caro
        el deposito la plata ayer => Él depositó la plata ayer
        el deposito no entro => El depósito no entró
        es un apavada => Es una pavada
        por un apavada => Por una pavada
        un apicada => Una picada
        dame un amano con esto => Dame una mano con esto
        necesito un amano => Necesito una mano
        mandame un amail => Mandame un amail
        mandame un amensaje => Mandame un mensaje
        haceme un afavor => Haceme un favor
        es un acosa rara => Es una cosa rara
        vi un aguila => Vi un águila
        es un alma buena => Es un alma buena
        vino un amigo => Vino un amigo
        hay un arbol => Hay un árbol
        par ami que no => Para mí que no
        es par ami => Es para mí
        par aella => Para ella
        es par aellos => Es para ellos
        par aesto => Para esto
        par ael lunes => Para el lunes
        un par de amigos => Un par de amigos
        y ase fue => Ya se fue
        y ase termino => Ya se terminó
        y ase lo mande => Ya se lo mandé
        y ase calor => Y hace calor
        y ase mucho que no voy => Y hace mucho que no voy
        y ase dos dias que espero => Y hace dos días que espero
        y ano viene => Ya no viene
        y ano se puede => Ya no se puede
        y ano quiero => Ya no quiero
        y ano me acuerdo => Ya no me acuerdo
        dia mes y ano => Día mes y año
        poneme dia mes y ano de la compra => Poneme día mes y año de la compra
        man ana te confirmo => Mañana te confirmo
        hasta man ana => Hasta mañana
        nos vemos man ana => Nos vemos mañana
        tene mos que ir => Tenemos que ir
        subi mos el lunes => Subimos el lunes
        mandale saludos a mari ano => Mandale saludos a Mariano
        lo vi con mari ano => Lo vi con Mariano
        a sique venis => Así que venís
        a sique no => Así que no
        a sique ya sabes => Así que ya sabes
        Se apersona el doctor munido de poder suficiente. => Se apersona el doctor munido de poder suficiente.
        Comparece y se apersona. => Comparece y se apersona.
        Se anoticia a las partes. => Se anoticia a las partes.
        Debe presentarse munido del comprobante. => Debe presentarse munido del comprobante.
        Concurrir munidos de documento. => Concurrir munidos de documento.
        Se libre mandamiento de embargo. => Se libre mandamiento de embargo.
        Se libre oficio al banco. => Se libre oficio al banco.
        se libre y feliz => Sé libre y feliz
        Agregar 2 cditas. de azúcar. => Agregar 2 cditas. de azúcar.
        1 cdita. de polvo de hornear => 1 cdita. de polvo de hornear
        una cdita de vainilla => Una cdita de vainilla
        El Pte. de la Nación firmó el decreto. => El Pte. de la Nación firmó el decreto.
        El Gte. de ventas viajó. => El Gte. de ventas viajó.
        El Cnel. de la zona llegó. => El Cnel. de la zona llegó.
        3 cdas. soperas => 3 cdas. soperas
        200 grs. de harina => 200 grs. de harina
        2 kgs. de papa => 2 kgs. de papa
        el expte. de referencia => El expte. de referencia
        la soc. de fomento => La soc. de fomento
        ver fig. de abajo => Ver fig. de abajo
        500 cc. de agua => 500 cc. de agua
        1 comp. por día => 1 comp. por día
        ahy que lindo => ahy que lindo
        ahy dios mio => ahy Dios mío
        ahy no => ahy no
        ahy que ir => Hay que ir
        ahy que hacerlo hoy => Hay que hacerlo hoy
        no ahy nada => No hay nada
        no ahy => No hay
        ahy mucha gente => Hay mucha gente
        ahy un problema => Hay un problema
        si ahy lugar vamos => Si hay lugar vamos
        que ahy de comer? => ¿Qué hay de comer?
        feliz cumple cunado => Feliz cumple cuñado
        gracias cunado => Gracias cuñado
        cunado venis te aviso => Cuando venís te aviso
        avisame cunado llegues => Avisame cuando llegues
        mi cunado vino => Mi cuñado vino
        hoye voy => Hoye voy
        hoye no puedo => Hoye no puedo
        la pedia dijo que esta bien => La pedia dijo que está bien
        llame al pedia => Llame al pedia
        siempre me pedia plata => Siempre me pedía plata
        el pedia dijo que es virosis => El pedia dijo que es virosis
        un cafe expres => Un café exprés
        la pass word del sa => La password del sa
        el key word no esta => El keyword no está
        el produc owner => El produc owner
        abri el word => Abrí el word
        tenes acceso al server => Tenés acceso al server
        cuando envie el mail se colgo todo => Cuando envié el mail se colgó todo
        cuando envie el form se rompio la pagina => Cuando envié el form se rompió la página
        cuando envie el mail le aviso a juan => Cuando envíe el mail le aviso a Juan
        apenas envie el informe me voy => Apenas envíe el informe me voy
        to do list => To do list
        el log in no anda => El log in no anda
        fijate el check in => Fijate el check in
        el back up quedo listo => El back up quedó listo
        en fermo estoy => Enfermo estoy
        me jor manana => Mejor mañana
        con migo no cuentes => Conmigo no cuentes
        que no se ria => Que no se ría
        un agila en la ruta => Un agila en la ruta
        un abuena idea => Una buena idea
        un acasa grande => Una casa grande
        es un acuerdo de palabra => Es un acuerdo de palabra
        hay un aplicacion nueva => Hay un aplicación nueva
        un abrazo => Un abrazo
        un aviso => Un aviso
        un acer nuevo => Un acer nuevo
        un par atras => Un par atrás
        par alos chicos => Para los chicos
        par atodos => Para todos
        ay que suerte => Ay qué suerte
        ay que verlo => Hay que verlo
        ay que ir => Hay que ir
        no ay nadie => No hay nadie
        ay un olor raro => Hay un olor raro
        ay no se => Ay no sé
        ay me duele => Ay me duele
        ay dios => Ay Dios
        ahy te mando => Ahí te mando
        ahy voy => Ahí voy
        por ahy anda => Por ahí anda
        ahy esta => Ahí está
        el pago los sueldos ayer => Él pagó los sueldos ayer
        el medico la vio => El médico la vio
        el banco los llamo => El banco los llamo
        el envio el lunes => El envío el lunes
        el numero la semana pasada era otro => El número la semana pasada era otro
        el termino => El término
        el termino en cana => El término en cana
        y ase falta plata => Y hace falta plata
        y ase frio => Y hace frío
        y ase cuenta que no sabe => Y hace cuenta que no sabe
        y ase que no venis => Ya sé que no venís
        Llegó en el año 2020 y ese año nació Ana. => Llegó en el año 2020 y ese año nació Ana.
        saludos a Mari ano => Saludos a Mariano
        feliz ano nuevo => Feliz año nuevo
        Feliz ano nuevo => Feliz año nuevo
        se libre => Sé libre
        me voy a la ofi. despues hablamos => Me voy a la ofi. Después hablamos
        lo mande en pdf. despues te llamo => Lo mandé en pdf. Después te llamo
        pasame el excel. gracias => Pasame el excel. Gracias
        son 200 grs. despues vemos => Son 200 grs. después vemos
        el celeste me gusta, el bordó no => El celeste me gusta, el bordó no
        el capó del auto no cierra => El capó del auto no cierra
        ay muchas gracias => Ay muchas gracias
        el solo la llama cuando necesita algo => Él solo la llama cuando necesita algo
        el medico la llama manana => El médico la llama mañana
        el segundo la rompio => El segundo la rompió
        el termino la escuela en marzo => Él terminó la escuela en marzo
        un acosta me atendio => Un Acosta me atendió
        el acces de juan no anda => El acceso de Juan no anda
        no tengo acces al server => No tengo acceso al server
        el acces token vencio => El access token venció
        me tira acces denied => Me tira access denied
        los acces logs del iis => Los access logs del iis
        la base en acces => La base en Access
        no tengo acces => No tengo acceso
        sucess false => success false
        el sucess del request => El success del request
        el progres bar no avanza => El progress bar no avanza
        los progres del barrio => Los progres del barrio
        es un abanda => Es una banda
        es un abanda de gente => Es una banda de gente
        un agata azul => Un agata azul
        el titulo la nota => El titulo la nota
        el valido la compra => El valido la compra
        el tecnico la llama manana => El técnico la llama mañana
        mi viejo me enseño a manejar => Mi viejo me enseñó a manejar
        quien diseño la pagina => Quien diseñó la página
        te extrañe un monton => Te extrañé un montón
        yo le enseñe como se hace => Yo le enseñé cómo se hace
        el diseño quedo barbaro => El diseño quedó bárbaro
        me senti acompañada => Me sentí acompañada
        la señoria no vino => La señoría no vino
        nos acompaño hasta la esquina => Nos acompañó hasta la esquina
        mandamelo por mail => Mandámelo por mail
        decirselo a el no es facil => Decírselo a él no es fácil
        sigame por aca => Sígame por acá
        subelo al drive => Súbelo al drive
        pasamelo cuando puedas => Pasámelo cuando puedas
        no te aburras y aburrete despues => No te aburras y abúrrete después
        rallalo bien fino => Rallalo bien fino
        damelos a mi => Dámelos a mí
        quiero mostrartelo mañana => Quiero mostrártelo mañana
        la hoteleria crecio mucho => La hotelería creció mucho
        fue un mensaje criptico => Fue un mensaje críptico
        le compre unas pelotitas => Le compré unas pelotitas
        revisa la encriptacion de la base => Revisa la encriptación de la base
        la bicicleteria cierra a las ocho => La bicicletería cierra a las ocho
        hay mucho transito => Hay mucho tránsito
        me loguee y no anda => Me logueé y no anda
        el jefe tercerizo el soporte => El jefe tercerizó el soporte
        la empresa digitalizo todo => La empresa digitalizó todo
        viajo a hungria en marzo => Viajo a Hungría en marzo
        me voy a cancun con mi novia => Me voy a Cancún con mi novia
        el tren a moron no anda => El tren a Morón no anda
        hable con david por el tema => Hablé con David por el tema
        ivan no vino hoy => Iván no vino hoy
        le escribi a romero ayer => Le escribí a Romero ayer
        vivo en villa crespo => Vivo en Villa Crespo
        cruzamos el rio de la plata => Cruzamos el Río de la Plata
        hable con franco recien => Hablé con Franco recién
        estoy de franco el lunes => Estoy de franco el lunes
        vivo en la plata => Vivo en La Plata
        la plata no alcanza => La plata no alcanza
        juega boca hoy? => ¿Juega Boca hoy?
        hoy juega boca => Hoy juega Boca
        esta en la boca de todos => Está en la boca de todos
        vivo en la falda de la montaña => Vivo en la falda de la montaña
        voy a la plata mañana => Voy a La Plata mañana
        el gales es un idioma dificil => El galés es un idioma difícil
        juega contra gales el sabado => Juega contra Gales el sábado
        la casa rosada queda en capital => La Casa Rosada queda en capital
        una casa rosada y grande => Una casa rosada y grande
        en lo de flor a las nueve => En lo de Flor a las nueve
        paso por lo de vale => Paso por lo de Vale
        avisale a caro que ya sali => Avisale a Caro que ya salí
        mi tia rosa viene el domingo => Mi tía Rosa viene el domingo
        la doctora gallardo atiende hoy => La doctora Gallardo atiende hoy
        le compre flores a mi vieja => Le compré flores a mi vieja
        me gusta el dulce de leche => Me gusta el dulce de leche
        la flor se seco => La flor se secó
        estamos sin luz desde ayer => Estamos sin luz desde ayer
        mi amiga vale mucho para mi => Mi amiga vale mucho para mí
        el sol pega fuerte => El sol pega fuerte
        le agregue sabor a rosa => Le agregué sabor a rosa
        tomo mate con mi viejo => Tomo mate con mi viejo
        la terminal de retiro es un caos => La terminal de Retiro es un caos
        tengo un transtorno de sueño => Tengo un trastorno de sueño
        hay mucha humidad hoy => Hay mucha humedad hoy
        vamonos ya que es tarde => Vámonos ya que es tarde
        vi un ñandu en la ruta => Vi un ñandú en la ruta
        los chofers estan de paro => Los choferes están de paro
        la brecha cambiaria subio => La brecha cambiaria subió
        yo cambiaria el turno => Yo cambiaría el turno
        probablemente te mate la ansiedad => Probablemente te mate la ansiedad
        vos no eras asi => Vos no eras así
        el cairo es enorme => El Cairo es enorme
        trabajo con maria laura => Trabajo con María Laura
        se fue a sudafrica => Se fue a Sudáfrica
        me instale el whatsapp nuevo => Me instalé el whatsapp nuevo
        abri el excel de ayer => Abrí el excel de ayer
        la afip me mando una carta => La AFIP me mandó una carta
        subi el archivo a github => Subí el archivo a GitHub
        me compre un samsung => Me compré un Samsung
        fui al coto a comprar => Fui al coto a comprar
        el gerente de coto llamo => El gerente de Coto llamó
        lo publique en linkedin => Lo publiqué en LinkedIn
        la torre de pisa esta torcida => La torre de Pisa está torcida
        las empanadas de jamon y queso => Las empanadas de jamón y queso
        la palta esta barata => La palta está barata
        voy a mar del plata en enero => Voy a Mar del Plata en enero
        nos vemos en san telmo => Nos vemos en San Telmo
        el partido de river es a las cinco => El partido de River es a las cinco
        soy de racing => Soy de Racing
        la seleccion juega en el monumental => La selección juega en el monumental
        mi hijo va al jardin => Mi hijo va al jardín
        esta nublado en cordoba => Está nublado en Córdoba
        el vuelo a rio de janeiro salio => El vuelo a Río de Janeiro salió
        vive en estados unidos => Vive en Estados Unidos
        estudio ingles y frances => Estudio inglés y francés
        la virgen de lujan => La virgen de Luján
        el mundial de catar fue hermoso => El mundial de Catar fue hermoso
        fuimos a catar vinos => Fuimos a catar vinos
        que dios te bendiga => Que Dios te bendiga
        feliz navidad para todos => Feliz Navidad para todos
        el dia de la madre es en octubre => El día de la madre es en octubre
        me junto con sofi y caro => Me junto con Sofi y caro
        decile a nacho que venga => Decile a Nacho que venga
        la reunion es con acosta => La reunión es con Acosta
        el pase es para gonzalez => El pase es para González
        le pregunte a tomas por el informe => Le pregunté a Tomás por el informe
        tomas mate conmigo? => ¿Tomas mate conmigo?
        los pibes toman cerveza => Los pibes toman cerveza
        el pincha empato => El pincha empató
        hablale a seba => Hablale a Seba
        la colo no contesta => La colo no contesta
        che juan pasame eso => Che Juan pasame eso
        nos ayudo mucho => Nos ayudó mucho
        nos mando el mail => Nos mandó el mail
        nos acompaño el jefe => Nos acompañó el jefe
        se baño y salio => Se bañó y salió
        se soño con eso => Se soñó con eso
        disparo el cañon => Disparo el cañón
        le duele el riñon => Le duele el riñón
        la politica cambiaria del gobierno => La política cambiaria del gobierno
        tu idea cambiaria todo => Tu idea cambiaría todo
        me cambiaria de trabajo => Me cambiaría de trabajo
        vos erais buenos => Vos erais buenos
        un requete lindo dia => Un requete lindo día
        tu idea de agregar queso => Tu idea de agregar queso
        el celular vibro toda la noche => El celular vibró toda la noche
        ayer cacheo el resultado => Ayer cacheó el resultado
        nuestro profesor lucia cansado => Nuestro profesor lucía cansado
        mi hermana mayor => Mi hermana mayor
        se lo di a su amiga => Se lo di a su amiga
        una nena blanca => Una nena blanca
        le puse luna a mi perra => Le puse luna a mi perra
        la nieta de laura => La nieta de Laura
        vivo en la paz => Vivo en La Paz
        estoy en la paz del campo => Estoy en la paz del campo
        voy a lo de mora => Voy a lo de Mora
        mi hermano franco => Mi hermano Franco
        diego romero => Diego Romero
        la profe clara y precisa => La profe clara y precisa
        que juan viera esto => Que Juan viera esto
        le pase la reunion a julio => Le pasé la reunión a julio
        viene de salto uruguay => Viene de Salto Uruguay
        el sol y la luna => El sol y la luna
        que linda flor => Qué linda flor
        tiene la correa suelta => Tiene la correa suelta
        hable con marcos => Hable con Marcos
        un cuadro con marcos de madera => Un cuadro con marcos de madera
        estoy en lo de siempre => Estoy en lo de siempre
        tengo un transtorno => Tengo un trastorno
        requete bien => Requetebién
        hay mucha humidad => Hay mucha humedad
        vamonos ya => Vámonos ya
        vi un nandu => Vi un ñandú
        la brecha cambiaria => La brecha cambiaria
        te cambiaria el turno => Te cambiaría el turno
        probablemente te mate => Probablemente te mate
        aquello fue raro => Aquello fue raro
        la tatara abuela => La tátara abuela
        los chofers => Los choferes
        subi el archi vo => Subí el archivo
        esta en e lauto => Está en el auto
        ya noe sta en la oficina => Ya no está en la oficina
        la profe noe no vino => La profe Noé no vino
        la poli tica del gobierno => La política del gobierno
        hay cam inos cortados => Hay caminos cortados
        pagame en sem anas => Pagame en semanas
        deci melo ahora => Decímelo ahora
        ya lo señe con cien pesos => Ya lo señé con cien pesos
        hable con quintela por eso => Hable con quintela por eso
        trabaja ad honorem => Trabaja ad honorem
        vamanos ya => Vámonos ya
        el tano no vino => El tano no vino
        me hicieron una colonoscopia => Me hicieron una colonoscopia
        """;

    static void T_Motor_nunca_toca()
    {
        Stays("Está en C:\\Proyectos\\opcion y en /home/opcion", "Escribí a mision.especial@ejemplo.com", "Entrá a www.opcion.com.ar o a https://ejemplo.com/opcion", "Abrí informacion.pdf y config.json", "La variable user_opcion y getOpcion", "El SP_Opcion tarda 300ms",
            "La AFIP y el INDEC", "Usá `opcion` tal cual", "git commit --opcion", "select opcion from tabla where numero = 3", "const opcion = 5", "Vence el 23/12/2026 a las 15:30", "Che, #opcion y @martin", "This is the version of the action that we need");
        // Una sola palabra y Enter o Tab puede ser un usuario, un archivo o una celda.
        foreach (var key in "\n\t") foreach (var word in (string[])["opcion", "windows", "nose", "mision.txt", " opcion"]) Equal(word, TheEngine.Value.Fix(word, key, Edge.Start, 0), "palabra sola");
        // Puede ser la mitad de una palabra.
        Equal("cion nueva", TheEngine.Value.Fix("cion nueva", ' ', Edge.Unknown, 0), "la primera, sin saber si está entera");
        Equal("opcion", TheEngine.Value.Fix("opcion", '.', Edge.Boundary, 0), "puede ser opcion.txt");
        foreach (var key in "/\\_-@:=(") Equal("la opcion", TheEngine.Value.Fix("la opcion", key, Edge.Start, 0), $"opcion{key}");
    }

    static void T_Motor_congelado()
    {
        var engine = TheEngine.Value;
        const string text = "la opcion de la mision es como la cancion que esta";
        for (int frozen = 0; frozen <= text.Length; frozen++)
            foreach (var key in " \n.?!")
            {
                var got = engine.Fix(text, key, Edge.Start, frozen);
                Check(got.StartsWith(text[..frozen], StringComparison.Ordinal), $"cambió lo congelado en {frozen} con '{key}': {got}");
                int word = frozen; while (word > 0 && word < text.Length && text[word] != ' ' && text[word - 1] != ' ') word++;   // la palabra partida entera
                if (frozen > 0 && frozen < text.Length) Check(got.StartsWith(text[..word], StringComparison.Ordinal), $"cambió la palabra partida en {frozen} con '{key}': {got}");
            }
        Equal("la opcion", engine.Fix("la opcion", ' ', Edge.Boundary, 9), "todo congelado");
    }

    static void T_Motor_dos_veces_da_lo_mismo()
    {
        var engine = TheEngine.Value;
        using var reader = new StreamReader(typeof(SelfTest).Assembly.GetManifestResourceStream("casos.txt")!);
        foreach (var line in reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r').Split(" => ")[0]))
            foreach (var key in " \n.?!,\t")
                foreach (var edge in Enum.GetValues<Edge>())
                    for (int cut = Math.Min(line.Length, 12); cut <= line.Length; cut += 11)
                    {
                        var once = engine.Fix(line[..cut], key, edge, 0);
                        Equal(once, engine.Fix(once, key, edge, 0), $"'{line[..cut]}' + '{key}' {edge}");
                    }
    }

    // Con un espacio, solo la última y la anterior; con el cierre, nunca antes de la frase.
    static void T_Motor_hasta_donde_llega()
    {
        var engine = TheEngine.Value;
        Equal("la opcion de la misión", engine.Fix("la opcion de la mision", ' ', Edge.Boundary, 0), "con espacio");
        Equal("la opción de la misión", engine.Fix("la opcion de la mision", '\n', Edge.Boundary, 0), "con Enter");
        Equal("la opcion. Otra misión", engine.Fix("la opcion. otra mision", '\n', Edge.Boundary, 0), "la frase anterior queda");
    }

    static void T_Motor_opciones()
    {
        const string text = "hola , el porgrama de windows tiene otra opcion, venis?";
        Becomes(text, "Hola, el programa de Windows tiene otra opción, ¿venís?");
        Becomes(text, "hola, el programa de windows tiene otra opción, ¿venís?", new() { Capitals = false });
        Becomes(text, "Hola, el programa de Windows tiene otra opcion, ¿venis?", new() { Accents = false });
        Becomes(text, "Hola , el programa de Windows tiene otra opción, ¿venís?", new() { Spaces = false });
        Becomes(text, "Hola, el programa de Windows tiene otra opción, venís?", new() { Marks = false });
        Becomes(text, "Hola, el porgrama de Windows tiene otra opción, ¿venís?", new() { Typos = false });
        var off = new Options { Capitals = false, Accents = false, Spaces = false, Marks = false, Typos = false };
        Becomes(text, text, off);
        Becomes("nose, haber si buenos aires  esta", "nose, haber si buenos aires  esta", off);
        // Las palabras de la persona y lo que deshizo se respetan siempre.
        Becomes("la opcion y la mision", "La opcion y la misión", new() { Words = new HashSet<string> { "opcion" } });
        Becomes("la opcion y la mision", "La opcion y la misión", new() { Never = new HashSet<(string, string)> { ("opcion", "opción") } });
        Becomes("uso windows y google", "Uso windows y Google", new() { Never = new HashSet<(string, string)> { ("windows", "Windows") } });
        Becomes("ahora nose nada", "Ahora nose nada", new() { Never = new HashSet<(string, string)> { ("nose", "no sé") } });
    }

    static void T_Motor_no_falla_con_nada()
    {
        var engine = TheEngine.Value;
        var random = new Random(7);
        const string letters = "aeiounsc bvAÑñá  .,;:?!¿¡()\"'`…\n\t1@/\\-_=😀ßж";
        for (int i = 0; i < 20000; i++)
        {
            var text = string.Create(random.Next(60), random, (span, r) => { foreach (ref var c in span) c = letters[r.Next(letters.Length)]; });
            int frozen = random.Next(-2, text.Length + 3);
            var key = letters[random.Next(letters.Length)];
            var got = engine.Fix(text, key, (Edge)random.Next(3), frozen);
            Check(got.StartsWith(text[..Math.Clamp(frozen, 0, text.Length)], StringComparison.Ordinal), $"tocó lo congelado: '{text}' {frozen}");
            Equal(got, engine.Fix(got, key, (Edge)0 , got.Length), "todo congelado");
        }
        foreach (var text in (string[])["", " ", "a", "?", "¿", "...", "\n", new string('a', 5000), new string('s', 39) + "z"]) foreach (var key in " \n.?!\t,") engine.Fix(text, key, Edge.Start, 0);
    }

    // Options puede cambiar desde otro hilo mientras se escribe.
    static async Task T_Motor_cambiar_opciones_mientras_escribe()
    {
        var engine = TheEngine.Value;
        using var stop = new CancellationTokenSource();
        var other = Task.Run(() => { while (!stop.IsCancellationRequested) engine.Options = engine.Options.Accents ? new() { Accents = false } : new(); });
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 5000; i++) Check(engine.Fix("la opcion", ' ', Edge.Boundary, 0) is "la opción" or "la opcion", "mezcló dos ajustes");
        })));
        stop.Cancel();
        await other;
        engine.Options = new();
    }

    static void T_Motor_velocidad()
    {
        long before = GC.GetTotalMemory(true);
        var clock = Stopwatch.StartNew();
        var engine = Engine.Load();
        var load = clock.ElapsedMilliseconds;
        long memory = GC.GetTotalMemory(true) - before;
        const string page = "El equipo termino la migracion y ahora el sistema anda mas rapido, aunque todavia falta revisar los permisos de cada usuario y la configuracion del servidor nuevo que llego ayer a la oficina de la calle principal, porque el tecnico no pudo venir y nadie sabe como se conecta con el resto de los equipos ni donde esta la llave del armario ni quien la tiene desde que se fue el encargado, asi que hay q";
        Check(page.Length >= 400, $"la prueba usa {page.Length} letras");
        var times = new List<double>();
        for (int i = 0; i < 200; i++) engine.Fix(page, " \n?"[i % 3], Edge.Boundary, 0);   // que compile
        long garbage = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 3000; i++)
        {
            var text = page[(i % 90)..];
            long start = Stopwatch.GetTimestamp();
            engine.Fix(text, " \n?. "[i % 5], Edge.Boundary, 0);
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        garbage = (GC.GetAllocatedBytesForCurrentThread() - garbage) / 3000;
        times.Sort();
        var p99 = times[(int)(times.Count * 0.99)];
        var numbers = $"cargar {load} ms, 99 de cada 100 en {p99:0.00} ms, {memory / 1048576} MB, {garbage} bytes de basura por llamada";
        Check(load < 500 && p99 < 2 && memory < 60 << 20 && garbage < 30_000, numbers);
        GC.KeepAlive(engine);
    }
}
