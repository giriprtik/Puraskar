// Writes ../extension/ird-fill.js from the same fill-in code the phone and Mac apps use (src/lib/ird.ts),
// so the browser extension never drifts from the app. Run: node scripts/build-extension.mjs
import { build } from 'esbuild';
import { writeFileSync } from 'fs';
const out = await build({ entryPoints: ['src/lib/ird.ts'], bundle: true, format: 'esm', write: false, platform: 'neutral',
  external: ['@capacitor/core'], logLevel: 'silent' });
const code = out.outputFiles[0].text;
const src = code.slice(code.indexOf('function injected('), code.indexOf('\nvar buildScript') > 0 ? code.indexOf('\nvar buildScript') : code.indexOf('\nconst buildScript'));
if (!src.startsWith('function injected(')) throw new Error('fill-in function not found');
writeFileSync('../extension/ird-fill.js',
  '// Generated from client/src/lib/ird.ts by client/scripts/build-extension.mjs. Do not edit by hand.\n' +
  '// Runs on prize.ird.gov.np: fills the bill form from window.__bbValues and watches for the 12-digit coupon.\n' +
  src.trim() + '\ninjected(window.__bbValues);\n');
console.log('extension/ird-fill.js written');
