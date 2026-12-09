import react from '@vitejs/plugin-react'
import autoprefixer from 'autoprefixer'
import { defineConfig } from 'vite'

const api = process.env.VITE_API_TARGET ?? 'http://localhost:5274'

export default defineConfig({
  plugins: [react()],
  // vendor prefixes (e.g. -webkit-backdrop-filter for Safari < 18) come from the browserslist in package.json
  css: { postcss: { plugins: [autoprefixer()] } },
  server: {
    port: 5173,
    proxy: { '/api': api, '/media': api },
  },
  build: { outDir: 'dist' },
})
