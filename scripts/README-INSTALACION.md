# Instalación del entorno — Windows 11

## Recomendación
Abre PowerShell sin elevar y sitúate en la raíz del repositorio.

## 1. Verificar el equipo antes de instalar
Desde la raíz del repositorio:

```powershell
.\scripts\Test-DevEnvironment.ps1
```

El informe se guardará en `reports/`. Es normal que varias herramientas aparezcan como ausentes en un PC limpio.

## 2. Simular la instalación
```powershell
.\scripts\Install-DevEnvironment.ps1 -All -WhatIf
```
Esto muestra los paquetes seleccionados sin instalarlos.

## 3. Instalar herramientas
Para instalar las herramientas de desarrollo y elegir PostgreSQL 17 por separado:

```powershell
.\scripts\Install-DevEnvironment.ps1 -IncludeGit -IncludeVSCode -IncludeDotNet -IncludeNode
```

El script solicita a winget instalar:
- Git for Windows
- Visual Studio Code
- .NET 10 SDK
- Node.js LTS con npm

Puede aparecer alguna solicitud de confirmación de Windows o del instalador. No compartas contraseñas con Codex ni las guardes en el repositorio. PostgreSQL puede requerir configuración manual de contraseña del usuario administrador y verificación del servicio.

La opción `-IncludePostgreSQL` (también incluida en `-All`) usa el identificador genérico `PostgreSQL.PostgreSQL` de winget. Consulta las versiones disponibles antes de elegir:

```powershell
winget show --id PostgreSQL.PostgreSQL --exact --versions
```

Instala explícitamente una versión 17.x si está disponible en el catálogo. Si no aparece, utiliza el instalador de PostgreSQL 17. El identificador genérico por sí solo no fija la versión.

## 4. Reiniciar la terminal y comprobar
Cierra PowerShell, abre una nueva ventana y ejecuta:

```powershell
.\scripts\Test-DevEnvironment.ps1
dotnet --list-sdks
node --version
npm --version
git --version
psql --version
```

Confirma que `dotnet --list-sdks` muestra una versión `10.0.x` y que `psql --version` identifica un cliente 17.x. Si `psql` no se reconoce, revisa la carpeta `bin` de la instalación y el PATH.

`psql --version` comprueba el cliente. Para verificar el servidor local de evaluación antes de aprovisionar, consulta su versión con una conexión al destino previsto:

```powershell
psql -X -W -h 127.0.0.1 -p 5432 -U postgres -d postgres -c "SHOW server_version;"
```

El servidor también debe devolver una versión 17.x. Los lanzadores nativos de pruebas buscan los binarios en `C:\Program Files\PostgreSQL\17\bin`. Una vez verificadas las herramientas, sigue el [README principal](../README.md) para restaurar dependencias y preparar el prototipo.

## 5. Extensiones de VS Code
Si usas VS Code, puedes instalar las extensiones de C# y TypeScript que necesites para editar el proyecto.

## 6. EF Core CLI
Las migraciones del recorrido local se aplican con `TFG.Migrator`, según el README principal. Para tareas de diseño que requieran `dotnet-ef`, el manifiesto `dotnet-tools.json` fija la versión de la herramienta.

## Seguridad y límites
- Los scripts no desactivan antivirus, UAC, firewall ni políticas de ejecución.
- No ejecutan `Set-ExecutionPolicy`.
- No se autoelevan.
- `winget` y los instaladores pueden cambiar su catálogo; revisa cualquier aviso.
- No se crean bases de datos ni usuarios de aplicación, ni se generan credenciales.
- Ejecuta scripts solo después de revisarlos y con permisos adecuados.
