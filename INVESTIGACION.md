# Investigación para el autocorrector

Resumen de lo que se investigó y se midió antes y durante el desarrollo, en diciembre de 2026. Las etiquetas que aparecen:

- **Medido:** comprobado en la computadora de prueba.
- **Confirmado:** está en la fuente citada.
- **Foro:** lo cuenta gente, no un documento oficial.
- **Inferencia:** es una deducción; hay que probarla.

## 1. Medido en la computadora de prueba

- **Windows Sandbox:** no se usó. Pide administrador, reiniciar y bastante memoria.
- **Teclado:** también tiene que andar con la distribución inglesa y un script de AutoHotkey v2 que pone las tildes con AltDerecho + la vocal: la letra llega simulada, como `VK_PACKET`.
- **Corrector de Windows (ISpellChecker):** hay es-AR, es-MX y es-ES y responden igual. Reconoció 4 de 17 formas de voseo; rechaza tenés, querés, podés, avisame, fijate, vení, hacé, mirá y sos. Acepta como buenas tambien, asi, aca, modem y titulo. No hay inglés.
- **Diccionario es_AR de RLA-ES** (el que reparte LibreOffice: 57.438 raíces, unos 860 KB): reconoció 19 de 20 formas de voseo (falta podés), 10 de 12 con pronombre (faltan probalo y revisalo), 16 de 16 palabras comunes, y rechazó 17 de 17 errores. De 14 palabras técnicas en inglés conoce 3: hace falta una lista propia.
- **Teclas simuladas desde otro escritorio de Windows:** SendInput entregó 0 de 2, con error 5. No sirve para probar en segundo plano; ahí solo andan los mensajes a controles propios.
- **Consola clásica prendida a mano** (`conhost.exe -ForceNoHandoff` en un escritorio aparte, con las teclas puestas en su entrada tal como las arma ella): en `cmd` y en un programa que lee un renglón corrige lo que se ve, y deja igual una clave que no se muestra o que sale con asteriscos, a 60, 25 y 8 ms por tecla. La Terminal de Windows contesta lo mismo según su código, pero no se probó.
- **Windows PowerShell 5.1** trae PSReadLine 2.0, que ignora toda letra que llega como `VK_PACKET`: también las tildes del script de AutoHotkey (`corazón` queda `corazn`, sin el corrector). Con el corrector, `corazon` quedaba `coraz`. Se arregló en [PSReadLine 2.2](https://www.powershellgallery.com/packages/PSReadLine/2.3.6/Content/Changes.txt) (n.º 2632). Por eso en su línea de comandos no se corrige. Con un `prompt` propio, que no empiece con `PS`, no se la reconoce: se pierde la primera corrección de cada renglón, y Ajustes lo avisa.
- **Máquinas virtuales y otras PC:** sin probar. En [KeePassXC](https://github.com/keepassxreboot/keepassxc/issues/6566) cuentan que las mayúsculas y los signos mandados como `VK_PACKET` llegan cambiados a VMware.

### Motor de prueba, medido con un primer juego de 56 frases

es_AR, la regla de voseo por infinitivo y los pares de palabras de correctorcillo; unas 60 líneas.

| Variante | Frases con errores que quedan perfectas | Frases correctas intactas | Palabras obligatorias corregidas |
|---|---|---|---|
| Solo tildes, signos, espacios y mayúsculas | 19 de 26 | 29 de 30 | 38 de 46 |
| Eso más "la palabra más parecida" | 15 de 26 | 25 de 30 | 40 de 46 |

- **"La palabra más parecida" corrige 2 más y arruina 8 buenas:** delegador → delegado, recortador → recortado, interfaces → interfases, reset → reses, merge → emerge, query → quera, tests → test, mandale → mandame.
- **Nunca sacar una tilde ya escrita.** Sin esa regla, el motor cambiaba hacé → hace, corré → corre y qué → que.
- **El error que queda en las correctas:** "después la borro" → "la borró". Los pares -o/-ó y -e/-é piden mucha seguridad.
- **Lo que falta para las obligatorias** se arregla con reglas y listas cortas: mas → más, nose → no sé, "se cual" → "sé cuál", interrogativos después de ¿, pc → PC, windows → Windows, y dos errores de tipeo claros (Consutruir, distorciona).
- **Velocidad:** entre 0 y 5 ms por frase. Los pares ocupan 16,5 MB en memoria.

## 2. Captura y reemplazo

> Este era el plan antes de programar. El diseño final cambió: la corrección se hace adentro del gancho, sin cola ni teclas retenidas. Está en [SPEC.md](SPEC.md).

**Camino elegido:** gancho `WH_KEYBOARD_LL` más `SendInput`, en C# con .NET. Es el que usan AutoHotkey, OpenKey y EkaKey. No pide administrador ni mete código dentro de otros programas. Su límite: solo conoce lo tipeado, no lee el campo. Que ande en cada programa solo se sabe probándolo.

**Plan B:** un servicio de texto de Windows (TSF), como TapCorrect. Lee el texto real antes del cursor y sabe si el campo es de contraseña, así que resuelve mejor el principio del campo y el ¿. A cambio pide administrador para instalarse, el compilador de C++ (varios GB) y una DLL cargada dentro de cada programa: una falla suya puede tirar abajo a otro. Quedaba para el caso de que las primeras pruebas del gancho fallaran.

1. **Gancho en un hilo propio** y estable, con bucle de mensajes. Solo anota la tecla y decide si la retiene; diccionario, disco, ventanas y UI Automation van en otro hilo. Meta: 99 de cada 100 en menos de 5 ms; alarma a los 50 ms.
2. **Marca propia en `dwExtraInfo`,** y se ignora solo esa. Las tildes de AutoHotkey llegan como `VK_PACKET` simulado, con la letra en `scanCode`. Pueden venir rodeadas de Alt o Ctrl que AutoHotkey suelta y repone: eso no tiene que cortar la palabra. Espanso y OpenKey descartan esas teclas: no copiarles esa parte.
3. **Un solo `SendInput`** con los borrados, las letras (`KEYEVENTF_UNICODE`) y la tecla final. Prever un ajuste por programa para mandar por partes: OpenKey manda de a una letra, hay terminales que pierden letras con todo junto, y según TapCorrect algunos editores web borran una sola letra aunque se pidan varias.
4. **Lo que se teclea durante una corrección se retiene** y se devuelve en orden, con un tiempo máximo. Si vence, se suelta todo y se cancela la corrección. Microsoft promete que un `SendInput` no se mezcla con lo tipeado y el código de AutoHotkey dice que con un gancho sí: medirlo.
5. **Nunca mandar con Shift, Ctrl, Alt o Win apretados,** ni reponerlos a mano: en PowerToys eso dejó teclas trabadas. Esperar a que se suelten reteniendo lo tipeado; sin esa retención aparece el error de Espanso #2677.
6. **Enter** se retiene solo sin modificadores y con la corrección ya calculada. AutoHotkey lo hace con sus abreviaturas; en un chat no está probado. Si no funciona, igual queda corregido todo menos la última palabra y lo que depende de la frase.
7. **El ¿ al principio de la frase** no lo resolvió ninguna fuente: hay que borrar y reescribir la frase o mover el cursor. Cambia el motor, el riesgo y el deshacer, así que va en la primera prueba.
8. **Clic, flechas, atajo, pegado o cambio de campo** vacían lo recordado. La primera palabra después de eso puede estar a medias: no se toca, salvo que se sepa que el campo está vacío (así "Como viene?" al entrar a un chat sí se corrige). Hay páginas que mueven el foco solas: escuchar los cambios de foco, no solo clics y teclas. Antes de mandar, comprobar que la ventana al frente sea la misma.
9. **Contraseñas:** preguntar `IsPassword` al cambiar el foco, fuera del gancho, con tiempo límite y pocos reintentos, porque la primera respuesta de Chrome puede ser del documento. Contraseña: no actúa. No es contraseña: actúa, aunque el programa no diga qué campo es (Google Docs dibuja el suyo). Sin respuesta: espera; si nunca contesta, ese programa queda apagado y se puede prender a mano. En Chrome esa pregunta enciende la accesibilidad: medir cuánta memoria cuesta, y no usar `TextPattern` en navegadores.
10. **Windows puede quitar el gancho sin avisar** si tarda de más. Reinstalarlo al volver de suspender o desbloquear, siempre desde el mismo hilo. Si no revive, reiniciar el programa. Provocar demoras para probarlo. Raw Input como testigo puede dejar mudo al gancho del mismo proceso: en uno aparte o nada.
11. **Ventanas abiertas como administrador:** fuera de alcance, porque `SendInput` falla sin avisar. Detectarlas y mostrar la pausa en el ícono.
12. **Sugerencias en línea** (barra de direcciones, Excel): el primer borrado solo quita la sugerencia. OpenKey manda antes U+202F y un borrado más. En Excel eso daña palabras: para él cierra la palabra, la corrige con su lista antes de que se la borre, y `hoy aora` queda `hoy ahhora`. Medido el 2026-12-24 en un Excel oculto, con palabras de la lista en español de Office que cambian de largo: con U+202F, 13 de 13 mal; con `ŧ` (U+0167), 25 de 25 bien, y suelta igual lo que Excel completa solo. También cierran la palabra U+01C3, U+00A0, U+200B, U+2060, U+00AD, `_` y un hiragana.
13. **`ToUnicodeEx`** con el valor 4 y la distribución de la ventana al frente.

**Freno de emergencia:** si algo del corrector tarda de más varias veces seguidas en un programa, se aparta solo en ese programa hasta que se reinicie. TapCorrect lo hace a las 3 demoras de 150 ms en un minuto.

**Descartado:** uiAccess (firma y carpeta protegida), Native AOT (sin compilador de C++), Raw Input solo (no frena teclas), escribir por UI Automation (es de lectura) y subir `LowLevelHooksTimeout` (tope de 1000 ms).

**Otros correctores a la vez:** el Bloc de notas y Word corrigen por su cuenta. Si cambian el largo de una palabra, los borrados quedan corridos: probarlo y decidir si ahí arranca apagado.

## 3. Motor de español

- **No tocar una palabra si:** tiene dígitos, arroba, barra, guion bajo, punto interno o mayúsculas internas; está toda en mayúsculas; ya trae tilde o ñ; está en mis palabras o en la lista de inglés técnico; la deshice antes; o casi nada de la frase es español.
- **Al terminar la palabra:** tilde, ñ o diéresis que falta cuando hay una sola forma posible; lista cerrada de casi seguras (mas → más, podes → podés); error de tipeo solo con un candidato único y muy por encima del segundo.
- **Con una palabra a cada lado:** esta/está, hacia/hacía, seria/sería, paso/pasó, mi/mí, si/sí, el/él. Cada par entra en la lista automática solo si pasa su propia medición (propuesta: 98 %).
- **Al cerrar la frase:** con ? o ! ya escrito, agregar el de apertura donde empieza la pregunta (después de una coma, un saludo o "che", no siempre al principio) y tildar qué, cómo, cuándo, dónde, quién, cuál y cuánto.
- **Dejar quietos:** llegara/llegará, gane/gané, deje/dejé, secretaria/secretaría; solo y este/ese/aquel sin tilde; siglas, números, fechas; y mayúscula después de puntos suspensivos o abreviaturas.
- **Vos y tú conviven:** se puede escribir de las dos formas (avisame, seguí; puedes, vienes, si necesitas). Nunca pasar de una a la otra: necesitas/necesitás y mira/mirá quedan como estén. Las listas de frecuencia generales no sirven para decidir: tienen "tienes" unas 188 veces por cada "tenés".
- **Cambiar una palabra que existe por otra es lo más riesgoso** (este → esté, hacia → hacía). Ni el teclado de Android ni TapCorrect lo hacen. Acá hace falta, porque son errores frecuentes, pero en una segunda etapa y con cada par medido.
- **Trampa del diccionario:** es_AR usa 7 emojis como indicadores y WeCantSpell guardaría solo la mitad de cada uno, así que algunos se confundirían. Toca 77 raíces de 57.438. Primera prueba: cargarlo, mirar `Affix.Warnings` y comparar contra una lista conocida. Sumar "podés", que falta.
- **Descartado:** modelos de lenguaje (segundos por frase y corrigen de más), modelos de puntuación (fallan con ¿ y no ponen ¡), LanguageTool (Java y cientos de MB) y Harper (solo inglés).

## 4. Pruebas

- El motor se separa de Windows: entra una tecla y sale "borrar N, escribir S". Así se prueba con un teclado y un campo simulados, al azar y sin riesgo.
- TapCorrect prueba con teclas reales dentro de Windows Sandbox para no molestar. Acá no se usó.
- Teams y WhatsApp para Windows corren sobre WebView2, no sobre Electron: van con su propia fila en la tabla de pruebas, y la exclusión tiene que mirar el programa de la ventana principal.
- Playwright, UI Automation y COM no pasan por el gancho: sirven para preparar y leer, no para probar el corrector.
- Se miden tiempos, nunca teclas ni texto.
- Defender puede marcar por error un programa sin firma con gancho y SendInput. Por eso no se usan empaquetadores ni se agregan exclusiones al antivirus.

### En vivo, con teclas de verdad y AutoHotkey abierto

Una versión pasó 222 de 224 casos. En ninguno se perdió, repitió ni desordenó una letra. Los dos que faltaron son el mismo, en Chrome y en Firefox: en un editor web sin `role`, después de borrar de más, a la primera palabra le faltaba la mayúscula. Se probó leer solo lo de adentro del editor y se sacó, porque a cambio podía ensuciar una palabra que la página cambia sola (SPEC, regla 12). WhatsApp Web tiene `role` y no le pasa. Las ventanas las abre `Prueba.exe`: en los navegadores son páginas propias con editores Lexical (el de WhatsApp Web), CKEditor (el de Teams) y ProseMirror, entre otros.

| Dónde | Casos | Teclas | 99 de cada 100 tardan menos de | La más lenta |
|---|---|---|---|---|
| Word y Excel | 50 | 2.786 | 13 ms | 91 ms |
| Chrome y ventana propia | 86 | 5.840 | 22 ms | 63 ms |
| Firefox y Bloc de notas | 86 | 5.134 | 30 ms | 74 ms |
| Motor lento y motor colgado, a propósito | 2 | 41 | | 94 ms |

- La mitad de las teclas tarda menos de 0,04 ms. Las lentas son las que corrigen, y en la prueba casi cada palabra se corrige.
- Excel completa la celda en el mismo momento en que pone la letra: escribiendo de golpe, lo completado se respetó siempre.
- Al final de una celda, `GetText` contesta vacío: se puede saber si hay algo después del cursor.
- Reescribir 119 letras en una página tarda de 70 a 110 ms en mandarse y más de un segundo en verse. Se probó y se volvió a 90.
- **WhatsApp Web, en el sitio real:** 4 de 4 casos: 100 palabras seguidas, borrarlas, un mensaje con Enter y otro con Shift + Enter. De 1.191 teclas, 99 de cada 100 tardaron menos de 7 ms y la más lenta 33. En la primera corrida, después de borrar más de 400 letras, a la primera palabra del mensaje siguiente le faltaba la mayúscula: de ahí salió `Shot.Starts`.
- Sin probar: Teams y otros chats en sus sitios, Google Sheets, Excel web, la Terminal de Windows prendida a mano, y suspender, bloquear o reiniciar.

### Una versión posterior

Pasó sus 272 pruebas automáticas y las de navegador, en un escritorio aparte.

- **WhatsApp Web, en el sitio real, con teclas de verdad y AutoHotkey abierto:** 12 de 12 casos en Chrome: borrar, borrar de más, deshacer, pregunta con ¿, renglones, carita, negrita, lista, escribir rápido, cien palabras seguidas, y mandar con Enter y con Shift + Enter. De 1.725 teclas, la mitad tardó menos de 0,04 ms, 99 de cada 100 menos de 12 ms y la más lenta 42.
- **Los demás programas, con teclas de verdad:** la tabla de arriba. Incluye las palabras que Excel y Word también corrigen solos ("aora", "ablar", "dsde").

- **Un editor armado como el de WhatsApp Web** (Lexical con `role`, que cambia caritas, listas y negrita): 60 de 60 casos en Chrome y 60 de 60 en Firefox, en un escritorio aparte. Un juego de 56 frases, mandadas como mensajes, salieron bien con la página libre y con la página ocupada de 80 a 200 ms.
- **Los demás editores web:** ninguna letra mal. Quedan sin corregir algunas primeras palabras en editores sin `role`, después de borrar todo.
- **Excel, falla de una versión anterior:** antes de reemplazar, Corrector escribe una letra y la borra para que Excel no complete la celda. Era un espacio raro (U+202F), y con ese espacio la Autocorrección de Excel también cambiaba la palabra: "hoy aora que" quedaba "hoy ahhora que". Ahora es `ŧ`, que no cierra la palabra. Le puede pasar a "aora", "ablar", "dsde" y a las demás de la lista de Office que cambian de largo.
- **Una tecla mantenida se repite cada 33 ms.** Si cada una espera 40 o 50 ms a que la página conteste, se suman: al soltar el Retroceso seguía borrando 240 ms. Con un tope de 20 ms por repetición, 2 ms. No se puede descontar lo que la tecla viene atrasada: Windows parece ponerle la hora cuando la atiende, no cuando se aprieta (no está documentado, y sin teclas de verdad no se puede confirmar).
- **El motor contra el de la versión anterior:** 0 cambios en 20.732 palabras bien escritas, las mismas correcciones en 91.671 frases y la misma proporción de errores corregidos. Lo nuevo es de chat: "te aviso cómo me fue", "hola!como estas?", "holaaa", "jajaj", "uh qué garrón", "no sé fijate" y "mañna".
- **WhatsApp Web no avisa** cuando se manda con el botón: la última palabra queda como se escribió. Una pregunta sin "?" no se toma como pregunta.

## 5. Código abierto

| Proyecto | Licencia | Para qué |
|---|---|---|
| [TapCorrect](https://github.com/tapcorrect/TapCorrect) | GPL-3 | **El más parecido:** corrige en todo Windows, con español. Es de noviembre de 2026. Su lista conoce 12 de 12 formas comunes de voseo y 6 de 9 con pronombre. No pone ¿ ¡ ni mira la frase: deja esta/está y mas/más como estén. Ideas: `docs/ARCHITECTURE.md`, sus casos de prueba y cómo mide correcciones equivocadas |
| [EkaKey](https://github.com/RanvirRox/EkaKey-autocorrect-globally) | MIT | Autocorrector para todo Windows con gancho y `SendInput`. Sus diccionarios admiten solo 26 letras: sin ñ ni tildes |
| [AutoHotkey](https://github.com/AutoHotkey/AutoHotkey) | GPL-2 | Ideas: retener la tecla final y mandar todo junto |
| [Espanso](https://github.com/espanso/espanso) | GPL-3 | Ideas: traducir teclas, deshacer con Retroceso |
| [OpenKey](https://github.com/tuyenvm/OpenKey) | GPL-3 | Ideas: sugerencias en línea de navegadores y Excel |
| [PowerToys](https://github.com/microsoft/PowerToys) | MIT | Marca propia en las teclas (`KeyboardEventHandlers.cpp`) |
| [Gõ Nhanh](https://github.com/khaphanspace/gonhanh.org) | Dudosa: BSD-3 en un lado y GPL-3 en otro | Ideas: gancho y reemplazo en C#. Ignora todas las teclas simuladas: eso no sirve acá |
| [correctorcillo](https://github.com/HERNANSEIVANE/correctorcillo) | Código MIT, pares CC BY, diccionario GPL-2 | Español argentino: voseo, pares de palabras y lugar del ¿. No usar su diccionario |
| [RLA-ES](https://github.com/sbosio/rla-es) | GPL-3, LGPL-3 o MPL-1.1, a elección | Diccionario es_AR |
| [WeCantSpell.Hunspell](https://github.com/aarondandy/WeCantSpell.Hunspell) | MPL, LGPL o GPL, a elección | Leer el diccionario desde C# |
| [SymSpell](https://github.com/wolfgarbe/SymSpell) | MIT | Buscar candidatos de tipeo. No usar su lista de español |

## 6. Lo que quedó en duda

Afirmaciones de las que dependía el diseño y que, al revisarlas, no se sostuvieron o quedaron sin confirmar:

- **"No existe nada parecido": falso.** Existen TapCorrect y EkaKey (sección 5). Ninguno cubre el pedido completo.
- **"Teams y WhatsApp son Electron": falso.** Hoy corren sobre WebView2.
- **Un solo `SendInput` no se mezcla con lo que se tipea:** [Microsoft](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) lo promete y el [código de AutoHotkey](https://raw.githubusercontent.com/AutoHotkey/AutoHotkey/v2.0/source/keyboard_mouse.cpp) lo niega si hay ganchos. Por eso el diseño final corrige adentro del gancho, antes de que la tecla llegue al programa.
- **Reinstalar el gancho caído:** en un [caso de Windows 7](https://learn.microsoft.com/en-us/archive/blogs/alejacma/global-hooks-getting-lost-on-windows-7) no alcanzó; en [otro](https://devblogs.microsoft.com/oldnewthing/20150514-00/?p=45601) el problema era hacerlo desde un hilo que desaparecía. Para Windows 11 no hay datos.
- **Retener el Enter de un chat:** AutoHotkey retiene su tecla final, pero nadie documenta que alcance para que WhatsApp o Teams tomen el texto ya corregido.
- **El corrector de Windows en es-AR:** no se pudo confirmar con fuentes; se midió y no sirve (sección 1).
- **La autocorrección propia de Windows con teclado físico:** no está documentada. En la computadora de prueba está apagada.
