using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace MTDesk;

// Mede a rede de cada opção para comparar: ping até os computadores que dá para alcançar por ela.
public static class NetworkProbe
{
    private const int Tries = 4, Timeout = 1000, MaxPeers = 3;

    private sealed record Peer(string Name, IPAddress Address, string Route);

    private sealed record Result(Peer Peer, double Average, double Spread, int Lost);

    public static async Task<string> DescribeAsync(NetworkMode mode, IReadOnlyList<LocalAddress> addresses,
        IEnumerable<(string Name, string Address)> saved)
    {
        if (Network.FindVpnAddress(mode, addresses) is null) return Loc.T("Rede não encontrada neste computador.");

        var peers = new List<Peer>();
        foreach (var (name, address) in saved)
            if (IPAddress.TryParse(address, out var ip) && Network.InVpnRange(mode, ip)) peers.Add(new Peer(name, ip, ""));
        if (mode == NetworkMode.Tailscale)
        {
            foreach (var found in await TailscalePeersAsync())
            {
                int index = peers.FindIndex(p => p.Address.Equals(found.Address));
                if (index >= 0) peers[index] = peers[index] with { Route = found.Route };
                else peers.Add(found);
            }
        }
        if (peers.Count == 0)
            return Loc.T("Nenhum outro computador desta rede para medir agora. Salve um na lista de computadores para comparar.");

        var results = await Task.WhenAll(peers.Take(MaxPeers).Select(PingAsync));
        return string.Join("\n", results.Select(Line));
    }

    private static string Line(Result result)
    {
        string route = result.Peer.Route.Length > 0 ? " · " + result.Peer.Route : "";
        if (result.Lost == Tries) return Loc.F("{0}: sem resposta{1}", result.Peer.Name, route);
        string lost = result.Lost > 0 ? Loc.F(", {0} de {1} perdidos", result.Lost, Tries) : "";
        return Loc.F("{0}: {1} ms (oscila {2} ms){3}{4}", result.Peer.Name, result.Average.ToString("F0"), result.Spread.ToString("F0"), lost, route);
    }

    private static async Task<Result> PingAsync(Peer peer)
    {
        var times = new List<long>();
        using var ping = new Ping();
        for (int i = 0; i < Tries; i++)
        {
            try
            {
                var reply = await ping.SendPingAsync(peer.Address, Timeout);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
            }
            catch (PingException) { }
            await Task.Delay(100);
        }
        return times.Count == 0
            ? new Result(peer, 0, 0, Tries)
            : new Result(peer, times.Average(), times.Max() - times.Min(), Tries - times.Count);
    }

    // O programa de linha de comando do Tailscale diz quem está ligado e se a conexão é direta ou por relé.
    private static async Task<List<Peer>> TailscalePeersAsync()
    {
        var peers = new List<Peer>();
        foreach (var exe in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
            "tailscale",
        })
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(exe, "status")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                if (process is null) continue;
                using var cancel = new CancellationTokenSource(4000);
                string output = await process.StandardOutput.ReadToEndAsync(cancel.Token);
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2 || !IPAddress.TryParse(parts[0], out var address) || !Network.InVpnRange(NetworkMode.Tailscale, address)) continue;
                    if (parts[1].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) || line.Contains("offline")) continue;
                    string route = line.Contains("direct") ? Loc.T("conexão direta") : line.Contains("relay") ? Loc.T("por relé") : "";
                    peers.Add(new Peer(parts[1], address, route));
                }
                return peers;
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or OperationCanceledException or IOException) { }
        }
        return peers;
    }
}
