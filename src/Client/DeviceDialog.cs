namespace MTDesk.Client;

public sealed class DeviceDialog : Form
{
    private readonly TextBox _name = new() { Width = 260, PlaceholderText = "Nome do PC" };
    private readonly TextBox _address = new() { Width = 260, PlaceholderText = "26.x.x.x ou 100.x.x.x" };
    private readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535, Value = Protocol.DefaultPort, Width = 100 };
    private readonly TextBox _password = new() { Width = 260, UseSystemPasswordChar = true };

    public DeviceDialog(Device? device = null)
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.75f);
        Text = device is null ? "Adicionar PC" : "Editar PC";
        Icon = AppIcon.Value;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(290, 300);

        if (device is not null)
        {
            _name.Text = device.Name;
            _address.Text = device.Address;
            _port.Value = Math.Clamp(device.Port, 1, 65535);
            _password.Text = Storage.Unprotect(device.ProtectedPassword);
        }

        var save = new Button { Text = "Salvar", AutoSize = true };
        var cancel = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) => Confirm();
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange([save, cancel]);

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(12),
        };
        panel.Controls.AddRange([
            Caption("Nome"), _name,
            Caption("IP do PC"), _address,
            Caption("Porta"), _port,
            Caption("Senha"), _password,
            buttons,
        ]);
        Controls.Add(panel);
        AcceptButton = save;
        CancelButton = cancel;
    }

    public void CopyTo(Device device)
    {
        device.Address = _address.Text.Trim();
        device.Name = _name.Text.Trim() is { Length: > 0 } name ? name : device.Address;
        device.Port = (int)_port.Value;
        device.ProtectedPassword = Storage.Protect(_password.Text);
    }

    private void Confirm()
    {
        if (_address.Text.Trim().Length == 0 || _password.Text.Length == 0)
        {
            MessageBox.Show(this, "Preencha o IP e a senha.", "MTDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
    }

    private static Label Caption(string text) => new() { AutoSize = true, Text = text, Margin = new Padding(3, 6, 3, 0) };
}
