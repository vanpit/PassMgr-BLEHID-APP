using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PassMgr.ViewModels;
using PassMgr.Views;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.AiShell;

namespace PassMgr;

public partial class App : Application
{
    public static PendingShareService PendingShares { get; } = new();
    public static System.Func<bool>? TryHandleBack { get; set; }
    public static System.Action? CloseAiShell { get; set; }
    public static System.Action? StopTextTransfer { get; set; }
    public static System.Action<MainViewModel>? ActivityMainViewModelCreated { get; set; }
    public static event System.Action? PinnedSchemeDragCanceled;
    public static void CancelPinnedSchemeDrag() => PinnedSchemeDragCanceled?.Invoke();
    public static System.Action? PinnedSchemeDragHaptic { get; set; }
    public static bool IsVaultUnlocked { get; private set; }
    public static System.Action<bool>? BleVaultStateChanged { get; set; }
    public static void ReportVaultState(bool unlocked)
    {
        IsVaultUnlocked = unlocked;
        BleVaultStateChanged?.Invoke(unlocked);
    }
    public static IBleService? BleService { get; set; }
    public static IBiometricUnlock? BiometricUnlock { get; set; }
    public static IScreenCaptureProtection? ScreenCaptureProtection { get; set; }
    public static IAutoPasteSettings? AutoPasteSettings { get; set; }
    public static IApiKeyStore? LmStudioApiKeyStore { get; set; }
    public static System.Func<string?>? ClipboardTextFallback { get; set; }
    public static PassMgr.Ble.IReceivedDataStore? ReceivedDataStore { get; set; }
    public static System.Func<string, bool>? ShareReceivedText { get; set; }
    public static System.Func<string, bool>? ClipboardTextIsOwn { get; set; }
    public static System.Action<string>? ClipboardRegisterOwnText { get; set; }
    public static System.Action<string>? DelayDiagnosticLog { get; set; }
#if DEBUG
    protected virtual bool EnableDeveloperTools => true;
#endif

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        if (EnableDeveloperTools) this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel()
            };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime singleViewFactoryApplicationLifetime)
        {
            singleViewFactoryApplicationLifetime.MainViewFactory = () =>
            {
                var viewModel = new MainViewModel();
                var view = new MainView { DataContext = viewModel };
                ActivityMainViewModelCreated?.Invoke(viewModel);
                return view;
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            singleViewPlatform.MainView = new MainView
            {
                DataContext = new MainViewModel()
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
