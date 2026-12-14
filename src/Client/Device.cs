using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MTDesk.Client;

public sealed class Device
{
    public const string FileName = "devices.json";

    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; } = Protocol.DefaultPort;
    public string ProtectedPassword { get; set; } = "";
}

public enum DeviceStatus { Checking, Online, NoAccess, Offline }

public static class DeviceProbe
{
    private const int TimeoutMs = 2500;

    public static async Task<DeviceStatus> CheckAsync(string address, int port)
    {
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            using var timeout = new CancellationTokenSource(TimeoutMs);
            await client.ConnectAsync(address, port, timeout.Token);
            return DeviceStatus.Online;
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused)
        {
            return DeviceStatus.NoAccess;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException)
        {
            return await PingAsync(address) ? DeviceStatus.NoAccess : DeviceStatus.Offline;
        }
    }

    private static async Task<bool> PingAsync(string address)
    {
        try
        {
            using var ping = new Ping();
            return (await ping.SendPingAsync(address, TimeoutMs)).Status == IPStatus.Success;
        }
        catch (Exception e) when (e is PingException or SocketException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
