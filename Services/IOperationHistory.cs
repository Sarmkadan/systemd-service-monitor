#nullable enable

using SystemdServiceMonitor.Models;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// Thread-safe store of the most recent control operation result per unit.
/// Must be registered as a singleton so that results survive across scoped service instances.
/// </summary>
public interface IOperationHistory
{
    /// <summary>
    /// Records the result of the latest operation on a unit, replacing any earlier entry for that unit.
    /// </summary>
    /// <param name="unitName">systemd unit name used as the history key (case-sensitive).</param>
    /// <param name="result">Result to store; must not be null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
    void Record(string unitName, OperationResult result);

    /// <summary>
    /// Gets the most recent recorded result for a unit.
    /// </summary>
    /// <param name="unitName">systemd unit name used as the history key.</param>
    /// <returns>The last recorded result, or null if no operation has been recorded for the unit.</returns>
    OperationResult? GetLast(string unitName);

    /// <summary>
    /// Gets the number of distinct units that have a recorded result.
    /// </summary>
    int Count { get; }
}
