import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  define: { __DEMO_MODE__: JSON.stringify(false) },
  server: {
    proxy: {
      '/api': {
        target: 'https://localhost:7214',
        changeOrigin: true,
        // El certificado local de desarrollo de ASP.NET Core puede ser autofirmado.
        secure: false,
      },
    },
  },
})
