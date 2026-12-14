import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

// The build goes straight into the API's wwwroot: the server serves it to browsers,
// and mobile/scripts/copy-web.mjs copies it into the iOS/Android apps.
export default defineConfig({
  plugins: [react(), tailwindcss()],
  base: './',
  build: { outDir: '../src/BillBox.Api/wwwroot', emptyOutDir: true, chunkSizeWarningLimit: 1200 },
  server: { port: 5173, proxy: { '/api': 'http://localhost:5080', '/claim-pack': 'http://localhost:5080', '/pay': 'http://localhost:5080' } },
  test: { environment: 'node' },
});
