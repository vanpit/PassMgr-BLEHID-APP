using CommunityToolkit.Mvvm.ComponentModel;
using PassMgr.Ble;

namespace PassMgr.ViewModels;

public sealed partial class HidDeviceCandidateRowViewModel(HidDeviceCandidate candidate) : ObservableObject
{
    [ObservableProperty]
    private HidDeviceCandidate _candidate = candidate;

    [ObservableProperty]
    private bool _canPair = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PairButtonText))]
    private bool _isPairing;

    public string PairButtonText => IsPairing ? "Parowanie…" : "Paruj";
}
