using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace MyDesk;

public partial class SettingsPage : UserControl
{
    private static DeskTheme Theme => ((App)Application.Current).Theme;
    private static DeskLanguage AppLang => ((App)Application.Current).Language;
    private bool _storageBusy;
    private string? _legacyPath;

    public SettingsPage() => InitializeComponent();

    internal void FocusSelectedMode()
    {
        SaveError.Visibility = Visibility.Collapsed;
        LanguageSaveError.Visibility = Visibility.Collapsed;
        ClearStorageFeedback();
        SyncDefaultEditModeSelection();
        SyncCoursewareJumpSideSelection();
        RefreshStorageSection();
        SyncPaletteSelection();
        SyncLanguageSelection();
        UpdateAppearancePreviewBrushes();
        SyncSelection().Focus();
    }

    internal void RefreshLocalizedStrings()
    {
        SyncLanguageSelection();
        ClearStorageFeedback();
        RefreshStorageSection();
    }

    internal void RefreshStorageSection()
    {
        if (Window.GetWindow(this) is not MainWindow host)
        {
            return;
        }

        var settings = host.StorageSettings;
        string currentRoot = host.Library.Root;
        bool isCustom = settings.IsCustom;

        StoragePathBox.Text = currentRoot;
        StoragePathBox.ToolTip = currentRoot;

        StorageModeBadgeText.Text = isCustom
            ? Loc.Get("Str_Settings_BadgeCustom")
            : Loc.Get("Str_Settings_BadgeDefault");
        StorageModeBadge.SetResourceReference(
            Border.BackgroundProperty,
            isCustom ? "ControlSelected" : "RaisedPanel");
        StorageModeBadgeText.SetResourceReference(
            TextBlock.ForegroundProperty,
            isCustom ? "Accent" : "Muted");

        StorageHintText.Text = Loc.Format("Str_Settings_StorageHintFormat", settings.DefaultRoot);

        ResetDefaultLocationButton.IsEnabled = !_storageBusy && isCustom;
        MigrateLibraryButton.IsEnabled = !_storageBusy;
        ChangeLocationButton.IsEnabled = !_storageBusy;
        OpenStorageFolderButton.IsEnabled = !_storageBusy;

        _legacyPath = settings.GetMigratableLegacyPath(AppContext.BaseDirectory);
        if (_legacyPath is not null)
        {
            LegacyLibraryPathText.Text = Loc.Format("Str_Settings_LegacyBannerDescFormat", _legacyPath);
            LegacyLibraryBanner.Visibility = Visibility.Visible;
        }
        else
        {
            LegacyLibraryBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void SyncDefaultEditModeSelection()
    {
        var defaultMode = (Window.GetWindow(this) as MainWindow)?.DocumentStates.DefaultEditMode
            ?? MarkdownEditMode.SplitPreview;
        RadioButton modeCard = defaultMode switch
        {
            MarkdownEditMode.InstantRender => DefaultModeInstant,
            MarkdownEditMode.Source => DefaultModeSource,
            _ => DefaultModeSplit
        };
        modeCard.IsChecked = true;
    }

    private void DefaultEditMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: MarkdownEditMode mode } &&
            Window.GetWindow(this) is MainWindow host)
        {
            host.DocumentStates.DefaultEditMode = mode;
        }
    }

    private void SyncCoursewareJumpSideSelection()
    {
        var states = (Window.GetWindow(this) as MainWindow)?.DocumentStates;
        var coursewareSide = states?.CoursewareJumpSide ?? SplitPaneSide.Left;
        var noteSide = states?.NoteJumpSide ?? SplitPaneSide.Right;

        CoursewareJumpLeft.IsChecked = coursewareSide == SplitPaneSide.Left;
        CoursewareJumpRight.IsChecked = coursewareSide == SplitPaneSide.Right;
        NoteJumpLeft.IsChecked = noteSide == SplitPaneSide.Left;
        NoteJumpRight.IsChecked = noteSide == SplitPaneSide.Right;
    }

    private void CoursewareJumpSide_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: SplitPaneSide side } &&
            Window.GetWindow(this) is MainWindow host)
        {
            host.DocumentStates.CoursewareJumpSide = side;
            host.RefreshJumpSideVisuals();
        }
    }

    private void NoteJumpSide_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: SplitPaneSide side } &&
            Window.GetWindow(this) is MainWindow host)
        {
            host.DocumentStates.NoteJumpSide = side;
            host.RefreshJumpSideVisuals();
        }
    }

    private RadioButton SyncSelection()
    {
        RadioButton card = Theme.Mode switch
        {
            AppearanceMode.Light => LightMode,
            AppearanceMode.Dark => DarkMode,
            _ => SystemMode
        };
        card.IsChecked = true;
        return card;
    }

    private void SyncPaletteSelection()
    {
        RadioButton card = Theme.Palette switch
        {
            ThemePalette.Glacier => PaletteGlacier,
            ThemePalette.Botanical => PaletteBotanical,
            ThemePalette.Sunset => PaletteSunset,
            _ => PaletteCobalt
        };
        card.IsChecked = true;
    }

    private void UpdateAppearancePreviewBrushes()
    {
        var (lightBg, darkBg, lightAccent, darkAccent) = Theme.Palette switch
        {
            ThemePalette.Glacier => ("#F2F6F9", "#0B111A", "#0891B2", "#22D3EE"),
            ThemePalette.Botanical => ("#F5F2EB", "#121614", "#0D9488", "#2DD4BF"),
            ThemePalette.Sunset => ("#F7F4F1", "#121012", "#EA583C", "#FF6B57"),
            _ => ("#F1F5FA", "#0D1320", "#2563EB", "#4F8BFF")
        };

        Resources["LightPreview"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(lightBg));
        Resources["DarkPreview"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkBg));
        Resources["PreviewLightDesk"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(lightAccent));
        Resources["PreviewDarkDesk"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(darkAccent));
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        var card = (RadioButton)sender;
        bool saved = Theme.Select((AppearanceMode)card.Tag);
        SaveError.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        if (!saved)
            SyncSelection();
    }

    private void SyncLanguageSelection()
    {
        RadioButton card = AppLang.Mode switch
        {
            AppLanguage.Chinese => LanguageChinese,
            AppLanguage.English => LanguageEnglish,
            _ => LanguageSystem
        };
        card.IsChecked = true;
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var card = (RadioButton)sender;
        bool saved = AppLang.Select((AppLanguage)card.Tag);
        LanguageSaveError.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        if (!saved)
        {
            SyncLanguageSelection();
        }
    }

    private void Palette_Click(object sender, RoutedEventArgs e)
    {
        var card = (RadioButton)sender;
        bool saved = Theme.SelectPalette((ThemePalette)card.Tag);
        SaveError.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        if (saved)
            UpdateAppearancePreviewBrushes();
        else
            SyncPaletteSelection();
    }

    private void OpenStorageFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not MainWindow host)
        {
            return;
        }

        ClearStorageFeedback();
        string path = host.Library.Root;
        try
        {
            Directory.CreateDirectory(path);
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add(path);
            using var process = Process.Start(start);
        }
        catch (Exception error) when (error is Win32Exception || IsStorageError(error))
        {
            ShowStorageFeedback(Loc.Format("Str_Settings_OpenFolderErrorFormat", error.Message), isError: true);
        }
    }

    private async void ChangeLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_storageBusy || Window.GetWindow(this) is not MainWindow host)
        {
            return;
        }

        ClearStorageFeedback();
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Get("Str_Settings_SelectStorageTitle"),
            InitialDirectory = ResolveInitialFolder(host.Library.Root)
        };
        if (dialog.ShowDialog(host) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        string selected;
        try
        {
            selected = LibraryStorageSettings.ValidateDirectoryForSwitch(dialog.FolderName);
        }
        catch (Exception error) when (IsStorageError(error))
        {
            ConfirmDialog.ShowNotice(host, Loc.Get("Str_Settings_CannotChangeStorageTitle"), error.Message, isError: true);
            return;
        }

        if (NoteLibrary.SamePath(selected, host.Library.Root))
        {
            ShowStorageFeedback(Loc.Get("Str_Settings_AlreadyCurrentStorage"), isError: false);
            return;
        }

        bool confirmed = ConfirmDialog.Show(
            host,
            Loc.Get("Str_Settings_ChangeStorageConfirmTitle"),
            Loc.Format("Str_Settings_ChangeStorageConfirmMsgFormat", selected),
            confirmText: Loc.Get("Str_Settings_SwitchLocationBtn"),
            tone: ConfirmDialogTone.Question);
        if (!confirmed)
        {
            return;
        }

        SetStorageBusy(true);
        try
        {
            bool switched = await host.SwitchLibraryLocationAsync(selected);
            RefreshStorageSection();
            if (switched)
            {
                ShowStorageFeedback(Loc.Format("Str_Settings_SwitchedLocationFormat", host.Library.Root), isError: false);
            }
        }
        catch (Exception error) when (IsStorageError(error))
        {
            RefreshStorageSection();
            ConfirmDialog.ShowNotice(host, Loc.Get("Str_Settings_ChangeStorageFailedTitle"), error.Message, isError: true);
        }
        finally
        {
            SetStorageBusy(false);
        }
    }

    private async void ResetDefaultLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_storageBusy || Window.GetWindow(this) is not MainWindow host || !host.StorageSettings.IsCustom)
        {
            return;
        }

        ClearStorageFeedback();
        string defaultRoot = host.StorageSettings.DefaultRoot;
        bool currentHasContent = Directory.Exists(host.Library.Root) &&
            LibraryStorageSettings.HasAnyEntries(host.Library.Root);
        bool defaultIsEmpty = !Directory.Exists(defaultRoot) ||
            !LibraryStorageSettings.HasAnyEntries(defaultRoot);

        if (currentHasContent && defaultIsEmpty)
        {
            var choice = ConfirmDialog.ShowThreeWay(
                host,
                Loc.Get("Str_Settings_ResetDefaultTitle"),
                Loc.Format("Str_Settings_ResetDefaultThreeWayMsgFormat", defaultRoot),
                primaryText: Loc.Get("Str_Settings_MigrateAndResetBtn"),
                secondaryText: Loc.Get("Str_Settings_SwitchOnlyResetBtn"),
                cancelText: Loc.Get("Str_Common_Cancel"),
                tone: ConfirmDialogTone.Question);

            if (choice == ConfirmDialogResult.Primary)
            {
                await MigrateCurrentLibraryToAsync(host, defaultRoot);
                return;
            }

            if (choice != ConfirmDialogResult.Secondary)
            {
                return;
            }
        }
        else
        {
            bool confirmed = ConfirmDialog.Show(
                host,
                Loc.Get("Str_Settings_ResetDefaultTitle"),
                Loc.Format("Str_Settings_ResetConfirmMsgFormat", defaultRoot),
                confirmText: Loc.Get("Str_Settings_ResetDefaultBtn"),
                tone: ConfirmDialogTone.Question);
            if (!confirmed)
            {
                return;
            }
        }

        SetStorageBusy(true);
        try
        {
            bool switched = await host.SwitchLibraryLocationAsync(null);
            RefreshStorageSection();
            if (switched)
            {
                ShowStorageFeedback(Loc.Format("Str_Settings_ResetDoneFormat", host.Library.Root), isError: false);
            }
        }
        catch (Exception error) when (IsStorageError(error))
        {
            RefreshStorageSection();
            ConfirmDialog.ShowNotice(host, Loc.Get("Str_Settings_ResetFailedTitle"), error.Message, isError: true);
        }
        finally
        {
            SetStorageBusy(false);
        }
    }

    private async void MigrateLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_storageBusy || Window.GetWindow(this) is not MainWindow host)
        {
            return;
        }

        ClearStorageFeedback();
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Get("Str_Settings_SelectMigrateTargetTitle"),
            InitialDirectory = ResolveInitialFolder(host.Library.Root)
        };
        if (dialog.ShowDialog(host) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        await MigrateCurrentLibraryToAsync(host, dialog.FolderName);
    }

    private async Task MigrateCurrentLibraryToAsync(MainWindow host, string selectedTarget)
    {
        SetStorageBusy(true);
        LibraryMigrationPlan plan;
        try
        {
            string sourceRoot = host.Library.Root;
            plan = await Task.Run(() => LibraryMigrator.Prepare(sourceRoot, selectedTarget));
        }
        catch (Exception error) when (IsStorageError(error))
        {
            SetStorageBusy(false);
            ConfirmDialog.ShowNotice(host, Loc.Get("Str_Settings_CannotMigrateTitle"), error.Message, isError: true);
            return;
        }

        Dictionary<DeskPane, DeskPane.PaneSessionSnapshot>? snapshots = null;
        var migrationDialog = new LibraryMigrationDialog(
            host,
            plan,
            title: Loc.Get("Str_Settings_MigrateLibrary"),
            defaultDeleteSource: true,
            prepareBeforeCopy: async () =>
            {
                snapshots = await host.PrepareForLibraryMigrationAsync();
                return snapshots is not null;
            },
            onCommitAfterCopy: () =>
            {
                host.CommitMigratedLibrary(
                    sourceRoot: plan.SourceRoot,
                    newRoot: plan.ResolvedTarget,
                    updateStorageLocation: true,
                    snapshots: snapshots ?? [],
                    preservePaneSession: true);
            },
            onCancelledOrFailedBeforeCommit: () =>
            {
                host.RestoreAfterCancelledMigration(snapshots ?? []);
            });

        bool? result;
        try
        {
            result = migrationDialog.ShowDialog();
        }
        finally
        {
            SetStorageBusy(false);
            RefreshStorageSection();
        }

        if (result == true)
        {
            if (migrationDialog.CleanupResult is { FailedCount: > 0 } cleanup)
            {
                string message = Loc.Format("Str_Settings_MigratePartialMsgFormat", plan.ResolvedTarget, cleanup.FailedCount);
                ShowStorageFeedback(Loc.Format("Str_Settings_MigratePartialFeedbackFormat", cleanup.FailedCount), isError: false);
                ConfirmDialog.ShowNotice(host, Loc.Get("Str_Settings_MigratePartialTitle"), message, isError: false);
            }
            else
            {
                string feedback = migrationDialog.DeletedSource
                    ? Loc.Format("Str_Settings_MigrateDoneCleanedFormat", plan.ResolvedTarget)
                    : Loc.Format("Str_Settings_MigrateDoneKeptFormat", plan.ResolvedTarget);
                ShowStorageFeedback(feedback, isError: false);
            }
        }
    }

    private async void MigrateLegacy_Click(object sender, RoutedEventArgs e)
    {
        if (_storageBusy || _legacyPath is not { } legacyPath || Window.GetWindow(this) is not MainWindow host)
        {
            return;
        }

        ClearStorageFeedback();
        SetStorageBusy(true);
        try
        {
            bool migrated = await host.RunLegacyMigrationAsync(legacyPath);
            RefreshStorageSection();
            if (migrated)
            {
                ShowStorageFeedback(Loc.Format("Str_Settings_LegacyMigratedFormat", host.Library.Root), isError: false);
            }
        }
        finally
        {
            SetStorageBusy(false);
            RefreshStorageSection();
        }
    }

    private void DismissLegacy_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow host)
        {
            host.StorageSettings.DismissLegacyPrompt();
            RefreshStorageSection();
        }
    }

    private void SetStorageBusy(bool busy)
    {
        _storageBusy = busy;
        MigrateLibraryButton.IsEnabled = !busy;
        ChangeLocationButton.IsEnabled = !busy;
        OpenStorageFolderButton.IsEnabled = !busy;
        MigrateLegacyButton.IsEnabled = !busy;
        DismissLegacyButton.IsEnabled = !busy;
        if (Window.GetWindow(this) is MainWindow host)
        {
            ResetDefaultLocationButton.IsEnabled = !busy && host.StorageSettings.IsCustom;
        }
        else
        {
            ResetDefaultLocationButton.IsEnabled = false;
        }
    }

    private void ShowStorageFeedback(string message, bool isError)
    {
        StorageFeedback.Text = message;
        StorageFeedback.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Error" : "Accent");
        StorageFeedback.Visibility = Visibility.Visible;
    }

    private void ClearStorageFeedback()
    {
        StorageFeedback.Text = "";
        StorageFeedback.Visibility = Visibility.Collapsed;
    }

    private static string ResolveInitialFolder(string currentRoot)
    {
        if (Directory.Exists(currentRoot))
        {
            return currentRoot;
        }

        string? parent = Path.GetDirectoryName(currentRoot);
        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
        {
            return parent;
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_storageBusy)
        {
            return;
        }
        ((MainWindow)Window.GetWindow(this)).CloseSettings();
    }

    private void Settings_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Back_Click(sender, e);
            e.Handled = true;
        }
    }
}
