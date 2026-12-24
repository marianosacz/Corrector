// MS: 2026-12-24: verbo con pronombres pegados: "sígame", "súbelo", "pasámelo", "mandándoselo", "juntémonos". El diccionario trae pocos, y los que faltaban pasaban a otra palabra ("subelo" a "suelo").
// Devuelve, para las que alguien usó y las de verbos comunes, si son de vos y si llevan dos pronombres.
const TIL = { a: 'á', e: 'é', i: 'í', o: 'ó', u: 'ú' }, bare = w => w.replace(/[áéíóú]/g, c => 'aeiou'['áéíóú'.indexOf(c)]);
const ONE = ['me', 'te', 'se', 'nos', 'lo', 'la', 'los', 'las', 'le', 'les'], IT = ['lo', 'la', 'los', 'las'];
const TWO = [...['me', 'te', 'se', 'nos'].flatMap(a => IT.map(b => a + b)), 'sele', 'seles'], ODD = ['seme', 'sete', 'senos', 'teme', 'tenos'];

// Dónde está cada sílaba: la posición de la vocal que llevaría la tilde.
export function peaks(w) {
  const v = [];
  for (let i = 0; i < w.length; i++) {
    if (!/[aeiouáéíóúü]/.test(w[i])) continue;
    if (w[i] === 'u' && i && /[qg]/.test(w[i - 1]) && /[eiéí]/.test(w[i + 1] ?? '')) continue;   // "que", "gui"
    const last = v.at(-1);
    if (last && last.end === i - 1) {
      const a = w[last.at], b = w[i], strong = c => /[aeoáéó]/.test(c), hard = c => /[íú]/.test(c);
      if (!(strong(a) && strong(b)) && !(hard(a) && strong(b)) && !(strong(a) && hard(b))) { if (strong(b) || !strong(a)) last.at = i; last.end = i; continue; }
    }
    v.push({ at: i, end: i });
  }
  return v.map(x => x.at);
}
export function attach(base, tail, times) {
  const p = peaks(base), said = [...base].findIndex(c => /[áéíóú]/.test(c)), k = said >= 0 ? p.indexOf(said) : /[aeiouns]$/.test(base) ? Math.max(0, p.length - 2) : p.length - 1;
  const at = p[k], after = p.length - 1 - k + times, plain = bare(base);
  const hiatus = said >= 0 && /[íú]/.test(base[said]) && /[aeo]/.test((base[said - 1] ?? '') + (base[said + 1] ?? ''));   // "reíte", "envíelo"
  return (after >= 2 || hiatus ? plain.slice(0, at) + TIL[plain[at]] + plain.slice(at + 1) : plain) + tail;
}

// MS: 2026-12-24: las terceras personas del presente, que también son orden: "sube" y "manda" (tú), "suba" y "mande" (usted), "subamos" (nosotros).
// Se arman desde cada verbo, porque una misma palabra puede ser de dos: "venda" es de vendar y de vender.
const WILD = [[/hacer$/, 'hace haga'], [/facer$/, 'face faga'], [/decir$/, 'dice diga'], [/tener$/, 'tiene tenga'], [/venir$/, 'viene venga'], [/poner$/, 'pone ponga'], [/salir$/, 'sale salga'], [/valer$/, 'vale valga'], [/traer$/, 'trae traiga'], [/caer$/, 'cae caiga'], [/oír$/, 'oye oiga'], [/reír$/, 'ríe ría'], [/caber$/, 'cabe quepa'], [/^saber$/, 'sabe sepa'], [/^ver$/, 've vea'], [/^oler$/, 'huele huela'], [/^ir$/, 'va vaya'], [/^ser$/, '- sea']];
const LAST = '(?=[^aeiouáéíóúü]*$)', stem = (s, ir) => [...new Set([s, ...[['e', 'ie'], ['o', 'ue'], ['go', 'güe'], ['u', 'ue'], ['i', 'ie'], ...(ir ? [['e', 'i'], ['o', 'u']] : []), ['i', 'í'], ['u', 'ú']].map(([x, y]) => s.replace(new RegExp(x + LAST), y))])];
const hardE = s => s.replace(/(gu|c|z|g)$/, m => ({ gu: 'gü', c: 'qu', z: 'c', g: 'gu' })[m]);
const beforeA = s => /c$/.test(s) ? [s.slice(0, -1) + 'z', s.slice(0, -1) + 'zc'] : /g$/.test(s) ? [s.slice(0, -1) + 'j'] : /u$/.test(s) ? [s + 'y'] : [s];
export function thirds(v, forms) {
  const ok = x => forms.has(x) && forms.has(x + 'n'), w = WILD.find(([r]) => r.test(v)), ir = /[ií]r$/.test(v), ar = v.endsWith('ar');
  if (w) { const [i, s] = w[1].split(' ').map(x => v.replace(w[0], x)); return { tu: ok(i) ? [i] : [], ud: ok(s) ? [s] : [], we: [s.replace(/ía$/, 'ia') + 'mos'].filter(x => forms.has(x)) }; }
  let t = v.slice(0, -2), u = ''; if (!ar && /[gq]u$/.test(t)) { t = t.slice(0, -1); u = 'u'; }   // "seguir", "delinquir"
  const all = stem(t, ir), sub = s => ar ? [hardE(s) + 'e'] : u ? [s.replace(/q$/, 'c') + 'a'] : beforeA(s).map(x => x + 'a');
  const tu = all.flatMap(s => ar ? [s + 'a'] : [s + u + 'e', ...(/u$/.test(s) && !u ? [s + 'ye'] : [])]).filter(ok), ud = all.flatMap(sub).filter(ok);
  const mine = (ir ? [t.replace(new RegExp('e' + LAST), 'i'), t.replace(new RegExp('o' + LAST), 'u')].filter(s => s !== t) : []).concat(t).flatMap(sub).map(x => x + 'mos').filter(x => forms.has(x));
  return { tu, ud, we: mine.slice(0, 1) };
}
// Un verbo en -ar que no está en ningún diccionario ("tercerizar"), con todos sus tiempos; alt es la otra raíz, si cambia ("precalient").
export function conjugar(v, alt) {
  const t = v.slice(0, -2), a = alt ?? t, all = [v, ...'ás á amos aba abas ábamos aban aste ó aron ando ado ada ados adas ara aras áramos aran ase ases ásemos asen ará arás aremos arán aré aría arías aríamos arían'.split(' ').map(e => t + e), ...'é emos'.split(' ').map(e => hardE(t) + e)];
  return [...new Set([...all, a + 'o', a + 'as', a + 'a', a + 'an', hardE(a) + 'e', hardE(a) + 'es', hardE(a) + 'en'])];
}

export default function pegados({ forms, verbs, freq, fresh = new Set() }) {
  const out = new Map(), n = w => Math.max(freq.get(w) ?? 0, fresh.has(w) ? 300 : 0);
  const put = (base, tails, times, floor, vos, from = base) => { for (const t of tails) { const x = attach(base, t, times), b = bare(x); if (n(from) >= floor || n(x) + n(b) > 0) out.set(x, { vos: vos || out.get(x)?.vos, two: times > 1 }); } if (times > 1) for (const t of ODD) { const x = attach(base, t, 2); if (n(x) + n(bare(x)) > 0) out.set(x, { vos: vos || out.get(x)?.vos, two: true }); }; };
  for (const v of new Set([...verbs, 'oír', 'desoír', 'reír', 'sonreír', 'freír', 'ver', 'dar', 'ir', 'ser'])) {
    const t = v.slice(0, -2), k = v.at(-2);
    if (!/^([is]r|ser)$/.test(v)) { put(t + (TIL[k] ?? k), ONE, 1, 50, true, v); put(t + (TIL[k] ?? k), TWO, 2, 300, true, v); }   // "pasame", "pasámelo"
    put(v, ONE, 1, 50); put(v, TWO, 2, 1000);
    for (const g of new Set([t + 'ando', t + 'iendo', t + 'yendo', t.replace(/e(?=[^eo]*$)/, 'i') + 'iendo', t.replace(/o(?=[^eo]*$)/, 'u') + 'iendo', t + 'endo', t.replace(/e$/, 'i') + 'endo'])) if (forms.has(g)) { put(g, ONE, 1, 100); put(g, TWO, 2, 1000); }
    if (v === 'dar') continue;
    const { tu, ud, we } = thirds(v, forms);
    for (const w of tu) { put(w, ONE.filter(c => c !== 'se'), 1, 300); put(w, TWO.filter(c => c !== 'sele' && c !== 'seles'), 2, 3000); }
    for (const w of tu) for (const c of ONE) if (out.has(attach(w, c, 1))) { const x = attach(t + (TIL[k] ?? k), c, 1); if (!out.has(x)) out.set(x, { vos: true }); }   // donde vale "rállalo" vale "rallalo"
    for (const w of ud) for (const x of [w, w + 'n']) { put(x, ONE.filter(c => c !== 'te'), 1, 300, false, w); put(x, TWO.filter(c => !c.startsWith('te')), 2, 3000, false, w); }
    for (const w of we) ours(w);
  }
  for (const w of 'dé den di haz pon ten ven sal ve mantén detén contén obtén retén sostén compón propón supón dispón expón repón opón impón deshaz rehaz'.split(' ')) { put(w, /^d[eé]/.test(w) ? ONE : ONE.filter(c => c !== 'se'), 1, 100); put(w, TWO, 2, 300); }   // "dise" es "dice"
  // "hagámoslo", "juntémonos", "digámoselo".
  function ours(w) { put(w, [...IT, 'le', 'les', 'te'], 1, 300); const p = attach(w, 'nos', 1), y = p.slice(0, -4) + 'nos', z = p.slice(0, -4); if (n(w) >= 300 || n(y) + n(bare(y)) > 0) out.set(y, {}); for (const c of IT) { const q = z + 'se' + c; if (n(q) + n(bare(q)) > 0 || n(w) >= 5000) out.set(q, {}); } }
  ours('vamos'); ours('demos');
  return out;
}
