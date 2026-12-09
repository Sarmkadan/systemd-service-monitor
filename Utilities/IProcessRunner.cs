#nullable enable

namespace SystemdServiceMonitor.Utilities;

/// <summary>
/// Abstraction over launching an external process, so health probes can be tested without starting real processes.
/// </summary>
public interface IProcessRunner
{
    /// <summary>
    /// Runs an external process and waits for it to exit.
    /// </summary>
    /// <param name="fileName">The executable to launch (e.g. "systemctl").</param>
    /// <param name="arguments">Arguments passed to the executable, without shell interpretation.</param>
    /// <param name="timeout">Maximum time to wait for the process to exit.</param>
    /// <param name="cancellationToken">Cancels the wait; cancellation is not treated as a timeout.</param>
    /// <returns>The exit code and captured output of the process.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The process could not be launched (e.g. executable not found).</exception>
    /// <exception cref="InvalidOperationException">The process could not be started.</exception>
    /// <exception cref="TimeoutException">The process did not exit within <paramref name="timeout"/>.</exception>
    Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}
