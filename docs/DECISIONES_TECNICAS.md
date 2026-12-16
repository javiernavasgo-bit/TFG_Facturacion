# Registro de decisiones técnicas

## Lectura de las evidencias históricas (integración 2026-12-16)

Los apartados fechados describen el estado de aquella revisión, no el estado actual de una base de datos. La publicación integrada contiene 17 migraciones y las pruebas de historial, canonicalización, auditoría, facturas e importación concurrente. Los resultados del desarrollo y de la instalación pública anterior no se atribuyen automáticamente a esta integración. Las nuevas comprobaciones y sus límites se indican en el README. No se consulta ni actualiza la base habitual durante esta integración.

## Registro histórico del desarrollo posterior

## RF09-3A — Sellado de facturas y relaciones (2026-11-24)

- **Decisión aprobada:** sellar las facturas al emitirlas y las relaciones al crearlas, mediante los contratos existentes `Invoice`, `RectificationRelation` y `Cancellation` v1. Una rectificativa permanece sin sello de factura mientras sea borrador; su relación ya está sellada. Anular no modifica el documento original.
- **Motivo y alternativa:** se utiliza un auxiliar explícito en los puntos de consolidación, sin ampliar el interceptor de auditoría ni añadir transacciones. Este auxiliar no consulta ni persiste; rechaza sobrescribir un sello. Los instantes nuevos se asignan en UTC y microsegundos antes de calcular la huella.
- **Persistencia:** la migración 17, `20261124125202_AddInvoiceIntegrity`, añade dos campos anulables a cada entidad, sin valores predeterminados ni backfill. Los CHECK validan pares y excluyen sellos de borradores. Los triggers exigen evidencia al insertar emitidas, transformar borradores en emitidas e insertar relaciones. Una emitida histórica no exige backfill; los triggers previos siguen prohibiendo sus modificaciones y las de relaciones, incluidos los sellos.
- **Seguridad y compatibilidad:** no cambian políticas, FORCE RLS, privilegios runtime, RLS-02, contratos canónicos ni deduplicación. No hay funciones SECURITY DEFINER. La base de datos verifica presencia/formato, no recalcula SHA-256. El hash no es una firma electrónica ni una garantía jurídica autónoma.
- **Requisitos y evidencia:** RF-04, RF-05, RF-09 y RNF-03/RNF-04. La implementación y sus pruebas PostgreSQL están preparadas; la ejecución relacional está pendiente porque CIM deniega la identificación de procesos en el entorno de Codex. La matriz distingue la evidencia ejecutada de esa validación pendiente.
- **Despliegue:** no se ha aplicado esta migración a la base habitual. Deben completarse las campañas aisladas y autorizar por separado copia y actualización, con la API detenida y una versión compatible preparada. RF09-3B queda fuera de esta fase.

## RF09-2 — Sellado de eventos de auditoría (2026-11-24)

- **Decisión aprobada:** sellar los nuevos `AuditEvent` mediante el contrato `FacturaFlow.RF09.Audit` v1 y SHA-256. El interceptor se registra incondicionalmente al final de `ApplicationDbContext.OnConfiguring`, comparte la rutina síncrona/asíncrona, detecta cambios y rechaza identificadores temporales antes de normalizar la fecha a UTC y microsegundos. No se atribuye prioridad absoluta frente a extensiones futuras.
- **Motivo y alternativas:** un servicio explícito podría omitirse; un cálculo anterior a `base.SaveChanges` precedería a los interceptores existentes. El registro central cubre también los contextos construidos manualmente, sin conexiones ni transacciones adicionales.
- **Persistencia:** la migración 16, `20261124083217_AddAuditEventIntegrity`, añade versión y huella opcionales, sin valores predeterminados ni backfill. `CK_AuditEvent_Integrity` conserva históricos con ambos campos nulos; `TR_AuditEvent_RequireIntegrity` exige evidencia v1 en inserciones nuevas y rechaza con SQLSTATE 23514. La función usa seguridad del invocador y no recalcula SHA-256. El trigger append-only, RLS-02 y los privilegios runtime se mantienen.
- **Consecuencias:** los históricos no adquieren cobertura criptográfica. Un hash de formato válido pero incorrecto puede superar la validación SQL; la correspondencia exige recomputación. No se implementan una firma, una cadena ni una garantía jurídica. `Down` elimina las columnas y pierde las huellas almacenadas.
- **Despliegue:** requiere coordinar la parada de la API antigua, la migración y el arranque del backend actualizado. No ejecutar el modelo nuevo contra el esquema de 15 migraciones. No se autoriza aplicar la 16 a la base habitual en esta fase.
- **Requisitos afectados:** RF-09, RNF-04 y regresión de RF-02/RNF-02. No cambia la canonicalización de deduplicación ni incorpora sellos de facturas, relaciones o importaciones.
- **Evidencias:** RF09-2A superó 32 pruebas nuevas dentro de 348 sin PostgreSQL. RF09-2B confirma compilación sin errores/advertencias, sintaxis PowerShell 5.1 y coincidencia modelo/snapshot con EF Tools 10.0.13. Las campañas finales aisladas superan auditoría 1/1 (escenarios agrupados), RLS 28/28, PG-CAN 4/4 e histórica 1/1, sin fallos ni omisiones. El preflight supera sus tres etapas: lectura, aplicación de 16 migraciones y repetición sin pendientes. Se comparan exactamente las 50 políticas antes/después de 15→16; los siete tipos de evento existentes tienen huella recomputable. Los seis clústeres utilizados, incluida una primera ejecución de auditoría repetida al ampliar esa comparación, se detuvieron y eliminaron. Los TRX y el informe saneado se referencian en la matriz; esa repetición no se suma al total final.
- **Compatibilidad histórica:** el ensayo 14→15 fija ambas llamadas de avance a la migración 15 y utiliza un inventario independiente de la última versión.

Añade aquí las decisiones aprobadas durante el desarrollo.

Formato:
- ID:
- Fecha:
- Decisión:
- Motivo:
- Alternativas consideradas:
- Consecuencias:
- Requisitos afectados:
- Pruebas/evidencias necesarias:

No registres una propuesta de Codex como decisión aprobada hasta que el usuario la confirme.

## Decisiones funcionales aprobadas por el usuario

### F-01. Pertenencia de usuarios y administración de empresa
- **Fecha:** 2026-10-20
- **Estado:** aprobada por el usuario; decisión funcional.
- **Decisión:** cada usuario pertenece exclusivamente a una empresa. Una empresa puede tener varios usuarios y mantiene un único administrador activo en cada momento. Los demás usuarios son usuarios estándar, con permisos diferenciados.
- **Motivo:** fijar el modelo funcional de pertenencia y administración de las empresas.
- **Alternativas consideradas:** se descarta que un usuario pertenezca simultáneamente a varias empresas. No se han aprobado otras alternativas.
- **Consecuencias:** el modelo de identidad y pertenencia deberá representar una relación usuario-empresa exclusiva y distinguir al administrador activo de los usuarios estándar. La matriz funcional básica se concreta en F-03; su implementación y los detalles que permanecen pendientes se documentan por separado.
- **Requisitos afectados:** RF-01 y RF-02 de la especificación v2.6 (criterios consolidados originalmente en v2.0).
- **Pruebas/evidencias necesarias:** demostrar que una empresa admite varios usuarios, que un usuario no puede pertenecer a más de una empresa y que nunca hay más de un administrador activo por empresa.

### F-02. Sustitución del administrador de empresa
- **Fecha:** 2026-10-20
- **Estado:** aprobada por el usuario; decisión funcional.
- **Decisión:** como procedimiento normal, el administrador actual designa a un usuario estándar como sucesor. Si el administrador no está disponible, el administrador global puede iniciar un procedimiento excepcional y controlado de sustitución. La actuación excepcional debe quedar auditada, limitarse a gestionar el cambio de administrador y no conceder al administrador global acceso ordinario a facturas ni a otros datos empresariales.
- **Motivo:** permitir la continuidad de la administración de una empresa sin ampliar el acceso ordinario del administrador global a sus datos.
- **Alternativas consideradas:** se aprueba un procedimiento normal iniciado por el administrador y una vía excepcional iniciada por el administrador global cuando el administrador no esté disponible. No se han aprobado otros procedimientos.
- **Consecuencias:** el sistema deberá preservar la regla de un único administrador activo y dejar evidencia del procedimiento excepcional. La v2.6 concreta que se registra una referencia a autorización/evidencia externa, cuya revisión se realiza fuera del prototipo; la operación solo cambia el rol y no concede acceso a datos empresariales. No se implementará un flujo complejo de aprobaciones dentro de la aplicación.
- **Requisitos afectados:** RF-01 y RF-02; RNF-01, RNF-02 y RNF-04 de la especificación v2.6 (criterios consolidados originalmente en v2.0).
- **Pruebas/evidencias necesarias:** demostrar el procedimiento normal, el límite de un administrador activo y que la actuación excepcional queda auditada y no permite al administrador global consultar o modificar datos empresariales. Los criterios funcionales excepcionales se rigen por F-07 de v2.6; el diseño de autorización y las pruebas de seguridad siguen pendientes técnicamente.

### F-03. Matriz funcional básica de permisos por empresa
- **Fecha:** 2026-10-20
- **Estado:** aprobada por el usuario; decisión funcional.
- **Decisión:** todos los usuarios de una empresa pueden consultar sus facturas, crear y emitir facturas, y consultar el historial de importaciones, aunque no tengan permiso para importar. Todos los usuarios estándar pueden rectificar y anular facturas. El administrador puede conceder y revocar individualmente a cada usuario estándar los permisos de gestionar clientes, gestionar productos e importar facturas CSV/XLSX. Solo el administrador puede gestionar los usuarios de la empresa, conceder o revocar esos permisos, gestionar los datos fiscales de la empresa y gestionar su suscripción y límites.
- **Motivo:** fijar la distribución funcional básica de permisos entre usuarios de una misma empresa.
- **Alternativas consideradas:** no se han aprobado alternativas adicionales ni permisos distintos de los enumerados.
- **Consecuencias:** la autorización del backend aplicará estos permisos dentro de la única empresa a la que pertenece cada usuario. La especificación v2.6 y su Anexo B precisan que el administrador siempre tiene permisos operativos para clientes, productos e importación; los usuarios estándar requieren concesión individual. La v2.6 incluye rectificación/anulación en el flujo básico y las permite tanto al administrador como a usuarios estándar. Esta precisión complementa F-03 y no implica implementación.
- **Requisitos afectados:** RF-01, RF-03, RF-04, RF-05, RF-07, RF-08 y RF-10; RNF-01 y RNF-02 de la especificación v2.6 (criterios consolidados originalmente en v2.0).
- **Pruebas/evidencias necesarias:** probar la matriz con administrador y usuarios estándar, incluyendo permisos concedidos y revocados; comprobar que cualquier usuario de la empresa puede consultar facturas e historial de importaciones, que todos los usuarios estándar pueden rectificar/anular y que solo el administrador puede gestionar usuarios, permisos, datos fiscales, suscripción y límites. Añadir pruebas de aislamiento entre empresas.

## Propuestas técnicas no aprobadas

Las siguientes opciones son propuestas para evaluar; no constituyen decisiones aprobadas ni autorizan su implementación:

- **PT-01. Operación excepcional acotada:** evaluar una operación de backend específica para iniciar el cambio excepcional, separada de las rutas de facturación y datos empresariales, con permisos mínimos y registro de auditoría. Quedan por decidir su mecanismo de autorización, evidencias, transacción y controles contra abusos.
- **PT-02. Aislamiento del administrador global:** evaluar que las rutas técnicas del administrador global no establezcan contexto de empresa ni utilicen consultas de negocio, y que RLS deniegue el acceso empresarial cuando no exista un contexto autorizado. La estrategia concreta debe validarse junto con el diseño de roles, el contexto RLS y las pruebas.

## Registro de implementación técnica (no añade decisiones funcionales aprobadas)

### Configuración fiscal y series — 2026-11-03

- **Estado:** implementación técnica del prototipo; no declara aprobadas reglas fiscales ni semánticas funcionales que v2.6 deja pendientes.
- **Implementación:** `BillingRuleVersion` numerada por organización con tablas separadas `VatRule`, `ExemptionReason` y `WithholdingRule`; códigos únicos dentro de cada versión; tasas almacenadas con precisión técnica `numeric(12,6)`. No se precargan valores fiscales. IVA 0 % y exención se conservan como conceptos separados. `ApplicationBaseCode` es un código configurable sin semántica fiscal automática.
- **Vigencia:** `EffectiveFrom`/`EffectiveTo` son fechas opcionales almacenadas. No se determina inclusión de límites, solapamientos ni selección/activación automática. Estas decisiones siguen pendientes y deben cerrarse antes de usar versiones para facturas.
- **Inmutabilidad:** el almacenamiento impide editar una versión y sus filas hijas después de marcarse usada. La futura emisión deberá marcar la versión usada dentro de su misma transacción.
- **Series:** `InvoiceSeries.Code` es único por organización. El administrador proporciona el contador inicial; `NextNumber` se incrementa atómicamente dentro de una transacción externa. No se fija formato visual, reinicio por calendario ni numeración de rectificativas. La reserva todavía no se consume desde un flujo de emisión.
- **Motivo y consecuencias:** dejar operativas las pantallas de configuración y preparar una reserva concurrente, sin inventar tasas, vigencias ni formatos. La migración `20261103163720_AddBillingRulesAndInvoiceSeries` añade RLS habilitado/forzado y permisos runtime mínimos para esas tablas.
- **Evidencia obtenida:** build backend correcto (0 advertencias/errores), 64 pruebas generales superadas (las 15 RLS optativas se ejecutaron aparte), comprobación EF sin cambios pendientes y 15/15 pruebas PostgreSQL 17 temporales con `tfg_runtime`. La migración solo se aplicó al clúster temporal, que se eliminó. No cambia F-03 ni crea decisiones fiscales nuevas.
- **Requisitos afectados:** RF-02 parcial, RF-06 parcial y preparación técnica de RF-04/RF-05.

## Decisiones funcionales aprobadas consolidadas en v2.6

Las decisiones siguientes se incorporan desde el anexo fechado el 2026-10-28 de la fuente v2.6. Son decisiones de alcance funcional; sus detalles técnicos pendientes se mantienen en `PENDIENTES_Y_SUPUESTOS.md`.

### F-04. Autenticación del prototipo
- **Fecha:** 2026-10-28.
- **Estado:** criterio funcional adoptado para el prototipo en v2.6.
- **Decisión:** utilizar ASP.NET Core Identity para registro, inicio de sesión y gestión de credenciales; no exigir verificación de correo; ofrecer recuperación sencilla de contraseña para demostración; no incorporar MFA ni proveedores externos de identidad.
- **Motivo:** usar un flujo estándar y proporcionado al prototipo académico.
- **Pendiente técnico:** cookies/sesiones, CSRF, almacenamiento seguro de credenciales y su invalidación.
- **Requisitos afectados:** RF-01 y RNF-01 de v2.6.
- **Pruebas/evidencias necesarias:** registro, autenticación, recuperación y denegación de operaciones protegidas sin identidad válida; pruebas de sesión/CSRF conforme al diseño técnico.

### F-05. Permisos de rectificación y anulación
- **Fecha:** 2026-10-28.
- **Estado:** criterio funcional adoptado para el prototipo en v2.6.
- **Decisión:** usuarios estándar y administrador de empresa pueden rectificar y anular facturas en el flujo básico. La factura emitida no se edita ni elimina; se crea un documento o registro vinculado al original y no se reutilizan números emitidos.
- **Motivo:** cerrar los permisos y conservar la trazabilidad de los documentos emitidos.
- **Requisitos afectados:** RF-05, RF-01 y RF-02 de v2.6.
- **Pruebas/evidencias necesarias:** permisos por rol, vínculo al documento original, inmutabilidad de la factura emitida y no reutilización de numeración.

### F-06. Sucesión normal del administrador
- **Fecha:** 2026-10-28.
- **Estado:** criterio funcional adoptado para el prototipo en v2.6.
- **Decisión:** el administrador actual selecciona y confirma a un usuario estándar como sucesor; el cambio es transaccional y mantiene un único administrador activo.
- **Pendiente técnico:** actualización/invalidez de sesiones y tratamiento de operaciones en curso.
- **Requisitos afectados:** RF-01 y RF-02 de v2.6.
- **Pruebas/evidencias necesarias:** transición atómica, rol previo y nuevo, y restricción de un único administrador activo.

### F-07. Sucesión excepcional del administrador
- **Fecha:** 2026-10-28.
- **Estado:** criterio funcional adoptado para el prototipo en v2.6.
- **Decisión:** cuando el administrador de empresa no esté disponible, el administrador global puede iniciar un cambio restringido. Se registra iniciador, empresa, sucesor, fecha/hora, motivo y referencia a autorización/evidencia externa. La revisión de la evidencia ocurre fuera del prototipo. La operación solo cambia el rol y no concede acceso a datos empresariales; no se implementa un flujo complejo de aprobaciones.
- **Motivo:** permitir continuidad administrativa con alcance restringido.
- **Requisitos afectados:** RF-01, RF-02 y RNF-01, RNF-02, RNF-04 de v2.6.
- **Pruebas/evidencias necesarias:** auditoría del cambio y pruebas que demuestren que el administrador global no puede acceder por ello a facturas ni otros datos empresariales.

### F-08. Historial de importaciones
- **Fecha:** 2026-10-28.
- **Estado:** criterio funcional adoptado para el prototipo en v2.6.
- **Decisión:** todos los usuarios de la empresa pueden consultar su historial de importaciones, aunque carezcan de permiso para importar. El Anexo C define orden descendente, paginación sencilla, información de estado/fecha/usuario/fichero/recuentos y errores cuando proceda; no incluye filtros avanzados ni periodos seleccionables.
- **Motivo:** separar el permiso para iniciar una importación del acceso al historial de la empresa.
- **Requisitos afectados:** RF-07, RF-10, RNF-02 y RNF-05 de v2.6.
- **Pruebas/evidencias necesarias:** visibilidad para todos los usuarios de la empresa, denegación entre empresas y minimización de los detalles de error.

## Decisiones técnicas aprobadas

### DT-01. Sesión web de Identity y protección CSRF
- **Fecha:** 2026-11-02.
- **Estado:** aprobada por el usuario para la SPA y la API.
- **Decisión:** utilizar la cookie de sesión de ASP.NET Core Identity para autenticar solicitudes del navegador y protección antiforgery para solicitudes que modifican estado. La API entrega el token antiforgery por un endpoint y acepta el token de solicitud en la cabecera `X-CSRF-TOKEN`. Las cookies se configuran `HttpOnly`; la cookie de autenticación es `Secure` y `SameSite=Lax`, y la cookie antiforgery `Secure` y `SameSite=Strict`.
- **Motivo:** permitir autenticación de navegador mediante Identity y mitigar CSRF en la SPA.
- **Alternativas consideradas:** autenticación bearer, que se descartó para este flujo por no corresponder a la opción aprobada por el usuario.
- **Consecuencias:** los clientes web deben obtener un token antiforgery antes de iniciar sesión y enviarlo en las operaciones POST protegidas. Las rutas API deniegan por defecto el acceso anónimo; las excepciones incluyen emisión del token, registro inicial, inicio de sesión y recuperación local restringida a `Development`/loopback. Las solicitudes protegidas vuelven a validar el estado de cuenta y membresía en base de datos; duración/expiración del ticket y revocación tras cambiar credenciales siguen pendientes.
- **Requisitos afectados:** RF-01 y RNF-01 de v2.6; criterios de autenticación del Anexo C.1.
- **Pruebas/evidencias necesarias:** probar acceso anónimo/autenticado, login válido e inválido, protección antiforgery, logout e invalidación de sesión; complementar con pruebas de permisos por membresía e integración con RLS.

### DT-02. Alta inicial, concesiones y contexto RLS por solicitud
- **Fecha:** 2026-11-02.
- **Estado:** aprobada por el usuario.
- **Decisión:** el registro inicial crea en una transacción una cuenta Identity, una organización y la membresía activa del usuario como administrador inicial. Las concesiones individuales de `ManageClients`, `ManageProducts` e `ImportInvoices` se almacenan como filas normalizadas vinculadas a la membresía y organización. En solicitudes autenticadas, una transacción contiene el contexto RLS: establecer `app.user_id` desde el identificador autenticado, leer la membresía activa propia, y solo después establecer `app.organization_id` desde esa membresía. Los valores se configuran como locales a la transacción para no persistir en conexiones reutilizadas. La tabla nueva de concesiones tendrá RLS forzado y políticas acotadas por la organización actual.
- **Motivo:** vincular identidad, empresa y rol inicial de forma atómica, mantener extensible la matriz de permisos y derivar el ámbito RLS de datos validados por servidor.
- **Alternativas consideradas:** almacenar los tres permisos como columnas de la membresía; se eligió una tabla normalizada. Usar valores de sesión persistentes para RLS; se eligió contexto local a la transacción por la reutilización del pool.
- **Consecuencias:** el login solo crea una sesión si la cuenta tiene membresía activa. En cada solicitud protegida, el middleware vuelve a comprobar que el usuario y su membresía estén activos y carga las concesiones vigentes antes de autorización; si la cuenta o membresía se desactiva, la siguiente solicitud protegida obtiene 401. Los endpoints anónimos no heredan la transacción/contexto de una cookie anterior. Los cambios de permiso se limitan a las tres concesiones aprobadas y solo los administradores activos pueden gestionarlas. La migración crea la tabla y sus políticas RLS; su aplicación a entornos compartidos requiere una autorización específica. Esta decisión no autoriza cambios de datos, roles, GRANTs ni ejecución contra PostgreSQL. Las pruebas RLS reales se ejecutaron en un clúster PostgreSQL 17 desechable; la matriz efectiva de privilegios del servidor de desarrollo sigue pendiente de verificación.
- **Requisitos afectados:** RF-01, RF-02, RF-03 y Anexo B de v2.6.
- **Pruebas/evidencias necesarias:** alta atómica, contexto derivado de Identity, autorización por rol, concesión/revocación, aislamiento entre empresas y reutilización segura del pool con el rol runtime real.

### DT-03. Entrega local del token de recuperación
- **Fecha:** 2026-11-02.
- **Estado:** aprobada por el usuario.
- **Decisión:** durante la demostración, la API devuelve el token de Identity para restablecer la contraseña únicamente si el entorno es `Development` y la dirección remota de la conexión es una dirección loopback no nula. La API no consume cabeceras reenviadas para esta comprobación; solo se deben habilitar si se configura y limita explícitamente un proxy confiable. La respuesta usa `no-store` y el token no se escribe en registros. Fuera de esas condiciones, los endpoints de recuperación no están disponibles.
- **Motivo:** probar la recuperación sin incorporar un servicio de correo o proveedor externo al prototipo.
- **Alternativas consideradas:** integrar correo SMTP para entregar enlaces; se difiere porque el usuario aprobó un token local para la demostración.
- **Consecuencias:** quien accede localmente al entorno de desarrollo puede usar el token para cambiar la contraseña. Este canal no es adecuado para despliegues.
- **Requisitos afectados:** RF-01 / RNF-01 y Anexo C.1 de v2.6.
- **Pruebas/evidencias necesarias:** recuperación completa local, respuesta genérica para cuentas inexistentes, rechazo cuando la dirección es nula o remota aunque incluya `X-Forwarded-For` con loopback, y endpoints no disponibles fuera de Development/loopback.

### DT-04. Lectura administrativa acotada de membresías mediante RLS
- **Fecha:** 2026-11-03.
- **Estado:** implementación técnica adoptada para cumplir las reglas R1–R4 aprobadas por el usuario.
- **Decisión:** la política de lectura de `OrganizationMembership` permite la fila propia con `app.user_id`. La lectura de otras membresías requiere además `app.user_id`, `app.organization_id` y el GUC transaccional local `app.organization_membership_management = 'true'`. La API solo establece ese último contexto dentro de la acción de concesión protegida por `ManagePermissions`; las operaciones futuras que necesiten leer membresías ajenas deberán aplicar su permiso correspondiente antes de establecerlo. RLS sigue restringiendo la lectura al `OrganizationId` actual.
- **Motivo:** separar el bootstrap de lectura propia del acceso a membresías requerido por operaciones administrativas, sin otorgar acceso por el mero contexto de organización.
- **Alternativas consideradas:** conservar lectura de todas las membresías de la organización para cualquier solicitud con contexto; se descartó por exceder R1. Usar `SECURITY DEFINER` o un rol de bypass; se descarta por las restricciones aprobadas.
- **Consecuencias:** se conserva la migración RLS existente y se añade una migración correctiva posterior a la tercera, para no reescribir historial que pudiera estar aplicado en otros entornos. El GUC personalizado puede ser establecido por quien tenga la credencial runtime; no protege frente a credenciales runtime comprometidas ni SQL arbitrario. La autorización de aplicación sigue siendo obligatoria.
- **Requisitos afectados:** aislamiento multiempresa; reglas R1–R4 aprobadas el 2026-11-03; DT-02.
- **Evidencia ejecutada:** las ocho pruebas `PostgresRlsIntegrationTests` pasaron en PostgreSQL 17 desechable con `tfg_runtime`, cubriendo contexto ausente, bootstrap propio, ocultación de pares, acceso administrativo limitado a su organización, limpieza de contexto y HTTP. Las pruebas no sustituyen la revisión de grants del servidor de desarrollo ni cubren credenciales comprometidas o SQL arbitrario.

### DT-05. Servicio autorizado para habilitar lectura administrativa de membresías
- **Fecha:** 2026-11-03.
- **Estado:** implementada por autorización expresa para resolver el pendiente de DT-04.
- **Decisión:** la interfaz general `IRlsContextInitializer` solo establece la identidad y organización de la petición. Un servicio específico de la API consulta `IAuthorizationService` con la política existente `OrganizationPermission:ManagePermissions` y, solo si se autoriza, establece directamente el GUC local. El setter no se expone desde infraestructura ni mediante una interfaz de inicialización inyectable en controladores. El atributo de autorización del endpoint se conserva.
- **Motivo:** evitar que un endpoint futuro habilite accidentalmente la lectura de membresías de terceros y no duplicar reglas de permisos.
- **Alternativas consideradas:** confiar únicamente en el atributo del controlador, que deja la capacidad operativa expuesta en una interfaz genérica; duplicar la regla del permiso en el servicio, que puede divergir de la política central. Ambas se descartan.
- **Consecuencias:** el servicio no recibe ni acepta identificadores de organización; la política RLS y el filtro de la consulta siguen limitando la operación a la organización del contexto. El GUC se establece dentro de la transacción actual con alcance local; no añade grants, roles privilegiados, `SECURITY DEFINER` ni bypass RLS. La operación de infraestructura fue retirada; el único setter queda privado al servicio autorizado de API.
- **Requisitos afectados:** aislamiento multiempresa, autorización de gestión de permisos, DT-04.
- **Pruebas/evidencias:** suite HTTP con EF InMemory verifica que el administrador activa una vez el contexto y que la petición de usuario estándar devuelve 403 sin incrementarlo. Una prueba arquitectónica verifica que infraestructura no expone públicamente el setter y que el controlador depende del servicio autorizado. Suite PostgreSQL 17 desechable: lectura propia y administrativa acotada, pares de otra organización invisibles, transacciones/rollback y limpieza de GUC.

### DT-06. Pruebas RLS con clúster PostgreSQL nativo desechable
- **Fecha:** 2026-11-03.
- **Estado:** procedimiento implementado y ejecutado.
- **Decisión:** cuando Docker no está disponible, `scripts/Test-RlsInNativePostgres.ps1` crea un clúster PostgreSQL 17 independiente bajo `%TEMP%`, enlazado exclusivamente a `127.0.0.1`, aprovisiona roles/base exclusivos, verifica la identidad del servidor y ejecuta las pruebas contra esa base. No usa el servicio PostgreSQL local.
- **Motivo:** producir evidencia RLS real sin depender de Docker ni alterar el servidor/base de desarrollo.
- **Alternativas consideradas:** usar una base temporal en el servidor compartido local, que colisionaría con los roles fijos de prueba y aumentaría el riesgo de tocar el entorno de desarrollo; se descarta.
- **Consecuencias:** el proceso requiere permiso de escritura en `%TEMP%` y que Windows permita a `initdb` crear el proceso auxiliar restringido. El script aborta antes de migrar si no coinciden ruta de datos, dirección, puerto, usuario, base o versión. La limpieza detiene el proceso y solo elimina su directorio temporal tras comprobar que no queda activo.
- **Requisitos afectados:** validación de RLS, reproducibilidad de migraciones, aislamiento entre organizaciones.
- **Pruebas/evidencias:** ejecución 2026-11-03 sobre PostgreSQL 17: las ocho pruebas pasaron; la suite comprobó las cuatro migraciones. El clúster terminó detenido y eliminado. No se utilizó `tfg_facturacion`.

### DT-07. Reparto de descuento global por mayores restos
- **Fecha:** 2026-11-03.
- **Estado:** concreción técnica aprobada en esta revisión; no es una exigencia literal de D15.
- **Decisión:** para repartir un descuento global manual se agrupan primero los importes netos por tratamiento fiscal y se utiliza el método de mayores restos (Hamilton) en unidades enteras de céntimo. Se calculan cocientes y restos con aritmética entera exacta; los céntimos residuales se asignan por resto descendente y los empates mediante una clave fiscal de negocio estable persistida en el snapshot. No se usa el orden de líneas ni identificadores sustitutos. Antes de emitir se comprueba que las bases participantes son no negativas, que el descuento es admisible y que las bases finales no son negativas. El método solo se aplica cuando todas las bases participantes son no negativas y el descuento no supera su suma.
- **Motivo:** satisfacer la distribución proporcional y la suma exacta que exige D15, con resultado reproducible e independiente del orden de entrada.
- **Alternativas consideradas:** redondear cada cuota por separado y ajustar después; cargar el residuo al último grupo o al de mayor base; repartir por orden de líneas. Se elige mayores restos por distribuir los céntimos conforme a las fracciones residuales sin sesgo de orden; la composición exacta de la clave de desempate sigue pendiente.
- **Consecuencias:** cada cuota asignada es un importe entero de céntimos y la suma coincide con el descuento global redondeado. D15 no especifica Hamilton ni el desempate: esta decisión es una concreción técnica adoptada ahora. No se aplica a la importación, que v2.6 A.3 limita a descuentos por línea, ni define el cálculo de documentos rectificativos.
- **Requisitos afectados:** RF-04 y RF-06; v2.6 Anexo A.3; D15 como criterio histórico de distribución.
- **Pruebas/evidencias necesarias:** exactitud de suma, diferencia de uno o varios céntimos, empate y desempate estable, invariancia al reordenar líneas, bases cero/no negativas, límite del descuento, `TreatmentKey` guardado y snapshot reproducible. Las pruebas aún deben implementarse y ejecutarse.

### DT-08. Aritmética entera para el reparto monetario
- **Fecha:** 2026-11-03.
- **Estado:** concreción técnica aprobada en esta revisión.
- **Decisión:** el reparto proporcional y sus residuos se calculan con enteros en unidades de céntimo y aritmética exacta; no se utilizan `float` ni `double` para esos importes. La capacidad de los productos intermedios debe comprobarse o permitir enteros de precisión suficiente.
- **Motivo:** evitar errores binarios y garantizar igualdad exacta entre el descuento distribuido y el importe global.
- **Alternativas consideradas:** coma flotante binaria o redondeo independiente en punto flotante; se descartan por no garantizar igualdad decimal exacta y reproducibilidad en los casos límite.
- **Consecuencias:** la representación monetaria del reparto es exacta a dos decimales. Permanecen pendientes la precisión intermedia de cálculos previos, los límites de magnitud y las escalas PostgreSQL `numeric(p,s)`; esta decisión no fija valores físicos.
- **Requisitos afectados:** RF-04, RF-06 y criterio histórico D15.
- **Pruebas/evidencias necesarias:** casos de importes pequeños y grandes, desbordamiento/capacidad, cuotas residuales y suma exacta; documentar precisión intermedia antes de fijar columnas. Pendiente de implementación y ejecución.

### DT-09. Sin compensación entre tratamientos fiscales
- **Fecha:** 2026-11-03.
- **Estado:** criterio de diseño aprobado en esta revisión.
- **Decisión:** la validación de bases imponibles se realiza individualmente por tratamiento fiscal. Una base negativa de un tratamiento no se compensa con una base positiva de otro.
- **Motivo:** preservar los grupos fiscales y no alterar su cálculo de IVA mediante una compensación entre tratamientos que no está respaldada por las fuentes.
- **Alternativas consideradas:** netear primero todas las líneas de la factura sin distinguir tratamiento; se descarta porque puede ocultar una base negativa y mezclar tratamientos con reglas diferentes.
- **Consecuencias:** la suma global de bases no basta para validar una factura ni para hacer elegible un reparto. En facturas ordinarias se aplica DT-10. Las rectificativas quedan sujetas a una definición funcional específica conforme a RF-05.
- **Requisitos afectados:** RF-04, RF-05 (límite pendiente para correctivas), RF-06 y v2.6 Anexo A.3.
- **Pruebas/evidencias necesarias:** grupo positivo y grupo negativo con total conjunto positivo; ninguna base negativa se oculta por suma entre tratamientos. El resultado para ordinarias se cubre con DT-10; rectificativas pendientes.

### DT-10. Rechazo de facturas ordinarias con base fiscal negativa
- **Fecha:** 2026-11-03.
- **Estado:** criterio funcional conservador aprobado expresamente en esta revisión.
- **Decisión:** no se emite una factura ordinaria cuando cualquiera de sus tratamientos fiscales presenta una base imponible negativa después de agregar sus líneas netas. La validación identifica el tratamiento que causa el rechazo y proporciona información suficiente para que el usuario corrija la operación. Esta decisión no se extiende automáticamente a documentos rectificativos.
- **Motivo:** hacer cumplir el invariante de bases no negativas de v2.6 sin compensar tratamientos ni alterar líneas silenciosamente.
- **Alternativas consideradas:** permitir emitir bases negativas, incompatible con el invariante; compensar con otros tratamientos, descartado por DT-09; separar/rectificar la operación, cuya representación no se especifica y requiere el flujo RF-05.
- **Consecuencias:** una línea negativa puede admitirse en una factura ordinaria solo si el resultado del tratamiento correspondiente no queda negativo y se cumplen las demás validaciones. No se define por esta decisión el descuento individual sobre una línea negativa ni el comportamiento de una rectificativa.
- **Requisitos afectados:** RF-04 y RF-05 (sin extender esta regla a rectificativas); v2.6 Anexo A.3 y C.3.
- **Pruebas/evidencias necesarias:** base positiva y cero por tratamiento; base negativa ordinaria rechazada con identificación del tratamiento; mezcla de grupos positivos/negativos no se compensa; pruebas separadas para rectificativas pendientes.

### DT-11. Rechazo de descuentos globales superiores a la base admisible
- **Fecha:** 2026-11-03.
- **Estado:** decisión aprobada en esta revisión.
- **Decisión:** antes de emitir, se rechaza la operación si el descuento global calculado supera la suma de las bases admisibles. No se reduce ni limita automáticamente el descuento solicitado. La validación debe impedir que se genere una base imponible negativa.
- **Motivo:** preservar el importe solicitado y cumplir simultáneamente la suma exacta exigida por D15 y el invariante de base no negativa.
- **Alternativas consideradas:** recortar automáticamente el descuento a la base disponible; se descarta porque cambia el importe solicitado y deja de distribuir el descuento global calculado originalmente.
- **Consecuencias:** el caso `D > T` falla antes de emisión y no persiste una factura emitida. La política aplica al descuento global manual; la importación no lo admite según v2.6 A.3.
- **Requisitos afectados:** RF-04, RF-06 y v2.6 Anexo A.3.
- **Pruebas/evidencias necesarias:** `D=T` válido con bases finales cero; `D>T` rechazado sin emisión y sin truncar; confirmar que no hay cambios parciales en una transacción. Pendiente de implementación y ejecución.

### DT-12. Tratamientos fiscales como grupos independientes
- **Fecha:** 2026-11-03.
- **Estado:** principio de diseño aprobado en esta revisión; composición final de `TreatmentKey` pendiente.
- **Decisión:** cada tratamiento fiscal se representa como grupo diferenciado al repartir el descuento. Un tipo de IVA del 0 % no equivale a exención; las operaciones exentas conservan su motivo. Grupos fiscales distintos no se fusionan únicamente porque tengan el mismo porcentaje. La clave debe preservar información de tipo/código fiscal, regla aplicada, indicador/código de exención y versión de configuración, y no depender de GUID ni de identificadores sustitutos.
- **Motivo:** mantener el desglose y las reglas aplicables por tratamiento, y asegurar un desempate reproducible sin confundir cero por ciento con exención.
- **Alternativas consideradas:** agrupar únicamente por tasa o identificar grupos mediante IDs internos; se descartan porque pueden fusionar tratamientos distintos o cambiar entre entornos.
- **Consecuencias:** la clave de negocio y los datos fiscales aplicados se conservan en el snapshot. La composición exacta, normalización, unicidad, ordenación y versionado siguen pendientes de diseño técnico; no quedan aprobados por esta decisión.
- **Requisitos afectados:** RF-04 y RF-06; v2.6 Anexo A.3 y C.5.
- **Pruebas/evidencias necesarias:** tipo 0 % separado de exención con motivo; reglas distintas con igual tasa permanecen como grupos independientes; clave persistida estable ante reordenamiento de líneas y recreación de IDs. La composición final de clave requiere cerrar DT-12 antes de su prueba definitiva.

### DT-13. Ficha mínima de clientes del prototipo
- **Fecha:** 2026-11-03.
- **Estado:** aprobada expresamente por el usuario para la implementación de gestión de clientes.
- **Decisión:** la ficha Customer contiene código, nombre/denominación, NIF, dirección fiscal, código postal, localidad, provincia, país, correo y teléfono. Código, nombre y NIF son obligatorios; dirección y contactos son opcionales. El código y el NIF son únicos dentro de cada empresa, no globalmente. Código y NIF se recortan y convierten a mayúsculas invariantes antes de guardar; no se valida el formato fiscal ni se afirma validez jurídica del NIF.
- **Motivo:** completar los datos maestros de clientes necesarios para la gestión del prototipo y permitir resolver `Codigo_Cliente` dentro de su empresa.
- **Alternativas consideradas:** ficha mínima sin datos de contacto; NIF opcional o único global; validación fiscal específica por jurisdicción. Se eligió conservar una ficha ampliada con campos opcionales de contacto, unicidad tenant-scoped y validación limitada a presencia, longitud y duplicados.
- **Consecuencias:** la persistencia requiere índices únicos `(OrganizationId, Code)` y `(OrganizationId, TaxId)`, autorización `ManageClients` y RLS por empresa. La decisión no añade borrado de clientes, reglas de facturación ni validadores fiscales.
- **Requisitos afectados:** RF-03 y la referencia `Codigo_Cliente` del Anexo A de v2.6; RF-01/RF-02 para permisos y aislamiento.
- **Pruebas/evidencias:** 52 pruebas generales pasaron con EF InMemory y 13 pruebas RLS pasaron en PostgreSQL 17 temporal con `tfg_runtime`; se comprobaron altas/ediciones/lecturas permitidas, aislamiento, contexto ausente/no coincidente, unicidad tenant-scoped y privilegios mínimos de Customer. No se usó la base de desarrollo.

### Registro técnico de implementación — borradores RF-04 (2026-11-03)

Esta nota registra el límite implementado y no crea ni aprueba decisiones fiscales nuevas. El borrador requiere seleccionar una versión y guarda instantáneas de emisor, cliente y reglas fiscales. D15 contempla descuentos individuales por línea además del descuento global manual; v2.6 A.3 limita el descuento global en importación, sin reservar los descuentos individuales a esa entrada. Cada descuento individual se redondea y persiste antes de agregar `NetAmount`; el resultado neto alimenta la distribución global manual por mayores restos en céntimos. El motor rechaza cuando un empate exige la clave estable pendiente C4. Los medios céntimos (C1), descuento individual sobre línea negativa (C2) y base de retención pendiente se rechazan en lugar de aplicar una interpretación implícita. Las líneas negativas sin descuento se agrupan por tratamiento y se validan conforme a DT-09/DT-10. La vigencia no se resuelve automáticamente. La suite de cálculo previa obtuvo 88 superadas y 19 omitidas. CAL-16/17 se cubrieron posteriormente en la validación de importación focalizada; CAL-21 sigue pendiente de emisión/snapshot. RF-04 sigue parcial.

La fábrica de contexto de diseño EF exige `TFG_EF_DESIGN_CONNECTION_STRING` y `TFG_EF_DESIGN_TARGET_DATABASE`, bloquea el nombre de base `tfg_facturacion` y no usa configuración runtime ni `TFG_MIGRATIONS_PASSWORD` como fallback. Su prueba unitaria construye el contexto sin abrir conexión. La verificación `has-pending-model-changes` con destino ficticio indicó que el modelo coincide con el snapshot.

### DT-14. Prorrateo de cuota en contratación o cambio de plan
- **Fecha:** 2026-11-05.
- **Estado:** aprobada expresamente por el usuario.
- **Decisión:** una contratación iniciada a mitad del mes natural tiene límite igual al límite mensual del plan multiplicado por los días naturales restantes incluyendo el día de alta, dividido por el número de días del mes, truncando el resultado hacia abajo. El cambio simulado de plan se aplica inmediatamente y prorratea el nuevo límite por los días restantes incluyendo el día de cambio, con la misma regla.
- **Motivo:** aplicar el límite proporcional solicitado por v2.6 sin usar una fracción de factura.
- **Alternativas consideradas:** redondear al más cercano, al alza, o posponer el plan al próximo mes; no fueron seleccionadas.
- **Consecuencias:** el sistema persiste el límite efectivo de primer periodo/periodo cambiado; el mes es el calendario local de Europe/Madrid. No se introduce precio ni pasarela.
- **Requisitos afectados:** RF-08; Anexo C.6 de v2.6.
- **Pruebas/evidencias necesarias:** límites en inicio/fin de mes, año bisiesto, cambio inmediato y concurrencia con emisión.

### DEC-SUB-01 a DEC-SUB-05. Plan Básico y ampliaciones mensuales

- **Estado:** decisiones funcionales aprobadas el 2026-11-16. La validación de los nuevos casos con PostgreSQL real queda registrada en la matriz de trazabilidad.
- **Alta:** el registro asigna `BASIC` y 50 facturas completas en el mismo mes, dentro de la transacción de alta. El catálogo efectivo debe contener un único `BASIC` de 50. Las organizaciones existentes pueden activar un plan mediante la gestión autorizada. Para los cambios de plan se mantiene el prorrateo de DT-14.
- **Periodo:** el consumo se calcula por mes natural de Madrid mediante el instante de emisión. Los borradores quedan fuera. Cada documento ordinario o rectificativo emitido cuenta una unidad y una anulación no la devuelve, conforme a DT-17.
- **Ampliación:** con `ManageSubscription` y la cuota agotada se registra un bloque gratuito de 50 para el mes en curso. El historial es inmutable y los bloques caducan al comenzar el siguiente mes. La emisión, los cambios de plan y las ampliaciones se coordinan mediante el bloqueo de la fila de la organización.
- **Alternativas y consecuencias:** reutilizar `AuditEvent` permite aprovechar su clave primaria, el historial inmutable, los permisos y RLS existentes. La clave del evento se deriva de la organización y del UUID de la solicitud y permite repetir la respuesta original incluso tras el cambio de mes. Una tabla específica facilitaría un modelo tipado, con el coste de una migración, nuevos permisos y políticas. Se mantiene un único flujo de escritura de ampliaciones en la API.
- **Requisitos y evidencia:** RF-08, RF-09, RF-02 y RNF-02. Verificar alta y rollback, consumo, caducidad, concurrencia, idempotencia, autorización y aislamiento con `tfg_runtime` en un PostgreSQL de pruebas.

### DT-15. Año natural y partición de series
- **Fecha:** 2026-11-05.
- **Estado:** aprobada expresamente por el usuario.
- **Decisión:** el ejercicio fiscal de una serie usa el año natural de enero a diciembre. La numeración se particiona por organización, ejercicio, tipo documental y código de serie. Cada partición comienza en 1; ordinarias y rectificativas tienen tipos separados. El formato visible es un detalle técnico no normativo y no redefine el número secuencial.
- **Motivo:** fijar la definición de ejercicio solicitada y permitir series/counters independientes.
- **Alternativas consideradas:** ejercicio configurable o año distinto; no seleccionado.
- **Consecuencias:** la reserva se hace atómicamente dentro de la transacción de emisión, y un rollback no consume número. Los números emitidos no se vuelven a usar. El modelo admite rectificativa, aunque su caso de uso no está implementado.
- **Requisitos afectados:** RF-04, RF-05 y RF-06.
- **Pruebas/evidencias necesarias:** cambio de año, tipo y serie, concurrencia, rollback y ausencia de duplicados bajo `tfg_runtime`.

### DT-16. Base de retención profesional y descuento global
- **Fecha:** 2026-11-05.
- **Estado:** aprobada expresamente por el usuario.
- **Decisión:** la retención profesional IRPF calcula su base excluyendo IVA. El descuento global disminuye dicha base según su asignación a las líneas. La factura emitida conserva versión/regla, código de base, base, porcentaje e importe calculado. Una base de retención cuyo significado no esté soportado se rechaza; no se interpreta como una base fiscal genérica.
- **Motivo:** cerrar los criterios mínimos necesarios para calcular y preservar la retención incluida en el alcance de emisión.
- **Alternativas consideradas:** aplicar retención sobre total con IVA, ignorar el descuento global o inferir reglas para otros códigos; no seleccionadas.
- **Consecuencias:** solo el código técnico `PROFESSIONAL_IRPF_EXCLUDING_VAT` tiene cálculo; la implementación no afirma validez fiscal integral.
- **Requisitos afectados:** RF-04 y RF-06.
- **Pruebas/evidencias necesarias:** base sin IVA, reducción proporcional por descuento global, snapshot y rechazo de códigos no soportados.

### DT-17. Rectificación completa, consumo de cuota y anulación vinculada
- **Fecha:** 2026-11-05.
- **Estado:** aprobada expresamente por el usuario tras contrastar RF-05, RF-08 y Anexo C.3/C.6 de v2.6.
- **Decisión:** la rectificativa será sustitutiva completa: se crea como borrador editable a partir de una copia del contenido emitido original; al emitirse es un documento nuevo vinculado al original y recoge íntegramente la corrección. No se implementarán rectificaciones por diferencias en esta versión. Cada documento emitido, incluida la rectificativa, consume una unidad de cuota adicional por su fecha local de emisión y periodo mensual; el original mantiene su consumo. Anular no devuelve unidades. La anulación es un registro append-only vinculado al original; no se cambia ni elimina su estado persistido y la interfaz/API puede derivar «Anulada» de la relación.
- **Motivo:** C.3 deja abiertos los estados y la representación documental concreta; C.6 manda contar facturas anuladas o rectificadas sin especificar explícitamente el cómputo del documento correctivo. El usuario cierra esos detalles para el prototipo.
- **Alternativas consideradas:** rectificación por diferencias frente a sustitución completa; no contar adicionalmente el documento correctivo frente a contar cada emisión; persistir un estado de anulación frente a derivarlo del registro relacionado. No se seleccionan diferencias, exención de cuota del documento correctivo ni mutación del estado original.
- **Consecuencias:** rectificativas editables reutilizan el cálculo/snapshot ordinario soportado y requieren serie rectificativa. La cuota se basa en documentos emitidos por `IssuedAt` convertido a Europe/Madrid. Una anulación no altera el documento ni su consumo. Los registros de relación deben ser append-only, tenant-scoped, transaccionales y auditados.
- **Requisitos afectados:** RF-05, RF-08; Anexo B y Anexo C.2, C.3 y C.6.
- **Evidencias necesarias:** copia completa inicial y edición antes de emisión; vínculo e inmutabilidad del original; numeración e idempotencia; rectificativa consume unidad adicional; anulación deriva el estado, no cambia el original y no libera cuota; RLS, append-only y auditoría en PostgreSQL con rol runtime.

### DT-18. Persistencia y base técnica de importación masiva
- **Fecha:** 2026-11-05.
- **Estado:** aprobada expresamente por el usuario; RF-07 continúa parcial.
- **Decisión:** cada archivo recibido se registra como lote y cada grupo por `ID_Operacion` como resultado individual. La importación crea borradores ordinarios sin número definitivo ni consumo de cuota; la emisión posterior usa el flujo ordinario. Cada factura se procesa en una transacción independiente después de autenticación, autorización y resolución de membresía por el middleware. Cada unidad vuelve a establecer contexto RLS en un `DbContext` y transacción propios; no se anidan transacciones ni se omite el middleware. Se registran los duplicados sin crear un segundo borrador, se conserva el orden de líneas, no hay reintentos automáticos y el modelo anticipa RF-10 sin implementar su consulta.
- **Huella:** SHA-256 sobre canonicalización `v1` determinista. Las líneas se serializan en orden de origen; los códigos de cliente, producto y reglas usan `Trim()` + `ToUpperInvariant()`, en correspondencia con `CustomerService`, `ProductService` y `BillingRuleVersionService`. No se añade normalización Unicode ni otra equivalencia. El texto descriptivo se recorta sin cambiar mayúsculas; vacíos opcionales son `null`; decimales se representan con cultura invariante, sin exponente y sin ceros finales no significativos; fechas usan `yyyy-MM-dd`. Se excluyen `ID_Operacion`, IDs asignados, lote, serie y número. La versión forma parte del JSON canónico y también se conserva con la huella.
- **Motivo:** concretar el comportamiento de borrador, aislamiento transaccional, deduplicación y recuperación para implementar RF-07 sin emitir automáticamente ni alterar el flujo existente.
- **Alternativas consideradas:** emitir en la importación; una transacción por petición; comparar códigos con reglas distintas a las de los servicios existentes; reintentar automáticamente; posponer el esquema del historial a RF-10. No seleccionadas.
- **Consecuencias:** `ImportBatch`, `ImportResult` y `ImportedInvoiceFingerprint` son tenant-scoped; las relaciones usan claves compuestas con `OrganizationId`. La huella es inmutable en runtime y única por organización/versión/hash. Los estados de lote `Received`, `StructuralRejected`, `Processing`, `Completed`, `CompletedWithErrors` y `Failed`, y de resultado `Pending`, `Processing`, `Processed`, `Rejected`, `Duplicate` y `Failed`, conservan tanto resultados terminales como interrupciones reconocibles. `Processed` solo se persiste junto al borrador y la huella en una unidad atómica. `Rejected` representa exclusivamente errores funcionales/de validación; los errores técnicos son `Failed`. La semántica de contadores se actualiza mediante DT-21: `ProcessedCount` cuenta solo resultados `Processed`, mientras las demás categorías se cuentan en sus propios campos. `FailedCount` se actualiza en la misma transacción que el estado `Failed` y se reconcilia desde los resultados al finalizar el lote. Los archivos de formato no admitido se registran con formato `OTHER` y lote `StructuralRejected`. En la fase 2E existían lectores, agrupación, validación, orquestación, carga HTTP y consultas de historial; la fase 2F añade la interfaz. Sigue sin persistirse el detalle estructurado de todos los errores.
- **Requisitos afectados:** RF-07, RF-08 (borradores no consumen cuota; emisión posterior mantiene la política actual), RF-10, RF-01/RF-02 y Anexo A/C de v2.6.
- **Evidencia de la fase de persistencia (anterior a lectores):** compilación backend sin advertencias; 98 pruebas generales superadas y 23 omitidas (21 PostgreSQL ejecutadas aparte y dos casos de importación todavía no implementados en ese momento); 21/21 pruebas PostgreSQL 17 temporales con `tfg_runtime`, incluyendo persistencia, relación tenant-scoped, unicidad, transacciones independientes, contexto RLS, RLS forzado y privilegios mínimos. `has-pending-model-changes` indicó snapshot sincronizado. No se conectó ni migró desarrollo.
- **Evidencia incremental de lectores — 2026-11-05:** build de solución sin advertencias ni errores; 9/9 pruebas unitarias de lectores CSV/XLSX superadas sin PostgreSQL. El lector aplica el esquema del Anexo A y separa errores estructurales del diagnóstico léxico por fila. Límites de carga no fijados; se propone evaluarlos antes de habilitar un endpoint.
- **Evidencia incremental de agrupación/validación — 2026-11-07:** compilación comprobada junto con los proyectos backend; 57 pruebas focalizadas superadas y 0 omitidas, incluidas agrupación, filtrado tenant-scoped de los repositorios con EF InMemory, descuentos por línea, IVA, exenciones, retención IRPF y cálculo compartido. No se conectó a PostgreSQL. La selección de la versión fiscal se recibe explícitamente; la activación automática por vigencia continúa pendiente. RF-07 sigue parcial.
- **Evidencia de fase 2C — 2026-11-07:** EF Core generó `20261107175927_AddImportResultFailures`; no se aplicó a ninguna base salvo PostgreSQL 17 temporal desechable para pruebas. El snapshot incorpora `FailedCount`, estado `Failed` y formato `OTHER`. Build sin advertencias; 133 pruebas no PostgreSQL superadas y 21/21 PostgreSQL temporales con `tfg_runtime`. El clúster se detuvo y eliminó. Se añadió el orquestador de persistencia por grupo y la reconciliación de contadores; no se añadieron endpoints, lectores adicionales ni UI. RF-07 permanece parcial.

### DT-19. Contrato de carga HTTP y límites de RF-07
- **Fecha:** 2026-11-07.
- **Estado:** límites y versión fiscal aprobados expresamente por el usuario; contrato técnico implementado.
- **Decisión:** el endpoint `POST /api/imports` recibe multipart con `file` y `BillingRuleVersionId` obligatorio. La organización se deriva de la membresía autenticada; no se acepta `OrganizationId` del cliente. Se admiten archivos de hasta 10 MiB, XLSX con hasta 50 MiB de contenido expandido total y hasta 100.000 filas de datos. El límite de cuerpo HTTP incluye hasta 64 KiB adicionales de envoltura multipart. La carga requiere `ImportInvoices` y el procesamiento mantiene las unidades independientes aprobadas por DT-18.
- **Motivo:** fijar límites de seguridad antes de exponer la carga y seleccionar explícitamente las reglas fiscales, coherente con el flujo actual de borradores.
- **Alternativas consideradas:** límites distintos o no limitar antes de producción; elegir automáticamente versión fiscal; aceptar la organización enviada por el cliente. Se descartaron.
- **Consecuencias:** una carga superior al límite puede ser rechazada por ASP.NET antes de crear lote/registro de intento; cuando el lector recibe el archivo, registra el rechazo estructural con el lote. Los resultados por operación y el resumen se devuelven sin exponer entidades EF ni detalles técnicos. En la fase que registró DT-19 todavía no se habían añadido UI ni consulta RF-10; se completaron parcialmente en fases posteriores, sin cambiar este contrato. RF-07 permanece parcial.
- **Requisitos afectados:** RF-01, RF-07, RF-10 y Anexo A de v2.6.
- **Evidencia:** endpoint y pruebas HTTP con EF InMemory; la prueba de carga máxima confirma 413 sin revelar detalles internos. No se conectó a PostgreSQL ni se aplicaron migraciones.

### Evidencia fase 2E — consultas de historial RF-10 (2026-11-07)
- `GET /api/imports` y `GET /api/imports/{id}` no requieren `ImportInvoices` ni `ViewImportHistory`; el middleware vigente responde 401 si no hay membresía activa y los lotes ajenos/invisibles devuelven 404. No se modificó el middleware.
- El listado pagina en la consulta (predeterminado 20, máximo 100), ordena por `ReceivedAt` descendente e ID descendente y deriva el número de emitidas desde resultados y facturas vinculadas. El detalle ordena por la primera fila original persistida.
- `ImportResult` no conserva todos los mensajes/códigos ni los campos afectados. La API devuelve el código/texto actualmente almacenados y `AffectedFields: null`; no se añade esquema ni migración.
- Suite focalizada de importación/historial: 49 pruebas con EF InMemory; compilación backend sin advertencias ni errores. Estas pruebas no acreditan RLS PostgreSQL; no se conectó a ninguna base ni se ejecutaron migraciones o SQL. RF-10 sigue parcial.

### DT-20. Consulta fiscal mínima para importadores
- **Fecha:** 2026-11-07.
- **Estado:** endpoint autorizado expresamente por el usuario para la fase 2F; sin cambios de esquema.
- **Decisión:** añadir `GET /api/imports/fiscal-rule-versions`, protegido por autenticación, membresía activa y `ImportInvoices`. La organización procede del contexto autenticado. La respuesta se limita a identificador, número de versión, indicador de bloqueo de edición y fechas de vigencia disponibles. No acepta `OrganizationId`, no escribe versiones ni aplica selección automática o reglas de vigencia.
- **Motivo:** los usuarios estándar importadores necesitan opciones sin poseer `ManageFiscalSettings`.
- **Alternativas consideradas:** reutilizar la ruta de administración (que deniega al importador estándar) o ampliar permisos administrativos. No seleccionadas.
- **Consecuencias:** el modelo actual no contiene nombre/descripción de versión; el selector presenta `Versión N` y `IsLocked` se muestra únicamente como estado de edición, no como vigencia. Las pruebas HTTP usan EF InMemory y no acreditan RLS PostgreSQL.
- **Requisitos afectados:** RF-01, RF-07 y Anexo A de v2.6.

### Verificación integrada RF-07/RF-10 — 2026-11-08

- **Alcance:** se ejecutó `scripts/Test-RlsInNativePostgres.ps1` con PostgreSQL 17 nativo temporal; aplicó exclusivamente en ese clúster las 12 migraciones existentes. La suite `PostgresRlsIntegrationTests` ejecutó 22 casos: 21 superados, uno fallido y cero omitidos. El clúster se detuvo y eliminó; no se conectó a la base de desarrollo.
- **Evidencia:** la cobertura integrada probó HTTP CSV/XLSX, borradores sin numeración, agrupación/orden, rechazo funcional, duplicado, rollback técnico y `Failed`, autorización, listado/detalle/paginación, visibilidad RLS, roles y privilegios en el clúster temporal. `dotnet ef migrations has-pending-model-changes` indicó que el modelo coincide con el snapshot, usando destino ficticio no conectable.
- **Incidencia histórica, corregida por DT-21:** para un lote con tres borradores y un rechazo, POST exponía `ProcessedCount=3`, mientras el detalle histórico devolvía `ProcessedCount=4` y `RejectedCount=1`. DT-21 corrige la semántica compartida y la respuesta; la aserción PostgreSQL sigue pendiente de repetición. RF-07/RF-10 permanecen parciales mientras tanto.
- **Estado:** RF-07/RF-10 continúan parciales. No se declara cumplido el criterio integral.

### DT-21. Semántica mutuamente excluyente de contadores de importación

- **Fecha:** 2026-11-08.
- **Estado:** aprobada expresamente por el usuario.
- **Decisión:** `TotalCount`/`TotalOperations` es el número de operaciones detectadas; `ProcessedCount` cuenta exclusivamente resultados `Processed`; `RejectedCount`, `DuplicateCount` y `FailedCount` cuentan sus respectivos estados. Son categorías mutuamente excluyentes. En lotes finalizados, el total debe ser igual a la suma de las cuatro categorías; los lotes `Processing` pueden conservar resultados `Pending` o `Processing` fuera de esa suma.
- **Motivo:** la implementación anterior calculaba `ProcessedCount` como suma de todos los estados terminales y después contabilizaba también rechazos, duplicados y errores en sus campos, generando doble conteo en persistencia e historial.
- **Alternativas consideradas:** mantener `ProcessedCount` como total de resultados terminales; descartada porque solapa categorías y contradice el contrato de POST. Se adopta el mismo conteo por estado exclusivo en persistencia, respuesta POST e historial.
- **Consecuencias:** se corrige `ImportBatchCounts` como fuente común, el orquestador construye su respuesta con el contador persistido y los DTO de historial siguen leyendo ese mismo contador. `DraftCreatedCount` se conserva como contador auxiliar de borradores y coincide con `ProcessedCount` para esta importación. No requiere cambio de esquema ni migración. Los datos históricos no se reescriben en esta tarea.
- **Requisitos afectados:** RF-07, RF-10 y Anexo A de v2.6.
- **Evidencia:** regresión InMemory para 3 `Processed` + 1 `Rejected`; verificaciones de resultados persistidos, POST, listado y detalle; lote correcto, duplicado, error técnico, cuatro estados y lote `Processing`. Build sin restaurar, 151 pruebas generales superadas y 22 pruebas PostgreSQL omitidas por la restricción de la fase. La confirmación relacional queda pendiente de autorización.

### DT-22. Activación reversible de clientes

- **Fecha:** 2026-11-11.
- **Estado:** aprobada expresamente por el usuario.
- **Decisión:** `Customer.IsActive` es booleano y por defecto verdadero. Los clientes inactivos permanecen consultables, conservan sus referencias históricas y mantienen reservados sus códigos y NIF. El cambio de estado se realiza mediante `PATCH /api/customers/{id}/status`, protegido por autenticación, `ManageClients`, contexto de organización y antiforgery; nunca se borran clientes físicamente.
- **Facturación ordinaria:** crear un borrador nuevo requiere cliente activo. Un borrador existente puede conservar el cliente inactivo o cambiar a uno activo, pero no cambiar a otro inactivo; sigue consultable y no se emite mientras su cliente esté inactivo. Reactivar permite continuar el flujo ordinario.
- **Rectificativas e importación:** la rectificativa conserva el `CustomerId` y los snapshots de la factura original, y puede crearse, editarse y emitirse con el cliente inactivo. Las operaciones importadas que resuelven a un cliente inactivo se rechazan como resultado funcional, sin borrador ni huella, y no bloquean las demás operaciones del lote.
- **Motivo:** permitir desactivación reversible sin perder la integridad referencial, la historia de facturación ni la posibilidad de corregir una factura emitida.
- **Alternativas consideradas:** borrado físico; liberar códigos/NIF al desactivar; filtrar clientes inactivos de las consultas de gestión; aplicar la regla de cliente activo también a rectificativas. Se descartan por pérdida de trazabilidad, posibilidad de duplicidad, imposibilidad de gestionar/reactivar y alteración del historial respectivamente.
- **Consecuencias:** se añade `Customer.IsActive` `boolean NOT NULL DEFAULT TRUE`; los registros existentes quedan activos. No cambian relaciones, índices únicos ni políticas RLS. Las reglas de actividad se validan en backend; la interfaz solo mejora la selección y la comunicación al usuario.
- **Requisitos afectados:** RF-03, RF-04, RF-05, RF-07 y aislamiento de RF-01/RF-02.
- **Evidencia:** migración EF Core `20261111094651_AddCustomerActivation` generada y snapshot sincronizado (`has-pending-model-changes` sin diferencias). Build Release sin restaurar: 0 advertencias/errores. Suite general: 188 superadas, 0 fallidas y 23 omitidas; las pruebas PostgreSQL/RLS ampliadas están compiladas pero no ejecutadas. Frontend: build y lint correctos, 33/33 pruebas superadas. No se aplicó migración ni se accedió a PostgreSQL.

### DT-23. Generación y descarga de documentos PDF de factura

- **Fecha:** 2026-11-15.
- **Estado:** aprobada expresamente por el usuario para el prototipo académico.
- **Decisión:** generar bajo demanda, sin persistir archivos, mediante QuestPDF `2026.9.2` en modalidad Community. El endpoint `GET /api/invoices/{id}/pdf` exige `ViewInvoices` y utiliza el contexto autenticado de organización/RLS. Solo genera documentos emitidos, ordinarios o rectificativos; una factura emitida permanece descargable después de su anulación. Los borradores responden 409 y las facturas inexistentes o de otra organización, 404. La representación usa los snapshots e importes almacenados y no recalcula ni lee datos maestros actuales. La rectificativa muestra su número y obtiene el número completo del original mediante consulta tenant-scoped. La interfaz React ofrece descarga autenticada como `blob` para la factura emitida seleccionada.
- **Formato:** A4 vertical, español, importes con formato `es-ES` y euro. Incluye emisor, cliente, líneas ordenadas, descuentos, bases, IVA/exenciones, retenciones, total e importe a pagar. Las tablas continúan entre páginas; no se incorpora una indicación de anulación al documento histórico.
- **Licencia:** Community se limita al uso académico/de aprendizaje aprobado para este TFG. La guía de QuestPDF contempla el aprendizaje y evaluación individual; la modalidad Community tiene términos propios y no debe describirse como licencia OSI. Si el uso o el titular cambia, revisar de nuevo la elegibilidad. Configuración explícita en el arranque API; no requiere clave ni acceso de red.
- **Pruebas de contenido:** PdfPig `0.1.16`, licencia Apache-2.0, únicamente en `TFG.Tests`, permite extraer texto del PDF real y comprobar snapshots, números, desgloses y contenido en varias páginas. Se añadió una prueba PostgreSQL/RLS para autorización y aislamiento tenant-scoped con el rol runtime; está pendiente de ejecución.
- **Alternativas consideradas:** almacenar PDFs o generar desde los datos maestros actuales; descartadas porque el requisito es generación bajo demanda y reproducción del documento emitido. Una indicación de anulación en el PDF se omite para no presentar la salida posterior como copia idéntica al documento anterior.
- **Consecuencias y límites:** no hay esquema, migración, numeración, emisión, fiscalidad ni política RLS nuevos. La funcionalidad no convierte el prototipo en un sistema de cumplimiento normativo integral. RF-04 permanece parcial por otros casos de cálculo y cobertura.
- **Requisitos afectados:** RF-04 y su relación de lectura con RF-05; sin cambiar el comportamiento funcional de RF-05.
- **Referencias técnicas consultadas (APA 7 adaptada):** QuestPDF. (s. f.). *Community license*. Recuperado el 15 de noviembre de 2026, de https://www.questpdf.com/license/community.html; QuestPDF. (s. f.). *License selection guide*. Recuperado el 15 de noviembre de 2026, de https://www.questpdf.com/license/guide.html; QuestPDF. (s. f.). *License configuration*. Recuperado el 15 de noviembre de 2026, de https://www.questpdf.com/license/configuration.html; NuGet. (2026). *QuestPDF 2026.9.2*. https://www.nuget.org/packages/QuestPDF/2026.9.2; NuGet. (2026). *PdfPig 0.1.16*. https://www.nuget.org/packages/PdfPig/0.1.16; PdfPig. (s. f.). *Documentation*. https://github.com/UglyToad/PdfPig/blob/master/docs/index.md.
- **Evidencia PDF-01:** `dotnet build backend/TFG.sln --no-restore` correcto, 0 advertencias/errores; 4 pruebas focalizadas de PDF superadas, con texto extraído del PDF real y cuatro páginas en el caso extenso; frontend 36/36 pruebas, build y lint correctos; suite backend general 251 superadas, 0 fallidas y 24 omitidas (pruebas PostgreSQL). El intento autorizado mediante `scripts/Test-RlsInNativePostgres.ps1` no llegó a iniciar PostgreSQL por `could not create restricted token` (código 87; después código 3); el script informó que detuvo/limpió el clúster temporal. La nueva prueba tenant/RLS no se ejecutó; no se accedió a la base de desarrollo.

### Fase 1 de edición de empresa (2026-11-16)

- **Alcance aprobado:** consultar la ficha vigente y corregir dirección, código postal, localidad, provincia, país, teléfono y correo de empresa. Razón social y NIF permanecen de solo lectura. El correo de contacto pertenece a `Organization` y es independiente de Identity.
- **Implementación:** `GET` y `PUT /api/organization/profile` usan la organización del middleware. Se aplica `ManageFiscalSettings` a ambos y antiforgery a la escritura. La alternativa de lectura para todos los miembros ampliaría innecesariamente la visibilidad de la ficha para esta fase.
- **Integridad:** actualización y evento `Organization.ContactUpdated` se guardan en la misma transacción de la petición. El evento registra actor, instante, organización y nombres de campos cambiados. Se usan los campos, privilegios y políticas RLS vigentes.
- **Relación con INC-FUN-005:** el domicilio y contacto vigentes se aplican a una rectificativa al emitirla. Volver a guardar su borrador conserva la copia del emisor que ya contiene.
- **Requisitos y evidencia:** RF-01, RF-02, RF-03, RF-04 y RF-09. Verificar validación, autorización y auditoría, regresión del PDF de una emitida y rollback con PostgreSQL runtime. Esta decisión no cambia la emisión ni la generación de PDF.

### INC-FUN-005. Datos del emisor en rectificativas (2026-11-16)

- **Decisión aprobada:** mantener los datos copiados al crear la rectificativa y durante sus guardados como borrador. Al emitirla se fijan los datos vigentes del emisor de la organización autenticada. Se conservan el cliente histórico y la referencia al original.
- **Motivo y alternativas:** actualizar al guardar hacía depender el documento del número y momento de sus ediciones. Conservar siempre el emisor original ignoraría la ficha vigente al emitir. Se fija una sola copia durante la transición a emitida.
- **Integridad:** emisión y edición de empresa toman el mismo bloqueo de fila de la organización. La lectura del emisor se hace bajo ese bloqueo y el snapshot se persiste con la emisión. El reintento idempotente devuelve el documento ya emitido. El PDF lee los snapshots almacenados.
- **Requisitos afectados:** RF-04, RF-05 y RF-02. La prueba en memoria cubre el guardado. Se amplió la prueba PostgreSQL con emisión, cambio posterior de domicilio, reintento, PDF de ambos documentos y acceso de otra empresa.
- **Estado:** corrección implementada. Cierre previsto tras la prueba relacional: «INC-FUN-005 — Resuelta mediante fijación de los datos vigentes del emisor durante la emisión de la rectificativa, conservando la inmutabilidad de los documentos emitidos».

### INC-FUN-004, INC-UX-001 e INC-UX-002 (2026-11-16)

- **Alcance aprobado:** copiar versiones fiscales editables o bloqueadas, quitar reglas nuevas del formulario y actualizar los selectores de borradores e importación conservando sus cambios locales. Afecta a RF-06 y a la selección fiscal de RF-04 y RF-07.
- **Implementación:** React copia los campos de configuración y omite los identificadores. El alta actual asigna el siguiente número por empresa y persiste reglas independientes. Un endpoint de duplicación añadiría una escritura equivalente al alta existente. Los selectores vuelven a consultar sus rutas vigentes cuando se muestran y mantienen la selección.
- **Consecuencias y evidencia:** las fechas siguen siendo referencias y los borradores requieren selección expresa y validación al guardar. Se mantienen `ManageFiscalSettings`, antiforgery, RLS-02 y las reglas de inmutabilidad. La matriz registra la evidencia de autorización, snapshots, PDF y las verificaciones pendientes en navegador y PostgreSQL.

### Propiedad de las bases nuevas de FacturaFlow (2026-11-17)

- **Contexto:** el aprovisionamiento inicial asignaba la propiedad de la base a `postgres` y la de `public` a `tfg_owner`. El preflight del migrador exigía `tfg_owner` para ambos y rechazaba una base recién creada con ese script.
- **Decisión aprobada:** crear las bases nuevas con `tfg_owner` como propietario y mantener explícitamente ese mismo propietario para `public`. Se consideró conservar `postgres` como propietario y adaptar el preflight por modo. Se adoptó un único contrato de propiedad para instalaciones nuevas, en consonancia con la demostración y las pruebas temporales.
- **Mínimo privilegio:** `tfg_owner` sigue siendo un rol sin inicio de sesión. `tfg_migrator` lo asume para ejecutar las migraciones. El runtime mantiene su rol separado y sus permisos existentes. La decisión no modifica RLS-02 ni concede nuevos privilegios a `tfg_runtime`.
- **Consecuencias:** el aprovisionamiento se ajusta al preflight vigente del migrador. El cambio se aplica al crear una base y no transfiere la propiedad de bases, esquemas u objetos existentes.
- **Requisitos y evidencia:** afecta al aprovisionamiento del entorno asociado a RF-02 y RNF-02. La verificación integral del 2026-11-21 superó SQL 01, propietarios, preflight, 14 migraciones, segunda ejecución sin pendientes y SQL 02 con su matriz de privilegios en PostgreSQL 17.11 temporal. No modifica ni acredita el estado de instalaciones existentes. El recorrido desde un clon publicado, incluido el frontend, sigue pendiente; véase el README.

### Evidencia histórica fase 2F — interfaz de importación e historial (2026-11-07)
- Se integró carga multipart con antiforgery, selector fiscal explícito, resumen por conteos/incidencias, listado paginado y detalle. La respuesta de detalle solo presenta campos persistidos y mantiene `AffectedFields` vacío cuando no está disponible.
- El archivo no se conserva para descarga; no hay reintentos ni selección automática de versión fiscal.
- Verificaciones de esta fase: 9 pruebas frontend con Node/Vite SSR y mocks HTTP, build TypeScript/Vite, lint Oxlint, prueba HTTP focalizada con EF InMemory y build API. No se conectó a PostgreSQL ni se ejecutó SQL o migración; InMemory no demuestra RLS.
- La verificación integrada PostgreSQL/RLS del 2026-11-08 está registrada arriba: antes de DT-21, 21/22 pruebas pasaron y una detectó la discrepancia de `ProcessedCount`. DT-21 y la corrección posterior se verificaron sin PostgreSQL; una nueva ejecución relacional requiere autorización. RF-07/RF-10 permanecen parciales hasta esa confirmación. Sigue pendiente inspección visual en navegador y persistencia ampliada de errores; no se declara cumplimiento completo.

### DT-24. Verificación de instalación en un clúster temporal independiente

- **Fecha:** 2026-11-21 (consolidación documental de la implementación aprobada).
- **Estado:** aprobada; no añade requisitos funcionales.
- **Decisión:** verificar el aprovisionamiento, las migraciones y las operaciones básicas de la API con `Test-FullInstallationInNativePostgres.ps1`, en un clúster PostgreSQL 17 nuevo, directorio privado y puerto dinámico de `127.0.0.1`, excluidos `5432` y `55432`. El nombre de base puede ser `tfg_facturacion`; su aislamiento depende del clúster verificado, no del nombre de base por sí solo.
- **Motivo:** comprobar la instalación sin modificar la instancia habitual ni sus roles, que son globales al clúster.
- **Alternativas consideradas:** reutilizar la instancia de desarrollo o limitarse al aprovisionamiento propio del lanzador de preflight. Se descartaron porque la primera expone recursos compartidos y la segunda no verifica SQL 01.
- **Consecuencias:** el lanzador automatiza únicamente las dos solicitudes de contraseña de SQL 01 en una copia temporal y mantiene intacto el original. El migrador usa `isolated-installation` y `migrate-isolated-installation`, exige configuración explícita y contrasta `cluster_name`, destino e identidad en el preflight antes de escribir. EF Core recibe esa misma conexión abierta; el interceptor rechaza reaperturas. `development` y `test` conservan sus políticas de destino. Las credenciales temporales no se incluyen en argumentos ni informes.
- **API y limpieza:** `InstallationVerification` aplica HTTPS en loopback, repositorio privado temporal de Data Protection y restricciones de arranque. El supervisor acredita el cierre ordenado. Solo se retiran procesos y directorios propios cuya identidad y finalización se puedan comprobar; ante incertidumbre se conservan y se informa. No se alteran RLS-02 ni los permisos previstos para el runtime.
- **Requisitos afectados:** RF-02, RNF-02 y reproducibilidad de la instalación; no acredita por sí sola todos los RF.
- **Pruebas/evidencias:** ejecución del 2026-11-21 con PostgreSQL 17.11, PowerShell 5.1 y SDK 10.0.403: compilación temporal, SQL 01, preflight, 14 migraciones, segunda ejecución sin pendientes, SQL 02, 15 comprobaciones HTTP, Data Protection y limpieza superados. La suite independiente de 27 pruebas RLS superada el 2026-11-17 es evidencia separada. No se ejecutó la opción de pérdida de sesión. Quedan pendientes el recorrido desde un clon publicado y la validación del frontend en ese recorrido. Los informes completos son locales y no se publican.

### TLS-01. Comprobación dirigida del contenedor de la clave HTTPS temporal

- **Fecha:** 2026-11-21 (consolidación documental de la decisión aprobada).
- **Estado:** aprobada para la verificación de instalación; no cambia el HTTPS habitual.
- **Decisión:** mantener la carga del PFX con `UserKeySet`, sin `PersistKeySet`, y verificar el contenedor realmente asociado al certificado de la API. No se adopta `EphemeralKeySet` ni se presupone que borrar el PFX elimina todas las copias de su clave.
- **Motivo:** distinguir la retirada del archivo PFX de la desaparición del material criptográfico nativo de Windows.
- **Alternativas consideradas:** claves efímeras, mantener una limitación no comprobada o añadir eliminación automática. Se conserva la importación existente y se consulta el contenedor de forma dirigida, sin crear, persistir ni eliminar claves.
- **Consecuencias:** solo en `InstallationVerification`, la API obtiene proveedor y contenedor mediante `CertGetCertificateContextProperty` y `CERT_KEY_PROV_INFO_PROP_ID`. Escribe un JSON privado de la ejecución; un error de extracción no impide arrancar. El lanzador valida ejecución, certificado, proceso, usuario y ubicación. El cliente consulta CAPI o CNG y libera sus handles antes del cierre; repite la consulta tras acreditar la salida de la API, sin reimportar el PFX.
- **Resultados:** eliminación acreditada, todavía presente, no identificable o no concluyente. Solo se acredita eliminación con presencia previa confirmada, cierre acreditado y ausencia posterior comprobada. Los errores ambiguos se mantienen como no concluyentes. El informe no incluye nombres completos de contenedores, claves privadas ni contraseñas; el resultado criptográfico se separa del funcional y de la limpieza de archivos/procesos. No se realizan limpiezas automáticas de claves nativas ni se exigen privilegios elevados.
- **Requisitos afectados:** RNF-02 y limpieza del entorno de instalación; no modifica autenticación, Data Protection, PostgreSQL ni RLS-02.
- **Pruebas/evidencias:** la ejecución integral del 2026-11-21 acreditó un contenedor CNG presente antes del cierre y ausente después, además de retirada del PFX y del directorio temporal. No acredita la retirada de recursos de ejecuciones anteriores ni valida todos los proveedores CAPI/CNG posibles. Cada ejecución debe informar de su propio resultado.
