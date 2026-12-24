# Licencias de los datos

`Assets/es.bin` junta palabras, frecuencias y pesos que salen de las fuentes de esta página. No trae oraciones. Cómo se arma está en [datos/README.md](datos/README.md).

## Con qué licencia se distribuye

`Assets/es.bin` y las listas `palabras.txt`, `nombres.txt`, `personas.txt` y `no-palabras.txt` de la carpeta `datos/` se distribuyen bajo la **GNU General Public License, versión 3 solamente** (GPL-3.0-only), sin ninguna garantía. El texto completo está en [LICENSE](LICENSE).

Es la licencia que permite cumplir a la vez con las dos fuentes que piden mantener la suya: RLA-ES, que da a elegir la GPL 3, y FrequencyWords, que usa CC BY-SA 4.0. Creative Commons declaró compatible la GPL 3 con CC BY-SA 4.0, en ese sentido y solo para esa versión.

Los datos se modificaron en diciembre de 2026. Qué se tomó y qué se cambió está en cada fuente. Que una fuente figure acá no significa que sus autores avalen este programa.

## Fuentes

### RLA-ES, diccionario es_AR

- **Autores:** Santiago Bosio y colaboradores de Recursos Lingüísticos Abiertos del Español.
- **Enlace:** https://github.com/sbosio/rla-es. Se usó la copia de https://github.com/LibreOffice/dictionaries/tree/master/es
- **Licencia:** a elección, GPL 3, LGPL 3 o MPL 1.1, o versiones posteriores. Acá se usa bajo la GPL 3: https://www.gnu.org/licenses/gpl-3.0.html
- **Cambios:** las raíces y las reglas se expandieron en una lista de formas. Se sumaron formas de voseo, verbos y palabras, y se quitaron otras.

### FrequencyWords, listas 2018 de español e inglés

- **Autor:** Hermit Dave.
- **Enlace:** https://github.com/hermitdave/FrequencyWords
- **Licencia:** CC BY-SA 4.0, https://creativecommons.org/licenses/by-sa/4.0/
- **Cambios:** las frecuencias del español se combinaron con las contadas en los textos de más abajo y se guardan en una escala de 0 a 255. Se descartaron palabras poco usadas. De la lista de inglés queda solo qué palabras son inglesas.

### wikipedia-word-frequency, lista de español

- **Autor:** Ilya Semenov.
- **Enlace:** https://github.com/IlyaSemenov/wikipedia-word-frequency
- **Licencia:** MIT. El aviso está al final de esta página.
- **Origen de las cuentas:** los textos de Wikipedia en español, https://es.wikipedia.org, que sus autores publican con CC BY-SA.
- **Cambios:** la lista sirvió para decidir qué palabras derivadas entran. Sus frecuencias no se guardan.

### Tatoeba

- **Autores:** los colaboradores de Tatoeba.
- **Enlace:** https://tatoeba.org
- **Licencia:** CC BY 2.0 FR, https://creativecommons.org/licenses/by/2.0/fr/
- **Cambios:** las oraciones en español se usaron para calcular los pesos y para medir cuánta seguridad pide cada corrección. Solo quedan estadísticas.

### Global Voices

- **Autores:** los autores y traductores de Global Voices.
- **Enlace:** https://globalvoices.org. Los textos los recopiló CASMACAT y los publica OPUS, versión v2018q4: https://opus.nlpl.eu/datasets/GlobalVoices
- **Licencia:** CC BY 3.0, https://creativecommons.org/licenses/by/3.0/
- **Cita que pide OPUS:** J. Tiedemann, 2012, "Parallel Data, Tools and Interfaces in OPUS", LREC 2012.
- **Cambios:** una parte de los textos en español se usó para calcular los pesos. Solo quedan estadísticas.

### OpenSubtitles

- **Enlace:** http://www.opensubtitles.org/. Los textos los publica OPUS, versión v2018: https://opus.nlpl.eu/datasets/OpenSubtitles
- **Licencia:** OPUS no indica ninguna. Pide el enlace de arriba y la cita que sigue.
- **Cita:** P. Lison y J. Tiedemann, 2016, "OpenSubtitles2016: Extracting Large Parallel Corpora from Movie and TV Subtitles", LREC 2016.
- **Cambios:** se usó una parte de los textos en español para contar palabras y calcular los pesos. Acá no se incluye ningún subtítulo.

### an-array-of-spanish-words

- **Autor:** Zeke Sikelianos, a partir de la lista de Letterpress de Loren Brichter (CC0 1.0, https://github.com/lorenbrichter/Words).
- **Enlace:** https://github.com/words/an-array-of-spanish-words
- **Licencia:** MIT. El aviso está al final de esta página.
- **Cambios:** de ahí se eligieron palabras que le faltan al diccionario es_AR.

### dictionary-en 4.0.0

- **Autores:** Kevin Atkinson y otros (SCOWL, copyright 2000-2018, http://wordlist.aspell.net/). El paquete es de Titus Wormer.
- **Enlace:** https://github.com/wooorm/dictionaries/tree/main/dictionaries/en
- **Licencia:** MIT y BSD, con los avisos de SCOWL: https://github.com/wooorm/dictionaries/blob/main/dictionaries/en/license
- **Uso:** se consultó para saber qué nombres son también palabras en inglés. La lista no se incluye.

### Georef

- **Autor:** Servicio de Normalización de Datos Geográficos de Argentina, datos.gob.ar.
- **Enlace:** https://datosgobar.github.io/georef-ar-api/
- **Licencia:** CC BY 4.0, https://creativecommons.org/licenses/by/4.0/
- **Cambios:** se tomaron solo nombres de localidades y departamentos, y se les agregaron marcas sobre cuándo van con mayúscula.

## Aviso de la licencia MIT

Vale para wikipedia-word-frequency y para an-array-of-spanish-words.

    Copyright (c) 2015 Ilya Semenov
    Copyright (c) 2016 Zeke Sikelianos

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all
    copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    SOFTWARE.

## Correcciones

Si falta una atribución o hay un error en esta página, se puede avisar en los issues del repositorio.
