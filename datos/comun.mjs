// Lo que tiene que dar igual acá y en Lexicon.cs.
const FROM = 'áéíóúüñ', TO = 'aeiouun';
export const bare = w => /[áéíóúüñ]/.test(w) ? w.replace(/[áéíóúüñ]/g, c => TO[FROM.indexOf(c)]) : w;
export const hash = w => { let h = 0x811c9dc5 | 0; for (let i = 0; i < w.length; i++) h = Math.imul(h ^ w.charCodeAt(i), 0x01000193); return h; };
export const mix = (a, b) => { let h = Math.imul(a ^ b, 0x5bd1e995); h ^= h >>> 15; return Math.imul(h, 0x27d4eb2f) ^ (h >>> 13); };
// Las tres últimas letras dicen mucho (género, tiempo del verbo); "ejecutándose" termina como cualquier gerundio.
export const tail = b => hash('~' + (b !== 'cuando' && /[ae]ndo([mts]e|nos|l[aeo]s?)$/.test(b) ? 'ndo' : b.slice(-3)));
