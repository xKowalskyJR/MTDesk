using System.Net;

namespace MTDesk.Host;

public sealed class Lockout
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan BlockTime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ForgetTime = TimeSpan.FromMinutes(30);
    private readonly Dictionary<IPAddress, (int Failures, DateTime Until, DateTime Last)> _entries = new();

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
            var now = DateTime.UtcNow;
            // Tentativas antigas e bloqueios vencidos são esquecidos: a lista não cresce sem limite
            // e erros espalhados por dias não somam até um bloqueio.
            foreach (var old in _entries.Where(x => x.Value.Until <= now && now - x.Value.Last > ForgetTime).Select(x => x.Key).ToList())
                _entries.Remove(old);
            _entries.TryGetValue(address, out var e);
            if (e.Until > now) return AuthStatus.Locked;

            if (passwordMatches())
            {
                _entries.Remove(address);
                return AuthStatus.Ok;
            }

            int failures = e.Failures + 1;
            _entries[address] = failures >= MaxFailures
                ? (0, now + BlockTime, now)
                : (failures, default, now);
            return AuthStatus.WrongPassword;
        }
    }
}
