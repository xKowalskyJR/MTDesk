using System.Windows;
using System.Windows.Input;

namespace MTDesk.Ui;

// Botões da barra de título própria.
public static class WindowTheme
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        Bind(SystemCommands.MinimizeWindowCommand, SystemCommands.MinimizeWindow);
        Bind(SystemCommands.CloseWindowCommand, SystemCommands.CloseWindow);
        Bind(SystemCommands.MaximizeWindowCommand, window =>
        {
            if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
            else SystemCommands.MaximizeWindow(window);
        });
        // Sem isto, janelas que se ajustam ao conteúdo nascem com sobra por causa da barra própria.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window { SizeToContent: not SizeToContent.Manual } window) window.InvalidateMeasure();
            }));
    }

    private static void Bind(ICommand command, Action<Window> action) =>
        CommandManager.RegisterClassCommandBinding(typeof(Window),
            new CommandBinding(command, (sender, _) => action((Window)sender)));
}
