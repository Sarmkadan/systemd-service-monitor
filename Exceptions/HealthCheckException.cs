#nullable enable

namespace SystemdServiceMonitor.Exceptions;

/// <summary>
/// Thrown when a health probe for a systemd service cannot complete
/// (process launch failure, non-zero exit code, or timeout).
/// </summary>
public class HealthCheckException : ServiceMonitorException
{
    /// <summary>
    /// Gets the name of the service whose health check failed.
    /// </summary>
    public string ServiceName { get; }

    public HealthCheckException(string serviceName, string message)
        : base($"Health check for service '{serviceName}' failed: {message}")
    {
        ServiceName = serviceName;
    }

    public HealthCheckException(string serviceName, string message, Exception innerException)
        : base($"Health check for service '{serviceName}' failed: {message}", innerException)
    {
        ServiceName = serviceName;
    }
}
