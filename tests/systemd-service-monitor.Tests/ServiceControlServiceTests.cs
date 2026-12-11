#nullable enable

using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SystemdServiceMonitor.Configuration;
using SystemdServiceMonitor.Exceptions;
using SystemdServiceMonitor.Integration;
using SystemdServiceMonitor.Services;
using Tmds.DBus;
using Xunit;

/// <summary>
/// Tests for the operation history shared by <see cref="ServiceControlService"/> instances.
/// </summary>
public class ServiceControlServiceTests
{
    /// <summary>
    /// Verifies that a concurrent bulk restart records exactly one history entry per unit.
    /// </summary>
    [Fact]
    public async Task BulkRestartAsync_ShouldRecordOneHistoryEntryPerUnit_WhenRunConcurrently()
    {
        // Arrange
        var history = new OperationHistory();
        var service = CreateService(history);
        var units = Enumerable.Range(1, 50).Select(i => $"fake-unit-{i}.service").ToList();

        // Act
        var result = await service.BulkRestartAsync(units, maxConcurrency: 20);

        // Assert
        result.Results.Should().HaveCount(50);
        history.Count.Should().Be(50);
        foreach (var unit in units)
        {
            history.GetLast(unit).Should().NotBeNull();
        }
    }

    /// <summary>
    /// Verifies that a second service instance reads history written by the first one.
    /// </summary>
    [Fact]
    public async Task GetLastOperationStatusAsync_ShouldReturnResult_WhenWrittenByAnotherInstance()
    {
        // Arrange
        const string unitName = "fake-unit.service";
        var history = new OperationHistory();
        var first = CreateService(history);
        var second = CreateService(history);

        // Act
        Func<Task> act = () => first.RestartServiceAsync(unitName);
        await act.Should().ThrowAsync<ServiceOperationException>();
        var last = await second.GetLastOperationStatusAsync(unitName);

        // Assert
        last.Should().NotBeNull();
        last!.UnitName.Should().Be(unitName);
        last.Operation.Should().Be("Restart");
        last.Success.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that null or empty input returns an empty result without asking for a systemd manager.
    /// </summary>
    [Fact]
    public async Task BulkRestartAsync_ShouldReturnEmptyResult_WhenUnitNamesIsNullOrEmpty()
    {
        // Arrange
        var manager = new ScriptedSystemdManager(_ => Task.CompletedTask);
        var service = CreateService(new OperationHistory(), manager);

        // Act
        var fromNull = await service.BulkRestartAsync(null!);
        var fromEmpty = await service.BulkRestartAsync(Array.Empty<string>());

        // Assert
        fromNull.Results.Should().BeEmpty();
        fromEmpty.Results.Should().BeEmpty();
        manager.StartedUnits.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that the number of restarts in flight never exceeds the clamped concurrency limit.
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(20, 20)]
    [InlineData(100, 20)]
    public async Task BulkRestartAsync_ShouldNotExceedClampedConcurrency_WhenRestartsOverlap(int requested, int expectedLimit)
    {
        // Arrange
        var manager = new ScriptedSystemdManager(_ => Task.Delay(TimeSpan.FromMilliseconds(5)));
        var service = CreateService(new OperationHistory(), manager);
        var units = Enumerable.Range(1, 60).Select(i => $"fake-unit-{i}.service").ToList();

        // Act
        var result = await service.BulkRestartAsync(units, requested);

        // Assert
        result.Results.Should().HaveCount(units.Count);
        result.AllSucceeded.Should().BeTrue();
        manager.PeakConcurrency.Should().BeInRange(1, expectedLimit);
    }

    /// <summary>
    /// Verifies that results follow the input order even when restarts complete in reverse order.
    /// </summary>
    [Fact]
    public async Task BulkRestartAsync_ShouldReturnResultsInInputOrder_WhenRestartsFinishOutOfOrder()
    {
        // Arrange
        var units = Enumerable.Range(1, 10).Select(i => $"fake-unit-{i}.service").ToList();
        // Earlier units take longer, so they finish last.
        var manager = new ScriptedSystemdManager(name =>
        {
            var index = units.IndexOf(name);
            return Task.Delay(TimeSpan.FromMilliseconds((units.Count - index) * 10));
        });
        var service = CreateService(new OperationHistory(), manager);

        // Act
        var result = await service.BulkRestartAsync(units, maxConcurrency: 10);

        // Assert
        manager.CompletionOrder.First().Should().Be(units[^1]);
        result.Results.Select(r => r.UnitName).Should().Equal(units);
    }

    /// <summary>
    /// Verifies that one failing restart is reported with its message while the other units succeed.
    /// </summary>
    [Fact]
    public async Task BulkRestartAsync_ShouldReportOnlyFailingUnitAsFailed_WhenOneRestartThrows()
    {
        // Arrange
        const string failingUnit = "fake-bad.service";
        var units = new List<string> { "fake-a.service", failingUnit, "fake-c.service" };
        var manager = new ScriptedSystemdManager(name => name == failingUnit
            ? throw new InvalidOperationException("permission denied")
            : Task.CompletedTask);
        var service = CreateService(new OperationHistory(), manager);

        // Act
        var result = await service.BulkRestartAsync(units);

        // Assert
        result.Results.Should().HaveCount(3);
        result.FailureCount.Should().Be(1);
        result.Results[0].Success.Should().BeTrue();
        result.Results[2].Success.Should().BeTrue();
        result.Results[1].UnitName.Should().Be(failingUnit);
        result.Results[1].Success.Should().BeFalse();
        result.Results[1].Message.Should().Contain("permission denied");
    }

    /// <summary>
    /// Verifies that duplicate unit names keep their own input positions in the results.
    /// </summary>
    [Fact]
    public async Task BulkRestartAsync_ShouldKeepDuplicateUnitsInInputPositions_WhenNamesRepeat()
    {
        // Arrange
        const string duplicated = "fake-dup.service";
        var units = new List<string> { duplicated, "fake-other.service", duplicated };
        var firstCall = 0;
        // The first restart of the duplicated unit fails slowly, so the second finishes first.
        var manager = new ScriptedSystemdManager(async name =>
        {
            if (name == duplicated && Interlocked.Increment(ref firstCall) == 1)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50));
                throw new InvalidOperationException("boom");
            }
        });
        var service = CreateService(new OperationHistory(), manager);

        // Act
        var result = await service.BulkRestartAsync(units, maxConcurrency: 3);

        // Assert
        result.Results.Should().HaveCount(3);
        result.Results[0].UnitName.Should().Be(duplicated);
        result.Results[0].Success.Should().BeFalse();
        result.Results[0].Message.Should().Contain("boom");
        result.Results[1].UnitName.Should().Be("fake-other.service");
        result.Results[1].Success.Should().BeTrue();
        result.Results[2].UnitName.Should().Be(duplicated);
        result.Results[2].Success.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that cancelling while units wait for a slot throws and records no success for units never restarted.
    /// </summary>
    [Fact]
    public async Task BulkRestartAsync_ShouldThrowAndNotMarkUnstartedUnitsSuccessful_WhenCancelledWhileWaiting()
    {
        // Arrange
        var history = new OperationHistory();
        using var cts = new CancellationTokenSource();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new ScriptedSystemdManager(async _ =>
        {
            firstStarted.TrySetResult();
            await release.Task;
        });
        var service = CreateService(history, manager);
        var units = Enumerable.Range(1, 4).Select(i => $"fake-unit-{i}.service").ToList();

        // Act
        var bulk = service.BulkRestartAsync(units, maxConcurrency: 1, cts.Token);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        release.SetResult();
        Func<Task> act = () => bulk;

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        manager.StartedUnits.Should().Equal(units[0]);
        var successfulUnits = units.Where(u => history.GetLast(u)?.Success == true).ToList();
        successfulUnits.Should().BeEquivalentTo(manager.RestartedUnits);
        units.Skip(1).Should().OnlyContain(u => history.GetLast(u) == null);
    }

    private static ServiceControlService CreateService(IOperationHistory history, ISystemdManager? manager = null)
    {
        // Without a scripted manager the connection fails before any D-Bus call is made, so no real system bus is touched.
        var connectionService = Substitute.For<ISystemdConnectionService>();
        connectionService.IsConnected.Returns(manager is not null);
        connectionService.ConnectAsync(Arg.Any<CancellationToken>()).Returns(_ => FailAfterDelayAsync());

        return new ServiceControlService(
            NullLogger<ServiceControlService>.Instance,
            connectionService,
            new SystemdOptions(),
            history,
            manager is null ? null : () => Task.FromResult(manager));
    }

    /// <summary>
    /// Fake systemd Manager that runs a scripted behaviour per restart and tracks concurrency.
    /// </summary>
    private sealed class ScriptedSystemdManager : ISystemdManager
    {
        private readonly Func<string, Task> _behaviour;
        private readonly ConcurrentQueue<string> _started = new();
        private readonly ConcurrentQueue<string> _completed = new();
        private readonly ConcurrentQueue<string> _restarted = new();
        private int _inFlight;
        private int _peak;

        public ScriptedSystemdManager(Func<string, Task> behaviour)
        {
            _behaviour = behaviour;
        }

        public ObjectPath ObjectPath => new("/org/freedesktop/systemd1");
        public IReadOnlyCollection<string> StartedUnits => _started.ToArray();
        public IReadOnlyCollection<string> CompletionOrder => _completed.ToArray();
        public IReadOnlyCollection<string> RestartedUnits => _restarted.ToArray();
        public int PeakConcurrency => Volatile.Read(ref _peak);

        public async Task RestartUnitAsync(string name, string mode)
        {
            _started.Enqueue(name);
            var current = Interlocked.Increment(ref _inFlight);
            UpdatePeak(current);
            try
            {
                await _behaviour(name);
                _restarted.Enqueue(name);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
                _completed.Enqueue(name);
            }
        }

        private void UpdatePeak(int current)
        {
            int observed;
            do
            {
                observed = Volatile.Read(ref _peak);
                if (current <= observed)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref _peak, current, observed) != observed);
        }

        public Task StartUnitAsync(string name, string mode) => throw new NotSupportedException();
        public Task StopUnitAsync(string name, string mode) => throw new NotSupportedException();
        public Task ReloadUnitAsync(string name, string mode) => throw new NotSupportedException();
        public Task KillUnitAsync(string name, string who, int signal) => throw new NotSupportedException();
        public Task<ObjectPath> GetUnitAsync(string name) => throw new NotSupportedException();
        public Task<(string Name, string Description, string LoadState, string ActiveState, string SubState, string Followed, string Path, ObjectPath JobPath)[]> ListUnitsAsync() => throw new NotSupportedException();
        public Task<(bool Success, string[] Failures)> EnableUnitFilesAsync(string[] names, bool runtime, bool force) => throw new NotSupportedException();
        public Task<(bool Success, string[] Failures)> DisableUnitFilesAsync(string[] names, bool runtime) => throw new NotSupportedException();
    }

    private static async Task<bool> FailAfterDelayAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(5));
        throw new InvalidOperationException("D-Bus is unavailable in tests");
    }
}
