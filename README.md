# Corrector

Autocorrector de español argentino para todo Windows 11: corrige mientras escribís, en el programa en el que estés.

![Captura](docs/captura.png)

## Qué hace

Corrige al cerrar la palabra o la frase:

| Escrito | Queda |
|---|---|
| `la opcion de la cancion` | La opción de la canción |
| `como estas?` | ¿Cómo estás? |
| `nose que hacer` | No sé qué hacer |
| `El porgrama se cierra` | El programa se cierra |

- Tildes, eñes, mayúscula al empezar, ¿ y ¡, espacios antes de la coma y errores de tipeo. Cada cosa se puede apagar.
- Entiende el voseo (tenés, podés, avisame).
- **Deshacer:** Retroceso justo después de una corrección y vuelve como lo escribiste. Si deshacés tres veces la misma, no la hace más.
- **Pausar:** Windows + Mayús + O, o desde el ícono al lado del reloj.
- Tiene una lista de palabras propias que no toca.

**Dónde funciona.** En los campos de texto de cualquier programa que le diga a Windows dónde está el cursor. Se probó con teclas de verdad en Word, Excel, el Bloc de notas, Chrome, Firefox y WhatsApp Web.

**Dónde viene apagado.** Terminales, editores de código, escritorio remoto, máquinas virtuales, la barra de direcciones y los juegos a pantalla completa. Se puede prender, salvo el código adentro de VS Code, Cursor y parecidos.

**Dónde no corrige nunca.** En campos de contraseña, en administradores de contraseñas y en programas abiertos como administrador.

**Privacidad.** No usa internet ni el portapapeles. Lo escrito se mantiene en memoria el tiempo necesario para corregir y no se guarda. En `%LOCALAPPDATA%\Corrector` quedan los ajustes, tus palabras, las correcciones que deshiciste tres veces y, si algo falla, el tipo de error y en qué método fue.

## Cómo está hecho

C# con .NET 11 y WPF, sin paquetes externos. WinForms solo para el ícono de la bandeja. Usa un gancho de teclado de bajo nivel, `SendInput`, UI Automation y un motor propio.

- **La corrección se hace adentro del gancho de teclado, sin cola.** Windows espera la respuesta antes de entregar la tecla, así que los borrados y el texto nuevo entran antes que ella. No hace falta tragarla y repetirla, que es como se pierden espacios o sale un Enter de más.
- **El motor no conoce Windows.** Recibe texto y devuelve cómo tiene que quedar. Así se prueba con un teclado y un campo simulados, sin ganchos ni ventanas.
- **Reglas, listas y frecuencias en lugar de "la palabra más parecida".** En las primeras mediciones, esa estrategia arreglaba dos palabras más y arruinaba ocho que estaban bien.
- **Ante la duda, no toca.** Solo corrige donde hay evidencia de que es un campo de texto: en el Explorador, un Retroceso de más cambia de carpeta.
- **Antes de borrar, mira lo que hay en pantalla.** Word, Excel y muchas páginas cambian palabras por su cuenta, y borrar a ciegas rompe el texto. Esa lectura corre en otro hilo y el gancho la espera como mucho unas decenas de milisegundos.
- **Nunca tiene que trabar el teclado.** Si el gancho tarda de más, un hilo lo desengancha; si un programa lo hace demorar seguido, se aparta de ese programa.

El diseño completo está en [SPEC.md](SPEC.md), lo investigado y medido en [INVESTIGACION.md](INVESTIGACION.md) y el origen de los datos del diccionario en [datos/README.md](datos/README.md).

## Instalar

Requisitos:

- Windows 11 de 64 bits.
- SDK de .NET 11.

Desde la carpeta del repositorio, en PowerShell:

```powershell
# Compila, corre las pruebas, instala y abre el programa. También sirve para actualizar.
powershell -ExecutionPolicy Bypass -File .\install.ps1

# Desinstalar
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
```

Se instala en `%LOCALAPPDATA%\Programs\Corrector`, con un acceso en el menú Inicio, sin pedir administrador. El arranque con Windows se activa desde Ajustes. Al desinstalar quedan los ajustes y tus palabras en `%LOCALAPPDATA%\Corrector`.

Para compilar sin instalar:

```powershell
dotnet build Corrector.csproj -c Release
```

## Pruebas

Las automáticas van dentro del mismo ejecutable. No instalan ganchos, no mandan teclas y no abren ventanas. Usan una carpeta de datos temporal.

```powershell
dotnet build Corrector.csproj -c Release
$p = Start-Process .\bin\Release\net11.0-windows\Corrector.exe -ArgumentList '--selftest informe.txt' -Wait -PassThru
Get-Content informe.txt -Encoding UTF8
$p.ExitCode   # cantidad de pruebas que fallaron
```

Para correr una parte, se agrega un pedazo del nombre: `'--selftest informe.txt Motor'`.

Cubren el motor (incluidas las frases de [casos.txt](casos.txt)), la memoria de lo escrito y el deshacer, el manejo de teclas, la decisión de dónde corregir, la privacidad y las esperas. `install.ps1` no instala si alguna falla.

La carpeta `Prueba/` es otro proyecto, para probar en vivo: abre programas, escribe con teclas de verdad y compara. Mientras corre no se puede usar la computadora. Necesita Corrector cerrado, los programas que se prueban (Word, Excel, Chrome, Firefox) e internet, porque su página carga editores web desde un CDN.

```powershell
dotnet build Prueba\Prueba.csproj -c Release
.\Prueba\bin\Release\net11.0-windows\Prueba.exe --corrector <ruta a Corrector.exe> --salida <carpeta> --solo ventana,chrome
```

## Límites

- Solo conoce lo que se tecleó. Después de un clic o de mover el cursor, la primera palabra puede quedar sin corregir.
- Un mensaje mandado con el botón, y no con Enter, sale con la última palabra como se escribió.
- Una pregunta sin `?` no se toma como pregunta.
- Se equivoca: puede no corregir algo o corregir de más. Para eso está el deshacer.
- En terminales, escritorios remotos y máquinas virtuales no siempre puede saber si estás escribiendo una contraseña. Por eso vienen apagados. Si los prendés, pausalo antes de escribir una.
- En la línea de comandos de PowerShell no corrige.
- En una página que tarda en contestar se pueden perder el ¿, la tilde de una palabra anterior y el deshacer.
- En algunos editores web, después de borrar todo, la primera palabra queda sin mayúscula y sin ¿.
- Sin probar: Google Sheets, Excel en la web, Teams, máquinas virtuales, y suspender, bloquear o reiniciar.
- El ejecutable no está firmado, así que un antivirus puede desconfiar de un programa que engancha el teclado.

## Licencia

[GPL-3.0](LICENSE), solo la versión 3. © 2026 marianosacz. El diccionario sale de fuentes abiertas que piden mantener su licencia: quiénes son y qué se cambió está en [LICENCIAS-DATOS.md](LICENCIAS-DATOS.md).

## In English

Corrector is a system-wide autocorrect for Argentine Spanish on Windows 11. It is written in C# (.NET 11, WPF) with a low-level keyboard hook, UI Automation and its own correction engine, and it works offline.
