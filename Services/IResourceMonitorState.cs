#nullable enable

using System.Collections.Concurrent;
using SystemdServiceMonitor.Models;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// State shared by all <see cref="IResourceMonitorService"/> instances: per-unit CPU baselines and raised alerts.
/// Must be registered as a singleton; a scoped registration gives every request an empty baseline, so CPU usage is never computed and alerts are lost.
/// </summary>
public interface IResourceMonitorState
{
    /// <summary>
    /// Last cgroup CPU reading per unit, keyed by unit name (case-sensitive). CPU time is in nanoseconds.
    /// Each measurement overwrites the entry; entries are never removed.
    /// </summary>
    ConcurrentDictionary<string, (ulong LastCpuTime, DateTime LastMeasurementTime)> ServiceCpuSamples { get; }

    /// <summary>
    /// Alerts raised by the monitoring loop. Read and modify only while holding <see cref="AlertLock"/>.
    /// </summary>
    List<ResourceAlert> Alerts { get; }

    /// <summary>
    /// Serializes access to <see cref="Alerts"/>.
    /// </summary>
    SemaphoreSlim AlertLock { get; }
}
