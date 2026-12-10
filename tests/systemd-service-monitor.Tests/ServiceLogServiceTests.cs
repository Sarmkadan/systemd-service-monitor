#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SystemdServiceMonitor.Configuration;
using SystemdServiceMonitor.Data.Repositories;
using SystemdServiceMonitor.Enums;
using SystemdServiceMonitor.Models;
using SystemdServiceMonitor.Services;
using Xunit;

/// <summary>
/// Tests for ServiceLogService query methods that must filter before applying limits.
/// </summary>
public class ServiceLogServiceTests
{
    private const string UnitName = "test.service";
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly LogRepository _repository = new();
    private readonly ServiceLogService _service;

    public ServiceLogServiceTests()
    {
        _service = new ServiceLogService(
            NullLogger<ServiceLogService>.Instance,
            _repository,
            new SystemdOptions(),
            Substitute.For<ISystemdConnectionService>());
    }

    /// <summary>
    /// Tests that a time range covering only the oldest entries returns them even though
    /// the unit has many newer entries beyond the request cap.
    /// </summary>
    [Fact]
    public async Task GetLogsInTimeRangeAsync_ShouldReturnAllMatches_WhenRangeCoversOldestEntries()
    {
        // Arrange
        await SeedAsync(count: 500, i => $"entry {i}", i => SyslogLevel.Info);

        // Act
        var result = (await _service.GetLogsInTimeRangeAsync(
            UnitName,
            Start,
            Start.AddMinutes(9))).ToList();

        // Assert
        result.Should().HaveCount(10);
        result.Should().AllSatisfy(l => l.Timestamp.Should().BeOnOrBefore(Start.AddMinutes(9)));
    }

    /// <summary>
    /// Tests that a level query returns matching entries even when they are older than
    /// the newest entries for the unit.
    /// </summary>
    [Fact]
    public async Task GetLogsByLevelAsync_ShouldReturnOlderMatches_WhenNewerEntriesDoNotMatch()
    {
        // Arrange
        await SeedAsync(count: 500, i => $"entry {i}", i => i < 10 ? SyslogLevel.Error : SyslogLevel.Info);

        // Act
        var result = (await _service.GetLogsByLevelAsync(UnitName, SyslogLevel.Error)).ToList();

        // Assert
        result.Should().HaveCount(10);
        result.Should().AllSatisfy(l => l.Level.Should().Be(SyslogLevel.Error));
    }

    /// <summary>
    /// Tests that SearchLogsAsync applies the requested limit to the matches.
    /// </summary>
    [Fact]
    public async Task SearchLogsAsync_ShouldApplyLimit()
    {
        // Arrange
        await SeedAsync(count: 500, i => $"Disk event {i}", i => SyslogLevel.Info);

        // Act
        var result = (await _service.SearchLogsAsync("disk", limit: 5)).ToList();

        // Assert
        result.Should().HaveCount(5);
    }

    private async Task SeedAsync(int count, Func<int, string> message, Func<int, SyslogLevel> level)
    {
        var logs = Enumerable.Range(0, count).Select(i => new ServiceLog
        {
            UnitName = UnitName,
            Timestamp = Start.AddMinutes(i),
            Message = message(i),
            Level = level(i),
        });

        await _repository.CreateBatchAsync(logs);
    }
}
