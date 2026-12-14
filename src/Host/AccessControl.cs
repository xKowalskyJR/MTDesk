using System.Net;

namespace MTDesk.Host;

public sealed class Lockout
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan BlockTime = TimeSpan.FromMinutes(5);
    private readonly Dictionary<IPAddress, (int Failures, DateTime Until)> _entries = new();

    public bool IsLocked(IPAddress address)
    {
        lock (_entries)
            return _entries.TryGetValue(address, out var e) && e.Until > DateTime.UtcNow;
    }

    // Verifica e registra sob o mesmo lock para conexões paralelas não furarem o limite.
    public AuthStatus Check(IPAddress address, Func<bool> passwordMatches)
    {
        lock (_entries)
        {
            _entries.TryGetValue(address, out var e);
            if (e.Until > DateTime.UtcNow) return AuthStatus.Locked;

            if (passwordMatches())
            {
                _entries.Remove(address);
                return AuthStatus.Ok;
            }

            int failures = e.Failures + 1;
            _entries[address] = failures >= MaxFailures
                ? (0, DateTime.UtcNow + BlockTime)
                : (failures, default);
            return AuthStatus.WrongPassword;
        }
    }
}
