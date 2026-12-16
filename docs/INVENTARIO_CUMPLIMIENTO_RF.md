# Inventario de cumplimiento de requisitos funcionales

## Estado de la integración pública (2026-12-16)

Los apartados fechados de este inventario son históricos. La versión integrada incorpora el historial compartido de importaciones y su usuario iniciador, la corrección de importación concurrente, canonicalización versionada y sellado de auditoría, facturas y relaciones (migraciones 15–17). RF-09 sigue parcial: no hay verificador público ni encadenamiento, y las importaciones no reciben sello persistente. La base valida presencia/formato; la correspondencia criptográfica se verifica por recomputación. En esta integración se ejecutaron 431 pruebas backend sin PostgreSQL, 48 frontend y 45 casos estáticos de instalación. El 16 de diciembre de 2026 se completaron las siete campañas de la integración: RLS 29/29, persistencia canónica 4/4, histórica 14→15 1/1, integridad de auditoría 1/1 e integridad de facturas 1/1; preflight con 17 migraciones e instalación integral superados, con TLS-01 y limpieza correctos. Los cinco TRX suman 36 pruebas sin fallos ni omisiones. El resumen registró `Overall: SUPERADA`, `SourceUnchanged: true` y `LocalReferencesUnchanged: true`; no se ejecutó la pérdida de sesión opcional. Esta evidencia precede a la adaptación del coordinador para clones normales, cuya ejecución integral real sigue pendiente; los lanzadores secundarios y el código funcional no se han modificado por esa adaptación. Las pruebas no certifican seguridad de producción ni amplían el alcance funcional. Estos resultados no acreditan el estado de una base habitual ni equivalen a cumplimiento completo de los RF. Véanse README y matriz para distinguir implementación, pruebas y límites.

**Fuente funcional:** especificación técnica funcional v2.6 (28 de octubre de 2026). Este inventario recoge la formulación de sus diez RF y enlaza su implementación con la [matriz de trazabilidad](MATRIZ_TRAZABILIDAD.md).

**Alcance de este inventario:** los diez RF consolidados de v2.6. No incorpora requisitos no funcionales, propuestas, decisiones históricas ni requisitos derivados como RF adicionales.

## 1. Resumen ejecutivo

El estado inspeccionado corresponde a un prototipo con Identity, autorización, aislamiento RLS, datos maestros, configuración fiscal, borradores, emisión ordinaria y flujo básico de rectificación/anulación. RF-04/RF-05 cuentan con pruebas PostgreSQL temporales; RF-07/RF-10 tienen evidencia relacional del recorrido HTTP y RLS. La discrepancia histórica de contadores fue corregida y la ejecución PostgreSQL/RLS posterior reportó 23/23 pruebas superadas; también se documenta la regresión específica en pruebas. `ErrorDetails` conserva varios errores para los resultados nuevos y la UI los presenta. RF-04 incorpora generación y descarga bajo demanda de PDF; persisten los límites de cálculo y cobertura descritos en su apartado. RF-07/RF-10 mantienen límites para registros históricos anteriores a esa columna, recuperación de interrupciones y rendimiento del detalle. La cuota cuenta cada documento emitido conforme a DT-17.

| Estado | Requisitos | Porcentaje uniforme |
|---|---:|---:|
| COMPLETO | 0 | 0 % |
| PARCIAL | 10 | 100 % |
| NO IMPLEMENTADO | 0 | 0 % |
| PENDIENTE DE VALIDACIÓN | 0 | 0 % |
| **Total** | **10** | **100 %** |

El **cumplimiento íntegro** es 0/10 (0 %): ningún RF se considera completo. Ocho requisitos tienen alguna funcionalidad de negocio operativa; RF-07 tiene carga y procesamiento parciales y RF-10 dispone de consultas backend y una interfaz de historial parciales, pero ninguno dispone de flujo funcional completo. No asigno una puntuación fraccionaria subjetiva a los parciales.

**Evidencia histórica:** la iteración posterior a la corrección del contador registró build backend correcto, 165/165 pruebas backend sin PostgreSQL y 23/23 pruebas PostgreSQL/RLS temporales, además de 33/33 pruebas frontend, build y lint. La [matriz de trazabilidad](MATRIZ_TRAZABILIDAD.md#verificaciones-recientes-en-postgresql-17-temporal) recoge por separado las verificaciones recientes. Los estados de este inventario conservan las limitaciones descritas en cada requisito.

## 2. Criterio de clasificación y evidencia

- **COMPLETO:** todas las funciones comprendidas en el RF están implementadas y respaldadas por pruebas satisfactorias.
- **PARCIAL:** existe funcionalidad operativa, pero queda una parte del comportamiento requerido o de su cobertura de pruebas.
- **NO IMPLEMENTADO:** no se encontró implementación funcional del requisito.
- **PENDIENTE DE VALIDACIÓN:** existe una implementación aparentemente completa, pero falta evidencia suficiente para confirmar su comportamiento real.

La existencia de una entidad, una política genérica o una pantalla no demuestra por sí sola un flujo funcional. Se contrastaron los controladores y rutas, servicios, entidades/configuraciones, migraciones, interfaz y pruebas disponibles. Las pruebas InMemory no se presentan como evidencia PostgreSQL; las pruebas PostgreSQL se citan solo para los escenarios que realmente ejercitan.

## 3. Resumen de los diez RF

| ID | Descripción breve | Estado | Evidencia funcional principal |
|---|---|---|---|
| RF-01 | Identidad y control de acceso | PARCIAL | Identity, registro/login/logout, permisos y pruebas HTTP; falta la gestión completa de usuarios, sucesión y matriz funcional aplicada a módulos de negocio. |
| RF-02 | Aislamiento multiempresa | PARCIAL | RLS probado con `tfg_runtime` en PostgreSQL temporal hasta documentos correctivos, suscripción y auditoría; falta comprobar grants del despliegue. |
| RF-03 | Datos maestros | PARCIAL | Incluye gestión de clientes, catálogo básico de productos y edición del domicilio y contacto de empresa. La razón social y el NIF se muestran en solo lectura. |
| RF-04 | Ciclo esencial de facturación | PARCIAL | Navegación separada de Borradores y Facturas emitidas, emisión transaccional con snapshots y descarga PDF. Permanecen pendientes casos de cálculo, cobertura y opciones de edición para usuarios estándar. |
| RF-05 | Rectificación y anulación | PARCIAL | Flujo básico sustitutivo y anulación derivada operativos; falta ampliar evidencia automatizada de permisos y no reutilización de números. |
| RF-06 | Reglas y numeración | PARCIAL | Emisión conserva snapshots y reserva concurrentemente número por organización/ejercicio/tipo/serie; la selección automática de versión y formatos fiscales siguen pendientes. |
| RF-07 | Importación masiva | PARCIAL — carga HTTP, lectura, validación, orquestación y UI | DT-18/DT-20/DT-21 y las migraciones cubren lotes/resultados/huellas, RLS, canonicalización v1, transacciones independientes y resultados `Processed`/`Rejected`/`Duplicate`/`Failed`. PostgreSQL temporal verifica recorridos HTTP CSV/XLSX, borradores, agrupación, rechazo parcial, duplicados, rollback técnico, permisos y aislamiento RLS. La regresión histórica de contadores se corrigió; la prueba relacional posterior se reportó superada. `ErrorDetails` persiste varios errores de validación en JSONB y se presenta en la UI. Siguen pendientes recuperación/actuación manual y auditoría de extremo a extremo. No se ha implementado un reintento automático. |
| RF-08 | Suscripción y límite mensual | PARCIAL | BASIC automático, renovación por mes de Madrid y ampliaciones gratuitas implementadas. Pendiente de ejecutar los nuevos casos PostgreSQL/RLS. |
| RF-09 | Integridad y trazabilidad | PARCIAL | Emisión y cambio de plan dejan eventos append-only; falta encadenamiento/verificación integral de eventos y cobertura de otros módulos. |
| RF-10 | Historial de importaciones y errores | PARCIAL — endpoints y UI de listado/detalle | `GET /api/imports` y `GET /api/imports/{id}` consultan datos de la organización activa. Cualquier miembro activo puede acceder sin `ImportInvoices` ni `ViewImportHistory`; el listado está paginado y el detalle incluye resultados, iniciador, contadores, `EmittedCount` y `ErrorDetails` cuando existen. La discrepancia histórica de `ProcessedCount` quedó corregida y la ejecución relacional posterior se reportó superada. Persisten datos incompletos en registros anteriores a `ErrorDetails`, falta paginación propia de resultados y no hay evidencia de rendimiento bajo carga. |

## 4. Análisis individual

### RF-01 — PARCIAL

**Redacción original v2.6:**

> RF-01. Identidad y control de acceso. El sistema permitirá autenticar usuarios y aplicar roles, membresías y permisos en el backend. Las acciones protegidas se autorizarán en servidor, no únicamente mediante la interfaz.

**Código y rutas relacionados**

- `backend/TFG.Infrastructure/Identity/ApplicationUser.cs` y `backend/TFG.Infrastructure/Persistence/ApplicationDbContext.cs`: Identity con usuario extendido; relación de usuario y membresía.
- `backend/TFG.Domain/Entities/OrganizationMembership.cs`, `OrganizationPermissionGrant.cs`; `backend/TFG.Application/Authorization/OrganizationPermission.cs`, `OrganizationPermissionPolicy.cs`.
- `backend/TFG.Api/Controllers/AccountController.cs`: `GET /api/account/antiforgery`, `POST /api/account/register`, `POST /api/account/login`, `POST /api/account/password-recovery`, `POST /api/account/password-recovery/confirm`, `POST /api/account/logout`, `GET /api/account/me`.
- `backend/TFG.Api/Controllers/OrganizationPermissionsController.cs`: `PUT /api/organization/members/{membershipId}/permissions` y `DELETE /api/organization/members/{membershipId}/permissions`.
- Autorización en `backend/TFG.Api/Authorization/OrganizationPermissionAuthorizationHandler.cs`, `OrganizationRequestContextMiddleware.cs` y `OrganizationMembershipManagementReadService.cs`; configuración de cookies, antiforgery y política predeterminada en `backend/TFG.Api/Program.cs`.
- Interfaz disponible en `frontend/src/App.tsx` y llamadas en `frontend/src/services/api.ts`.

**Pruebas que aportan evidencia:** `AccountApiIntegrationTests` verifica registro inicial, login válido/inválido, sesión/cookie, antiforgery, logout, recuperación local y denegación de concesión a usuario estándar; `OrganizationPermissionPolicyTests` prueba decisiones de la política. La prueba PostgreSQL `RealApiRuntimeRoleCannotGrantPermissionAcrossOrganizations` cubre una operación de permisos en el escenario de aislamiento configurado. Las pruebas HTTP de cuenta y autorización usan EF Core InMemory salvo el caso PostgreSQL identificado.

**Falta para completar el RF:** gestión funcional de usuarios de empresa, cambios de rol/sucesión normal y excepcional aprobados, autorización implementada en cada operación de negocio y validación completa de la matriz de permisos para los módulos todavía ausentes. La expiración/revocación inmediata de cookies tras cambios de credenciales sigue pendiente según `docs/PENDIENTES_Y_SUPUESTOS.md`.

**Dependencias y observaciones:** es fundamento de RF-02 a RF-10. El rol `Admin`/`Standard` de membresía y las concesiones organizativas están implementados; no confundirlos con un flujo completo de administración de usuarios ni con los roles globales previstos funcionalmente.

### RF-02 — PARCIAL

**Redacción original v2.6:**

> RF-02. Aislamiento multiempresa. Los datos de cada empresa estarán vinculados a su contexto organizativo. La autorización de la aplicación se reforzará mediante políticas PostgreSQL RLS para impedir accesos cruzados.

**Código, persistencia y rutas relacionados**

- Organización/membresía: `backend/TFG.Domain/Entities/Organization.cs`, `OrganizationMembership.cs`, `OrganizationPermissionGrant.cs`; configuración en `backend/TFG.Infrastructure/Persistence/OrganizationConfiguration.cs` y `Configurations/`.
- Contexto derivado de identidad y transacción en `backend/TFG.Api/Authorization/OrganizationRequestContextMiddleware.cs`; variables locales a transacción mediante `PostgresRlsContextInitializer.cs`.
- Migraciones: `20261102123832_EnableOrganizationRls.cs`, `20261102142620_AddOrganizationPermissionGrants.cs` y `20261103120000_RestrictOrganizationMembershipRead.cs`, bajo `backend/TFG.Infrastructure/Persistence/Migrations/`.
- Rutas actuales con acceso organizativo: registro inicial y administración de concesiones en `AccountController` y `OrganizationPermissionsController`.

**Pruebas que aportan evidencia:** la ejecución PostgreSQL/RLS posterior a la corrección de contadores reportó 23/23 pruebas superadas con `tfg_runtime`, incluyendo importación técnica, emisión, suscripción, auditoría, contexto tenant, restricciones, privilegios y limpieza. No se conectó al servidor de desarrollo ni se verificaron los grants efectivos del despliegue.

**Falta para completar el RF:** aplicar el mismo diseño de tenant y RLS a entidades futuras y verificar los grants mínimos del entorno de despliegue. Las pruebas desechables conceden DML amplio a las tablas generales para aislar el comportamiento de RLS; las tablas de negocio Customer/Product/fiscales/series se prueban con grants mínimos. No validan los permisos efectivos del servidor de desarrollo.

**Dependencias y observaciones:** RF-01 proporciona identidad y autorización; RF-02 es transversal. Las tablas de facturación, relación correctiva, suscripción, auditoría e importación se probaron con el rol runtime en PostgreSQL temporal. Siguen pendientes partes de otros módulos y la verificación de grants efectivos del despliegue.

### RF-03 — PARCIAL

**Redacción original v2.6:**

> RF-03. Datos maestros. Los usuarios autorizados podrán gestionar los datos de empresa, clientes y productos o conceptos facturables según sus permisos.

**Código y rutas relacionados**

- `Organization` y `OrganizationConfiguration` representan y persisten datos de empresa.
- `AccountController.Register` crea la organización inicial y registra nombre, identificador fiscal, dirección y datos de contacto como parte del alta inicial.
- El frontend captura esos datos durante el registro inicial (`frontend/src/App.tsx`).
- `Customer`, su configuración EF, repositorio/servicio, API y pantalla React están implementados. DT-22 añade estado activo reversible, consulta de inactivos y activación/desactivación protegida; los clientes no se eliminan físicamente y los códigos/NIF siguen reservados.
- `Product` cuenta con entidad/configuración EF, repositorio/servicio, API protegida por `ManageProducts`, catálogo React y migración `20261103161726_AddProduct`. El catálogo mínimo contiene código, descripción y estado habilitado; no incluye precio predeterminado, unidad, configuración fiscal ni tratamiento de IVA/exención.

**Pruebas que aportan evidencia:** pruebas unitarias/HTTP con EF InMemory cubren gestión de clientes y productos. Para DT-22, pruebas focalizadas verifican activación, permiso, antiforgery, aislamiento HTTP, unicidad, borradores e importación. La ejecución PostgreSQL/RLS previa reportó 23/23 para su alcance histórico; todavía no valida la nueva migración ni los nuevos flujos con `IsActive`.

**Ficha de empresa:** el administrador consulta y actualiza el domicilio y el contacto con `ManageFiscalSettings`. Cada modificación efectiva registra el actor, la organización, el momento y los nombres de los campos modificados. Queda pendiente la ejecución de la prueba PostgreSQL/RLS. La configuración de precio, unidad y tratamiento fiscal del catálogo permanece fuera de lo definido. La importación que consume clientes y productos está implementada parcialmente en RF-07.

**Dependencias y observaciones:** depende de RF-01 y RF-02. Clientes/productos son dependencias de facturación manual e importación masiva. Los endpoints derivan la organización de la membresía autenticada; la organización enviada por el cliente no se usa para autorizar. El validador de importación admite asociación opcional de una línea con un producto y rechaza el producto si está deshabilitado. No hay precio, unidad o regla fiscal predeterminados en el catálogo. RLS se verificó en PostgreSQL temporal, no en la instalación de desarrollo.

### RF-04 — PARCIAL

**Redacción original v2.6:**

> RF-04. Ciclo esencial de facturación. El sistema permitirá crear borradores, calcular importes según las reglas soportadas, emitir facturas, consultar documentos y generar/descargar PDF. La emisión conservará una instantánea de los datos relevantes.

**Código y persistencia relacionados:** `Invoice`, líneas, desgloses fiscales y retención mantienen borrador y snapshots. `POST /api/invoices/{id}/issue` emite con clave idempotente, validación de organización y transacción que guarda snapshots, número de serie, cuota y evento de auditoría. La organización deriva de membresía y RLS. La serie anual usa año natural y separa documento ordinario/rectificativo; la interfaz permite emitir el borrador seleccionando serie. El cálculo admite la base de retención aprobada de IRPF profesional excluyendo IVA y asigna el descuento global a líneas para reducir esa base; rechaza bases no soportadas.

**Pruebas que aportan evidencia:** la suite general previa a PDF-01 obtuvo 98 superadas y 23 omitidas (21 pruebas PostgreSQL se ejecutaron aparte y pasaron). El 2026-11-07, 57 pruebas focalizadas cubrieron lectores, agrupación, validación en memoria, filtrado tenant-scoped con EF InMemory, descuentos por línea y cálculo compartido; no conectaron PostgreSQL. La suite PostgreSQL temporal previa verifica emisión, rectificación, anulación, cuota, RLS e inmutabilidad; 21/21 pasaron con `tfg_runtime`. PDF-01 añade pruebas de texto extraído del documento generado, paginación y estados; la nueva prueba PostgreSQL de permiso/RLS tenant-scoped está añadida pero pendiente, porque el clúster temporal no arrancó en esta ejecución. CAL-21 sigue pendiente por emisión/snapshot; el ajuste independiente de céntimos del reparto proporcional sigue pendiente.

**Falta para completar el RF:** resolución de redondeo de medio céntimo (C1), descuento de línea negativa (C2), clave fiscal estable para empates (C4), otros códigos de base de retención y la cobertura funcional que corresponda al alcance de consulta/edición. No se selecciona automáticamente una versión fiscal por vigencia. El PDF reproduce snapshots históricos y no constituye garantía de cumplimiento normativo integral.

**Dependencias:** RF-01/RF-02 para autorización y tenant; RF-03 para datos maestros; RF-06 para reglas y series. RF-05, RF-08 y RF-09 se integran con el ciclo de emisión. No se afirma una solución fiscal integral.

**Alcance de la emisión (estado anterior a DT-17, 2026-11-05):** en esa iteración solo se emitían borradores ordinarios. El número, snapshots, control de cuota y evento se confirman en una misma transacción; una clave repetida devuelve el mismo documento. Los fallos revierten la reserva del contador y no dejan emisión parcial. La implementación posterior añadió rectificación/anulación, descritas en RF-05. En ese estado histórico el PDF seguía pendiente; PDF-01 lo incorpora según DT-23. Se rechazan casos C1/C2/C4 o base de retención no soportada.

### RF-05 — PARCIAL

**Redacción original v2.6:**

> RF-05. Rectificación y anulación de facturas. El prototipo incluirá un flujo básico de rectificación y anulación. Los documentos correctivos estarán vinculados al original y no alterarán retroactivamente la factura emitida. Los números emitidos no se reutilizarán. Se aplicará la matriz de permisos del Anexo B y el flujo funcional del Anexo C.

**Código relacionado:** `InvoicesController` crea una rectificativa sustitutiva completa como borrador editable copiado del original y crea anulaciones como `InvoiceRelation` append-only. La UI/API deriva «Anulada» del vínculo y la factura original conserva su estado emitido. INC-FUN-005 conserva el emisor del borrador al guardarlo y fija el emisor vigente al emitir la rectificativa. El cliente histórico se conserva. Está pendiente la verificación PostgreSQL del escenario ampliado. DT-17 registra el criterio de rectificación y anulación.

**Pruebas:** `RectificationDraftCopiesTheOriginalAndCancellationLeavesItUnchanged` pasó en PostgreSQL 17 temporal con la migración nueva. Verifica copia editable, emisión rectificativa, cuota adicional, anulación derivada, original inmutable y append-only.

**Falta:** añadir aserciones específicas para no reutilización de números y autorización HTTP de usuarios estándar/admin. La interfaz del flujo básico está implementada. Las rectificaciones por diferencias quedan fuera del alcance según DT-17.

**Dependencias:** requiere RF-04 y RF-06; debe informar el consumo de RF-08 conforme a la regla mensual que incluye facturas anuladas/rectificadas. Debe diseñarse junto con RF-09 para mantener trazabilidad.

### RF-06 — PARCIAL

**Redacción original v2.6:**

> RF-06. Reglas y numeración. Las reglas de cálculo y las series de numeración estarán configuradas por empresa dentro del alcance implementado. La emisión deberá resolver la concurrencia y conservar la versión de reglas aplicada.

**Código y rutas relacionados:** además de las versiones/rules configuradas, cada serie identifica ejercicio natural, tipo documental y código. La emisión reserva atómicamente el contador dentro de su transacción, conserva número/tipo/serie en el documento y bloquea modificar o borrar documentos emitidos. El endpoint emite documentos ordinarios y rectificativos.

**Mejoras de configuración fiscal:** INC-FUN-004 permite al administrador duplicar una versión editable o bloqueada mediante el alta vigente. INC-UX-001 permite quitar bloques aún sin guardar y conserva la deshabilitación para las reglas persistidas de versiones editables. INC-UX-002 actualiza los selectores de borradores e importación al volver a esas pantallas, manteniendo la selección y los cambios locales. La copia recibe su número al guardarse y queda disponible para selección expresa.

**Pruebas que aportan evidencia:** las pruebas PostgreSQL 17 temporales verifican unicidad, número por ejercicio/tipo/serie, emisión simultánea e idempotente, rollback de contador/auditoría, snapshots fiscales y emisión rectificativa. La ejecución anterior para RF-05/RF-08 pasó 21/21 con `tfg_runtime`; la ejecución integrada posterior de RF-07/RF-10 terminó históricamente 21/22 antes de corregir la discrepancia de contador documentada en la sección de verificación. La ejecución relacional posterior reportó 23/23.

**Falta para completar el RF:** seleccionar versiones automáticamente conforme a una política de vigencia aprobada. `EffectiveFrom`/`EffectiveTo` no activan automáticamente una versión.

**Dependencias:** se debe diseñar antes de completar RF-04; comparte definiciones fiscales y de importación con RF-07. Las reglas y su historial también alimentan snapshots y trazabilidad de RF-09.

### RF-07 — PARCIAL (carga HTTP, orquestación e interfaz)

**Redacción original v2.6:**

> RF-07. Importación masiva. El sistema podrá importar facturas mediante CSV/XLSX, validar estructura y datos, informar de errores por factura, continuar con registros independientes válidos y evitar duplicidades mediante idempotencia.

**Código relacionado:** DT-18/DT-19/DT-21, `ImportsController` (`POST /api/imports`), `ImportBatch`, `ImportResult`, `ImportedInvoiceFingerprint`, `ImportErrorDetail`, `ImportErrorDetailsConverter`, `InvoiceCanonicalizer`, lectores, agrupador, validador, `InvoiceImportOrchestrator`, `InvoiceCalculator`, `OrganizationUnitOfWorkRunner`, middleware de transacciones independientes y migraciones `20261105200545_AddInvoiceImportPersistence`, `20261107175927_AddImportResultFailures` y `20261108121921_AddImportResultErrorDetails`. El orquestador persiste borrador, resultado `Processed` y huella en una transacción; `Rejected` refleja validación funcional, `Duplicate` una huella existente y `Failed` un error técnico. El contrato funcional está en el Anexo A de v2.6.

**Contadores:** `TotalCount` es el número de operaciones detectadas; `ProcessedCount`, `RejectedCount`, `DuplicateCount` y `FailedCount` cuentan exclusivamente sus estados terminales mutuamente excluyentes. La transición terminal de resultado y su incremento se guardan en la misma unidad de trabajo; al finalizar, los contadores se vuelven a derivar de los resultados persistidos. En un lote finalizado, `TotalCount = ProcessedCount + RejectedCount + DuplicateCount + FailedCount`. En `Processing` puede haber resultados `Pending` o `Processing` fuera de esa suma. Una interrupción puede dejar estados no terminales: no hay reintento ni recuperación automática y no se afirma reconciliación ante cualquier fallo imaginable.

**Pruebas:** canonicalización v1 y vector SHA-256; `InvoiceImportFileReaderTests`, `InvoiceImportValidationTests`, `ImportBatchCountsTests` e `ImportsApiIntegrationTests` cubren lectura, agrupación/validación, estados, persistencia InMemory y contrato HTTP. La ejecución PostgreSQL 17 temporal del 2026-11-08 fue histórica: 21 superadas y 1 fallida por la discrepancia de `ProcessedCount` (3 borradores frente a 4 resultados terminales). Tras corregirla, la suite PostgreSQL/RLS posterior reportó 23/23 superadas con `tfg_runtime`, incluido el flujo HTTP y los errores JSONB; la suite backend sin PostgreSQL reportó 165/165. No se accedió a desarrollo.

**Falta:** recuperar/actuar manualmente tras una interrupción y completar auditoría junto con RF-09. No hay reintentos automáticos conforme a DT-18; los estados no terminales permiten identificar interrupciones, pero no se garantiza la reconciliación tras cualquier fallo imaginable. La ejecución relacional aporta evidencia para los escenarios probados con `tfg_runtime`, pero no sustituye pruebas de todos los casos límite ni evidencia de los grants efectivos de cada despliegue.

**Dependencias:** RF-01/RF-02 para permiso/aislamiento; RF-03 para clientes/productos; RF-04/RF-06 para creación y numeración coherente de facturas. Los lotes y resultados son origen de RF-10; permisos y errores deben integrarse con RF-09.

### RF-08 — PARCIAL

**Redacción original v2.6:**

> RF-08. Suscripción y límite mensual. El sistema asociará un plan a cada empresa y controlará el límite mensual de facturas. No se incluye una pasarela de pago real.

**Código relacionado:** `OrganizationSubscriptionController` ofrece consulta y cambio simulado del plan y su cuota máxima configurable en `BillingPlans`. No hay pagos. La emisión comprueba la cuota en la transacción y serializa el chequeo por organización con cambios de plan y emisiones concurrentes. Las suscripciones conservan historial.

**Pruebas:** PostgreSQL temporal verifica bloqueo al límite concurrente y cambio inmediato de plan con prorrateo inclusivo; pruebas unitarias verifican fórmula/redondeo.

**Falta:** ejecutar la nueva cobertura PostgreSQL/RLS del alta automática, la ampliación y la renovación. El catálogo predeterminado incluye BASIC de 50. DT-17 mantiene el consumo de las rectificativas y de los documentos anulados. Los límites no incorporan precios ni pasarela.

**Dependencias:** RF-04 debe aportar emisiones y contabilización; RF-05 determina el tratamiento de anuladas/rectificadas. RF-01/RF-02 restringen consulta y gestión a la empresa correcta. No requiere pasarela real.

### RF-09 — PARCIAL

**Redacción original v2.6:**

> RF-09. Integridad y trazabilidad. Las operaciones relevantes quedarán identificadas y los mecanismos de hash o encadenamiento seleccionados permitirán evaluar la integridad de los registros. Los documentos emitidos y los eventos históricos no se reescribirán para ocultar cambios.

**Código y persistencia relacionados:** `AuditEvent` registra actor, organización, acción, entidad, fecha y payload JSON mínimo para emisión/cambio de plan. En PostgreSQL se protege contra UPDATE/DELETE y el rol runtime solo tiene SELECT/INSERT. No se implementó hash ni encadenamiento.

**Pruebas:** PostgreSQL temporal verifica inserción transaccional del evento de emisión, rollback ante error y denegación de UPDATE/DELETE al runtime.

**Falta:** definir cobertura de operaciones relevantes y cadena/verificador de integridad, añadir eventos a otros módulos y documentar verificación reproducible. Un hash no es una firma electrónica ni una garantía jurídica autónoma.

**Dependencias:** es transversal. Su modelo y límites deben diseñarse antes de implementar las escrituras de RF-03 a RF-08; la evidencia funcional se completa a medida que esos casos de uso se construyan. La política de conservación y acceso sigue pendiente en `docs/PENDIENTES_Y_SUPUESTOS.md`.

### RF-10 — PARCIAL (consultas backend e interfaz)

**Redacción original v2.6:**

> RF-10. Historial de importaciones y errores. Todos los usuarios de una empresa podrán consultar el historial y los resultados de las importaciones de su empresa, aunque no tengan permiso para importar. El contenido de los informes y registros técnicos se minimizará y protegerá.

**Código relacionado:** `ImportHistoryController` expone `GET /api/imports` y `GET /api/imports/{id}` con DTOs propios. El listado usa `AsNoTracking`, filtros tenant-scoped, proyección SQL, orden estable descendente y paginación (`page` predeterminado 1, `pageSize` predeterminado 20 y máximo 100). El detalle incluye resultados ordenados por primera fila de origen, iniciador, contadores, `EmittedCount` y `ErrorDetails` si están disponibles. No se debe confundir el middleware/log de errores HTTP con el historial funcional de cargas.

**Pruebas:** EF InMemory y PostgreSQL 17 temporal verifican miembros sin permiso de importación, 401 anónimo/sin membresía activa, listado, orden descendente estable, paginación, detalle, resultados y orden por fila, 404 para lote ajeno y visibilidad RLS de lotes/resultados/huellas. Las pruebas del detalle verifican `ErrorDetails` y su orden; el flujo relacional posterior a DT-21 reportó 23/23 casos superados. No se mide latencia ni tamaño de respuesta bajo carga.

**Falta y límites:** el detalle no pagina resultados propios y puede devolver hasta 100.000 operaciones; medir latencia/tamaño bajo carga antes de producción. La migración `ErrorDetails` es nullable, por lo que registros anteriores a su incorporación pueden carecer del detalle completo. Los escalares heredados se conservan por compatibilidad; la API no infiere campos a partir de ellos y mantiene `AffectedFields: null`. Los miembros activos acceden sin permisos `ImportInvoices`/`ViewImportHistory`; se conserva el 401 vigente del middleware para un usuario autenticado sin membresía activa. Los lotes ajenos se ocultan con 404.

**Tamaño:** DT-19 permite hasta 100.000 filas y por ello hasta 100.000 resultados si cada fila tiene un `ID_Operacion` distinto. El endpoint de detalle devuelve todos los resultados del lote en una respuesta, como pide el alcance actual; su tamaño de respuesta debe medirse antes de producción y podría justificar paginación adicional.

**Dependencias:** depende de RF-07 para producir el historial y de RF-01/RF-02 para autorización/aislamiento. La política de minimización de datos y conservación de v2.6 debe aplicarse también a los errores.

**Verificación integrada PostgreSQL (2026-11-08, evidencia histórica anterior a la corrección):** `scripts/Test-RlsInNativePostgres.ps1` creó un clúster PostgreSQL 17 desechable con puerto loopback aleatorio, roles de prueba y aplicó las 12 migraciones disponibles entonces. La suite terminó 21/22; una aserción funcional detectó que para 3 borradores y 1 rechazo POST informa `ProcessedCount=3` y detalle histórico `ProcessedCount=4` más `RejectedCount=1`. El clúster se detuvo y eliminó; no se conectó a la base de desarrollo.

**Corrección y validación posterior de contadores (2026-11-08):** DT-21 establece categorías mutuamente excluyentes. `ImportBatchCounts` cuenta solo resultados `Processed` en `ProcessedCount`, y POST responde desde el contador persistido común con el historial. Las pruebas incluyen 3 procesadas + 1 rechazada = total 4, resultados individuales y estados pendientes durante `Processing`. La ejecución backend sin PostgreSQL posterior reportó 165/165; la ejecución PostgreSQL/RLS posterior reportó 23/23 y cubrió la regresión relacional. No se ejecutó ninguna prueba durante esta actualización documental. RF-07/RF-10 siguen parciales por los límites funcionales y de cobertura descritos.

## 5. Mapa de dependencias

```text
RF-01 Identidad/autorización ─┬─> RF-02 Contexto tenant/RLS ─┬─> RF-03 Datos maestros
                              │                               ├─> RF-04 Facturación
                              │                               ├─> RF-07 Importación
                              │                               ├─> RF-08 Suscripción
                              │                               └─> RF-10 Historial
                              └───────────────────────────────> permisos de todos los módulos

RF-03 Datos maestros ──────────────> RF-04 Facturación <──────── RF-06 Reglas/numeración
                                         │   │  │                      │
                                         │   │  └─> RF-08 Cuota       └─> RF-07 Importación
                                         │   └────> RF-09 Integridad
                                         └────────> RF-05 Rectificación/anulación
                                                       │
                                                       └─> cuota RF-08 y auditoría RF-09

RF-07 Importación ──────────────────────> RF-10 Historial/errores
RF-09 Integridad/trazabilidad: transversal a cambios relevantes de RF-03 a RF-08
```

### Orden y trabajo paralelo

1. **Primero:** cerrar la base de autorización y el tenant (RF-01/RF-02), más diseñar contratos de auditoría RF-09 para no parchear después cada escritura.
2. **Después:** completar datos maestros RF-03 y modelar reglas/series RF-06. Los formularios maestros y la configuración de reglas pueden desarrollarse en paralelo si se acuerdan antes sus claves y contratos.
3. **Luego:** implementar emisión y consulta de facturas RF-04. La emisión depende de datos maestros y numeración concurrente; no conviene implementar importación antes de disponer de este caso de uso común.
4. **A continuación:** RF-05 usa factura emitida, numeración y snapshots; RF-08 puede desarrollar catálogo/periodos en paralelo, pero su límite debe integrarse en la misma frontera transaccional de emisión.
5. **Finalmente, sobre contratos estables:** RF-07 ingiere usando el mismo motor de facturación y reglas; RF-10 consulta sus resultados. El parser de archivos puede elaborarse en paralelo con RF-04, pero su integración/aceptación depende de RF-03, RF-04 y RF-06.
6. **RF-09 acompaña todas las fases:** diseño previo, escritura de eventos en cada caso de uso y pruebas/verificación al cierre; no debe posponerse toda la auditoría hasta después de emitir documentos.

Riesgos de adelantar trabajo: importar facturas antes de fijar el contrato de emisión crea una segunda lógica de cálculo; introducir cuotas después permite emitir por encima del límite bajo concurrencia; configurar RLS solo para tablas iniciales deja nuevas entidades tenant sin protección; y posponer snapshots/auditoría obliga a alterar modelos y transacciones ya utilizados.

## 6. Fases de desarrollo propuestas

Las fases siguientes conservan la hoja de ruta inicial; no son un estado actual ni decisiones nuevas. Los endpoints indicados eran contratos previstos en esa planificación. Para el estado implementado prevalecen el resumen, las fichas RF y la evidencia fechada más reciente.

### Fase 0 — Cierre transversal de identidad, tenant y contratos de integridad

- **RF:** completar RF-01 y RF-02; diseño previo de RF-09.
- **Objetivo:** fijar autorización por operación, pertenencia activa, sucesión acordada, contexto RLS y límites de transacción antes de añadir datos de negocio.
- **Entidades/servicios:** ampliar membresía/administración si los casos aprobados lo requieren; servicio de sucesión normal y operación excepcional acotada y auditada conforme a F-06/F-07; contratos de evento de auditoría.
- **Endpoints/UI previstos:** gestión de miembros/permisos y sucesión administrativa; pantallas de usuarios y permisos, sin exponer acceso global a datos de empresa.
- **Pruebas:** autorización de cada rol, antiforgery/sesión, cambio transaccional de administrador, denegación global ordinaria, pruebas PostgreSQL RLS con rol runtime en cada tabla existente y conexión reutilizada.
- **Aceptación:** acciones de membresía solo las ejecuta el actor autorizado; se mantiene un único administrador activo; admin global excepcional solo cambia rol y queda auditado; peticiones directas entre empresas son denegadas por backend y RLS; grants de despliegue verificados por separado.

### Fase 1 — Datos maestros y configuración de reglas/series

- **RF:** RF-03 y RF-06.
- **Dependencias:** fase 0.
- **Estado actual:** gestión de clientes/productos y configuración fiscal/series disponible parcialmente; no se completan los criterios de RF-03 ni RF-06.
- **Entidades/servicios:** clientes, productos/conceptos y configuración fiscal soportada; reglas/versiones y series por empresa; validadores de datos.
- **Endpoints/UI previstos:** CRUD autorizado para empresa/clientes/productos; lectura/edición de reglas fiscales y series; formularios/listados y confirmaciones de configuración.
- **Pruebas:** validación de datos, permisos admin/concesiones individuales, aislamiento por tenant, vigencia de versiones, restricciones únicas de series y casos de cálculo apoyados en reglas.
- **Aceptación:** los datos maestros solo se mantienen con permiso y dentro de una empresa; cada emisión futura puede referenciar una versión concreta de regla y resolver una serie sin duplicar números bajo concurrencia.

### Fase 2 — Ciclo esencial de factura

- **RF:** RF-04.
- **Dependencias:** fases 0–1.
- **Entidades/servicios:** factura, líneas, borrador, instantánea de datos de emisión, cálculo, emisión/numeración y adaptador de PDF.
- **Endpoints/UI previstos:** crear/editar borrador, calcular/consultar, emitir, consultar factura y descargar/generar PDF; listados/detalle/editor.
- **Pruebas:** cálculos deterministas para las reglas soportadas, persistencia de snapshot, permisos, RLS, transacción de emisión, colisiones concurrentes de numeración, coherencia del PDF respecto del documento emitido.
- **Aceptación:** flujo desde borrador hasta emisión con instantánea reproducible; documento consultable y PDF descargable; no se modifica retroactivamente la instantánea emitida.

### Fase 3 — Rectificación y anulación

- **RF:** RF-05.
- **Dependencias:** fase 2 y reglas/series de fase 1.
- **Entidades/servicios:** documento/registro correctivo vinculado, motivo/estado según diseño aprobado, transición de anulación y relación con original.
- **Endpoints/UI previstos:** operación de rectificación y anulación desde factura; vista de documentos relacionados.
- **Pruebas:** acceso admin y usuario estándar; vínculo al original; inmutabilidad de emitida; no reutilización de numeración; atomicidad y concurrencia.
- **Aceptación:** se genera un elemento nuevo vinculado al original, el original no se altera/elimina, ningún número emitido se reutiliza y la operación respeta la matriz del Anexo B/C.3.

### Fase 4 — Importación e historial

- **RF:** RF-07 y RF-10.
- **Dependencias:** fases 0–2 y RF-06; puede prototiparse el parser de manera aislada antes de la fase 2, pero la integración requiere el motor común de emisión.
- **Entidades/servicios:** modelo tenant-scoped con lotes/resultados/huella, lector CSV/XLSX, validador, orquestador por factura, endpoints de carga/consulta y pantallas React parciales.
- **Endpoints/UI:** carga CSV/XLSX con resultado y selector explícito; consulta paginada del historial y detalle; implementación parcial, con límites de datos y RLS descritos arriba.
- **Pruebas:** suite unitaria y pruebas HTTP de carga/historial con EF InMemory. La ejecución PostgreSQL temporal histórica anterior a DT-21 (21/22) verificó el recorrido HTTP, modelo y RLS, con la incidencia de contador descrita arriba. La ejecución relacional posterior reportó 23/23 superadas e incluyó la regresión del contador; la suite backend sin PostgreSQL reportó 165/165. No implementar reintentos automáticos, conforme a DT-18.
- **Aceptación:** el recorrido principal del contrato A de v2.6 se ejercitó en PostgreSQL; se corrigió la discrepancia de `ProcessedCount` entre POST e historial para lotes mixtos y la regresión relacional posterior se reportó superada. RF-07 sigue parcial por recuperación manual, auditoría integral, selección fiscal automática y los límites descritos.

### Fase 5 — Suscripciones y límites

- **RF:** RF-08.
- **Dependencias:** fase 0 y ciclo de emisión de fase 2; integración considera RF-05.
- **Entidades/servicios:** catálogo de planes de demostración, suscripción por empresa, periodo/contratación y cómputo mensual atómico.
- **Endpoints/UI previstos:** consulta/cambio simulado de plan y límites; pantalla de plan, consumo y resultado de cambio. No se prevé endpoint de cobro real.
- **Pruebas:** mes natural, alta a mitad de mes y prorrateo, inclusión de anuladas/rectificadas en consumo, cambio de plan, límite alcanzado y solicitudes concurrentes en la frontera de emisión.
- **Aceptación:** cada empresa tiene plan y el backend impide superar el límite mensual en la transacción adecuada; comportamiento de conteo y prorrateo coincide con Anexo C.6; no existe integración de cobro.

### Fase 6 — Integridad y aceptación transversal

- **RF:** completar RF-09 y volver a verificar RF-01–RF-08 en conjunto.
- **Dependencias:** el esquema de eventos se diseña desde fase 0; esta fase consolida evidencia sobre todos los casos de uso implementados.
- **Entidades/servicios:** almacenamiento de eventos relevantes, mecanismo de hash/encadenamiento seleccionado, verificador de integridad y reglas de conservación/acceso aprobadas.
- **Endpoints/UI previstos:** solo los necesarios para consulta técnica/auditoría autorizada y para la memoria; no implica acceso del administrador global a datos empresariales.
- **Pruebas:** cobertura de operaciones/resultado, modificación/eliminación detectada, secuencia/concurrencia, transacción y permisos; ausencia de datos sensibles innecesarios en logs.
- **Aceptación:** eventos relevantes identificables; integridad reproduciblemente evaluable; documentos emitidos e historia no reescritos; memoria distingue alcance probado y no probado. Un hash no se presenta como firma electrónica ni como garantía jurídica autónoma.

## 7. Discrepancia sobre la referencia a 37 RF

La comparación entre versiones explica por qué este inventario no contiene una lista de 37 RF:

- La especificación vigente v2.6 consolida RF-01 a RF-10 y clasifica RF-36 como referencia histórica.
- La versión histórica v2.0 también consolidaba diez requisitos. La v2.6 la sustituyó.
- La versión histórica v1.139 enumeraba RF-01 a RF-32. Su lista no incluía RF-33 a RF-37.
- `DECISIONES_TECNICAS.md`, `PENDIENTES_Y_SUPUESTOS.md`, `MATRIZ_TRAZABILIDAD.md`, README y los demás documentos técnicos localizados no aportan una lista aprobada de 37 RF.

Por tanto, este inventario cubre **solo los diez RF de la versión aprobada vigente**. No reconstruye los cinco identificadores ausentes ni mezcla requisitos históricos, decisiones o criterios derivados con los RF actuales.

## 8. Riesgos y asuntos pendientes

1. RF-01/RF-02 deben completarse antes de exponer operaciones de negocio; RLS solo cubre las tablas actuales.
2. Verificar los grants efectivos de despliegue por separado: la batería PostgreSQL desechable prueba RLS con permisos amplios y no certifica privilegio mínimo del servidor objetivo.
3. Mantener la emisión integrada con nuevos flujos (importación y correctivas) sin duplicar cálculo, cuota ni snapshots.
4. La importación debe usar el mismo dominio/cálculo que la emisión manual; no crear un segundo camino fiscal.
5. Cerrar política de expiración/revocación de sesiones, conservación de datos, verificación y restauración de copias según los pendientes documentados. La restauración corresponde a RNF-08, no se cuenta como RF.
6. Hay pruebas automatizadas frontend con Node/Vite SSR y respuestas HTTP simuladas; no acreditan integración visual en navegador. La suite frontend posterior a 3E.4-B reportó 33/33 pruebas superadas, incluido el detalle de `ErrorDetails`.
7. La selección automática de versión fiscal sigue pendiente. La repetición relacional posterior a la corrección de contadores reportó 23/23 pruebas superadas, pero la integración no se considera cerrada por los límites indicados.

## 9. Indicadores de avance

- RF completos: **0/10 (0 %)**.
- RF parciales: **10/10 (100 %)**.
- RF no implementados: **0/10 (0 %)**.
- RF pendientes de validación: **0/10 (0 %)**.
- RF con alguna implementación operativa: **8/10 (80 %)**, sin contarlos como completos.
- RF-04 tiene emisión ordinaria y rectificativa operativa. RF-07 dispone de endpoint de carga, lectura, validación, orquestación/persistencia y UI parcial; RF-10 dispone de consultas backend y UI parcial. Los resultados nuevos pueden incluir errores estructurados con código, mensaje, fila y campo opcionales; registros anteriores pueden carecer de esos datos y `AffectedFields` heredado permanece nulo.

Estos indicadores describen los diez RF de v2.6, no el porcentaje de avance total del TFG, la cobertura de requisitos no funcionales ni el cumplimiento normativo.

### Evidencia anterior: emisión transaccional, suscripción y auditoría — 2026-11-05

- Migración `20261105172729_TransactionalInvoiceIssuance`, creada con EF Tools 10.0.13. EF Runtime/Design son 10.0.13 y Npgsql EF 10.0.3. `migrations has-pending-model-changes` concluyó que no hay diferencias entre modelo y snapshot.
- Backend en esa iteración: `dotnet build backend/TFG.sln --no-restore` correcto (0 advertencias, 0 errores). Suite completa: 94 superadas, 0 fallidas y 21 omitidas; este conteo es previo al caso correctivo añadido después.
- Frontend: `npm run build` y `npm run lint` correctos.
- PostgreSQL en esa iteración: el script aplicó nueve migraciones a un clúster PostgreSQL 17 desechable; `tfg_runtime` superó 19/19 pruebas. La evidencia vigente de rectificación y anulación está registrada en la sección siguiente.
- La migración no se aplicó a `tfg_facturacion` de desarrollo. No se conectó ni alteró roles, grants o datos allí.
- RF-04, RF-06, RF-08 y RF-09 seguían parciales en esa fecha; RF-05 aún no estaba implementado. Este estado quedó actualizado por la evidencia posterior de DT-17 descrita a continuación. PDF, importación y cadena/verificación de auditoría permanecen pendientes.

### Validación final RF-05 y sincronía EF — 2026-11-05

- `dotnet ef migrations has-pending-model-changes` con EF Tools 10.0.13 y configuración de diseño ficticia: **No changes have been made to the model since the last migration**. No se abrió conexión a ninguna base.
- El snapshot contiene `DocumentType`, `RelatedInvoiceId`, `InvoiceRelation`, sus restricciones e índices; la migración `20261105182639_InvoiceRectificationAndCancellation` está reflejada en el modelo final.
- PostgreSQL 17 temporal: migración aplicada en el clúster desechable y 20/20 pruebas RLS superadas; el clúster se detuvo y eliminó.
- RF-05: **PARCIAL**, con flujo básico validado. No se declara completo porque PDF y cobertura automatizada de la matriz HTTP de permisos y no reutilización de número aún requieren evidencia.
- No se accedió ni modificó PostgreSQL de desarrollo.
