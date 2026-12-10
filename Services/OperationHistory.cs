#nullable enable

using System.Collections.Concurrent;
using SystemdServiceMonitor.Models;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// In-memory implementation of <see cref="IOperationHistory"/> backed by a <see cref="ConcurrentDictionary{TKey, TValue}"/>.
/// </summary>
public class OperationHistory : IOperationHistory
{
    private readonly ConcurrentDictionary<string, OperationResult> _entries = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void Record(string unitName, OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _entries[unitName] = result;
    }

    /// <inheritdoc />
    public OperationResult? GetLast(string unitName)
    {
        return _entries.TryGetValue(unitName, out var result) ? result : null;
    }

    /// <inheritdoc />
    public int Count => _entries.Count;
}
