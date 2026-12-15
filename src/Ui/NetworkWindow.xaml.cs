using System.Net;
using System.Windows;
using System.Windows.Controls;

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
        _ = Measure(RadminInfo, NetworkMode.Radmin, saved);
        _ = Measure(TailscaleInfo, NetworkMode.Tailscale, saved);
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

    // O teste leva alguns segundos: a janela abre na hora e cada rede preenche a sua linha quando terminar.
    private async Task Measure(TextBlock target, NetworkMode mode, IReadOnlyList<(string Name, string Address)> saved)
    {
        target.Text = Loc.T("Medindo...");
        try { target.Text = await Task.Run(() => NetworkProbe.DescribeAsync(mode, _addresses, saved)); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or System.Net.NetworkInformation.NetworkInformationException)
        {
            target.Text = Loc.T("Não foi possível medir esta rede.");
        }
    }

    private void Describe(RadioButton option, NetworkMode mode)
    {
        var address = Network.FindVpnAddress(mode, _addresses);
        option.Content = $"{Network.Name(mode)} ({address?.ToString() ?? Loc.T("não encontrado")})";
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
