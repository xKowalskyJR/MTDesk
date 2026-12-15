using System.Net.Sockets;

namespace MTDesk.Client;

public sealed class Device
{
    public const string FileName = "devices.json";

    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string ProtectedPassword { get; set; } = "";
    public int Port { get; set; } = Protocol.DefaultPort;
}

public enum DeviceStatus { Checking, Online, Offline }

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
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException)
        {
            return DeviceStatus.Offline;
        }
    }
}
