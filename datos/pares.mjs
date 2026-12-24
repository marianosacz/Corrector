// Paso 3: qué palabras se escriben igual sin la tilde, y un modelo que elige mirando las palabras de al lado. Uso: node pares.mjs <carpeta de lo bajado>
import fs from 'fs'; import { bare, hash, mix, tail } from './comun.mjs'; import { VERBS } from './listas.mjs';
const D = process.argv[2], C = `${D}/cache`, EPOCHS = +(process.argv[3] ?? 4), BITS = 22, CAP = 60000;
const txt = f => fs.readFileSync(`${C}/${f}`, 'utf8').split('\n');
const forms = txt('formas.txt'), verbs = new Set(txt('verbos.txt')), vocab = txt('vocab.txt'), id = new Map(vocab.map((w, i) => [w, i]));
const buf = fs.readFileSync(`${C}/tok.bin`), tok = new Int32Array(buf.buffer, buf.byteOffset, buf.length / 4);
const cnt = new Float64Array(vocab.length); for (const t of tok) if (t >= 0) cnt[t]++;
const full = new Map(); for (const l of fs.readFileSync(`${D}/frec/es_full.txt`, 'utf8').split('\n')) { const i = l.indexOf(' '); if (i > 0) full.set(l.slice(0, i), +l.slice(i + 1)); }
const f = w => (full.get(w) ?? 0) / 10 + (cnt[id.get(w)] ?? 0);
// Dobletes que la Academia acepta de las dos formas, tildes que ya no van y monosílabos viejos: no se proponen.
const NO = new Set(('éste ésta éstos éstas ése ésa ésos ésas aquél aquélla aquéllos aquéllas sólo fué fuí dió vió guión ó á é ú fé tí ésto éso crió rió guió lió pié pió ion ión ' +
  'ícono íconos período períodos vídeo vídeos chófer cóctel cócteles olimpíada olimpíadas élite élites cardíaco cardíaca cardíacos cardíacas policíaco policíaca zodíaco maníaco maníaca maníacos amoníaco austríaco austríaca austríacos ' +
  'gladíolo dínamo alvéolo reúma médula pabilo ambrosía pudín hemiplejía isobara áloe rubéola gorila fríjol fríjoles chófer omóplato ' +
  'coño envés calló').split(' '));   // acá "cono" es un cono, "enves" es "en vez" y "se callo" suele ser "se cayó"
const PRON = '(?:me|te|se|nos)?(?:me|te|se|nos|l[aeo]s?)$', EST = new Set('está estás esté estés estén bebé bebés papá papás mamá mamás'.split(' '));
const inf = b => (b.endsWith('o') ? b.slice(0, -1) : b.slice(0, -1).replace(/qu$/, 'c').replace(/gu$/, 'g').replace(/c$/, 'z')) + 'ar', isVerb = b => /[oe]$/.test(b) && (verbs.has(inf(b)) || verbs.has(b.slice(0, -1) + 'ar'));
// mandame/mándame: es elegir entre vos y tú. MS: 2026-12-23: pero "instale" es de instalar y no "insta" + "le": quedaban afuera "ya lo instalé" y "se instaló".
// Se prueban todos los cortes: "metelas" es mete + las, y mirando solo el primero (me + telas) pasaba a la forma de tú.
const enclitic = b => { for (let i = 2; i < b.length - 1 && b.length > 4; i++) if (new RegExp('^[aei]' + PRON).test(b.slice(i)) && verbs.has(b.slice(0, i + 1) + 'r') && !(isVerb(b) && f(b.slice(0, -1) + 'ar') > f(b.slice(0, i + 1) + 'r'))) return true; return false; };
const vos = (b, v) => { const m = /^(.+)([áéí])s?$/.exec(v); return !EST.has(v) && !!m && verbs.has(m[1] + bare(m[2]) + 'r'); };   // necesitas/necesitás, mira/mirá: lo mismo
const byBare = new Map(); for (const w of forms) if (w === w.toLowerCase() && w.length > 1) { const b = bare(w); if (b !== w) (byBare.get(b) ?? byBare.set(b, []).get(b)).push(w); }
const OWN = new Set(VERBS), known = new Set(forms), direct = new Map(), amb = new Map();
for (const [b, list] of byBare) {
  if (enclitic(b)) continue;
  let vs = list.filter(v => !NO.has(v)); const own = known.has(b), fb = f(b);
  if (own) vs = vs.filter(v => !vos(b, v) || f(v) > 3 * fb && f(v) > 5);
  const top = Math.max(0, ...vs.map(f)); vs = vs.filter(v => f(v) >= top / 200);
  if (!vs.length) continue;
  if (!own && vs.length === 1 || own && vs.length === 1 && vos(b, vs[0])) direct.set(b, vs[0]);
  else if (top >= 3) amb.set(b, { b, own, vs });
  else if (own && vs.length === 1 && isVerb(b) && /[óé]$/.test(vs[0]) && (top >= .5 || OWN.has(inf(b)))) amb.set(b, { b, own, vs, rare: true });   // MS: 2026-12-23: "ya reinicie": casi no aparecen, así que solo se tocan donde la gramática no deja dudas
}
// Clase de la tilde: desde dónde va hasta el final si es aguda o casi; si no, solo la última letra.
const cls = v => { const i = v.search(/[áéíóúüñ]/); return v.length - i <= 3 ? v.slice(i) : 'E' + v[i] + v.at(-1); };
const table = [...amb.values()]; for (const a of table) { a.cand = a.vs.map(v => [hash(v), hash('/' + cls(v))]); a.n = 0; a.k = a.vs.map(() => 0); a.nb = 0; }
const A = new Int32Array(vocab.length).fill(-1), L = new Int8Array(vocab.length), HB = new Int32Array(vocab.length), HS = new Int32Array(vocab.length), index = new Map(table.map((a, i) => [a.b, i]));
vocab.forEach((w, i) => { const b = bare(w), k = index.get(b); HB[i] = hash(b); HS[i] = tail(b); if (k !== undefined) { const j = table[k].vs.indexOf(w); if (j >= 0 || w === b && table[k].own) { A[i] = k; L[i] = j + 1; } } });
for (const t of tok) if (t >= 0 && A[t] >= 0) { const a = table[A[t]]; a.n++; if (L[t]) a.k[L[t] - 1]++; else a.nb++; }
console.log('directas', direct.size, 'dudosas', amb.size, 'con ejemplos', table.filter(a => a.n > 0).length, 'apariciones', table.reduce((s, a) => s + a.n, 0));
// MS: 2026-12-23: en estos textos casi no hay "yo lo publico" ni "puré de papa", y el modelo terminaba poniendo la tilde siempre.
// Por eso también aprende de los lugares donde van palabras que se usan igual: ahí el par va sin tilde.
const like = new Map(), teach = (words, pairs) => { const n = pairs.reduce((s, a) => s + a.n, 0); for (const w of words.split(' ')) if (id.has(w)) like.set(id.get(w), { pairs, n }); };
teach('busco reviso verifico confirmo actualizo instalo elimino borro dejo llevo tomo termino preparo firmo agrego saco guardo compro llamo explico muestro acepto acompaño disfruto cocino lavo apago prendo subo abro escribo vendo leo rompo meto pongo traigo hago digo miro escucho estudio pinto dibujo cuento corrijo anoto',
  table.filter(a => a.own && a.b.endsWith('o') && verbs.has(a.b.slice(0, -1) + 'ar') && a.vs.every(v => cls(v)[0] === 'E')));
teach('cebolla cebollas zanahoria zanahorias tomate tomates queso pollo carne jamón arroz lechuga patata patatas papas verdura verduras calabaza espinaca choclo batata harina', [amb.get('papa')]);
teach('incluso', [amb.get('aun')]);
const W = new Float32Array(1 << BITS), G = new Float32Array(1 << BITS).fill(0.1), NF = 20, idx = new Int32Array(NF * 2 * 8), MASK = (1 << BITS) - 1;
const X = new Int32Array(NF), DOT = 0, Q = 1, EX = 2, COMMA = 3, OPEN = 5, UNK = 8, S = new Int32Array(500); let sn = 0; let mark = -1;
let seed = 12345; const rnd = () => (seed = Math.imul(seed, 1103515245) + 12345 | 0, (seed >>> 8) / 16777216);
const h = i => HB[i];
function features(i, full, end, open) {
  const at = j => j < 0 || j >= sn ? DOT : S[j], p1 = i > 0 ? S[i - 1] : DOT, stop = p1 <= EX, p2 = stop ? DOT : at(i - 2), p3 = stop || p2 <= EX ? DOT : at(i - 3), p4 = stop || p2 <= EX || p3 <= EX ? DOT : at(i - 4);
  let n1 = at(i + 1); if (n1 <= EX) n1 = DOT; let n2 = !full ? UNK : n1 === DOT ? DOT : at(i + 2); if (n2 <= EX) n2 = DOT;
  const P1 = HB[p1 <= EX ? DOT : p1], P2 = HB[p2 <= EX ? DOT : p2], P3 = HB[p3 <= EX ? DOT : p3], P4 = HB[p4 <= EX ? DOT : p4], N1 = HB[n1], N2 = HB[n2], E = full ? HB[end] : HB[UNK], sp = HS[p1 <= EX ? DOT : p1], s1 = HS[n1];
  X[0] = 1; X[1] = mix(P1, 1); X[2] = mix(N1, 2); X[3] = mix(P2, 3); X[4] = mix(N2, 4); X[5] = mix(mix(P2, P1), 5); X[6] = mix(mix(N1, N2), 6); X[7] = mix(mix(P1, N1), 7); X[8] = mix(E, 8); X[9] = mix(mix(E, P1), 9);
  X[10] = mix(sp, 10); X[11] = mix(s1, 11); X[12] = mix(mix(sp, s1), 12); X[13] = open ? 13 : 113; X[14] = mix(P3, 14); X[15] = mix(P4, 14); X[16] = mix(mix(P1, s1), 16); X[17] = mix(mix(sp, N1), 17); X[18] = mix(mix(E, N1), 18); X[19] = mix(mix(P2, N1), 19);
}
const sc = new Float64Array(8);
function score(a) {
  let max = a.own ? 0 : -1e9; const c = a.cand;
  for (let v = 0; v < c.length; v++) { let s = 0, o = v * NF * 2; const [x, y] = c[v]; for (let k = 0; k < NF; k++) { const p = mix(x, X[k]) & MASK, q = mix(y, X[k]) & MASK; idx[o++] = p; idx[o++] = q; s += W[p] + W[q]; } sc[v] = s; if (s > max) max = s; }
  let z = a.own ? Math.exp(-max) : 0; for (let v = 0; v < c.length; v++) z += sc[v] = Math.exp(sc[v] - max); for (let v = 0; v < c.length; v++) sc[v] /= z;
}
const POR = id.get('por'), QUE = id.get('qué'), PORQUE = id.get('porqué');   // "por qué" también se escribe pegado: así aprende a separarlo
const pick = ({ pairs, n }) => { let r = rnd() * n; for (const a of pairs) if ((r -= a.n) <= 0) return a; return pairs.at(-1); };   // a cada par, según cuánto aparece
const susp = new Map();   // oración -> lugar de la palabra que parece sin su tilde (-1 si hay varias)
function walk(split, each, plain) {
  for (let i = 0, at = 0; i < tok.length;) {
    at = i;
    const sp = Math.min(2, -1 - tok[i++]); let j = i; while (j < tok.length && tok[j] >= 0) j++;
    if (split === null || sp === split) {
      const dirt = plain ? undefined : susp.get(at); if (dirt !== undefined && (split === 2 || dirt === -1)) { i = j; continue; }
      const fullMode = plain || rnd() < .5, noOpen = !plain && rnd() < (fullMode ? .1 : .7), noComma = !plain && rnd() < .3; sn = 0; mark = -1;
      for (let k = i; k < j; k++) { const t = tok[k]; if (noOpen && (t === OPEN || t === 6) || noComma && t === COMMA) continue; if (k === dirt) mark = sn; if (t === POR && tok[k + 1] === QUE && k + 1 < j && !plain && rnd() < .5) { S[sn++] = PORQUE; k++; continue; } S[sn++] = t; }
      let end = DOT, open = false; if (fullMode) for (let k = 0; k < sn; k++) if (S[k] <= EX) { end = S[k]; break; }
      for (let k = 0; k < sn; k++) { const t = S[k]; if (t <= EX) { open = false; if (fullMode) { end = DOT; for (let m = k + 1; m < sn; m++) if (S[m] <= EX) { end = S[m]; break; } } continue; } if (t === OPEN) open = true; if (mark >= 0 && mark !== k) continue; if (A[t] >= 0) each(k, table[A[t]], L[t] - 1, fullMode, end, open, at); if (split === 2 && like.has(t)) each(k, pick(like.get(t)), -1, fullMode, end, open, at); }
    }
    i = j;
  }
}
// MS: 2026-12-23: un rasgo visto una sola vez no enseña nada, y cómo termina la última vuelta depende del orden. Lo primero se saltea y de lo segundo queda el promedio:
// con los mismos errores, un 25 % menos de tildes sin poner.
const seen = new Uint8Array(1 << BITS), sum = new Float32Array(1 << BITS); let sums = 0;
walk(2, (k, a, y, full, end, open) => { if (a.n > CAP && rnd() > CAP / a.n) return; features(k, full, end, open); for (const c of a.cand) for (const one of c) for (const x of X) { const p = mix(one, x) & MASK; if (seen[p] < 2) seen[p]++; } });
const t0 = Date.now();
for (let ep = -2; ep < EPOCHS; ep++) {
  let loss = 0, m = 0;
  walk(2, (k, a, y, full, end, open) => {
    if (a.n > CAP && rnd() > CAP / a.n) return;
    features(k, full, end, open); score(a); const c = a.cand; loss -= Math.log(Math.max(1e-9, y < 0 ? 1 - c.reduce((s, _, v) => s + sc[v], 0) : sc[y])); if (++m % 1e5 === 0 && ep === EPOCHS - 1) { W.forEach((w, i) => { sum[i] += w; }); sums++; }
    for (let v = 0; v < c.length; v++) { const g = sc[v] - (v === y ? 1 : 0); if (Math.abs(g) < 1e-3) continue; for (let o = v * NF * 2, e = o + NF * 2; o < e; o++) { const p = idx[o]; if (seen[p] < 2) continue; G[p] += g * g; W[p] -= .12 * g / Math.sqrt(G[p]); } }
  });
  console.log('vuelta', ep, 'descartadas', susp.size, 'ejemplos', m, 'pérdida', (loss / m).toFixed(4), ((Date.now() - t0) / 1000 | 0) + ' s');
  // Muchos textos se olvidan tildes. Las dos primeras vueltas los delatan: esas oraciones no enseñan.
  if (ep < 0) { susp.clear(); walk(null, (k, a, y, full, end, open, at) => { if (y >= 0) return; features(k, full, end, open); score(a); for (let v = 0; v < a.cand.length; v++) if (sc[v] > (ep < -1 ? .85 : .75)) susp.set(at, susp.has(at) ? -1 : at + 1 + k); }, true); W.fill(0); G.fill(.1); }
}
for (let i = 0; i < W.length; i++) W[i] = Math.max(-127, Math.min(127, Math.round(sum[i] / sums * 20))) / 20;   // como quedan guardados: de a un byte
// Medición en oraciones que no se usaron para aprender: a partir de qué seguridad acierta cada par.
// clean: solo Tatoeba, que está mejor escrito; en el resto, muchos "errores" son tildes que se olvidó el texto.
for (const a of table) { a.val = a.vs.map(() => []); a.clean = a.vs.map(() => []); a.pos = a.vs.map(() => 0); }
const TAT = +fs.readFileSync(`${C}/tatoeba.txt`, 'utf8');
walk(0, (k, a, y, full, end, open, at) => { const tat = at < TAT; if (tat && y >= 0) a.pos[y]++; if (!tat && a.n > 400000 && rnd() > 400000 / a.n) return; features(k, full, end, open); score(a); let b = 0; for (let v = 1; v < a.cand.length; v++) if (sc[v] > sc[b]) b = v; if (sc[b] > .5) (tat ? a.clean : a.val)[b].push(b === y ? sc[b] : -sc[b]); });
fs.writeFileSync(`${C}/pesos.bin`, Buffer.from(Int8Array.from(W, x => Math.round(x * 20)).buffer));
fs.writeFileSync(`${C}/dudosas.json`, JSON.stringify(table.map(a => ({ b: a.b, own: a.own, rare: a.rare, vs: a.vs, n: a.n, nb: a.nb, k: a.k, pos: a.pos, val: a.val.map(l => l.map(x => +x.toFixed(4))), clean: a.clean.map(l => l.map(x => +x.toFixed(4))) }))));
fs.writeFileSync(`${C}/directas.json`, JSON.stringify([...direct]));
