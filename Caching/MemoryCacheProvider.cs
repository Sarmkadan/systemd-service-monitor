#nullable enable

using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace SystemdServiceMonitor.Caching;

/// <summary>
/// In-memory implementation of the service cache.
/// Uses .NET's built-in MemoryCache for high-performance caching.
/// Not suitable for distributed scenarios; use Redis for multi-instance deployments.
/// </summary>
public class MemoryCacheProvider : IServiceCache
{
    private readonly IMemoryCache _cache;
    private readonly CacheOptions _options;
    private readonly Dictionary<string, long> _expirationMap = new();
    private readonly object _lockObject = new();
    private readonly ILogger<MemoryCacheProvider> _logger;

    public MemoryCacheProvider(IMemoryCache cache, ILogger<MemoryCacheProvider> logger, IOptions<CacheOptions>? options = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(logger);

        _cache = cache;
        _options = options?.Value ?? new CacheOptions();
        _logger = logger;
    }

    public async Task<T?> GetAsync<T>(string key) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrWhiteSpace(key))
            return null;

        try
        {
            if (_cache.TryGetValue(key, out var cachedValue))
            {
                if (cachedValue is CacheEntry<T> entry)
                {
                    if (entry.IsExpired())
                    {
                        await RemoveAsync(key);
                        return null;
                    }

                    return entry.Value;
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving item from cache with key: {Key}", key);
            return null;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan? ttl = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentNullException(nameof(key));

        try
        {
            var expiration = ttl?.TotalSeconds ?? _options.DefaultTtlSeconds;
            var expirationTime = DateTime.UtcNow.AddSeconds(expiration);

            var entry = new CacheEntry<T>
            {
                Value = value,
                ExpirationTime = expirationTime,
                CreatedAt = DateTime.UtcNow
            };

            var cacheEntryOptions = new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(expiration)
            };

            lock (_lockObject)
            {
                _cache.Set(key, entry, cacheEntryOptions);
                _expirationMap[key] = expirationTime.Ticks;
            }

            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting item in cache with key: {Key}", key);
        }
    }

    public async Task RemoveAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrWhiteSpace(key))
            return;

        lock (_lockObject)
        {
            _cache.Remove(key);
            _expirationMap.Remove(key);
        }

        await Task.CompletedTask;
    }

    public async Task RemoveByPatternAsync(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        if (string.IsNullOrWhiteSpace(pattern))
            return;

        lock (_lockObject)
        {
            foreach (var key in _expirationMap.Keys.Where(k => MatchesGlob(k, pattern)).ToList())
            {
                _cache.Remove(key);
                _expirationMap.Remove(key);
            }
        }

        await Task.CompletedTask;
    }

    public async Task ClearAsync()
    {
        lock (_lockObject)
        {
            foreach (var key in _expirationMap.Keys)
                _cache.Remove(key);

            _expirationMap.Clear();
        }

        await Task.CompletedTask;
    }

    /// <summary>
    /// Matches a key against a glob pattern in which <c>*</c> matches any run of characters
    /// (including none). All other characters, including <c>?</c>, match literally; comparison is ordinal.
    /// </summary>
    private static bool MatchesGlob(string key, string pattern)
    {
        int k = 0, p = 0, starIndex = -1, starKeyIndex = 0;

        while (k < key.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                starIndex = p++;
                starKeyIndex = k;
            }
            else if (p < pattern.Length && pattern[p] == key[k])
            {
                p++;
                k++;
            }
            else if (starIndex >= 0)
            {
                p = starIndex + 1;
                k = ++starKeyIndex;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;

        return p == pattern.Length;
    }

    public async Task<bool> ExistsAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrWhiteSpace(key))
            return false;

        var exists = _cache.TryGetValue(key, out var cachedValue);

        if (exists && cachedValue is ICacheEntryBase cacheEntry && cacheEntry.IsExpired())
        {
            await RemoveAsync(key);
            return false;
        }

        return exists;
    }

    public async Task<long> GetTtlAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        long expirationTicks;
        lock (_lockObject)
        {
            if (!_expirationMap.TryGetValue(key, out expirationTicks))
                return -1; // Key doesn't exist
        }

        var expirationTime = new DateTime(expirationTicks);
        var remainingSeconds = (long)(expirationTime - DateTime.UtcNow).TotalSeconds;

        if (remainingSeconds <= 0)
        {
            await RemoveAsync(key);
            return -2; // Expired
        }

        return remainingSeconds;
    }

    /// <summary>
    /// Base interface for cache entries with expiration support.
    /// </summary>
    private interface ICacheEntryBase
    {
        bool IsExpired();
    }

    /// <summary>
    /// Generic cache entry wrapper with expiration metadata.
    /// </summary>
    private class CacheEntry<T> : ICacheEntryBase where T : class
    {
        public T? Value { get; set; }
        public DateTime ExpirationTime { get; set; }
        public DateTime CreatedAt { get; set; }
        public int AccessCount { get; set; }
        public DateTime LastAccessTime { get; set; }

        public bool IsExpired() => DateTime.UtcNow > ExpirationTime;
    }
}
