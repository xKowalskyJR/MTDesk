using System.Net;

namespace MTDesk;

public sealed class NetworkDialog : Form
{
    private readonly RadioButton _radmin;
    private readonly RadioButton _tailscale;
    private readonly RadioButton _custom = new() { Text = "Outra rede (informar meu IP)", AutoSize = true };
    private readonly ComboBox _address = new() { Width = 300, Margin = new Padding(22, 3, 3, 3) };
    private readonly List<LocalAddress> _addresses;

    public NetworkMode Mode { get; private set; }
    public string CustomAddress => _address.Text.Trim();

    public NetworkDialog(NetworkMode? current, string customAddress, List<LocalAddress> addresses)
    {
        _addresses = addresses;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.75f);
        Text = "Rede";
        Icon = AppIcon.Value;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(360, 230);

        _radmin = VpnOption(NetworkMode.Radmin);
        _tailscale = VpnOption(NetworkMode.Tailscale);

        _address.Items.AddRange(_addresses.Select(a => (object)a.Address.ToString()).ToArray());
        _address.Text = customAddress;
        _custom.CheckedChanged += (_, _) => _address.Enabled = _custom.Checked;
        _address.Enabled = false;

        var selected = current switch
        {
            NetworkMode.Radmin when _radmin.Enabled => _radmin,
            NetworkMode.Tailscale when _tailscale.Enabled => _tailscale,
            NetworkMode.Custom => _custom,
            _ => _radmin.Enabled ? _radmin : _tailscale.Enabled ? _tailscale : _custom,
        };
        selected.Checked = true;

        var ok = new Button { Text = "Continuar", AutoSize = true, Margin = new Padding(3, 14, 3, 3) };
        ok.Click += (_, _) => Confirm();

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(16),
        };
        panel.Controls.AddRange([
            new Label { Text = "Por qual rede este PC vai receber conexões?", AutoSize = true, Margin = new Padding(3, 0, 3, 10) },
            _radmin, _tailscale, _custom, _address, ok,
        ]);
        Controls.Add(panel);
        AcceptButton = ok;
    }

    private RadioButton VpnOption(NetworkMode mode)
    {
        var address = Network.FindVpnAddress(mode, _addresses);
        return new RadioButton
        {
            Text = $"{Network.Name(mode)} ({address?.ToString() ?? "não encontrado"})",
            Enabled = address is not null,
            AutoSize = true,
        };
    }

    private void Confirm()
    {
        Mode = _radmin.Checked ? NetworkMode.Radmin : _tailscale.Checked ? NetworkMode.Tailscale : NetworkMode.Custom;

        if (Mode == NetworkMode.Custom &&
            !(IPAddress.TryParse(CustomAddress, out var ip) && _addresses.Any(a => a.Address.Equals(ip))))
        {
            MessageBox.Show(this, "Informe um IPv4 que pertença a este PC.", "MTDesk",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
    }
}
