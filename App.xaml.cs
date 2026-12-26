using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace MyDesk;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\MyDesk.SingleInstance";
    private const string ActivateEventName = @"Local\MyDesk.ActivateInstance";
    private const int SwRestore = 9;

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private ManualResetEventSlim? _shutdownSignal;
    private Thread? _listener;
    private bool _focusOutlineVisible;
    internal DeskTheme Theme { get; private set; } = null!;
    internal DeskLanguage Language { get; private set; } = null!;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, name: InstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var existing))
            {
                using (existing)
                    existing.Set();
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _shutdownSignal = new ManualResetEventSlim(false);
        var handles = new WaitHandle[] { _activateEvent, _shutdownSignal.WaitHandle };
        _listener = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (WaitHandle.WaitAny(handles) != 0)
                        break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                Dispatcher.BeginInvoke(ActivateExistingWindow);
            }
        })
        {
            IsBackground = true,
            Name = "MyDesk.SingleInstanceListener"
        };
        _listener.Start();

        string appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyDesk");
        Language = new DeskLanguage(this, Path.Combine(appDataDir, "language.txt"));
        Language.LanguageChanged += OnLanguageChanged;
        Theme = new DeskTheme(this, Path.Combine(appDataDir, "theme.txt"));
        InitializeFocusOutlinePolicy();
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (Window window in Windows)
        {
            if (window is MainWindow main)
            {
                main.RefreshLocalizedStrings();
            }
        }
    }

    private void ActivateExistingWindow()
    {
        if (MainWindow is not { } window)
            return;

        if (!window.IsVisible)
            window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
                ShowWindow(hwnd, SwRestore);
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
            SetForegroundWindow(handle);
        window.Activate();
        if (!window.IsActive)
        {
            window.Topmost = true;
            window.Topmost = false;
            window.Activate();
        }
    }

    private void InitializeFocusOutlinePolicy()
    {
        SetFocusOutlineVisible(false);
        InputManager.Current.PreProcessInput += OnPreProcessInput;
    }

    protected override void OnDeactivated(EventArgs e)
    {
        SetFocusOutlineVisible(false);
        base.OnDeactivated(e);
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is MouseButtonEventArgs mouseArgs &&
            mouseArgs.RoutedEvent == Mouse.PreviewMouseDownEvent)
        {
            SetFocusOutlineVisible(false);
            return;
        }

        if (e.StagingItem.Input is KeyEventArgs keyArgs &&
            keyArgs.RoutedEvent == Keyboard.PreviewKeyDownEvent)
        {
            Key key = keyArgs.Key == Key.System ? keyArgs.SystemKey : keyArgs.Key;
            if (key == Key.Tab)
            {
                SetFocusOutlineVisible(true);
            }
            else if (key is Key.Up or Key.Down or Key.Left or Key.Right &&
                     Keyboard.FocusedElement is not TextBoxBase)
            {
                SetFocusOutlineVisible(true);
            }
        }
    }

    private void SetFocusOutlineVisible(bool visible)
    {
        if (_focusOutlineVisible == visible &&
            Resources["FocusOutlineVisibility"] is Visibility existing &&
            existing == (visible ? Visibility.Visible : Visibility.Collapsed))
        {
            return;
        }

        _focusOutlineVisible = visible;
        Resources["FocusOutlineVisibility"] = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (Language is not null)
        {
            Language.LanguageChanged -= OnLanguageChanged;
        }
        InputManager.Current.PreProcessInput -= OnPreProcessInput;
        _shutdownSignal?.Set();
        _listener?.Join(200);
        _listener = null;
        _activateEvent?.Dispose();
        _activateEvent = null;
        _shutdownSignal?.Dispose();
        _shutdownSignal = null;

        if (_instanceMutex is { } mutex)
        {
            try { mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            mutex.Dispose();
            _instanceMutex = null;
        }

        base.OnExit(e);
    }
}
