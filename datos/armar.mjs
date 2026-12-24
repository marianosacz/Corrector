// Paso 5: junta todo en Assets/es.bin. Uso: node armar.mjs <carpeta de lo bajado> <es.bin>
import fs from 'fs'; import zlib from 'zlib'; import { bare } from './comun.mjs'; import pegados, { conjugar } from './pegados.mjs'; import derivados from './derivados.mjs'; import { LOCAL, TECH, VERBS, STEMS, FORCE, NAMES, NAMES2, GLUED, TECHADJ, GENTE, SHY, THINGS, ACTS, WORK } from './listas.mjs';
const [, , D, OUT] = process.argv, THING = 64, C = `${D}/cache`, rd = f => fs.readFileSync(`${C}/${f}`, 'utf8').split('\n');
const vocab = rd('vocab.txt'), id = new Map(vocab.map((w, i) => [w, i])), mayus = rd('mayus.txt').map(l => l.split(' ').map(Number));
const tb = fs.readFileSync(`${C}/tok.bin`), tok = new Int32Array(tb.buffer, tb.byteOffset, tb.length / 4), cnt = new Float64Array(vocab.length); for (const t of tok) if (t >= 0) cnt[t]++;
const full = new Map(); for (const l of fs.readFileSync(`${D}/frec/es_full.txt`, 'utf8').split('\n')) { const i = l.indexOf(' '); if (i > 0) full.set(l.slice(0, i), +l.slice(i + 1)); }
const g = w => full.get(w) ?? 0, F = w => g(w) / 10 + (cnt[id.get(w)] ?? 0), level = x => Math.min(255, Math.round(Math.log(1 + x * 10) * 12));
const person = new Set(GENTE), caps = new Set([...GENTE.map(w => w.replace('?', '')), ...vocab.filter((w, i) => { const [M, m] = mayus[i]; return M > 4 && M > m * 3 || M > 1 && !m; })]);
const ES = 1, EN = 2, DIRECT = 4, AMB = 8, NAME = 32, words = new Map(), flag = (w, f) => { if (/^[a-záéíóúüñ]{1,40}$/.test(w)) words.set(w, words.get(w) | f); };
const forms = new Set(rd('formas.txt')); for (const w of forms) if (w === w.toLowerCase()) flag(w, ES);
for (const w of LOCAL) flag(w, ES);
// MS: 2026-12-24: lo que es_AR no trae ("hotelería", "críptico", "planteos"), mirado palabra por palabra; con * van los nombres.
// Con + van los verbos nuevos en -ar, que se conjugan ("+tercerizar", "+precalentar/precalient").
const lines = fs.readFileSync(new URL('./palabras.txt', import.meta.url), 'utf8').split(/\r?\n/).filter(Boolean), more = lines.filter(w => w[0] === '*').map(w => { const [k, v] = w.slice(1).split('='); return [k, v ?? k[0].toUpperCase() + k.slice(1)]; });
const verbal = new Map(rd('clases.txt').map(l => l.split(' ')).map(([w, k]) => [w, +k])), twin = new Map(); for (const w of forms) { const b = bare(w); if (b !== w) twin.has(b) ? twin.get(b).push(w) : twin.set(b, [w]); }
const fresh = new Set(), newer = lines.filter(w => w[0] === '+').map(w => w.slice(1).split('/')); for (const [v, alt] of newer) for (const x of conjugar(v, alt)) if (!forms.has(x)) { forms.add(x); fresh.add(x); }
// MS: 2026-12-24: "surti", "ingeri" y "medi" salen en Wikipedia, pero son "surtí", "ingerí" y "medí" sin la tilde.
const all_ = new Set(lines), both = lines.filter(w => /^(cambi|tarif|diet)arias?$/.test(w) && !forms.has(w) && twin.has(w) && (forms.has(w.replace(/as?$/, 'o')) || all_.has(w.replace(/as?$/, 'o')))), lacking = lines.filter(w => /^[^*+]/.test(w) && bare(w) === w && !forms.has(w) && twin.has(w) && !both.includes(w) && !/^(solit[oa]s?|apanad[oa]s?|quiches|pudines|melo|erais|disteis|cian|provida|adecue)$/.test(w)); console.log('las dos', both.join(' ')); console.log('sin la tilde', lacking.length, lacking.map(w => w + '=' + twin.get(w).join('/')).join(' '));
const own = [...lines.filter(w => /^[^*+]/.test(w) && !lacking.includes(w)), ...fresh], verbs = [...new Set([...rd('verbos.txt'), ...newer.map(x => x[0])])];
for (const w of own) flag(w, ES);
// MS: 2026-12-24: y los verbos con pronombres. lexico.mjs dio por buenas "mandamelo" o "decirselo", sin tilde: dejan de serlo.
const tails = pegados({ forms, verbs, freq: full, fresh });
const flat = w => w.replace(/[áéíóú]/g, c => 'aeiou'['áéíóú'.indexOf(c)]);   // sin la tilde pero con la ñ: "ibañez"
for (const [x, { two }] of tails) { const b = flat(x); if (two && b !== x && forms.has(b) && !tails.has(b) && !LOCAL.includes(b) && !(verbal.get(b) & 3)) { words.delete(b); forms.delete(b); } }
for (const x of tails.keys()) flag(x, ES);
const seen = new Map([...full].filter(x => x[1] >= 3)); for (const l of fs.readFileSync(`${D}/frec/eswiki.txt`, 'utf8').split('\n')) { const i = l.indexOf(' '); if (i > 0) seen.set(l.slice(0, i), (seen.get(l.slice(0, i)) ?? 0) + +l.slice(i + 1)); }
const OUT_ = new Set(fs.readFileSync(new URL('./no-palabras.txt', import.meta.url), 'utf8').split(/\s+/)), made = derivados({ has: w => (words.get(w) & ES) > 0, kinds: new Map(rd('clases.txt').map(l => l.split(' ')).map(([w, k]) => [w, +k])), verbs, seen, tails, skip: w => OUT_.has(w) || caps.has(w) });
for (const x of made.keys()) { flag(x, ES); own.push(x); } if (process.env.HECHAS) fs.writeFileSync(process.env.HECHAS, [...made].map(([w, b]) => [w, b, seen.get(w) ?? 0, full.get(w) ?? 0].join('\t')).join('\n'));
for (const w of TECH) if (!LOCAL.includes(w)) flag(w, EN);
for (const v of new Set(VERBS)) {
  const t = v.replace(/(se|me)$/, '').slice(0, -2), k = v.replace(/(se|me)$/, '').at(-2); if (k !== 'a') continue; const q = t.replace(/c$/, 'qu').replace(/g$/, 'gu').replace(/z$/, 'c');
  for (const e of 'ar o as ás a á amos an aba abas ábamos aban aste ó aron ando ado ada ados adas ara aras áramos aran ará arás aremos arán aré aría arías aríamos arían arse arlo arla arlos arlas arme arte alo ala alos alas ame ate ándolo ándola ándose'.split(' ')) flag(t + e, ES);
  for (const e of 'é e es emos en'.split(' ')) flag(q + e, ES);
}
const isES = w => (words.get(w) & ES) > 0;
fs.readFileSync(`${D}/eng/en_50k.txt`, 'utf8').split('\n').forEach(l => { const [w, n] = l.split(' '); if (+n >= 150 && !(isES(w) && g(w) * 2 > +n)) flag(w, EN); });
// Lo que se vio escrito pero no está en ningún diccionario: no se da por bueno, pero cuenta en contra de cambiarlo.
for (const [w, n] of full) if (n >= 15 && !words.has(w)) flag(w, 0);
// Los que en medio de una oración van con mayúscula son nombres propios: no son errores ni dicen en qué idioma está la frase.
vocab.forEach((w, i) => { const [M, m] = mayus[i], name = M > 4 && M > m * 3 || M > 1 && !m; if (!words.has(w) && (cnt[i] >= 3 || name)) flag(w, name ? NAME : 0); });
for (const w of GENTE) if (!isES(w.replace('?', ''))) flag(w.replace('?', ''), NAME);
// Los nombres también se buscan sin la tilde, si así no son otra palabra.
// Los nombres de nombres.txt: el signo de cada renglón dice cuándo va con mayúscula (Engine.NameFits).
const listed = fs.readFileSync(new URL('./nombres.txt', import.meta.url), 'utf8').trim().split('\n').flatMap(l => { const at = l.indexOf(' '), m = l[0] === '=' ? '' : l.slice(0, at); return l.slice(at + 1).split('|').map(e => { const [a, b] = e.split('='); return [m + (b ? a : e).toLowerCase(), b ?? e]; }); });
const names = new Map(), pairs = new Map(), named = [...listed.filter(([k]) => !k.includes(' ')), ...NAMES, ...more], asIs = new Set(named.map(([k]) => k.replace(/^[~!@&%^*]*/, ''))); for (const [k, v] of [...listed.filter(([k]) => k.includes(' ')), ...NAMES2]) { const m = /^[~!@&%^*]*/.exec(k)[0], w = k.slice(m.length); pairs.set(w, m + v); pairs.set(bare(w), m + v); pairs.set(flat(w), m + v); }
for (const w of fs.readFileSync(new URL('./personas.txt', import.meta.url), 'utf8').split(/\s+/).filter(Boolean)) flag(w.toLowerCase(), 128);   // Person: nombres de pila
for (const [k, v] of named) { const m = /^[~!@&%^*]*/.exec(k)[0], w = k.slice(m.length); if (!m || m === '!' || !isES(w)) flag(w, NAME); names.set(w, m + v); for (const b of new Set([bare(w), flat(w)])) if (!asIs.has(b) && (!isES(b) || m && m !== '!')) { names.set(b, m + v); if (!isES(w)) flag(b, NAME); } }

for (const w of forms) if (w !== w.toLowerCase() && !isES(w.toLowerCase())) flag(w.toLowerCase(), NAME);
// Sin duda posible: una sola forma con tilde y la otra casi no se usa.
let nd = 0; const why = [];
for (const [b, v] of JSON.parse(fs.readFileSync(`${C}/directas.json`))) {
  if (FORCE[b] || person.has(b) || both.includes(b)) continue; const x = g(b), y = g(v), en = words.get(b) & EN, w = isES(b);
  // MS: 2026-12-24: "entende", "quere", "revestira" no son nada sin la tilde, aunque a los textos les falte casi siempre; "adecua" y "evacua" sí valen.
  const lost = !words.get(b) && (verbal.get(v) === 4 || /..(er|log|graf|nom|metr|pat|scop)ías?$|..[cs]ión$/.test(v)) && !/ñ|ú[aeo][ns]?$/.test(v) && b.length > 3;
  if (!lost && (w && !(y > 3 * x) || y === 0 && (x > 0 || en || b.length < 6) || x > y * (en ? .5 : 1.2))) { if (x > 300) why.push(b); if (process.env.INGLES && !w) console.log('ing', b, v, x, y, en ? 'EN' : ''); continue; }
  flag(v, DIRECT); nd++; if (process.env.INGLES && en) console.log('ing-ok', b, v, x, y);
}
// "apretas" o "podes" no son de tú (sería "aprietas", "puedes"): les falta la tilde de vos.
for (const inf of rd('verbos.txt')) { const m = STEMS.has(inf.slice(0, -2)) && /^(.*)([eo])([^aeiou]+)([aei])r$/.exec(inf); if (!m) continue; const k = m[4] === 'i' ? 'e' : m[4];
  for (const s of ['', 's']) { const b = inf.slice(0, -1) + s, v = inf.slice(0, -2) + { a: 'á', e: 'é', i: 'í' }[m[4]] + s, tu = m[1] + (m[2] === 'e' ? 'ie' : 'ue') + m[3] + k + s; if (m[4] !== 'i' && forms.has(v) && isES(tu) && F(tu) > 20 && F(b) < F(tu) / 20 && F(b) < 300 && !/[áéíóú]/.test(b)) { flag(v, DIRECT); if (F(b) > 3) why.push(v); } } }
for (const b in FORCE) { flag(FORCE[b], ES | DIRECT); }
for (const w of LOCAL) if (bare(w) !== w && !words.has(bare(w))) flag(w, DIRECT);
// La que falta es la tilde: va directo si sin ella no es otra palabra. Si pueden ser dos ("mandámelo", "mándamelo"), la de vos.
const FOREIGN = new Set('compostela domenica portela osela antero tupelo faria pelela vimanas mamela morelos campese oise veneta minosa batala ciela bardelas varese romanese senese carcano meese meelo meela ducos arta brana branas nique piron bua tarin garros salamo gomel labe chio currela requete megalodon hasani amiri cambon'.split(' '));
const sure = new Map(); for (const [x, { vos }] of [...own.map(w => [w, {}]), ...tails]) { const b = bare(x), o = sure.get(b); if (b !== x && !FOREIGN.has(b) && (forms.has(x) && !own.includes(x) || !twin.get(b)?.some(y => y !== x && !fresh.has(y))) && x !== 'párese' && !/^señ(ar|en?|es|aba[ns]?|an|o|ó|é)$/.test(x) && !(words.get(b) & (ES | EN | NAME)) && (!o || vos && !tails.get(o)?.vos || !tails.get(o)?.vos && F(x) > F(o))) sure.set(b, x); }
for (const x of sure.values()) flag(x, DIRECT);
if (process.env.DUDAS) console.log('DUDAS ' + [...sure].filter(([b, x]) => (full.get(b) ?? 0) >= 12 && (full.get(x) ?? 0) < (full.get(b) ?? 0) / 12).sort((p, q) => full.get(q[0]) - full.get(p[0])).map(([b, x]) => b + '>' + x + ' ' + full.get(b) + '/' + (full.get(x) ?? 0)).join(' | '));
for (const w of (process.env.TRAZA ?? '').split(' ').filter(Boolean)) console.log('traza', w, words.get(w), own.includes(w), JSON.stringify(tails.get(w)), made.get(w), forms.has(w));
console.log('propias', own.length, 'conjugadas', fresh.size, 'armadas', made.size, 'con pronombres', tails.size, 'con tilde directa', sure.size);
// Pares que dependen de la frase: la seguridad que hace falta sale de las oraciones apartadas de Tatoeba (clean).
// -ó y -é piden más, porque en un chat se escribe mucho más en primera persona ("llego", "dejo") que en esos textos.
const roots = new Set(fs.readFileSync(`${D}/es_AR/es_AR.dic`, 'utf8').split(/\r?\n/).map(l => l.split(/[\s/]/)[0]));
const T = {}, off = [], high = [], right = (l, t) => { const k = l.filter(x => Math.abs(x) >= t); return k.length < 25 ? 1 : k.filter(x => x > 0).length / k.length; };
for (const a of JSON.parse(fs.readFileSync(`${C}/dudosas.json`))) {
  if (FORCE[a.b] || person.has(a.b) || (LOCAL.includes(a.b) || TECH.includes(a.b)) && !['ma', 'te', 'papa', 'mama', 'toque', 'encargue', 'posteo'].includes(a.b)) continue;
  a.vs.forEach((v, i) => {
    if (v === 'aquéllo') return;
    if (/(a|ie)ra([sn]|mos)?$/.test(a.b) && /r[áé]([sn]|mos)?$/.test(v)) return;   // llegara/llegará: no se sabe ni leyendo la frase
    let t = /^[pm]a[pm]ás?$/.test(v) ? .92 : v.length > 2 && /[óé]$/.test(v) && !/^(qu|est)é$/.test(v) && !(v.endsWith('ré') && isES(v.slice(0, -1))) ? v.endsWith('ó') ? .97 : .92 : v === 'sí' ? .88 : v === 'mí' ? .85 : v === 'quién' ? .82 : a.own && /ñ/.test(v) && a.nb > a.n * .03 ? .95 : .8;   // "campana" y "campaña" son dos cosas; "ano", casi nunca
    // Las de preguntar y "sí" y "mí" no suben: mirados uno por uno, casi todos sus desacuerdos eran tildes que le faltaban al texto.
    while (t < .96 && !/^([ms]í|quién|quiénes|cu[áa][lnd][^ ]*|cómo|dónde|qué)$/.test(v) && right(a.clean[i], t) < .97) t += .02;
    // MS: 2026-12-23: un verbo en -ó o -é que no se puede creer queda igual, pidiendo 100: solo se toca donde la gramática no deja dudas (Fits, en Engine.cs).
    if (a.rare || SHY.includes(v) || right(a.val[i], t) < .7 && right(a.clean[i], t) < .97) { off.push(v); if (!a.own || !/..[óé]$/.test(v)) return; t = 1; } if (t > .92) high.push(v);
    if (a.own && /[óé]$/.test(v) && (roots.has(a.b) || a.b.endsWith('o') && isES(a.b + 's') || THINGS.includes(a.b)) && !ACTS.includes(a.b)) flag(a.b, THING);
    flag(v, AMB); T[v] = Math.round(t * 100);
  });
}
// MS: 2026-12-24: los pares de los demás verbos ("tercerizo", "tercerizó") casi no salen en los textos: también, solo donde la gramática no deja dudas.
let few = 0; const taken = new Set(Object.keys(T).map(bare)); for (const inf of verbs) if (inf.endsWith('ar')) { const s = inf.slice(0, -2), q = s.replace(/c$/, 'qu').replace(/g$/, 'gu').replace(/z$/, 'c'); for (const v of [s + 'ó', q + 'é']) if (isES(v) && isES(flat(v)) && T[v] === undefined && !off.includes(v) && v !== 'checó' && v !== 'novié' && !(words.get(v) & DIRECT) && !person.has(flat(v)) && !taken.has(bare(v)) && (v === 'bañó' || F(flat(v)) <= 2 * F(inf) + 30 && !['', ...'áéíóú'].some(c => c && [...flat(v)].some((x, k) => k < v.length - 1 && 'aeiou'['áéíóú'.indexOf(c)] === x && words.get(flat(v).slice(0, k) + c + flat(v).slice(k + 1)) & ES)))) { flag(v, AMB); T[v] = 100; few++; if (verbal.get(flat(v)) & 3 || v.endsWith('eó')) flag(flat(v), THING); } }   // "numeró" no: "numero" es "número"
for (const w of both) if (w.startsWith('cambi')) for (const v of twin.get(w)) { flag(v, AMB); T[v] = 1; }   // "la política cambiaria", "yo cambiaría"
console.log('de verbos poco usados', few); console.log('directas', nd, 'dejadas', why.length, why.slice(0, 60).join(' ')); console.log('dudosas', Object.keys(T).length, 'apagadas', off.join(' ')); console.log('muy exigentes', high.length, high.slice(0, 150).join(' '));
// Pegadas: los pares de palabras más usados, escritos sin el espacio, cuando eso no es otra palabra.
const top = [...cnt.keys()].sort((a, b) => cnt[b] - cnt[a]).slice(0, 3000), rank = new Int32Array(vocab.length).fill(-1); top.forEach((i, k) => { if (/^\p{L}+$/u.test(vocab[i])) rank[i] = k; });
const two = new Float64Array(9e6); for (let i = 1; i < tok.length; i++) if (tok[i] > 8 && tok[i - 1] > 8 && rank[tok[i]] >= 0 && rank[tok[i - 1]] >= 0) two[rank[tok[i - 1]] * 3000 + rank[tok[i]]]++;
const often = []; two.forEach((n, k) => { if (n >= 700) often.push([k, n]); });
const glued = new Map(); for (const [k, n] of often.sort((a, b) => b[1] - a[1])) { const a = vocab[top[Math.floor(k / 3000)]], b = vocab[top[k % 3000]], w = bare(a + b); if (w.length < 5 || a.length + b.length < 5 || b.length < 2 || words.get(w) || words.has(w) && F(w) > n / 100 || glued.has(w)) continue; glued.set(w, a + ' ' + b); }
for (const w of [...glued.keys()]) if (words.get(w) & (ES | EN)) glued.delete(w);
console.log('pegadas', glued.size, [...glued].slice(0, 120).map(x => x.join('=')).join(' | '));
// MS: 2026-12-24: "cañon" y "ñandu": con la ñ escrita no hay otra lectura, aunque "canon" y "nandu" existan.
{ const l = []; for (const [w, f] of words) if (f & ES && /ñ/.test(w) && flat(w) !== w && !isES(flat(w)) && words.get(bare(w)) & (ES | EN) && !(f & DIRECT) && !(glued.get(flat(w))?.search(/[áéíóú]/) > w.search(/[áéíóú]/))) { glued.set(flat(w), w); l.push(flat(w) + '=' + w); } console.log('con la ñ escrita', l.length, l.slice(0, 60).join(' ')); }
for (const [a, b] of GLUED) glued.set(a, b);
// MS: 2026-12-23: 1, sustantivo; 2, verbo conjugado; los dos si puede ser cualquiera ("compra"). Nunca si además es adjetivo. Mandan los textos: "triste" aparece después de "estaba", "almohada" y "nene" no; si no alcanzan, el diccionario.
const set = s => new Set(s.split(' ').map(w => id.get(w))), WAS = set('estaba estaban estoy estamos estar estuvo estuve estuvieron estará estarán estaría estaban están estén estando muy tan'), THE = set('la una su el un esa ese otra otro cada las los sus unas unos nuestra nuestro'), was = new Float64Array(vocab.length), the = new Float64Array(vocab.length);
for (let i = 1; i < tok.length; i++) if (tok[i] > 8) { if (WAS.has(tok[i - 1])) was[tok[i]]++; else if (THE.has(tok[i - 1])) the[tok[i]]++; }
const PEOPLE = new Set('mamá papá mama papa mismo misma mismos mismas otro otra otros otras primero primera segundo segunda tercero tercera último última único única propio propia mejor peor cualquiera todo toda poco poca mucho mucha solo sola'.split(' ')), kinds = new Map(rd('clases.txt').map(l => l.split(' ')).map(([w, k]) => [w, +k]));
for (const w of TECH) if (!kinds.has(w) && !TECHADJ.includes(w)) kinds.set(w, 1);   // "¿esta branch sirve?", pero "¿está online?"
for (const w of LOCAL) if (!kinds.has(w)) kinds.set(w, 2);   // los de acá, solo si los textos lo confirman
for (const w of 'compu compus bondi bondis finde findes guita piba pibas depto deptos facu cole coles'.split(' ')) kinds.set(w, 1);   // y estos, que los textos casi no traen
for (const w of 'queda tarda presenta intenta cansa acepta invita calienta afecta refleja choca precisa saluda quita entiendo'.split(' ')) kinds.set(w, 4);   // MS: 2026-12-23: el diccionario también los trae como adjetivos, que nadie usa
for (const w of ['tabla', 'tablas']) kinds.set(w, 1);
if (process.env.SUELTAS) console.log('sueltas', [...kinds].filter(([w, k]) => k & 8 && !was[id.get(w)] && the[id.get(w)] >= 10).sort((a, b) => the[id.get(b[0])] - the[id.get(a[0])]).map(x => x[0]).join(' '));
const kindOf = w => { const k = kinds.get(w), i = id.get(w), e = i === undefined ? 0 : was[i], d = i === undefined ? 0 : the[i]; if (!k || PEOPLE.has(w) || /^[A-ZÁÉÍÓÚ]/.test(names.get(w) ?? '') || e > 1 && e > (k === 4 ? cnt[i] / 100 : d / 50)) return 0; const noun = !e && d >= 10 && k !== 4; if (k & 2 && !noun || k & 8 && !(noun && /([aeiuáéíúx]sis|itis|us|ues|aguas|gafas|vacaciones|ajes|or|ón)$/.test(w)) || k !== 4 && d < 3 && /(ble|[aei]nte|al|ar|il|[aeio]z|or|ista|ense|és)s?$/.test(w)) return 0; return +(noun || (k & 1) > 0) | (k & 4) >> 1; };
// MS: 2026-12-24: los textos son casi todos de películas dobladas, donde "querés" y "avisame" casi no aparecen. Para elegir entre errores de tipeo, las de vos valen al menos un sexto que las de tú, y las del trabajo y los mensajes tienen un piso.
const floor = new Map(), up = (w, n) => { if (words.get(w) & ES && n > (floor.get(w) ?? 0)) floor.set(w, n); };
for (const inf of rd('verbos.txt')) {
  const m = /^(.*)([aei])r$/.exec(inf); if (!m) continue; const [, s, v] = m, e = v === 'i' ? 'e' : v, a = { a: 'á', e: 'é', i: 'í' }[v], best = l => Math.max(0, ...l.filter(isES).map(F));
  const turn = [s, s.replace(/e([^aeiou]*)$/, 'ie$1'), s.replace(/o([^aeiou]*)$/, 'ue$1'), s.replace(/u([^aeiou]*)$/, 'ue$1'), s.replace(/e([^aeiou]*)$/, 'i$1')];
  up(s + a + 's', best(turn.map(x => x + e + 's')) / 6); up(s + a, best([inf]) / 10);
  for (const c of ['me', 'lo', 'la', 'le', 'nos', 'te', 'los', 'las', 'les']) up(s + v + c, best([inf + c, ...turn.map(x => x.replace(/([aeiou])([^aeiou]*)$/, (_, y, z) => 'áéíóú'['aeiou'.indexOf(y)] + z) + e + c)]) / 3);
}
for (const w of WORK) up(w, 3000);
// MS: 2026-12-24: "pubico" es mucho más "público" mal tipeado que "púbico" sin tilde. Si la palabra es rara y una común queda a un error, no se le pone la tilde sola: decide la búsqueda de errores de tipeo.
const near = {}, rows = ['qwertyuiop', 'asdfghjkl', 'zxcvbnm']; rows.forEach((r, y) => [...r].forEach((c, x) => { near[c] = [[y, x - 1], [y, x + 1], [y - 1, x], [y - 1, x + 1], [y + 1, x - 1], [y + 1, x]].map(([a, b]) => rows[a]?.[b] ?? '').join(''); }));
const plain = new Map(), rare = []; for (const [w, f] of words) if (f & ES) plain.set(bare(w), (plain.get(bare(w)) ?? 0) + F(w));
for (const [w, f] of words) {
  const n = Math.max(.5, F(w), floor.get(w) ?? 0), b = bare(w), P = plain, L = b.length; if (!(f & DIRECT) || n > 300 || L < 4 || LOCAL.includes(w) || Object.values(FORCE).includes(w)) continue; let s = 0; const add = (x, p, i) => { if (x !== b) s += (P.get(x) ?? 0) * .02 * p * (i ? 1 : .14); };
  for (let i = 0; i <= L; i++) for (let c = 97; c < 123; c++) add(b.slice(0, i) + String.fromCharCode(c) + b.slice(i), .32 / (L + 1), i);
  for (let i = 0; i < L; i++) { add(b.slice(0, i) + b[i + 1] + b[i] + b.slice(i + 2), .25 / L, i); if (b[i] === b[i - 1]) add(b.slice(0, i) + b.slice(i + 1), .1 / L, i); for (const c of near[b[i]] ?? '') add(b.slice(0, i) + c + b.slice(i + 1), .04 / L, i); }
  if (s > n) { words.set(w, f & ~DIRECT); rare.push(b); }
}
console.log('raras cerca de una común', rare.length, rare.filter((_, i) => i % Math.ceil(rare.length / 150) === 0).join(' '));
for (const w of [...words.keys()]) if (OUT_.has(w) || /^(aquéllo|transtorn.*|requeté|cosío|ándara|aísa|cúrrela)$/.test(w)) words.delete(w);   // MS: 2026-12-24: están en alguna lista, pero están mal
// Formato: cantidad, y por palabra (en orden) letras compartidas con la anterior, largo del resto, seguridad, marcas, frecuencia, clase; después las letras, los textos y los pesos.
const list = [...words.keys()].sort((a, b) => a < b ? -1 : a > b ? 1 : 0), N = list.length, share = Buffer.alloc(N), len = Buffer.alloc(N), fl = Buffer.alloc(N), fr = Buffer.alloc(N), th = Buffer.alloc(N), kd = Buffer.alloc(N), rest = []; let prev = '';
list.forEach((w, i) => { let k = 0; while (k < w.length && k < prev.length && w[k] === prev[k]) k++; share[i] = k; len[i] = w.length - k; fl[i] = words.get(w); fr[i] = level(Math.max(F(w), floor.get(w) ?? 0)); th[i] = T[w] ?? 0; kd[i] = kindOf(w); rest.push(w.slice(k)); prev = w; });
const letters = Buffer.from(rest.join(''), 'latin1'), text = Buffer.from([[...glued].map(x => x.join('=')).join('|'), [...names].map(x => x.join('=')).join('|'), [...pairs].map(x => x.join('=')).join('|')].join('\n'), 'latin1');
const head = Buffer.alloc(12); head.writeInt32LE(N, 0); head.writeInt32LE(letters.length, 4); head.writeInt32LE(text.length, 8);
const W = fs.readFileSync(`${C}/pesos.bin`), M = fs.readFileSync(`${C}/signos.bin`);
const all = Buffer.concat([head, share, len, fl, fr, th, kd, letters, text, W, M]);
fs.writeFileSync(OUT, zlib.brotliCompressSync(all, { params: { [zlib.constants.BROTLI_PARAM_QUALITY]: 9, [zlib.constants.BROTLI_PARAM_LGWIN]: 24, [zlib.constants.BROTLI_PARAM_SIZE_HINT]: all.length } }));
console.log('sustantivos', kd.filter(x => x & 1).length, 'verbos', kd.filter(x => x & 2).length); console.log('palabras', N, 'sin comprimir', all.length, 'es.bin', fs.statSync(OUT).size, 'pesos en uso', W.filter(x => x).length);
