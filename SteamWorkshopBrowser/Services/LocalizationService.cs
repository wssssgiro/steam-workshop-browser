using System.Collections.Generic;
using System.Windows;

namespace SteamWorkshopBrowser.Services;

public sealed class LocalizationService
{
    private ResourceDictionary? _currentDictionary;
    public string Language { get; private set; } = "ru";

    public event Action? LanguageChanged;

    public void SetLanguage(string language)
    {
        language = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
        var app = Application.Current;
        if (app is null)
        {
            Language = language;
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var old = dictionaries.FirstOrDefault(d =>
            d.Source?.OriginalString.Contains("Strings.", StringComparison.OrdinalIgnoreCase) == true);

        var newDictionary = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Resources/Strings.{language}.xaml", UriKind.Absolute)
        };

        if (old is not null)
        {
            var index = dictionaries.IndexOf(old);
            dictionaries[index] = newDictionary;
        }
        else
        {
            dictionaries.Add(newDictionary);
        }

        _currentDictionary = newDictionary;
        Language = language;
        LanguageChanged?.Invoke();
    }

    public string Get(string key)
    {
        var value = Application.Current?.TryFindResource(key);
        return value as string ?? key;
    }

    public string Format(string key, params object[] args)
    {
        try
        {
            return string.Format(Get(key), args);
        }
        catch
        {
            return Get(key);
        }
    }

    /// <summary>
    /// Форма множественного числа: для русского — One/Few/Many,
    /// для английского — One/Many. Ключи вида <c>Cart_Count_One</c>.
    /// </summary>
    public string FormatPlural(string key, int count)
    {
        string suffix;
        if (string.Equals(Language, "en", StringComparison.OrdinalIgnoreCase))
        {
            suffix = Math.Abs(count) == 1 ? "One" : "Many";
        }
        else
        {
            var mod100 = Math.Abs(count) % 100;
            var mod10 = mod100 % 10;
            suffix = mod100 is >= 11 and <= 14
                ? "Many"
                : mod10 == 1
                    ? "One"
                    : mod10 is >= 2 and <= 4 ? "Few" : "Many";
        }

        var formatKey = key + "_" + suffix;
        var format = Get(formatKey);
        if (string.Equals(format, formatKey, StringComparison.Ordinal))
        {
            formatKey = key + "_Many";
            format = Get(formatKey);
        }

        try
        {
            return string.Format(format, count);
        }
        catch
        {
            return format;
        }
    }

    public Dictionary<string, string> GetJsLabels()
    {
        return new Dictionary<string, string>
        {
            ["add"] = Get("Js_Add"),
            ["added"] = Get("Js_Added"),
            ["addWithDeps"] = Get("Js_AddWithDeps"),
            ["addCollection"] = Get("Js_AddCollection"),
            ["collection"] = Get("Js_Collection"),
            ["required"] = Get("Js_Required"),
            ["inCart"] = Get("Js_InCart"),
            ["toastAdded"] = Get("Js_ToastAdded"),
            ["toastRemoved"] = Get("Js_ToastRemoved"),
            ["toastError"] = Get("Js_ToastError"),
            ["toastCollection"] = Get("Js_ToastCollection"),
            ["openCart"] = Get("Js_OpenCart"),
            ["cart"] = Get("Js_Cart"),
            ["unknownGame"] = Get("Js_UnknownGame"),
            ["preview"] = Get("Js_Preview"),
            ["previewTitle"] = Get("Js_PreviewTitle"),
            ["mirror"] = Get("Js_Mirror"),
            ["mirrorTitle"] = Get("Js_MirrorTitle"),
            ["drawerMirror"] = Get("Js_DrawerMirror"),
            ["drawerClose"] = Get("Js_DrawerClose"),
            ["drawerOpenPage"] = Get("Js_DrawerOpenPage"),
            ["drawerLoading"] = Get("Js_DrawerLoading")
        };
    }
}
