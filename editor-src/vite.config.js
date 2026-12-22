import { defineConfig } from 'vite';
import { fileURLToPath } from 'node:url';

// Builds one classic (IIFE) script plus one stylesheet, so the editor page
// works when loaded from file:// inside WebView2 (ES modules would be blocked).
export default defineConfig({
  // Library mode leaves process.env.NODE_ENV in dependencies; the WebView has no `process`.
  define: { 'process.env.NODE_ENV': JSON.stringify('production') },
  build: {
    outDir: fileURLToPath(new URL('../src/ProjectsManager/EditorAssets', import.meta.url)),
    emptyOutDir: false,
    cssCodeSplit: false,
    assetsInlineLimit: 100_000_000,
    lib: {
      entry: fileURLToPath(new URL('./src/main.js', import.meta.url)),
      name: 'PmEditor',
      formats: ['iife'],
      fileName: () => 'editor.js',
      cssFileName: 'editor',
    },
  },
});
