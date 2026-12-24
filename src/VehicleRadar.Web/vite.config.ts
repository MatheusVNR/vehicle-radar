import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const target = process.env.RADAR_API_URL || 'http://localhost:5080'
const proxy = Object.fromEntries(['/api', '/health', '/openapi'].map(path => [path, { target, changeOrigin: true }]))

export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: { proxy },
  preview: { proxy },
})
