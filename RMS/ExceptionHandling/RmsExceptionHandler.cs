using Microsoft.AspNetCore.Diagnostics;
using RMS.Libraries.Shared;
using RMS.Pages;

namespace RMS.ExceptionHandling;

/// <summary>
/// Maps exceptions to a status code. The response body stays empty so that /Error/{code} renders it;
/// background requests get a short JSON message instead. Details go to the log only.
/// </summary>
public sealed class RmsExceptionHandler(ILogger<RmsExceptionHandler> logger) : IExceptionHandler
{
    public const string MessageKey = "ErrorMessage";

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested) return true;

        var (status, message) = exception switch
        {
            ForbiddenException => (StatusCodes.Status403Forbidden, exception.Message),
            RecordNotFoundException => (StatusCodes.Status404NotFound, exception.Message),
            BusinessRuleException => (StatusCodes.Status422UnprocessableEntity, exception.Message),
            BadHttpRequestException bad => (bad.StatusCode, "The request could not be read."),
            _ => (StatusCodes.Status500InternalServerError, $"Something went wrong and nothing was saved. Reference: {context.TraceIdentifier}")
        };
        if (status == 500) logger.LogError(exception, "Unhandled error on {Method} {Path}", context.Request.Method, context.Request.Path.StartsWithSegments("/Upload") ? "/Upload" : context.Request.Path); // An upload address is a key.

        context.Response.StatusCode = status;
        context.Items[MessageKey] = message;
        if (context.Request.IsAjax()) await context.Response.WriteAsJsonAsync(new { message }, CancellationToken.None);
        return true;
    }
}
