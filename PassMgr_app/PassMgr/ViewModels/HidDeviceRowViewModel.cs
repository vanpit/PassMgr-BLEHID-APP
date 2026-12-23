using CommunityToolkit.Mvvm.ComponentModel;
using PassMgr.Ble;

namespace PassMgr.ViewModels;

public sealed partial class HidDeviceRowViewModel(HidDeviceStatus status) : ObservableObject
{
    [ObservableProperty]
    private HidDeviceStatus _status = status;
}
