using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace MTDesk;

// Mede a rede de cada opção para comparar: ping até os computadores que dá para alcançar por ela.
public static class NetworkProbe
{
    private const int Tries = 4, Timeout = 1000, MaxPeers = 3;

    public enum Quality { None, Good, Medium, Bad }

    // Resumo curto para a linha da rede (bolinha e ping) e o detalhe de cada computador para a dica.
    public sealed record Measurement(Quality Quality, string Summary, string Detail);

    private sealed record Peer(string Name, IPAddress Address, string Route);

    private sealed record Result(Peer Peer, double Average, double Spread, int Lost);

    public static async Task<Measurement> DescribeAsync(NetworkMode mode, IReadOnlyList<LocalAddress> addresses,
        IEnumerable<(string Name, string Address)> saved)
    {
        var local = Network.FindVpnAddress(mode, addresses);
        if (local is null) return new Measurement(Quality.None, "-", Loc.T("Rede não encontrada neste computador."));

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
        foreach (var neighbor in await NeighborsAsync(local, mode))
            if (!peers.Any(p => p.Address.Equals(neighbor))) peers.Add(new Peer(neighbor.ToString(), neighbor, ""));
        if (peers.Count == 0)
            return new Measurement(Quality.None, Loc.T("sem teste"),
                Loc.T("Nenhum outro computador desta rede para medir agora. Salve um na lista de computadores para comparar."));

        var results = await Task.WhenAll(peers.Take(MaxPeers).Select(PingAsync));
        string detail = string.Join("\n", results.Select(Line));
        var answered = results.Where(r => r.Lost < Tries).ToList();
        if (answered.Count == 0) return new Measurement(Quality.Bad, Loc.T("sem resposta"), detail);

        double average = answered.Average(r => r.Average);
        int lost = results.Sum(r => r.Lost);
        var quality = average < 50 && lost == 0 ? Quality.Good : average < 120 && lost < Tries ? Quality.Medium : Quality.Bad;
        return new Measurement(quality, average.ToString("F0") + " ms", detail);
    }

    // Computadores vistos na rede (tabela ARP da placa), para redes sem programa de linha de comando como a Radmin.
    private static async Task<List<IPAddress>> NeighborsAsync(IPAddress local, NetworkMode mode)
    {
        var found = new List<IPAddress>();
        if (mode != NetworkMode.Radmin) return found;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("arp", $"-a -N {local}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null) return found;
            using var cancel = new CancellationTokenSource(3000);
            string output = await process.StandardOutput.ReadToEndAsync(cancel.Token);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && IPAddress.TryParse(parts[0], out var address) && Network.InVpnRange(mode, address)
                    && !address.Equals(local) && address.GetAddressBytes()[3] != 255 && !address.Equals(IPAddress.Parse("26.0.0.1")) && (line.Contains("din", StringComparison.OrdinalIgnoreCase) || line.Contains("dyn", StringComparison.OrdinalIgnoreCase)))
                    found.Add(address);
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or OperationCanceledException or IOException) { }
        return found;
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
        var times = new List<double>();
        // Entre computadores do Tailscale o ping comum costuma ser barrado pelo firewall; o dele próprio passa.
        if (_tailscale is not null && Network.InVpnRange(NetworkMode.Tailscale, peer.Address))
            times = await TailscalePingAsync(peer.Address);
        using var ping = new Ping();
        for (int i = 0; times.Count == 0 && i < Tries; i++)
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

    private static string? _tailscale;

    // "pong from nome (100.x.x.x) via ... in 4ms", uma linha por resposta.
    private static async Task<List<double>> TailscalePingAsync(IPAddress address)
    {
        var times = new List<double>();
        try
        {
            using var process = Process.Start(new ProcessStartInfo(_tailscale!, $"ping --until-direct=false --c {Tries} --timeout 2s {address}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null) return times;
            using var cancel = new CancellationTokenSource(12000);
            string output = await process.StandardOutput.ReadToEndAsync(cancel.Token);
            foreach (var line in output.Split('\n'))
            {
                int at = line.LastIndexOf(" in ");
                if (!line.StartsWith("pong") || at < 0) continue;
                string number = new(line[(at + 4)..].TakeWhile(c => char.IsDigit(c) || c is '.' or ',').ToArray());
                if (double.TryParse(number.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ms))
                    times.Add(ms);
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or OperationCanceledException or IOException) { }
        return times;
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
                _tailscale = exe;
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
