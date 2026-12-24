// MS: 2026-12-24: palabras que el diccionario no trae pero salen de una que sí: "pelotitas", "carísima", "civilizadamente", "subcategoría", "encriptación", "porristas". Solo las que alguien usó.
import { bare } from './comun.mjs';
const PRE = 'anti auto bi bio co contra des electro ex extra foto geo hidro hiper infra inter intra macro mega meta micro mini mono multi nano narco neo neuro pluri poli pos post pre pro pseudo psico radio re semi sobre socio sub super supra tele termo trans tri ultra vice video'.split(' ');
export default function derivados({ has, kinds, verbs, seen, skip, tails }) {
  const out = new Map(), V = new Set(verbs), known = w => has(w) || out.has(w), n = w => seen.get(w) ?? 0;
  // Si no se sabe qué es: "sonate" y "postee" son verbos; "cetogénica", no.
  const kind = w => tails.has(w) ? 4 : kinds.get(w) ?? (/[aei]d$/.test(w) && V.has(w.slice(0, -1) + 'r') || /[aeo]$/.test(w) && known(w + 'n') ? 4 : 1);
  const thing = w => known(w) && (kind(w) & 11) > 0, back = s => [s, s.replace(/qu$/, 'c'), s.replace(/gu$/, 'g'), s.replace(/c$/, 'z'), s.replace(/gü$/, 'gu')], TIL = { a: 'á', e: 'é', i: 'í', o: 'ó', u: 'ú' };
  const accent = new Map(); for (const w of seen.keys()) if (/[áéíóú]/.test(w) && has(w)) accent.set(bare(w), w);   // "exito" no es un diminutivo: es "éxito"
  const find = w => {
    let m, b;
    if (m = /^([^áéíóú]{2,}?)(e?c)?(it|ill)([oa])(s?)$/.exec(w)) { const [, s, c, k, e] = m; if (!/z$/.test(s)) {   // "trozito" está mal escrito
      if (n(w) < (k === 'it' ? 5 : 15)) return; if (c && (b = [s, s + 'e', s + e, s + 'é', s + 'a', s + 'o', s.replace(/c$/, 'z')].find(thing) ?? (accent.get(s) && thing(accent.get(s)) ? accent.get(s) : 0))) return [w, b];
      for (const x of back(s + (c ?? ''))) if (b = [x + e, x + 'o', x + 'a', x, x + 'e', x + 'os', x + 'as', x + 's'].find(y => y.length > 2 && thing(y) || accent.has(y) && !has(y) && thing(accent.get(y)))) return [w, b]; } }
    if (m = /^([^áéíóú]{3,})[ií]sim([oa])(s?)$/.exec(w)) { const s = m[1]; for (const x of [...back(s), s.replace(/bil$/, 'bl'), s.replace(/antiqu$/, 'antigu'), s.replace(/e(?=[^aeiou]*$)/, 'ie')]) if (b = [x + 'o', x + 'a', x + 'e', x].find(y => thing(y) || accent.has(y) && thing(accent.get(y)))) return [s + 'ísim' + m[2] + m[3], b]; }
    if (m = /^(.{3,})mente$/.exec(w)) { const s = m[1]; if (/[aelrzns]$/.test(s) && thing(s) && (!/a$/.test(s) || kinds.get(s) & 2 || !kinds.has(s) && known(s.slice(0, -1) + 'o'))) return [w, s]; }   // "culturamente" es "culturalmente" mal escrito
    if (m = /^(.{3,}?)(aci[oó]n|aciones|able|ables|ador|adora|adores|adoras)$/.exec(w)) if (n(w) >= 5 && back(m[1]).some(x => V.has(b = x + 'ar'))) return [m[1] + m[2].replace('cion', m[2] === 'acion' ? 'ción' : 'cion'), b];
    if (m = /^(.{2,}?)(ible|ibles|edor|edora|edores|edoras|idor|idora|idores|idoras)$/.exec(w)) if (n(w) >= 5 && (V.has(b = m[1] + 'er') || V.has(b = m[1] + 'ir'))) return [w, b];
    if (m = /^(?:in(?=[^bplrm])|im(?=[bpm])|i(?=l|rr))(.{3,}[ai]bles?(mente)?)$/.exec(w)) if (n(w) >= 5 && thing(b = m[1].replace(/^rr/, 'r'))) return [w, b];
    for (const p of PRE) if (w.startsWith(p)) { b = w.slice(p.length).replace(/^rr/, 'r'); if (/^r[^r]/.test(w.slice(p.length)) || b.length < (p.length < 4 ? 5 : 4)) continue; const inf = /[aei]r$/.test(b) && V.has(b);
      if (n(w) >= (p.length < 4 ? 8 : 5) && known(b) && (thing(b) || inf || /(ando|iendo|yendo)$/.test(b))) return [w, b]; if (inf && n(w) >= 5) V.add(w); }
    if (m = /^(.{3,}[aeiouáéó])s$/.exec(w)) if (n(w) >= 5 && known(b = m[1]) && kind(b) & 3) return [w, b];
    if (m = /^(.{2,})es$/.exec(w)) if (n(w) >= 5) for (const x of [m[1], m[1].replace(/c$/, 'z'), m[1].replace(/[aeiou](?=[ns]$)/, c => TIL[c])]) if (/[nrldzsj]$/.test(x) && !/[áéíóú].$/.test(m[1]) && known(x) && kind(x) & 3) return [w, x];
  };
  for (let k = 0; k < 2; k++) for (const w of seen.keys()) { if (w.length < 5 || w.length > 26 || !/^[a-záéíóúüñ]+$/.test(w) || known(w) || skip(w)) continue; const r = find(w); if (r && !known(r[0]) && !(accent.has(r[0]) && accent.get(r[0]) !== r[0])) out.set(r[0], r[1]); }
  return out;
}
