using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DackelFxp.App.ViewModels;

namespace DackelFxp.App.Views.Dialogs;

public partial class SiteManagerWindow : Window
{
    public SiteManagerWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not SiteManagerViewModel vm) return;
            vm.Close = result => Close(result);
            vm.KeyPathChanged += path => KeyFileBox.Text = path;
        };
    }

    private void OnSiteDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not SiteManagerViewModel vm || e.Source is not Visual visual ||
            visual.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is not SiteTreeNode { Site: not null } node)
            return;

        e.Handled = true;
        vm.SelectedNode = node;
        vm.ConnectDefault();
    }
}
