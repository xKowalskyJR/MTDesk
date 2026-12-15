using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MTDesk.Ui;

public partial class NetworkWindow : Window
{
    private readonly List<LocalAddress> _addresses;

    public NetworkMode Mode { get; private set; }
    public string CustomAddress => AddressInput.Text.Trim();

    public NetworkWindow(NetworkMode? current, string customAddress, List<LocalAddress> addresses,
        IReadOnlyList<(string Name, string Address)> saved, bool running)
    {
        _addresses = addresses;
        InitializeComponent();
        if (running) ContinueButton.Content = Loc.T("Salvar");

        Describe(RadminOption, NetworkMode.Radmin);
        Describe(TailscaleOption, NetworkMode.Tailscale);
        _ = Measure(RadminOption, NetworkMode.Radmin, saved);
        _ = Measure(TailscaleOption, NetworkMode.Tailscale, saved);
        AddressInput.Text = customAddress;
        AddressList.Text = Loc.T("Endereços deste computador:") + " " + string.Join(", ", addresses.Select(a => a.Address.ToString()).Distinct());
        CustomOption.Checked += (_, _) => CustomPanel.Visibility = Visibility.Visible;
        CustomOption.Unchecked += (_, _) => CustomPanel.Visibility = Visibility.Collapsed;

        var selected = current switch
        {
            NetworkMode.Radmin when RadminOption.IsEnabled => RadminOption,
            NetworkMode.Tailscale when TailscaleOption.IsEnabled => TailscaleOption,
            NetworkMode.Custom => CustomOption,
            _ => RadminOption.IsEnabled ? RadminOption : TailscaleOption.IsEnabled ? TailscaleOption : CustomOption,
        };
        selected.IsChecked = true;
        ContinueButton.Click += (_, _) => Confirm();
    }

    // O teste leva alguns segundos: a janela abre na hora e cada rede preenche a bolinha e o ping da própria linha quando terminar.
    private async Task Measure(RadioButton option, NetworkMode mode, IReadOnlyList<(string Name, string Address)> saved)
    {
        var (dot, text) = ((Ellipse, TextBlock))option.Tag;
        text.Text = Loc.T("medindo...");
        NetworkProbe.Measurement result;
        try { result = await Task.Run(() => NetworkProbe.DescribeAsync(mode, _addresses, saved)); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or System.Net.NetworkInformation.NetworkInformationException)
        {
            result = new NetworkProbe.Measurement(NetworkProbe.Quality.None, "-", Loc.T("Não foi possível medir esta rede."));
        }
        dot.Fill = result.Quality switch
        {
            NetworkProbe.Quality.Good => Brushes.LimeGreen,
            NetworkProbe.Quality.Medium => Brushes.Gold,
            NetworkProbe.Quality.Bad => Brushes.IndianRed,
            _ => Brushes.Gray,
        };
        text.Text = result.Summary;
        option.ToolTip = result.Detail;
    }

    // A linha mostra o nome da rede à esquerda e, à direita, a bolinha de qualidade com o ping.
    private void Describe(RadioButton option, NetworkMode mode)
    {
        var address = Network.FindVpnAddress(mode, _addresses);
        var dot = new Ellipse { Width = 10, Height = 10, Fill = Brushes.Gray, Margin = new Thickness(0, 1, 8, 0) };
        var ping = new TextBlock { Foreground = (Brush)FindResource("Muted") };
        var state = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, ping } };
        DockPanel.SetDock(state, Dock.Right);
        var row = new DockPanel { Width = 340 };
        row.Children.Add(state);
        row.Children.Add(new TextBlock { Text = $"{Network.Name(mode)} ({address?.ToString() ?? Loc.T("não encontrado")})" });
        option.Content = row;
        option.Tag = (dot, ping);
        option.IsEnabled = address is not null;
    }

    private void Confirm()
    {
        Mode = RadminOption.IsChecked == true ? NetworkMode.Radmin
            : TailscaleOption.IsChecked == true ? NetworkMode.Tailscale
            : NetworkMode.Custom;

        if (Mode == NetworkMode.Custom &&
            !(IPAddress.TryParse(CustomAddress, out var ip) && _addresses.Any(a => a.Address.Equals(ip))))
        {
            Dialog.Warn(this, Loc.T("IP inválido"), Loc.T("Informe um endereço IPv4 deste computador."));
            return;
        }
        DialogResult = true;
    }
}
