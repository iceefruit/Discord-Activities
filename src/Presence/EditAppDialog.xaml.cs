using System.Windows;
using Presence.Core;
using Presence.UI;

namespace Presence;

public partial class EditAppDialog : Window
{
    private readonly EditAppViewModel _vm;

    public AppRule ResultRule { get; private set; } = new();

    public EditAppDialog(AppRule? existing)
    {
        InitializeComponent();
        _vm = new EditAppViewModel(existing);
        DataContext = _vm;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowChromeHelper.ApplyNativeCorners(this);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.TryBuildResult(out var rule) || rule is null)
        {
            return;
        }

        ResultRule = rule;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
