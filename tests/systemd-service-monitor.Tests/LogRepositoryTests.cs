#nullable enable

using System.Globalization;
using FluentAssertions;
using SystemdServiceMonitor.Data.Repositories;
using SystemdServiceMonitor.Enums;
using SystemdServiceMonitor.Models;
using Xunit;

/// <summary>
/// Tests for the in-memory LogRepository that backs LogsController.
/// </summary>
public class LogRepositoryTests
{
    private const string UnitName = "nginx.service";
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly LogRepository _repository = new();

    /// <summary>
    /// Tests that GetByUnitNameAsync returns only entries whose unit name matches exactly,
    /// orders them newest first and caps the result at the requested limit.
    /// </summary>
    [Fact]
    public async Task GetByUnitNameAsync_ShouldFilterExactName_OrderDescending_AndRespectLimit()
    {
        // Arrange
        await _repository.CreateAsync(CreateLog(UnitName, "oldest", Start.AddMinutes(1)));
        await _repository.CreateAsync(CreateLog(UnitName, "middle", Start.AddMinutes(2)));
        await _repository.CreateAsync(CreateLog(UnitName, "newest", Start.AddMinutes(3)));
        await _repository.CreateAsync(CreateLog(UnitName, "newest-2", Start.AddMinutes(4)));
        await _repository.CreateAsync(CreateLog("nginx.service.bak", "similar name", Start.AddMinutes(5)));
        await _repository.CreateAsync(CreateLog("NGINX.service", "different case", Start.AddMinutes(6)));
        await _repository.CreateAsync(CreateLog("redis.service", "other unit", Start.AddMinutes(7)));

        // Act
        var result = (await _repository.GetByUnitNameAsync(UnitName, limit: 3)).ToList();

        // Assert
        result.Should().HaveCount(3);
        result.Should().OnlyContain(l => l.UnitName == UnitName);
        result.Select(l => l.Message).Should().ContainInOrder("newest-2", "newest", "middle");
    }

    /// <summary>
    /// Tests that GetRecentAsync drops entries older than the requested time range and keeps the rest.
    /// </summary>
    [Fact]
    public async Task GetRecentAsync_ShouldExcludeEntriesOlderThanTimeRange()
    {
        // Arrange
        var now = DateTime.UtcNow;
        var recent = CreateLog(UnitName, "recent", now.AddMinutes(-1));
        var stale = CreateLog(UnitName, "stale", now.AddMinutes(-10));
        await _repository.CreateAsync(recent);
        await _repository.CreateAsync(stale);

        // Act
        var result = (await _repository.GetRecentAsync(TimeSpan.FromMinutes(5))).ToList();

        // Assert
        result.Select(l => l.Id).Should().BeEquivalentTo(new[] { recent.Id });
    }

    /// <summary>
    /// Tests that CreateAsync with an Id that already exists replaces the stored entry
    /// instead of adding a second one.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldOverwrite_WhenIdAlreadyExists()
    {
        // Arrange
        var id = Guid.NewGuid();
        await _repository.CreateAsync(CreateLog(UnitName, "original", Start, id));
        var replacement = CreateLog("redis.service", "replacement", Start.AddMinutes(1), id);

        // Act
        var returned = await _repository.CreateAsync(replacement);

        // Assert
        returned.Should().BeSameAs(replacement);
        (await _repository.GetCountAsync()).Should().Be(1);
        var stored = await _repository.GetByIdAsync(id);
        stored.Should().BeSameAs(replacement);
        stored!.Message.Should().Be("replacement");
    }

    /// <summary>
    /// Tests that CreateBatchAsync stores every unique entry and returns how many it processed.
    /// </summary>
    [Fact]
    public async Task CreateBatchAsync_ShouldReturnCount_ForUniqueEntries()
    {
        // Arrange
        var batch = new[]
        {
            CreateLog(UnitName, "one", Start),
            CreateLog(UnitName, "two", Start.AddSeconds(1)),
            CreateLog(UnitName, "three", Start.AddSeconds(2))
        };

        // Act
        var count = await _repository.CreateBatchAsync(batch);

        // Assert
        count.Should().Be(3);
        (await _repository.GetCountAsync()).Should().Be(3);
    }

    /// <summary>
    /// Tests that duplicate Ids inside a single batch collapse into one stored entry,
    /// and that the last occurrence in the batch wins.
    /// </summary>
    [Fact]
    public async Task CreateBatchAsync_ShouldCollapseDuplicateIds_WithinBatch()
    {
        // Arrange
        var id = Guid.NewGuid();
        var first = CreateLog(UnitName, "first", Start, id);
        var last = CreateLog(UnitName, "last", Start.AddSeconds(1), id);
        var other = CreateLog(UnitName, "other", Start.AddSeconds(2));

        // Act
        await _repository.CreateBatchAsync(new[] { first, last, other });

        // Assert
        (await _repository.GetCountAsync()).Should().Be(2);
        (await _repository.GetByIdAsync(id))!.Message.Should().Be("last");
    }

    /// <summary>
    /// Tests that DeleteOlderThanAsync removes only entries strictly older than the cutoff
    /// (an entry exactly at the cutoff survives) and returns the number removed.
    /// </summary>
    [Fact]
    public async Task DeleteOlderThanAsync_ShouldRemoveOnlyStrictlyOlderEntries_AndReturnCount()
    {
        // Arrange
        var cutoff = Start.AddMinutes(10);
        await _repository.CreateAsync(CreateLog(UnitName, "old-1", Start));
        await _repository.CreateAsync(CreateLog(UnitName, "old-2", cutoff.AddSeconds(-1)));
        var boundary = CreateLog(UnitName, "boundary", cutoff);
        var newer = CreateLog(UnitName, "newer", cutoff.AddSeconds(1));
        await _repository.CreateAsync(boundary);
        await _repository.CreateAsync(newer);

        // Act
        var removed = await _repository.DeleteOlderThanAsync(cutoff);

        // Assert
        removed.Should().Be(2);
        (await _repository.GetCountAsync()).Should().Be(2);
        (await _repository.GetByIdAsync(boundary.Id)).Should().NotBeNull();
        (await _repository.GetByIdAsync(newer.Id)).Should().NotBeNull();
    }

    /// <summary>
    /// Tests that SearchAsync matches the search term against both Message and UnitName,
    /// ignoring case, and excludes entries where neither field matches.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ShouldMatchMessageAndUnitName_CaseInsensitively()
    {
        // Arrange
        var byMessage = CreateLog(UnitName, "Service INFO started", Start);
        var byUnit = CreateLog("info-agent.service", "heartbeat", Start.AddSeconds(1));
        await _repository.CreateAsync(byMessage);
        await _repository.CreateAsync(byUnit);
        await _repository.CreateAsync(CreateLog("redis.service", "nothing relevant", Start.AddSeconds(2)));

        // Act
        var result = (await _repository.SearchAsync("info")).ToList();

        // Assert
        result.Select(l => l.Id).Should().BeEquivalentTo(new[] { byMessage.Id, byUnit.Id });
    }

    /// <summary>
    /// Documents that SearchAsync is culture-independent: under tr-TR (where "I".ToLower() is "ı")
    /// the uppercase term "INFO" still matches "info". The implementation uses OrdinalIgnoreCase,
    /// so a culture-sensitive ToLower() comparison regression would be caught here.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ShouldMatch_UnderTurkishCulture()
    {
        // Arrange
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            await _repository.CreateAsync(CreateLog("info", "info", Start));

            // Act
            var result = (await _repository.SearchAsync("INFO")).ToList();

            // Assert
            result.Should().HaveCount(1);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>
    /// Tests that every public operation observes a pre-cancelled token and throws
    /// OperationCanceledException instead of touching the store.
    /// </summary>
    [Fact]
    public async Task AllOperations_ShouldThrowOperationCanceledException_WhenTokenIsCancelled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var ct = cts.Token;
        var log = CreateLog(UnitName, "cancelled", Start);

        var operations = new Dictionary<string, Func<Task>>
        {
            [nameof(LogRepository.GetByIdAsync)] = () => _repository.GetByIdAsync(Guid.NewGuid(), ct),
            [nameof(LogRepository.GetByUnitNameAsync)] = () => _repository.GetByUnitNameAsync(UnitName, 10, ct),
            [nameof(LogRepository.GetByUnitInRangeAsync)] = () => _repository.GetByUnitInRangeAsync(UnitName, Start, Start.AddDays(1), 10, ct),
            [nameof(LogRepository.GetByUnitAndLevelAsync)] = () => _repository.GetByUnitAndLevelAsync(UnitName, SyslogLevel.Info, 10, ct),
            [nameof(LogRepository.GetByServiceIdAsync)] = () => _repository.GetByServiceIdAsync(Guid.NewGuid(), 10, ct),
            [nameof(LogRepository.GetByLevelAsync)] = () => _repository.GetByLevelAsync(SyslogLevel.Info, ct),
            [nameof(LogRepository.GetRecentAsync)] = () => _repository.GetRecentAsync(TimeSpan.FromHours(1), ct),
            [nameof(LogRepository.GetByProcessIdAsync)] = () => _repository.GetByProcessIdAsync(1, ct),
            [nameof(LogRepository.CreateAsync)] = () => _repository.CreateAsync(log, ct),
            [nameof(LogRepository.CreateBatchAsync)] = () => _repository.CreateBatchAsync(new[] { log }, ct),
            [nameof(LogRepository.DeleteAsync)] = () => _repository.DeleteAsync(log.Id, ct),
            [nameof(LogRepository.DeleteOlderThanAsync)] = () => _repository.DeleteOlderThanAsync(Start, ct),
            [nameof(LogRepository.GetCountAsync)] = () => _repository.GetCountAsync(ct),
            [nameof(LogRepository.SearchAsync)] = () => _repository.SearchAsync("x", ct),
        };

        // Act & Assert
        foreach (var (name, operation) in operations)
        {
            var act = async () => await operation();
            await act.Should().ThrowAsync<OperationCanceledException>(because: $"{name} must honour a cancelled token");
        }
    }

    private static ServiceLog CreateLog(string unitName, string message, DateTime timestamp, Guid? id = null)
    {
        return new ServiceLog
        {
            Id = id ?? Guid.NewGuid(),
            UnitName = unitName,
            Message = message,
            Timestamp = timestamp,
            Level = SyslogLevel.Info
        };
    }
}
