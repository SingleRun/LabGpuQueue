import { defineConfig } from 'vite'
export default defineConfig({
  build: {
    target: 'es2022', cssCodeSplit: false, assetsInlineLimit: 1000000,
    rollupOptions: { output: { entryFileNames: 'app.js', assetFileNames: 'app.[ext]' } }
  }
})
