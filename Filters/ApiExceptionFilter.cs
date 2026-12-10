#nullable enable

using Microsoft.AspNetCore.Mvc.Filters;
using SystemdServiceMonitor.Exceptions;
using SystemdServiceMonitor.Responses;
using Tmds.DBus;

namespace SystemdServiceMonitor.Filters;

/// <summary>
/// Global exception filter that catches exceptions thrown by actions and returns consistent error responses.
/// Provides better error handling than middleware for action-level exceptions.
/// </summary>
public class ApiExceptionFilter : IAsyncExceptionFilter
{
    private const string AccessDeniedError = "org.freedesktop.DBus.Error.AccessDenied";
    private const string InteractiveAuthorizationRequiredError = "org.freedesktop.DBus.Error.InteractiveAuthorizationRequired";
    private const string NoSuchUnitError = "org.freedesktop.systemd1.NoSuchUnit";

    private readonly ILogger<ApiExceptionFilter> _logger;

    public ApiExceptionFilter(ILogger<ApiExceptionFilter> logger)
    {
        _logger = logger;
    }

    public async Task OnExceptionAsync(ExceptionContext context)
    {
        _logger.LogError(context.Exception, "Unhandled exception in {ActionName}",
            context.ActionDescriptor.DisplayName);

        var response = new ApiResponse<object>
        {
            Success = false,
            TraceId = context.HttpContext.TraceIdentifier,
            Timestamp = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds()
        };

        // Map exception types to status codes and messages
        var (statusCode, message) = Map(context.Exception);
        context.HttpContext.Response.StatusCode = statusCode;
        response.Message = message;

        // Include error details in development only
        if (context.HttpContext.RequestServices
            .GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            response.ErrorDetails = context.Exception.ToString();
        }

        context.Result = new Microsoft.AspNetCore.Mvc.JsonResult(response)
        {
            StatusCode = context.HttpContext.Response.StatusCode
        };

        context.ExceptionHandled = true;

        await Task.CompletedTask;
    }

    private static (int StatusCode, string Message) Map(Exception exception)
    {
        // Service operations wrap D-Bus errors; classify by the systemd/polkit error name.
        if (exception is ServiceOperationException { InnerException: DBusException dbusException })
        {
            switch (dbusException.ErrorName)
            {
                case AccessDeniedError:
                case InteractiveAuthorizationRequiredError:
                    return (StatusCodes.Status403Forbidden, "Access denied - insufficient permissions");
                case NoSuchUnitError:
                    return (StatusCodes.Status404NotFound, "Service not found");
            }
        }

        var statusCode = exception switch
        {
            ArgumentNullException => StatusCodes.Status400BadRequest,
            ArgumentException => StatusCodes.Status400BadRequest,
            UnauthorizedAccessException => StatusCodes.Status403Forbidden,
            OperationCanceledException => StatusCodes.Status408RequestTimeout,
            TimeoutException => StatusCodes.Status408RequestTimeout,
            _ => StatusCodes.Status500InternalServerError
        };

        var message = exception switch
        {
            ArgumentNullException => "Required argument is missing",
            ArgumentException => "Invalid argument provided",
            UnauthorizedAccessException => "Access denied - insufficient permissions",
            OperationCanceledException => "Request was cancelled",
            TimeoutException => "Request timeout - operation took too long",
            InvalidOperationException => "Invalid operation",
            _ => "An error occurred processing your request"
        };

        return (statusCode, message);
    }
}
