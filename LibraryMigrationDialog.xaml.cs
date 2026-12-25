using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;

namespace MyDesk;

public partial class LibraryMigrationDialog : Window
{
    private readonly LibraryMigrationPlan _plan;
    private readonly Func<Task<bool>> _prepareBeforeCopy;
    private readonly Action _onCommitAfterCopy;
    private readonly Action _onCancelledOrFailedBeforeCommit;

    private CancellationTokenSource? _cancellation;
    private bool _running;
    private bool _committed;
    private bool _cleaningUp;

    internal LibraryCleanupResult? CleanupResult { get; private set; }
    internal bool DeletedSource { get; private set; }

    internal LibraryMigrationDialog(
        Window? owner,
        LibraryMigrationPlan plan,
        string title,
        bool defaultDeleteSource,
        Func<Task<bool>> prepareBeforeCopy,
        Action onCommitAfterCopy,
        Action onCancelledOrFailedBeforeCommit)
    {
        _plan = plan;
        _prepareBeforeCopy = prepareBeforeCopy;
        _onCommitAfterCopy = onCommitAfterCopy;
        _onCancelledOrFailedBeforeCommit = onCancelledOrFailedBeforeCommit;

        InitializeComponent();
        if (owner is not null && owner.IsLoaded)
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Title = title;
        HeaderText.Text = title;
        SourcePathText.Text = plan.SourceRoot;
        TargetPathText.Text = plan.ResolvedTarget;
        AutoSubfolderNotice.Visibility = plan.UsedAutoSubfolder ? Visibility.Visible : Visibility.Collapsed;

        SummaryText.Text = plan.Files.Count == 0
            ? "当前目录暂无笔记文件，迁移将创建目标目录并切换存储位置。"
            : $"共检测到 {plan.Files.Count:N0} 个文件（约 {LibraryMigrator.FormatBytes(plan.TotalBytes)}），将完整迁移所有科目与笔记、图片草图、文字缓存、搜索记录及最近删除。";

        DeleteSourceCheckBox.IsChecked = defaultDeleteSource;
        if (plan.Files.Count == 0 && plan.RelativeDirectories.Count == 0 && !Directory.Exists(plan.SourceRoot))
        {
            DeleteSourceCheckBox.IsChecked = false;
            DeleteSourceCheckBox.Visibility = Visibility.Collapsed;
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        ErrorText.Text = "";

        bool deleteSource = DeleteSourceCheckBox.IsChecked == true;
        StartButton.IsEnabled = false;
        DeleteSourceCheckBox.IsEnabled = false;

        bool prepared;
        try
        {
            prepared = await _prepareBeforeCopy();
        }
        catch (Exception error) when (IsMigrationError(error))
        {
            StartButton.IsEnabled = true;
            DeleteSourceCheckBox.IsEnabled = true;
            ShowError(error.Message);
            return;
        }

        if (!prepared)
        {
            StartButton.IsEnabled = true;
            DeleteSourceCheckBox.IsEnabled = true;
            return;
        }

        _running = true;
        _committed = false;
        _cleaningUp = false;
        _cancellation = new CancellationTokenSource();

        HeaderText.Text = "正在迁移笔记库…";
        ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.Content = "取消迁移";
        MigrationProgressBar.Value = 0;
        PercentText.Text = "0%";
        StageText.Text = "正在准备目标目录…";
        CurrentItemText.Text = "";

        var progress = new Progress<LibraryMigrationProgress>(ApplyProgress);
        LibraryCopyReceipt? copyReceipt = null;

        try
        {
            copyReceipt = await LibraryMigrator.CopyAndVerifyAsync(_plan, progress, _cancellation.Token);

            StageText.Text = "正在切换笔记库配置…";
            MigrationProgressBar.Value = 100;
            PercentText.Text = "100%";
            CurrentItemText.Text = _plan.ResolvedTarget;
            CancelButton.IsEnabled = false;

            _onCommitAfterCopy();
            _committed = true;

            if (deleteSource)
            {
                _cleaningUp = true;
                DeletedSource = true;
                StageText.Text = "正在清理原目录中的旧文件…";
                CleanupResult = await LibraryMigrator.CleanupSourceAsync(_plan, progress, CancellationToken.None);
                _cleaningUp = false;
            }

            _running = false;
            DialogResult = true;
        }
        catch (OperationCanceledException) when (!_committed)
        {
            _running = false;
            if (copyReceipt is not null)
            {
                LibraryMigrator.Rollback(copyReceipt);
            }
            _onCancelledOrFailedBeforeCommit();
            HeaderText.Text = Title;
            ProgressPanel.Visibility = Visibility.Collapsed;
            CancelButton.Content = "取消";
            CancelButton.IsEnabled = true;
            StartButton.IsEnabled = true;
            DeleteSourceCheckBox.IsEnabled = true;
            ShowError("已取消迁移，原笔记库未作任何修改。");
        }
        catch (Exception error) when (!_committed && IsMigrationError(error))
        {
            _running = false;
            if (copyReceipt is not null)
            {
                LibraryMigrator.Rollback(copyReceipt);
            }
            _onCancelledOrFailedBeforeCommit();
            HeaderText.Text = Title;
            ProgressPanel.Visibility = Visibility.Collapsed;
            CancelButton.Content = "取消";
            CancelButton.IsEnabled = true;
            StartButton.IsEnabled = true;
            DeleteSourceCheckBox.IsEnabled = true;
            ShowError($"迁移失败：{error.Message}\n原笔记库未受影响。");
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    private void ApplyProgress(LibraryMigrationProgress update)
    {
        StageText.Text = update.TotalFiles > 0 && update.Stage.Contains("复制")
            ? $"{update.Stage}（{update.ProcessedFiles}/{update.TotalFiles}）"
            : update.Stage;
        double percent = update.Percent;
        MigrationProgressBar.Value = percent;
        PercentText.Text = $"{(int)Math.Round(percent)}%";
        CurrentItemText.Text = string.IsNullOrEmpty(update.CurrentItem) ? "" : update.CurrentItem;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_running)
        {
            DialogResult = false;
            return;
        }

        if (_committed || _cleaningUp)
        {
            return;
        }

        CancelButton.IsEnabled = false;
        StageText.Text = "正在取消并回滚临时文件…";
        _cancellation?.Cancel();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_running)
        {
            return;
        }

        e.Cancel = true;
        if (!_committed && !_cleaningUp && _cancellation is { IsCancellationRequested: false })
        {
            CancelButton.IsEnabled = false;
            StageText.Text = "正在取消并回滚临时文件…";
            _cancellation.Cancel();
        }
    }

    private static bool IsMigrationError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;
}
