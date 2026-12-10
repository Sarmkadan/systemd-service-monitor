#nullable enable

using SystemdServiceMonitor.Enums;
using SystemdServiceMonitor.Models;
using SystemdServiceMonitor.Services;

/// <summary>
/// In-memory stand-in for <see cref="IServiceControlService"/>. Control calls succeed unless a failure is
/// scripted with <see cref="Fail"/>, in which case the faulted task carries that exception.
/// Every unit name that reaches a control call is recorded in <see cref="Calls"/>.
/// </summary>
public sealed class FakeServiceControlService : IServiceControlService
{
    private Exception? _failure;

    /// <summary>
    /// Unit names passed to control operations, in call order.
    /// </summary>
    public List<string> Calls { get; } = [];

    /// <summary>
    /// Makes every subsequent control operation fail with the given exception.
    /// </summary>
    /// <param name="exception">The exception to surface, typically a <c>ServiceOperationException</c> wrapping a D-Bus error.</param>
    public void Fail(Exception exception) => _failure = exception;

    /// <inheritdoc />
    public Task<bool> StartServiceAsync(string unitName, CancellationToken ct = default) => Control(unitName);

    /// <inheritdoc />
    public Task<bool> StopServiceAsync(string unitName, CancellationToken ct = default) => Control(unitName);

    /// <inheritdoc />
    public Task<bool> RestartServiceAsync(string unitName, CancellationToken ct = default) => Control(unitName);

    /// <inheritdoc />
    public Task<bool> ReloadServiceAsync(string unitName, CancellationToken ct = default) => Control(unitName);

    /// <inheritdoc />
    public Task<bool> EnableServiceAsync(string unitName, CancellationToken ct = default) => Control(unitName);

    /// <inheritdoc />
    public Task<bool> DisableServiceAsync(string unitName, CancellationToken ct = default) => Control(unitName);

    /// <inheritdoc />
    public Task<bool> RestartWithStrategyAsync(string unitName, RestartStrategy strategy, CancellationToken ct = default) =>
        Control(unitName);

    /// <inheritdoc />
    public Task<bool> GracefulShutdownAsync(string unitName, int timeoutSeconds = 30, CancellationToken ct = default) =>
        Control(unitName);

    /// <inheritdoc />
    public Task<OperationResult?> GetLastOperationStatusAsync(string unitName, CancellationToken ct = default) =>
        Task.FromResult<OperationResult?>(null);

    /// <inheritdoc />
    public Task<BulkOperationResult> BulkRestartAsync(
        IEnumerable<string> unitNames,
        int maxConcurrency = 3,
        CancellationToken ct = default) =>
        Task.FromResult(new BulkOperationResult { Results = [] });

    private Task<bool> Control(string unitName)
    {
        Calls.Add(unitName);
        return _failure is null ? Task.FromResult(true) : Task.FromException<bool>(_failure);
    }
}
