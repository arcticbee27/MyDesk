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
    private bool _storageBusy;
    private string? _legacyPath;

    public SettingsPage() => InitializeComponent();

    internal void FocusSelectedMode()
    {
        SaveError.Visibility = Visibility.Collapsed;
        ClearStorageFeedback();
        SyncDefaultEditModeSelection();
        SyncCoursewareJumpSideSelection();
        RefreshStorageSection();
        SyncPaletteSelection();
        UpdateAppearancePreviewBrushes();
        SyncSelection().Focus();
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

        StorageModeBadgeText.Text = isCustom ? "自定义位置" : "默认位置";
        StorageModeBadge.SetResourceReference(
            Border.BackgroundProperty,
            isCustom ? "ControlSelected" : "RaisedPanel");
        StorageModeBadgeText.SetResourceReference(
            TextBlock.ForegroundProperty,
            isCustom ? "Accent" : "Muted");

        StorageHintText.Text =
            $"未指定自定义位置时默认保存在用户文档目录（{settings.DefaultRoot}）。" +
            "“更改位置”仅切换读取目录，不移动文件；“一键迁移笔记库”会将当前目录中的所有笔记、图片、缓存、搜索记录及最近删除完整迁移到新位置。";

        ResetDefaultLocationButton.IsEnabled = !_storageBusy && isCustom;
        MigrateLibraryButton.IsEnabled = !_storageBusy;
        ChangeLocationButton.IsEnabled = !_storageBusy;
        OpenStorageFolderButton.IsEnabled = !_storageBusy;

        _legacyPath = settings.GetMigratableLegacyPath(AppContext.BaseDirectory);
        if (_legacyPath is not null)
        {
            LegacyLibraryPathText.Text = $"旧版目录「{_legacyPath}」中存在笔记，且当前默认目录为空。";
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
            ShowStorageFeedback($"无法打开目录：{error.Message}", isError: true);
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
            Title = "选择笔记存储位置",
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
            ConfirmDialog.ShowNotice(host, "无法更改存储位置", error.Message, isError: true);
            return;
        }

        if (NoteLibrary.SamePath(selected, host.Library.Root))
        {
            ShowStorageFeedback("所选文件夹已是当前笔记存储位置。", isError: false);
            return;
        }

        bool confirmed = ConfirmDialog.Show(
            host,
            "更改存储位置",
            $"将笔记存储位置切换至以下目录（仅切换读取位置，不会搬运现有文件）：\n{selected}\n\n若需将现有笔记搬迁过去，请取消并使用「一键迁移笔记库」。",
            confirmText: "切换位置",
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
                ShowStorageFeedback($"已切换笔记存储位置至：{host.Library.Root}", isError: false);
            }
        }
        catch (Exception error) when (IsStorageError(error))
        {
            RefreshStorageSection();
            ConfirmDialog.ShowNotice(host, "更改存储位置失败", error.Message, isError: true);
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
                "恢复默认存储位置",
                $"默认存储位置为：\n{defaultRoot}\n\n请选择将当前笔记库一键迁移回默认位置，或仅切换回默认位置（不移动文件）：",
                primaryText: "迁移并恢复默认",
                secondaryText: "仅切换回默认",
                cancelText: "取消",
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
                "恢复默认存储位置",
                $"确定仅切换回默认存储位置吗？（不会移动现有文件）\n{defaultRoot}",
                confirmText: "恢复默认",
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
                ShowStorageFeedback($"已恢复默认存储位置：{host.Library.Root}", isError: false);
            }
        }
        catch (Exception error) when (IsStorageError(error))
        {
            RefreshStorageSection();
            ConfirmDialog.ShowNotice(host, "恢复默认位置失败", error.Message, isError: true);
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
            Title = "选择笔记库迁移目标文件夹",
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
            ConfirmDialog.ShowNotice(host, "无法迁移笔记库", error.Message, isError: true);
            return;
        }

        Dictionary<DeskPane, DeskPane.PaneSessionSnapshot>? snapshots = null;
        var migrationDialog = new LibraryMigrationDialog(
            host,
            plan,
            title: "一键迁移笔记库",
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
                string message = $"笔记库已成功迁移并切换至：\n{plan.ResolvedTarget}\n\n" +
                    $"原目录中有 {cleanup.FailedCount} 个文件因被其他程序占用未能自动清理，可稍后手动删除。";
                ShowStorageFeedback($"迁移已完成，原目录有 {cleanup.FailedCount} 个文件未能自动清理。", isError: false);
                ConfirmDialog.ShowNotice(host, "迁移完成（部分旧文件未清理）", message, isError: false);
            }
            else
            {
                string suffix = migrationDialog.DeletedSource ? "，原目录已清理。" : "，原目录副本已保留。";
                ShowStorageFeedback($"已成功迁移整个笔记库至：{plan.ResolvedTarget}{suffix}", isError: false);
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
                ShowStorageFeedback($"已将旧版笔记库迁移至：{host.Library.Root}", isError: false);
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
