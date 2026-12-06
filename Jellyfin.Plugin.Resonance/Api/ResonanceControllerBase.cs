using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Maps service exceptions to HTTP status codes.</summary>
public sealed class ResonanceExceptionFilter : IExceptionFilter
{
    /// <inheritdoc />
    public void OnException(ExceptionContext context)
    {
        var (status, message) = context.Exception switch
        {
            KeyNotFoundException e => (StatusCodes.Status404NotFound, e.Message),
            UnauthorizedAccessException e => (StatusCodes.Status403Forbidden, e.Message),
            ArgumentException e => (StatusCodes.Status400BadRequest, e.Message),
            InvalidOperationException e => (StatusCodes.Status400BadRequest, e.Message),
            NotSupportedException e => (StatusCodes.Status400BadRequest, e.Message),
            FileNotFoundException e => (StatusCodes.Status503ServiceUnavailable, e.Message),
            HttpRequestException e => (StatusCodes.Status502BadGateway, "Upstream service error: " + e.Message),
            OperationCanceledException => (499, "Cancelled"),
            _ => (0, null),
        };
        if (status == 0)
        {
            var logger = context.HttpContext.RequestServices.GetService<ILogger<ResonanceExceptionFilter>>();
            logger?.LogError(context.Exception, "Unhandled error in {Path}", context.HttpContext.Request.Path);
            status = StatusCodes.Status500InternalServerError;
            message = context.Exception.Message;
        }

        context.Result = new JsonResult(new { error = message }, ResonanceControllerBase.JsonOptions) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}

/// <summary>Base class for Resonance API controllers.</summary>
[ApiController]
[Route("Resonance")]
[TypeFilter(typeof(ResonanceExceptionFilter))]
public abstract class ResonanceControllerBase : ControllerBase
{
    /// <summary>JSON options used for responses (camelCase, nulls omitted).</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Gets the user manager.</summary>
    protected IUserManager UserManager => HttpContext.RequestServices.GetRequiredService<IUserManager>();

    /// <summary>Gets the calling user's id.</summary>
    protected Guid CurrentUserId
    {
        get
        {
            var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return Guid.TryParse(claim, out var g) ? g : throw new UnauthorizedAccessException("Not signed in");
        }
    }

    /// <summary>Gets the calling user.</summary>
    protected User CurrentUser => UserManager.GetUserById(CurrentUserId) ?? throw new UnauthorizedAccessException("Unknown user");

    /// <summary>Gets a value indicating whether the caller is an administrator.</summary>
    protected bool IsAdmin => User.IsInRole("Administrator");

    /// <summary>Returns a camelCase JSON response.</summary>
    /// <param name="value">Value.</param>
    /// <returns>Result.</returns>
    protected JsonResult Json(object? value) => new(value, JsonOptions);
}
