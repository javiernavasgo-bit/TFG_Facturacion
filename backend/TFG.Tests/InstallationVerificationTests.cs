using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

[assembly: HostingStartup(typeof(TFG.Tests.InstallationHostingStartup))]

namespace TFG.Tests;

[Collection("Installation verification environment")]
public sealed class InstallationVerificationTests
{
    private const string Verification = "InstallationVerification";
    private const string Database = "Host=127.0.0.1;Port=50890;Database=tfg_facturacion;Username=tfg_runtime";
    private const string HttpsUrl = "https://127.0.0.1:50891";

    [Theory]
    [InlineData(Verification, false)]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    [InlineData("Production", true)]
    public void HostingStartupOnlyRunsInTheUsualEnvironments(string environment, bool runs)
    {
        var builder = Program.CreateApplicationBuilder(["--environment", environment,
            $"--applicationName={typeof(InstallationHostingStartup).Assembly.GetName().Name}"]);

        Assert.Equal(environment, builder.Environment.EnvironmentName);
        Assert.Equal(runs, builder.Services.Any(service => service.ServiceType == typeof(HostingStartupMarker)));
        if (!runs)
            Assert.Equal("true", builder.WebHost.GetSetting(WebHostDefaults.PreventHostingStartupKey));
    }

    [Theory]
    [InlineData("--preventHostingStartup=false")]
    [InlineData("/preventHostingStartup=0")]
    [InlineData("--preventHostingStartup=invalid")]
    public void RejectsContradictoryHostingStartupArguments(string argument)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Program.CreateApplicationBuilder(["--environment", Verification, argument]));

        Assert.Contains("preventHostingStartup", error.Message);
    }

    [Theory]
    [InlineData("HOSTINGSTARTUPASSEMBLIES", "hostingStartupAssemblies")]
    [InlineData("PREVENTHOSTINGSTARTUP", "preventHostingStartup")]
    [InlineData("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", "hostingStartupAssemblies")]
    [InlineData("DOTNET_HOSTINGSTARTUPASSEMBLIES", "hostingStartupAssemblies")]
    [InlineData("ASPNETCORE_PREVENTHOSTINGSTARTUP", "preventHostingStartup")]
    [InlineData("DOTNET_PREVENTHOSTINGSTARTUP", "preventHostingStartup")]
    public void RejectsInheritedHostingStartupConfiguration(string variable, string setting)
    {
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            var value = setting == "preventHostingStartup"
                ? "false"
                : typeof(InstallationHostingStartup).Assembly.GetName().Name;
            Environment.SetEnvironmentVariable(variable, value);
            var error = Assert.Throws<InvalidOperationException>(() =>
                Program.CreateApplicationBuilder(["--environment", Verification]));
            Assert.Contains(setting, error.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Fact]
    public async Task UsesThePrivateKeyRepositoryWithoutStartingTheHost()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var run = new PrivateRun();
        var builder = CreateBuilder(Verification);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=FacturaFlow Installation Test", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var source = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        const string password = "test-pfx-only";
        var pfx = Path.Combine(run.Root, "test.pfx");
        File.WriteAllBytes(pfx, source.Export(X509ContentType.Pfx, password));
        builder.Configuration["Kestrel:Certificates:Default:Path"] = pfx;
        builder.Configuration["Kestrel:Certificates:Default:Password"] = password;

        Program.ConfigureInstallationVerification(builder, run.Keys, Database, run.BasePath);
        await using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        var repository = Assert.IsType<FileSystemXmlRepository>(options.XmlRepository);
        Assert.Equal(run.Keys, repository.Directory.FullName);

        var keys = services.GetRequiredService<IKeyManager>();
        keys.CreateNewKey(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.Single(Directory.GetFiles(run.Keys, "key-*.xml"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative\\keys")]
    public void RejectsAnAbsentOrRelativeKeyDirectory(string? path)
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.Throws<InvalidOperationException>(() =>
            Program.ConfigureInstallationVerification(CreateBuilder(Verification), path, Database));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData("Production")]
    public async Task NormalEnvironmentsKeepTheirDefaultRepositoryAndRejectTheTemporaryOption(string environment)
    {
        var builder = CreateBuilder(environment);
        Assert.Throws<InvalidOperationException>(() =>
            Program.ConfigureInstallationVerification(builder, "", Database));
        Program.ConfigureInstallationVerification(builder, null, Database);

        // Se inspeccionan las opciones. El servicio que precarga el anillo no se inicia.
        await using var app = builder.Build();
        Assert.Null(app.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("outside")]
    [InlineData("traversal")]
    [InlineData("marker")]
    [InlineData("nonempty")]
    [InlineData("acl")]
    public void RejectsUnverifiedLocations(string invalid)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var run = new PrivateRun();
        var path = run.Keys;
        var basePath = run.BasePath;
        switch (invalid)
        {
            case "missing":
                Directory.Delete(path);
                break;
            case "outside":
                basePath = run.Root;
                break;
            case "traversal":
                path = Path.Combine(path, "..", "keys");
                break;
            case "marker":
                File.WriteAllText(Path.Combine(run.Root, "execution-id"), "otro-id");
                break;
            case "nonempty":
                File.WriteAllText(Path.Combine(path, "unexpected.xml"), "");
                break;
            case "acl":
                var directory = new DirectoryInfo(path);
                var acl = directory.GetAccessControl();
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                directory.SetAccessControl(acl);
                break;
        }

        var error = Assert.Throws<InvalidOperationException>(() =>
            Program.ConfigureInstallationVerification(CreateBuilder(Verification), path, Database, basePath));
        Assert.DoesNotContain("certificado", error.Message);
    }

    [Fact]
    public void RejectsAJunctionEvenWhenItsTargetIsPrivate()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var run = new PrivateRun();
        var target = Path.Combine(run.Root, "other");
        Directory.Move(run.Keys, target);
        using var command = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/d /c mklink /J \"{run.Keys}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        Assert.True(command.WaitForExit(10000));
        Assert.Equal(0, command.ExitCode);
        try
        {
            var path = run.Keys;
            var basePath = run.BasePath;
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
            var error = Assert.Throws<InvalidOperationException>(() =>
                Program.ConfigureInstallationVerification(CreateBuilder(Verification), path, Database, basePath));
            Assert.Contains("punto de reanálisis", error.Message);
        }
        finally
        {
            Directory.Delete(run.Keys);
        }
    }

    [Theory]
    [InlineData("Host", "localhost")]
    [InlineData("Port", "5432")]
    [InlineData("Port", "55432")]
    [InlineData("Port", "65536")]
    [InlineData("Database", "tfg_facturacion_demo")]
    [InlineData("Username", "postgres")]
    public void RejectsOtherDatabaseTargets(string key, string value)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var connection = new NpgsqlConnectionStringBuilder(Database) { [key] = value };
        var error = Assert.Throws<InvalidOperationException>(() =>
            Program.ConfigureInstallationVerification(CreateBuilder(Verification), "unused", connection.ConnectionString));
        Assert.Contains("destino PostgreSQL temporal", error.Message);
    }

    [Theory]
    [InlineData("urls", "https://0.0.0.0:50891")]
    [InlineData("urls", "http://127.0.0.1:50891")]
    [InlineData("urls", "https://127.0.0.1:65536")]
    [InlineData("urls", "https://127.0.0.1:50891;http://*:8080")]
    [InlineData("Kestrel:Endpoints:Extra:Url", "http://*:8080")]
    [InlineData("HTTP_PORTS", "8080")]
    [InlineData("HTTPS_PORTS", "8443")]
    public void RejectsOtherListeningConfiguration(string key, string value)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var builder = CreateBuilder(Verification);
        builder.Configuration[key] = value;
        var error = Assert.Throws<InvalidOperationException>(() =>
            Program.ConfigureInstallationVerification(builder, "unused", Database));
        Assert.Contains("único listener HTTPS", error.Message);
    }

    private static WebApplicationBuilder CreateBuilder(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(InstallationVerificationTests).Assembly.GetName().Name,
            EnvironmentName = environment
        });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["urls"] = HttpsUrl });
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection();
        return builder;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private sealed class PrivateRun : IDisposable
    {
        private readonly DirectoryInfo _temporaryBase = Directory.CreateTempSubdirectory("tfg-installation-test-");

        public PrivateRun()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User!;
            var acl = new DirectorySecurity();
            acl.SetOwner(user);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));

            var runId = "tfg-install-" + Guid.NewGuid().ToString("N");
            Root = Path.Combine(BasePath, runId);
            new DirectoryInfo(Root).Create(acl);
            Keys = Path.Combine(Root, "keys");
            Directory.CreateDirectory(Keys);
            File.WriteAllText(Path.Combine(Root, "execution-id"), runId);
        }

        public string BasePath => _temporaryBase.FullName;
        public string Root { get; }
        public string Keys { get; }

        public void Dispose() => _temporaryBase.Delete(recursive: true);
    }
}

[CollectionDefinition("Installation verification environment", DisableParallelization = true)]
public sealed class InstallationVerificationEnvironmentCollection
{
}

public sealed class InstallationHostingStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddSingleton<HostingStartupMarker>());
}

public sealed class HostingStartupMarker
{
}
