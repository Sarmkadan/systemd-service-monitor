#nullable enable

using SystemdServiceMonitor.Utilities;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// Immutable, validated monitoring configuration produced by <see cref="ServiceMonitorBuilder"/>.
/// </summary>
public sealed record ServiceMonitorConfiguration
{
    /// <summary>How often each watched service is polled. Always positive.</summary>
    public required TimeSpan PollInterval { get; init; }

    /// <summary>Unit names to watch, in the order they were added, without duplicates. Never empty.</summary>
    public required IReadOnlyList<string> WatchedServices { get; init; }

    /// <summary>Optional custom health checker, or <see langword="null"/> to use the default logic.</summary>
    public IServiceHealthChecker? HealthChecker { get; init; }

    /// <summary>Optional alert engine that evaluates watched services, or <see langword="null"/> if alerting is off.</summary>
    public AlertRulesEngine? AlertEngine { get; init; }
}
