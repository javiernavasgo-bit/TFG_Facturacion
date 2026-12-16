using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TFG.Api.Subscriptions;
using System.Net;
using System.ComponentModel.DataAnnotations;
using TFG.Domain.Entities;
using TFG.Infrastructure.Identity;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/account")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AccountController : ControllerBase
{
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IAntiforgery _antiforgery;
    private readonly ApplicationDbContext _dbContext;
    private readonly IRlsContextInitializer _rlsContext;
    private readonly IWebHostEnvironment _environment;
    private readonly IOptions<BillingPlanCatalogOptions> _catalog;
    private readonly TimeProvider _clock;

    public AccountController(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        IAntiforgery antiforgery,
        ApplicationDbContext dbContext,
        IRlsContextInitializer rlsContext,
        IWebHostEnvironment environment,
        IOptions<BillingPlanCatalogOptions> catalog,
        TimeProvider clock)
    {
        _signInManager = signInManager;
        _userManager = userManager;
        _antiforgery = antiforgery;
        _dbContext = dbContext;
        _rlsContext = rlsContext;
        _environment = environment;
        _catalog = catalog;
        _clock = clock;
    }

    [AllowAnonymous]
    [HttpGet("antiforgery")]
    public IActionResult GetAntiforgeryToken()
    {
        var tokens = _antiforgery.GetAndStoreTokens(HttpContext);
        Response.Headers.CacheControl = "no-store";

        return Ok(new AntiforgeryTokenResponse(tokens.RequestToken!));
    }

    [AllowAnonymous]
    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(HttpContext.RequestAborted);

        var user = new ApplicationUser
        {
            UserName = request.Email,
            Email = request.Email,
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };

        var createUserResult = await _userManager.CreateAsync(user, request.Password);
        if (!createUserResult.Succeeded)
        {
            return BadRequest(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                ["account"] = ["No se pudo crear la cuenta con los datos indicados."]
            }));
        }

        var organization = new Organization
        {
            Id = Guid.NewGuid(),
            BusinessName = request.BusinessName,
            TaxId = request.TaxId,
            FiscalAddress = request.FiscalAddress,
            PostalCode = request.PostalCode,
            City = request.City,
            Province = request.Province,
            CountryCode = request.CountryCode,
            Email = request.OrganizationEmail,
            Phone = request.Phone,
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };

        await _rlsContext.SetOrganizationIdAsync(
            organization.Id,
            HttpContext.RequestAborted);

        var membership = new OrganizationMembership
        {
            Id = Guid.NewGuid(),
            OrganizationId = organization.Id,
            UserId = user.Id,
            Role = "Admin",
            CreatedAt = DateTime.UtcNow,
            IsActive = true,
            Organization = organization
        };

        _dbContext.Organizations.Add(organization);
        _dbContext.OrganizationMemberships.Add(membership);
        var basic = _catalog.Value.Find(BillingPlanCatalogOptions.BasicCode)
            ?? throw new InvalidOperationException("El catálogo no contiene el plan BASIC.");
        SubscriptionQuota.StartPlan(_dbContext, organization.Id, user.Id, basic, _clock.GetUtcNow(), fullInitialQuota: true);
        await _dbContext.SaveChangesAsync(HttpContext.RequestAborted);
        await transaction.CommitAsync(HttpContext.RequestAborted);

        await _signInManager.SignInAsync(user, isPersistent: false);

        return CreatedAtAction(
            nameof(GetCurrentUser),
            new CurrentUserResponse(user.Id, user.UserName!, user.Email));
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var user = await _userManager.FindByNameAsync(request.UserName);
        if (user is null || !user.IsActive)
        {
            return Unauthorized();
        }

        var passwordCheck = await _signInManager.CheckPasswordSignInAsync(
            user,
            request.Password,
            lockoutOnFailure: true);
        if (!passwordCheck.Succeeded)
        {
            return Unauthorized();
        }

        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(HttpContext.RequestAborted);
        await _rlsContext.SetUserIdAsync(user.Id, HttpContext.RequestAborted);
        var membership = await _dbContext.OrganizationMemberships
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.UserId == user.Id && x.IsActive,
                HttpContext.RequestAborted);

        if (membership is null)
        {
            return Unauthorized();
        }

        await _rlsContext.SetOrganizationIdAsync(
            membership.OrganizationId,
            HttpContext.RequestAborted);
        await transaction.CommitAsync(HttpContext.RequestAborted);
        await _signInManager.SignInAsync(user, isPersistent: false);

        return NoContent();
    }

    [AllowAnonymous]
    [HttpPost("password-recovery")]
    public async Task<IActionResult> RequestPasswordRecovery(
        PasswordRecoveryRequest request)
    {
        if (!IsLocalDevelopmentRequest())
        {
            return NotFound();
        }

        const string genericMessage =
            "Si la cuenta existe, se ha preparado la recuperación para esta demostración local.";
        var response = new PasswordRecoveryResponse(genericMessage, null);
        var user = await _userManager.FindByEmailAsync(request.Email);

        if (user is null || !user.IsActive)
        {
            return Ok(response);
        }

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        return Ok(response with { DevelopmentResetToken = token });
    }

    [AllowAnonymous]
    [HttpPost("password-recovery/confirm")]
    public async Task<IActionResult> ConfirmPasswordRecovery(
        ConfirmPasswordRecoveryRequest request)
    {
        if (!IsLocalDevelopmentRequest())
        {
            return NotFound();
        }

        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user is null || !user.IsActive)
        {
            return BadRequest(new { error = "El enlace de recuperación no es válido." });
        }

        var result = await _userManager.ResetPasswordAsync(
            user,
            request.Token,
            request.NewPassword);

        if (!result.Succeeded)
        {
            return BadRequest(new { error = "El enlace de recuperación no es válido." });
        }

        return NoContent();
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return NoContent();
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetCurrentUser()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null || !user.IsActive)
        {
            return Unauthorized();
        }

        return Ok(new CurrentUserResponse(user.Id, user.UserName!, user.Email));
    }

    private bool IsLocalDevelopmentRequest()
    {
        var remoteAddress = HttpContext.Connection.RemoteIpAddress;
        var hasForwardedAddress = HttpContext.Request.Headers.ContainsKey("Forwarded")
            || HttpContext.Request.Headers.ContainsKey("X-Forwarded-For")
            || HttpContext.Request.Headers.ContainsKey("X-Real-IP");

        // No confiamos en las cabeceras de reenvío porque la API no tiene
        // configurada una lista de proxies de confianza. Este endpoint de desarrollo
        // no debe obtener la dirección IP de datos que el cliente pueda manipular.
        return _environment.IsDevelopment()
            && remoteAddress is not null
            && IPAddress.IsLoopback(remoteAddress)
            && !hasForwardedAddress;
    }
}

public sealed record LoginRequest(string UserName, string Password);

public sealed record PasswordRecoveryRequest(
    [param: Required, EmailAddress, StringLength(256)] string Email);

public sealed record ConfirmPasswordRecoveryRequest(
    [param: Required, EmailAddress, StringLength(256)] string Email,
    [param: Required, MinLength(1)] string Token,
    [param: Required, MinLength(1)] string NewPassword);

public sealed record PasswordRecoveryResponse(
    string Message,
    string? DevelopmentResetToken);

public sealed record RegisterRequest(
    [param: Required, EmailAddress, StringLength(256)] string Email,
    [param: Required, MinLength(1)] string Password,
    [param: Required, StringLength(200)] string BusinessName,
    [param: Required, StringLength(20)] string TaxId,
    [param: Required, StringLength(250)] string FiscalAddress,
    [param: Required, StringLength(10)] string PostalCode,
    [param: Required, StringLength(100)] string City,
    [param: StringLength(100)] string? Province,
    [param: Required, StringLength(2, MinimumLength = 2)] string CountryCode,
    [param: EmailAddress, StringLength(150)] string? OrganizationEmail,
    [param: StringLength(30)] string? Phone);

public sealed record AntiforgeryTokenResponse(string RequestToken);

public sealed record CurrentUserResponse(Guid Id, string UserName, string? Email);
