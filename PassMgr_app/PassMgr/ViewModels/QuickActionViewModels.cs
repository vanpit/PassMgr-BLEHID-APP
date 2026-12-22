using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PassMgr.Ble;

namespace PassMgr.ViewModels;

public partial class QuickActionViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    public QuickAction Action { get; }
    public string Label => Action.Label;
    public double LabelFontSize => Math.Clamp(14 - Math.Max(0, Label.Length - 8) * 0.12, 9, 14);
    public double ButtonSize => _owner.QuickActionButtonSize;
    public bool CanRun => _owner.Connected && !_owner.Busy;
    public double ButtonOpacity => CanRun ? 1 : 0.55;
    public IBrush ButtonForeground { get; }
    public IBrush ButtonBackground { get; }
    public IBrush ButtonBorder { get; }

    public QuickActionViewModel(MainViewModel owner, QuickAction action)
    {
        _owner = owner;
        Action = action;
        var colors = EntryColorPalette.ForAction(action.Label);
        ButtonForeground = colors.Foreground;
        ButtonBackground = colors.Background;
        ButtonBorder = colors.Border;
    }

    public void RefreshButtonState()
    {
        OnPropertyChanged(nameof(ButtonSize));
        OnPropertyChanged(nameof(LabelFontSize));
        OnPropertyChanged(nameof(CanRun));
        OnPropertyChanged(nameof(ButtonOpacity));
    }
}

public partial class QuickActionStepViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private static long _nextDiagnosticId;
    private bool _settingDelayFromSlider;
    public long DelayDiagnosticId { get; } = System.Threading.Interlocked.Increment(ref _nextDiagnosticId);
    public int DelayDiagnosticIndex => _owner.QuickActionSteps.IndexOf(this);
    [ObservableProperty] public partial string StepType { get; set; } = "KEY";
    [ObservableProperty] public partial string Key { get; set; } = "A";
    [ObservableProperty] public partial bool Ctrl { get; set; }
    [ObservableProperty] public partial bool Alt { get; set; }
    [ObservableProperty] public partial bool Shift { get; set; }
    [ObservableProperty] public partial bool Win { get; set; }
    [ObservableProperty] public partial decimal? DelayMs { get; set; } = 1000;
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial int Index { get; set; }

    public double DelaySliderValue
    {
        get => (double)Math.Clamp(DelayMs ?? 1000, 100, 5000);
        set
        {
            var snapped = Math.Clamp(Math.Round(value / 100, MidpointRounding.AwayFromZero) * 100, 100, 5000);
            App.DelayDiagnosticLog?.Invoke($"step={DelayDiagnosticId} index={DelayDiagnosticIndex} slider-binding input={value} snapped={snapped} current={DelayMs}");
            _settingDelayFromSlider = true;
            try { DelayMs = (decimal)snapped; }
            finally { _settingDelayFromSlider = false; }
        }
    }

    public static IReadOnlyList<string> StepTypes { get; } = new[] { "KEY", "SHORTCUT", "DELAY", "TEXT" };
    public static IReadOnlyList<string> Keys { get; } = QuickActionRules.Keys;
    public string Number => $"{Index + 1}.";
    public bool IsKey => StepType == "KEY";
    public bool IsShortcut => StepType == "SHORTCUT";
    public bool IsDelay => StepType == "DELAY";
    public bool IsText => StepType == "TEXT";
    public string ShortcutPreview
    {
        get
        {
            var modifiers = new List<string>();
            if (Ctrl) modifiers.Add("CTRL");
            if (Alt) modifiers.Add("ALT");
            if (Shift) modifiers.Add("SHIFT");
            if (Win) modifiers.Add("WIN");
            modifiers.Add(Key);
            return string.Join(" + ", modifiers);
        }
    }

    public QuickActionStepViewModel(MainViewModel owner) => _owner = owner;

    partial void OnStepTypeChanged(string value)
    {
        OnPropertyChanged(nameof(IsKey));
        OnPropertyChanged(nameof(IsShortcut));
        OnPropertyChanged(nameof(IsDelay));
        OnPropertyChanged(nameof(IsText));
    }
    partial void OnKeyChanged(string value) => OnPropertyChanged(nameof(ShortcutPreview));
    partial void OnCtrlChanged(bool value) => OnPropertyChanged(nameof(ShortcutPreview));
    partial void OnAltChanged(bool value) => OnPropertyChanged(nameof(ShortcutPreview));
    partial void OnShiftChanged(bool value) => OnPropertyChanged(nameof(ShortcutPreview));
    partial void OnWinChanged(bool value) => OnPropertyChanged(nameof(ShortcutPreview));
    partial void OnIndexChanged(int value) => OnPropertyChanged(nameof(Number));
    partial void OnDelayMsChanged(decimal? oldValue, decimal? newValue)
    {
        App.DelayDiagnosticLog?.Invoke($"step={DelayDiagnosticId} index={DelayDiagnosticIndex} DelayMs old={oldValue} new={newValue} source={(_settingDelayFromSlider ? "slider-binding" : "numeric-binding-or-model")}");
        OnPropertyChanged(nameof(DelaySliderValue));
    }

    public QuickActionStep ToStep()
    {
        if (StepType == "DELAY" &&
            (DelayMs is null || DelayMs.Value is < 100 or > 5000 ||
             DelayMs.Value != decimal.Truncate(DelayMs.Value)))
            throw new ArgumentException("Opóźnienie musi wynosić od 100 do 5000 całkowitych milisekund.");
        return StepType switch
        {
            "KEY" => new QuickActionStep(QuickActionStepType.Key, Key),
            "SHORTCUT" => new QuickActionStep(QuickActionStepType.Shortcut, Key,
                new[] { (Ctrl, "CTRL"), (Alt, "ALT"), (Shift, "SHIFT"), (Win, "WIN") }
                    .Where(x => x.Item1).Select(x => x.Item2).ToArray()),
            "DELAY" => new QuickActionStep(QuickActionStepType.Delay, DelayMs: DelayMs is null ? 0 : (int)DelayMs.Value),
            "TEXT" => new QuickActionStep(QuickActionStepType.Text, Text: Text),
            _ => throw new ArgumentException("Wybierz prawidłowy typ kroku.")
        };
    }

    [RelayCommand]
    private void Remove() => _owner.RemoveQuickActionStep(this);
}
