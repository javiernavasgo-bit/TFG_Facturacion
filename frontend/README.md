# Frontend de FacturaFlow

Desde la raíz del repositorio:

```powershell
Set-Location frontend
npm ci
npm run dev
```

Para usar la aplicación completa, inicia la API HTTPS según el [README principal](../README.md). Desde `frontend/` también puedes compilar con `npm run build`, revisar el código con `npm run lint` y ejecutar las pruebas del frontend con `npm test`.

## Demostración local de importaciones

La demostración utiliza respuestas ficticias para recorrer importación, historial y detalle sin iniciar el backend ni conectarse a PostgreSQL.

```powershell
# Desde frontend/, con las dependencias ya instaladas.
npm run dev:mock
```

Abre `http://127.0.0.1:5173/`. La sesión aparece como `usuario-demo`; usa el panel verde para elegir un escenario y aplicarlo. Cada cambio reinicia la pantalla en Importar facturas. El selector permite probar importación correcta o parcial, rechazo estructural, procesamiento, historial vacío o paginado, lote inexistente y errores HTTP 401, 403, 413 y 500. Al seleccionar `Historial paginado`, abre Historial y prueba sus páginas; desde una fila abre el detalle y vuelve al historial.

El servidor mock intercepta todas las rutas `/api/*`; simula solo los contratos de cuenta y de importación definidos por el proyecto y devuelve 404 para cualquier otra ruta, sin reenviar llamadas a un backend. No lee ni conserva el contenido de los archivos subidos. El panel y su modo están desactivados en `npm run dev` y en `npm run build`; el modo mock usa una configuración Vite separada y no es activable por parámetros de URL.

Detén el servidor con `Ctrl+C` en la ventana de PowerShell.
