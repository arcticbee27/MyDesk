using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Windows;

namespace MyDesk;

public enum AppLanguage
{
    System,
    Chinese,
    English
}

internal static class Loc
{
    private static volatile IReadOnlyDictionary<string, string> _strings = new Dictionary<string, string>(StringComparer.Ordinal);
    private static volatile bool _isEnglish;

    internal static bool IsEnglish => _isEnglish;

    internal static void ApplySnapshot(IReadOnlyDictionary<string, string> strings, bool isEnglish)
    {
        _strings = strings;
        _isEnglish = isEnglish;
    }

    internal static string Get(string key) =>
        _strings.TryGetValue(key, out string? value) ? value : key;

    internal static string Format(string key, params object?[] args)
    {
        string template = Get(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    internal static string Plural(string oneKey, string otherKey, int count, params object?[] extraArgs)
    {
        string key = count == 1 ? oneKey : otherKey;
        if (extraArgs.Length == 0)
        {
            return Format(key, count);
        }

        object?[] args = new object?[extraArgs.Length + 1];
        args[0] = count;
        Array.Copy(extraArgs, 0, args, 1, extraArgs.Length);
        return Format(key, args);
    }
}

internal sealed class DeskLanguage
{
    private static readonly CultureInfo InitialSystemUICulture = CultureInfo.CurrentUICulture;

    private readonly string _settingsPath;
    private readonly Application _app;
    private ResourceDictionary? _languageDictionary;
    private string? _appliedCultureName;

    internal AppLanguage Mode { get; private set; }
    internal bool IsEnglish => string.Equals(_appliedCultureName, "en-US", StringComparison.OrdinalIgnoreCase);

    internal event EventHandler? LanguageChanged;

    internal DeskLanguage(Application app, string settingsPath)
    {
        _app = app;
        _settingsPath = settingsPath;
        Mode = ReadSetting();
        Refresh(notify: false);
    }

    internal bool Select(AppLanguage mode)
    {
        if (mode == Mode)
        {
            return true;
        }

        if (!SaveSetting(mode))
        {
            return false;
        }

        Mode = mode;
        Refresh(notify: true);
        return true;
    }

    internal void Refresh(bool notify = true)
    {
        string cultureName = ResolveCultureName(Mode);
        if (_languageDictionary is not null &&
            string.Equals(_appliedCultureName, cultureName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string resourcePath = $"Localization/Strings.{cultureName}.xaml";
        var dict = new ResourceDictionary
        {
            Source = new Uri($"/MyDesk;component/{resourcePath}", UriKind.Relative)
        };

        var dictionaries = _app.Resources.MergedDictionaries;
        if (_languageDictionary is null)
        {
            dictionaries.Add(dict);
        }
        else
        {
            int index = dictionaries.IndexOf(_languageDictionary);
            if (index >= 0)
            {
                dictionaries[index] = dict;
            }
            else
            {
                dictionaries.Add(dict);
            }
        }

        _languageDictionary = dict;
        _appliedCultureName = cultureName;

        var snapshot = new Dictionary<string, string>(dict.Count, StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in dict)
        {
            if (entry.Key is string key && entry.Value is string value)
            {
                snapshot[key] = value;
            }
        }

        bool isEnglish = string.Equals(cultureName, "en-US", StringComparison.OrdinalIgnoreCase);
        Loc.ApplySnapshot(snapshot, isEnglish);

        try
        {
            var uiCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.DefaultThreadCurrentUICulture = uiCulture;
            Thread.CurrentThread.CurrentUICulture = uiCulture;
        }
        catch (CultureNotFoundException)
        {
        }

        if (notify)
        {
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal static string ResolveCultureName(AppLanguage mode) => mode switch
    {
        AppLanguage.Chinese => "zh-CN",
        AppLanguage.English => "en-US",
        _ => InitialSystemUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh-CN"
            : "en-US"
    };

    private bool SaveSetting(AppLanguage mode)
    {
        string pendingPath = _settingsPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            File.WriteAllText(pendingPath, mode.ToString());
            File.Move(pendingPath, _settingsPath, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("Could not save the MyDesk language setting. {0}", error.Message);
            return false;
        }
    }

    private AppLanguage ReadSetting()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return AppLanguage.System;
            }

            string text = File.ReadAllText(_settingsPath).Trim();
            return text switch
            {
                nameof(AppLanguage.Chinese) => AppLanguage.Chinese,
                nameof(AppLanguage.English) => AppLanguage.English,
                _ => AppLanguage.System
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return AppLanguage.System;
        }
    }
}
