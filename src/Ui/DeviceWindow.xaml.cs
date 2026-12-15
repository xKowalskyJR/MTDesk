using System.Windows;
using MTDesk.Client;

namespace MTDesk.Ui;

public partial class DeviceWindow : Window
{
    public DeviceWindow(Device? device = null)
    {
        InitializeComponent();
        Title = Loc.T(device is null ? "Adicionar computador" : "Editar computador");
        PortInput.Text = (device?.Port ?? Protocol.DefaultPort).ToString();
        if (device is not null)
        {
            NameInput.Text = device.Name;
            AddressInput.Text = device.Address;
            PasswordInput.Password = Storage.Unprotect(device.ProtectedPassword);
        }
        Heading.Text = Title;
        SaveButton.Click += (_, _) => Confirm();
        TestButton.Click += async (_, _) => await TestAsync();
        Loaded += (_, _) => NameInput.Focus();
    }

    // Só vê se a porta responde; a senha não é enviada.
    private async Task TestAsync()
    {
        var address = AddressInput.Text.Trim();
        if (address.Length == 0 || !int.TryParse(PortInput.Text, out int port) || port is < 1 or > 65535)
        {
            TestResult.Foreground = System.Windows.Media.Brushes.Orange;
            TestResult.Text = Loc.T("Informe o endereço e a porta.");
            return;
        }
        TestButton.IsEnabled = false;
        TestResult.Foreground = (System.Windows.Media.Brush)FindResource("Muted");
        TestResult.Text = Loc.T("Testando...");
        var status = await DeviceProbe.CheckAsync(address, port);
        bool online = status == DeviceStatus.Online;
        TestResult.Foreground = online ? System.Windows.Media.Brushes.LimeGreen : System.Windows.Media.Brushes.IndianRed;
        TestResult.Text = Loc.T(online ? "O computador respondeu." : "Sem resposta.");
        TestButton.IsEnabled = true;
    }

    public void CopyTo(Device device)
    {
        device.Address = AddressInput.Text.Trim();
        device.Name = NameInput.Text.Trim() is { Length: > 0 } name ? name : device.Address;
        device.ProtectedPassword = Storage.Protect(PasswordInput.Password);
        device.Port = int.Parse(PortInput.Text);
    }

    private void Confirm()
    {
        if (AddressInput.Text.Trim().Length == 0 || PasswordInput.Password.Length == 0)
        {
            Dialog.Warn(this, Loc.T("Campos obrigatórios"), Loc.T("Informe o endereço IP e a senha."));
            return;
        }
        if (!int.TryParse(PortInput.Text, out int port) || port is < 1 or > 65535)
        {
            Dialog.Warn(this, Loc.T("Porta inválida"), Loc.T("Use um número de 1 a 65535."));
            return;
        }
        DialogResult = true;
    }
}
