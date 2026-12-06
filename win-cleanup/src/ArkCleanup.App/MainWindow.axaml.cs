using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using ArkCleanup.App.ViewModels;

namespace ArkCleanup.App;

public partial class MainWindow : Window
{
    /// <summary>Start a scan as soon as the window opens (off in tests, which drive the scan themselves).</summary>
    public bool AutoScan { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Wire();
        Opened += async (_, _) =>
        {
            if (AutoScan && DataContext is MainViewModel vm && !vm.HasResult) await vm.ScanAsync();
        };
    }

    private void Wire()
    {
        if (DataContext is not MainViewModel vm) return;
        vm.CopyToClipboard = async text =>
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        };
        vm.PickFolder = async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = "Choose a folder" });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage)) PageScroll.Offset = default;
        };
    }
}
