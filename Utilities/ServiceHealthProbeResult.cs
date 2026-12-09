#nullable enable

namespace SystemdServiceMonitor.Utilities;

/// <summary>
/// Outcome of a live health probe against a systemd unit.
/// </summary>
/// <param name="UnitName">The probed unit name.</param>
/// <param name="IsHealthy">True when the probe succeeded.</param>
/// <param name="Reason">Why the unit is unhealthy; null when healthy.</param>
public sealed record ServiceHealthProbeResult(string UnitName, bool IsHealthy, string? Reason)
{
    /// <summary>
    /// Creates a healthy probe result for the given unit.
    /// </summary>
    public static ServiceHealthProbeResult Healthy(string unitName) => new(unitName, true, null);

    /// <summary>
    /// Creates an unhealthy probe result for the given unit with the reason it failed.
    /// </summary>
    public static ServiceHealthProbeResult Unhealthy(string unitName, string reason) => new(unitName, false, reason);
}
