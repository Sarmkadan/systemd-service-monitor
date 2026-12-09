#nullable enable

using SystemdServiceMonitor.Models;

namespace SystemdServiceMonitor.Utilities;

/// <summary>
/// Abstraction over service health assessment so that monitoring can be configured with a custom checker.
/// </summary>
public interface IServiceHealthChecker
{
    /// <summary>
    /// Evaluates the health of a service.
    /// </summary>
    /// <param name="service">The service to evaluate.</param>
    /// <returns>The computed health status.</returns>
    ServiceHealthStatus GetHealthStatus(ServiceInfo service);
}
