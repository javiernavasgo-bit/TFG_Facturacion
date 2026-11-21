using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class StatusController : ControllerBase
{
    private readonly ApplicationDbContext _context;

    public StatusController(ApplicationDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new
        {
            status = "OK",
            message = "API de TFG Facturación operativa"
        });
    }

    [HttpGet("database")]
public async Task<IActionResult> GetDatabaseStatus(
    [FromServices] ILogger<StatusController> logger)
{
    try
    {
        await _context.Database.OpenConnectionAsync();

        await _context.Database.CloseConnectionAsync();

        return Ok(new
        {
            status = "OK",
            message = "Conexión con PostgreSQL establecida."
        });
    }
    catch (Exception ex)
    {
        logger.LogError(
            ex,
            "Error al conectar con PostgreSQL.");

        return StatusCode(503, new
        {
            status = "ERROR",
            message = "No se pudo conectar con PostgreSQL."
        });
    }
}
}