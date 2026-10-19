using Microsoft.Extensions.Caching.Memory;

namespace CodyPlus.BLL.Services.Authentication;

// Shared within this application instance; never stores tokens or email bodies.
public sealed class ConfirmationEmailResendCooldown : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 10000 });
    private readonly object _lock = new();

    public bool TryAcquire(string normalizedEmail)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(normalizedEmail, out _))
            {
                return false;
            }

            _cache.Set(normalizedEmail, true, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1),
                Size = 1,
                Priority = CacheItemPriority.NeverRemove
            });
            // Fail closed when capacity is exhausted rather than sending without a cooldown.
            return _cache.TryGetValue(normalizedEmail, out _);
        }
    }

    public void Dispose()
    {
        _cache.Dispose();
    }
}
