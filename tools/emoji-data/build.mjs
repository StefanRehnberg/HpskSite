// Bygger wwwroot/js/emoji-sv.json: emojibiblioteket som chattens reaktioner öppnar med "…" (laddas först då, aldrig med sidan).
// Källa: emojibase-data (Unicode 16, svenska namn och sökord). Bara grundformerna: hudtonsvarianter tas inte med (de gör filen tre gånger så stor och väljaren enklare utan dem).
// Serverns regel för vad som får lagras som reaktion (ChatReactionRules) är EN enda regel för allt som är en emoji, så den läser inte den här filen.
import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const here = path.dirname(fileURLToPath(import.meta.url));
const read = f => JSON.parse(readFileSync(path.join(here, 'node_modules', 'emojibase-data', 'sv', f), 'utf8'));
const data = read('data.json');   // data.json (inte compact.json) bär emojins version och emojins färgform (med variantväljare där det behövs)

// emojibase-grupperna 0 och 3-9 (grupp 2 är komponenter: hudtoner och hårdelar, inte emojis att välja).
const GROUPS = [
  [0, 'smileys', 'Smileys & känslor'], [1, 'people', 'Människor & kropp'], [3, 'animals', 'Djur & natur'], [4, 'food', 'Mat & dryck'],
  [5, 'travel', 'Resor & platser'], [6, 'activities', 'Aktiviteter'], [7, 'objects', 'Objekt'], [8, 'symbols', 'Symboler'], [9, 'flags', 'Flaggor'],
];

const out = { v: '16.0.3', groups: [] };
let total = 0;
for (const [g, key, name] of GROUPS) {
  // [emoji, namn, sökord, Unicode-version]: versionen låter webbläsaren dölja det den inte kan rita (ett äldre typsnitt visar annars en tom ruta).
  const items = data.filter(e => e.group === g && e.emoji).sort((a, b) => a.order - b.order)
    .map(e => [e.emoji, e.label, (e.tags || []).join(' '), e.version]);
  total += items.length;
  out.groups.push({ k: key, n: name, i: items });
}
const file = path.join(here, '..', '..', 'src', 'HpskSite', 'wwwroot', 'js', 'emoji-sv.json');
writeFileSync(file, JSON.stringify(out), 'utf8');
console.log(`emoji-sv.json: ${total} emojis i ${out.groups.length} grupper, ${(JSON.stringify(out).length / 1024).toFixed(0)} KB`);
