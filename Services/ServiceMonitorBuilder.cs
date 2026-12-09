#nullable enable

using SystemdServiceMonitor.Utilities;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// Fluent builder that collects monitoring settings and validates them in <see cref="Build"/>.
/// </summary>
/// <remarks>
/// <see cref="Build"/> requires at least one watched service and an explicitly set, positive poll interval.
/// Each <see cref="Build"/> call returns an independent snapshot, so the builder can be reused afterwards.
/// </remarks>
public sealed class ServiceMonitorBuilder
{
    private readonly List<string> _services = [];
    private TimeSpan? _pollInterval;
    private IServiceHealthChecker? _healthChecker;
    private AlertRulesEngine? _alertEngine;

    /// <summary>
    /// Sets how often each watched service is polled.
    /// </summary>
    /// <param name="interval">The poll interval. Must be greater than zero.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="interval"/> is not positive.</exception>
    public ServiceMonitorBuilder WithPollInterval(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), interval, "Poll interval must be greater than zero.");
        }

        _pollInterval = interval;
        return this;
    }

    /// <summary>
    /// Adds a single systemd unit to the watch list. Adding the same unit twice has no further effect.
    /// </summary>
    /// <param name="unitName">The unit name, for example <c>nginx.service</c>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">Thrown if <paramref name="unitName"/> is null, empty or whitespace.</exception>
    public ServiceMonitorBuilder WatchService(string unitName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitName);

        AddUnique(unitName);
        return this;
    }

    /// <summary>
    /// Adds several systemd units to the watch list.
    /// </summary>
    /// <param name="unitNames">The unit names. Each must be non-blank.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="unitNames"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown if any unit name is null, empty or whitespace.</exception>
    public ServiceMonitorBuilder WatchServices(IEnumerable<string> unitNames)
    {
        ArgumentNullException.ThrowIfNull(unitNames);

        foreach (var unitName in unitNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(unitName);
            AddUnique(unitName);
        }

        return this;
    }

    /// <summary>
    /// Sets a custom health checker used to assess watched services.
    /// </summary>
    /// <param name="healthChecker">The health checker.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="healthChecker"/> is null.</exception>
    public ServiceMonitorBuilder UseHealthChecker(IServiceHealthChecker healthChecker)
    {
        ArgumentNullException.ThrowIfNull(healthChecker);

        _healthChecker = healthChecker;
        return this;
    }

    /// <summary>
    /// Sets the alert engine that evaluates watched services.
    /// </summary>
    /// <param name="alertEngine">The alert rules engine.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="alertEngine"/> is null.</exception>
    public ServiceMonitorBuilder UseAlertEngine(AlertRulesEngine alertEngine)
    {
        ArgumentNullException.ThrowIfNull(alertEngine);

        _alertEngine = alertEngine;
        return this;
    }

    /// <summary>
    /// Validates the collected settings and produces an immutable configuration.
    /// </summary>
    /// <returns>A new <see cref="ServiceMonitorConfiguration"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown if no service has been watched or the poll interval has not been set.
    /// </exception>
    public ServiceMonitorConfiguration Build()
    {
        if (_services.Count == 0)
        {
            throw new InvalidOperationException("At least one service must be watched. Call WatchService or WatchServices before Build.");
        }

        if (_pollInterval is not { } interval)
        {
            throw new InvalidOperationException("A poll interval must be set. Call WithPollInterval before Build.");
        }

        if (interval <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("Poll interval must be greater than zero.");
        }

        return new ServiceMonitorConfiguration
        {
            PollInterval = interval,
            WatchedServices = _services.ToArray(),
            HealthChecker = _healthChecker,
            AlertEngine = _alertEngine,
        };
    }

    private void AddUnique(string unitName)
    {
        if (!_services.Contains(unitName, StringComparer.Ordinal))
        {
            _services.Add(unitName);
        }
    }
}
