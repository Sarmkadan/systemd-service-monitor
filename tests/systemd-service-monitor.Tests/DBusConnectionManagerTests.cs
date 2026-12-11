#nullable enable

using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SystemdServiceMonitor.Integration;
using Tmds.DBus;
using Xunit;

/// <summary>
/// Tests for the DBusConnectionManager class. The connection factory is substituted so no real
/// D-Bus bus is needed.
/// </summary>
public class DBusConnectionManagerTests
{
    private static Connection NewConnection() => new("unix:path=/tmp/systemd-service-monitor-test.sock");

    [Fact]
    public async Task GetConnectionAsync_AfterFailedConnection_RetriesWithNewConnection()
    {
        // Arrange
        var calls = 0;
        var manager = new DBusConnectionManager(NullLogger<DBusConnectionManager>.Instance, () =>
        {
            calls++;
            return calls == 1
                ? Task.FromException<Connection>(new IOException("bus unavailable"))
                : Task.FromResult(NewConnection());
        });

        // Act
        var firstAttempt = async () => await manager.GetConnectionAsync();
        await firstAttempt.Should().ThrowAsync<IOException>();
        var secondAttempt = await manager.GetConnectionAsync();

        // Assert
        secondAttempt.Should().NotBeNull();
        calls.Should().Be(2);
    }

    [Fact]
    public async Task GetConnectionAsync_ConcurrentCalls_CreatesExactlyOneConnection()
    {
        // Arrange
        var calls = 0;
        var manager = new DBusConnectionManager(NullLogger<DBusConnectionManager>.Instance, async () =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(50);
            return NewConnection();
        });

        // Act
        var connections = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => manager.GetConnectionAsync()));

        // Assert
        calls.Should().Be(1);
        connections.Distinct().Should().HaveCount(1);
    }

    [Fact]
    public async Task ReconnectAsync_AllAttemptsFail_ReturnsFalseAndReportsAttemptCount()
    {
        // Arrange
        var calls = 0;
        var manager = new DBusConnectionManager(NullLogger<DBusConnectionManager>.Instance, () =>
        {
            calls++;
            return Task.FromException<Connection>(new IOException("bus unavailable"));
        });

        // Act
        var reconnected = await manager.ReconnectAsync();
        var callsDuringReconnect = calls;
        var status = await manager.GetStatusAsync();

        // Assert
        reconnected.Should().BeFalse();
        callsDuringReconnect.Should().Be(5);
        status.ReconnectAttempts.Should().Be(5);
        status.IsConnected.Should().BeFalse();
    }

    [Fact]
    public async Task ReconnectAsync_Cancelled_StopsBackoffPromptly()
    {
        // Arrange
        var manager = new DBusConnectionManager(NullLogger<DBusConnectionManager>.Instance, () =>
            Task.FromException<Connection>(new IOException("bus unavailable")));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var stopwatch = Stopwatch.StartNew();

        // Act
        var act = async () => await manager.ReconnectAsync(cts.Token);

        // Assert: the first backoff is 1 s, so finishing well under that shows the delay was interrupted.
        await act.Should().ThrowAsync<OperationCanceledException>();
        stopwatch.Stop();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(800));
    }

    [Fact]
    public async Task GetConnectionAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        // Arrange
        var manager = new DBusConnectionManager(NullLogger<DBusConnectionManager>.Instance, () =>
            Task.FromResult(NewConnection()));
        manager.Dispose();

        // Act
        var act = async () => await manager.GetConnectionAsync();

        // Assert
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }
}
