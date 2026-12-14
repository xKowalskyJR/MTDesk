using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace MTDesk.Ui;

// Ícone na bandeja: com a opção ligada, fechar a janela deixa o programa funcionando.
public partial class MainWindow
{
    private Forms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _explained;

    private void InitializeTray()
    {
        TrayCheck.IsChecked = _settings.CloseToTray;
        TrayCheck.Click += (_, _) =>
        {
            _settings.CloseToTray = TrayCheck.IsChecked == true;
            SaveSettings();
            UpdateTrayIcon();
        };
        ExitButton.Click += (_, _) => Exit();
        // Desligando ou saindo do Windows, o programa não pode segurar a sessão.
        Application.Current.SessionEnding += (_, _) => _exiting = true;
        UpdateTrayIcon();
    }

    public void Exit()
    {
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting && _settings.CloseToTray && _tray is not null)
        {
            e.Cancel = true;
            Hide();
            if (!_explained)
                _tray.ShowBalloonTip(3000, "MTDesk continua aberto", "Clique no ícone da bandeja para voltar.", Forms.ToolTipIcon.None);
            _explained = true;
        }
        base.OnClosing(e);
    }

    private void UpdateTrayIcon()
    {
        if (!_settings.CloseToTray)
        {
            RemoveTrayIcon();
            return;
        }
        if (_tray is not null) return;
        _tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "MTDesk",
            Visible = true,
        };
        _tray.MouseUp += (_, e) => Dispatcher.BeginInvoke(() =>
        {
            if (e.Button == Forms.MouseButtons.Left) BringUp();
            else if (e.Button == Forms.MouseButtons.Right) ShowTrayMenu();
        });
    }

    private void RemoveTrayIcon()
    {
        _tray?.Dispose();
        _tray = null;
    }

    private void ShowTrayMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        MenuItem Item(string glyph, string text, Action action)
        {
            var item = new MenuItem
            {
                Header = text,
                Icon = new TextBlock { Style = (Style)FindResource("Glyph"), Text = glyph },
            };
            item.Click += (_, _) => action();
            return item;
        }
        menu.Items.Add(Item("", "Abrir o MTDesk", BringUp));
        menu.Items.Add(Item("", "Sair", Exit));
        menu.IsOpen = true;
        // Sem o foco, o menu não se fecha ao clicar fora dele.
        if (PresentationSource.FromVisual(menu) is HwndSource source) SetForegroundWindow(source.Handle);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}
