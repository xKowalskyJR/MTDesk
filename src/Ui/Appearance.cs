using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace MTDesk.Ui;

// Texto traduzido no XAML, atualizado na hora quando o idioma muda: {ui:Tr 'Texto em português'}.
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) =>
        new Binding(nameof(Loc.English)) { Source = Loc.Current, Converter = Translator.Instance, ConverterParameter = key }
            .ProvideValue(services);

    private sealed class Translator : IValueConverter
    {
        public static readonly Translator Instance = new();

        public object Convert(object value, Type type, object parameter, CultureInfo culture) => Loc.T((string)parameter);

        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}

public static class Appearance
{
    private static readonly (string Key, string Dark, string Light)[] Colors =
    [
        ("Background", "#0F1012", "#EEF0F4"),
        ("Surface", "#18191D", "#FFFFFF"),
        ("SurfaceHover", "#25272D", "#E6E9EF"),
        ("Border", "#2C2F36", "#D8DCE4"),
        ("Text", "#E8EAF0", "#1B1E25"),
        ("Muted", "#8D93A1", "#626979"),
        ("Accent", "#3B76F6", "#2F6BEB"),
        ("AccentHover", "#5B8EFF", "#4A80F0"),
    ];

    public static void Apply(bool light)
    {
        foreach (var (key, dark, bright) in Colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark));
            brush.Freeze();
            Application.Current.Resources[key] = brush;
        }
    }
}
