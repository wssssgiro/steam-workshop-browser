using System.Windows;
using System.Windows.Media;
using SteamWorkshopBrowser.Services;
using Application = System.Windows.Application;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Переключение светлой/тёмной темы путём замены кистей палитры в ресурсах приложения.
/// </summary>
public static class ThemeService
{
    // Тёмная палитра (по умолчанию, как в Styles.xaml).
    private static readonly (string Key, Color Color)[] Dark =
    {
        ("Bg.Window", FromHex("#0E1218")),
        ("Bg.Panel", FromHex("#151C25")),
        ("Bg.Panel2", FromHex("#1C2531")),
        ("Bg.Hover", FromHex("#243140")),
        ("Bg.Input", FromHex("#10161E")),
        ("Accent", FromHex("#66C0F4")),
        ("Accent.Hover", FromHex("#8AD4FF")),
        ("Accent.Dark", FromHex("#2A475E")),
        ("Text.Primary", FromHex("#E7EEF6")),
        ("Text.Secondary", FromHex("#98A8B8")),
        ("Text.Muted", FromHex("#6C7A89")),
        ("Border", FromHex("#2A3644")),
        ("Border.Light", FromHex("#3A4A5C")),
        ("Danger", FromHex("#E06C6C")),
        ("Success", FromHex("#6FCF97")),
        ("Warning", FromHex("#F2C94C")),
    };

    // Светлая палитра.
    private static readonly (string Key, Color Color)[] Light =
    {
        ("Bg.Window", FromHex("#F4F6F9")),
        ("Bg.Panel", FromHex("#FFFFFF")),
        ("Bg.Panel2", FromHex("#E9EDF2")),
        ("Bg.Hover", FromHex("#DCE3EB")),
        ("Bg.Input", FromHex("#FFFFFF")),
        ("Accent", FromHex("#1A7AB8")),
        ("Accent.Hover", FromHex("#16608F")),
        ("Accent.Dark", FromHex("#C7DFEF")),
        ("Text.Primary", FromHex("#1B2430")),
        ("Text.Secondary", FromHex("#4A5866")),
        ("Text.Muted", FromHex("#7A8896")),
        ("Border", FromHex("#C4CFDA")),
        ("Border.Light", FromHex("#AAB8C6")),
        ("Danger", FromHex("#C0392B")),
        ("Success", FromHex("#27AE60")),
        ("Warning", FromHex("#C88A00")),
    };

    public static void Apply(string? theme)
    {
        var palette = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? Light : Dark;
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        foreach (var (key, color) in palette)
        {
            // Кисти из Styles.xaml раздаются элементам через {StaticResource ...}:
            // ссылка запоминается на конкретный объект, поэтому подменять запись
            // в словаре бесполезно — нужно менять Color у той же самой кисти.
            if (app.TryFindResource(key) is SolidColorBrush brush && !brush.IsFrozen)
            {
                brush.Color = color;
                continue;
            }

            var replacement = new SolidColorBrush(color);
            replacement.Freeze();

            var dicts = app.Resources.MergedDictionaries;
            var target = dicts.FirstOrDefault(d => d.Source?.OriginalString.Contains("Styles.xaml") == true);
            (target ?? app.Resources)[key] = replacement;
        }
    }

    private static Color FromHex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>Диагностика: сколько кистей палитры заморожено (для них мутация цвета невозможна).</summary>
    public static (int Total, int Frozen) InspectPalette()
    {
        var app = Application.Current;
        if (app is null)
        {
            return (0, 0);
        }

        var total = 0;
        var frozen = 0;
        foreach (var (key, _) in Dark)
        {
            if (app.TryFindResource(key) is SolidColorBrush brush)
            {
                total++;
                if (brush.IsFrozen)
                {
                    frozen++;
                }
            }
        }

        return (total, frozen);
    }
}
