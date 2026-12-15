using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace MTDesk.Ui;

// Ícone na bandeja: com a opção ligada, fechar a janela deixa o programa funcionando.
// Enquanto houver alguém conectado, ele ganha um ponto vermelho e permite desconectar.
public partial class MainWindow
{
    private Forms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _explained;
    private IPAddress? _visitor;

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
                _tray.ShowBalloonTip(3000, Loc.T("MTDesk continua aberto"), Loc.T("Clique no ícone da bandeja para voltar."), Forms.ToolTipIcon.None);
            _explained = true;
        }
        base.OnClosing(e);
    }

    private void ShowVisitor(IPAddress? address)
    {
        _visitor = address;
        UpdateHostHero();
        UpdateTrayIcon();
    }

    private void UpdateTrayIcon()
    {
        if (!_settings.CloseToTray && _visitor is null)
        {
            RemoveTrayIcon();
            return;
        }
        if (_tray is null) CreateTrayIcon();
        _tray!.Text = _visitor is null ? "MTDesk" : Loc.F("MTDesk: acesso remoto ativo ({0})", _visitor);
        _tray.Icon = TrayImage(_visitor is not null);
    }

    private static System.Drawing.Icon TrayImage(bool visited)
    {
        var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
        if (!visited) return icon;
        using var bitmap = icon.ToBitmap();
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            int size = bitmap.Width / 2;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.FillEllipse(System.Drawing.Brushes.Red, bitmap.Width - size, bitmap.Height - size, size - 1, size - 1);
        }
        var handle = bitmap.GetHicon();
        using var temporary = System.Drawing.Icon.FromHandle(handle);
        var copy = (System.Drawing.Icon)temporary.Clone();
        DestroyIcon(handle);
        return copy;
    }

    private void CreateTrayIcon()
    {
        _tray = new Forms.NotifyIcon { Visible = false };
        _tray.Icon = TrayImage(false);
        _tray.Visible = true;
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
        if (_visitor is not null)
            menu.Items.Add(Item("\uE711", Loc.T("Desconectar acesso remoto"), () => _server?.DisconnectSession()));
        menu.Items.Add(Item("", Loc.T("Abrir o MTDesk"), BringUp));
        menu.Items.Add(Item("", Loc.T("Sair"), Exit));
        menu.IsOpen = true;
        // Sem o foco, o menu não se fecha ao clicar fora dele.
        if (PresentationSource.FromVisual(menu) is HwndSource source) SetForegroundWindow(source.Handle);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
