using System.Globalization;
using System.Net;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TFG.Api.Authorization;
using TFG.Api.Configuration;
using TFG.Api.Diagnostics;
using TFG.Application.Authorization;
using TFG.Infrastructure.Identity;
using TFG.Application.Customers;
using TFG.Infrastructure.Customers;
using TFG.Application.Products;
using TFG.Infrastructure.Products;
using TFG.Application.BillingRules;
using TFG.Infrastructure.BillingRules;
using TFG.Application.BillingSeries;
using TFG.Infrastructure.BillingSeries;
using TFG.Infrastructure.Persistence;
using TFG.Api.Subscriptions;
using TFG.Api.Imports;

var builder = Program.CreateApplicationBuilder(args);

QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

// La configuración completa se valida antes de registrar EF Core y sin abrir una conexión.
var connectionString = DatabaseConnectionConfiguration.BuildConnectionString(builder.Configuration);
Program.ConfigureInstallationVerification(builder,
    Environment.GetEnvironmentVariable("TFG_INSTALLATION_TEST_KEY_DIRECTORY"), connectionString);

// Configuración de PostgreSQL.
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString));
builder.Services.AddOptions<BillingPlanCatalogOptions>()
    .BindConfiguration("BillingPlans")
    .Validate(catalog => catalog.IsValid(), "BillingPlans requiere un único BASIC de 50 facturas y planes válidos con códigos únicos.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);

// Configuración de Identity.
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole<Guid>>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "TFG.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "TFG.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
});

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    foreach (var permission in Enum.GetValues<OrganizationPermission>())
    {
        options.AddPolicy(OrganizationPermissionPolicyNames.For(permission), policy =>
            policy.RequireAuthenticatedUser()
                .Requirements.Add(new OrganizationPermissionRequirement(permission)));
    }
});

builder.Services.AddScoped<CurrentOrganizationAccess>();
builder.Services.AddScoped<ICurrentOrganizationAccess>(services =>
    services.GetRequiredService<CurrentOrganizationAccess>());
builder.Services.AddScoped<IAuthorizationHandler,
    OrganizationPermissionAuthorizationHandler>();
builder.Services.AddScoped<IRlsContextInitializer,
    PostgresRlsContextInitializer>();
builder.Services.AddScoped<IOrganizationUnitOfWorkRunner, OrganizationUnitOfWorkRunner>();
builder.Services.AddScoped<IOrganizationMembershipManagementReadService,
    OrganizationMembershipManagementReadService>();
builder.Services.AddScoped<ICustomerRepository, EfCustomerRepository>();
builder.Services.AddScoped<CustomerService>();
if (builder.Environment.IsDevelopment()
    && bool.TryParse(Environment.GetEnvironmentVariable("Diagnostics__CustomerResolution"), out var diagnoseCustomerResolution)
    && diagnoseCustomerResolution)
{
    builder.Services.AddScoped<CustomerResolutionProbe>();
}
builder.Services.AddScoped<IProductRepository, EfProductRepository>();
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<TFG.Application.Imports.InvoiceImportValidator>();
builder.Services.AddScoped<InvoiceImportOrchestrator>();
builder.Services.AddScoped<IInvoiceImportOrchestrator>(services =>
    services.GetRequiredService<InvoiceImportOrchestrator>());
builder.Services.AddScoped<IBillingRuleVersionRepository, EfBillingRuleVersionRepository>();
builder.Services.AddScoped<BillingRuleVersionService>();
builder.Services.AddScoped<IInvoiceSeriesRepository, EfInvoiceSeriesRepository>();
builder.Services.AddScoped<InvoiceSeriesService>();
builder.Services.AddSingleton<TFG.Api.Invoices.Pdf.IInvoicePdfGenerator,
    TFG.Api.Invoices.Pdf.InvoicePdfGenerator>();

// Servicios de la API.
builder.Services.AddControllersWithViews(options =>
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (!app.Environment.IsEnvironment("Testing"))
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseMiddleware<OrganizationRequestContextMiddleware>();
app.UseAuthorization();

app.MapControllers();

app.Run();

public partial class Program
{
    private const string InstallationEnvironment = "InstallationVerification";

    public static WebApplicationBuilder CreateApplicationBuilder(string[] args)
    {
        // El entorno se fija con estas fuentes antes de cargar la configuración de la aplicación.
        using var bootstrap = new ConfigurationManager();
        bootstrap.AddEnvironmentVariables("ASPNETCORE_");
        bootstrap.AddEnvironmentVariables("DOTNET_");
        bootstrap.AddCommandLine(args);

        if (!string.Equals(bootstrap[HostDefaults.EnvironmentKey], InstallationEnvironment, StringComparison.OrdinalIgnoreCase))
            return WebApplication.CreateBuilder(args);

        ValidateHostingStartup((IConfigurationRoot)bootstrap);

        // La opción de host debe llegar a CreateBuilder, que ejecuta IHostingStartup.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = InstallationEnvironment,
            Args = [$"--{WebHostDefaults.PreventHostingStartupKey}=true", .. args]
        });

        // Detecta contradicciones en las fuentes de aplicación que el argumento ya ha neutralizado.
        ValidateHostingStartup((IConfigurationRoot)builder.Configuration);
        return builder;
    }

    private static void ValidateHostingStartup(IConfigurationRoot configuration)
    {
        foreach (var provider in configuration.Providers)
        {
            if (provider.TryGet(WebHostDefaults.PreventHostingStartupKey, out var prevent) &&
                !string.Equals(prevent, "true", StringComparison.OrdinalIgnoreCase) && prevent != "1")
            {
                throw new InvalidOperationException("InstallationVerification requiere preventHostingStartup habilitado.");
            }

            if (provider.TryGet(WebHostDefaults.HostingStartupAssembliesKey, out var assemblies) &&
                !string.IsNullOrEmpty(assemblies))
            {
                throw new InvalidOperationException("InstallationVerification no admite hostingStartupAssemblies.");
            }
        }
    }

    public static void ConfigureInstallationVerification(
        WebApplicationBuilder builder, string? keyDirectory, string connectionString, string? localAppData = null)
    {
        if (!builder.Environment.IsEnvironment(InstallationEnvironment))
        {
            if (keyDirectory is not null)
                throw new InvalidOperationException("TFG_INSTALLATION_TEST_KEY_DIRECTORY requiere InstallationVerification.");
            return;
        }

        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("InstallationVerification requiere Windows para verificar el directorio privado.");
        if (string.IsNullOrWhiteSpace(keyDirectory))
            throw new InvalidOperationException("InstallationVerification requiere TFG_INSTALLATION_TEST_KEY_DIRECTORY.");

        var database = new NpgsqlConnectionStringBuilder(connectionString);
        if (database.Host != "127.0.0.1" || database.Port is < 1 or > 65535 or 5432 or 55432 ||
            database.Database != "tfg_facturacion" || database.Username != "tfg_runtime")
        {
            throw new InvalidOperationException("InstallationVerification requiere el destino PostgreSQL temporal de FacturaFlow.");
        }

        var configuration = builder.Configuration;
        var urls = configuration["urls"] ?? "";
        var endpoint = Regex.Match(urls, @"\Ahttps://127\.0\.0\.1:([0-9]{1,5})\z");
        if (!endpoint.Success ||
            !int.TryParse(endpoint.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535 ||
            configuration.GetSection("Kestrel:Endpoints").Exists() ||
            !string.IsNullOrEmpty(configuration["HTTP_PORTS"]) ||
            !string.IsNullOrEmpty(configuration["HTTPS_PORTS"]) ||
            !string.IsNullOrEmpty(builder.WebHost.GetSetting(WebHostDefaults.HostingStartupAssembliesKey)) ||
            builder.WebHost.GetSetting("UseIISIntegration") is not null)
        {
            throw new InvalidOperationException("InstallationVerification requiere un único listener HTTPS en 127.0.0.1.");
        }

        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var keys = ValidateLocalPath(keyDirectory);
        if (!Directory.Exists(keys))
            throw new InvalidOperationException("La ruta de claves debe ser un directorio.");
        var root = Path.GetDirectoryName(keys);
        var runId = Path.GetFileName(root);
        if (string.IsNullOrWhiteSpace(localAppData) || root is null || runId is null ||
            !Regex.IsMatch(runId, @"\Atfg-install-[0-9a-fA-F]{32}\z") ||
            !string.Equals(Path.GetDirectoryName(root), Path.TrimEndingDirectorySeparator(Path.GetFullPath(localAppData)),
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(keys), "keys", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("El directorio de claves debe estar bajo la raíz privada de esta ejecución.");
        }

        var marker = ValidateLocalPath(Path.Combine(root, "execution-id"));
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException("No se pudo verificar la identidad de Windows.");
        RequirePrivateAcl(new DirectoryInfo(root).GetAccessControl(), owner, requireProtected: true);
        RequirePrivateAcl(new DirectoryInfo(keys).GetAccessControl(), owner);
        var markerFile = new FileInfo(marker);
        RequirePrivateAcl(markerFile.GetAccessControl(), owner);
        if (markerFile.Length != runId.Length || !string.Equals(File.ReadAllText(marker), runId, StringComparison.Ordinal) ||
            Directory.EnumerateFileSystemEntries(keys).Any())
        {
            throw new InvalidOperationException("El marcador de ejecución no coincide o el directorio de claves no está vacío.");
        }

        var certificatePath = configuration["Kestrel:Certificates:Default:Path"];
        var certificatePassword = configuration["Kestrel:Certificates:Default:Password"];
        if (string.IsNullOrWhiteSpace(certificatePath) || string.IsNullOrEmpty(certificatePassword))
            throw new InvalidOperationException("InstallationVerification requiere el certificado HTTPS temporal.");

        var pfx = ValidateLocalPath(certificatePath);
        if (!string.Equals(Path.GetDirectoryName(pfx), root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El certificado HTTPS debe estar bajo la raíz privada de esta ejecución.");
        RequirePrivateAcl(new FileInfo(pfx).GetAccessControl(), owner);

        builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keys));
        builder.Services.AddSingleton(_ =>
        {
            // Schannel necesita una clave accesible desde fuera del proceso. El host libera la importación al detenerse.
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(pfx, certificatePassword,
                X509KeyStorageFlags.UserKeySet);
            if (certificate.HasPrivateKey)
            {
                TryWriteInstallationTlsMetadata(builder.Environment.EnvironmentName, certificate, root);
                return certificate;
            }

            certificate.Dispose();
            throw new InvalidOperationException("El certificado HTTPS temporal requiere una clave privada.");
        });
        builder.WebHost.PreferHostingUrls(false);
        builder.WebHost.UseKestrel(options =>
        {
            // La configuración heredada de Kestrel no puede añadir ni recargar listeners.
            options.ConfigurationLoader = null;
            var certificate = options.ApplicationServices.GetRequiredService<X509Certificate2>();
            options.Listen(IPAddress.Loopback, port, listener => listener.UseHttps(certificate));
        });
    }

    // El diagnostico es optativo para el arranque y nunca adquiere ni exporta la clave privada.
    internal static void TryWriteInstallationTlsMetadata(string environmentName, X509Certificate2 certificate, string root)
    {
        if (!string.Equals(environmentName, InstallationEnvironment, StringComparison.OrdinalIgnoreCase) || !OperatingSystem.IsWindows())
            return;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var owner = identity.User ?? throw new InvalidOperationException();
            root = ValidateLocalPath(root);
            RequirePrivateAcl(new DirectoryInfo(root).GetAccessControl(), owner, requireProtected: true);
            var runId = Path.GetFileName(root);
            if (!Regex.IsMatch(runId, @"\Atfg-install-[0-9a-fA-F]{32}\z") || File.ReadAllText(ValidateLocalPath(Path.Combine(root, "execution-id"))) != runId)
                return;
            string? provider = null, container = null;
            uint providerType = 0, keySpec = 0, flags = 0;
            var status = "Unidentifiable";
            var error = 0;
            uint size = 0;
            try
            {
                if (!TlsNative.CertGetCertificateContextProperty(certificate.Handle, TlsNative.KeyProviderInfoProperty, IntPtr.Zero, ref size))
                    error = Marshal.GetLastPInvokeError();
                else if (size is > 0 and <= 65536)
                {
                    var buffer = Marshal.AllocHGlobal(checked((int)size));
                    try
                    {
                        if (TlsNative.CertGetCertificateContextProperty(certificate.Handle, TlsNative.KeyProviderInfoProperty, buffer, ref size))
                        {
                            var info = Marshal.PtrToStructure<TlsNative.KeyProviderInfo>(buffer);
                            provider = Marshal.PtrToStringUni(info.Provider);
                            container = Marshal.PtrToStringUni(info.Container);
                            providerType = info.ProviderType;
                            keySpec = info.KeySpec;
                            flags = info.Flags;
                            if (!string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(container))
                                status = "Identified";
                        }
                        else error = Marshal.GetLastPInvokeError();
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
            }
            catch (Exception failure) { error = failure.HResult; }
            finally { GC.KeepAlive(certificate); }
            using var process = Process.GetCurrentProcess();
            var metadata = new
            {
                Version = 1, Status = status, RunId = runId, ApiPid = process.Id,
                ApiStartUtc = process.StartTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                Sid = owner.Value, CertificateSha256 = certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256),
                Family = status == "Identified" ? (providerType == 0 ? "CNG" : "CAPI") : "NONE",
                Provider = provider, Container = container, ProviderType = providerType, KeySpec = keySpec,
                Machine = (flags & 0x20) != 0, NativeError = error
            };
            // Hereda la ACL privada de la raiz. CreateNew impide sustituir un archivo preexistente.
            using var output = new FileStream(Path.Combine(root, "tls-key-metadata.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(output, metadata);
        }
        catch { /* Un fallo de diagnostico no impide HTTPS; el lanzador lo clasificara como no concluyente. */ }
    }

    private static class TlsNative
    {
        internal const uint KeyProviderInfoProperty = 2; // CERT_KEY_PROV_INFO_PROP_ID
        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyProviderInfo
        {
            public IntPtr Container;
            public IntPtr Provider;
            public uint ProviderType;
            public uint Flags;
            public uint ParameterCount;
            public IntPtr Parameters;
            public uint KeySpec;
        }

        [DllImport("crypt32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CertGetCertificateContextProperty(IntPtr context, uint property, IntPtr data, ref uint size);
    }

    [SupportedOSPlatform("windows")]
    private static string ValidateLocalPath(string value)
    {
        var path = value.Replace('/', '\\');
        if (!Path.IsPathFullyQualified(path) || !Regex.IsMatch(path, @"\A[A-Za-z]:\\") ||
            path[3..].Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') ||
                part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw new InvalidOperationException("La ruta de instalación debe ser local, absoluta y sin alias.");
        }

        var driveRoot = Path.GetPathRoot(path)!;
        if (new DriveInfo(driveRoot).DriveType != DriveType.Fixed)
            throw new InvalidOperationException("La ruta de instalación debe estar en una unidad local fija.");

        var component = driveRoot;
        foreach (var part in path[3..].Split('\\'))
        {
            component = Path.Combine(component, part);
            if ((!Directory.Exists(component) && !File.Exists(component)) ||
                (File.GetAttributes(component) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("La ruta de instalación no existe o contiene un punto de reanálisis.");
            }
        }

        return path;
    }

    [SupportedOSPlatform("windows")]
    private static void RequirePrivateAcl(FileSystemSecurity security, SecurityIdentifier owner, bool requireProtected = false)
    {
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToArray();
        if (!owner.Equals(security.GetOwner(typeof(SecurityIdentifier))) ||
            (requireProtected && !security.AreAccessRulesProtected) ||
            rules.Any(rule => !owner.Equals(rule.IdentityReference) || rule.AccessControlType != AccessControlType.Allow) ||
            !rules.Any(rule => (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl &&
                (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0))
        {
            throw new InvalidOperationException("La ruta de instalación no tiene una ACL privada del usuario actual.");
        }
    }
}
