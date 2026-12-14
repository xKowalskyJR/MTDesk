using System.ComponentModel;
using System.Windows;

namespace MTDesk.Ui;

// Devolve true quando a versão nova foi instalada e o programa precisa reiniciar.
public partial class UpdateWindow : Window
{
    private bool _installing;

    public UpdateWindow(Updater updater, Release release)
    {
        InitializeComponent();
        Message.Text = Loc.F("Versão {0} disponível. Versão instalada: {1}.", release.Version, Updater.CurrentVersion);
        UpdateButton.Click += async (_, _) => await InstallAsync(updater, release);
    }

    // Fechar no meio da troca do executável deixaria a atualização pela metade.
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = _installing;
        base.OnClosing(e);
    }

    private async Task InstallAsync(Updater updater, Release release)
    {
        _installing = true;
        Buttons.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        Heading.Text = Loc.T("Atualizando...");

        var progress = new Progress<(long Done, long? Total)>(p =>
        {
            const double MB = 1024 * 1024;
            Progress.IsIndeterminate = p.Total is null;
            if (p.Total is > 0) Progress.Value = 100.0 * p.Done / p.Total.Value;
            ProgressText.Text = p.Total is null ? Loc.F("Baixando {0:F0} MB", p.Done / MB)
                : p.Done < p.Total ? Loc.F("Baixando {0:F0} de {1:F0} MB", p.Done / MB, p.Total / MB)
                : Loc.T("Verificando a assinatura e instalando...");
        });
        try
        {
            await Task.Run(() => updater.InstallAsync(release, Environment.ProcessPath!, progress));
            _installing = false;
            DialogResult = true;
        }
        catch (Exception e) when (Updater.IsExpected(e))
        {
            _installing = false;
            Heading.Text = Loc.T("Não foi possível atualizar");
            Message.Text = e.Message;
            ProgressPanel.Visibility = Visibility.Collapsed;
            Buttons.Visibility = Visibility.Visible;
            UpdateButton.Content = Loc.T("Tentar novamente");
            LaterButton.Content = Loc.T("Fechar");
        }
    }
}
