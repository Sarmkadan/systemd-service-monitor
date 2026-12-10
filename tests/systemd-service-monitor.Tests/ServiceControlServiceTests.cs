#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SystemdServiceMonitor.Configuration;
using SystemdServiceMonitor.Exceptions;
using SystemdServiceMonitor.Services;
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

    private static ServiceControlService CreateService(IOperationHistory history)
    {
        // The connection fails before any D-Bus call is made, so no real system bus is touched.
        var connectionService = Substitute.For<ISystemdConnectionService>();
        connectionService.IsConnected.Returns(false);
        connectionService.ConnectAsync(Arg.Any<CancellationToken>()).Returns(_ => FailAfterDelayAsync());

        return new ServiceControlService(
            NullLogger<ServiceControlService>.Instance,
            connectionService,
            new SystemdOptions(),
            history);
    }

    private static async Task<bool> FailAfterDelayAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(5));
        throw new InvalidOperationException("D-Bus is unavailable in tests");
    }
}
