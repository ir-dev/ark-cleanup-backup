using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using ArkCleanup.App.ViewModels;

namespace ArkCleanup.App;

public partial class MainWindow : Window
{
    /// <summary>Start a scan as soon as the window opens (off in tests, which drive the scan themselves).</summary>
    public bool AutoScan { get; set; }
    /// <summary>
    /// Back up by itself's turns while the window is open, for the editions without a scheduled task (off in tests,
    /// which never wait 15 minutes).
    /// </summary>
    public bool AutoBackup { get; set; }
    private bool _shutDown;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Wire();
        Opened += async (_, _) =>
        {
            if (AutoBackup && DataContext is MainViewModel app) app.StartWhileOpen();
            if (AutoScan && DataContext is MainViewModel vm && !vm.HasResult) await vm.ScanAsync();
        };
        Closing += OnClosing;
    }

    // A backup, a check or Make room that is working stops where it is before the window goes (a backup's journal stays,
    // and the next run carries on).
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_shutDown || DataContext is not MainViewModel vm) return;
        _shutDown = true;
        if (!vm.Backup.Running)
        {
            _ = vm.ShutdownAsync();
            return;
        }
        e.Cancel = true;
        try { await vm.ShutdownAsync(); }
        catch (Exception) { }
        Close();
    }

    private void Wire()
    {
        if (DataContext is not MainViewModel vm) return;
        vm.CopyToClipboard = async text =>
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        };
        vm.PickFolder = async title =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = title });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage)) PageScroll.Offset = default;
        };
    }
}
