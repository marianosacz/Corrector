// Paso 4: dónde abre el ¿ o el ¡, aprendido de oraciones que ya lo traen. Uso: node signos.mjs <carpeta de lo bajado>
import fs from 'fs'; import { bare, hash, mix } from './comun.mjs';
const C = `${process.argv[2]}/cache`, BITS = 18, MASK = (1 << BITS) - 1, NF = 14;
const vocab = fs.readFileSync(`${C}/vocab.txt`, 'utf8').split('\n'), HB = Int32Array.from(vocab, w => hash(bare(w)));
const ASK = new Set('que como cuando donde adonde quien quienes cual cuales cuanto cuanta cuantos cuantas'.split(' ')), Q = Uint8Array.from(vocab, w => +ASK.has(bare(w)));
const buf = fs.readFileSync(`${C}/tok.bin`), tok = new Int32Array(buf.buffer, buf.byteOffset, buf.length / 4);
const W = new Float32Array(1 << BITS), G = new Float32Array(1 << BITS).fill(.1), X = new Int32Array(NF * 400), sc = new Float64Array(400);
let seed = 5; const rnd = () => (seed = Math.imul(seed, 1103515245) + 12345 | 0, (seed >>> 8) / 16777216);
const DOT = 0; const S = []; let sn = 0;
// Un lugar posible antes de cada palabra; S son las palabras y las comas de la oración, sin ¿ ¡.
function score(end) {
  let later = 0, max = -1e9; const E = end * 7919;
  for (let g = sn - 1; g >= 0; g--) {
    const at = j => j < 0 || j >= sn ? HB[DOT] : HB[S[j]], l1 = at(g - 1), l2 = at(g - 2), r1 = at(g), r2 = at(g + 1), r3 = at(g + 2), o = g * NF, first = +(g === 0), sep = g > 0 && (S[g - 1] === 3 || S[g - 1] === 4) ? 1 : 0;
    const word = S[g] > 4, place = first * 2 + sep; if (Q[S[g]]) later++;
    X[o] = mix(E + place, 1); X[o + 1] = mix(mix(r1, E), 2); X[o + 2] = mix(mix(r1, r2), 3 + E); X[o + 3] = mix(mix(l1, E), 4); X[o + 4] = mix(mix(l1, r1), 5 + E); X[o + 5] = mix(mix(l2, l1), 6 + E); X[o + 6] = mix(mix(r1, place), 7 + E);
    X[o + 7] = mix(place * 8 + Math.min(later, 3), 8 + E); X[o + 8] = mix(Math.min(sn - g, 9) * 8 + place, 9 + E); X[o + 9] = mix(Math.min(g, 9), 10 + E); X[o + 10] = mix(mix(mix(r1, r2), r3), 11 + E); X[o + 11] = mix(mix(l2, sep), 12 + E); X[o + 12] = mix(mix(at(0), Math.min(g, 4)), 13 + E); X[o + 13] = mix(mix(r1, Math.min(later, 2)), 14 + E);
    let s = word ? 0 : -1e6; if (word) for (let k = 0; k < NF; k++) s += W[X[o + k] &= MASK]; sc[g] = s; if (s > max) max = s;
  }
  let z = 0; for (let g = 0; g < sn; g++) z += sc[g] = Math.exp(sc[g] - max); for (let g = 0; g < sn; g++) sc[g] /= z;
}
function walk(train, each) {
  let split = 0, from = 0;
  const part = (a, b, end) => { let open = -1, n = 0; sn = 0; const drop = rnd() < .4, mark = end === 1 ? 5 : 6; for (let k = a; k < b; k++) { const t = tok[k]; if (t === 5 || t === 6) { n++; if (t === mark) open = sn; continue; } if (t === 3 && drop) continue; S[sn++] = t; } if (n === 1 && open >= 0 && open < sn && sn < 80) each(open, end); };
  for (let i = 0; i <= tok.length; i++) { const t = tok[i]; if (t === undefined || t < 0) { split = -1 - t; from = i + 1; } else if (t <= 2) { if (t > 0 && (split === 2) === train && (train || split === 0)) part(from, i, t); from = i + 1; } }
}
for (let ep = 0; ep < 3; ep++) { let n = 0, loss = 0; walk(true, (y, end) => { if (y === 0 && rnd() < .5 && sn < 6) return; score(end); n++; loss -= Math.log(Math.max(sc[y], 1e-9)); for (let g = 0; g < sn; g++) { const d = sc[g] - (g === y ? 1 : 0); if (Math.abs(d) < 1e-3) continue; for (let k = 0; k < NF; k++) { const p = X[g * NF + k]; G[p] += d * d; W[p] -= .12 * d / Math.sqrt(G[p]); } } }); console.log('vuelta', ep, n, (loss / n).toFixed(4)); }
for (let i = 0; i < W.length; i++) W[i] = Math.max(-127, Math.min(127, Math.round(W[i] * 20))) / 20;
const r = {}; walk(false, (y, end) => { score(end); let g = 0; for (let k = 1; k < sn; k++) if (sc[k] > sc[g]) g = k; for (const t of [.5, .6, .7, .8, .9]) { const o = r[(y ? 'medio ' : 'inicio ') + '?!'[end - 1] + ' ' + t] ??= { bien: 0, mal: 0, nada: 0 }; sc[g] < t ? o.nada++ : g === y ? o.bien++ : o.mal++; } });
console.log(r); fs.writeFileSync(`${C}/signos.bin`, Buffer.from(Int8Array.from(W, x => Math.round(x * 20)).buffer));
