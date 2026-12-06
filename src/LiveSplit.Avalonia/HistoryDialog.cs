using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

using static LiveSplit.Avalonia.Texts;

namespace LiveSplit.Avalonia;

/// <summary>
/// Removes entries from the recent files. Closes with the remaining ones, or null if cancelled.
/// </summary>
internal sealed class HistoryDialog : Window
{
    public HistoryDialog(IReadOnlyList<string> history)
    {
        Title = T("Edit History");
        Width = 520;
        Height = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        List<string> kept = [.. history];
        var list = new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = kept.ToList() };
        var remove = new Button { Content = T("Remove") };
        remove.Click += (s, e) =>
        {
            var chosen = list.SelectedItems.Cast<string>().ToHashSet();
            kept.RemoveAll(chosen.Contains);
            list.ItemsSource = kept.ToList();
        };
        var ok = new Button { Content = T("OK"), IsDefault = true };
        ok.Click += (s, e) => Close(kept);
        var cancel = new Button { Content = T("Cancel"), IsCancel = true };
        cancel.Click += (s, e) => Close(null);

        var closing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ok, cancel } };
        var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(closing, Dock.Right);
        buttons.Children.Add(closing);
        buttons.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { remove } });

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(list);
        Content = root;
    }
}
