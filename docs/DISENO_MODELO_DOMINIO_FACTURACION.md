# Modelo de dominio de facturación: estado actual y diseño histórico

## Actualización de la versión integrada (2026-12-16)

El modelo incluye `ImportBatch.InitiatedByUserId`, integridad de auditoría y sellos de facturas emitidas y relaciones (migraciones 15–17). Los registros históricos permanecen sin backfill. PostgreSQL exige presencia y formato de los sellos nuevos; la correspondencia SHA-256 requiere recomputación en la aplicación o las pruebas. No se implementan firma electrónica, encadenamiento ni un verificador público. Los resultados fechados que siguen son evidencias históricas, no pruebas de esta integración.

**Estado a 2026-11-21:** el resumen siguiente describe el código actual. El resto del documento conserva el diseño inicial y las evidencias de sus fechas como material histórico. Sus expresiones «futuro», «pendiente» o «vigente» no reabren decisiones ya cerradas ni describen por sí solas el estado actual. Este documento no autoriza cambios adicionales de código, migraciones ni objetos PostgreSQL.

**Fuente funcional vigente:** especificación técnica funcional v2.6. El criterio histórico D15 se conserva en los aspectos que siguen vigentes. En importación, el Anexo A.3 de v2.6 admite descuentos por línea y excluye los descuentos globales. Las [decisiones técnicas](DECISIONES_TECNICAS.md) recogen las concreciones aprobadas. El [inventario funcional](INVENTARIO_CUMPLIMIENTO_RF.md) describe el estado y las siete fases de desarrollo.

## Resumen de implementación actual — 2026-11-21

| Área | Comportamiento implementado y referencia |
|---|---|
| Facturas | Borradores y emisión transaccional en [InvoicesController](../backend/TFG.Api/Controllers/InvoicesController.cs), con contexto de organización, cuota, numeración, snapshots y auditoría. |
| Rectificación y anulación | DT-17: rectificativa sustitutiva completa, editable en borrador y emitida con número propio; anulación como relación append-only, sin borrar ni modificar el documento emitido. Las rutas están en `InvoicesController`; ya no son decisiones abiertas. |
| Importación | [InvoiceImportOrchestrator](../backend/TFG.Api/Imports/InvoiceImportOrchestrator.cs) procesa facturas independientes y crea borradores, no las emite. Existen carga CSV/XLSX, persistencia de resultados, consulta de lotes e interfaz. No se declara aceptación funcional completa de todos los casos de RF-07/RF-10. |
| PDF | [InvoicePdfController](../backend/TFG.Api/Controllers/InvoicePdfController.cs) y [InvoicePdfGenerator](../backend/TFG.Api/Invoices/Pdf/InvoicePdfGenerator.cs) generan el documento desde los datos fijados al emitir. No es una firma electrónica ni una garantía jurídica. |
| Plan y cuota | El registro asigna BASIC con 50 emisiones completas. [SubscriptionQuota](../backend/TFG.Api/Subscriptions/SubscriptionQuota.cs) calcula el consumo por mes natural de Madrid: borradores excluidos, ordinarias y rectificativas emitidas incluidas, anulaciones sin devolución de cuota. Las ampliaciones gratuitas de 50 tienen clave idempotente y se registran por organización en auditoría. DT-14 conserva el prorrateo de los cambios de plan. |
| Persistencia y aislamiento | EF Core/Npgsql, migraciones versionadas, contexto organizativo del backend y RLS-02. La suite independiente de 27 pruebas PostgreSQL/RLS fue superada en un clúster temporal; no se sustituye por pruebas InMemory. |

La verificación integral del 2026-11-21 superó aprovisionamiento, preflight, 14 migraciones, segunda ejecución sin pendientes, endurecimiento, 15 comprobaciones HTTP básicas, Data Protection, cierre y limpieza, incluida TLS-01 para el contenedor CNG de esa ejecución. No recorre todas las funciones de esta tabla ni valida visualmente el frontend. Las evidencias y limitaciones se resumen en el [README](../README.md); la [matriz de trazabilidad](MATRIZ_TRAZABILIDAD.md) mantiene la cobertura por requisito.

## Lectura del diseño histórico

Los apartados numerados 1–10 y los registros fechados que siguen conservan la evolución del diseño. La tabla de fases del apartado 8 y las listas de pendientes del apartado 9 son históricas: las decisiones aprobadas posteriores prevalecen. Los pendientes actuales se consultan en [PENDIENTES_Y_SUPUESTOS.md](PENDIENTES_Y_SUPUESTOS.md), sin dar por cerrados los que no tengan decisión o evidencia.

## 1. Propósito y límites

Este documento propone los agregados, relaciones, invariantes, transacciones y estrategia de persistencia que permitirían implementar RF-01 a RF-10. Separa:

- **Aprobado por v2.6:** comportamiento expresamente indicado en RF y anexos.
- **Propuesta de diseño:** estructura técnica que parece adecuada para cumplirlos, pero que aún no es una decisión funcional.
- **Pendiente de decisión:** comportamiento cuyo detalle no está especificado y que afecta a resultados observables, integridad o aceptación.

El modelo no presupone un motor fiscal integral, no añade reglas fiscales ajenas a v2.6 y no presenta hashes como firmas electrónicas ni como garantía jurídica autónoma. Las tablas `BillingRuleVersion`, `VatRule`, `ExemptionReason`, `WithholdingRule`, `InvoiceSeries`, `ImportBatch`, `ImportResult` e `ImportedInvoiceFingerprint` existen tras sus migraciones versionadas; los demás nombres futuros indicados siguen siendo candidatos.

En el momento de este diseño existían `Organization`, `OrganizationMembership`, `OrganizationPermissionGrant`, `Customer`, `Product`, reglas fiscales versionadas, series, facturas ordinarias y rectificativas, `InvoiceRelation`, suscripciones y `AuditEvent`, además de ASP.NET Core Identity. Las referencias siguientes a importaciones o PDF pendientes describen aquella fase; su implementación actual se resume arriba. Este documento no acredita el estado de ninguna base de desarrollo.

## 2. Reglas funcionales que condicionan el modelo

### 2.1 Aprobadas en v2.6

- El contexto de organización deriva de identidad y membresía autorizadas. El identificador enviado por el navegador no concede acceso. Backend y PostgreSQL RLS complementan la autorización.
- RF-03 permite datos de empresa, clientes y productos o conceptos facturables según permisos. El Anexo B reserva la gestión fiscal de empresa al administrador y condiciona clientes/productos a permisos de gestión.
- RF-04 exige borradores, cálculo conforme a las reglas soportadas, emisión, consulta documental, PDF e instantánea de datos relevantes al emitir.
- RF-05 exige documentos/registro correctivo vinculados, sin editar ni borrar retroactivamente una factura emitida, sin reutilizar números y con permisos del Anexo B/C. El estado y la representación concreta se dejan al diseño de facturación.
- RF-06 exige reglas y series por empresa, resolución de concurrencia en emisión y conservación de la versión de reglas aplicada.
- El Anexo A calcula los totales desde líneas y configuración de empresa; el archivo no incluye totales declarados. Descuentos son por línea; un porcentaje está entre 1 % y 100 %; un descuento por importe no puede producir base negativa; se admiten tipos de IVA distintos por factura; una exención requiere un motivo habilitado y 0 % no significa automáticamente exención. Las retenciones válidas toman porcentaje y base de la configuración. Las reglas se limitan al alcance fiscal configurado.
- La política económica aprobada en D15 expresa importes monetarios con dos decimales, redondea individualmente el descuento de cada línea antes de agregarlo, distribuye proporcionalmente el descuento global manual entre bases imponibles y ajusta determinísticamente los céntimos para que el reparto coincida con el descuento global. Bases, IVA, retenciones y total se calculan en el orden definido por esa política y se expresan con dos decimales. Las cantidades negativas se representan como líneas negativas; los descuentos no pueden producir bases negativas. El Anexo A.3 de v2.6 prohíbe el descuento global en importación: esa entrada solo admite descuentos por línea.
- El contrato de importación admite cantidades negativas, pero no bases imponibles negativas. Los errores estructurales rechazan el archivo; los errores de datos rechazan solo la factura afectada; cada factura importada se procesa en su propia transacción y otras facturas independientes válidas continúan.
- La idempotencia de importación usa SHA-256 determinista de datos de origen normalizados (cliente, fecha, líneas, cantidades, precios, descuentos y datos fiscales relevantes). Excluye `ID_Operacion` e identificadores/serie/número internos. Igual huella se registra como duplicada; contenido diferente es factura distinta. DT-18 define la canonicalización técnica v1.
- RF-08 y C.6 requieren planes de demostración, contratación/cambios simulados, límite mensual por mes natural, inclusión de anuladas/rectificadas y prorrateo si el alta comienza a mitad de mes. No hay pasarela de pago. Los valores de planes son datos de configuración.
- RF-09 exige identificar operaciones relevantes, evaluar integridad con hash o encadenamiento seleccionado, y no reescribir documentos emitidos ni eventos históricos para ocultar cambios. Los detalles de eventos e integridad están pendientes.
- RF-10 permite a cualquier usuario de la empresa consultar su historial de importación aunque no tenga permiso para importar; los resultados se minimizan y protegen.
- F-06/F-07 de v2.6 exigen sucesión normal transaccional con un único administrador activo y sucesión excepcional restringida, auditada y sin acceso ordinario del administrador global a facturas/datos empresariales.

### 2.3 Decisiones posteriores aprobadas

DT-17 y DT-18 concretan asuntos que v2.6 deja al diseño: rectificación/anulación y consumo de cuota; e importación como borrador, persistencia por lote/factura, unidades transaccionales independientes, ausencia de reintentos automáticos y canonicalización v1. La canonicalización de huellas de importación no define el encadenamiento de auditoría RF-09.

### 2.2 Detalles que no deben inferirse

v2.6 no define moneda o multimoneda, precisión decimal de almacenamiento, precisión intermedia, fórmula exacta de prorrateo, vigencia/activación de versiones de reglas, formato/periodo de series, algoritmo de numeración, representación de estados correctivos, contenido exhaustivo del snapshot, retención de PDF/archivo importado, casos exactos cubiertos por el motor fiscal ni diseño canónico/versionado del encadenamiento de auditoría. La política funcional de cálculo y redondeo indicada arriba no está pendiente. D15 exige un ajuste de céntimos uniforme y determinista, pero deja su algoritmo concreto y desempate al diseño técnico.

## 3. Agregados y entidades propuestos

### 3.1 Organización y datos maestros

#### `Organization` — agregado raíz de empresa

Se conserva la entidad existente y sus datos fiscales/contacto. La organización es el propietario lógico de todos los registros funcionales tenant-scoped. Todo agregado de negocio añade `OrganizationId` explícito; la organización no se deduce de un identificador recibido como autorización.

#### `Customer` — ficha de cliente

Entidad tenant-scoped implementada para RF-03 y el `Codigo_Cliente` obligatorio del Anexo A. DT-13 define `Code`, `Name` y `TaxId` como obligatorios, más dirección fiscal, código postal, localidad, provincia, país, correo y teléfono opcionales. Código y NIF son únicos por empresa. La factura emitida deberá guardar los valores relevantes en su snapshot, de modo que cambios posteriores de ficha no reescriban documentos.

La aplicación valida presencia, longitudes, correo de contacto y unicidad tenant-scoped; no interpreta ni certifica la validez fiscal del NIF.

#### `Product` / concepto facturable

`Product` está implementado como catálogo por organización con `Id`, `OrganizationId`, `Code`, `Description` e `IsEnabled`. El código es obligatorio, se recorta y normaliza en mayúsculas invariantemente y es único por empresa; la descripción es obligatoria. Estas longitudes (40 y 250 caracteres) son límites técnicos de almacenamiento, no requisitos fiscales. El catálogo permite resolver `Codigo_Producto` cuando se integre la importación. Un concepto libre no obliga a crear un producto: la línea conservará la descripción que tenía al emitir/importar. No se presupone inventario, coste, precio predeterminado, unidad ni valoración de stock.

Los productos deshabilitados permanecen consultables y conservan su código único; el estado puede cambiarse sin borrar el registro. Al integrar importación, un `Codigo_Producto` informado deberá resolverse a un producto habilitado conforme al Anexo A. `InvoiceLine.ProductId` seguirá siendo una relación candidata opcional: una línea puede referenciar un producto o conservar un concepto puntual. Precio unitario, unidad de facturación, IVA, exención y retención se dejan en la línea/reglas configuradas y no se añaden al catálogo sin una regla funcional aprobada.

### 3.2 Configuración fiscal y de facturación versionada

#### `BillingRuleVersion` — versión inmutable de configuración

La API y UI gestionan las versiones desde `/api/fiscal/rule-versions` con `ManageFiscalSettings`; la organización se deriva de la membresía autenticada. No se incluyen tasas precargadas. Las reglas hijas son `VatRule`, `ExemptionReason` y `WithholdingRule`.

Agregado tenant-scoped implementado con `Id`, `OrganizationId`, `VersionNumber`, `CreatedAt`, `EffectiveFrom`, `EffectiveTo` e `IsLocked`. Tiene unicidad por `(OrganizationId, VersionNumber)`. No incluye `CreatedByUserId` ni selección automática temporal.

La implementación tiene tablas hijas normalizadas:

- `VatRule`: clave/código de tipo IVA, porcentaje y habilitación.
- `ExemptionReason`: motivos habilitados por empresa y referencia desde la regla/línea exenta.
- `WithholdingRule`: código, porcentaje y definición de base de aplicación configurada.
- `DiscountRule` solo si el negocio necesita límites variables por empresa; v2.6 ya fija el rango funcional del descuento porcentual en importación y no exige este catálogo adicional.

La implementación utiliza las tablas `VatRule`, `ExemptionReason` y `WithholdingRule`, cada una asociada a una `BillingRuleVersion` y organización. El código es único dentro de su versión; el porcentaje se almacena como `numeric(12,6)`, sin catálogo de tasas precargado ni validación de regla fiscal externa. Tipo IVA cero y motivo de exención son registros distintos. `ApplicationBaseCode` es un código configurable, no un motor semántico de bases. `EffectiveFrom` y `EffectiveTo` se persisten como fechas opcionales, pero no se valida su orden ni se selecciona/activa automáticamente una versión: la semántica temporal sigue pendiente. La versión y sus hijos pueden editarse hasta que una integración de emisión la marque usada; el almacenamiento impide entonces cambios posteriores. La factura deberá conservar referencia y valores aplicados cuando se implemente.

### 3.3 Numeración

#### `InvoiceSeries`

Implementado como agregado por organización con `Id`, `OrganizationId`, `Code`, `InitialNumber` y `NextNumber`. `Code` es único por organización. El administrador especifica el contador inicial; no se precarga un formato ni se reinicia por periodo. El formato visual, calendario/periodo y numeración de rectificativas siguen pendientes.

`NextNumber` representa el siguiente número disponible. La reserva se implementa como incremento atómico de una fila con retorno del valor reservado, y exige la transacción externa que deberá abarcar la futura emisión. Una reversión revierte también el incremento. La prueba temporal confirmó dos reservas concurrentes consecutivas y aislamiento de la reserva por organización. La futura tabla de facturas aún tendrá que imponer unicidad sobre el número asignado y fijar la representación impresa conforme a decisiones pendientes.

No usar un contador en memoria de la API: no coordina varias instancias. No depender de una secuencia PostgreSQL sin revisar el contrato de privilegios para secuencias y la política de huecos.

### 3.4 Facturación

#### `Invoice` — agregado raíz de documento

Campos candidatos:

- `Id`, `OrganizationId`, `CustomerId`, `InvoiceSeriesId`.
- Estado de borrador/emisión y fechas del documento según el diseño que se apruebe.
- Número solo cuando se emite; componentes internos de número separados de la representación impresa.
- `BillingRuleVersionId` aplicado.
- Descuento global manual (tipo/valor de entrada, importe calculado y distribución por tratamiento fiscal); no se acepta en la entrada de importación.
- Totales calculados a dos decimales: bases imponibles, cuotas de IVA, bases/importes de retención y total.
- Snapshot inmutable de emisor/empresa, destinatario/cliente, líneas, descuentos aplicados, asignaciones de céntimos, desglose por tratamiento fiscal, importes calculados y versión de reglas, más referencia a una eventual corrección.
- Metadatos de importación opcionales para asociar la huella de origen sin hacer que la factura dependa del archivo original.

Una factura emitida no puede volver a borrador ni modificarse documentalmente, y no se puede borrar. Esta invariancia debe imponerse en el dominio y también en persistencia, no solo ocultarse o validarse en la interfaz. Como alternativa técnica pendiente, la persistencia podría rechazar cambios y borrados de documentos emitidos mediante una protección de base de datos adecuada, sin privilegios de bypass; el mecanismo concreto debe decidirse al diseñar el esquema. Los cambios de borrador pueden permitirse dentro de límites explícitos. El snapshot de emisión es inmutable. El borrador y la factura emitida pueden compartir tabla con transición controlada o ser modelos separados; se recomienda una entidad `Invoice` con estados mínimos, pendiente de confirmar estados y campos de transición.

#### `InvoiceLine`

Hija del agregado `Invoice`, con `Id`, `OrganizationId`, `InvoiceId`, orden de línea, `ProductId` opcional y snapshot de descripción. Conserva cantidades, precio unitario, importe bruto de línea, tipo/valor del descuento individual y su importe redondeado a dos decimales, e importe neto de línea (`NetAmount`) después de aplicar ese descuento. Conserva además código y porcentaje fiscal aplicado, motivo de exención y retención/base aplicada cuando corresponda. `NetAmount` es el importe de línea después del descuento propio, antes de distribuir cualquier descuento global; no es la base imponible final. La escala de los valores intermedios sigue pendiente de definición técnica.

En una importación, los datos de línea reflejan el contrato A: `Concepto`, `Cantidad`, `Precio_Unitario`, descuentos opcionales exclusivamente por línea, `Tipo_IVA`, motivo de exención y código de retención. Los campos fiscales del snapshot no deben recalcularse silenciosamente con reglas actuales al leer un documento antiguo.

En la entrada manual también se admiten descuentos individuales por línea conforme a D15, además del descuento global manual. La exclusión del descuento global indicada por A.3 afecta a importación y no restringe el descuento individual manual.

#### Desgloses calculados de factura

Se proponen `InvoiceTaxBreakdown` y `InvoiceWithholdingBreakdown` como componentes persistidos del snapshot (tablas hijas o estructura equivalente). El primero conserva por tratamiento de IVA la base imponible previa al descuento global —suma de `NetAmount` de las líneas de ese tratamiento, por tanto ya neta de los descuentos individuales—, el importe global distribuido, su ajuste de céntimos, la base imponible final, el tipo/regla aplicada, la cuota redondeada y, cuando corresponda, el motivo de exención. El segundo conserva código/regla de retención, base de aplicación, porcentaje e importe calculado. Junto con los importes brutos, descuentos y `NetAmount` por línea, estos valores permiten explicar y reproducir el total emitido sin depender de configuración posterior. La precisión intermedia y la representación física de estos valores quedan por definir técnicamente.

#### Relación de rectificación/anulación — decisión vigente DT-17

`InvoiceRelation` vincula cada rectificativa con la factura emitida y representa la anulación como un registro append-only. La rectificativa se crea mediante copia completa editable en borrador y recibe su numeración al emitirse. La anulación se deriva de la existencia de su relación; el estado persistido y el contenido del original no cambian. La migración habilita RLS forzado, restricciones de vínculo e idempotencia.

### 3.5 Suscripción y cuota

#### `Plan`

Catálogo global pequeño de planes de demostración con nombre/código y límite mensual. Los importes/precios no se modelan hasta que se concreten como configuración. No hay cobro ni pasarela. Al ser catálogo compartido, `Plan` no contiene `OrganizationId`; debe ser de solo lectura para el runtime y no es una tabla de datos de una empresa.

#### `OrganizationSubscription`

Registro tenant-scoped de asignación de `Plan` y vigencia: `Id`, `OrganizationId`, `PlanId`, fecha/hora de inicio y fin, datos de prorrateo necesarios una vez aprobada la fórmula y actor de cambio. Cada cambio simulado cierra la asignación previa y crea otra dentro de una transacción, para conservar qué plan aplicaba a cada periodo.

**Cuota:** como primer diseño se propone evitar un contador independiente que pueda divergir. En la emisión, bloquear la suscripción vigente de la empresa, contar documentos emitidos del mes natural y confirmar la factura dentro de la misma transacción. Esto serializa las emisiones de una organización, opción simple para el prototipo. Si el volumen lo requiere, se podría sustituir por una tabla de consumo mensual con conciliación/reconstrucción, previa decisión técnica.

DT-14 define el prorrateo. DT-17 fija que cada factura rectificativa emitida cuenta como documento adicional por su fecha local de emisión; las facturas originales anuladas o rectificadas mantienen su consumo.

### 3.6 Importación — base técnica de DT-18

#### `ImportBatch`

Entidad implementada tenant-scoped que representa cada intento de archivo. Conserva membresía iniciadora (que identifica al usuario), fecha de recepción/cierre, nombre, formato, estado, contadores y error estructural minimizado. Mantiene índice de historial por empresa y fecha descendente. No guarda por defecto el contenido bruto; su retención/custodia requiere decisión de privacidad y almacenamiento.

#### `ImportResult` (o `ImportBatchItem`)

Hija implementada por factura agrupada por `ID_Operacion`, con estado `Pending`, `Processing`, `DraftCreated`, `Rejected` o `Duplicate`, filas de origen como JSONB, referencia opcional a factura y error minimizado. Las FK compuestas con `OrganizationId` impiden asociaciones entre empresas.

`ImportedInvoiceFingerprint` conserva versión de canonicalización, SHA-256, resultado original y factura; tiene unicidad por empresa/versión/hash y runtime solo recibe SELECT/INSERT. Los duplicados apuntan a la huella previa y conservan su propio resultado de lote. No se almacenan cuerpos completos de solicitudes ni detalles sensibles en logs.

**Transacciones implementadas:** el middleware autentica, valida membresía y prepara acceso. En endpoints marcados para unidades independientes confirma y libera su transacción de contexto antes de entrar al endpoint; `OrganizationUnitOfWorkRunner` crea un ámbito, `DbContext` y transacción nuevos por operación, vuelve a validar membresía/permisos y establece GUC locales de usuario/empresa en cada transacción. No hay transacción anidada ni bypass del middleware. El runner está preparado para su uso futuro; esta fase no contiene el endpoint ni el procesamiento de facturas.

**Canonicalización `v1` implementada:** JSON UTF-8 con propiedades en orden fijo; líneas serializadas en orden de origen; fechas `yyyy-MM-dd`; decimales invariantes sin notación exponencial ni ceros finales insignificantes; campos opcionales vacíos como `null`; códigos trim + `ToUpperInvariant()` según los servicios maestros y fiscales existentes; texto descriptivo recortado sin alterar casing. No se añade normalización Unicode ni equivalencia adicional. SHA-256 hexadecimal en minúsculas. Se excluyen `ID_Operacion`, IDs asignados, lote, serie y número. El vector dorado de prueba fija la representación v1.

**Lectura estructural implementada parcialmente:** `InvoiceImportFileReader` selecciona lectores CSV UTF-8 con `;` y XLSX con hoja exacta `Facturas`, y entrega filas comunes con número de origen, valores originales y normalizados. Encabezados se recortan y comparan sin distinción de mayúsculas; se rechazan nombres desconocidos, duplicados, obligatorios ausentes y el par de descuento incompleto. Se ignoran filas vacías y el archivo completo se rechaza ante ausencia de datos, sintaxis CSV/XLSX inválida o `ID_Operacion` vacío en fila no vacía. Fechas y decimales con formato inválido se informan como incidencias de datos por fila, sin convertirlas en rechazo estructural. XLSX se lee con ZIP/XML del framework, sin evaluar fórmulas ni guardar el archivo.

**Agrupación y validación funcional por factura implementadas parcialmente:** `InvoiceImportGrouper` conserva orden de primera aparición de cada `ID_Operacion`, orden de líneas, números de fila y referencias a los valores originales/normalizados. `InvoiceImportValidator` valida cada grupo independientemente, compara fecha y cliente entre líneas, valida campos obligatorios, códigos de clientes/productos dentro de la organización, productos habilitados, configuración fiscal explícita, descuentos por línea y reglas admitidas de retención. El cliente no tiene estado habilitado en el dominio; de acuerdo con v2.6 A.2, se valida existencia en la empresa. Cada consulta recibe `OrganizationId` y usa los servicios/repositorios tenant-scoped actuales. Los códigos se comparan con la normalización ya usada por los servicios; `ID_Operacion` conserva casing y solo se recorta.

El validador usa `InvoiceCalculator` para cantidades, precios, bases, IVA, descuentos, retenciones y total; expone también total retenido y cantidad a pagar calculada del total menos retenciones. Recibe `BillingRuleVersionId` explícitamente y no decide su vigencia/activación. No ofrece campo para descuento global: v2.6 A.3 y DT-07 excluyen ese descuento de importaciones; una columna extra es rechazada estructuralmente. La validación no persiste resultados ni crea borradores.

**Límites de carga pendientes:** no se encontró una convención de tamaño/número de filas para importaciones y todavía no hay endpoint de carga. Por ello no se fijan límites nuevos en esta fase. Antes de exponer el lector a solicitudes se propone evaluar 10 MiB comprimidos, 50 MiB descomprimidos y 100.000 filas. El primer umbral limita transferencia y memoria de entrada, pero rechaza archivos legítimos mayores; el segundo acota expansión ZIP/XML y consumo de memoria, pero puede excluir libros con muchos estilos/textos; el tercero limita tiempo y almacenamiento intermedio, pero puede excluir lotes grandes válidos. La propuesta no es una decisión aprobada.

### 3.7 Integridad y auditoría

#### `AuditEvent`

Entidad append-only, tenant-scoped para operaciones de empresa. Campos candidatos: `Id`, `OrganizationId`, actor, fecha/hora, tipo de operación, resultado, tipo/ID de agregado, correlación y una carga mínima de datos permitidos. No incluir contraseña, tokens, contenido íntegro del archivo, datos completos de factura ni valores innecesarios.

F-07 exige que el evento de sucesión excepcional registre iniciador, empresa afectada, sucesor, fecha/hora, motivo y referencia a evidencia/autorización externa. La operación de aplicación solo cambia el rol. Esos campos se pueden representar en un subtipo de evento o columnas tipadas, pero no justifican guardar una copia de documentos o la evidencia completa.

El hash/encadenamiento requiere definir canonicalización, versión, orden, alcance (por empresa o global), manejo de concurrencia y procedimiento de verificación. Una opción técnica es un hash por evento sobre el hash previo y campos canónicos; queda abierta y no es garantía jurídica autónoma. El evento debe escribirse en la misma transacción que la operación auditada cuando la atomicidad sea necesaria.

No conceder UPDATE/DELETE ordinarios de runtime sobre eventos históricos. Usar restricciones y un trigger invoker simple de rechazo para proteger inmutabilidad solo si se aprueba como defensa adicional; no utilizar `SECURITY DEFINER`.

## 4. Diagramas

### 4.1 Entidad-relación propuesto

```mermaid
erDiagram
    ORGANIZATION ||--o{ CUSTOMER : owns
    ORGANIZATION ||--o{ PRODUCT : owns
    ORGANIZATION ||--o{ INVOICE_SERIES : configures
    ORGANIZATION ||--o{ BILLING_RULE_VERSION : versions
    ORGANIZATION ||--o{ INVOICE : issues
    ORGANIZATION ||--o{ ORGANIZATION_SUBSCRIPTION : has
    ORGANIZATION ||--o{ IMPORT_BATCH : receives
    ORGANIZATION ||--o{ AUDIT_EVENT : records

    CUSTOMER ||--o{ INVOICE : billed_to
    INVOICE_SERIES ||--o{ INVOICE : numbers
    BILLING_RULE_VERSION ||--o{ INVOICE : calculated_with
    INVOICE ||--|{ INVOICE_LINE : contains
    INVOICE ||--o{ INVOICE_TAX_BREAKDOWN : totals_by_tax
    INVOICE ||--o{ INVOICE_WITHHOLDING_BREAKDOWN : totals_by_withholding
    PRODUCT o|--o{ INVOICE_LINE : catalog_source
    INVOICE ||--o{ INVOICE_RELATION : original
    INVOICE o|--o{ INVOICE_RELATION : related_document

    BILLING_RULE_VERSION ||--o{ TAX_RULE : contains
    BILLING_RULE_VERSION ||--o{ WITHHOLDING_RULE : contains
    BILLING_RULE_VERSION ||--o{ EXEMPTION_REASON : contains

    PLAN ||--o{ ORGANIZATION_SUBSCRIPTION : assigned
    IMPORT_BATCH ||--o{ IMPORT_RESULT : contains
    INVOICE o|--o| IMPORT_RESULT : created_from
    IMPORT_RESULT ||--o| IMPORTED_INVOICE_FINGERPRINT : accepted_fingerprint
    IMPORTED_INVOICE_FINGERPRINT ||--o{ IMPORT_RESULT : duplicate_reference
```

`PLAN` es catálogo global y no tenant-scoped. Las otras relaciones que representan datos de negocio pertenecen a una `Organization`; las líneas y resultados repiten `OrganizationId` deliberadamente para RLS, con FK compuesta que impide asociarlos a un padre de otra empresa.

### 4.2 Modelo de clases conceptual

```mermaid
classDiagram
    class Organization {
      +Guid Id
      +empresa y datos fiscales/contacto actuales
    }
    class Customer {
      +Guid Id
      +Guid OrganizationId
      +string Code
      +datos del cliente por concretar
    }
    class Product {
      +Guid Id
      +Guid OrganizationId
      +string Code
      +string Description
      +bool IsEnabled
    }
    class BillingRuleVersion {
      +Guid Id
      +Guid OrganizationId
      +int VersionNumber
      +DateTime CreatedAt
    }
    class VatRule
    class ExemptionReason
    class WithholdingRule
    class InvoiceSeries {
      +Guid Id
      +Guid OrganizationId
      +string Code
      +long InitialNumber
      +long NextNumber
    }
    class Invoice {
      +Guid Id
      +Guid OrganizationId
      +Guid CustomerId
      +Guid InvoiceSeriesId
      +Guid BillingRuleVersionId
      +InvoiceState State
      +manual global discount input and amount
      +snapshot de emisión
      +totales calculados
    }
    class InvoiceLine {
      +Guid Id
      +Guid OrganizationId
      +Guid InvoiceId
      +Guid ProductId optional
      +decimal Quantity
      +decimal UnitPrice
      +decimal GrossAmount
      +DiscountType/value
      +rounded line discount amount
      +decimal NetAmount
      +snapshot fiscal y de concepto
    }
    class InvoiceTaxBreakdown {
      +Guid InvoiceId
      +Guid OrganizationId
      +tax treatment and rule version
      +pre-global base (sum of net lines)
      +allocated global discount
      +cent adjustment
      +final taxable base and rounded VAT
    }
    class InvoiceWithholdingBreakdown {
      +Guid InvoiceId
      +Guid OrganizationId
      +withholding rule and rate
      +application base
      +rounded withholding amount
    }
    class InvoiceRelation {
      +Guid Id
      +Guid OrganizationId
      +Guid OriginalInvoiceId
      +Guid RelatedInvoiceId optional
      +RelationType
    }
    class Plan {
      +Guid Id
      +string Code
      +int MonthlyInvoiceLimit
    }
    class OrganizationSubscription {
      +Guid Id
      +Guid OrganizationId
      +Guid PlanId
      +DateTime StartsAt
      +DateTime EndsAt optional
    }
    class ImportBatch {
      +Guid Id
      +Guid OrganizationId
      +Guid InitiatedByUserId
      +string FileName
      +DateTime CreatedAt
      +summary/status
    }
    class ImportResult {
      +Guid Id
      +Guid OrganizationId
      +Guid ImportBatchId
      +string OperationId
      +ImportResultStatus
      +string? SourceFingerprint
      +string? CanonicalizationVersion
      +minimized errors
    }
    class AuditEvent {
      +Guid Id
      +Guid OrganizationId
      +Guid? ActorUserId
      +DateTime OccurredAt
      +string EventType
      +string Outcome
      +hash fields pending
    }

    Organization "1" --> "0..*" Customer
    Organization "1" --> "0..*" Product
    Organization "1" --> "0..*" InvoiceSeries
    Organization "1" --> "0..*" BillingRuleVersion
    Organization "1" --> "0..*" Invoice
    Customer "1" --> "0..*" Invoice
    InvoiceSeries "1" --> "0..*" Invoice
    BillingRuleVersion "1" --> "0..*" Invoice
    Invoice "1" *--> "1..*" InvoiceLine
    Invoice "1" *--> "0..*" InvoiceTaxBreakdown
    Invoice "1" *--> "0..*" InvoiceWithholdingBreakdown
    Product "0..1" --> "0..*" InvoiceLine
    Invoice "1" --> "0..*" InvoiceRelation
    Plan "1" --> "0..*" OrganizationSubscription
    Organization "1" --> "0..*" OrganizationSubscription
    ImportBatch "1" *--> "0..*" ImportResult
    ImportResult "0..*" --> "0..1" Invoice
    Organization "1" --> "0..*" AuditEvent
```

Los nombres `InvoiceState`, `RelationType` y `ImportResultStatus` son tipos conceptuales. Los estados exactos de corrección/anulación y de lote deben derivarse de criterios aprobados antes de persistirlos.

## 5. Reglas de negocio y transacciones

### 5.1 Cálculo

**Política funcional aprobada:** el criterio histórico D15 establece calcular cada línea aplicando su descuento propio, agrupar bases por tipo de impuesto, repartir proporcionalmente el descuento global entre esas bases, redondear importes monetarios a dos decimales con regla uniforme y determinista, y asignar determinísticamente cualquier diferencia de céntimos para que las asignaciones sumen exactamente el descuento global redondeado. D15 dice que los impuestos se calculan sobre las bases resultantes y que el desglose y versión de reglas se conservan en el snapshot. La secuencia de abajo explicita cómo se representa esa política en este modelo; no añade una regla fiscal.

1. Calcular el importe bruto de cada línea.
2. Calcular individualmente el descuento de línea y redondearlo a dos decimales antes de agregarlo.
3. Obtener el importe neto de cada línea (`NetAmount`) después de aplicar su descuento individual.
4. Agregar `NetAmount` por tratamiento fiscal. La base imponible anterior al descuento global es esa suma y, por tanto, ya incorpora los descuentos individuales.
5. En facturación manual, aplicar el descuento global si se ha informado y distribuirlo proporcionalmente entre los tratamientos fiscales; registrar cualquier ajuste determinista de céntimos. En importación no se admite descuento global (Anexo A.3 de v2.6).
6. Obtener las bases imponibles finales por tratamiento fiscal.
7. Calcular cuotas de IVA y retenciones conforme a las reglas configuradas y sus bases de aplicación.
8. Calcular el total de la factura a partir de los resultados anteriores.

Todos los importes monetarios se expresan con dos decimales y el redondeo es uniforme y determinista. Las cantidades negativas se conservan en líneas negativas y ningún descuento/cálculo puede producir base imponible negativa.

**Aplicación común:** un único motor de cálculo de dominio/aplicación atiende la facturación manual y la importación sobre líneas normalizadas y una versión inmutable de reglas. Los adaptadores de entrada conservan sus diferencias: la entrada manual puede aplicar descuento global; el Anexo A.3 de v2.6 no permite descuento global en importación y solo admite descuentos por línea. Los snapshots guardan entradas, valores de regla y resultados monetarios aplicados; cambiar reglas después no altera una factura emitida.

**Pendiente técnico, no funcional:** `decimal` en dominio y `numeric(p,s)` en PostgreSQL son candidatos, pero no se fijan precisión intermedia ni precisión/escala física. D15 requiere algoritmo determinista de ajuste de céntimos, pero deja pendiente concretar su algoritmo y orden de desempate; no se define aquí ninguno. También queda por diseñar cómo representar y persistir ajustes y versiones de regla en cada desglose, y qué pruebas de límites/valores intermedios evidenciarán la política. Estos puntos no reabren los importes finales a dos decimales, el orden aprobado ni la política de reparto.

**Límite no resuelto para importes de distinto signo:** v2.6 admite líneas con cantidad negativa, a la vez que exige que las bases imponibles no sean negativas. D15 no especifica cómo distribuir un descuento global cuando la suma neta de un tratamiento fiscal es negativa o cuando los tratamientos tienen importes de distinto signo. En tal caso la proporción puede no representar un reparto válido; además, el agregado de `NetAmount` de un tratamiento puede ser negativo antes incluso del descuento global. Las fuentes disponibles no determinan si estos casos deben rechazarse ni establecen otra regla. No se adopta una solución: el caso debe aclararse antes de cerrar el algoritmo y sus restricciones/pruebas, preservando la prohibición aprobada de bases negativas.

### 5.2 Emisión y snapshot

Una transacción de emisión debería:

1. Usar la identidad/membresía y organización del contexto autorizado; no tomar `OrganizationId` de la solicitud como autorización.
2. Validar Customer/Product y permisos en la misma organización.
3. Bloquear la serie y la suscripción/consumo mensual si hay cuota.
4. Seleccionar la `BillingRuleVersion` aplicable y calcular con el motor común; aplicar el descuento global únicamente cuando el flujo manual lo admita.
5. Reservar número, congelar cabecera/líneas, descuento global si lo hubiera, distribución por tratamiento fiscal, bases, cuotas, retenciones, total y snapshots de terceros/configuración.
6. Registrar el uso de cuota y `AuditEvent`.
7. Confirmar todo junto; en error/cancelación, rollback completo.

El snapshot debe contener datos de emisor/destinatario y líneas/configuración efectivamente usados, no depender de los datos maestros cambiantes. La lista exhaustiva de campos está pendiente. Para el PDF se propone generarlo desde el snapshot; si se exige conservar bytes exactos del documento o reimprimir versiones idénticas, hay que aprobar almacenamiento del artefacto, formato y política de conservación.

### 5.3 Rectificación y anulación

La operación crea un documento o registro relacionado con el original. No actualiza/borrar la factura emitida ni reutiliza su número. Se registra relación y evento en la misma transacción. El permiso es el del Anexo B (administrador y usuarios estándar dentro de la empresa). La forma de numerar una rectificativa, cuándo una anulación genera documento numerado, las relaciones admitidas y presentación de estados requieren decisión antes de migrar.

### 5.4 Importación e idempotencia

Validar esquema del archivo completo primero. Después agrupar filas por `ID_Operacion` incluso no consecutivas; validar por factura fecha y cliente coherentes, códigos existentes/habilitados, descuentos por línea, impuestos y retenciones. La importación invoca el mismo motor de cálculo que la facturación manual, pero su adaptador no admite ni crea descuento global, conforme al Anexo A.3. Cada factura independiente ejecuta el servicio común de emisión en su propia transacción. Guardar resultado de archivo/lote sin exponer datos fiscales innecesarios.

La huella SHA-256 usa la canonicalización v1 documentada en la sección 3.6, excluye `ID_Operacion` e identificadores/número internos, y guarda versión junto a la huella. El índice único por empresa/versión/hash coordina la competencia concurrente; el flujo futuro deberá registrar el resultado nuevo como duplicado al encontrar la huella previa. La compatibilidad de futuras versiones de canonicalización y la retención del archivo siguen pendientes.

### 5.5 Cuota mensual

Bloquear la asignación de suscripción activa por organización al emitir, comprobar uso de mes natural y completar la emisión dentro de la misma transacción. Así dos solicitudes concurrentes no pueden comprobar ambas un cupo y excederlo. El uso se cuenta de documentos confirmados, no de borradores; se conserva la evidencia de emisión aunque haya una anulación posterior.

Quedan pendientes el método exacto de prorrateo y si el documento correctivo consume unidad además del original. La especificación afirma que se cuentan facturas anuladas/rectificadas, pero no detalla cada combinación de originales y documentos correctivos.

### 5.6 Auditoría e integridad

El contrato común de auditoría (campos mínimos, alcance, correlación y reglas de protección) se define en la fase 0. Cada funcionalidad incorpora sus eventos al implementarse y escribe cada evento junto con la mutación de negocio auditada, en la misma transacción cuando corresponda. Los eventos son append-only en el modelo de aplicación y runtime recibe permisos mínimos de inserción/lectura, sin UPDATE/DELETE ordinarios. La fase 6 completa la verificación transversal de integridad y la aceptación; no aplaza hasta entonces la incorporación de eventos a los flujos previos. Si se elige hash encadenado, serializar escrituras por ámbito de cadena con bloqueo transaccional; definir versión/formato canónico y una herramienta de verificación. La evidencia debe usar datos ficticios y logs minimizados.

Se debe diseñar con especial cuidado F-07: el administrador global puede iniciar únicamente una sucesión restringida, y ese acceso no le permite consultar facturas ni otros datos. La manera de autorizar una operación focalizada de cambio de membresía y registrar el evento respetando RLS sigue necesitando decisión técnica; no se resuelve mediante rol superusuario, `BYPASSRLS` o `SECURITY DEFINER`.

## 6. Persistencia, restricciones e índices

### 6.1 Regla tenant y RLS

Toda tabla que contenga datos de una empresa debe tener `OrganizationId NOT NULL`, política RLS habilitada y forzada para runtime, y operaciones filtradas por la organización del middleware. Customer, Product, InvoiceSeries, BillingRuleVersion y sus reglas hijas ya siguen este patrón. Las entidades futuras propuestas también deberán aplicarlo: Invoice, InvoiceLine, InvoiceTaxBreakdown, InvoiceWithholdingBreakdown, InvoiceRelation, OrganizationSubscription, ImportBatch, ImportResult y AuditEvent.

Las claves externas tenant usan pares `(Id, OrganizationId)` únicos y FKs compuestas `(RelatedId, OrganizationId)`. Evita que un `InvoiceLine` enlace un producto de otra empresa aunque alguien envíe otro identificador. `Plan` es catálogo global de solo lectura, no un contenedor de datos tenant; su lectura se concede explícitamente y no abre acceso a tablas de empresa.

Mantener el patrón existente: `OrganizationId` proviene del contexto autenticado validado, los GUC se establecen `SET LOCAL`/`set_config(..., true)` en una transacción, y no se usan roles privilegiados para saltar RLS. Las nuevas tablas no heredan automáticamente las políticas: cada migración debe añadirlas y las pruebas deben probar rol runtime real y conexiones reutilizadas.

### 6.2 Restricciones e índices candidatos

Propuestas sujetas a diseño funcional final:

- Índices por `(OrganizationId, Code)` únicos para `Customer` y `Product` si esos códigos son identificadores por empresa. `Codigo_Cliente` y `Codigo_Producto` necesitan resolución determinista en importación.
- `BillingRuleVersion`: implementado como único `(OrganizationId, VersionNumber)`; fechas opcionales sin índice de versión aplicable hasta definir calendario/activación.
- `InvoiceSeries`: implementado como único `(OrganizationId, Code)`; `NextNumber >= InitialNumber` y contador de incremento atómico. Periodo/año de serie queda por decidir.
- `Invoice`: FK compuestas al Customer, Series y RuleVersion de la misma empresa; unicidad `(OrganizationId, InvoiceSeriesId, Number)` cuando el número se asigna; chequeos de estado/transición en dominio y protección de persistencia para impedir volver a borrador, modificar o borrar documentos emitidos. El mecanismo físico exacto queda pendiente.
- `InvoiceLine`: FK compuesta a Invoice y opcional Product; cantidades negativas se representan con signo negativo y los descuentos/cálculos no producen bases negativas. Importes de descuento de línea persistidos a dos decimales; la precisión intermedia y escala `numeric(p,s)` quedan por decidir.
- Desgloses de factura: unicidad por factura y tratamiento/regla fiscal aplicable para `InvoiceTaxBreakdown`, y por factura/regla de retención para `InvoiceWithholdingBreakdown`; almacenar las bases, distribución del descuento global, tasas y resultados redondeados necesarios para explicar el snapshot.
- `InvoiceTaxBreakdown`: la base imponible final persistida debe ser no negativa, conforme al contrato fiscal de v2.6. Esta restricción no determina por sí sola cómo admitir o rechazar líneas de distinto signo que produzcan una suma neta negativa por tratamiento fiscal; ese caso sigue sin regla de negocio especificada.
- `ImportedInvoiceFingerprint`: índice único por `(OrganizationId, CanonicalizationVersion, Sha256)` y runtime solo SELECT/INSERT. Los intentos duplicados son nuevos `ImportResult` que apuntan a la huella ya registrada. `ImportResult`: único `(OrganizationId, ImportBatchId, OperationId)` por grupo dentro del lote.
- `OrganizationSubscription`: índice que impida más de una suscripción vigente por organización. No introducir extensiones PostgreSQL para exclusión de periodos sin aprobación.
- `ImportBatch`: índice `(OrganizationId, ReceivedAt DESC)` para historial. `AuditEvent`: índices de organización/fecha y clave de orden de cadena.
- `InvoiceRelation`: impedir autorrelación, restringir duplicados conforme al tipo de relación definido y mantener ambos documentos en la misma organización.

Las tablas ya implementadas usan `numeric(12,6)` para tasas, longitudes declaradas en configuraciones EF e índices descritos arriba. Los tipos/precisiones, estados, nulabilidad e índices de entidades futuras deben aparecer en su migración solo después de cerrar las decisiones asociadas. Atributos de consulta/códigos no se hacen únicos por conveniencia si la especificación no los necesita.

## 7. Arquitectura por capas y límites transaccionales

- **Domain:** agregados e invariantes de factura, reglas versionadas, importación y suscripción; sin dependencias de EF, HTTP, PostgreSQL o React.
- **Application:** casos de uso `CreateDraft`, `IssueInvoice`, `Correct/CancelInvoice`, `ImportInvoices`, `GetImportHistory`, `ChangeOrganizationPlan`; autorización por los permisos existentes; cálculo compartido; límites de unidad de trabajo/transacción.
- **Infrastructure:** EF Core, restricciones e índices, migraciones aprobadas, repositorios/adaptadores y RLS PostgreSQL.
- **API:** DTO/validación de entrada, identidad, anti-CSRF, código HTTP; no contiene cálculo fiscal ni usa IDs de organización del cliente como autorización.
- **Frontend:** formularios/listados y servicio API; controles UI ayudan al uso pero no sustituyen autorización del backend.

Transacciones críticas:

1. Emisión: cálculo/versionado + número + factura/líneas/snapshot + cuota + auditoría.
2. Rectificación/anulación: nuevo documento/relación + auditoría + cuota según regla acordada; original intacto.
3. Importación: una transacción por factura válida, además de persistencia de lote/resultados; no una sola transacción que revierta facturas independientes válidas.
4. Cambio de suscripción: cierre/apertura de vigencias y auditoría; serializar con emisiones al cambiar el plan.
5. Sucesión del administrador: verificación, cambio de rol, auditoría y único administrador en una transacción.

No compartir la contraseña de migración con runtime. Los permisos runtime, RLS y privilegios por secuencia se definen por nuevas tablas y scripts revisados; este documento no autoriza ejecutarlos.

## 8. Relación histórica con las siete fases aprobadas del plan

| Fase del inventario | RF | Agregados/modelo que prepara o completa | Dependencia de dominio |
|---|---|---|---|
| 0. Identidad, autorización, tenant y contratos de auditoría | RF-01, RF-02 | Organization/Membership actuales, autorización, tenant FKs/RLS y contrato común de AuditEvent | Base para todas las tablas y comandos tenant; define cómo se incorporan eventos desde cada fase. |
| 1. Datos maestros y reglas/series | RF-03, RF-06 | Customer, Product, BillingRuleVersion, reglas hijas e InvoiceSeries | Gestión parcial; emisión ordinaria integrada. Selección temporal y correctivas pendientes. |
| 2. Suscripciones, planes y diseño del control de cuota | RF-08 | BillingPlans, OrganizationSubscription, comprobación transaccional y AuditEvent | BASIC automático y ampliaciones de cuota integrados con la emisión; pendiente la nueva evidencia PostgreSQL/RLS. |
| 3. Ciclo esencial de facturación | RF-04 | Invoice, InvoiceLine, snapshots, cálculo y emisión | Borrador y emisión ordinaria implementados; PDF y áreas económicas pendientes. Importación se integra más adelante. |
| 4. Rectificación y anulación | RF-05 | InvoiceRelation/documento correctivo y reglas de inmutabilidad | Requiere factura emitida y numeración (fase 3); aporta eventos de auditoría y requiere aplicar la semántica de cuota acordada. |
| 5. Importación e historial | RF-07, RF-10 | `ImportBatch`, `ImportResult`, huella v1, ejecutor transaccional, lector, agrupador y validador/cálculo en memoria implementados parcialmente; faltan persistencia de resultados, orquestación de borradores, endpoints y lectura paginada | La integración depende de datos maestros/reglas (fase 1), borradores/cálculo (fase 3) y contexto/autorización (fase 0). |
| 6. Integridad, verificación y aceptación transversal | RF-09 | AuditEvent, encadenamiento/verificador y conciliación de invariantes | Eventos append-only de emisión/suscripción existen; esta fase debe ampliar cobertura y añadir verificación de integridad. |

## 9. Lista histórica de decisiones previa a integrar emisión y ampliar el modelo

### Decisiones de diseño técnico pendientes sobre el cálculo económico

La política funcional económica de esta sección está aprobada y no requiere una nueva decisión. Quedan por cerrar aspectos de implementación: precisión intermedia y escalas concretas `numeric(p,s)`, representación/persistencia del ajuste de céntimos, especificación técnica y desempate deterministas requeridos por D15, y pruebas exactas de valores límite y resultados intermedios. v2.6 Anexo A.3 mantiene la prohibición de descuento global en importación.

### Otras decisiones funcionales que requieren revisión con tutor/estudiante

1. **Vigencia de reglas:** en qué momento se fija la versión para borrador/emisión, cómo se activa una versión y qué ocurre si se modifica la regla con borradores abiertos.
2. **Series y numeración:** año natural, tipos ordinario/rectificativo separados y contador inicial 1 están aprobados. Siguen pendientes el formato fiscal final, representación de número y reglas de numeración/consumo para rectificativas o anulaciones. Preservar números emitidos sin reuso es obligatorio.
3. **Rectificación/anulación:** estados exactos, si anulación crea documento numerado o solo registro, tipos de vínculos permitidos y campos visibles al usuario. C.3 deja expresamente la representación concreta pendiente.
4. **Snapshot y PDF:** campos inmutables mínimos (emisor, cliente, líneas, reglas, totales), si un PDF se regenera desde snapshot o se conservan bytes exactos, y política de conservación.
5. **Cuotas:** la fórmula aprobada prorratea por días restantes inclusivos con truncado hacia abajo, y el cambio de plan es inmediato. Sigue pendiente cómo contabilizar documentos correctivos en su futura implementación; las facturas ya emitidas siguen consumiendo aunque luego sean anuladas.
6. **Importación:** DT-18 fija canonicalización v1, normalización de códigos conforme a los servicios existentes, orden de líneas y tratamiento de vacíos/decimales; una misma huella compite bajo índice único y genera resultado duplicado sin segundo borrador. Siguen pendientes la política de retención del archivo original y la recuperación manual de lotes/facturas incompletos. No hay reintentos automáticos.
7. **Auditoría:** lista cerrada de operaciones relevantes, alcance de cadena hash (por empresa/global), formato canónico/versionado, tratamiento de correcciones y procedimiento verificable. No convertir el hash en una promesa jurídica.
8. **Datos maestros:** Customer queda definido por DT-13; permanecen pendientes los campos y claves de negocio de Product y la regla de que la importación podrá referenciar opcionalmente un producto habilitado.
9. **Sucesión excepcional:** F-07 está aprobada funcionalmente, pero su autorización técnica global y forma de satisfacer RLS sin permitir lectura ordinaria a otras empresas requieren cerrar PT-01/PT-02 de `DECISIONES_TECNICAS.md` antes de diseñar su migración/política.
10. **Líneas de distinto signo por tratamiento fiscal:** v2.6 permite cantidades negativas y prohíbe bases imponibles negativas, pero las fuentes no especifican el comportamiento cuando la suma de `NetAmount` de un tratamiento queda negativa o al aplicar un descuento global entre grupos de distinto signo. Debe definirse cómo hacer cumplir la prohibición sin inventar una regla de cálculo; hasta entonces no puede cerrarse el algoritmo de distribución ni el criterio de aceptación de ese borde.

### Otras decisiones de diseño técnico a registrar

- Códigos y semántica fiscal de `ApplicationBaseCode`, rango permitido de tasas si se exige una validación funcional y si los códigos de reglas deben ser únicos entre versiones o solo dentro de cada versión.
- Entidad única `Invoice` con transición Draft/Issued o separación de borrador y documento emitido.
- Si `InvoiceRelation` es entidad explícita o se modelan relaciones con una referencia tipada.
- Restricción única `(OrganizationId, SeriesId, Number)` y estrategia de cuota bajo concurrencia (implementadas y probadas en el flujo actual).
- Representación de errores del lote sin retener datos sensibles.
- Campos JSON frente a columnas tipadas para payload mínimo de auditoría.
- Precisión física y claves/indexes una vez aprobados los puntos funcionales anteriores.

No se añaden a la implementación actual comportamientos bloqueados por estas decisiones. Las decisiones aprobadas en v2.6 no se reabren: estos puntos solo concretan aquello que la propia especificación dejó al diseño técnico o funcional.

## 10. Trazabilidad de entidades a RF

| Modelo propuesto | RF principal | Dependencias / motivo |
|---|---|---|
| Organization, Customer, Product | RF-03 | Datos maestros por empresa y referencia de importación. |
| BillingRuleVersion, VatRule, ExemptionReason, WithholdingRule | RF-04, RF-06, RF-07 | Configuración fiscal versionada; cálculo compartido y validación parcial de importación en memoria. |
| InvoiceSeries | RF-06, RF-04, RF-05 | Número concurrente para emisión y documentos correctivos. |
| Invoice, InvoiceLine, InvoiceTaxBreakdown, InvoiceWithholdingBreakdown, InvoiceRelation | RF-04, RF-05 | Importe neto por línea, descuentos, reparto/ajustes, bases, IVA, retenciones, snapshot reproducible, emisión y correcciones vinculadas. |
| Plan, OrganizationSubscription | RF-08 | Asignación y límite mensual sin pasarela. |
| ImportBatch, ImportResult, ImportedInvoiceFingerprint | RF-07, RF-10 | Modelo parcial y tenant-scoped; faltan procesamiento funcional e historial consultable. |
| AuditEvent | RF-09; también F-07/RF-01 | Operaciones identificables y evidencia de integridad, incluyendo sucesión restringida. |
| OrganizationId/RLS en todas las anteriores tenant-scoped | RF-01, RF-02 | Defensa de backend + RLS, aislamiento de filas y FKs compuestas. |

**Resultado vigente tras RF-04 borradores (histórico):** las reglas fiscales explícitamente elegidas se copian como snapshots en líneas/desgloses de borrador y la versión se bloquea al usarse. La emisión transaccional se añadió el 2026-11-05; ver la sección vigente al final. La selección automática por vigencia sigue pendiente.

## Implementación de borradores de factura — 2026-11-03

- Este apartado describe el estado de borradores inmediatamente después de la implementación del 2026-11-03. La transición `Draft -> Issued` se habilitó después según la sección vigente al final.
- La cabecera conserva `BillingRuleVersionId`, fecha, snapshots de emisor y cliente, importes y descuento global solicitado como importe monetario.
- `InvoiceLine` conserva cantidad, precio, descuentos, concepto, versión y snapshots de IVA/exención/retención seleccionados; `InvoiceTaxBreakdown` conserva bases, reparto del descuento global e IVA por tratamiento.
- Las claves foráneas de cliente, configuración fiscal, factura, producto y organización llevan la combinación de `OrganizationId` para impedir asociaciones cruzadas; las tablas activan y fuerzan RLS.
- Las líneas y desgloses solo se insertan, actualizan o eliminan mientras la cabecera permanece en borrador. No hay `SECURITY DEFINER` ni bypass RLS.
- El motor usa céntimos enteros después de validar importes decimales; los medios céntimos, empates que requieren `TreatmentKey`, descuento en línea negativa y retenciones con base pendiente se rechazan explícitamente.
- Se permiten descuentos individuales por línea en la creación manual; el neto resultante alimenta el descuento global manual y las bases por tratamiento. v2.6 A.3 prohíbe el descuento global en importación, pero no reserva los descuentos individuales exclusivamente a importación.
- Al 2026-11-05 se implementó el desglose de retención para la base soportada, e `InvoiceWithholdingBreakdown` existe. `InvoiceRelation` y documentos correctivos siguen pendientes.

## Registro histórico de implementación — emisión, suscripción y auditoría (2026-11-05)

### Emisión ordinaria

- `Invoice` tiene estados `Draft` e `Issued`; una emisión fija `IssuedAt`, año y tipo documental, serie/código y número, clave idempotente, desglose de retención e importe a pagar. Las líneas conservan snapshots de reglas/base de retención.
- El endpoint de emisión recibe `SeriesId` y `Idempotency-Key`; no acepta una organización como autorización. La organización deriva del usuario y su membresía activa.
- La transacción verifica que factura, cliente, emisor, versión fiscal, serie y membresía pertenecen a la misma organización; valida soportabilidad del cálculo; bloquea la organización para serializar con cambios de plan; comprueba cuota; reserva el número por incremento atómico; guarda snapshots y `AuditEvent`. Un fallo revierte todo. Repetir una clave en la misma organización resuelve al documento previamente emitido.
- El documento emitido y sus hijos son inmutables por restricciones de persistencia PostgreSQL. La reserva de número nunca se completa fuera de la transacción.

### Series y cálculo fiscal soportado

- Cada serie se particiona por organización, año natural, tipo documental (`Ordinary`/`Rectifying`) y código. El primer número de cada serie es 1. La interfaz puede mostrar año, tipo, código y secuencia; esta etiqueta no es una promesa de formato normativo.
- Solo se emiten documentos ordinarios. El tipo rectificativo está modelado para futuro uso, sin endpoint ni relación correctiva.
- La base soportada para retención es `PROFESSIONAL_IRPF_EXCLUDING_VAT`; se excluye IVA y el descuento global reduce la base según su asignación a líneas. Si el grupo combina reglas incompatibles o la base no se soporta, se rechaza la emisión. No se amplía a un motor fiscal genérico.
- La versión fiscal sigue seleccionándose expresamente en el borrador; no hay selección automática por vigencia.

### Suscripción y cuota

- `OrganizationSubscription` conserva el historial de asignaciones y solo permite una activa. El catálogo configura BASIC con 50 facturas. La nueva organización recibe las 50 completas al registrarse. Una organización existente puede activar un plan en la gestión autorizada.
- Las activaciones explícitas y los cambios de plan conservan el prorrateo de DT-14. Se serializan con emisión y ampliaciones mediante el bloqueo de Organization.
- El consumo cuenta documentos emitidos por mes de Madrid, incluidos los rectificativos y los que luego se anulen. Una ampliación se registra como un evento inmutable asociado a la organización y suma 50 al límite de ese mes.

### Auditoría, seguridad y evidencia

- `AuditEvent` registra organización, actor, acción, tipo/id de entidad, fecha y payload reducido para emisión/cambio de plan. Un trigger impide UPDATE/DELETE y el rol runtime tiene SELECT/INSERT solamente.
- No se implementa hash ni encadenamiento. Esto es auditoría append-only a nivel de base, no garantía criptográfica/jurídica.
- La migración `20261105172729_TransactionalInvoiceIssuance` añade estos campos/tablas, restricciones, trigger, políticas RLS habilitadas y forzadas y grants mínimos. EF Runtime/Design y dotnet-ef 10.0.13; Npgsql EF 10.0.3. EF Tools informó que modelo y snapshot coinciden.
- La migración y las pruebas se ejecutaron solo en un PostgreSQL 17 temporal. La suite RLS con `tfg_runtime` obtuvo 19/19 y eliminó el clúster; no se tocó la base de desarrollo.
