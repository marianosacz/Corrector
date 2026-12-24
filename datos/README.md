# De dónde sale Assets/es.bin

El programa no usa internet. Estos pasos se corren a mano, solo para rehacer los datos (Node 22 o más, unos 3 minutos y 2 GB de memoria):

    node lexico.mjs <bajados>
    node --max-old-space-size=2000 corpus.mjs <bajados>
    node --max-old-space-size=1800 pares.mjs <bajados>
    node signos.mjs <bajados>
    node --max-old-space-size=1800 armar.mjs <bajados> ../Assets/es.bin

`listas.mjs` está hecha a mano: palabras de acá, técnicas, nombres propios y pegadas. También se editan a mano, y solo piden el último paso:

- `palabras.txt`: las que el diccionario no trae ("hotelería", "críptico"). `+tercerizar` suma el verbo con todas sus formas; `*conicet=Conicet`, una sigla o un producto.
- `nombres.txt`: personas, apellidos y lugares, un renglón por clase; las señas están en SPEC.md. `personas.txt`: cuáles son nombres de pila.
- `no-palabras.txt`: formas que las reglas armarían y no existen, y pedazos que traen las listas ("entas", "archi") y tapan errores de espacio ("cu entas", "archi vo"). Se borran vengan de donde vengan.

Las formas con pronombres ("pasámelo", "decírselo") las arma `pegados.mjs`, y las derivadas que alguien usó ("pelotitas", "encriptación"), `derivados.mjs`.
 Para sumar una falta que se corrige mal o no se corrige alcanza con `GLUED` (una, dos o tres palabras) y el último paso; un verbo nuevo (`VERBS`) pide rehacer todos.

En los verbos ("termino" o "terminó", "revise" o "revisé") y en "numero" o "número", los datos solo opinan: primero manda la gramática (`Fits`, en `Engine.cs`). Por eso acá se marca además qué palabras también son una cosa (`THINGS`, `ACTS`) y cuáles no se tocan sin una señal clara (`SHY`).

| En `<bajados>` | Qué es | De dónde | Licencia |
| --- | --- | --- | --- |
| `es_AR/` | diccionario y reglas es_AR (RLA-ES) | github.com/LibreOffice/dictionaries: `es/es_AR.dic` y `es/es_AR.aff` | GPL 3, LGPL 3 o MPL 1.1 |
| `frec/es_full.txt`, `eng/en_50k.txt` | palabras con frecuencia | github.com/hermitdave/FrequencyWords: `content/2018/es/es_full.txt` y `content/2018/en/en_50k.txt` | CC BY-SA 4.0 (salen de OpenSubtitles 2018) |
| `frec/eswiki.txt` | palabras de Wikipedia en español con frecuencia | github.com/IlyaSemenov/wikipedia-word-frequency: `results/eswiki-2022-08-29.txt` | MIT; los textos, CC BY-SA |
| `tatoeba/spa.tsv` | oraciones en español | downloads.tatoeba.org/exports/per_language/spa/spa_sentences.tsv.bz2 | CC BY 2.0 FR |
| `opus/gv.gz` | Global Voices v2018q4, español | object.pouta.csc.fi/OPUS-GlobalVoices/v2018q4/mono/es.txt.gz | CC BY 3.0 |
| `opus/subs_parte.gz` | primeros 100 MB de OpenSubtitles v2018, español | object.pouta.csc.fi/OPUS-OpenSubtitles/v2018/mono/es.txt.gz | sin licencia clara: solo se sacan estadísticas |

De `palabras.txt` y `nombres.txt`, elegidas una por una: an-array-of-spanish-words (npm, MIT), dictionary-en 4.0.0 (npm, MIT y BSD) para saber qué nombre también es palabra en inglés, y las localidades y departamentos de Georef (apis.datos.gob.ar/georef, CC BY 4.0).

En `es.bin` quedan palabras, frecuencias y pesos, no oraciones. Las licencias y los autores de cada fuente están en [LICENCIAS-DATOS.md](../LICENCIAS-DATOS.md).

De cada 20 oraciones, una fija la seguridad que se le pide a cada par (`pares.mjs`, `armar.mjs`), otra queda para medir (`cache/prueba.txt`) y el resto enseña.
