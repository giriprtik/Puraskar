// Copies the BillBox web app (src/BillBox.Api/wwwroot) into www/ so it ships inside the phone app.
// Keeps your www/config.js (the server address) if it already exists.
import { cpSync, existsSync, readFileSync, rmSync, writeFileSync, mkdirSync, readdirSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const src = join(here, '..', '..', 'src', 'BillBox.Api', 'wwwroot');
const out = join(here, '..', 'www');
const cfgPath = join(out, 'config.js');
const keep = existsSync(cfgPath) ? readFileSync(cfgPath, 'utf8') : null;

mkdirSync(out, { recursive: true });
for (const f of readdirSync(out)) rmSync(join(out, f), { recursive: true, force: true });
cpSync(src, out, { recursive: true });

writeFileSync(cfgPath, keep ?? [
  '// Address of your BillBox server, as seen from the phone.',
  '// Same Wi-Fi: your computer\'s IP, e.g. "http://192.168.1.185:5080". Android emulator: "http://10.0.2.2:5080".',
  '// You can also change it inside the app: Me → Server.',
  'window.BILLBOX_SERVER = "http://192.168.1.185:5080";',
  ''].join('\n'));
console.log('Copied web app to www/ (server: ' + (readFileSync(cfgPath, 'utf8').match(/BILLBOX_SERVER\s*=\s*"([^"]*)"/)?.[1] ?? '?') + ')');
