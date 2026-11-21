import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'
import { importMockPlugin } from './mock/viteMockPlugin.ts'

export default defineConfig({
  plugins: [react(), importMockPlugin()],
  define: { __DEMO_MODE__: JSON.stringify(true) },
  server: {
    host: '127.0.0.1',
    port: 5173,
    strictPort: true,
  },
})
