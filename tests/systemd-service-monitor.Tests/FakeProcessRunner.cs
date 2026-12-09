#nullable enable

using SystemdServiceMonitor.Utilities;

namespace SystemdServiceMonitor.Tests;

/// <summary>
/// Test double for <see cref="IProcessRunner"/> that records calls and returns a scripted outcome
/// instead of launching a real process.
/// </summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Func<string, IReadOnlyList<string>, Task<ProcessResult>> _handler;

    public FakeProcessRunner(Func<string, IReadOnlyList<string>, Task<ProcessResult>> handler)
    {
        _handler = handler;
    }

    /// <summary>Every call made to <see cref="RunAsync"/>, in order.</summary>
    public List<RecordedCall> Calls { get; } = new();

    /// <summary>Creates a runner whose process exits with the given code and output.</summary>
    public static FakeProcessRunner Exiting(int exitCode, string stdout = "", string stderr = "") =>
        new((_, _) => Task.FromResult(new ProcessResult(exitCode, stdout, stderr)));

    /// <summary>Creates a runner whose launch fails with the given exception.</summary>
    public static FakeProcessRunner Failing(Exception exception) =>
        new((_, _) => Task.FromException<ProcessResult>(exception));

    public async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        Calls.Add(new RecordedCall(fileName, arguments.ToArray(), timeout));
        cancellationToken.ThrowIfCancellationRequested();
        return await _handler(fileName, arguments);
    }

    public sealed record RecordedCall(string FileName, string[] Arguments, TimeSpan Timeout);
}
