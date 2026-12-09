#nullable enable

namespace SystemdServiceMonitor.Utilities;

/// <summary>
/// Result of an external process run: its exit code and captured standard output and error.
/// </summary>
/// <param name="ExitCode">The process exit code.</param>
/// <param name="StandardOutput">Everything the process wrote to standard output.</param>
/// <param name="StandardError">Everything the process wrote to standard error.</param>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
