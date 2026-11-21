# Diseño técnico base

Este documento desarrolla criterios técnicos compatibles con la especificación funcional vigente v2.6. No sustituye sus requisitos ni convierte recomendaciones técnicas en decisiones aprobadas. La especificación v2.0 y la v1.139 se conservan como documentos históricos.

## Arquitectura
- Frontend: React con JavaScript/TypeScript según se cierre al crear el proyecto; preferir TypeScript salvo incompatibilidad justificada.
- Backend: ASP.NET Core Web API sobre .NET 10.
- Autenticación funcional del prototipo: ASP.NET Core Identity, según v2.6. Los detalles técnicos de cookies/sesiones, CSRF, almacenamiento de credenciales e invalidación siguen pendientes.
- Persistencia: EF Core + proveedor Npgsql.
- Datos: PostgreSQL con políticas RLS para aislamiento multiempresa.
- Integración: API REST documentada; Swagger/OpenAPI en desarrollo.
- Arquitectura por capas y despliegue inicial local. No introducir microservicios.

## Herramientas de desarrollo
- Windows 11 actualizado.
- Git for Windows.
- Visual Studio Code.
- .NET 10 SDK.
- Node.js LTS y npm.
- PostgreSQL estable soportado por la versión elegida de Npgsql.
- Extensiones VS Code recomendadas en `.vscode/extensions.json`.
- EF Core CLI instalado como herramienta .NET cuando se necesite.

## Criterios de datos y seguridad
- Todas las entidades de negocio multiempresa deben tener relación explícita con la empresa propietaria o derivarla mediante una relación protegida.
- Usar restricciones únicas e índices para reforzar reglas de negocio.
- Definir transacciones para emisión de factura, numeración, snapshot, registro de auditoría y hash.
- El contexto de empresa se deriva de identidad y membresía autorizada; no se confía en un tenant ID enviado por el navegador.
- Configurar RLS y probarla con el rol real de la aplicación, no solo como superusuario.
- No afirmar que RLS está probada hasta ejecutar pruebas negativas entre empresas.

## Entregables técnicos esperados
1. Solución backend y frontend con instrucciones de ejecución.
2. Configuración segura mediante variables de entorno o secretos locales no versionados.
3. Migraciones iniciales de PostgreSQL.
4. Pruebas unitarias y de integración.
5. Pruebas de aislamiento multiempresa y RLS.
6. Contrato OpenAPI.
7. Registro de decisiones y matriz de trazabilidad.
