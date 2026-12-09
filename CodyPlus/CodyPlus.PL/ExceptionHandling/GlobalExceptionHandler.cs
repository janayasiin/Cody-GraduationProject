using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc.Controllers;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.PL.Controllers;

namespace CodyPlus.PL.ExceptionHandling;

public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // Leave disconnected requests and started responses to the hosting middleware.
        if (httpContext.Response.HasStarted || httpContext.RequestAborted.IsCancellationRequested
            || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (exception is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge })
        {
            await Results.Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                title: "Request body too large.").ExecuteAsync(httpContext);
            return true;
        }

        _logger.LogError(exception, "An unhandled request exception occurred. TraceId: {TraceId}",
            httpContext.TraceIdentifier);

        var extensions = new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier };
        var action = httpContext.Features.Get<IExceptionHandlerFeature>()?.Endpoint?
            .Metadata.GetMetadata<ControllerActionDescriptor>();
        if (action?.ControllerTypeInfo.AsType() == typeof(AuthController))
        {
            extensions["code"] = AuthenticationCodes.OperationFailed;
        }

        await Results.Problem(
            statusCode: StatusCodes.Status500InternalServerError,
            title: "An unexpected error occurred.",
            detail: "Please try again later.",
            extensions: extensions)
            .ExecuteAsync(httpContext);

        return true;
    }
}
