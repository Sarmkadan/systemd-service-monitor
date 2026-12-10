#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using SystemdServiceMonitor.Caching;
using Xunit;

/// <summary>
/// Tests for the MemoryCacheProvider class.
/// </summary>
public class MemoryCacheProviderTests : IDisposable
{
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly MemoryCacheProvider _provider;

    public MemoryCacheProviderTests()
    {
        _provider = new MemoryCacheProvider(_memoryCache, NullLogger<MemoryCacheProvider>.Instance);
    }

    public void Dispose()
    {
        _memoryCache.Dispose();
    }

    /// <summary>
    /// Tests that ClearAsync removes every entry from the underlying cache.
    /// </summary>
    [Fact]
    public async Task ClearAsync_ShouldRemoveAllEntries()
    {
        // Arrange
        await _provider.SetAsync("svc:a", "value-a", TimeSpan.FromMinutes(1));
        await _provider.SetAsync("svc:b", "value-b", TimeSpan.FromMinutes(1));

        // Act
        await _provider.ClearAsync();

        // Assert
        (await _provider.GetAsync<string>("svc:a")).Should().BeNull();
        (await _provider.GetAsync<string>("svc:b")).Should().BeNull();
        (await _provider.ExistsAsync("svc:a")).Should().BeFalse();
        (await _provider.ExistsAsync("svc:b")).Should().BeFalse();
    }

    /// <summary>
    /// Tests that RemoveByPatternAsync removes only keys matching the trailing-wildcard pattern.
    /// </summary>
    [Fact]
    public async Task RemoveByPatternAsync_ShouldRemoveOnlyMatchingKeys()
    {
        // Arrange
        await _provider.SetAsync("svc:a:status", "1", TimeSpan.FromMinutes(1));
        await _provider.SetAsync("svc:b:status", "2", TimeSpan.FromMinutes(1));
        await _provider.SetAsync("other:status", "3", TimeSpan.FromMinutes(1));

        // Act
        await _provider.RemoveByPatternAsync("svc:*");

        // Assert
        (await _provider.ExistsAsync("svc:a:status")).Should().BeFalse();
        (await _provider.ExistsAsync("svc:b:status")).Should().BeFalse();
        (await _provider.ExistsAsync("other:status")).Should().BeTrue();
    }

    /// <summary>
    /// Tests that a wildcard in the middle of a pattern matches and that matching is case-sensitive.
    /// </summary>
    [Fact]
    public async Task RemoveByPatternAsync_ShouldMatchWildcardInMiddleAndBeCaseSensitive()
    {
        // Arrange
        await _provider.SetAsync("svc:a:status", "1", TimeSpan.FromMinutes(1));
        await _provider.SetAsync("svc:a:logs", "2", TimeSpan.FromMinutes(1));
        await _provider.SetAsync("SVC:a:status", "3", TimeSpan.FromMinutes(1));

        // Act
        await _provider.RemoveByPatternAsync("svc:*:status");

        // Assert
        (await _provider.ExistsAsync("svc:a:status")).Should().BeFalse();
        (await _provider.ExistsAsync("svc:a:logs")).Should().BeTrue();
        (await _provider.ExistsAsync("SVC:a:status")).Should().BeTrue();
    }

    /// <summary>
    /// Tests that a pattern without a wildcard removes only the exact key.
    /// </summary>
    [Fact]
    public async Task RemoveByPatternAsync_WithoutWildcard_ShouldRemoveOnlyExactKey()
    {
        // Arrange
        await _provider.SetAsync("svc:a", "1", TimeSpan.FromMinutes(1));
        await _provider.SetAsync("svc:ab", "2", TimeSpan.FromMinutes(1));

        // Act
        await _provider.RemoveByPatternAsync("svc:a");

        // Assert
        (await _provider.ExistsAsync("svc:a")).Should().BeFalse();
        (await _provider.ExistsAsync("svc:ab")).Should().BeTrue();
    }

    /// <summary>
    /// Tests that ExistsAsync reports false once an entry's TTL has elapsed.
    /// </summary>
    [Fact]
    public async Task ExistsAsync_AfterExpiry_ShouldReturnFalse()
    {
        // Arrange
        await _provider.SetAsync("svc:short", "value", TimeSpan.FromMilliseconds(200));
        (await _provider.ExistsAsync("svc:short")).Should().BeTrue();

        // Act
        await Task.Delay(TimeSpan.FromMilliseconds(600));

        // Assert
        (await _provider.ExistsAsync("svc:short")).Should().BeFalse();
    }

    /// <summary>
    /// Tests that an entry is not evicted before its declared TTL when it is never read.
    /// </summary>
    [Fact]
    public async Task SetAsync_UnreadEntry_ShouldSurviveUntilTtl()
    {
        // Arrange
        await _provider.SetAsync("svc:ttl", "value", TimeSpan.FromSeconds(3));

        // Act
        await Task.Delay(TimeSpan.FromSeconds(1.6));

        // Assert
        (await _provider.ExistsAsync("svc:ttl")).Should().BeTrue();
    }

    /// <summary>
    /// Tests that GetTtlAsync returns the remaining lifetime of a freshly set entry.
    /// </summary>
    [Fact]
    public async Task GetTtlAsync_FreshEntry_ShouldReturnRemainingSeconds()
    {
        // Arrange
        await _provider.SetAsync("svc:ttl", "value", TimeSpan.FromSeconds(60));

        // Act
        var ttl = await _provider.GetTtlAsync("svc:ttl");

        // Assert
        ttl.Should().BeInRange(59, 60);
    }

    /// <summary>
    /// Tests that GetTtlAsync returns -1 for a key that was never set.
    /// </summary>
    [Fact]
    public async Task GetTtlAsync_UnknownKey_ShouldReturnMinusOne()
    {
        // Act
        var ttl = await _provider.GetTtlAsync("svc:missing");

        // Assert
        ttl.Should().Be(-1);
    }

    /// <summary>
    /// Tests that GetTtlAsync returns -2 once an entry's TTL has elapsed.
    /// </summary>
    [Fact]
    public async Task GetTtlAsync_AfterExpiry_ShouldReturnMinusTwo()
    {
        // Arrange
        await _provider.SetAsync("svc:short", "value", TimeSpan.FromMilliseconds(200));

        // Act
        await Task.Delay(TimeSpan.FromMilliseconds(600));
        var ttl = await _provider.GetTtlAsync("svc:short");

        // Assert
        ttl.Should().Be(-2);
    }
}
