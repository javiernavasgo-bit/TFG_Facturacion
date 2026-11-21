-- 02-harden-runtime.sql
-- Requiere PostgreSQL 16+.
-- Ejecutar con psql como postgres, conectado a tfg_facturacion:
--   psql -X -U postgres -d tfg_facturacion -f 02-harden-runtime.sql
  -- Requiere que estén creadas las tablas de las migraciones aplicables.

\set ON_ERROR_STOP on

-- El rol runtime no necesita privilegios sobre secuencias:
-- AspNetUsers y OrganizationPermissionGrant usan UUID, y la API no inserta
-- filas en las tablas de claims con columnas identity.
REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC, tfg_runtime;

-- Empezar desde cero para las tablas actuales del esquema.
REVOKE ALL PRIVILEGES ON ALL TABLES IN SCHEMA public FROM PUBLIC, tfg_runtime;

-- Runtime puede usar el esquema, no crear objetos dentro de él.
REVOKE ALL PRIVILEGES ON SCHEMA public FROM tfg_runtime;
GRANT USAGE ON SCHEMA public TO tfg_runtime;

-- Identity: cuenta, inicio de sesión y lectura de roles/claims.
GRANT SELECT, INSERT, UPDATE
    ON TABLE public."AspNetUsers" TO tfg_runtime;

GRANT SELECT
    ON TABLE public."AspNetRoles" TO tfg_runtime;

GRANT SELECT, INSERT, DELETE
    ON TABLE public."AspNetUserRoles" TO tfg_runtime;

GRANT SELECT
    ON TABLE public."AspNetUserClaims" TO tfg_runtime;

GRANT SELECT
    ON TABLE public."AspNetRoleClaims" TO tfg_runtime;

-- No se conceden permisos sobre AspNetUserLogins,
-- AspNetUserTokens ni __EFMigrationsHistory.

-- Alta inicial y comprobación de pertenencia organizativa.
GRANT SELECT, INSERT, UPDATE
    ON TABLE public."Organization" TO tfg_runtime;

GRANT SELECT, INSERT, UPDATE
    ON TABLE public."OrganizationMembership" TO tfg_runtime;

-- La API lee concesiones, crea concesiones y las revoca.
-- No las actualiza. La clave es UUID, por lo que no hay secuencia asociada.
GRANT SELECT, INSERT, DELETE
    ON TABLE public."OrganizationPermissionGrant" TO tfg_runtime;

  -- Clientes: consulta, alta y edición, acotadas por las políticas RLS.
  -- No se concede DELETE porque el flujo no lo expone.
  GRANT SELECT, INSERT, UPDATE
      ON TABLE public."Customer" TO tfg_runtime;

-- Productos: consulta, alta y edición, acotadas por las políticas RLS.
-- No se concede DELETE porque el flujo no lo expone.
GRANT SELECT, INSERT, UPDATE
    ON TABLE public."Product" TO tfg_runtime;

-- Configuración fiscal versionada y series: no se concede DELETE.
GRANT SELECT, INSERT, UPDATE ON TABLE public."BillingRuleVersion" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE ON TABLE public."VatRule" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE ON TABLE public."ExemptionReason" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE ON TABLE public."WithholdingRule" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE ON TABLE public."InvoiceSeries" TO tfg_runtime;

-- Borradores: el runtime puede consultar, crear y actualizar la cabecera;
-- no puede eliminarlas ni emitirlas. Las líneas y desgloses solo se gestionan
-- mientras la factura siga en estado Draft, protegido también por triggers.
GRANT SELECT, INSERT, UPDATE ON TABLE public."Invoice" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public."InvoiceLine" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public."InvoiceTaxBreakdown" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public."InvoiceWithholdingBreakdown" TO tfg_runtime;

-- La suscripción conserva historial; el runtime cierra una asignación activa
-- e inserta la nueva, sin borrar ni reescribir asignaciones cerradas.
GRANT SELECT, INSERT, UPDATE ON TABLE public."OrganizationSubscription" TO tfg_runtime;

-- Auditoría append-only: no se conceden UPDATE ni DELETE.
GRANT SELECT, INSERT ON TABLE public."AuditEvent" TO tfg_runtime;

-- Las relaciones entre facturas son append-only. La API crea una anulación
-- o enlaza una rectificativa; runtime no puede editar ni borrar la relación.
GRANT SELECT, INSERT ON TABLE public."InvoiceRelation" TO tfg_runtime;

-- Importación: lotes/resultados pueden actualizar su progreso; las huellas
-- se conservan append-only para que la deduplicación no pueda alterarse.
GRANT SELECT, INSERT, UPDATE ON TABLE public."ImportBatch" TO tfg_runtime;
GRANT SELECT, INSERT, UPDATE ON TABLE public."ImportResult" TO tfg_runtime;
GRANT SELECT, INSERT ON TABLE public."ImportedInvoiceFingerprint" TO tfg_runtime;

-- Los objetos futuros creados por tfg_owner tampoco reciben permisos
-- automáticos para PUBLIC o tfg_runtime.
ALTER DEFAULT PRIVILEGES FOR ROLE tfg_owner IN SCHEMA public
    REVOKE ALL ON TABLES FROM PUBLIC, tfg_runtime;

ALTER DEFAULT PRIVILEGES FOR ROLE tfg_owner IN SCHEMA public
    REVOKE ALL ON SEQUENCES FROM PUBLIC, tfg_runtime;

-- Comprobaciones de solo lectura: atributos y membresías de roles.
SELECT rolname, rolcanlogin, rolinherit, rolsuper, rolcreatedb,
       rolcreaterole, rolreplication, rolbypassrls
FROM pg_roles
WHERE rolname IN ('postgres', 'tfg_owner', 'tfg_migrator', 'tfg_runtime')
ORDER BY rolname;

SELECT pg_get_userbyid(member) AS member,
       pg_get_userbyid(roleid) AS granted_role,
       admin_option, inherit_option, set_option
FROM pg_auth_members
WHERE roleid = 'tfg_owner'::regrole
   OR member IN ('tfg_migrator'::regrole, 'tfg_runtime'::regrole)
ORDER BY member, roleid;

-- Propietarios aprobados.
SELECT pg_get_userbyid(datdba) AS database_owner
FROM pg_database
WHERE datname = 'tfg_facturacion';

SELECT nspname AS schema_name, pg_get_userbyid(nspowner) AS schema_owner
FROM pg_namespace
WHERE nspname = 'public';

-- Privilegios efectivos de base y esquema para runtime.
SELECT
    has_database_privilege('tfg_runtime', 'tfg_facturacion', 'CONNECT')
        AS database_connect,
    has_database_privilege('tfg_runtime', 'tfg_facturacion', 'CREATE')
        AS database_create,
    has_database_privilege('tfg_runtime', 'tfg_facturacion', 'TEMPORARY')
        AS database_temporary,
    has_schema_privilege('tfg_runtime', 'public', 'USAGE')
        AS schema_usage,
    has_schema_privilege('tfg_runtime', 'public', 'CREATE')
        AS schema_create;

-- Comparar los privilegios efectivos por tabla con la matriz aprobada.
WITH expected(table_name, grants) AS (
    VALUES
        ('AspNetUsers',                    ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('AspNetRoles',                    ARRAY['SELECT']::text[]),
        ('AspNetUserRoles',                ARRAY['SELECT','INSERT','DELETE']::text[]),
        ('AspNetUserClaims',               ARRAY['SELECT']::text[]),
        ('AspNetRoleClaims',               ARRAY['SELECT']::text[]),
        ('Organization',                   ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('OrganizationMembership',         ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('OrganizationPermissionGrant',    ARRAY['SELECT','INSERT','DELETE']::text[]),
        ('Customer',                       ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('Product',                        ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('BillingRuleVersion',             ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('VatRule',                        ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('ExemptionReason',                ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('WithholdingRule',                ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('InvoiceSeries',                  ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('Invoice',                        ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('InvoiceLine',                    ARRAY['SELECT','INSERT','UPDATE','DELETE']::text[]),
        ('InvoiceTaxBreakdown',            ARRAY['SELECT','INSERT','UPDATE','DELETE']::text[]),
        ('InvoiceWithholdingBreakdown',    ARRAY['SELECT','INSERT','UPDATE','DELETE']::text[]),
        ('OrganizationSubscription',       ARRAY['SELECT','INSERT','UPDATE']::text[]),
        ('AuditEvent',                     ARRAY['SELECT','INSERT']::text[]),
        ('AspNetUserLogins',               ARRAY[]::text[]),
        ('AspNetUserTokens',               ARRAY[]::text[]),
        ('__EFMigrationsHistory',          ARRAY[]::text[])
),
privileges(privilege_name) AS (
    VALUES
        ('SELECT'),
        ('INSERT'),
        ('UPDATE'),
        ('DELETE'),
        ('TRUNCATE'),
        ('REFERENCES'),
        ('TRIGGER')
)
SELECT
    e.table_name,
    p.privilege_name,
    p.privilege_name = ANY(e.grants) AS expected,
    has_table_privilege(
        'tfg_runtime',
        format('%I.%I', 'public', e.table_name),
        p.privilege_name
    ) AS effective,
    (
        p.privilege_name = ANY(e.grants)
    ) = has_table_privilege(
        'tfg_runtime',
        format('%I.%I', 'public', e.table_name),
        p.privilege_name
    ) AS matches
FROM expected e
CROSS JOIN privileges p
ORDER BY e.table_name, p.privilege_name;

-- No privilegios efectivos de runtime sobre secuencias.
SELECT
    schemaname,
    sequencename,
    has_sequence_privilege(
        'tfg_runtime',
        format('%I.%I', schemaname, sequencename),
        'USAGE'
    ) AS usage,
    has_sequence_privilege(
        'tfg_runtime',
        format('%I.%I', schemaname, sequencename),
        'SELECT'
    ) AS select,
    has_sequence_privilege(
        'tfg_runtime',
        format('%I.%I', schemaname, sequencename),
        'UPDATE'
    ) AS update
FROM pg_sequences
WHERE schemaname = 'public'
ORDER BY sequencename;

-- ACLs por defecto explícitas de tfg_owner para public y ámbito global.
SELECT
    COALESCE(n.nspname, '<global>') AS scope,
    d.defaclobjtype AS object_type,
    CASE
        WHEN acl.grantee = 0 THEN 'PUBLIC'
        ELSE pg_get_userbyid(acl.grantee)
    END AS grantee,
    acl.privilege_type,
    acl.is_grantable
FROM pg_default_acl d
LEFT JOIN pg_namespace n ON n.oid = d.defaclnamespace
CROSS JOIN LATERAL aclexplode(d.defaclacl) acl
WHERE d.defaclrole = 'tfg_owner'::regrole
  AND (d.defaclnamespace = 0 OR n.nspname = 'public')
ORDER BY scope, object_type, grantee, privilege_type;
