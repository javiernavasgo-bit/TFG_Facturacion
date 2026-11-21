-- 01-create-roles-and-database.sql
-- Requiere PostgreSQL 16+.
-- Ejecutar con psql como postgres, conectado a la base postgres:
--   psql -X -U postgres -d postgres -f 01-create-roles-and-database.sql
-- No ejecutar dentro de una transacción: CREATE DATABASE no puede ejecutarse
-- dentro de un bloque transaccional.

\set ON_ERROR_STOP on

-- postgres es el rol administrativo existente; este script no lo modifica.

CREATE ROLE tfg_owner
    NOLOGIN
    NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;

-- Se crean inicialmente sin LOGIN para establecer la contraseña antes
-- de habilitar conexiones.
CREATE ROLE tfg_migrator
    NOLOGIN INHERIT
    NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;

\password tfg_migrator
ALTER ROLE tfg_migrator LOGIN;

CREATE ROLE tfg_runtime
    NOLOGIN INHERIT
    NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;

\password tfg_runtime
ALTER ROLE tfg_runtime LOGIN;

-- INHERIT permite heredar los privilegios de tfg_owner.
-- SET permite que la conexión de migraciones asuma tfg_owner.
-- No se concede ADMIN OPTION.
GRANT tfg_owner TO tfg_migrator
    WITH INHERIT TRUE, SET TRUE;

-- El migrador comprueba que la base nueva pertenece a tfg_owner.
CREATE DATABASE tfg_facturacion OWNER tfg_owner;

-- Quitar a PUBLIC los permisos predeterminados de conexión y tablas temporales.
REVOKE ALL PRIVILEGES ON DATABASE tfg_facturacion FROM PUBLIC;

-- Las dos conexiones previstas necesitan CONNECT.
-- tfg_owner no inicia sesión directamente.
GRANT CONNECT ON DATABASE tfg_facturacion
    TO tfg_migrator, tfg_runtime;

-- Continuar conectado como postgres, ahora a la base de la aplicación.
\connect tfg_facturacion postgres

-- El migrador también comprueba el propietario de public.
ALTER SCHEMA public OWNER TO tfg_owner;

-- Runtime puede resolver objetos del esquema, pero no crear objetos.
REVOKE ALL PRIVILEGES ON SCHEMA public FROM PUBLIC;
REVOKE ALL PRIVILEGES ON SCHEMA public FROM tfg_runtime;
GRANT USAGE ON SCHEMA public TO tfg_runtime;

-- Los objetos futuros creados bajo SET ROLE tfg_owner no conceden por defecto
-- acceso a PUBLIC ni a tfg_runtime. Las migraciones futuras deberán añadir
-- GRANTs explícitos solo cuando una función implementada los necesite.
ALTER DEFAULT PRIVILEGES FOR ROLE tfg_owner IN SCHEMA public
    REVOKE ALL ON TABLES FROM PUBLIC, tfg_runtime;

ALTER DEFAULT PRIVILEGES FOR ROLE tfg_owner IN SCHEMA public
    REVOKE ALL ON SEQUENCES FROM PUBLIC, tfg_runtime;

-- Comprobaciones de solo lectura de roles y propietarios.
SELECT rolname, rolcanlogin, rolinherit, rolsuper, rolcreatedb,
       rolcreaterole, rolreplication, rolbypassrls
FROM pg_roles
WHERE rolname IN ('postgres', 'tfg_owner', 'tfg_migrator', 'tfg_runtime')
ORDER BY rolname;

SELECT pg_get_userbyid(datdba) AS database_owner
FROM pg_database
WHERE datname = 'tfg_facturacion';

SELECT nspname AS schema_name, pg_get_userbyid(nspowner) AS schema_owner
FROM pg_namespace
WHERE nspname = 'public';

SELECT pg_get_userbyid(member) AS member,
       pg_get_userbyid(roleid) AS granted_role,
       admin_option, inherit_option, set_option
FROM pg_auth_members
WHERE roleid = 'tfg_owner'::regrole
   OR member IN ('tfg_migrator'::regrole, 'tfg_runtime'::regrole)
ORDER BY member, roleid;
