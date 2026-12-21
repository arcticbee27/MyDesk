using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace MyDesk;

public enum AppearanceMode
{
    Light,
    Dark,
    System
}

internal sealed class DeskTheme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int ImmersiveDarkTitleBar = 20;
    private readonly string _settingsPath;
    private readonly Application _app;
    private ResourceDictionary? _palette;
    private bool _dark;

    internal AppearanceMode Mode { get; private set; }

    internal DeskTheme(Application app, string settingsPath)
    {
        _app = app;
        _settingsPath = settingsPath;
        Mode = ReadMode();
        Refresh();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => UpdateTitleBar((Window)sender)));
    }

    internal bool Select(AppearanceMode mode)
    {
        if (mode == Mode)
            return true;

        string pendingPath = _settingsPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            File.WriteAllText(pendingPath, mode.ToString());
            File.Move(pendingPath, _settingsPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("Could not save the MyDesk appearance setting. {0}", error.Message);
            return false;
        }

        Mode = mode;
        Refresh();
        return true;
    }

    internal void Refresh()
    {
        bool dark = Mode == AppearanceMode.Dark || (Mode == AppearanceMode.System && ReadSystemDarkMode());
        if (_palette is not null && _dark == dark)
            return;

        string resource = dark ? "ThemeDark.xaml" : "ThemeLight.xaml";
        var palette = new ResourceDictionary { Source = new Uri($"/MyDesk;component/{resource}", UriKind.Relative) };
        var dictionaries = _app.Resources.MergedDictionaries;
        if (_palette is null)
            dictionaries.Add(palette);
        else
            dictionaries[dictionaries.IndexOf(_palette)] = palette;

        _palette = palette;
        _dark = dark;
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

    private AppearanceMode ReadMode()
    {
        try
        {
            return File.ReadAllText(_settingsPath).Trim() switch
            {
                nameof(AppearanceMode.Light) => AppearanceMode.Light,
                nameof(AppearanceMode.Dark) => AppearanceMode.Dark,
                _ => AppearanceMode.System
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return AppearanceMode.System;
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

        int value = _dark ? 1 : 0;
        DwmSetWindowAttribute(handle, ImmersiveDarkTitleBar, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
}
