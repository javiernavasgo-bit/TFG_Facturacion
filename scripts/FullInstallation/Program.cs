using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;

try
{
    switch (args)
    {
        case ["certificate", var path]:
            CreateCertificate(path);
            break;
        case ["verify", var port, var pin]:
            await VerifyAsync(int.Parse(port, CultureInfo.InvariantCulture), pin);
            break;
        case ["api", var dotnet, var dll, var pidFile]:
            return await NativeConsole.RunAsync(dotnet, dll, pidFile);
        case ["console-check"]:
            return await NativeConsole.RunAsync(string.Empty, string.Empty, string.Empty, consoleOnly: true);
        case ["tls-key-check", var metadataPath]:
            var probe = TlsKeyProbe.Check(metadataPath);
            Console.WriteLine($"TLS-KEY|{probe.State}|{probe.Family}|{probe.Code.ToString(CultureInfo.InvariantCulture)}");
            return 0;
        default:
            return 2;
    }

    return 0;
}
catch (VerificationFailure error)
{
    Console.WriteLine(error.Message);
    return 1;
}
catch
{
    Console.WriteLine("Falló una operación del cliente o del supervisor. Se omiten los detalles del entorno.");
    return 1;
}

static string RequiredPassword(string variable)
{
    var password = Environment.GetEnvironmentVariable(variable);
    Environment.SetEnvironmentVariable(variable, null);
    return password is { Length: > 0 } ? password : throw new InvalidOperationException();
}

static void CreateCertificate(string path)
{
    using var rsa = RSA.Create(2048);
    var request = new CertificateRequest("CN=FacturaFlow Installation Verification", rsa, HashAlgorithmName.SHA256,
        RSASignaturePadding.Pkcs1);
    var san = new SubjectAlternativeNameBuilder();
    san.AddIpAddress(IPAddress.Loopback);
    request.CertificateExtensions.Add(san.Build());
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
    var now = DateTimeOffset.UtcNow;
    using var certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddHours(1));
    var bytes = certificate.Export(X509ContentType.Pfx, RequiredPassword("TFG_INSTALLATION_PFX_PASSWORD"));
    try
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
    }
    finally
    {
        CryptographicOperations.ZeroMemory(bytes);
    }

    Console.WriteLine(certificate.GetCertHashString(HashAlgorithmName.SHA256));
}

static async Task VerifyAsync(int port, string pin)
{
    var expected = Convert.FromHexString(pin);
    if (expected.Length != 32 || port is < 1 or > 65535 or 5432 or 55432)
        throw new InvalidOperationException();

    // El lanzador lee UTF-8; usar un escritor propio evita cambiar la pagina de codigos de Windows.
    await using var evidenceOutput = new StreamWriter(Console.OpenStandardOutput(),
        new System.Text.UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };

    var origin = new Uri($"https://127.0.0.1:{port}");
    using var handler = new HttpClientHandler
    {
        CookieContainer = new CookieContainer(),
        AllowAutoRedirect = false,
        UseProxy = false,
        ServerCertificateCustomValidationCallback = (message, certificate, _, errors) =>
            message.RequestUri?.GetLeftPart(UriPartial.Authority) == origin.GetLeftPart(UriPartial.Authority) &&
            certificate is not null &&
            (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
            certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>()
                .Any(extension => extension.EnumerateIPAddresses().Contains(IPAddress.Loopback)) &&
            DateTime.UtcNow >= certificate.NotBefore.ToUniversalTime() &&
            DateTime.UtcNow <= certificate.NotAfter.ToUniversalTime() &&
            CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), expected)
    };
    using var client = new HttpClient(handler) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(15) };

    async Task<JsonElement> SendAsync(string step, HttpMethod method, string route, HttpStatusCode status,
        object? body = null, string? token = null, string? property = null)
    {
        using var request = new HttpRequestMessage(method, route);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        if (token is not null)
            request.Headers.Add("X-CSRF-TOKEN", token);
        using var response = await client.SendAsync(request);
        if (response.StatusCode != status)
            throw new VerificationFailure($"{step}: HTTP {(int)response.StatusCode}, esperado {(int)status}.");
        await evidenceOutput.WriteLineAsync($"{step}: HTTP {(int)status}.");
        if (property is null)
            return default;
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return document.RootElement.GetProperty(property).Clone();
    }

    async Task<string> TokenAsync()
    {
        var value = await SendAsync("Antifalsificación", HttpMethod.Get, "/api/account/antiforgery", HttpStatusCode.OK,
            property: "requestToken");
        return value.GetString() is { Length: > 0 } token ? token : throw new InvalidOperationException();
    }

    var email = $"tutor-{Guid.NewGuid():N}@example.test";
    var password = "Aa1!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    var register = new { email, password, businessName = "Empresa ficticia", taxId = "B12345678",
        fiscalAddress = "Calle de pruebas 1", postalCode = "28001", city = "Madrid", countryCode = "ES" };

    await SendAsync("HTTPS y acceso anónimo", HttpMethod.Get, "/api/account/me", HttpStatusCode.Unauthorized);
    var anonymousToken = await TokenAsync();
    await SendAsync("Registro sin token", HttpMethod.Post, "/api/account/register", HttpStatusCode.BadRequest, register);
    var user = await SendAsync("Registro", HttpMethod.Post, "/api/account/register", HttpStatusCode.Created,
        register, anonymousToken, "id");

    var current = await SendAsync("Sesión tras el registro", HttpMethod.Get, "/api/account/me", HttpStatusCode.OK, property: "id");
    if (user.GetGuid() == Guid.Empty || user.GetGuid() != current.GetGuid())
        throw new VerificationFailure("La identidad de la sesión no coincide con la cuenta creada.");
    await SendAsync("Estado de la API", HttpMethod.Get, "/api/status", HttpStatusCode.OK);
    await SendAsync("Estado de PostgreSQL", HttpMethod.Get, "/api/status/database", HttpStatusCode.OK);
    var token = await TokenAsync();
    var code = "TEMP-001";
    var customer = await SendAsync("Alta de cliente", HttpMethod.Post, "/api/customers", HttpStatusCode.Created,
        new { code, name = "Cliente ficticio", taxId = "X1234567L", countryCode = "ES" }, token, "id");
    var customerId = customer.GetGuid();
    if (customerId == Guid.Empty)
        throw new VerificationFailure("El alta de cliente no devolvió una identidad válida.");
    var saved = await SendAsync("Lectura del cliente", HttpMethod.Get, $"/api/customers/{customerId:D}",
        HttpStatusCode.OK, property: "code");
    if (saved.GetString() != code)
        throw new VerificationFailure("La consulta devolvió un cliente distinto del creado.");
    await SendAsync("Cierre de sesión", HttpMethod.Post, "/api/account/logout", HttpStatusCode.NoContent, token: token);
    await SendAsync("Cliente tras el cierre de sesión", HttpMethod.Get, $"/api/customers/{customerId:D}", HttpStatusCode.Unauthorized);
    var loginToken = await TokenAsync();
    await SendAsync("Nuevo inicio de sesión", HttpMethod.Post, "/api/account/login", HttpStatusCode.NoContent,
        new { userName = email, password }, loginToken);
    await SendAsync("Acceso protegido tras el nuevo inicio de sesión", HttpMethod.Get, $"/api/customers/{customerId:D}",
        HttpStatusCode.OK);
    await evidenceOutput.FlushAsync();
}

sealed class VerificationFailure(string message) : Exception(message);

static class TlsKeyProbe
{
    internal sealed record Metadata(int Version, string Status, string RunId, int ApiPid, string ApiStartUtc,
        string Sid, string CertificateSha256, string Family, string? Provider, string? Container,
        uint ProviderType, uint KeySpec, bool Machine, int NativeError);
    internal readonly record struct Result(string State, string Family, int Code);

    public static Result Check(string path)
    {
        var family = "NONE";
        try
        {
            if (!OperatingSystem.IsWindows()) return new("INCONCLUSIVE", family, 0);
            // Solo metadatos de la raiz privada de una prueba; nunca volver a importar el PFX.
            path = Path.GetFullPath(path);
            var root = Path.GetDirectoryName(path)!;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (Path.GetFileName(path) != "tls-key-metadata.json" ||
                !string.Equals(Path.GetDirectoryName(root), Path.TrimEndingDirectorySeparator(local), StringComparison.OrdinalIgnoreCase))
                return new("INCONCLUSIVE", family, 0);
            for (var current = path; current is not null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return new("INCONCLUSIVE", family, 0);
            if (new FileInfo(path).Length > 65536) return new("INCONCLUSIVE", family, 0);
            var metadata = JsonSerializer.Deserialize<Metadata>(File.ReadAllText(path));
            using var identity = WindowsIdentity.GetCurrent();
            if (metadata is null || metadata.Version != 1 || metadata.Machine ||
                metadata.Sid != identity.User?.Value || metadata.RunId != Path.GetFileName(root) ||
                !System.Text.RegularExpressions.Regex.IsMatch(metadata.RunId, @"\Atfg-install-[0-9a-fA-F]{32}\z") ||
                File.ReadAllText(Path.Combine(root, "execution-id")) != metadata.RunId ||
                metadata.ApiPid <= 0 || !DateTimeOffset.TryParse(metadata.ApiStartUtc, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                !System.Text.RegularExpressions.Regex.IsMatch(metadata.CertificateSha256, @"\A[0-9A-F]{64}\z"))
                return new("INCONCLUSIVE", family, 0);
            if (metadata.Status == "Unidentifiable") return new("UNIDENTIFIABLE", family, metadata.NativeError);
            family = metadata.Family;
            if (metadata.Status != "Identified" || family is not ("CNG" or "CAPI") ||
                (metadata.ProviderType == 0) != (family == "CNG") ||
                (family == "CNG" ? metadata.KeySpec > 2 : metadata.ProviderType > 999 || metadata.KeySpec is not (1 or 2)) ||
                string.IsNullOrWhiteSpace(metadata.Provider) || string.IsNullOrWhiteSpace(metadata.Container) ||
                metadata.Provider.Length > 4096 || metadata.Container.Length > 4096 ||
                metadata.Provider.Any(char.IsControl) || metadata.Container.Any(char.IsControl))
                return new("INCONCLUSIVE", "NONE", 0);
            return family == "CNG" ? OpenCng(metadata) : OpenCapi(metadata);
        }
        catch (Exception error) { return new("INCONCLUSIVE", family is "CNG" or "CAPI" ? family : "NONE", error.HResult); }
    }

    private static Result OpenCng(Metadata metadata)
    {
        IntPtr provider = IntPtr.Zero, key = IntPtr.Zero;
        try
        {
            var status = NCryptOpenStorageProvider(out provider, metadata.Provider!, 0);
            if (status != 0) return new("INCONCLUSIVE", "CNG", status);
            status = NCryptOpenKey(provider, out key, metadata.Container!, metadata.KeySpec, 0x40); // NCRYPT_SILENT_FLAG
            if (status == 0) return new("PRESENT", "CNG", 0);
            // Limitar la interpretacion de ausencia al proveedor software de Microsoft.
            if (status == unchecked((int)0x80090016) && metadata.Provider == "Microsoft Software Key Storage Provider")
                return new("ABSENT", "CNG", status);
            return new("INCONCLUSIVE", "CNG", status);
        }
        finally
        {
            if (key != IntPtr.Zero) NCryptFreeObject(key);
            if (provider != IntPtr.Zero) NCryptFreeObject(provider);
        }
    }

    private static Result OpenCapi(Metadata metadata)
    {
        IntPtr provider = IntPtr.Zero;
        try
        {
            if (CryptAcquireContext(out provider, metadata.Container!, metadata.Provider!, metadata.ProviderType, 0x40)) // CRYPT_SILENT
                return new("PRESENT", "CAPI", 0);
            // NTE_BAD_KEYSET en CAPI tambien puede significar acceso denegado.
            return new("INCONCLUSIVE", "CAPI", Marshal.GetLastPInvokeError());
        }
        finally { if (provider != IntPtr.Zero) CryptReleaseContext(provider, 0); }
    }

    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NCryptOpenStorageProvider(out IntPtr provider, string name, uint flags);
    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NCryptOpenKey(IntPtr provider, out IntPtr key, string name, uint keySpec, uint flags);
    [DllImport("ncrypt.dll")]
    private static extern int NCryptFreeObject(IntPtr handle);
    [DllImport("advapi32.dll", EntryPoint = "CryptAcquireContextW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptAcquireContext(out IntPtr provider, string container, string name, uint type, uint flags);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptReleaseContext(IntPtr provider, uint flags);
}

static partial class NativeConsole
{
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllocConsole();

    [LibraryImport("kernel32")]
    private static partial nint GetConsoleWindow();

    [LibraryImport("user32")]
    private static partial int ShowWindow(nint window, int command);

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint controlEvent, uint processGroup);

    public static async Task<int> RunAsync(string dotnet, string dll, string pidFile, bool consoleOnly = false)
    {
        StreamWriter? diagnostics = null;
        try
        {
            // Conservar la tuberia original: AllocConsole puede sustituir los handles estandar.
            diagnostics = new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        }
        catch { /* El diagnostico no cambia el resultado de la prueba. */ }
        var stage = "OPEN_INPUT";
        var exitCode = 1;
        void Report(string operation, int value)
        {
            try { diagnostics?.WriteLine($"TFG-SUPERVISOR|{stage}|{operation}|{value.ToString(CultureInfo.InvariantCulture)}"); }
            catch { /* Una tuberia cerrada no altera la supervision. */ }
        }
        void Enter(string next) { stage = next; Report("ENTER", 0); }
        try
        {
        Enter("OPEN_INPUT");
        // Conserva la tubería original antes de crear la consola privada del supervisor.
        using var commands = new StreamReader(Console.OpenStandardInput());
        // Desvincular solo este proceso evita reutilizar la consola del lanzador al enviar Ctrl+C.
        // FreeConsole tambien tiene exito si no habia una consola asociada.
        Enter("FREE_CONSOLE");
        var detached = FreeConsole();
        var detachmentError = detached ? 0 : Marshal.GetLastPInvokeError();
        Report("RESULT", detached ? 1 : 0);
        Report("WIN32", detachmentError);
        if (!detached)
            return 1;
        Enter("ALLOC_CONSOLE");
        var allocated = AllocConsole();
        var allocationError = allocated ? 0 : Marshal.GetLastPInvokeError();
        Report("RESULT", allocated ? 1 : 0);
        Report("WIN32", allocationError);
        if (!allocated)
            return 1;
        Enter("HIDE_CONSOLE");
        ShowWindow(GetConsoleWindow(), 0);
        if (consoleOnly)
        {
            // La comprobacion aislada no arranca hijos ni necesita archivos o credenciales.
            exitCode = 0;
            return exitCode;
        }

        Enter("START_API");
        var start = new ProcessStartInfo(dotnet)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(dll);
        Process apiProcess;
        try
        {
            apiProcess = Process.Start(start) ?? throw new InvalidOperationException();
        }
        finally
        {
            // La API ya recibió su entorno. El supervisor no necesita conservar sus contraseñas.
            foreach (var name in start.Environment.Keys.Where(name => name.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(name);
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string name && name.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase))
                    Environment.SetEnvironmentVariable(name, null);
            }
        }
        using var api = apiProcess;
        Enter("WAIT_API");
        var exited = api.WaitForExitAsync();
        var output = Task.WhenAll(api.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
            api.StandardError.BaseStream.CopyToAsync(Stream.Null));
        try
        {
            Enter("WRITE_PID");
            await File.WriteAllTextAsync(pidFile, api.Id.ToString(CultureInfo.InvariantCulture));
            Enter("WAIT_COMMAND");
            var command = commands.ReadLineAsync();
            if (await Task.WhenAny(command, exited) == command && !api.HasExited)
            {
                // La API ya heredó la configuración de señales. Solo el supervisor ignora su propio Ctrl+C.
                Enter("SIGNAL_STOP");
                if (!SetConsoleCtrlHandler(0, true) || !GenerateConsoleCtrlEvent(0, 0))
                    return 1;
                Enter("WAIT_EXIT");
                await exited.WaitAsync(TimeSpan.FromSeconds(20));
            }
            Enter("DRAIN_OUTPUT");
            await output.WaitAsync(TimeSpan.FromSeconds(2));
            exitCode = api.ExitCode;
            Report("API_EXIT", exitCode);
            return exitCode;
        }
        catch (Exception error)
        {
            // El lanzador verificará los procesos restantes antes de decidir cómo limpiar.
            Report("ERROR_HRESULT", error.HResult);
            return 1;
        }
        }
        catch (Exception error)
        {
            Report("ERROR_HRESULT", error.HResult);
            throw;
        }
        finally
        {
            Report("EXIT", exitCode);
            try { diagnostics?.Dispose(); }
            catch { /* No cambiar el codigo de salida por un fallo al cerrar el diagnostico. */ }
        }
    }
}
