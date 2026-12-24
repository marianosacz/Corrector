// Paso 2: limpia y parte en palabras los textos de los que salen las estadísticas. Uso: node corpus.mjs <carpeta de lo bajado>
import fs from 'fs'; import zlib from 'zlib'; import readline from 'readline'; import { bare } from './comun.mjs';
const D = process.argv[2], C = `${D}/cache`;
const known = new Set(fs.readFileSync(`${C}/formas.txt`, 'utf8').split('\n').map(w => w.toLowerCase()));
const accented = new Set(); for (const w of known) if (bare(w) !== w) accented.add(bare(w));
const seen = new Set(), vocab = new Map(), words = [], add = w => { let i = vocab.get(w); if (i === undefined) { vocab.set(w, i = words.length); words.push(w); } return i; };
['.', '?', '!', ',', ':', '¿', '¡', '#', '_'].forEach(add);   // los nueve primeros son signos
const caps = [], lows = [];   // en medio de una oración: cuántas veces con mayúscula y cuántas sin
const tok = new Int32Array(70e6); let n = 0; const test = fs.createWriteStream(`${C}/prueba.txt`);
const stats = {};
function line(s, src) {
  s = s.replace(/^[-–—\s"]+/, '').replace(/\s+/g, ' ').trim();
  if (s.length < 6 || s.length > 400 || !/^[\p{Lu}¿¡\d]/u.test(s) || !/[.?!…"]$/.test(s) || /[<>{}\[\]=_@|*#♪\\]|\p{Lu}{4,} \p{Lu}{3,}/u.test(s)) return;
  let h = 0, h2 = 7; for (let i = 0; i < s.length; i++) { h = Math.imul(h ^ s.charCodeAt(i), 0x01000193); h2 = Math.imul(h2 + s.charCodeAt(i), 0x5bd1e995) ^ h2 >>> 13; }
  const key = (h >>> 0) * 1048576 + (h2 >>> 12); if (seen.has(key)) return; seen.add(key);
  const start = n, ts = []; let bad = 0;
  for (const m of s.matchAll(/\p{L}+|\d[\d.,:]*\d|\d|[^\p{L}\d]+/gu)) {
    const t = m[0], c = t.codePointAt(0);
    if (/\p{L}/u.test(t[0])) { const w = t.toLowerCase(); if (!known.has(w) && accented.has(w) && t === w) bad++; const i = add(w); if (ts.length && ts.at(-1) > 6 || ts.at(-1) === 3) { const c = t === w ? lows : caps; c[i] = (c[i] ?? 0) + 1; } ts.push(i); }
    else if (c >= 48 && c <= 57) ts.push(7);
    else { const e = /[?!.…]/.exec(t); if (e) ts.push(t.includes('?') ? 1 : t.includes('!') ? 2 : 0); else if (t.includes(',')) ts.push(3); else if (/[^\s¿¡]/.test(t)) ts.push(4); if (t.includes('¿')) ts.push(5); else if (t.includes('¡')) ts.push(6); }
  }
  if (bad || ts.length < 3) return;   // quien se olvida una tilde segura se olvida también las otras
  const split = (h >>> 5) % 20;
  stats[src] = (stats[src] ?? 0) + ts.length; tok[n++] = -1 - Math.min(split, 2); for (const t of ts) tok[n++] = t;
  if (split === 1) test.write(src + '\t' + s + '\n');
}
for (const l of fs.readFileSync(`${D}/tatoeba/spa.tsv`, 'utf8').split('\n')) line(l.split('\t')[2] ?? '', 'tatoeba');
fs.writeFileSync(`${C}/tatoeba.txt`, String(n));   // hasta acá, lo mejor escrito: con eso se mide
const lines = f => readline.createInterface({ input: fs.createReadStream(f).pipe(zlib.createGunzip()).on('error', function () { this.push?.(null); }) });
// Las noticias cuentan en tercera persona ("llegó"); en un chat pesa más la primera ("llego"): de ellas va una de cada tres.
let turn = 0; for await (const l of lines(`${D}/opus/gv.gz`)) if (++turn % 3 === 0) line(l, 'gv');
try { for await (const l of lines(`${D}/opus/subs_parte.gz`)) line(l, 'subs'); } catch (e) { console.log('fin de la parte bajada:', e.code); }
console.log(stats, 'vocabulario', words.length, 'oraciones', seen.size);
fs.writeFileSync(`${C}/tok.bin`, Buffer.from(tok.buffer, 0, n * 4)); fs.writeFileSync(`${C}/vocab.txt`, words.join('\n')); fs.writeFileSync(`${C}/mayus.txt`, words.map((_, i) => (caps[i] ?? 0) + ' ' + (lows[i] ?? 0)).join('\n')); test.end(); 
setTimeout(() => process.exit(), 500);
