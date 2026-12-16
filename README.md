# Factura Clara (FacturaFlow)

Factura Clara, denominada FacturaFlow en el código y en el repositorio, es un prototipo de facturación multiempresa desarrollado como Trabajo Fin de Grado del **Grado en Ingeniería Informática de la Universidad Internacional de La Rioja (UNIR)**. Permite ensayar el ciclo de facturación de pequeñas empresas y autónomos, desde la preparación de borradores hasta la consulta de facturas emitidas.

**Autor:** Javier Navas (2026). **Licencia:** [MIT](LICENSE).

## Alcance del prototipo

- Registro de cuenta y empresa, inicio de sesión, contexto de organización y permisos por membresía.
- Gestión de ficha de empresa, clientes, productos, versiones de reglas fiscales y series.
- Borradores, emisión transaccional, rectificativas, anulaciones y descarga de PDF basados en los datos fijados al emitir.
- Plan BASIC inicial con 50 emisiones por mes natural y ampliaciones gratuitas de cuota. Los borradores no consumen cuota.
- Importación CSV/XLSX para crear borradores, con resultados por operación, deduplicación por organización e historial compartido entre sus usuarios autorizados.
- Canonicalización y SHA-256 versionados; sellado de nuevos eventos de auditoría, facturas al emitir y relaciones de rectificación/anulación. Los históricos no se rellenan retroactivamente.

El frontend usa **React, TypeScript y Vite**. El backend usa **ASP.NET Core sobre .NET 10**, **Entity Framework Core y Npgsql con PostgreSQL 17**. La autorización de la API deriva la organización de la identidad autenticada y su membresía. PostgreSQL aplica políticas de seguridad por fila (RLS) como control adicional.

## Requisitos

- .NET 10 SDK.
- Node.js 20 desde 20.19.0 o Node.js 22.12.0 en adelante, según el lockfile de Vite, y npm.
- PostgreSQL 17 y `psql` para ejecutar el prototipo completo. Antes de aprovisionar, comprueba la versión del servidor y la del cliente según la guía de instalación.
- Windows PowerShell 5.1 para las pruebas PostgreSQL/RLS nativas. Su lanzador busca PostgreSQL 17 en `C:\Program Files\PostgreSQL\17\bin`.

Consulta la [guía de instalación en Windows](scripts/README-INSTALACION.md) para preparar el equipo.

## Compilar desde un clon limpio

Desde la raíz del proyecto:

~~~powershell
dotnet restore backend/TFG.sln
dotnet build backend/TFG.sln --no-restore
Push-Location frontend
npm ci
npm run build
Pop-Location
~~~

## Configurar y ejecutar en local

1. **Prepara PostgreSQL 17 en una instalación local destinada a la evaluación.** Para una instalación nueva, ejecuta [`01-create-roles-and-database.sql`](scripts/01-create-roles-and-database.sql) como administrador con `psql`, conectado a `postgres`. El script crea los roles y asigna a `tfg_owner` la propiedad de `tfg_facturacion` y del esquema `public`. Solicita de forma interactiva las contraseñas de `tfg_runtime` y `tfg_migrator`. Este paso se realiza una sola vez en un clúster que todavía no tenga esos roles ni esa base.

   ~~~powershell
   psql -X -W -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5432 -U postgres -d postgres -f scripts/01-create-roles-and-database.sql
   ~~~

2. **Configura las credenciales locales.** Ejecuta `.\scripts\Configure-LocalCredentials.ps1` e introduce las contraseñas anteriores. El script guarda la de la API en User Secrets y la del migrador en `TFG_MIGRATIONS_PASSWORD` del usuario de Windows. Abre una nueva terminal para que el migrador reciba esa variable. Desde la raíz del proyecto, configura el destino de la API con estos valores de ejemplo para la instalación local:

   ~~~powershell
   dotnet user-secrets set "Database:Host" "127.0.0.1" --project backend/TFG.Api/TFG.Api.csproj
   dotnet user-secrets set "Database:Port" "5432" --project backend/TFG.Api/TFG.Api.csproj
   dotnet user-secrets set "Database:Name" "tfg_facturacion" --project backend/TFG.Api/TFG.Api.csproj
   dotnet user-secrets set "Database:Username" "tfg_runtime" --project backend/TFG.Api/TFG.Api.csproj
   ~~~

   Las variables `Database__*` de la sesión prevalecen sobre User Secrets. Guarda las contraseñas fuera de Git.

3. **Comprueba el destino y prepara el esquema.** El preflight exige que `tfg_owner` sea propietario de la base y de `public`. Configura el destino en la nueva terminal y compruébalo antes de ejecutar `migrate-development`. Aplica después los permisos de ejecución con [`02-harden-runtime.sql`](scripts/02-harden-runtime.sql). La API no aplica migraciones al arrancar.

   Si ya tienes una base, conserva sus propietarios y revisa cualquier discrepancia que indique el preflight. Las migraciones cambian el esquema y el script de endurecimiento modifica privilegios. Ejecútalos únicamente sobre la base local destinada a la evaluación.

   ~~~powershell
   $env:TFG_MIGRATOR_MODE = 'development'
   $env:TFG_MIGRATOR_HOST = '127.0.0.1'
   $env:TFG_MIGRATOR_PORT = '5432'
   $env:TFG_MIGRATOR_DATABASE = 'tfg_facturacion'
   $env:TFG_MIGRATOR_USERNAME = 'tfg_migrator'
   $env:TFG_MIGRATOR_EFFECTIVE_ROLE = 'tfg_owner'
   dotnet run --project backend/TFG.Migrator --no-launch-profile -- preflight
   ~~~

   Solo si el preflight confirma el destino y devuelve un resultado apto:

   ~~~powershell
   dotnet run --project backend/TFG.Migrator --no-launch-profile -- migrate-development
   if ($LASTEXITCODE -ne 0) { throw 'No se pudo preparar el esquema.' }
   psql -X -W -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5432 -U postgres -d tfg_facturacion -f scripts/02-harden-runtime.sql
   ~~~

4. **Inicia la API y el frontend.** Ejecuta la API desde la raíz y deja esa terminal abierta:

   ~~~powershell
   dotnet run --project backend/TFG.Api --launch-profile https
   ~~~

   En otra terminal, desde la raíz:

   ~~~powershell
   Set-Location frontend
   npm run dev
   ~~~

   Abre [http://localhost:5173](http://localhost:5173) y usa **Crear cuenta y empresa** con datos ficticios. El proxy de Vite dirige `/api` a la API HTTPS local en el puerto `7214`. Si falta el certificado local de desarrollo, créalo con `dotnet dev-certs https`.

Para evaluar solo la interfaz de importación con respuestas ficticias, ejecuta `npm run dev:mock` desde `frontend/`. Este modo funciona sin la API y PostgreSQL.

## Instalación nueva y actualización

El inventario actual contiene **17 migraciones**, con este orden final:

- 15: `20261123083747_AddImportBatchInitiatedByUserId`.
- 16: `20261124083217_AddAuditEventIntegrity`.
- 17: `20261124125202_AddInvoiceIntegrity`.

Para una **instalación nueva**, sigue el aprovisionamiento y el preflight independiente descritos arriba, antes de `migrate-development` y SQL 02. SQL 01 crea roles y base: no debe repetirse sobre una instalación existente.

Para **actualizar una instalación existente**, conserva sus credenciales y propietarios. Detén la API, verifica la copia de seguridad con tu procedimiento habitual y contrasta el destino y el historial antes de autorizar cambios. `migrate-development` incorpora el preflight que admite un prefijo conocido y aplica las migraciones pendientes en esa misma ejecución; no es una simulación ni una consulta de solo lectura. El comando `preflight` independiente exige un esquema inicialmente vacío y no sustituye esa comprobación de actualización. No inicies esta API sobre un esquema anterior a la migración 17. No regeneres las migraciones ni uses los ensayos históricos como mecanismo de actualización.

## Validación de esta integración (2026-12-16)

Comprobaciones ejecutadas desde el worktree de publicación:

- Backend: seis proyectos compilados, cero errores y una advertencia preexistente xUnit2031 en la prueba de importaciones concurrentes.
- Suite sin PostgreSQL: **431/431**, cero fallos y cero omisiones. Incluye las pruebas específicas de instalación conservadas de la publicación; no debe compararse directamente con las 359 del desarrollo anterior.
- Frontend: compilación correcta, lint correcto y **48/48**, sin fallos ni omisiones.
- Windows PowerShell **5.1.22621.6133**: parser correcto y comprobador integral estático con **45 casos en memoria**, incluidos 17 de clasificación TLS.

El **16 de diciembre de 2026** se completó la validación automatizada de la integración desde una sesión habitual de Windows PowerShell 5.1:

| Campaña | Resultado |
|---|---|
| PostgreSQL/RLS | 29/29 |
| Persistencia canónica | 4/4 |
| Migración histórica 14→15 | 1/1 |
| Integridad de auditoría | 1/1 |
| Integridad de facturas | 1/1 |
| Preflight y aplicación de 17 migraciones | Superada |
| Instalación integral | Superada |
| TLS-01 y limpieza de recursos temporales | Superadas |

Los cinco TRX suman **36 pruebas**, sin fallos ni omisiones. La instalación integral verificó las 17 migraciones, la segunda ejecución sin pendientes, los privilegios y RLS, 15 comprobaciones HTTP, Data Protection, cierre ordenado y limpieza. TLS-01 acreditó la desaparición del contenedor CNG observado antes del cierre. El resumen registró `Overall: SUPERADA`, `SourceUnchanged: true` y `LocalReferencesUnchanged: true`. No se ejecutó la prueba opcional de pérdida de sesión.

Estos resultados corresponden a la integración anterior a la adaptación del coordinador para clones normales. Esa nueva versión supera sus comprobaciones estáticas, pero requiere una ejecución integral real antes de considerarse definitivamente validada. Los lanzadores secundarios y el código funcional conservan la versión ensayada. Las pruebas no certifican seguridad de producción ni completan las funcionalidades pendientes del prototipo.

Comandos sin base de datos, desde la raíz:

~~~powershell
dotnet build backend/TFG.sln --no-restore --disable-build-servers -p:UseSharedCompilation=false -nodeReuse:false
dotnet test backend/TFG.Tests/TFG.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName!~PostgresRlsIntegrationTests"
powershell.exe -NoProfile -File .\scripts\Test-FullInstallationStaticChecks.ps1
Push-Location frontend
npm run build
npm run lint
npm test
Pop-Location
~~~

Las campañas PostgreSQL se seleccionan por separado y cada ejecución crea un clúster nuevo. Ejecutarlas únicamente tras comprobar los requisitos de aislamiento y la disponibilidad de CIM en esa sesión:

~~~powershell
powershell.exe -NoProfile -File .\scripts\Test-RlsInNativePostgres.ps1
powershell.exe -NoProfile -File .\scripts\Test-RlsInNativePostgres.ps1 -VerifyCanonicalPersistence
powershell.exe -NoProfile -File .\scripts\Test-RlsInNativePostgres.ps1 -VerifyImportInitiatorMigration
powershell.exe -NoProfile -File .\scripts\Test-RlsInNativePostgres.ps1 -VerifyAuditIntegrity
powershell.exe -NoProfile -File .\scripts\Test-RlsInNativePostgres.ps1 -VerifyInvoiceIntegrity
powershell.exe -NoProfile -File .\scripts\Test-MigratorPreflightInNativePostgres.ps1 -ApplyMigrations
~~~

Los recuentos esperados son 29, 4, 1, 1 y 1, respectivamente. El ensayo histórico avanza de 14 a 15; no acredita el esquema final 17. El lanzador de preflight aplica las 17 y comprueba la repetición sin pendientes en otro clúster. La instalación integral se ha adaptado al mismo inventario; su opción de pérdida de sesión retira temporalmente la última entrada, exige un prefijo de 16 y restaura exactamente el historial de 17, sin reutilizar el destino histórico 14→15.

### Repetir la validación mediante un único comando

Desde la raíz de un clon del repositorio o del worktree que se desea validar, en Windows PowerShell 5.1:

~~~powershell
powershell.exe -NoProfile -File .\scripts\Test-PublicIntegration.ps1 -ConfirmValidation
~~~

El coordinador identifica la raíz Git a partir de su ubicación y comprueba que coincide con la raíz de los componentes del proyecto. Registra el commit actual y la rama, o detached HEAD, sin exigir nombres o SHA fijos. Admite un clon limpio y un worktree con cambios pendientes, con staging vacío. Comprueba los archivos necesarios, PowerShell, PostgreSQL 17, SDK .NET 10, CIM y `Get-NetTCPConnection`. Compila el backend, restaurando sus dependencias si es necesario, y ejecuta el comprobador estático; después encadena las campañas RLS (29), canónica (4), histórica (1), auditoría (1), facturas (1), preflight con 17 migraciones e instalación integral. Se requiere acceso a NuGet para una primera restauración sin caché. Cada lanzador conserva su clúster independiente y sus comprobaciones de identidad, puertos y limpieza. No necesita contraseñas habituales. La opción de pérdida de sesión permanece desactivada.

La secuencia se detiene ante un fallo o una limpieza no acreditada. El coordinador no detiene procesos ni elimina recursos por su cuenta. Su informe `validation-summary.json` queda en `artifacts/diagnostics/public-integration-<identificador>/`, previa comprobación de su exclusión de Git; incluye commit, rama o detached HEAD, estados inicial y final del árbol, inventarios SHA-256, referencias locales, resultados, códigos, rutas de evidencias y el resultado TLS separado del funcional. Los cambios de archivos, HEAD o referencias durante la ejecución impiden declarar el éxito. No conserva la salida íntegra de los procesos. Los TRX saneados y el informe integral siguen siendo generados por sus lanzadores originales. El directorio exacto se muestra al terminar.

`-StaticChecksOnly` ejecuta únicamente 55 comprobaciones en memoria, incluidas las simulaciones de ramas, detached HEAD, integridad de archivos, referencias y exclusión de informes, sin crear recursos ni iniciar procesos. La ejecución integral real del coordinador adaptado sigue pendiente; las simulaciones no sustituyen esa evidencia. No deben ejecutarse dos validaciones integrales simultáneamente.

## Pruebas PostgreSQL y RLS

Desde la raíz, después de restaurar las dependencias, ejecuta en Windows PowerShell 5.1:

~~~powershell
.\scripts\Test-RlsInNativePostgres.ps1
~~~

El lanzador crea un clúster descartable bajo `%LOCALAPPDATA%`, con credenciales temporales y un puerto dinámico en `127.0.0.1` distinto de `5432` y `55432`. Verifica la identidad del clúster antes de aprovisionar y de ejecutar las migraciones, aplica los permisos de prueba y verifica el recuento de casos antes de detener y limpiar la instancia. El procedimiento usa PostgreSQL nativo.

### Evidencias históricas en PostgreSQL 17 temporal

- **Integración RLS (17 de noviembre de 2026).** 27 pruebas ejecutadas y superadas, con 0 fallidas y 0 omitidas. El clúster temporal se detuvo y su directorio se eliminó.
- **Migraciones.** `Test-MigratorPreflightInNativePostgres.ps1 -ApplyMigrations` superó el preflight y aplicó las 14 migraciones disponibles. La segunda ejecución no encontró migraciones pendientes. Se verificaron la estructura, RLS y los propietarios.
- **Aprovisionamiento inicial.** `Test-TemporaryPostgresStartup.ps1 -ConfirmStartup -VerifyInitialProvisioning` ejecutó el archivo real `scripts/01-create-roles-and-database.sql`. Se verificó que la base `tfg_facturacion` y el esquema `public` pertenecen a `tfg_owner`, así como los atributos, las membresías y los privilegios efectivos. El clúster temporal se detuvo y se eliminó.

### Verificación integral histórica de instalación

La ejecución del **21 de noviembre de 2026**, con Windows PowerShell 5.1, .NET SDK 10.0.403 y PostgreSQL 17.11, superó la compilación de API, migrador y cliente de verificación desde una copia temporal sin `bin` ni `obj`; el aprovisionamiento SQL 01; el preflight; las 14 migraciones; una segunda ejecución sin pendientes; y SQL 02 con su matriz de privilegios y comprobaciones RLS. También superó las **15 comprobaciones HTTP** de HTTPS, autenticación, antifalsificación y operaciones básicas de clientes, el aislamiento de Data Protection y el cierre ordenado de la API.

Se acreditaron la detención de PostgreSQL temporal, la retirada del directorio propio y del PFX, y la desaparición del contenedor de clave privada CNG observado antes del cierre (TLS-01). Esta evidencia corresponde a esa ejecución; no garantiza el resultado de futuras ejecuciones ni de otros proveedores criptográficos. La prueba opcional de pérdida de sesión no se ejecutó.

Para repetirla, desde la raíz, en una sesión habitual de Windows PowerShell 5.1 con acceso a CIM y con los requisitos anteriores disponibles:

~~~powershell
.\scripts\Test-FullInstallationInNativePostgres.ps1 -ConfirmInstallationVerification
~~~

El lanzador crea un clúster nuevo y aislado en un puerto dinámico de loopback, excluye `5432` y `55432` y comprueba su identidad antes de operar. Adapta únicamente las dos solicitudes interactivas de contraseña de SQL 01 para automatizar las credenciales temporales; no modifica el SQL original. Inicia la API en `InstallationVerification`, con HTTPS y Data Protection temporales, y retira sus recursos cuando puede acreditar su identidad y finalización. Si hay incertidumbre, conserva los recursos e informa del motivo. Los informes locales quedan en `artifacts/diagnostics/` y no se publican.

La prueba integral no compila ni valida visualmente el frontend y no equivale a descargar un clon nuevo desde GitHub. Sigue pendiente comprobar ese recorrido completo, incluido `npm ci`, la compilación y el arranque del frontend desde el clon publicado. Tampoco sustituye la campaña RLS independiente (actualmente 29 casos) ni demuestra el cumplimiento completo de todos los requisitos funcionales.

La suite verifica RLS en el clúster temporal con el rol de ejecución de la aplicación. Los privilegios de la instancia de desarrollo requieren su propia verificación.

## Límites

- No están implementados el verificador público de integridad, el encadenamiento de registros, el sellado persistente de importaciones ni la administración completa de usuarios en la interfaz. Una huella no es una firma electrónica ni acredita autoría o cumplimiento normativo.
- El alcance fiscal es parcial. La selección de la versión de reglas es explícita y las fechas de referencia no seleccionan una versión automáticamente.
- La importación crea borradores y registra resultados por operación. No hay reanudación automática de lotes interrumpidos.
- El flujo de suscripción pertenece al prototipo y funciona sin pagos reales.
- Los PDF reproducen los datos fijados al emitir. El proyecto no acredita cumplimiento fiscal integral.

Consulta el [inventario funcional](docs/INVENTARIO_CUMPLIMIENTO_RF.md) y la [matriz de trazabilidad](docs/MATRIZ_TRAZABILIDAD.md) para ver el alcance y las evidencias del proyecto.

## Licencia

El código original de FacturaFlow se publica bajo la [licencia MIT](LICENSE), con Javier Navas como titular. Las dependencias y los recursos de terceros conservan sus propias licencias; MIT no se extiende a ellos.

La API referencia **QuestPDF 2026.9.2** mediante NuGet. Su archivo `LICENSE.md` incluye la guía de selección y la licencia Community, versión 3.0 de 6 de julio de 2026. Community es una licencia comercial de código disponible (*source-available*), no MIT ni una licencia abierta aprobada por OSI. Permite gratuitamente el aprendizaje y la evaluación individual, supuesto del desarrollo y evaluación de este TFG. La categoría de instituciones académicas tiene condiciones específicas y no se deduce solo de que un proyecto sea universitario. Cada usuario debe comprobar su elegibilidad para otros usos conforme a la [guía oficial](https://www.questpdf.com/license/guide.html) y a la [licencia Community](https://www.questpdf.com/license/community.html) aplicable a la versión utilizada. La publicación incluye la referencia NuGet y el código propio que la utiliza, sin incorporar el código fuente ni los binarios de QuestPDF.
