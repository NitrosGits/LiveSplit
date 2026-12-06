using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

using static LiveSplit.Avalonia.Texts;

namespace LiveSplit.Avalonia;

/// <summary>
/// Asks for a web address. Closes with it, or null if cancelled.
/// </summary>
internal sealed class UrlDialog : Window
{
    public UrlDialog(string title = "Open Splits from URL", string label = "URL:", string watermark = "https://...")
    {
        Title = T(title);
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var address = new TextBox { Width = 380, Watermark = watermark };
        var open = new Button { Content = T("OK"), IsDefault = true };
        open.Click += (s, e) => Close(address.Text);
        var cancel = new Button { Content = T("Cancel"), IsCancel = true };
        cancel.Click += (s, e) => Close(null);
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = T(label) },
                address,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { open, cancel } },
            },
        };
        Opened += (s, e) => address.Focus(NavigationMethod.Pointer);
    }
}
