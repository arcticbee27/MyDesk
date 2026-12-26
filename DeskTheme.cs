using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace MyDesk;

public enum AppearanceMode
{
    Light,
    Dark,
    System
}

public enum ThemePalette
{
    Cobalt,
    Glacier,
    Botanical,
    Sunset
}

internal sealed class DeskTheme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int ImmersiveDarkTitleBar = 20;
    private const int CaptionColorAttribute = 35;
    private const int TextColorAttribute = 36;

    private readonly string _settingsPath;
    private readonly Application _app;
    private ResourceDictionary? _paletteDictionary;
    private bool _dark;
    private ThemePalette _appliedPalette;

    internal AppearanceMode Mode { get; private set; }
    internal ThemePalette Palette { get; private set; }
    internal bool IsDark => _dark;

    internal DeskTheme(Application app, string settingsPath)
    {
        _app = app;
        _settingsPath = settingsPath;
        (Mode, Palette) = ReadSettings();
        Refresh();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => UpdateTitleBar((Window)sender)));
    }

    internal bool Select(AppearanceMode mode)
    {
        if (mode == Mode)
            return true;

        if (!SaveSettings(mode, Palette))
            return false;

        Mode = mode;
        Refresh();
        return true;
    }

    internal bool SelectPalette(ThemePalette palette)
    {
        if (palette == Palette)
            return true;

        if (!SaveSettings(Mode, palette))
            return false;

        Palette = palette;
        Refresh();
        return true;
    }

    internal void Refresh()
    {
        bool dark = Mode == AppearanceMode.Dark || (Mode == AppearanceMode.System && ReadSystemDarkMode());
        if (_paletteDictionary is not null && _dark == dark && _appliedPalette == Palette)
            return;

        string resource = ResolveResourcePath(Palette, dark);
        var paletteDict = new ResourceDictionary { Source = new Uri($"/MyDesk;component/{resource}", UriKind.Relative) };
        var dictionaries = _app.Resources.MergedDictionaries;
        if (_paletteDictionary is null)
            dictionaries.Add(paletteDict);
        else
            dictionaries[dictionaries.IndexOf(_paletteDictionary)] = paletteDict;

        _paletteDictionary = paletteDict;
        _dark = dark;
        _appliedPalette = Palette;

        foreach (Window window in _app.Windows)
        {
            UpdateTitleBar(window);
            if (window is MainWindow main)
            {
                foreach (var pane in main.Panes)
                {
                    pane.RefreshInstantEditorTheme();
                }
            }
        }
    }

    private static string ResolveResourcePath(ThemePalette palette, bool dark)
    {
        string prefix = palette switch
        {
            ThemePalette.Glacier => "Glacier",
            ThemePalette.Botanical => "Botanical",
            ThemePalette.Sunset => "Sunset",
            _ => "Cobalt"
        };
        return $"Themes/{prefix}{(dark ? "Dark" : "Light")}.xaml";
    }

    private bool SaveSettings(AppearanceMode mode, ThemePalette palette)
    {
        string pendingPath = _settingsPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            File.WriteAllText(pendingPath, $"{mode}\n{palette}");
            File.Move(pendingPath, _settingsPath, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("Could not save the MyDesk appearance setting. {0}", error.Message);
            return false;
        }
    }

    private (AppearanceMode Mode, ThemePalette Palette) ReadSettings()
    {
        try
        {
            string[] lines = File.ReadAllLines(_settingsPath);
            string modeLine = lines.Length > 0 ? lines[0].Trim() : string.Empty;
            string paletteLine = lines.Length > 1 ? lines[1].Trim() : string.Empty;

            AppearanceMode mode = modeLine switch
            {
                nameof(AppearanceMode.Dark) => AppearanceMode.Dark,
                nameof(AppearanceMode.System) => AppearanceMode.System,
                _ => AppearanceMode.Light
            };

            ThemePalette palette = paletteLine switch
            {
                nameof(ThemePalette.Glacier) => ThemePalette.Glacier,
                nameof(ThemePalette.Botanical) => ThemePalette.Botanical,
                nameof(ThemePalette.Sunset) => ThemePalette.Sunset,
                _ => ThemePalette.Cobalt
            };

            return (mode, palette);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return (AppearanceMode.Light, ThemePalette.Cobalt);
        }
    }

    private static bool ReadSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private void UpdateTitleBar(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        int darkValue = _dark ? 1 : 0;
        DwmSetWindowAttribute(handle, ImmersiveDarkTitleBar, ref darkValue, sizeof(int));

        // Blend native Windows 11 title bar seamlessly into the active theme canvas.
        if (_app.TryFindResource("Page") is SolidColorBrush pageBrush)
        {
            int captionColorRef = ToColorRef(pageBrush.Color);
            DwmSetWindowAttribute(handle, CaptionColorAttribute, ref captionColorRef, sizeof(int));
        }

        if (_app.TryFindResource("Ink") is SolidColorBrush inkBrush)
        {
            int textColorRef = ToColorRef(inkBrush.Color);
            DwmSetWindowAttribute(handle, TextColorAttribute, ref textColorRef, sizeof(int));
        }
    }

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
}
