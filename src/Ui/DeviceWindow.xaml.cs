using System.Windows;
using MTDesk.Client;

namespace MTDesk.Ui;

public partial class DeviceWindow : Window
{
    public DeviceWindow(Device? device = null)
    {
        InitializeComponent();
        WindowTheme.DarkTitleBar(this);
        Title = device is null ? "Adicionar PC" : "Editar PC";
        if (device is not null)
        {
            NameInput.Text = device.Name;
            AddressInput.Text = device.Address;
            PasswordInput.Password = Storage.Unprotect(device.ProtectedPassword);
        }
        SaveButton.Click += (_, _) => Confirm();
        Loaded += (_, _) => NameInput.Focus();
    }

    public void CopyTo(Device device)
    {
        device.Address = AddressInput.Text.Trim();
        device.Name = NameInput.Text.Trim() is { Length: > 0 } name ? name : device.Address;
        device.ProtectedPassword = Storage.Protect(PasswordInput.Password);
    }

    private void Confirm()
    {
        if (AddressInput.Text.Trim().Length == 0 || PasswordInput.Password.Length == 0)
        {
            MessageBox.Show(this, "Preencha o IP e a senha.", "MTDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
