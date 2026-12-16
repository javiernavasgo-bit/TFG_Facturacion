# Matriz de trazabilidad inicial

## Lectura de las evidencias históricas (integración 2026-12-16)

Los apartados fechados describen el estado de aquella revisión, no el estado actual de una base de datos. La publicación integrada contiene 17 migraciones y las pruebas de historial, canonicalización, auditoría, facturas e importación concurrente. Los resultados del desarrollo y de la instalación pública anterior no se atribuyen automáticamente a esta integración. Las nuevas comprobaciones y sus límites se indican en el README. No se consulta ni actualiza la base habitual durante esta integración.

## Registro histórico del desarrollo posterior

## RF09-3A — sellado empresarial (2026-11-24)

- **RF-04/RF-05/RF-09; RNF-03/RNF-04:** `InvoiceIntegritySealer`, integración en `InvoicesController` y migración `20261124125202_AddInvoiceIntegrity`. Históricos sin backfill, borradores sin sello, relaciones y documentos consolidados protegidos por las reglas de inmutabilidad existentes.
- **Evidencia ejecutada:** compilación sin errores ni advertencias y 359/359 pruebas sin PostgreSQL, sin fallos ni omisiones; 11 casos nuevos del auxiliar. TRX local: `artifacts/diagnostics/rf09-3a/rf09-3a-unit.trx`.
- **Pruebas incorporadas, aún no ejecutadas:** transición 16→17 con históricos, obligatoriedad, formato, inmutabilidad y RLS en `PostgresRlsIntegrationTests.InvoiceIntegrity.cs`; ampliaciones de emisión, rectificación, anulación, rollback, idempotencia y recomputación desde otro contexto en la suite existente; adaptación de PG-CAN-04 sin modificar el contrato. Campaña independiente `-VerifyInvoiceIntegrity` con 1 caso agrupado, manteniendo las campañas previas.
- **Límite:** CIM deniega identificar procesos en este entorno. No se ejecutan PostgreSQL ni migraciones aquí y no se declara RF09-3A completada. Quedan pendientes las campañas aisladas y su limpieza acreditada; no hay autorización de despliegue a la base habitual ni de RF09-3B.

## RF09-2C — revisión integral y cierre técnico (2026-11-24)

- **Veredicto:** RF09-2 lista con condiciones pendientes para el despliegue: destino/historial comprobados en una futura intervención autorizada, copia verificada con el procedimiento existente y parada/arranque coordinados. No es una autorización para aplicar la migración.
- **Evidencia nueva:** compilación sin errores/advertencias y 348/348 pruebas sin PostgreSQL (0 fallidas, 0 omitidas), incluidas 32 de sellado, 57 de RF09-1, 4 de deduplicación y 59 unitarias del migrador. Informe: `artifacts/diagnostics/rf09-2c/general.trx`.
- **Evidencia reutilizada:** las cuatro campañas TRX de RF09-2B (34 casos PostgreSQL distintos), sus 18 escenarios, las 18 comparaciones PG-CAN y las tres etapas del migrador descritas abajo. No se suman de nuevo los subgrupos ni se repite PostgreSQL sin una causa concreta.
- **Corrección menor:** README distingue el preflight independiente de instalación inicial del preflight interno de `migrate-development`. Este último admite historial conocido y aplica pendientes; no es un modo público de comprobación sin escritura. No cambia código, permisos ni políticas.
- **Límites:** la evidencia se refiere al entorno aislado, al contrato reducido del evento y a las rutas probadas. No equivale a sellado de facturas ni firma, no evita modificaciones privilegiadas y no acredita el estado actual de la base habitual. `Down` de la 16 no fue ejecutado y perdería las huellas. El resumen de revisión, los hashes de los componentes y el procedimiento futuro están en `artifacts/diagnostics/rf09-2c/review-summary.json`.

## RF-09 — sellado de auditoría y migración 16 (2026-11-24)

| Criterio | Implementación | Evidencia ejecutada | Pendiente |
|---|---|---|---|
| Sellado central de eventos nuevos | `AuditIntegritySaveChangesInterceptor`, `ApplicationDbContext.OnConfiguring`; contrato RF09-1 sin cambios | RF09-2A: 32/32; suite sin PostgreSQL: 348/348, incluidos 57 RF09-1 y 4 de deduplicación. PG-CAN: 4/4 y 18 coincidencias de bytes/SHA-256 | Alcance de los vectores ensayados, sin firma ni garantía jurídica |
| Históricos y exigencia de evidencia nueva | Migración `20261124083217_AddAuditEventIntegrity`, CHECK y trigger invocador BEFORE INSERT; append-only previo intacto | Auditoría 1/1: PG-RF09-01 a 15, históricos nulos, rechazos 23514, append-only 42501, ambos rollback y conexión reutilizada. Las 50 políticas conservan exactamente sus definiciones. Preflight: lectura, aplicación de 16 y repetición idempotente | No aplicado a la base habitual; `Down` no ejecutado |
| Productores, concurrencia e idempotencia | Aserciones de huella añadidas a los casos RLS existentes; conserva su selección de 28 casos | RLS 28/28: PG-RF09-16/17, siete tipos de evento con hash correcto y concurrencia/idempotencia sin duplicados adicionales | No acredita protección frente a modificaciones privilegiadas |
| Transición histórica acotada | Destino 15 explícito e inventario de las primeras 15 migraciones | Histórica 1/1: PG-RF09-18 termina en 15, conserva filas y rechaza referencias incompatibles | No sustituye la prueba independiente 15→16 |

Informes locales de RF09-2B (sin fallos ni omisiones):

- Suite sin PostgreSQL: `artifacts/diagnostics/rf09-2b/general.trx` (348/348).
- Auditoría: `artifacts/diagnostics/tfg-rls-native-ad3923ed627c4f35aa83209096957d7e/rls-results.trx` (1/1).
- RLS: `artifacts/diagnostics/tfg-rls-native-2b74082f4267478fbf60381478e237cf/rls-results.trx` (28/28).
- PG-CAN: `artifacts/diagnostics/tfg-rls-native-158ef28313fb40d7b3c5fd2b360667b2/rls-results.trx` (4/4).
- Histórica: `artifacts/diagnostics/tfg-rls-native-868aa9eb88474835be5b636779255be6/rls-results.trx` (1/1).
- Migrador: `artifacts/diagnostics/rf09-2b/preflight-evidence.txt` (tres etapas satisfactorias, sin TRX).
- Resumen, matriz de los 18 escenarios y comprobación final de limpieza: `artifacts/diagnostics/rf09-2b/validation-summary.json`.

Cada campaña PostgreSQL usó un clúster nuevo; la primera ejecución de auditoría se repitió después de añadir la comparación exacta de las 50 políticas, conservando ambos informes. El total final es de 34 casos PostgreSQL distintos, no 18 pruebas adicionales por los escenarios ni 35 al sumar la repetición. No hubo conexiones a la base habitual ni cambios en las copias de seguridad o el worktree público. RF09-2C y la aplicación a la base habitual quedan fuera de esta evidencia.

## Historial compartido e integridad del iniciador — 2026-11-23

**Incidencia A2: cerrada y validada.** El enlace del historial con la membresía iniciadora quedaba filtrado por RLS-02 y ocultaba elementos y detalles a otro miembro de la misma empresa. IMP-HIST-01 sustituye esa dependencia de lectura por el vínculo a Identity desde `InitiatedByUserId`, protegido mediante la FK compuesta. La comprobación visual del frontend sigue pendiente como complemento y no reabre la incidencia.

| Criterio | Implementación | Evidencia ejecutada | Límite |
|---|---|---|---|
| RF-10 / F-08: otro miembro de la empresa consulta listado y detalle sin permiso para importar | `ImportHistoryController` consulta Identity desde `ImportBatch.InitiatedByUserId`, sin leer membresías ajenas | La regresión `ImportHistoryIsSharedWithinOrganizationWithoutImportPermissionAndIsTenantIsolated` pasa: A2 obtiene HTTP 200, `TotalCount=1`, `Items=1`, lote e iniciador correctos; también tras desactivar al iniciador | No sustituye la validación visual ni cierra todo RF-10 |
| RF-02 / RNF-02: aislamiento y mínimo privilegio | Contexto organizativo y RLS-02 existentes, sin cambios de políticas ni concesiones | A2 recibe 403 al importar, ve una membresía propia y ninguna de A1/B1; B1 recibe 404 para el lote ajeno | Alcance de los escenarios probados con runtime real, no garantía frente a credenciales comprometidas |
| RF-07 / RNF-03: procedencia coherente | FK compuesta de lote a membresía/organización/usuario; identidad obtenida del contexto autenticado | Tres combinaciones incompatibles rechazadas por FK usando `tfg_runtime`; prueba HTTP rechaza `InitiatedByUserId` enviado por el cliente | No hay identificadores nuevos en los DTO ni cambios React |
| Conservación y migración de históricos | `20261123083747_AddImportBatchInitiatedByUserId` | Ensayo independiente 1/1: migraciones 14→15, dos lotes y dos resultados conservados, referencias completadas; dato inconsistente provoca rollback de columna e historial (23514), sin pérdida de filas; referencias incompatibles rechazadas (23503) | `Down` revisado estáticamente, no ejecutado; la aplicación a la base habitual se documenta por separado |

Los TRX existentes se han leído para verificar sus contadores y los resultados de las dos regresiones relevantes. La revisión de cierre reúne **98/98 pruebas**, sin fallos ni omisiones:

| Bloque | Resultado | Informe local |
|---|---|---|
| Importaciones e historial sin PostgreSQL: API con EF InMemory, validación, lectores, consultas por empresa y contadores | 69/69 | `artifacts/diagnostics/import-history-review-20261123-112224/imports-memory.trx` |
| Suite PostgreSQL/RLS, incluida `ImportHistoryIsSharedWithinOrganizationWithoutImportPermissionAndIsTenantIsolated` | 28/28 | `artifacts/diagnostics/tfg-rls-native-434f667ded694cb9ad33e5985aa44c40/rls-results.trx` |
| Migración histórica y FK: `ImportInitiatorMigrationPreservesHistoryAndRejectsInconsistentReferences` | 1/1 | `artifacts/diagnostics/tfg-rls-native-ff9fde6ca4a7468d8fd711829c280e70/rls-results.trx` |
| **Total de la revisión de cierre** | **98/98** | **0 fallos y 0 omisiones** |

- **Alcance:** las 69 pruebas sin PostgreSQL no acreditan por sí solas RLS ni restricciones relacionales. Las otras 29 usaron `tfg_runtime` para las comprobaciones funcionales y de rechazo de referencias, con preparación y migraciones mediante el rol migrador en dos clústeres nuevos e independientes. No se ejecutaron sobre `tfg_facturacion`.
- **Limpieza:** ambos lanzadores acreditaron detención y eliminación; la consulta posterior no encontró procesos, listeners ni directorios propios restantes. PostgreSQL habitual mantuvo su servicio y listeners. Persisten advertencias no bloqueantes de captura parcial de `pg_ctl`.
- **Migrador:** `Test-MigratorPreflightInNativePostgres.ps1 -ApplyMigrations` superó tres escenarios en otro clúster temporal: preflight sin migraciones, primera aplicación de las 15 y repetición con 0 pendientes; salida 0 y limpieza acreditada. Evidencia: `artifacts/diagnostics/migrator-preflight-15-20261123-100101-6c2208bb174f45c88797e6818cfed118/execution.txt`. No forma parte del recuento de 98 pruebas.
- **Validación inicial conservada:** compilación completa con 0 errores y 0 advertencias y 259/259 pruebas sin PostgreSQL (`artifacts/diagnostics/import-initiator-unit-verified/unit-results.trx`). Ese bloque anterior no se suma a las 98 pruebas de esta revisión. Las cifras de 14 migraciones en las verificaciones anteriores describen sus versiones históricas.
- **Base habitual, comprobación separada:** el responsable del proyecto confirmó la aplicación de `20261123083747_AddImportBatchInitiatedByUserId` a `tfg_facturacion`: 15 migraciones registradas, columna `ImportBatch.InitiatedByUserId` de tipo `uuid` y obligatoria, FK `FK_ImportBatch_Initiator` y restricción única `AK_OrganizationMembership_Initiator` creadas y válidas, y conservación de las 50 políticas RLS en 20 tablas con definiciones iguales antes y después. Esta confirmación procede de las comprobaciones comunicadas por el responsable, no de los TRX; no se ha conectado a la base habitual al actualizar esta documentación.
- **Comprobaciones complementarias:** validación visual del historial y ensayo de `Down` pendientes. La revisión identificó como ampliaciones posibles los intentos de `UPDATE` incompatible, el borrado restringido de la membresía y el historial tras desactivar la membresía iniciadora; no son pruebas ejecutadas ni condiciones para reabrir A2. Permanecen los demás límites de RF-07/RF-10.

Esta matriz enlaza requisitos de v2.6 con componentes y evidencias disponibles. Que una prueba figure en el código indica qué comprueba, mientras que el resultado de una ejecución se registra por separado. La presencia de una prueba unitaria de una regla aislada no demuestra que la autorización completa del requisito esté implementada.

## Verificaciones recientes en PostgreSQL 17 temporal

Los resultados comunicados se recogen también en el [README](../README.md#evidencias-en-postgresql-17-temporal). Cada comprobación se realizó por separado.

- **Integración RLS (17 de noviembre de 2026).** La suite nativa ejecutó 27 casos y los 27 se superaron, con 0 fallos y 0 omisiones. El resultado corresponde al clúster temporal y al perfil de permisos de la suite.
- **Migraciones.** El lanzador de preflight aplicó las 14 migraciones disponibles y verificó el historial, la estructura, las políticas RLS y los propietarios. La segunda ejecución no encontró migraciones pendientes.
- **Aprovisionamiento inicial.** El lanzador de arranque incluyó el archivo real `scripts/01-create-roles-and-database.sql`. Se verificó que `tfg_owner` posee la base `tfg_facturacion` y el esquema `public` del clúster temporal. También se comprobaron los atributos de los roles, las membresías y los privilegios efectivos.

Sigue pendiente la instalación integral desde un clon limpio. Los resultados del clúster temporal tampoco acreditan los privilegios efectivos de la instancia de desarrollo. Las cifras y observaciones fechadas más abajo describen sus respectivas iteraciones.

| Requisito / criterio | Componente | Pruebas y evidencia por criterio | Estado y limitación |
|---|---|---|---|
| RF-01 / RNF-01 / Anexo C.1: Identity, registro inicial, inicio/cierre de sesión, antiforgery y acceso HTTP | `frontend/src/App.tsx`, `frontend/src/services/api.ts`; `backend/TFG.Api/Controllers/AccountController.cs`; `backend/TFG.Api/Program.cs` | `AccountApiIntegrationTests` verifica 401 anónimo, registro inicial, login válido/inválido, cuenta/membresía desactivadas con sesión existente, antiforgery obligatorio, cookies, perfil y logout. | Parcial. Usuario y membresía activos se revalidan en cada solicitud protegida; falta la política aprobada de expiración/revocación del ticket de Identity y persistencia PostgreSQL. En esa iteración se comprobó la compilación de la SPA. La cobertura frontend posterior se registra en las filas de los flujos correspondientes. |
| RF-01 / RNF-01 / Anexo C.1: recuperación de credenciales | formularios de recuperación en `frontend/src/App.tsx`; endpoints locales de recuperación Identity en `AccountController` | `AccountApiIntegrationTests` verifica emisión/reseteo, mensaje genérico y bloqueo fuera de Development; compilación frontend | Parcial. Token disponible solo en entorno local loopback; no hay canal de entrega por correo para otros entornos. |
| RF-01 y Anexo B/C.2: autorización por membresía y permisos | middleware de contexto, handler de autorización, política, entidad de concesión y `OrganizationPermissionsController` | Pruebas HTTP de registro de administrador, concesión de permiso y denegación a usuario estándar; servicio administrativo vuelve a evaluar la política compartida antes de activar el GUC; contador de prueba confirma que la petición estándar no activa el contexto. | Parcial. Conectado a Identity, autorización HTTP y modelo/migración EF; faltan endpoints de negocio. |
| RF-02 / RNF-02: aislamiento entre empresas con autorización y RLS | middleware de contexto, servicio de alcance administrativo, migraciones RLS y PostgreSQL | En PostgreSQL 17 desechable: contexto ausente, bootstrap propio, pares ocultos, lectura administrativa dentro de la organización, aislamiento de lectura/escritura/borrado, rollback/cancelación y limpieza en conexión reutilizada. | Verificado por la suite PostgreSQL nativa. Los GUC personalizados no protegen frente a credencial runtime comprometida ni SQL arbitrario. |
| RF-02 / RNF-02: integración real con PostgreSQL 17 (ejecución anterior a Customer) | `backend/TFG.Tests/PostgresRlsIntegrationTests.cs`; scripts RLS temporal | En la ejecución previa se probaron cuatro migraciones y nueve pruebas. Esta anotación es histórica. La fila siguiente recoge la ampliación posterior de esa etapa. | 9 superadas, 0 fallidas, 0 omitidas (2026-11-03); no se utilizó la base de desarrollo. |
| RF-02 / RNF-02: aislamiento RLS de datos de negocio | `Customer`, `Product`, configuración fiscal, factura, suscripción, `InvoiceRelation`, `AuditEvent` e importación; migraciones; `PostgresRlsIntegrationTests`; `Test-RlsInNativePostgres.ps1` | PostgreSQL 17 temporal con `tfg_runtime`: la ejecución histórica de 22 casos incluyó importación HTTP, lotes/resultados/huellas, contexto transaccional, RLS forzado y privilegios mínimos. La ejecución posterior, después de corregir contadores y añadir errores JSONB, reportó 23/23 superadas. | La ejecución histórica terminó 21/22 por una aserción de contador, no por RLS; la repetición posterior reportó 23/23. Clúster temporal eliminado; sin acceso a desarrollo. Esta evidencia no valida los grants efectivos del despliegue. |
| RF-03 / Anexo A `Codigo_Cliente` y `Codigo_Producto`: datos maestros | `Customer.IsActive`; API `CustomersController`; gestión en `frontend/src/App.tsx`; `20261111094651_AddCustomerActivation`; DT-22 | Pruebas HTTP InMemory cubren alta activa, desactivación/reactivación con antiforgery, visibilidad del inactivo, conservación de unicidad, permisos y no modificación de otra organización. La ampliación PostgreSQL/RLS de esta decisión está pendiente. | Implementación parcial de RF-03. RF-07 consume clientes/productos. No hay precio predeterminado, unidad ni tratamiento fiscal para el producto porque no están definidos para el catálogo. |
| RF-03 / RF-01 / RF-02 / RF-09: ficha de domicilio y contacto de empresa | `OrganizationProfileController`, `OrganizationProfileManagement`, `Organization.ContactUpdated` | Pruebas HTTP de consulta, validación, antiforgery, autorización, alcance y auditoría. Regresión de la factura emitida y del texto de su PDF. Prueba React de cancelación local. | Razón social y NIF son de lectura. La prueba de rollback y aislamiento en PostgreSQL con `tfg_runtime` figura en `PostgresRlsIntegrationTests`. |
| RF-07 / RF-10: importación e historial | `ImportsController` (`POST /api/imports`), `ImportHistoryController` (`GET /api/imports`, `GET /api/imports/{id}`), `ImportBillingRuleVersionsController`; UI React de carga, listado y detalle; modelo/lógica RF-07; DT-22 | La ejecución PostgreSQL 17 temporal previa reportó 23/23 superadas para el alcance de entonces. Las pruebas InMemory de DT-22 cubren rechazo de clientes inactivos, ausencia de borrador/huella y continuidad de operaciones válidas del mismo lote; la extensión PostgreSQL de este criterio no se ejecutó. | Parcial: los estados y contadores terminales son excluyentes y se reconcilian al finalizar desde resultados persistidos; no hay recuperación automática ante interrupciones. `ErrorDetails` se persiste y se muestra cuando está disponible, pero datos anteriores pueden carecer de detalles. El detalle no pagina resultados; rendimiento bajo carga, auditoría integral y evidencia relacional de DT-22 siguen pendientes. `AffectedFields` heredado no se infiere. |
| RF-04: emisión, consulta y representación PDF | `InvoicesController`, `InvoicePdfController`, `InvoicePdfGenerator`, `InvoiceCalculator`, `InvoiceDraftManagement`; DT-22/DT-23 | PDF generado desde snapshots; PdfPig verifica texto real, datos históricos y varias páginas. La suite PostgreSQL/RLS incluye una prueba de `ViewInvoices`, contexto runtime y 404 para un documento ajeno. La comprobación de cliente inactivo queda pendiente según su evidencia propia. | Parcial: PDF-01 implementado; siguen pendientes decisiones C1/C2/C4, selección automática de versión y la comprobación relacional específica de cliente inactivo. |
| RF-04 / RF-05: navegación de facturas (INC-UX-004) | `InvoiceWorkspace`, editor de borradores y detalle de emitidas, mediante los endpoints vigentes | React SSR y HTTP simulado cubren separación por estado, apertura, guardado, emisión, rectificación, acciones de emitidas e idempotencia. | Listado inicial sin número ni fecha de emisión. Los listados protegidos de clientes, reglas fiscales y series siguen siendo necesarios para editar o emitir en React. |
| RF-05: rectificación/anulación | `InvoicesController`, `InvoiceRelation`, migración `20261105182639_InvoiceRectificationAndCancellation`, DT-17 | PostgreSQL temporal: copia íntegra editable, emisión rectificativa, vínculo, anulación derivada, original inmutable, no devolución de cuota y relación append-only. | Parcial; flujo básico validado, con aserciones adicionales de autorización HTTP y no reutilización de números pendientes. No se toca desarrollo. |
| RF-04 / RF-05: snapshot de emisor en rectificativas (INC-FUN-005) | `InvoicesController.Save`, `InvoicesController.Issue`, `InvoicePdfController` | Regresión InMemory del guardado. La prueba PostgreSQL cubre emisión, inmutabilidad, reintento, PDF y aislamiento. | La prueba ampliada con `tfg_runtime` forma parte de `PostgresRlsIntegrationTests`. |
| RF-06: configuración versionada y series | `BillingRuleVersion`, `InvoiceSeries`, `InvoicesController`; migración `20261105182639_InvoiceRectificationAndCancellation` | EF Tools 10.0.13: modelo sincronizado con el snapshot. PostgreSQL temporal: emisión rectificativa numerada incluida en suite 20/20. | Parcial. No activa versiones por vigencia. |
| RF-06 / RF-04 / RF-07: INC-FUN-004, INC-UX-001 e INC-UX-002 | `FiscalSettingsManagement`, `fiscalVersionForm`, `InvoiceDraftManagement`, `ImportScreen` y endpoints fiscales vigentes | Pruebas React/HTTP simulado de copia sin IDs, retirada local y contratos de selectores. Pruebas HTTP InMemory de identidad independiente, edición, bloqueo, validación, autorización, antiforgery y alcance de organización. Regresión InMemory de snapshots y contenido PDF ordinario y rectificativo. | Pendiente comprobar el recorrido en navegador y repetir el aislamiento con `tfg_runtime` en un PostgreSQL desechable autorizado. |
| RF-08: suscripción y límites | DEC-SUB-01 a DEC-SUB-05; `AccountController`, `OrganizationSubscriptionController`, `SubscriptionQuota`, `InvoicesController`, `BillingPlans`, `AuditEvent` y gestión React | Evidencia histórica de DT-17: 20/20 PostgreSQL temporal. Suite backend sin PostgreSQL: 254 superadas. Suite frontend: 38 superadas, con cobertura antiforgery y reintento de ampliaciones. Hay pruebas relacionales añadidas para rollback, emisión 50/51, concurrencia, autorización y aislamiento. | Los casos relacionales de suscripción están en `PostgresRlsIntegrationTests`. Sin pagos, migración ni cambios en RLS para estas decisiones. |
| RF-09 / RNF-04: auditoría | `AuditEvent`, API de emisión y suscripción; trigger append-only; migración `20261105172729_TransactionalInvoiceIssuance` | La transacción incluye evento; falla de inserción provoca rollback. `tfg_runtime` no puede actualizar ni eliminar eventos. | Parcial. Sin cadena hash/verificador ni cobertura integral de operaciones. |

### Validación de rectificación, anulación y cuota — 2026-11-05

- Migración `20261105182639_InvoiceRectificationAndCancellation` aplicada al PostgreSQL 17 temporal; `__EFMigrationsHistory` contrastó las diez migraciones esperadas.
- `RectificationDraftCopiesTheOriginalAndCancellationLeavesItUnchanged` comprobó copia completa editable, emisión rectificativa numerada, cuota máxima de dos documentos (original + rectificativa), rechazo de una tercera emisión incluso tras anular, estado original persistido `Issued`, estado derivado `IsCancelled` y trigger append-only.
- `scripts/Test-RlsInNativePostgres.ps1`: 20 superadas, 0 fallidas, 0 omitidas; clúster detenido y eliminado.
- No se conectó ni modificó la base de desarrollo. La suite general no PostgreSQL omite por diseño los casos PostgreSQL, ejecutados separadamente aquí.

## Verificación de configuración fiscal y series — 2026-11-03

- **Migración/modelo:** `20261103163720_AddBillingRulesAndInvoiceSeries`, generada con `dotnet-ef` 10.0.13; Runtime/Design 10.0.13 y proveedor Npgsql EF 10.0.3. `migrations has-pending-model-changes` indicó que el modelo coincide con el snapshot.
- **Pruebas generales:** `dotnet test backend/TFG.sln --no-restore`: 64 superadas, 0 fallidas y 15 pruebas PostgreSQL optativas omitidas. Compilación backend: 0 advertencias y 0 errores.
- **PostgreSQL/RLS:** script nativo creó un clúster PostgreSQL 17 independiente y aplicó allí las siete migraciones. `tfg_runtime` superó 15/15 pruebas: acceso por empresa, contexto ausente/incorrecto, organización ajena, unicidad, RLS forzado, privilegios mínimos, inmutabilidad de versiones usadas y dos reservas concurrentes únicas. El script detuvo y eliminó el clúster temporal.
- **Frontend:** `npm.cmd run build` correcto; `npm.cmd run lint` correcto, sin diagnósticos.
- **Límite:** no se usó ni migró la base `tfg_facturacion` de desarrollo y no se alteraron sus roles/grants. La prueba temporal no demuestra la configuración efectiva del servidor de desarrollo. La reserva de serie no está integrada aún con emisión.

## Corrección de borradores RF-04 y endurecimiento de EF Tools — 2026-11-03

- **Criterio funcional:** D15 contempla descuento por línea y global manual. v2.6 A.3 permite descuento por línea en importación y excluye allí el descuento global; no limita el descuento por línea a importaciones.
- **Pruebas de cálculo/API en esa iteración:** la suite general obtuvo 88 superadas, 0 fallidas y 19 omitidas; 16 omisiones eran pruebas RLS optativas y tres CAL-16/17/21 estaban entonces pendientes de importación/emisión. Véanse por separado las [verificaciones recientes](#verificaciones-recientes-en-postgresql-17-temporal).
- **RLS real en esa iteración:** el script aplicó ocho migraciones al clúster temporal PostgreSQL 17 y ejecutó 16 pruebas con `tfg_runtime`; ese resultado corresponde al 2026-11-03 y fue sustituido sucesivamente por ejecuciones de 19, 20, 21 y posteriormente 23 pruebas tras las fases de emisión, importación y correcciones.
- **EF Tools:** `ApplicationDbContextFactory` requiere cadena y nombre de base de destino explícitos, rechaza `tfg_facturacion` y no usa fallbacks runtime. Las pruebas de fábrica verifican estos bloqueos y que no se abre conexión al crear contexto. `dotnet-ef` 10.0.13 ejecutó `migrations has-pending-model-changes` con una base ficticia y no detectó cambios frente al snapshot.
- **Límites:** no se conectó ni migró `tfg_facturacion` de desarrollo. La evidencia no resuelve C1, C2, C4, la escala monetaria, importación, emisión ni snapshot de una factura emitida.

## Alcance de la política de permisos

La política implementa los permisos aprobados del Anexo B y el cierre C.2 de v2.6 para membresías de una organización: cualquier miembro activo puede consultar, crear y emitir facturas, consultar el historial de importaciones y rectificar/anular en el flujo básico; el administrador tiene los permisos de gestión; el usuario estándar necesita concesiones individuales para clientes, productos e importaciones. Las concesiones se representan en el modelo como filas vinculadas a la membresía y empresa.

La autorización HTTP deriva la membresía de la identidad y prepara el contexto RLS por transacción. Las pruebas PostgreSQL usan el rol runtime del clúster desechable; no validan la configuración de grants del servidor compartido ni contemplan el rol global, que no es una membresía ordinaria.

## Verificación ejecutada

### Validación PostgreSQL nativa y protección de alcance administrativo — 2026-11-03

- **Clúster temporal:** `scripts/Test-RlsInNativePostgres.ps1`; PostgreSQL 17, datos bajo `%TEMP%`, escucha verificada en `127.0.0.1`, puerto efímero, roles/base creados solo allí. El wrapper comprobó la versión, el usuario/base y `data_directory` antes de iniciar la suite.
- **Migraciones:** las cuatro migraciones se aplicaron en la base temporal y la prueba contrastó `__EFMigrationsHistory`: `20261102103234_InitialIdentityAndOrganization`, `20261102123832_EnableOrganizationRls`, `20261102142620_AddOrganizationPermissionGrants`, `20261103120000_RestrictOrganizationMembershipRead`.
- **Suite PostgreSQL en la primera ejecución:** 8 superadas, 0 fallidas, 0 omitidas. Esa ejecución incluía aislamiento, membresía propia/administrativa limitada, rollback por excepción/HTTP 500/cancelación, limpieza con conexión reutilizada y petición real de API. Una ejecución posterior incorporó además el rollback por HTTP 400 y obtuvo nueve superadas; véase la anotación de correcciones al final.
- **Limpieza/aislamiento:** el wrapper informó que el clúster fue detenido y eliminado. El servicio `postgresql-x64-17` permaneció en estado `Running`; no se conectó ni aplicó cambios a `tfg_facturacion`.
- **Autorización administrativa:** el servicio consulta `IAuthorizationService` con la política compartida `ManagePermissions` antes de delegar el GUC local. La prueba HTTP confirma 403 para Standard y que el contador de habilitación no aumenta.
- **Suite general posterior al ajuste:** `dotnet build backend/TFG.sln --no-restore` correcta (0 advertencias/errores); `dotnet test backend/TFG.sln --no-build --no-restore`: 44 superadas y 8 omitidas (las ocho PostgreSQL optativas, al no configurar un clúster en ese proceso). Las ocho pasaron mediante el wrapper nativo.
- **Frontend y diff:** `npm.cmd run build` y `npm.cmd run lint` correctos; `git diff --check` correcto, con avisos de conversión LF/CRLF en archivos preexistentes.
- **Límite:** evidencia de RLS con PostgreSQL 17 real y el rol runtime de pruebas; no verifica los grants del PostgreSQL compartido/desarrollo ni ofrece defensa ante credenciales runtime comprometidas o SQL arbitrario.

### Endurecimiento de transacciones RLS — estado registrado antes de la validación nativa (2026-11-03)

- **Compilación solicitada:** `dotnet build backend/TFG.sln`; correcta, 0 advertencias y 0 errores. La primera ejecución en sandbox no pudo leer NuGet.Config; tras autorizar la repetición, la restauración indicó que todos los proyectos estaban actualizados y compiló correctamente.
- **Suite general en ese momento:** `dotnet test backend/TFG.sln --no-restore`; 44 superadas, 0 errores, 8 omitidas. Este resultado es anterior a la ejecución nativa documentada arriba.
- **Suite PostgreSQL en ese momento:** aún no ejecutada. Esta anotación histórica quedó superada por la ejecución nativa documentada arriba; la base `tfg_facturacion` de desarrollo no se utilizó.
- **Pruebas añadidas:** rollback por excepción, respuesta HTTP 500 y cancelación; persistencia de concesión y cambio organizativo; limpieza de los tres GUC en la misma conexión física después del rollback. `PrepareDatabaseAsync` verifica que aparezcan las cuatro migraciones.
- **Límite en ese momento:** esas pruebas solo compilaban; esa limitación quedó resuelta para la suite actual por la validación nativa documentada arriba.

### Revisión de acceso administrativo a membresías — estado anterior a la implementación del servicio (2026-11-03)

- **Compilación:** `dotnet build backend/TFG.sln --no-restore`; correcta, 0 advertencias y 0 errores.
- **Pruebas no PostgreSQL:** `dotnet test backend/TFG.Tests/TFG.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName!~PostgresRlsIntegrationTests"`; 44 superadas, 0 errores, 0 omitidas.
- **Pruebas PostgreSQL en ese momento:** añadidas a `PostgresRlsIntegrationTests`, pero aún no ejecutadas. Esta situación quedó superada por la ejecución nativa documentada arriba.
- **Alcance en ese momento:** la verificación con `tfg_runtime` seguía pendiente; la suite nativa de ocho casos documentada arriba proporciona ahora esa evidencia para el clúster desechable.

- **Fecha:** 2026-11-02.
- **Comando:** `dotnet test backend/TFG.sln --no-restore`.
- **Resultado:** correcto; 44 pruebas superadas, 0 errores y 4 pruebas PostgreSQL optativas omitidas. El comando compiló los proyectos de la solución antes de ejecutar las pruebas.
- **Alcance de la evidencia:** incluye pruebas unitarias de la política pura y pruebas HTTP de integración Identity/autorización sobre EF Core InMemory; no incluye integración con PostgreSQL, migraciones aplicadas ni evidencia de RLS real.
- **Intento histórico con Docker:** no se ejecutaron las pruebas porque Docker Desktop no estaba disponible. El intento no aplicó migraciones ni se conectó a PostgreSQL. El [README](../README.md#pruebas-postgresql-y-rls) documenta el procedimiento nativo vigente.
- **Frontend:** `npm.cmd run build` y `npm.cmd run lint` desde `frontend/`; compilación TypeScript/Vite correcta y lint correcto, sin salida de diagnósticos. No hay pruebas automatizadas de componentes o navegador para los formularios; la compilación no demuestra que el flujo HTTP funcione contra un despliegue integrado.
- **Higiene del diff:** `git diff --check` correcto. Git mostró advertencias de conversión LF/CRLF para documentos previamente modificados; no impidieron la comprobación.

### Correcciones de recuperación, transacciones y credenciales en memoria — 2026-11-03

- **Recuperación:** las pruebas HTTP verifican loopback aceptado y que IP nula o remota se rechazan incluso si la solicitud trae `X-Forwarded-For: 127.0.0.1`. No hay middleware de cabeceras reenviadas ni proxy confiable configurado; las cabeceras del cliente se ignoran.
- **Transacciones:** se confirma únicamente con respuestas 2xx. La API no genera redirecciones dentro de este middleware: los desafíos de autenticación/autorización usan 401/403 y `UseHttpsRedirection` precede al middleware. Las respuestas 3xx, 4xx, 5xx, excepciones y cancelaciones revierten la transacción. La prueba PostgreSQL HTTP 400 verifica una escritura y su rollback.
- **Contexto administrativo:** el setter de GUC se retiró de infraestructura. El servicio API valida `ManagePermissions` y ejecuta `set_config` parametrizado y local dentro de la transacción existente. La prueba arquitectónica comprueba que el setter no forma parte de la API pública de infraestructura y que el controlador usa el servicio.
- **Frontend:** los campos de contraseña se limpian tras login/registro exitoso, al cerrar sesión y al cambiar de formulario. No se usa almacenamiento persistente del navegador. No hay framework de pruebas de componentes; se validó TypeScript/Vite y oxlint.
- **Validación:** la primera suite general posterior a las correcciones obtuvo 47 superadas, 0 fallidas y 9 omitidas; después se añadió una prueba HTTP de recuperación desde una petición reenviada y la última ejecución obtuvo 48 superadas, 0 fallidas y 9 omitidas. El clúster PostgreSQL nativo desechable obtuvo 9 superadas, 0 fallidas y 0 omitidas. Build/lint frontend correctos. El servidor PostgreSQL de desarrollo no se utilizó.
- **AspNetUserRoles:** no se encontraron llamadas actuales a `AddToRoleAsync`, `RemoveFromRoleAsync` ni operaciones equivalentes; los permisos funcionales usan membresías/concesiones propias. Se conserva sin cambios la matriz aprobada y se recomienda reevaluar INSERT/DELETE antes de despliegue si no se incorpora un flujo de roles Identity.

### RF-04 — borradores y cálculo acotado (2026-11-03; corrección de descuentos por línea)

- **Persistencia/API/UI:** migración `20261103183201_AddInvoiceDrafts`; endpoints list/detail/create/update; componente `InvoiceDraftManagement`.
- **Cálculo:** `InvoiceCalculator` usa céntimos enteros, redondea cada descuento individual por línea antes de agregarlo, aplica el descuento global manual sobre los netos de línea, agrupa por tratamiento y calcula IVA. Los medios céntimos (C1), descuentos sobre líneas negativas (C2), empates que requieren clave estable (C4) y retención con base pendiente se rechazan.
- **Pruebas generales:** `dotnet test backend/TFG.sln --no-restore`: 78 superadas, 0 fallidas, 15 RLS omitidas en ejecución general.
- **PostgreSQL/RLS:** `scripts/Test-RlsInNativePostgres.ps1`: 15 superadas, 0 fallidas, 0 omitidas en PostgreSQL 17 temporal con `tfg_runtime`; comprobó acceso entre organizaciones a cabecera/líneas/desgloses y privilegios mínimos, y eliminó el clúster.
- **Builds:** backend sin advertencias ni errores; frontend `npm run build` y `npm run lint` correctos. EF Tools 10.0.13 y `has-pending-model-changes` sin cambios.
- **Límite:** el estado no completa RF-04; no hay emisión, numeración, PDF ni rectificación/anulación. No se accedió a la base PostgreSQL de desarrollo ni se aplicó la migración allí.

### Emisión transaccional, cuota y auditoría — evidencia de esa iteración (2026-11-05)

- **EF:** Runtime/Design 10.0.13; Npgsql EF 10.0.3; dotnet-ef 10.0.13. `migrations has-pending-model-changes` informó modelo/snapshot sincronizados con destino ficticio, sin conexión a base de datos.
- **Build/tests:** build backend correcto, 0 advertencias/errores. Suite completa: 94 superadas, 0 fallidas y 21 omitidas (19 casos PostgreSQL se ejecutaron separadamente y 2 casos de importación permanecen omitidos). Build TypeScript/Vite y lint correctos.
- **PostgreSQL/RLS en la iteración anterior a RF-05:** el wrapper aplicó las nueve migraciones al PostgreSQL 17 temporal; 19/19 pruebas con `tfg_runtime` pasaron. Esa evidencia se amplió luego a 20 pruebas con DT-17 y a 21 con la migración de base RF-07, descrita arriba.
- **Límites de la iteración anterior:** en ese momento solo se emitían facturas ordinarias y aún estaban pendientes PDF, importación y verificación de cadena. DT-17 y la ejecución PostgreSQL posterior ampliaron la emisión. La matriz recoge por separado la evidencia de PDF e importación y los límites de auditoría. Ninguna migración de esta iteración se aplicó a desarrollo.

### RF-07 — evidencia de cierre de fase 2B (2026-11-07; antecedente)

- **Decisión:** DT-18 define importación a borrador, resultado por operación agrupada, procesamiento por transacción independiente, duplicados por SHA-256 canónico v1, orden de líneas y ausencia de reintentos automáticos.
- **Migración:** `20261105200545_AddInvoiceImportPersistence`, generada con dotnet-ef 10.0.13. `migrations has-pending-model-changes` con destino ficticio confirmó que modelo y snapshot coinciden.
- **Suite general previa a los lectores:** 98 superadas, 0 fallidas y 23 omitidas. Las 21 pruebas PostgreSQL se ejecutaron aparte; dos casos previos ligados al flujo de importación aún no estaban implementados.
- **Incremento lector estructural (2026-11-05):** solución backend compilada con 0 advertencias/errores; 9/9 pruebas unitarias específicas superadas sin PostgreSQL. Cubren CSV/XLSX válidos, UTF-8, formato/separador, esquema de cabeceras, filas vacías/ID ausente, corrupción/hoja y clasificación de fechas/decimales inválidos como datos, no como rechazo estructural.
- **Incremento de agrupación/validación (2026-11-07; estado histórico):** 57 pruebas focalizadas superadas, 0 omitidas. `InvoiceImportGrouper` mantiene orden de operación/fila; `InvoiceImportValidator` valida por separado con servicios tenant-scoped y reutiliza `InvoiceCalculator`. EF InMemory confirma el filtro por organización en búsquedas de clientes/productos. En ese incremento no se añadió estado a `Customer`; DT-22 lo incorporó posteriormente.
- **PostgreSQL/RLS:** el script aplicó las once migraciones a PostgreSQL 17 desechable y pasó 21/21 con `tfg_runtime`, incluidas persistencia, FK tenant-scoped, unicidad de huellas, rollback unitario, contexto RLS por transacción, aislamiento y privilegios mínimos. El clúster se eliminó.
- **Alcance pendiente en esa fase:** no había persistencia funcional de resultados, endpoint, orquestación que creara borradores ni UI/consulta RF-10. Esa evidencia fue ampliada por la fase 2C registrada a continuación; RF-07 y RF-10 permanecen parciales.

### RF-07 — persistencia y orquestación por operación (2026-11-07)

- **Resultado:** el orquestador procesa grupos en orden de primera aparición usando unidades independientes del runner RLS. Cada resultado pasa por `Pending`/`Processing` y termina en `Processed`, `Rejected`, `Duplicate` o `Failed`; el borrador, resultado y huella se escriben juntos. Los fallos técnicos se almacenan como `Failed`, nunca como `Rejected`.
- **Contadores:** `FailedCount` se actualiza en la transacción que persiste el fallo y se vuelve a derivar del conjunto de resultados al cerrar el lote; si hay resultados no terminales, el lote permanece `Processing`.
- **Migración:** `20261107175927_AddImportResultFailures`, probada solo en el clúster temporal PostgreSQL 17 del script nativo; no se conectó a la base de desarrollo.
- **Pruebas:** compilación de solución sin advertencias, 133/133 pruebas no PostgreSQL y 21/21 pruebas PostgreSQL temporales.
- **Alcance pendiente en esa fase:** no se añadió endpoint ni interfaz, tampoco historial RF-10. La selección de versión fiscal sigue siendo explícita. Los incrementos posteriores se registran a continuación. RF-07 continúa parcial.

### RF-07 — carga HTTP de archivos (2026-11-07; estado histórico anterior a la UI)

- **Decisión:** DT-19 aprueba `POST /api/imports` multipart con `file` y `BillingRuleVersionId` obligatorio, organización obtenida de la membresía autenticada, límites 10 MiB por archivo, 50 MiB XLSX expandido y 100.000 filas.
- **Implementación:** endpoint protegido por `ImportInvoices` y transacciones independientes; respuesta resume lote/contadores e incidencias seguras. Los límites de entrada pueden rechazar antes de registrar lote si ASP.NET no llega al orquestador.
- **Pruebas:** 10/10 pruebas HTTP con EF InMemory; incluye autenticación/permiso, CSV y XLSX, errores estructurales, sobrelímite y separación de `Failed`. No se probó RLS ni se conectó a PostgreSQL.
- **Alcance pendiente:** interfaz de usuario, consulta RF-10 y prueba relacional extremo a extremo con RLS. RF-07 continúa parcial.

### RF-10 — consultas de historial (2026-11-07; estado histórico de esa fase)

- **Contrato:** `GET /api/imports?page=&pageSize=` con página 1, tamaño predeterminado 20 y máximo 100; `GET /api/imports/{id}` devuelve metadatos y resultados ordenados por primera fila de origen. Incluye usuario iniciador y cuenta emitidos consultando las facturas enlazadas.
- **Autorización:** no se requiere `ImportInvoices` ni `ViewImportHistory`; el middleware valida autenticación/membresía y deriva la organización. El comportamiento existente devuelve 401 sin membresía activa; el lote ajeno/invisible devuelve 404.
- **Detalle persistido en esa fecha:** el modelo aún no conservaba los campos afectados ni todos los mensajes/códigos. Se devolvía el único código/texto almacenado, las filas disponibles y `AffectedFields: null`; no se infería lo descartado. Esta limitación de esquema quedó superada para nuevos resultados por la migración `20261108121921_AddImportResultErrorDetails` y la integración de 3E.4-B; los registros antiguos siguen incompletos.
- **Pruebas:** 48/48 pruebas focalizadas (HTTP/InMemory y pruebas unitarias de importación); verifican falta de permiso, 401, listado vacío, orden, desempate, paginación, máximo, estados, resultados mixtos, orden de filas, factura asociada y 404 entre organizaciones. No verifican RLS PostgreSQL.
- **Pendiente en esa fecha:** interfaz, prueba relacional con RLS y medida de latencia/tamaño de la respuesta de detalle, que puede contener hasta 100.000 resultados según el máximo aprobado de filas. La interfaz y la prueba relacional se incorporaron después; sigue pendiente medir rendimiento y paginar resultados del detalle si fuese necesario.

### RF-07 / RF-10 — fase 2F: interfaz y consulta fiscal de importación (2026-11-07; estado histórico anterior a 3E.2/3E.4-B)
- **Implementado:** vistas React para cargar CSV/XLSX como borradores, consultar el historial paginado y abrir detalle; navegación desde el área autenticada. Servicios usan cookie same-origin y antiforgery para POST. El selector requiere selección explícita y no elige versión por el usuario.
- **Contrato añadido con autorización DT-20:** `GET /api/imports/fiscal-rule-versions` exige autenticación, membresía activa y `ImportInvoices`, deriva organización del contexto y devuelve solo campos disponibles para identificar versión, bloqueo de edición y fechas. No modifica datos ni tiene `OrganizationId` de entrada.
- **Pruebas:** UI/API del navegador se prueban con Node/Vite SSR y respuestas HTTP simuladas. El endpoint se prueba mediante EF InMemory (permiso, tenant e identidad); esto no demuestra RLS. Build API y comprobaciones frontend figuran en el resultado de fase 2F.
- **Límites:** no se persisten ni se reconstruyen los campos afectados/error completos que faltan en `ImportResult`; la UI refleja esa ausencia. No se efectuó revisión visual de navegador ni pruebas PostgreSQL por el alcance autorizado. RF-07/RF-10 permanecen parciales.

### Verificación integrada inicial — 2026-11-08 (antes de la corrección de contadores)

- `scripts/Test-RlsInNativePostgres.ps1` aplicó las migraciones existentes entonces a un clúster PostgreSQL 17 desechable validado por ruta de datos, puerto loopback y versión; suite: 21 superadas, 1 fallida, 0 omitidas. Se verificaron HTTP CSV/XLSX, borradores, agrupación, rechazo parcial, duplicados, rollback técnico/`Failed`, paginación e integración tenant/RLS con `tfg_runtime`.
- Hallazgo histórico corregido por DT-21: en el mismo lote mixto POST devolvía `ProcessedCount=3` y detalle histórico `ProcessedCount=4`, además de `RejectedCount=1`. `ImportBatchCounts` contaba todos los resultados terminales como procesados y la respuesta POST utilizaba un contador diferente. En la fecha de esta ejecución inicial, la repetición PostgreSQL seguía pendiente; la evidencia posterior de 23/23 tras la corrección se registra en la sección siguiente.
- El clúster se detuvo y eliminó; no se accedió a desarrollo. Esta ejecución es histórica y quedó seguida por una validación posterior tras las correcciones.

### Evidencia posterior — contadores, errores estructurados e interfaz (3E.1–3E.4-B)

- **Contadores:** DT-21 define `TotalCount` como operaciones detectadas y los cuatro contadores de resultado como categorías terminales mutuamente excluyentes. La escritura condicional del resultado y el incremento del contador ocurren en una misma transacción; al finalizar, los contadores se recalculan desde los resultados persistidos. En `Processing` quedan fuera de la suma los resultados aún `Pending`/`Processing`. No hay recuperación automática de lotes interrumpidos ni garantía frente a cualquier fallo imaginable.
- **Pruebas:** `ImportBatchCountsTests` verifica las transiciones, idempotencia, estados parciales y la regresión de 3 procesadas + 1 rechazada. `ImportCountersArePersistedWhileBatchIsProcessingInPostgres` y `ImportHttpFlowPersistsDraftsDuplicatesFailuresAndTenantScopedHistoryInPostgres` comprueban la persistencia/contratos relacionales. La ejecución PostgreSQL/RLS posterior reportó 23/23 superadas; las pruebas backend sin PostgreSQL, 165/165.
- **Errores:** `ImportResult.ErrorDetails` es nullable, se mapea a PostgreSQL `jsonb` mediante `ImportErrorDetailsConverter` y conserva orden, código, mensaje y ubicaciones opcionales. `ValidationErrorDetailsPreserveAllIssuesOrderAndOptionalLocations` y el flujo PostgreSQL verifican contenido y orden. La UI 3E.4-B presenta los detalles disponibles y conserva fallback heredado para datos ausentes; sus pruebas reportaron 33/33 superadas, junto con build y lint correctos.
- **Límites vigentes:** los registros previos a la columna pueden no contener todos los errores; el detalle histórico no pagina resultados y no hay medición bajo carga; la reanudación/recuperación manual y auditoría integral continúan pendientes. RF-07/RF-10 siguen parciales.
