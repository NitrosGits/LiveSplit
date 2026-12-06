using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using LiveSplit.Hotkeys;

using static LiveSplit.Avalonia.Texts;

namespace LiveSplit.Avalonia;

/// <summary>
/// Changes the hotkeys: click an action, then press its new key. Closes with the new
/// bindings, or null if cancelled.
/// </summary>
internal sealed class HotkeyDialog : Window
{
    private static readonly (HotkeyAction Action, string Label)[] Actions =
    [
        (HotkeyAction.Split, "Start / Split"),
        (HotkeyAction.Reset, "Reset"),
        (HotkeyAction.UndoSplit, "Undo Split"),
        (HotkeyAction.SkipSplit, "Skip Split"),
        (HotkeyAction.Pause, "Pause"),
        (HotkeyAction.PreviousComparison, "Previous Comparison"),
        (HotkeyAction.NextComparison, "Next Comparison"),
    ];

    private readonly Dictionary<HotkeyAction, Button> buttons = [];
    private HotkeyBindings bindings;
    private HotkeyAction? waiting;

    public HotkeyDialog(HotkeyBindings current)
    {
        bindings = current.Copy();
        Title = T("Hotkeys");
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var list = new StackPanel { Margin = new Thickness(16), Spacing = 6 };
        list.Children.Add(new TextBlock { Text = T("Click a key, then press the new one.\nBackspace removes it, Escape cancels.") });
        foreach ((HotkeyAction action, string label) in Actions)
        {
            Button button = Plain("", () => waiting = action);
            button.Width = 170;
            buttons[action] = button;
            var row = new DockPanel { Width = 330 };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(new TextBlock { Text = T(label), VerticalAlignment = VerticalAlignment.Center });
            list.Children.Add(row);
        }

        list.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                Plain(T("Defaults"), () => bindings = HotkeyBindings.Default()),
                Plain(T("OK"), () => Close(bindings)),
                Plain(T("Cancel"), () => Close(null)),
            },
        });
        Content = list;
        AddHandler(KeyDownEvent, Capture, RoutingStrategies.Tunnel);
        ShowKeys();
    }

    private Button Plain(string label, Action action)
    {
        // Not focusable, so that Space and Enter can be bound instead of pressing a button.
        var button = new Button { Content = label, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Click += (s, e) =>
        {
            waiting = null;
            action();
            ShowKeys();
        };
        return button;
    }

    private void Capture(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (waiting is not { } action)
        {
            if (e.Key == Key.Escape)
            {
                Close(null);
            }

            return;
        }

        if (e.Key == Key.Escape)
        {
            waiting = null;
        }
        else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            bindings.Set(action, null);
            waiting = null;
        }
        else if (KeyNames.From(e) is { } key)
        {
            bindings.Set(action, key);
            waiting = null;
        }

        ShowKeys();
    }

    private void ShowKeys()
    {
        foreach ((HotkeyAction action, Button button) in buttons)
        {
            button.Content = waiting == action ? T("Press a key...") : bindings[action] ?? T("None");
        }
    }
}
