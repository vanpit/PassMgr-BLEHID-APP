
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PassMgr.Views;

public partial class MainView : UserControl
{
    private enum DrawerSource { Clipboard, SharedText }
    private bool _viewLoaded;
    private readonly Dictionary<Slider, Rect> _delaySliderLayouts = new();
    private Slider? _delayGestureSlider;
    private IPointer? _delayGesturePointer;
    private TopLevel? _delayGestureRoot;
    private Point _delayGestureOrigin;
    private double _delayGestureStartValue;
    private bool _delayGestureDragging;
    private CancellationTokenSource? _quickActionHold;
    private QuickActionViewModel? _pressedQuickAction;
    private Control? _focusedQuickActionEditorInput;
    private bool _longPressTriggered;
    private CancellationTokenSource? _generatePasswordHold;
    private Button? _pressedGenerateButton;
    private IPointer? _generatePointer;
    private bool _generatePressCancelled;
    private bool _generateLongPressTriggered;
    private IPointer? _schemeActionDismissPointer;
    private Point _schemeActionDismissStart;
    private CancellationTokenSource? _receiveHold;
    private IPointer? _receivePointer;
    private bool _receiveLongPressTriggered;
    private bool _receivePressStartedWhileSending;
    private CancellationTokenSource? _clipboardPasteHold;
    private IPointer? _clipboardPastePointer;
    private bool _clipboardPasteLongPressTriggered;
    private bool _aiFollowBottom = true;
    private bool _aiScrollPending;
    private bool _aiProgrammaticScroll;
    private ScrollViewer? _aiShellScroll;
    private MainViewModel? _aiShellViewModel;
    private CancellationTokenSource? _aiCopyFeedback;
    private bool _aiStopPressedDuringApproval;
    private static readonly TimeSpan AiShellEmergencyHold = TimeSpan.FromMilliseconds(700);
    private IPointer? _aiStopPointer;
    private CancellationTokenSource? _aiStopHold;
    private Action? _aiShortStop;
    private long _aiStopPressedAt;
    public bool IsMatrixRainEnabled => MainRain.IsEnabled;
    public event EventHandler? MatrixRainEnabledChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PaddingProperty && OperatingSystem.IsAndroid() && MainRain is not null)
        {
            UpdateRainBounds();
            if (!OperatingSystem.IsAndroidVersionAtLeast(35))
                UpdateScreenMetrics(Bounds.Size);
        }
    }

    private void MainLayoutSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (OperatingSystem.IsAndroid()) UpdateRainBounds();
    }

    private void UpdateRainBounds()
    {
        // Only the background extends into the insets. Keep all interactive content in the safe area.
        var insets = IsMatrixRainEnabled ? Padding : default;
        var margin = new Thickness(-insets.Left, -insets.Top, -insets.Right, -insets.Bottom);
        MainRain.Margin = ShellRain.Margin = ShellBackground.Margin = margin;
        MainLayout.ClipToBounds = insets == default;
        MainLayout.Clip = insets != default
            ? new RectangleGeometry(new Rect(MainLayout.Bounds.Size).Inflate(insets))
            : null;
    }

    public MainView()
    {
        InitializeComponent();
        MainRain.PropertyChanged += (_, change) =>
        {
            if (change.Property != IsEnabledProperty) return;
            MatrixRainEnabledChanged?.Invoke(this, EventArgs.Empty);
            if (OperatingSystem.IsAndroid()) UpdateRainBounds();
        };
        var generateButton = this.FindControl<Button>("GeneratePasswordButton")!;
        generateButton.AddHandler(PointerPressedEvent, GeneratePasswordPressed, RoutingStrategies.Tunnel, true);
        generateButton.AddHandler(PointerMovedEvent, GeneratePasswordMoved, RoutingStrategies.Tunnel, true);
        generateButton.AddHandler(PointerReleasedEvent, GeneratePasswordReleased, RoutingStrategies.Tunnel, true);
        generateButton.AddHandler(PointerCaptureLostEvent, GeneratePasswordCaptureLost,
            RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        var receiveButton = this.FindControl<Button>("ReceiveInboxButton")!;
        receiveButton.AddHandler(PointerPressedEvent, ReceivePressed, RoutingStrategies.Tunnel, true);
        receiveButton.AddHandler(PointerMovedEvent, ReceiveMoved, RoutingStrategies.Tunnel, true);
        receiveButton.AddHandler(PointerReleasedEvent, ReceiveReleased, RoutingStrategies.Tunnel, true);
        receiveButton.AddHandler(PointerCaptureLostEvent, ReceiveCaptureLost,
            RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        var clipboardPasteButton = this.FindControl<Button>("PasteDrawerTextButton")!;
        clipboardPasteButton.AddHandler(PointerPressedEvent, ClipboardPastePressed, RoutingStrategies.Tunnel, true);
        clipboardPasteButton.AddHandler(PointerMovedEvent, ClipboardPasteMoved, RoutingStrategies.Tunnel, true);
        clipboardPasteButton.AddHandler(PointerReleasedEvent, ClipboardPasteReleased, RoutingStrategies.Tunnel, true);
        clipboardPasteButton.AddHandler(PointerCaptureLostEvent, ClipboardPasteCaptureLost,
            RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        var aiStop = this.FindControl<Button>("AiShellStopButton")!;
        aiStop.AddHandler(PointerPressedEvent, AiShellStopPressed, RoutingStrategies.Tunnel, true);
        aiStop.AddHandler(PointerMovedEvent, AiShellStopMoved, RoutingStrategies.Tunnel, true);
        aiStop.AddHandler(PointerReleasedEvent, AiShellStopReleased, RoutingStrategies.Tunnel, true);
        aiStop.AddHandler(PointerCaptureLostEvent, AiShellStopCaptureLost, RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        Loaded += MainViewLoaded;
        Unloaded += MainViewUnloaded;
        App.TryHandleBack = TryHandleBack;
        App.CloseAiShell = () =>
        {
            if (DataContext is MainViewModel vm) _ = vm.CloseAiShellAsync();
        };
        App.StopTextTransfer = () => (DataContext as MainViewModel)?.StopDrawerText();
    }

    private bool TryHandleBack()
    {
        if (DataContext is not MainViewModel vm) return false;
        if (vm.CloseReceivedData()) return true;

        // Match the overlay order in the view. A disabled close button still consumes Back.
        switch (vm)
        {
            case { AiShellOpen: true }:
                _ = vm.CloseAiShellAsync();
                return true;
            case { GeneratorSettingsOpen: true }:
                vm.CancelGeneratorSettingsCommand.Execute(null);
                return true;
            case { SchemeActionOverlayOpen: true }:
                vm.CloseSchemeAction();
                return true;
            case { QuickActionDeleting: true }:
            case { QuickActionMenuVisible: true }:
                vm.CancelQuickActionDialogs();
                return true;
            case { EditingQuickAction: true }:
                if (vm.CanInteract) vm.CancelQuickActionEditCommand.Execute(null);
                return true;
            case { ConfirmingDeviceDelete: true }:
                vm.CancelHidDeviceDeleteCommand.Execute(null);
                return true;
            case { EditingDeviceName: true }:
                vm.CancelHidDeviceNameCommand.Execute(null);
                return true;
            case { BondDeleteConfirming: true }:
                if (vm.CanDeleteBondedDevice) vm.CancelBondedDeviceDelete();
                return true;
            case { DiagnosticsOpen: true }:
                vm.CloseDiagnostics();
                return true;
            case { DeviceSettingsOpen: true }:
                vm.CloseDeviceSettings();
                return true;
            case { DeviceManagerOpen: true }:
                vm.CloseDeviceManagerCommand.Execute(null);
                return true;
            default:
                return vm.CloseTextDrawer();
        }
    }

    private async void OpenAiShellClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.OpenAiShellAsync();
    }

    private void AiShellSettingsAreaSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged) return;
        var height = e.NewSize.Height;
        // Keep the 48 DIP connection row and its spacing outside both scroll areas.
        const double connectionRowAndSpacing = 64;
        var connectionHeight = Math.Max(height - 48, height * 0.7);
        AiShellConnectionFields.MaxHeight = Math.Max(0, connectionHeight - connectionRowAndSpacing);
    }

    private async void ConnectAiShellClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.ConnectAiShellAsync();
    }

    private async void InitializeAiShellEnvironmentClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.InitializeAiShellEnvironmentAsync();
    }

    private void ToggleAiShellConfigurationClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.AiShellConfigurationExpanded = !vm.AiShellConfigurationExpanded;
    }

    private void PasteAiShellPrompt(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { IsReadOnly: false } prompt || App.ClipboardTextFallback is not { } readText)
            return;

        string? text;
        try
        {
            // Android can coerce text formats that Avalonia does not expose as plain text.
            text = readText();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("AI Shell clipboard read failed: {0}", ex.GetType().Name);
            return;
        }

        if (string.IsNullOrEmpty(text)) return;
        e.Handled = true;
        prompt.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });
    }

    private async void SendAiShellPromptClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.SendAiShellPromptAsync();
    }

    private async void RetryAiShellClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.RetryAiShellAsync();
    }

    private void StopAiShellClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.StopAiShell();
    }

    private async void AiShellStopPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel vm ||
            !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (_aiStopPointer is not null) return;
        _aiStopPointer = e.Pointer;
        var shortStop = _aiShortStop = vm.CaptureAiShellShortStop();
        var awaitingApproval = _aiStopPressedDuringApproval = vm.AiShellAwaitingCommandApproval;
        _aiStopPressedAt = Stopwatch.GetTimestamp();
        e.Pointer.Capture(button);
        var hold = _aiStopHold = new CancellationTokenSource();
        try
        {
            await Task.Delay(AiShellEmergencyHold, hold.Token);
            if (!ReferenceEquals(_aiStopHold, hold) || !button.IsEffectivelyVisible || DataContext != vm) return;
            EndAiShellStopGesture();
            if (awaitingApproval) shortStop();
            else vm.EmergencyStopAiShell();
        }
        catch (OperationCanceledException) { }
    }

    private void AiShellStopMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer == _aiStopPointer && sender is Button button &&
            !new Rect(button.Bounds.Size).Contains(e.GetPosition(button)))
            EndAiShellStopGesture();
    }

    private void AiShellStopReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _aiStopPointer || sender is not Button button) return;
        e.Handled = true;
        var shortStop = _aiShortStop;
        EndAiShellStopGesture();
        if (!button.IsEffectivelyVisible || !new Rect(button.Bounds.Size).Contains(e.GetPosition(button))) return;
        if (!_aiStopPressedDuringApproval && Stopwatch.GetElapsedTime(_aiStopPressedAt) >= AiShellEmergencyHold)
            (DataContext as MainViewModel)?.EmergencyStopAiShell();
        else
            shortStop?.Invoke();
    }

    private void AiShellStopCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _aiStopPointer) EndAiShellStopGesture(releaseCapture: false);
    }

    private void EndAiShellStopGesture(bool releaseCapture = true)
    {
        var pointer = _aiStopPointer;
        _aiStopPointer = null;
        _aiShortStop = null;
        _aiStopHold?.Cancel();
        _aiStopHold?.Dispose();
        _aiStopHold = null;
        if (releaseCapture) pointer?.Capture(null);
    }

    private void ContinueAiShellWaitingClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.ContinueAiShellWaiting();

    private void EndAiShellWaitingClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.EndAiShellWaiting();

    private async void CloseAiShellClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.CloseAiShellAsync();
    }

    private async void CopyAiShellMessageClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AiShellMessage { CanCopy: true } message }) return;
        var feedback = this.FindControl<TextBlock>("AiShellCopyFeedback")!;
        _aiCopyFeedback?.Cancel();
        _aiCopyFeedback?.Dispose();
        var cts = _aiCopyFeedback = new CancellationTokenSource();
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException("Schowek jest niedostępny.");
            await clipboard.SetTextAsync(message.Text);
            App.ClipboardRegisterOwnText?.Invoke(message.Text);
            feedback.Text = "Skopiowano";
        }
        catch (Exception ex)
        {
            feedback.Text = "Nie udało się skopiować: " + ex.Message;
        }
        feedback.IsVisible = true;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
            feedback.IsVisible = false;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateAiShellSubscription(DataContext as MainViewModel);
        if (this.FindControl<ItemsControl>("AiShellConversation") is { } conversation)
            SetAiShellScroll(conversation.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EndStepDrag();
        if (DataContext is MainViewModel vm) _ = vm.CloseAiShellAsync();
        EndAiShellStopGesture();
        UpdateAiShellSubscription(null);
        SetAiShellScroll(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        EndAiShellStopGesture();
        EndStepDrag();
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
            UpdateAiShellSubscription(DataContext as MainViewModel);
    }

    private void UpdateAiShellSubscription(MainViewModel? viewModel)
    {
        if (ReferenceEquals(_aiShellViewModel, viewModel)) return;
        if (_aiShellViewModel is not null)
            _aiShellViewModel.AiShellRows.CollectionChanged -= AiShellMessagesChanged;
        _aiShellViewModel = viewModel;
        _aiFollowBottom = true;
        if (viewModel is null) return;
        viewModel.AiShellRows.CollectionChanged += AiShellMessagesChanged;
        ScheduleAiShellScroll();
    }

    private void AiShellMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (DataContext is MainViewModel { AiShellMessages.Count: 0 })
            _aiFollowBottom = true;
        ScheduleAiShellScroll();
    }

    private void AiShellConversationTemplateApplied(object? sender, TemplateAppliedEventArgs e) =>
        SetAiShellScroll(e.NameScope.Find<ScrollViewer>("PART_ScrollViewer"));

    private void SetAiShellScroll(ScrollViewer? scroll)
    {
        if (ReferenceEquals(_aiShellScroll, scroll)) return;
        if (_aiShellScroll is not null)
            _aiShellScroll.PropertyChanged -= AiShellOffsetChanged;
        _aiShellScroll = scroll;
        if (scroll is not null)
            scroll.PropertyChanged += AiShellOffsetChanged;
    }

    private void AiShellOffsetChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ScrollViewer.OffsetProperty || _aiProgrammaticScroll ||
            sender is not ScrollViewer scroll || DataContext is not MainViewModel { AiShellOpen: true })
            return;

        if (scroll.ScrollBarMaximum.Y - scroll.Offset.Y <= 8)
            _aiFollowBottom = true;
        else if (e.GetNewValue<Vector>().Y < e.GetOldValue<Vector>().Y)
            _aiFollowBottom = false;
    }

    private void AiShellScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroll || e.Source != scroll || _aiProgrammaticScroll) return;
        if ((Math.Abs(e.ViewportDelta.Y) > 0.1 || Math.Abs(e.ExtentDelta.Y) > 0.1) &&
            scroll.ScrollBarMaximum.Y - scroll.Offset.Y > 1)
            ScheduleAiShellScroll();
    }

    private void ScheduleAiShellScroll()
    {
        if (_aiScrollPending || !this.IsAttachedToVisualTree() || !_aiFollowBottom ||
            DataContext is not MainViewModel { AiShellOpen: true }) return;
        _aiScrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _aiScrollPending = false;
            if (!this.IsAttachedToVisualTree() || !_aiFollowBottom || DataContext is not MainViewModel { AiShellOpen: true }) return;
            var conversation = this.FindControl<ItemsControl>("AiShellConversation")!;
            var scroll = _aiShellScroll ?? conversation.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (scroll is null || conversation.ItemCount <= 2) return;

            _aiProgrammaticScroll = true;
            try
            {
                conversation.ScrollIntoView(conversation.ItemCount - 1);
            }
            finally
            {
                // ScrollChanged is raised by layout, not necessarily by ScrollIntoView itself.
                Dispatcher.UIThread.Post(() =>
                {
                    if (this.IsAttachedToVisualTree() && _aiFollowBottom && DataContext is MainViewModel { AiShellOpen: true } &&
                        scroll.ScrollBarMaximum.Y - scroll.Offset.Y > 1)
                        scroll.ScrollToEnd();
                    Dispatcher.UIThread.Post(() => _aiProgrammaticScroll = false, DispatcherPriority.Background);
                }, DispatcherPriority.Background);
            }
        }, DispatcherPriority.Normal);
    }

    private void ReceivePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel vm || !vm.Unlocked ||
            e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
        _receivePointer = e.Pointer;
        _receiveLongPressTriggered = false;
        _receivePressStartedWhileSending = vm.TextSending;
        var hold = _receiveHold = new CancellationTokenSource();
        e.Pointer.Capture(button);
        _ = ReceiveHoldAsync(vm, hold.Token);
    }

    private async Task ReceiveHoldAsync(MainViewModel vm, CancellationToken token)
    {
        try
        {
            await Task.Delay(500, token);
            if (!token.IsCancellationRequested)
            {
                _receiveLongPressTriggered = true;
                if (!_receivePressStartedWhileSending && !vm.TextSending)
                    await vm.ToggleReceiveAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ReceiveMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Button button || e.Pointer != _receivePointer) return;
        var point = e.GetPosition(button);
        if (point.X < 0 || point.Y < 0 || point.X > button.Bounds.Width || point.Y > button.Bounds.Height)
        {
            _receiveHold?.Cancel();
            _receivePointer = null;
            e.Pointer.Capture(null);
        }
    }

    private void ReceiveReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _receivePointer) return;
        var wasLongPress = _receiveLongPressTriggered;
        _receiveHold?.Cancel();
        _receiveHold = null;
        _receivePointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (!wasLongPress && DataContext is MainViewModel vm)
            vm.OpenReceivedData();
    }

    private void ReceiveCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _receivePointer)
        {
            _receiveHold?.Cancel();
            _receivePointer = null;
        }
    }

    private void ClipboardPastePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel vm || vm.Busy || vm.TextSending ||
            (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed))
            return;
        _clipboardPastePointer = e.Pointer;
        _clipboardPasteLongPressTriggered = false;
        var hold = _clipboardPasteHold = new CancellationTokenSource();
        e.Pointer.Capture(button);
        _ = ClipboardPasteHoldAsync(vm, hold.Token);
    }

    private async Task ClipboardPasteHoldAsync(MainViewModel vm, CancellationToken token)
    {
        try
        {
            await Task.Delay(500, token);
            if (!token.IsCancellationRequested)
            {
                _clipboardPasteLongPressTriggered = true;
                if (!vm.Busy && !vm.TextSending)
                    vm.ToggleAutoPasteOnDrawerOpen();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ClipboardPasteMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Button button || e.Pointer != _clipboardPastePointer) return;
        var point = e.GetPosition(button);
        if (point.X < 0 || point.Y < 0 || point.X > button.Bounds.Width || point.Y > button.Bounds.Height)
        {
            _clipboardPasteHold?.Cancel();
            _clipboardPastePointer = null;
            e.Pointer.Capture(null);
        }
    }

    private async void ClipboardPasteReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _clipboardPastePointer) return;
        var wasLongPress = _clipboardPasteLongPressTriggered;
        _clipboardPasteHold?.Cancel();
        _clipboardPasteHold = null;
        _clipboardPastePointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (!wasLongPress && DataContext is MainViewModel vm && !vm.Busy && !vm.TextSending)
            await PasteClipboardAsync(vm);
    }

    private void ClipboardPasteCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _clipboardPastePointer)
        {
            _clipboardPasteHold?.Cancel();
            _clipboardPastePointer = null;
        }
    }

    private async void MainViewLoaded(object? sender, RoutedEventArgs e)
    {
        _viewLoaded = true;
        App.PendingShares.Changed += PendingSharesChanged;
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged += ViewModelPropertyChanged;
            PendingSharesChanged();
            await vm.StartBiometricUnlockAsync();
        }
    }

    private void MainViewUnloaded(object? sender, RoutedEventArgs e)
    {
        _viewLoaded = false;
        App.PendingShares.Changed -= PendingSharesChanged;
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged -= ViewModelPropertyChanged;
        }
        _aiCopyFeedback?.Cancel();
        _aiCopyFeedback?.Dispose();
        _aiCopyFeedback = null;
        this.FindControl<TextBlock>("AiShellCopyFeedback")!.IsVisible = false;
        _pressedGenerateButton?.Classes.Remove("generator-pressed");
        _pressedGenerateButton = null;
        _generatePointer = null;
        CancelGeneratePasswordHold();
        _receiveHold?.Cancel();
        _receiveHold = null;
        _receivePointer = null;
        _clipboardPasteHold?.Cancel();
        _clipboardPasteHold = null;
        _clipboardPastePointer = null;
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.AiShellOpen) && DataContext is MainViewModel { AiShellOpen: true })
        {
            _aiFollowBottom = true;
            ScheduleAiShellScroll();
        }
        if (e.PropertyName is nameof(MainViewModel.Unlocked) or nameof(MainViewModel.Busy))
            PendingSharesChanged();
    }

    private void PendingSharesChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_viewLoaded || DataContext is not MainViewModel vm) return;
        vm.PendingSharesChanged();
        if (App.PendingShares.HasPending && App.PendingShares.IsReady && vm.Unlocked && !vm.Busy)
            _ = OpenTextDrawerAsync(vm, DrawerSource.SharedText);
    });

    private void EntryFormVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && e.NewValue is true &&
            this.FindControl<Expander>("EntrySchemesExpander") is { } expander)
            expander.IsExpanded = false;
    }

    private void ViewSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateScreenMetrics(e.NewSize);
        Dispatcher.UIThread.Post(() => UpdateDrawerHeight(Bounds.Height));
    }

    // Older Android versions previously reported a window that excluded the system bars.
    private Thickness LegacySystemBarInsets =>
        OperatingSystem.IsAndroid() && !OperatingSystem.IsAndroidVersionAtLeast(35) ? Padding : default;

    private void UpdateScreenMetrics(Size size)
    {
        if (DataContext is MainViewModel vm)
        {
            var insets = LegacySystemBarInsets;
            vm.SetScreenWidth(Math.Max(0, size.Width - insets.Left - insets.Right));
            UpdateDrawerHeight(size.Height);
        }
    }

    private void MainScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (DataContext is MainViewModel { TextDrawerOpen: true }) UpdateDrawerHeight(Bounds.Height);
    }

    private void UpdateDrawerHeight(double height)
    {
        if (DataContext is not MainViewModel vm) return;
        var card = this.FindControl<Border>("DongleStatusCard");
        var bottom = card?.TranslatePoint(new Point(0, card.Bounds.Height), this)?.Y ?? 0;
        var insets = LegacySystemBarInsets;
        height -= insets.Top + insets.Bottom;
        bottom -= insets.Top;
        vm.SetDrawerHeight(height, Math.Clamp(bottom, 0, Math.Max(0, height - 60)));
    }

    private void OpenReceivedDataClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.OpenReceivedData();

    private void CloseReceivedDataClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.CloseReceivedData();

    private async void ToggleReceiveClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.ToggleReceiveAsync();
    }

    private async void CopyReceivedDataClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException("Schowek jest niedostępny.");
            await clipboard.SetTextAsync(vm.ReceivedText);
            App.ClipboardRegisterOwnText?.Invoke(vm.ReceivedText);
        }
        catch (Exception ex)
        {
            vm.ReceiveStatusText = "Nie udało się skopiować danych: " + ex.Message;
        }
    }

    private void ShareReceivedDataClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            App.ShareReceivedText?.Invoke(vm.ReceivedText);
    }

    private void ClearReceivedDataClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.ClearReceivedData();

    private async void ToggleTextDrawerClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.TextDrawerOpen) { vm.CloseTextDrawer(); return; }
        if (vm.Busy) return;
        await OpenTextDrawerAsync(vm, DrawerSource.Clipboard);
    }

    private async Task OpenTextDrawerAsync(MainViewModel vm, DrawerSource source)
    {
        UpdateDrawerHeight(Bounds.Height);
        if (source == DrawerSource.SharedText)
        {
            vm.ProcessPendingShare();
            return;
        }
        vm.TextDrawerOpen = true;
        if (vm.AutoPasteOnDrawerOpen)
            await PasteClipboardAsync(vm, automatic: true);
    }

    private void ConfirmSharedTextClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.ConfirmSharedText();

    private void CancelSharedTextClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.CancelSharedText();

    private void CancelPendingSharesClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.CancelPendingShares();

    private void TextShortcutsHelpClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.Busy) vm.ShowTextShortcutsHelp();
    }

    private void CloseTextShortcutsHelpClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.TextShortcutsHelpOpen = false;
    }

    private async Task PasteClipboardAsync(MainViewModel vm, bool automatic = false)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException("Schowek jest niedostępny.");
            await vm.PasteDrawerTextAsync(clipboard.TryGetTextAsync, App.ClipboardTextFallback, automatic);
        }
        catch (Exception ex) { vm.TextTransferMessage = "Nie udało się odczytać schowka: " + ex.Message; }
    }

    private void ClearDrawerTextClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.Busy) vm.ClearDrawerText();
    }

    private async void PasteDrawerTextClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.Busy && !vm.TextSending)
            await PasteClipboardAsync(vm);
    }

    private async void SendDrawerTextClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.SendDrawerTextAsync();
    }

    private void StopDrawerTextClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.StopDrawerText();
    }

    private void OpenSavedContentsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.OpenSavedContents();
    }

    private void CloseSchemeActionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.CloseSchemeAction();
    }

    private void SchemeActionDismissPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control header || _schemeActionDismissPointer is not null ||
            e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
        _schemeActionDismissPointer = e.Pointer;
        _schemeActionDismissStart = e.GetPosition(header);
        e.Pointer.Capture(header);
    }

    private void SchemeActionDismissMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control header || e.Pointer != _schemeActionDismissPointer) return;
        var delta = e.GetPosition(header) - _schemeActionDismissStart;
        if (Math.Abs(delta.X) > 8 || Math.Abs(delta.Y) > 8) e.PreventGestureRecognition();
    }

    private void SchemeActionDismissReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control header || e.Pointer != _schemeActionDismissPointer) return;
        var delta = e.GetPosition(header) - _schemeActionDismissStart;
        _schemeActionDismissPointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (delta.Y >= 80 && delta.Y > Math.Abs(delta.X) &&
            DataContext is MainViewModel vm)
            vm.CloseSchemeAction();
    }

    private void SchemeActionDismissCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _schemeActionDismissPointer) _schemeActionDismissPointer = null;
    }

    private void SchemeActionSelectedClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: InputScheme scheme } ||
            DataContext is not MainViewModel vm) return;
        vm.ChooseSchemeAction(scheme);
    }

    private void CloseSavedContentsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.CloseSavedContents();
    }

    private async void SaveSavedTextContentClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.SaveSavedTextContentAsync();
    }

    private async void ConfirmSavedTextContentOverwriteClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ConfirmSavedTextContentOverwriteAsync();
    }

    private void CancelSavedContentConfirmationClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.CancelSavedContentConfirmation();
    }

    private async void ConfirmSavedTextContentDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ConfirmSavedTextContentDeleteAsync();
    }

    private void LoadSavedTextContentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SavedTextContent content } &&
            DataContext is MainViewModel vm)
            vm.LoadSavedTextContent(content);
    }

    private void PrepareSavedTextContentDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SavedTextContent content } &&
            DataContext is MainViewModel vm)
            vm.PrepareSavedTextContentDelete(content);
    }

    private void QuickActionEditorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged || _focusedQuickActionEditorInput is not { IsVisible: true } input) return;
        Dispatcher.UIThread.Post(input.BringIntoView);
    }

    private void EditorInputGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not Control input) return;
        _focusedQuickActionEditorInput = input;
        input.BringIntoView();
    }

    private void EditorInputLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (ReferenceEquals(sender, _focusedQuickActionEditorInput))
            _focusedQuickActionEditorInput = null;
    }

    private async void GeneratePasswordPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel vm || vm.Busy ||
            !vm.Adding || vm.GeneratorSettingsOpen || _generatePointer is not null ||
            !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        CancelGeneratePasswordHold();
        _generatePasswordHold = new CancellationTokenSource();
        _pressedGenerateButton = button;
        _generatePointer = e.Pointer;
        _generateLongPressTriggered = false;
        _generatePressCancelled = false;
        e.Pointer.Capture(button);
        button.Classes.Add("generator-pressed");
        var token = _generatePasswordHold.Token;
        try
        {
            await Task.Delay(600, token);
            Dispatcher.UIThread.Post(() =>
            {
                if (_pressedGenerateButton != button || _generatePressCancelled || token.IsCancellationRequested)
                    return;
                _generateLongPressTriggered = true;
                button.Classes.Remove("generator-pressed");
                vm.OpenGeneratorSettings();
            });
        }
        catch (OperationCanceledException) { }
    }

    private void GeneratePasswordMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedGenerateButton is not { } button || !ReferenceEquals(sender, button) ||
            e.Pointer != _generatePointer) return;
        var position = e.GetPosition(button);
        if (position.X >= 0 && position.Y >= 0 &&
            position.X <= button.Bounds.Width && position.Y <= button.Bounds.Height) return;
        _generatePressCancelled = true;
        button.Classes.Remove("generator-pressed");
        CancelGeneratePasswordHold();
    }

    private void GeneratePasswordReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Button button || !ReferenceEquals(_pressedGenerateButton, button) ||
            e.Pointer != _generatePointer || DataContext is not MainViewModel vm) return;
        e.Handled = true;
        var shouldGenerate = !_generatePressCancelled && !_generateLongPressTriggered &&
            button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
            new Rect(button.Bounds.Size).Contains(e.GetPosition(button));
        button.Classes.Remove("generator-pressed");
        _pressedGenerateButton = null;
        _generatePointer = null;
        CancelGeneratePasswordHold();
        e.Pointer.Capture(null);
        if (shouldGenerate) vm.GenerateCommand.Execute(null);
    }

    private void GeneratePasswordCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer != _generatePointer) return;
        _generatePressCancelled = true;
        _pressedGenerateButton?.Classes.Remove("generator-pressed");
        _pressedGenerateButton = null;
        _generatePointer = null;
        CancelGeneratePasswordHold();
    }

    private void GeneratePasswordClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.GenerateCommand.Execute(null);
    }

    private void CancelGeneratePasswordHold()
    {
        _generatePasswordHold?.Cancel();
        _generatePasswordHold?.Dispose();
        _generatePasswordHold = null;
    }

    private void AddQuickActionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.BeginAddQuickAction();
    }

    private async void AddHidDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HidDeviceCandidateRowViewModel row } &&
            DataContext is MainViewModel vm)
            await vm.AddHidDeviceAsync(row.Candidate);
    }

    private async void SelectHidDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HidDeviceRowViewModel row } &&
            DataContext is MainViewModel vm)
            await vm.SelectHidDeviceAsync(row.Status);
    }

    private async void OpenHidDeviceSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HidDeviceRowViewModel row } &&
            DataContext is MainViewModel vm)
            await vm.OpenHidDeviceSettingsAsync(row.Status);
    }

    private void CloseDeviceSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.CloseDeviceSettings();
    }

    private async void OpenDiagnosticsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.OpenDiagnosticsAsync();
    }

    private async void RefreshDiagnosticsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.RefreshDiagnosticsAsync();
    }

    private void CloseDiagnosticsClicked(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.CloseDiagnostics();

    private async void CopyDiagnosticsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.DiagnosticsLoading) return;
        var feedback = this.FindControl<TextBlock>("DiagnosticsCopyFeedback")!;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException("Schowek jest niedostępny.");
            await clipboard.SetTextAsync(vm.DiagnosticsReport);
            App.ClipboardRegisterOwnText?.Invoke(vm.DiagnosticsReport);
            feedback.Text = "Skopiowano raport";
        }
        catch (Exception ex)
        {
            feedback.Text = "Nie udało się skopiować: " + ex.Message;
        }
        await Task.Delay(TimeSpan.FromSeconds(2));
        feedback.Text = "";
    }

    private async void RetryDeviceSettingsReadClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.RetryReadDeviceSettingsCommand.ExecuteAsync(null);
    }

    private void DeleteBondedDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BondedBleDevice device } &&
            DataContext is MainViewModel vm)
            vm.PrepareBondedDeviceDelete(device);
    }

    private async void ConfirmBondedDeviceDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ConfirmBondedDeviceDeleteAsync();
    }

    private void CancelBondedDeviceDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.CancelBondedDeviceDelete();
    }

    private void RenameHidDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HidDeviceRowViewModel row } &&
            DataContext is MainViewModel vm)
            vm.BeginRenameHidDevice(row.Status);
    }

    private void DeleteHidDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HidDeviceRowViewModel row } &&
            DataContext is MainViewModel vm)
            vm.PrepareHidDeviceDelete(row.Status);
    }

    private async void QuickActionPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border border || border.DataContext is not QuickActionViewModel action ||
            DataContext is not MainViewModel vm) return;
        e.Handled = true;
        _quickActionHold?.Cancel();
        _quickActionHold?.Dispose();
        _quickActionHold = new CancellationTokenSource();
        _pressedQuickAction = action;
        _longPressTriggered = false;
        border.Classes.Add("held");
        e.Pointer.Capture(border);
        var token = _quickActionHold.Token;
        try
        {
            await Task.Delay(650, token);
            Dispatcher.UIThread.Post(() =>
            {
                if (_pressedQuickAction != action || token.IsCancellationRequested) return;
                _longPressTriggered = true;
                vm.OpenQuickActionMenu(action);
            });
        }
        catch (OperationCanceledException) { }
    }

    private void QuickActionReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Border border || border.DataContext is not QuickActionViewModel action ||
            DataContext is not MainViewModel vm) return;
        e.Handled = true;
        var shouldRun = _pressedQuickAction == action && !_longPressTriggered;
        _quickActionHold?.Cancel();
        _pressedQuickAction = null;
        border.Classes.Remove("held");
        e.Pointer.Capture(null);
        if (shouldRun) _ = vm.RunQuickActionAsync(action);
    }

    private void QuickActionCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (sender is Border border) border.Classes.Remove("held");
        _quickActionHold?.Cancel();
        _pressedQuickAction = null;
    }

    private void EditQuickActionClicked(object? sender, RoutedEventArgs e)
    {
        App.DelayDiagnosticLog?.Invoke("editor-open source=edit-button-click");
        if (DataContext is MainViewModel vm) vm.BeginEditQuickAction();
    }

    private void DeleteQuickActionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.PrepareQuickActionDelete();
    }

    private void CancelQuickActionDialogClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.CancelQuickActionDialogs();
    }

    private async void ConfirmQuickActionDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ConfirmQuickActionDeleteAsync();
    }

    private void DelaySliderLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not Slider slider) return;
        slider.AddHandler(PointerPressedEvent, DelayPointerBefore, RoutingStrategies.Tunnel, true);
        slider.AddHandler(PointerPressedEvent, DelayGesturePressed, RoutingStrategies.Tunnel, true);
        slider.AddHandler(PointerMovedEvent, DelayPointerBefore, RoutingStrategies.Tunnel, true);
        slider.AddHandler(PointerReleasedEvent, DelayPointerBefore, RoutingStrategies.Tunnel, true);
        slider.AddHandler(PointerPressedEvent, DelayPointerAfter, RoutingStrategies.Bubble, true);
        slider.AddHandler(PointerMovedEvent, DelayPointerAfter, RoutingStrategies.Bubble, true);
        slider.AddHandler(PointerReleasedEvent, DelayPointerAfter, RoutingStrategies.Bubble, true);
        slider.AddHandler(PointerCaptureLostEvent, DelayPointerCaptureLost, RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        slider.AddHandler(RangeBase.ValueChangedEvent, DelaySliderValueChanged, RoutingStrategies.Bubble, true);
        slider.LayoutUpdated += DelaySliderLayoutUpdated;
        LogDelaySlider(slider, $"loaded value={slider.Value} size={slider.Bounds.Size} visible={slider.IsEffectivelyVisible}");
    }

    private void DelaySliderUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not Slider slider) return;
        if (_delayGestureSlider == slider) CancelDelayGesture();
        LogDelaySlider(slider, "unloaded");
        slider.RemoveHandler(PointerPressedEvent, DelayPointerBefore);
        slider.RemoveHandler(PointerPressedEvent, DelayGesturePressed);
        slider.RemoveHandler(PointerMovedEvent, DelayPointerBefore);
        slider.RemoveHandler(PointerReleasedEvent, DelayPointerBefore);
        slider.RemoveHandler(PointerPressedEvent, DelayPointerAfter);
        slider.RemoveHandler(PointerMovedEvent, DelayPointerAfter);
        slider.RemoveHandler(PointerReleasedEvent, DelayPointerAfter);
        slider.RemoveHandler(PointerCaptureLostEvent, DelayPointerCaptureLost);
        slider.RemoveHandler(RangeBase.ValueChangedEvent, DelaySliderValueChanged);
        slider.LayoutUpdated -= DelaySliderLayoutUpdated;
        _delaySliderLayouts.Remove(slider);
    }

    private static void LogDelaySlider(Slider slider, string message)
    {
        if (slider.DataContext is QuickActionStepViewModel step)
            App.DelayDiagnosticLog?.Invoke($"step={step.DelayDiagnosticId} index={step.DelayDiagnosticIndex} {message}");
    }

    private static void DelayPointerBefore(object? sender, PointerEventArgs e) => LogDelayPointer(sender, e, "tunnel");
    private static void DelayPointerAfter(object? sender, PointerEventArgs e) => LogDelayPointer(sender, e, "bubble");

    private static void LogDelayPointer(object? sender, PointerEventArgs e, string phase)
    {
        if (sender is not Slider slider) return;
        var point = e.GetPosition(slider);
        LogDelaySlider(slider, $"pointer event={e.RoutedEvent?.Name} phase={phase} id={e.Pointer.Id} type={e.Pointer.Type} x={point.X:F1} y={point.Y:F1} captured={e.Pointer.Captured?.GetType().Name ?? "none"} handled={e.Handled}");
    }

    private void DelayPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (sender is Slider slider)
        {
            LogDelaySlider(slider, $"capture-lost id={e.Pointer.Id} captured={e.Pointer.Captured?.GetType().Name ?? "none"}");
            if (_delayGesturePointer == e.Pointer && e.Pointer.Captured != slider)
                CancelDelayGesture();
        }
    }

    private void DelayGesturePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Slider slider || !e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (_delayGesturePointer is not null || TopLevel.GetTopLevel(slider) is not { } root) return;
        _delayGestureSlider = slider;
        _delayGesturePointer = e.Pointer;
        _delayGestureRoot = root;
        _delayGestureOrigin = e.GetPosition(root);
        _delayGestureStartValue = slider.Value;
        root.AddHandler(PointerMovedEvent, DelayGestureMoved, RoutingStrategies.Tunnel, true);
        root.AddHandler(PointerReleasedEvent, DelayGestureReleased, RoutingStrategies.Tunnel, true);
        root.AddHandler(PointerPressedEvent, DelayGestureOtherPointerPressed, RoutingStrategies.Tunnel, true);
        if (root is Window window) window.Deactivated += DelayGestureDeactivated;
    }

    private void DelayGestureMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _delayGesturePointer || _delayGestureSlider is not { } slider ||
            _delayGestureRoot is not { } root) return;
        var delta = e.GetPosition(root) - _delayGestureOrigin;
        if (!_delayGestureDragging)
        {
            const double threshold = 10;
            if (Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) < threshold) return;
            if (Math.Abs(delta.Y) >= Math.Abs(delta.X))
            {
                LogDelaySlider(slider, "gesture=vertical");
                CancelDelayGesture();
                return;
            }
            if (slider.Bounds.Width <= 0) { CancelDelayGesture(); return; }
            _delayGestureDragging = true;
            e.PreventGestureRecognition();
            e.Pointer.Capture(slider);
            LogDelaySlider(slider, $"gesture=horizontal capture={e.Pointer.Captured?.GetType().Name ?? "none"}");
        }
        e.PreventGestureRecognition();
        e.Handled = true;
        var track = slider.GetVisualDescendants().OfType<Track>().FirstOrDefault();
        if (track is null)
        {
            LogDelaySlider(slider, "gesture=missing-track");
            CancelDelayGesture();
            return;
        }
        var value = _delayGestureStartValue + track.ValueFromDistance(delta.X, 0);
        var snapped = slider.Minimum + Math.Round((value - slider.Minimum) / slider.TickFrequency,
            MidpointRounding.AwayFromZero) * slider.TickFrequency;
        slider.SetCurrentValue(RangeBase.ValueProperty, Math.Clamp(snapped, slider.Minimum, slider.Maximum));
    }

    private void DelayGestureReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _delayGesturePointer) return;
        if (_delayGestureDragging)
        {
            e.PreventGestureRecognition();
            e.Handled = true;
        }
        CancelDelayGesture();
    }

    private void DelayGestureOtherPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_delayGesturePointer is not null && e.Pointer != _delayGesturePointer)
            CancelDelayGesture();
    }

    private void DelayGestureDeactivated(object? sender, EventArgs e) => CancelDelayGesture();

    private void CancelDelayGesture()
    {
        var pointer = _delayGesturePointer;
        var slider = _delayGestureSlider;
        _delayGesturePointer = null;
        _delayGestureSlider = null;
        _delayGestureDragging = false;
        if (_delayGestureRoot is { } root)
        {
            root.RemoveHandler(PointerMovedEvent, DelayGestureMoved);
            root.RemoveHandler(PointerReleasedEvent, DelayGestureReleased);
            root.RemoveHandler(PointerPressedEvent, DelayGestureOtherPointerPressed);
            if (root is Window window) window.Deactivated -= DelayGestureDeactivated;
        }
        _delayGestureRoot = null;
        if (slider is not null && pointer?.Captured == slider) pointer.Capture(null);
    }

    private static void DelaySliderValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider slider && ReferenceEquals(e.Source, slider))
            LogDelaySlider(slider, $"slider-value old={e.OldValue} new={e.NewValue}");
    }

    private void DelaySliderLayoutUpdated(object? sender, EventArgs e)
    {
        if (sender is not Slider slider || App.DelayDiagnosticLog is null) return;
        var root = TopLevel.GetTopLevel(slider);
        var position = root is null ? null : slider.TranslatePoint(new Point(), root);
        if (position is not Point point) return;
        var rect = new Rect(point, slider.Bounds.Size);
        if (_delaySliderLayouts.TryGetValue(slider, out var previous) && previous == rect) return;
        _delaySliderLayouts[slider] = rect;
        LogDelaySlider(slider, $"layout x={rect.X:F1} y={rect.Y:F1} width={rect.Width:F1} height={rect.Height:F1} visible={slider.IsEffectivelyVisible}");
    }

    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.Busy || !vm.Unlocked) return;
        vm.Busy = true;
        try
        {
            var data = vm.GetExport();
            var provider = TopLevel.GetTopLevel(this)?.StorageProvider
                ?? throw new InvalidOperationException("Brak dostępu do wyboru pliku.");
            var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Eksport szyfrowanej bazy KeePass",
                SuggestedFileName = "PassMgr",
                DefaultExtension = "kdbx",
                FileTypeChoices = new[] { new FilePickerFileType("KeePass") { Patterns = new[] { "*.kdbx" } } }
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await stream.WriteAsync(data);
            await stream.FlushAsync();
            vm.SetResult("Wyeksportowano szyfrowaną bazę KeePass.", OperationMessageKind.Success);
        }
        catch (Exception ex) { vm.SetResult("Nie udało się wyeksportować bazy: " + ex.Message); }
        finally { vm.Busy = false; }
    }

    private async void RestoreClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.Busy || !vm.Unlocked) return;
        try
        {
            var provider = TopLevel.GetTopLevel(this)?.StorageProvider
                ?? throw new InvalidOperationException("Brak dostępu do wyboru pliku.");
            var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Wybierz szyfrowany backup KeePass",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("KeePass") { Patterns = new[] { "*.kdbx" } } }
            });
            var file = files.FirstOrDefault();
            if (file is null) return;
            await using var stream = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            vm.PrepareRestore(buffer.ToArray(), file.Name);
        }
        catch (Exception ex) { vm.SetResult("Nie udało się odczytać backupu: " + ex.Message); }
    }

    private async void ConfirmRestoreClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ConfirmRestoreAsync();
    }

    private void CancelRestoreClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.CancelRestore();
    }

    private async void CancelQuickActionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.CancelQuickActionAsync();
    }
}
