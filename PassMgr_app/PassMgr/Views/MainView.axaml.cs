
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PassMgr.ViewModels;
using System;

namespace PassMgr.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        Loaded += MainViewLoaded;
    }

    private async void MainViewLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.StartBiometricUnlockAsync();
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
            vm.SetResult("Wyeksportowano szyfrowaną bazę KeePass.");
        }
        catch (Exception ex) { vm.SetResult("Nie udało się wyeksportować bazy: " + ex.Message); }
        finally { vm.Busy = false; }
    }
}