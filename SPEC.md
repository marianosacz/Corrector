# Corrector: diseño

Acá está cómo se arma el programa y por qué. Lo investigado y lo medido está en [INVESTIGACION.md](INVESTIGACION.md).

## Cómo está armado

Un solo programa, `Corrector.exe` (WPF, net11.0-windows, sin paquetes). WinForms solo para el ícono de la bandeja. El código y los nombres van en inglés simple, los comentarios en español.

| Archivo | Qué hace |
|---|---|
| `Engine.cs`, `Lexicon.cs`, `Assets/es.bin`, `datos/`, `Tests/EngineTests.cs` | Español: recibe texto y devuelve cómo tiene que quedar. No conoce Windows. |
| `Typing.cs`, `Tests/TypingTests.cs` | Recuerda lo escrito desde el último corte, decide qué borrar y qué escribir, y deshace. No conoce Windows. |
| `Keys.cs`, `Tests/KeysTests.cs` | Ganchos de teclado y mouse, de tecla a letra, y `SendInput`. |
| `Field.cs`, `Tests/FieldTests.cs` | Qué programa y qué campo hay adelante, y si ahí se corrige o por qué no. |
| `Hub.cs` | Une el teclado, el campo y los ajustes, y arma los textos del estado. |
| `Prueba/` | Prueba en vivo: abre programas, escribe con teclas de verdad y compara. Proyecto aparte. |
| `App.cs`, `App.xaml`, `Tests/SelfTest.cs`, `Corrector.csproj` | Arranque, una sola copia abierta, cierre, registro de errores. |
| `Store.cs`, `Tray.cs`, `SettingsWindow.xaml(.cs)`, `Styles.xaml`, `Assets/*.ico`, `install.ps1` | Ajustes, ícono, pantalla e instalador. |

## La idea central

Todo pasa **adentro del gancho de teclado, en el momento**, sin cola ni segundo hilo:

1. La persona aprieta una tecla que cierra palabra (espacio, coma, ?, Enter…). Windows llama al gancho **antes** de entregarla y espera la respuesta. Mientras espera, ninguna otra tecla física avanza.
2. El gancho pregunta al motor. Si hay algo que corregir, manda ahí mismo los borrados y el texto nuevo con un `SendInput`.
3. El gancho devuelve "que siga" y la tecla original entra sola, **detrás** de lo que mandamos. No se traga ni se repite: por eso no se puede perder un espacio ni salir un Enter de más.

La única tecla de la persona que se traga es el Retroceso que deshace. Las que manda otro programa mientras `SendInput` trabaja se guardan y salen enteras apenas termina.

De ahí salen las reglas:

- El motor contesta en menos de 2 ms. Si el gancho pasa 50 ms tres veces en un minuto, el corrector se aparta solo en ese programa.
- Nada que pueda esperar va en el gancho: ni disco, ni ventanas, ni UI Automation. Eso lo hace `Field` en otro hilo y deja la respuesta lista en un objeto inmutable.
- El programa ignora únicamente sus propias teclas, por la marca en `dwExtraInfo`. Las tildes que manda un script de AutoHotkey son teclas simuladas y cuentan como escritas por la persona.

## Contratos

```csharp
// Qué hay antes de la primera letra que recordamos.
enum Edge { Start,      // el principio del campo, de un mensaje o de un renglón: la primera palabra lleva mayúscula
            Boundary,   // un espacio o un signo, pero no se sabe qué hay antes: se corrige, sin mayúscula ni ¿
            Unknown }   // puede ser la mitad de una palabra: la primera no se toca

// text: lo escrito hasta el cursor, sin la tecla. key: la tecla, ' ' , '.' '?' '!' '\n' (Enter).
// frozen: hasta esa posición la persona ya deshizo algo; no se cambia ni una letra de ahí para atrás.
// Devuelve el texto como tiene que quedar antes de la tecla, o el mismo si no hay nada que corregir.
delegate string Fix(string text, char key, Edge edge, int frozen);
```

**`Engine`**: `static Engine Load()`, `Options Options { get; set; }`, `string Fix(string text, char key, Edge edge, int frozen)`.

- `result` siempre empieza con `text[..frozen]`, y una palabra partida por `frozen` cuenta como intocable.
- Aplicarlo dos veces da lo mismo que una.
- Al cerrar la palabra puede tocar esa palabra y la anterior. Al cerrar la frase (`.` `?` `!` Enter) puede tocar toda la frase. Nunca antes del último cierre de frase.
- Una palabra sola en `Edge.Start` seguida de `\n` vuelve igual: puede ser un usuario, un archivo o una celda.
- `text` llega con 400 letras como mucho, cortado en un espacio.

**`Typing`**: `Typing(Fix fix)`.

```csharp
// Correr el cursor Skip a la izquierda, borrar Back, escribir Insert y volver. Before: lo que tiene que haber antes del cursor, para comprobarlo donde se puede.
readonly record struct Edit(int Skip, int Back, string Insert, string Before);
readonly record struct Reply(bool Swallow, Edit? Edit);           // Swallow solo al deshacer

Reply Char(char c);            // letra, número, signo o espacio que está por entrar
Reply Backspace();
Reply Enter();                 // sin modificadores
void Forget(Edge edge);        // clic, flechas, atajo, pegado, otro campo: lo anterior ya no se conoce
string Text { get; }           // lo que se recuerda
event Action<string, string>? Undone;   // la persona deshizo esta palabra: de, a
```

- Después de `Enter` se empieza de nuevo con `Edge.Start`. Si hay una lista abierta (`@mar`, `@juan mas`, `:son`, `(ema`), Enter elige de ahí: no se corrige y se sigue con `Edge.Boundary`.
- Tab no corrige nunca: elige, completa o cambia de campo (en Gmail acepta lo sugerido en gris).
- Deshacer saltea la tecla que cerró la palabra en vez de escribirla de nuevo: con un espacio nuevo, Word vuelve a cambiarla.
- `Skip` solo se usa si lo que hay en el medio son letras, números, espacios y comas: otro signo puede haber cambiado solo (Word convierte `...` en `…` y `:)` en ☺; Teams, `(email)`; Word y Outlook, `www.algo.com`). Donde las flechas no sirven (`Spot.NoArrows`), nunca. Si no se puede y borrar pasa de 90 letras, esa parte no se corrige: medido en Chrome con 120, una de cada tres no llegaba a tiempo y las otras tardaban más de un segundo en verse rehechas.
- Nunca se borra algo que no sea letra latina, número, espacio o signo común.

**`Field`**: `Spot Now { get; }`, `event Action<Spot>? Changed`, `void Look()` (algo pudo cambiar: clic, Tab, flechas), `void Block(string exe)`.

```csharp
enum Why { On, Paused, Looking, NoField, Filled, Password, Silent, Elevated, Excluded, FullScreen, Address, Code, Slow }
sealed record Spot(nint Window, string Exe, string Name, Why Why, Edge Edge, bool Autocompletes, bool NoArrows) { bool Limited; bool Sheet; bool List; bool Page; }
```

- `Window` es la ventana de adelante cuando se miró. El gancho compara con `GetForegroundWindow()` en cada tecla: si no coincide, no actúa y olvida todo.
- Mientras `Why` no sea `On`, no se corrige **ni se recuerda** nada.
- `Limited`: un cuadro de texto con valor escribible puede tener un máximo de letras, y ningún programa lo dice. Los de varios renglones que no son de una página (`Edit`, `RichEdit`) dicen que son un documento y también cuentan, menos Word y el Bloc de notas.
- `bool Check(Shot, ms)` y `bool Settled(ms)`: las únicas dos esperas del gancho a `Field` (regla 13).
- `Autocompletes` (Excel y, en una página, las planillas y las cajas con lista, `ComboBox`): antes de borrar hay que escribir una letra y borrarla, para soltar lo que el programa completó solo (`ŧ`: tiene que ser una letra, porque con un signo Excel da la palabra por cerrada y la corrige con su propia lista antes de que lleguen los borrados, y ninguna palabra sigue con esa); y Enter no corrige, porque sacaría eso. En Excel sí, y también Tab: si se ven en la celda todas las letras escritas y nada después del cursor, no completó nada ni hay algo que el Supr pueda borrar (`Shot.Whole`, `Shot.Alone`). Al final va Supr: lo corregido puede hacer que complete otra cosa, y nadie llegaría a verla.
- `List` (`Autocompletes` y `Limited`: casi todas las cajas con lista de una página, como el buscador de Google): no se corrige nada. Si está llena, esa letra de más no entra y su Retroceso borra una de verdad.
- `NoArrows` (Excel y todas las páginas): las flechas no sirven, así que no se usa `Skip`. En Excel salen de la celda. En una página no siempre mueven el cursor, y el cambio caía en otro lugar. Medido con editores de verdad: Firefox se frena una vez en cada renglón partido, y CKEditor (el de Teams) en Chrome borra antes de enterarse de que el cursor se movió.
- `Sheet` (Excel, Google Sheets, Excel en la web): hay celdas. Una que ya tenía algo no se corrige, y una fórmula tampoco. Tampoco un campo que no se vio empezar vacío, como la barra de fórmulas (la de Google Sheets se reconoce por la clase `cell-input`), ni un renglón de una fórmula larga. Límite: en una planilla web, si la primera letra llega a unos 60 ms o menos del Tab o la flecha y la página contesta lento, esa celda puede quedar sin corregir.

**`Keyboard`** (`Keys.cs`): `Keyboard(Typing typing, Field field, Func<bool> paused)`, `Start()`, `Dispose()`, `event Action<string>? Braked` (exe donde se apartó), `event Action? Died` (se va a terminar), `event Action? PauseKey` (el atajo).

## Reglas del gancho

1. Hilo propio con bucle de mensajes y prioridad alta. El de mouse, en **otro** hilo: cuenta clics y ruedas para saber que hay que olvidar, y atiende el atajo de pausa, Windows + Mayús + O (la C, la T y otras diez ya las usa Windows 11). El de la pantalla no sirve para eso: puede quedar 20 segundos esperando a un Explorador colgado.
2. Tecla a letra con `ToUnicodeEx`, la distribución del programa de adelante y el bit que no altera el estado del teclado. `VK_PACKET` trae la letra en `scanCode`. Las teclas muertas de otras distribuciones se componen a mano (´ + a = á).
3. AltGr en teclados latinos es Ctrl + Alt: si la combinación da una letra, es una letra y no un atajo.
4. Tildes por AutoHotkey (un script que las pone con AltDerecho + vocal): la persona aprieta AltDerecho + a, AutoHotkey se traga la `a` y manda `á` como `VK_PACKET`, a veces rodeada de Alt y Ctrl simulados. Según quién arrancó antes, el gancho puede ver o no la `a` física. Alt + letra no olvida enseguida: si lo próximo es un `VK_PACKET`, era una tilde.
5. Ctrl, Alt o Win con otra tecla es un atajo: olvidar. Ctrl + Retroceso borra una palabra: olvidar con `Edge.Boundary`. Tab, Esc, F2, flechas, Inicio, Fin, RePág, AvPág: olvidar con `Edge.Unknown` y `field.Look()`. Insert puede hacer que se escriba encima de lo que sigue: hasta que se apriete otra vez, en esa ventana no se corrige.
6. Con Ctrl, Alt o Win apretados no se manda nada. Con Shift apretado (?, !, :, comillas), el mismo `SendInput` lo suelta al principio y lo repone al final: como la tecla física está frenada, no puede quedar trabado.
7. Shift + Enter es un renglón nuevo: entra como `Char('\n')` y no cierra el mensaje. En una planilla confirma y sube una celda, igual que Enter.
8. Ganchos perdidos: si `GetLastInputInfo` dice que hubo actividad y los ganchos no vieron nada en 2 segundos, se reinstalan. También al desbloquear la sesión y al volver de suspender. Si con una tecla el puntero está en otro lugar y el gancho del mouse no vio nada, pudo haber un clic: olvidar. La actividad sola no alcanza, porque las teclas que se queda un script de AutoHotkey tampoco se ven.
9. Un hilo vigila que el gancho no quede adentro más de 300 ms. Si pasa, lo desengancha desde afuera y lo vuelve a poner cuando el hilo responde; si se repite antes de diez minutos, se aparta de ese programa y avisa por `Braked`. Si no puede desenganchar, o a los 5 segundos sigue colgado, termina el programa: Windows saca los ganchos solo y el teclado sigue.
10. Mandar cuesta unos 0,17 ms por tecla (medido en la computadora de prueba, con AutoHotkey abierto), y si no llega a tiempo Windows entrega la original en el medio. Si hay que ir más de 20 letras hacia atrás, con flechas o borrando, se va de a cinco y midiendo: si al paso de la más rápida de las dos últimas tandas no se termina a los 130 ms de la tecla, se vuelve (escribiendo otra vez lo que se borró) y no se corrige. Una demora suelta no alcanza para volver. Lo que se tarda en mandar no cuenta para apartarse.
11. Bloc de notas nuevo (el control con el cursor es `RichEditD2DPT`): saca varias teclas juntas de su cola, y la letra y el Shift los toma de la última; una tanda sale "aaaaaaaa?". Ahí no se mandan teclas: el mismo cambio se pide con `EM_SETSEL` y `EM_REPLACESEL`, después de comprobar con `EM_GETSEL` y `EM_GETLINE` que antes del cursor está `Edit.Before` y que el cursor está quieto. Si en 30 ms no coincide o no contesta, no se corrige y se olvida. En el resto del Bloc de notas (la caja Buscar) tampoco se mandan teclas.
12. Word, Outlook, Excel, el Bloc de notas y algunas páginas cambian palabras solos, y hay campos que no aceptan más letras. Después de cada palabra, el gancho saca una foto de lo que recuerda (`Typing.Shoot`) y se la da al hilo del campo (`Field.See`), que lee lo que hay antes del cursor y anota desde dónde coincide (`Shot.From`). Mira seis veces, hasta pasado un segundo, porque una página puede cambiar la palabra un rato después. Donde no puede haber un máximo, la palabra que se está cerrando se puede corregir siempre; lo de antes, solo desde donde se ve igual. En una página y en Excel, en el momento de tocarlo: que se haya visto antes no alcanza, porque Gmail, por ejemplo, corrige una palabra bastante después de escrita (`Typing.There`, `Shot.Old`). En los demás programas alcanza con lo ya visto: Word cambia la palabra en el momento del espacio, y mirando de nuevo con Word ocupado se perdían el ¿ y el deshacer. Si el programa partió una palabra en dos (`nose` por `no sé`), esa y lo de antes no se tocan. Si ni la última palabra está, no se corrige nada, y mirar de nuevo no lo olvida. Límite: lo que la página cambia sola en los últimos 150 ms puede no verse todavía, y ahí no se puede saber. Lo leído no se guarda ni se anota.
    - **Campo lleno** (`Spot.Limited`): se mira con cada letra (`Shot.Open`, y las primeras 16 en `Shot.Next`), y para corregir o deshacer lo que sea tienen que estar a la vista la última palabra cerrada y todas las letras de la que sigue (`Shot.Known`). Lo de más atrás tiene que ser igual, salvo desde donde la página puso algo suyo: los cuadros como los de WhatsApp Web y Teams también cuentan como `Limited` (`role="textbox"`), y ahí la página cambia `:)` por una carita. Si corta otra cosa puede ser una mirada atrasada (con `mas mas mas`, la segunda parece la tercera, que no entró), y no se corrige. Un Retroceso sobre algo que nunca se vio entrar (`Shot.Entered`) espera como una corrección y, si no llega, olvida: no se sabe qué borró. Límites: un campo lleno justo hasta la última letra puede quedar cortado si la corrección agrega una; si después de un Enter se repite la última palabra de antes en un cuadro que ya está lleno, puede corregirse esa; y un editor web sin `ValuePattern` que limite las letras por su cuenta no se mira con cada letra.
    - **Comienzo** (`Shot.Starts`): al borrar de más, al borrar un mensaje de más de 400 letras o al escribir encima de todo, el recuerdo queda vacío sin saber qué hay antes (`Edge.Unknown`). Si se ve que en el campo no hay nada antes de lo recordado, y también una letra de después, pasa a `Edge.Start`: la primera palabra se corrige al cerrar la segunda. `Field` pide por lo menos 25 letras más que las que compara (`Shot.Extra`); si lo que lee llega a ese tope, pudo cortarse y no dice nada: pasa con una risa larga. Se decide con una mirada de ese momento, porque una atrasada confunde `mas mas` con `mas mas mas`. Sin cursor, que a Firefox le pasa recién abierto, no se da por visto nada. Límites: con la página muy atrasada y la misma palabra repetida puede sobrar una mayúscula; y un editor web sin `role` no tiene valor, y el texto antes del cursor trae también lo que la página muestra antes, así que ahí la primera palabra queda sin mayúscula y sin ¿. Leer solo lo de adentro del editor lo arreglaba, pero si la página cambiaba sola esa palabra (`finde` por `fin de semana`) la mayúscula caía en el medio.
    - **Firefox** pega los renglones de un editor web sin nada en el medio (`Hola Juan` + Enter + `mas` se lee `Hola Juanmas`); un `textarea` no. Ahí lo que se recuerda desde el principio de un renglón se compara solo con ese renglón, desde donde Firefox dice que empieza (`Field.Glued`). Si ese renglón es más largo que lo que se compara, o si con `role` coincide solo en parte (para Firefox empieza después de una carita con un bloque adentro), se sigue como en los demás. Sin eso, `hacer` cambiado por la página no se distingue de una h del renglón de arriba y `acer`, y quedaba `h¿acer`. Límite: si Firefox no dice dónde está el cursor, la primera palabra de un renglón que no es el primero no se corrige después de cerrada.
    - **Carita que es una imagen** (Teams): en Chrome el valor no dice qué hay en ese lugar, y el texto antes del cursor la pone en un renglón aparte. Con una corrección esperando se mira ese texto, sin esos renglones (`Field.Inline`).
    - **Comillas que se inclinan solas** (CKEditor y tiptap con sus reglas): ahí el primer Retroceso después de un cambio automático lo deshace en vez de borrar, y corregir dejaba una letra de más. En una página, con una comilla recién escrita solo se borra si se la vio en pantalla tal cual, con todo lo de antes igual (`Shot.Exact`, `Typing.Curled`), y si en ese campo todavía no hubo un Retroceso justo después de una comilla, tampoco con Ctrl (`Typing.Straightens`: con la página atrasada, la que se ve puede ser la que ese Retroceso enderezó). Si no, la palabra se corrige cuando se cierra la siguiente.
    - **Página que completa sola la palabra** sin decir que es una caja con lista: lo que agregó queda seleccionado, y el primer Retroceso borra eso. El texto antes del cursor se compara contando lo seleccionado, así no coincide y no se corrige (`Field.Before(picked)`). Límite: en un editor sin `role="textbox"` no se mira con cada letra, y si completa justo la palabra que se está cerrando la corrección puede dejar una letra de más.
    - **Deshacer:** en una página y en Excel, el Retroceso también mira en el momento. Si el campo deja ver lo que tiene (`Shot.Shown`) y en 60 ms no coincide, no deshace y borra una letra, como siempre. Con el Retroceso mantenido no se espera en cada palabra: vale lo último que se vio.
    - **Negrita en CKEditor** (Teams) **y Quill** (Slack) (`Field.Forgets`): olvidan el formato si el renglón queda vacío. Si el renglón empieza en negrita, cursiva o subrayado (`Shot.Styled`, se pregunta antes de comparar y solo ahí), la primera letra no se borra: ni mayúscula ni ¿ al principio; el resto se corrige. Límite: Firefox no informa el subrayado, ni el formato la primera vez que se le pregunta.
    - **Mudo:** si el campo contesta pero no muestra lo escrito (Google Docs), no se espera más y se corrige solo la palabra que se está cerrando; donde puede haber un máximo, nada.
    - **Fórmula:** lo que empieza con `=` no se corrige nunca, aunque se borre o pase de 400 letras (`Typing.Formula`). En una planilla es al revés: solo se corrige la celda donde se vio que lo primero que se escribió no es el signo de una fórmula. Así, la rueda, pegar o un Excel lento en el medio de una fórmula no la convierten en texto. La rueda, guardar, copiar y los demás Ctrl + letra, menos V, Y y Z, no cuentan si en la celda todavía no se escribió nada. Si Excel atiende tarde el Enter y la primera letra se escribió antes de saber cuál es la celda nueva, lo que se vio vale para esa.

13. **Esperar a `Field`.** Se puede escribir más rápido de lo que el campo tarda en mostrarlo, y el Enter sale pegado a la última letra. Solo cuando hay una corrección lista, el gancho lo hace mirar ya y espera (`Keyboard.Wait`): en una página y en Excel, si toca algo de antes de la palabra que se cierra, aunque ya se haya visto; en los demás, si eso todavía no se vio; y donde puede haber un máximo, si falta ver alguna letra. Entre todo lo de una tecla espera no más de 60 ms, más los 16 que Windows se puede pasar; si la tecla sigue apretada y se repite sola, 20 (`HeldMs`): llega una cada 33 ms, y muchas esperas que no vencen también se suman. Si no llega, donde puede haber un máximo no se corrige, y donde no, solo la palabra que se está cerrando. Límite: en una página que tarda 60 ms o más en contestar se pierden el ¿, la tilde de una palabra anterior y el deshacer. Espera también cuando el foco avisó en el medio de una palabra y todavía no se sabe de qué campo (`Settled`): casi siempre es el mismo y no hay que olvidar lo escrito. Después de un clic, Tab o una flecha se espera solo en una planilla, para saber qué celda es antes de la primera letra. Si la espera vence, por un cuarto de segundo no se vuelve a esperar: con una tecla mantenida, el teclado se atrasaría cada vez más. Lo que se espera no cuenta para apartarse. Sin una corrección lista, un Retroceso que deshace, que reabre una palabra o que borra algo que no se vio, ni un aviso del foco, una tecla no espera nunca.

## Reglas del campo

- **Prender lo que viene apagado:** la persona prende un grupo en Ajustes o un programa desde el ícono, y esos nombres llegan a `Field` en `Exclusions.Allowed`. Un juego a pantalla completa (`FullScreen`) y un programa que no dice en qué campo está el cursor (`Silent`, como la Terminal de Windows) se prenden igual. En la Terminal de Windows (`TermControl`) y en la consola clásica (`Text Area`), `ssh` y `sudo` piden la clave sin mostrarla: `Field.Limits` las cuenta como los campos con máximo, así que se corrige solo lo que se ve. En la línea de comandos de PowerShell (`PS …> `) no se corrige: la que trae Windows (PSReadLine 2.0) ignora `VK_PACKET`, borraba las letras viejas y no escribía las nuevas. En las demás consolas, un escritorio remoto, una máquina virtual o un juego no hay cómo saberlo: ahí se corrige sin mirar, y lo avisan Ajustes, el texto del estado y un aviso al prenderlas desde el ícono. Adentro de una máquina virtual o de otra PC, además, las letras pueden llegar cambiadas. La barra de direcciones va como un grupo con un nombre que no es un programa (`Field.Bar`). Tres cosas no se prenden: los administradores de contraseñas, un navegador que no contesta y el código adentro de VS Code, Cursor y parecidos (en sus otros cuadros sí se corrige).
- **El ícono dice por qué no:** cada `Why` tiene su texto en `Hub.Describe`. `Filled` es una celda que ya tenía algo. La barra de tareas, Inicio y el buscador de Windows no cambian lo que se muestra: se pasa por ahí para abrir Ajustes y ver qué pasó en el programa de antes. Mientras se escribe en el buscador, donde sí se corrige, se muestra eso, y al salir vuelve lo de antes (`Hub._aside`).
- Se mira al cambiar la ventana de adelante, al cambiar el foco (`EVENT_OBJECT_FOCUS`), y cuando el gancho lo pide.
- Orden: elevado, administradores de contraseñas, pantalla completa, excluido, contraseña, barra de direcciones, editor de código en una página (`monaco`, `cm-content`, `CodeMirror`, `ace_`), si es un campo donde se escribe.
- Solo se corrige con evidencia de que es un campo de texto. Si no, en el Explorador un Retroceso nuestro cambiaría de carpeta y en Gmail una letra archivaría un correo.
- Un campo donde se escribe sin `ValuePattern` (los editores de WhatsApp, Gmail o Teams) se reconoce porque su texto se puede editar: `TextEditPattern` en Chrome y `TextPattern2` en Firefox, sin `readonly` en `AriaProperties`.
- **Contraseña a la vista:** con el ojo abierto, muchas páginas la vuelven un campo común. Si la etiqueta o la ayuda dicen contraseña, clave, password, pass, pwd, passphrase, passcode o frase de recuperación, no se corrige; si el campo no contesta cuál es su etiqueta, tampoco. "Clave" cuenta solo en campos de un renglón: en uno de varios es otra cosa ("Puntos clave").
- **El mismo campo pasa a ser contraseña** (ingreso en dos pasos): Chrome no avisa, porque el foco no se mueve. Por eso con la primera letra después de cada corte el gancho pide mirar de nuevo el campo (foto vacía), en las páginas.
- **Abrir, Guardar y Elegir carpeta** corren adentro de cada programa: sus cajas (1148, 1001, 1152 y 41477) se tratan como la barra de direcciones.
- En el Explorador de Windows, una caja de texto es una ruta o el nombre de un archivo: no se corrige.
- La caja Buscar del Bloc de notas nuevo junta letras igual que la hoja, y no hay cómo pedirle el cambio sin teclas: no se corrige.
- Un mensaje mandado con el botón, y no con Enter, sale con la última palabra como se escribió: no hubo tecla que la cerrara. Y una pregunta sin `?` no se toma como pregunta: «donde estas» queda «Donde estás».
- **Excel:** la primera letra abre el editor de la celda (`EXCEL6`) y el foco avisa más de una vez, también por otras ventanas de Excel. Sigue siendo la misma celda si la de antes empezó vacía y nadie apretó ni tocó nada en el medio. En una planilla de una página, Enter puede abrir una celda con lo que ya tenía: si no se había escrito nada, se vuelve a mirar. Que la celda empezó vacía se cree solo si después del último clic, Tab o Enter que la abre se escribió algo en esa ventana.
- Chrome puede contestar primero con la página entera: eso es `Looking`, y se vuelve a preguntar.
- Con el campo identificado se lee, si el programa lo permite, lo que hay justo antes del cursor, para saber `Edge`. En navegadores solo si el campo está vacío.

## Reglas del motor

- Primero lo seguro (pares y pegadas de `datos/listas.mjs`), después palabra por palabra (tilde, tipeo, nombre propio, mayúscula) y el ¿ al final, con las palabras ya corregidas: en "el build fallo te sirve?" hace falta saber que "falló" es un verbo.
- **Tilde:** si la palabra sin tilde no existe o casi no se usa, va directo; si existen las dos ("termino", "término", "terminó"), deciden las palabras de alrededor, y la gramática puede vetar lo elegido (`Clashes`, `Fits`).
- **Errores de tipeo (`Retyped`):** gana la palabra más usada menos lo que cuesta el error, y tiene que sacarle ventaja a la segunda: más ventaja cuanto más corta, porque una de cuatro letras se parece a muchas. Los de oído ("presio") cuestan poco. Lo de antes también cuenta: después de "un" no va un verbo. Los costos salen de medir 20.000 errores al azar en frases de acá.
- **Espacio corrido (`Moved`):** "la scuentas" o "tiempop ara" son la barra apretada una letra antes o después. Se corre si quedan dos palabras comunes y las que había no eran nada, o son muchísimo más raras. Vale más que la corrección de la primera sola, que por eso a veces espera una palabra. No se toca si las dos existen ("y achica") ni si la segunda es un error de oído ("lo savés").
- **"Envío" o "envió":** las que sin tilde no existen y pueden ser presente o pasado ("envio", "envie", "evaluo") esperan al cierre de la frase cuando lo que decide viene después: quién lo hizo, o si lo demás ya pasó ("cuando envié el form se rompió todo").
- **Lo que depende del resto (`Waits`, `Pending`, `Settled`):** "ni bien envie el mail me arrepenti" se decide cuando lo demás ya no cambia: primero "arrepentí", después "envié".
- **Títulos de columna (`Titled`):** "Fecha envio", "Costo flete envio" son "envío": si antes solo hay palabras de título (`Labels`), nadie envió nada.
- **"El" o "él" (`He`):** con lo que se envió, terminó o calculó atrás ("el envio los datos", "el termino temprano") es una persona: "él envió". Con "el envío los lunes" o "el bordó me gusta" no.
- **Nombres (`NameFits`, `Someone`):** los que no son otra cosa van siempre con mayúscula ("hungría", "iván"). Los que también son una palabra ("flor", "la plata", "franco", "salto") llevan en `datos/nombres.txt` una o más señas que dicen cuándo son un nombre: `!` nunca después de un artículo; `~` después de una preposición; `@` y `&` personas ("hablé con Franco", pero "estoy de franco"); `*` personas que además son cosas ("un cuadro con marcos"); `%` solo al saludar; `^` lugares, si alguien vive o va ("vivo en La Plata"). Además, todas las de persona después de un pariente ("mi tía Rosa"), un título ("la doctora Gallardo"), un nombre de pila ("Diego Romero"), "en lo de" y "avisale a". Los de lugar que empiezan con artículo esperan la palabra que sigue: "en la falda de la colina".
- **Siglas y productos:** quedan como se escribieron, salvo unas pocas muy conocidas (PC, AFIP, ANSES, Conicet).
- **Ñ escrita:** quien tiene la ñ a mano igual puede haberse comido la tilde: "enseño" puede ser "enseñó" y "cañon" es "cañón". La ñ que la persona escribió no se saca, y dice qué palabra es: "mañna" es "mañana" aunque "manna" exista en inglés.
- **Palabras de chat (`Calm`, `Opens`):** "holaaa" y "jajaj" quedan como se escribieron, pero valen por "hola" y "ja": llevan mayúscula al empezar y lo que sigue se entiende igual. Después de "uh", "che" o una risa la frase empieza de nuevo: "uh qué garrón".
- **"Ay", "ahy" (`There`):** "hay", "ahí" o "ay" según lo que sigue: "ay que ir", "ahy te mando", "ay que suerte".
- **¿ (`Open`, `Split`):** el modelo elige dónde empieza la pregunta. Si hay dos frases seguidas, con coma o sin ella, la primera se cuenta y el ¿ va en la segunda; si no se sabe dónde se cortan, no se pone.
- Cada cambio al motor se compara contra el anterior con frases de verdad (cientos de miles, de subtítulos y de Tatoeba, tecleadas sin tildes ni mayúsculas) y se lee todo lo que empeora: las listas armadas a mano no muestran esos daños. Al sumar palabras, además, se parten y se les corre el espacio a las 9.000 más usadas: una palabra rara de más puede tapar una corrección.
- El motor nunca deja pasar un error suyo al teclado: devuelve el texto como estaba. En las pruebas (`Engine.Loud`) sí se ve.
- Ante la duda, queda como se escribió.

## Lo que no puede pasar nunca

1. **Que lo escrito salga de la PC o quede guardado.** Sin internet, sin portapapeles y sin texto de la persona en registros ni en errores. Solo se guardan ajustes, sus palabras y las correcciones deshechas.
2. **Que actúe en un campo de contraseña.** Hasta saber que no lo es, no corrige ni recuerda nada.
3. **Que se pierda, se repita o se desordene una letra, o que salga un Enter de más.** Antes que eso, no corregir.
4. **Que trabe el teclado.** Pausar corta al instante. Si se cuelga, tarda de más o corrige en bucle, se aparta solo, y si se cae, el teclado sigue como siempre.
5. **Que toque el antivirus, la configuración de Windows o los scripts de teclado de la persona.**

## Pruebas

- `Corrector.exe --selftest archivo [parte del nombre]`: cada prueba es un método `T_…` en `Tests/`. No instala ganchos, no manda teclas, no abre ventanas.
- `Corrector.exe --data carpeta --log`: para la prueba en vivo. Usa esa carpeta en lugar de la real y anota en `registro.txt` datos técnicos (programa, tipo de campo, tiempos), nunca texto.
- En vivo (`Prueba/`): toma el teclado y abre programas, así que no se puede usar la computadora mientras corre. Se corre con Corrector cerrado y va en tres partes: `--solo word,excel`, `--solo ventana,chrome` y `--solo notas,firefox`, con `--tope 420`.
