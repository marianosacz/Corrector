// Paso 1: expande es_AR con sus reglas, le suma el voseo que falta y las frecuencias. Uso: node lexico.mjs <carpeta de lo bajado>
import fs from 'fs'; import { VERBS } from './listas.mjs';
const D = process.argv[2], read = f => fs.readFileSync(`${D}/${f}`, 'utf8').split(/\r?\n/);
const roots = [], rules = new Map(), chars = s => [...s.replace(/️/g, '')];   // hay indicadores que son emojis
for (const l of read('es_AR/es_AR.dic').slice(1)) { const [w, f = ''] = l.split(/\s/)[0].split('/'); if (w) roots.push([w, chars(f)]); }
for (const l of read('es_AR/es_AR.aff')) {
  const p = l.split(/\s+/); if (!/^[SP]FX$/.test(p[0]) || p.length < 5) continue;
  const sfx = p[0] === 'SFX', flag = chars(p[1])[0], [add, cont = ''] = p[3].split('/'), cut = p[2] === '0' ? '' : p[2];
  const r = { sfx, cut, add: add === '0' ? '' : add, cont: chars(cont), cond: p[4] === '.' ? null : new RegExp(sfx ? p[4] + '$' : '^' + p[4]) };
  (rules.get(flag) ?? rules.set(flag, []).get(flag)).push(r);
}
const freq = new Map(); for (const l of read('frec/es_full.txt')) { const i = l.indexOf(' '); if (i > 0) freq.set(l.slice(0, i), +l.slice(i + 1)); }
const forms = new Set();
const apply = (w, r) => r.cond && !r.cond.test(w) || !(r.sfx ? w.endsWith(r.cut) : w.startsWith(r.cut)) ? null
  : r.sfx ? w.slice(0, w.length - r.cut.length) + r.add : r.add + w.slice(r.cut.length);
// MS: 2026-12-23: qué puede ser cada palabra (1 sustantivo, 2 adjetivo o participio, 4 verbo conjugado, 8 suelta, sin plural ni femenino: "quién", "hola", "crisis"): "¿esta almohada sirve?" y "¿esta va?" no llevan tilde.
const kinds = new Map(), be = (w, k) => kinds.set(w, kinds.get(w) | k);
for (const [root, flags] of roots) {
  const verb = /[aeií]r$/.test(root) && flags.some(f => 'REIX'.includes(f)), kind = verb ? 0 : flags.includes('G') ? 2 : flags.includes('S') ? 1 : 8; be(root, kind);
  for (const f of flags) for (const r of rules.get(f) ?? []) { const x = r.sfx && apply(root, r); if (x) be(x, verb ? 'REIX'.includes(f) ? /(ndo|se|[rd])$/.test(x) ? 0 : 4 : f === 'D' ? 2 : 0 : 'GS'.includes(f) ? kind : 0); }
  const grow = (w, fl, depth) => {
    forms.add(w); if (depth > 1) return;
    for (const f of fl) for (const r of rules.get(f) ?? []) if (r.sfx) { const x = apply(w, r); if (x) grow(x, r.cont, depth + 1); }
  };
  const before = forms.size; grow(root, flags, 0);
  // Los prefijos multiplican por miles: solo entran las formas que alguien usó.
  const pre = flags.flatMap(f => rules.get(f) ?? []).filter(r => !r.sfx);
  if (pre.length) { const own = new Set([root]); const g = (w, fl, d) => { own.add(w); if (d > 1) return; for (const f of fl) for (const r of rules.get(f) ?? []) if (r.sfx) { const x = apply(w, r); if (x) g(x, r.cont, d + 1); } }; g(root, flags, 0);
    for (const w of own) for (const r of pre) { const x = apply(w, r); if (x && freq.has(x)) forms.add(x); } }
}
console.log('formas', forms.size, 'raíces', roots.length);
// Voseo: presente e imperativo, solo y con pronombres (es_AR no trae podés, probalo ni revisalo).
// MS: 2026-12-23: también los que cambian la raíz (sugerir, sugiriendo), los que llevan prefijo (desinstalar) y los de listas.mjs (mergear): sin ellos "sugerime" parecía un error y "desinstalalo" pasaba a la forma de tú.
const OWN = new Set(VERBS.map(v => v.replace(/(se|me)$/, '')));
const gerund = w => { const t = w.slice(0, -2); return [t, /[ei]r$/.test(w) ? t.replace(/[eo](?=[^eo]*$)/, c => c === 'e' ? 'i' : 'u') : t].some(s => ['ando', 'iendo', 'yendo', 'endo'].some(e => forms.has(s + e))); };   // "mujer" y "taller" no son verbos
const verbs = [...new Set([...forms, ...OWN])].filter(w => /^\p{Ll}{2,}[aei]r$/u.test(w) && !/^(ir|haber|soler)$/.test(w) && (OWN.has(w) || gerund(w)));
const PRON = ['me', 'te', 'lo', 'la', 'los', 'las', 'le', 'les', 'nos', 'se', ...['me', 'te', 'se', 'nos'].flatMap(a => ['lo', 'la', 'los', 'las', 'le'].map(b => a + b))];
const V = { a: 'á', e: 'é', i: 'í' }; let added = 0;
// MS: 2026-12-23: los de listas.mjs, también "logueo/logueó" y "testee/testeé": hacen falta para saber que dependen de la frase.
for (const v of OWN) if (/^[a-zñ]+ar$/.test(v)) { const t = v.slice(0, -2), q = t.replace(/c$/, 'qu').replace(/g$/, 'gu').replace(/z$/, 'c'); for (const x of [t + 'o', t + 'ó', q + 'e', q + 'é']) forms.add(x); }
for (const v of verbs) { const t = v.slice(0, -2), k = v.at(-2); if (!(kinds.get(t + V[k] + 's') & 3)) kinds.set(t + V[k] + 's', 4); for (const x of [t + V[k] + 's', t + V[k], ...(freq.get(v) > 50 || OWN.has(v) ? PRON.flatMap(p => [t + k + p, v + p]) : [])]) if (!forms.has(x)) { forms.add(x); added++; } }
console.log('voseo sumado', added);
for (const w of 'es son era eran eras fue fueron fui fuiste va van voy vas vamos iba iban da dan doy das hay ha han he has puede pueden puedo pueda puedan anda vi viste vio vimos vieron di dio dimos dieron sé dé dejá sos estás está están estoy estamos falta faltan'.split(' ')) kinds.set(w, 4);
// Los pasados irregulares están sueltos en el diccionario.
for (const t of 'hic hiz pud pus quis sup estuv anduv tuv hub vin traj dij conduj produj traduj redujo propus dispus compus supus mantuv obtuv detuv contuv retuv intervin previn'.split(' ')) for (const e of ['e', 'iste', 'o', 'imos', 'ieron', 'eron', 'iera', 'ieras', 'ieran', 'era', 'eran']) if (forms.has(t + e)) kinds.set(t + e, kinds.get(t + e) & 1 | 4);
// MS: 2026-12-23: y casi todo poder, estar, ser, ir, haber, dar, decir, andar, jugar, oler y soler: "esta estaba en oferta", "esta la podemos dejar".
for (const [w, k] of kinds) if ((k & 11) === 8 && /(r(ía[sn]?|íamos|[éá]|ás|án|emos)|aba[sn]?|[aeiáéí]mos|^(pod|hab|sol)ía[sn]?)$/.test(w) && !/trás$/.test(w)) kinds.set(w, 4);
for (const w of 'somos eres juega juegas juegan jugaste andas andan ando huele hueles huelen suele suelen cabe caben'.split(' ')) kinds.set(w, 4);
fs.writeFileSync(`${D}/cache/clases.txt`, [...kinds].filter(x => x[1] && freq.has(x[0])).map(x => x.join(' ')).join('\n'));
fs.writeFileSync(`${D}/cache/formas.txt`, [...forms].join('\n'));
fs.writeFileSync(`${D}/cache/verbos.txt`, verbs.join('\n'));
