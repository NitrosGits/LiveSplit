using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using LiveSplit.Model;

using static LiveSplit.Avalonia.Texts;

namespace LiveSplit.Avalonia;

/// <summary>
/// The splits editor. Closes with true to keep the edits.
/// </summary>
internal sealed class SplitsEditor : Window
{
    private static readonly IBrush Selected = new SolidColorBrush(Color.Parse("#3373F4"));
    private const string Columns = "44,*,110,110,110";

    private readonly RunEditor editor;
    private readonly List<Action> refreshers = [];
    private readonly List<Action> rowRefreshers = [];
    private readonly List<Border> rows = [];
    private readonly StackPanel segments = new();
    private readonly TextBlock message = new() { Foreground = Brushes.OrangeRed, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button gameIcon = new() { Width = 64, Height = 64, Padding = new Thickness(2) };
    private int selected;

    public SplitsEditor(RunEditor editor)
    {
        this.editor = editor;
        Title = T("Edit Splits");
        Width = 760;
        Height = 560;
        MinWidth = 560;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var details = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,110"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        Detail(details, 0, 0, T("Game"), Field(() => editor.GameName, x => { editor.GameName = x; return true; }));
        Detail(details, 1, 0, T("Category"), Field(() => editor.CategoryName, x => { editor.CategoryName = x; return true; }));
        Detail(details, 0, 2, T("Offset"), Field(() => editor.Offset, editor.TrySetOffset));
        Detail(details, 1, 2, T("Attempts"), Field(() => editor.Run.AttemptCount.ToString(), editor.TrySetAttemptCount));

        gameIcon.Click += (s, e) => PickIcon(editor.SetGameIcon);
        var removeGameIcon = new MenuItem { Header = T("Remove Icon") };
        removeGameIcon.Click += (s, e) => { editor.SetGameIcon(null); ShowGameIcon(); };
        gameIcon.ContextMenu = new ContextMenu { ItemsSource = new[] { removeGameIcon } };
        ToolTip.SetTip(gameIcon, T("Game icon: click to choose, right click to remove"));

        var method = new ComboBox { ItemsSource = new[] { T("Real Time"), T("Game Time") }, SelectedIndex = (int)editor.Method };
        method.SelectionChanged += (s, e) =>
        {
            editor.Method = (TimingMethod)method.SelectedIndex;
            Refresh();
        };

        var top = new DockPanel();
        DockPanel.SetDock(gameIcon, Dock.Left);
        top.Children.Add(gameIcon);
        top.Children.Add(details);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(0, 8, 0, 2) };
        string[] titles = [T("Icon"), T("Segment Name"), T("Split Time"), T("Segment Time"), T("Best Segment")];
        for (int i = 0; i < titles.Length; i++)
        {
            Place(header, new TextBlock { Text = titles[i], FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 0) }, i);
        }

        var tools = new WrapPanel
        {
            Children =
            {
                Command(T("Insert Above"), () => Insert(selected)),
                Command(T("Insert Below"), () => Insert(selected + 1)),
                Command(T("Remove"), RemoveSegment),
                Command(T("Move Up"), () => Move(-1)),
                Command(T("Move Down"), () => Move(1)),
                Command(T("Remove Icon"), () => { editor.SetIcon(selected, null); Rebuild(); }),
                method,
            },
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { Command(T("OK"), () => Close(true)), Command(T("Cancel"), () => Close(false)) },
        };
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(message);

        var root = new DockPanel { Margin = new Thickness(12) };
        foreach ((Control control, Dock side) in new (Control, Dock)[] { (top, Dock.Top), (header, Dock.Top), (bottom, Dock.Bottom), (tools, Dock.Bottom) })
        {
            DockPanel.SetDock(control, side);
            root.Children.Add(control);
        }

        root.Children.Add(new ScrollViewer { Content = segments });
        Content = root;

        // Like the Windows dialog, Escape cancels. A field being edited takes it first.
        KeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(false);
            }
        };

        ShowGameIcon();
        Rebuild();
    }

    private static void Place(Grid grid, Control control, int column, int row = 0)
    {
        Grid.SetColumn(control, column);
        Grid.SetRow(control, row);
        grid.Children.Add(control);
    }

    private static void Detail(Grid grid, int row, int column, string label, Control field)
    {
        Place(grid, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) }, column, row);
        Place(grid, field, column + 1, row);
    }

    private static Button Command(string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(2) };
        button.Click += (s, e) => action();
        return button;
    }

    /// <summary>
    /// A text box that takes effect on Enter or when it is left.
    /// </summary>
    private TextBox Field(Func<string> read, Func<string, bool> write, List<Action> refresh = null)
    {
        var box = new TextBox { Margin = new Thickness(1) };
        string shown = null;
        void Show() => box.Text = shown = read() ?? "";
        void Commit()
        {
            // Untouched fields are left alone, as the text shows less precision than there is.
            if ((box.Text ?? "") == shown)
            {
                return;
            }

            string entered = box.Text ?? "";
            message.Text = write(entered) ? "" : $"\"{entered}\" is not a valid value.";
            Refresh();
            Show();
        }

        box.LostFocus += (s, e) => Commit();
        box.KeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && (box.Text ?? "") != shown)
            {
                Show();
                e.Handled = true;
            }
        };
        Show();
        (refresh ?? refreshers).Add(() =>
        {
            // A field with something typed into it keeps it.
            if ((box.Text ?? "") == shown)
            {
                Show();
            }
        });
        return box;
    }

    private void Rebuild()
    {
        segments.Children.Clear();
        rows.Clear();
        rowRefreshers.Clear();
        for (int i = 0; i < editor.Run.Count; i++)
        {
            int index = i;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns) };
            var icon = new Button
            {
                Width = 36,
                Height = 32,
                Padding = new Thickness(2),
                Content = new Image { Source = MainWindow.Decode(editor.Run[index].Icon) },
            };
            icon.Click += (s, e) => PickIcon(x => editor.SetIcon(index, x));
            Place(grid, icon, 0);
            Place(grid, Field(() => editor.Run[index].Name, x => { editor.SetName(index, x); return true; }, rowRefreshers), 1);
            Place(grid, Field(() => editor.SplitTime(index), x => editor.TrySetSplitTime(index, x), rowRefreshers), 2);
            Place(grid, Field(() => editor.SegmentTime(index), x => editor.TrySetSegmentTime(index, x), rowRefreshers), 3);
            Place(grid, Field(() => editor.BestSegment(index), x => editor.TrySetBestSegment(index, x), rowRefreshers), 4);

            var row = new Border { Child = grid, Padding = new Thickness(0, 1), Background = Brushes.Transparent };
            row.AddHandler(GotFocusEvent, (s, e) => Select(index), RoutingStrategies.Bubble);
            row.PointerPressed += (s, e) => Select(index);
            rows.Add(row);
            segments.Children.Add(row);
        }

        Select(Math.Clamp(selected, 0, editor.Run.Count - 1));
    }

    private void Refresh()
    {
        refreshers.ForEach(x => x());
        rowRefreshers.ForEach(x => x());
    }

    private void Select(int index)
    {
        selected = index;
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].Background = i == selected ? Selected : Brushes.Transparent;
        }
    }

    private void Insert(int position)
    {
        editor.Insert(position);
        selected = position;
        Rebuild();
    }

    private void RemoveSegment()
    {
        if (!editor.Remove(selected))
        {
            message.Text = T("The last segment can't be removed.");
        }

        Rebuild();
    }

    private void Move(int direction)
    {
        int target = selected + direction;
        if (target >= 0 && target < editor.Run.Count)
        {
            editor.SwapWithNext(Math.Min(selected, target));
            selected = target;
            Rebuild();
        }
    }

    private void ShowGameIcon()
    {
        gameIcon.Content = editor.Run.GameIcon == null ? T("Icon") : new Image { Source = MainWindow.Decode(editor.Run.GameIcon) };
    }

    private async void PickIcon(Action<System.Drawing.Image> set)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("Choose an icon"),
                FileTypeFilter = [FilePickerFileTypes.ImageAll],
            });
            if (files.Count == 0)
            {
                return;
            }

            // Stored as PNG, whatever was picked, so that the Windows version can read it.
            await using Stream stream = await files[0].OpenReadAsync();
            using var bitmap = new Bitmap(stream);
            using var png = new MemoryStream();
            bitmap.Save(png);
            png.Position = 0;
            set(System.Drawing.Image.FromStream(png));
            ShowGameIcon();
            Rebuild();
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
            message.Text = T("Could not load that image.");
        }
    }
}
