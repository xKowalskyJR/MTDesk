using System.Net;
using System.Windows;
using System.Windows.Controls;

namespace MTDesk.Ui;

public partial class NetworkWindow : Window
{
    private readonly List<LocalAddress> _addresses;

    public NetworkMode Mode { get; private set; }
    public string CustomAddress => AddressInput.Text.Trim();

    public NetworkWindow(NetworkMode? current, string customAddress, List<LocalAddress> addresses)
    {
        _addresses = addresses;
        InitializeComponent();
        WindowTheme.DarkTitleBar(this);

        Describe(RadminOption, NetworkMode.Radmin);
        Describe(TailscaleOption, NetworkMode.Tailscale);
        AddressInput.Text = customAddress;
        AddressList.Text = "IPs deste PC: " + string.Join(", ", addresses.Select(a => a.Address.ToString()).Distinct());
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

    private void Describe(RadioButton option, NetworkMode mode)
    {
        var address = Network.FindVpnAddress(mode, _addresses);
        option.Content = $"{Network.Name(mode)} ({address?.ToString() ?? "não encontrado"})";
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
            MessageBox.Show(this, "Informe um IPv4 que pertença a este PC.", "MTDesk",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
