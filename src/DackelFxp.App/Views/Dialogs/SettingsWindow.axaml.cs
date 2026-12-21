using Avalonia.Controls;
using DackelFxp.App.Services;
using DackelFxp.App.ViewModels;
using DackelFxp.Core.Settings;

namespace DackelFxp.App.Views.Dialogs;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsWindows()) Activated += DetectArchiveToolsAsync;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel vm) vm.Close = Close;
        };
    }

    private async void DetectArchiveToolsAsync(object? sender, EventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        if (vm.DownloadAddIns.FirstOrDefault(addIn => addIn.Kind == DownloadAddInKind.Par2) is { } par2)
            await Task.WhenAll(par2.FillToolPathIfEmptyAsync(ArchiveTool.Par2Cmdline.FindInstalled),
                par2.FillToolPathIfEmptyAsync(ArchiveTool.MultiPar.FindInstalled, forMultiPar: true));
        if (vm.DownloadAddIns.FirstOrDefault(addIn => addIn.Kind == DownloadAddInKind.SevenZip) is { } sevenZip)
            await sevenZip.FillToolPathIfEmptyAsync(ArchiveTool.FindWindowsSevenZip);
    }
}
