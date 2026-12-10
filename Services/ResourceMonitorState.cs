#nullable enable

using System.Collections.Concurrent;
using SystemdServiceMonitor.Models;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// In-memory implementation of <see cref="IResourceMonitorState"/>.
/// </summary>
public class ResourceMonitorState : IResourceMonitorState
{
    /// <inheritdoc />
    public ConcurrentDictionary<string, (ulong LastCpuTime, DateTime LastMeasurementTime)> ServiceCpuSamples { get; } = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public List<ResourceAlert> Alerts { get; } = [];

    /// <inheritdoc />
    public SemaphoreSlim AlertLock { get; } = new(1, 1);
}
