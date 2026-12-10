#nullable enable

using System.Diagnostics;
using FluentAssertions;
using SystemdServiceMonitor.Utilities;

namespace SystemdServiceMonitor.Tests;

public class SystemProcessRunnerTests
{
    [Fact]
    public async Task RunAsync_CancelledToken_KillsRunningProcess()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        // Arrange
        var pidFile = Path.GetTempFileName();
        var runner = new SystemProcessRunner();
        using var cts = new CancellationTokenSource();

        try
        {
            // The shell writes its own PID and then execs sleep, so the PID belongs to the long-running process.
            var runTask = runner.RunAsync(
                "/bin/sh",
                ["-c", "echo $$ > \"$1\"; exec sleep 30", "sh", pidFile],
                TimeSpan.FromMinutes(1),
                cts.Token);

            var pid = await WaitForPidAsync(pidFile);

            // Act
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);

            // Assert
            var exited = await WaitForExitAsync(pid, TimeSpan.FromSeconds(10));
            exited.Should().BeTrue("the child process must be killed when the caller cancels");
        }
        finally
        {
            File.Delete(pidFile);
        }
    }

    private static async Task<int> WaitForPidAsync(string pidFile)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var text = File.ReadAllText(pidFile).Trim();
            if (int.TryParse(text, out var pid))
            {
                return pid;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("The child process did not report its PID.");
    }

    private static async Task<bool> WaitForExitAsync(int pid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (HasExited(pid))
            {
                return true;
            }

            await Task.Delay(50);
        }

        return HasExited(pid);
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
