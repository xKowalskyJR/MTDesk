using System.Windows;
using System.Windows.Media;

namespace MTDesk.Ui;

// Avisos e perguntas com a cara do programa, no lugar da caixa padrão do Windows.
public partial class Dialog : Window
{
    private Dialog(Window? owner, string symbol, string color, string heading, string message, string yes, string? no)
    {
        InitializeComponent();
        WindowTheme.DarkTitleBar(this);
        if (owner is { IsVisible: true }) Owner = owner;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;

        Symbol.Text = symbol;
        Badge.Background = (Brush)new BrushConverter().ConvertFromString(color)!;
        Heading.Text = heading;
        Message.Text = message;
        YesButton.Content = yes;
        NoButton.Content = no;
        NoButton.Visibility = no is null ? Visibility.Collapsed : Visibility.Visible;
        YesButton.Click += (_, _) => DialogResult = true;
    }

    public static void Info(Window? owner, string heading, string message) =>
        new Dialog(owner, "", "#3B76F6", heading, message, "OK", null).ShowDialog();

    public static void Warn(Window? owner, string heading, string message) =>
        new Dialog(owner, "", "#D9822B", heading, message, "OK", null).ShowDialog();

    public static bool Confirm(Window? owner, string heading, string message, string yes, string no) =>
        new Dialog(owner, "", "#3B76F6", heading, message, yes, no).ShowDialog() == true;
}
