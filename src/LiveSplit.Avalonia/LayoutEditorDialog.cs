using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiveSplit.Model;

using static LiveSplit.Avalonia.Texts;

namespace LiveSplit.Avalonia;

/// <summary>
/// Changes the components and settings of the layout on show. The layout window behind it
/// follows every change. The result is true for OK.
/// </summary>
internal sealed class LayoutEditorDialog : Window
{
    private static readonly string[] GradientKinds = ["Transparent", "Plain", "Vertical", "Horizontal"];

    private readonly OriginalLayout layout;
    private readonly ListBox components = new() { MinHeight = 200 };
    private readonly StackPanel settings = new() { Spacing = 6 };
    private readonly Button add = new() { Content = T("Add") };
    private readonly Button remove = new() { Content = T("Remove") };
    private readonly Button duplicate = new() { Content = T("Duplicate") };
    private readonly Button up = new() { Content = T("Up") };
    private readonly Button down = new() { Content = T("Down") };
    private bool refreshing;

    public LayoutEditorDialog(OriginalLayout layout)
    {
        this.layout = layout;
        Title = T("Layout Editor");
        Width = 760;
        Height = 600;
        MinWidth = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var kinds = new MenuFlyout();
        foreach (string name in OriginalLayout.AddableComponents)
        {
            var item = new MenuItem { Header = T(name) };
            item.Click += (s, e) =>
            {
                layout.Add(name);
                Refresh();
            };
            kinds.Items.Add(item);
        }

        add.Flyout = kinds;
        remove.Click += (s, e) => Change(layout.Remove);
        duplicate.Click += (s, e) => Change(layout.Duplicate);
        up.Click += (s, e) => Change(layout.MoveUp);
        down.Click += (s, e) => Change(layout.MoveDown);
        components.SelectionChanged += (s, e) =>
        {
            if (!refreshing && components.SelectedIndex >= 0)
            {
                layout.Select(components.SelectedIndex);
                Refresh();
            }
        };

        var left = new DockPanel { Width = 250, Margin = new Thickness(0, 0, 12, 0) };
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { add, remove, duplicate, up, down } };
        foreach (Control button in buttons.Children)
        {
            button.Margin = new Thickness(0, 0, 4, 4);
        }

        DockPanel.SetDock(buttons, Dock.Bottom);
        left.Children.Add(buttons);
        left.Children.Add(components);

        var ok = new Button { Content = T("OK"), IsDefault = true, MinWidth = 80 };
        ok.Click += (s, e) => Close(true);
        var cancel = new Button { Content = T("Cancel"), IsCancel = true, MinWidth = 80 };
        cancel.Click += (s, e) => Close(false);
        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0), Children = { ok, cancel },
        };

        var main = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(left, Dock.Left);
        main.Children.Add(bottom);
        main.Children.Add(left);
        main.Children.Add(new ScrollViewer { Content = settings, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Content = main;
        Refresh();
    }

    private void Change(Action action)
    {
        action();
        Refresh();
    }

    private void Refresh()
    {
        using JsonDocument state = JsonDocument.Parse(layout.EditorState());
        JsonElement root = state.RootElement;

        refreshing = true;
        var names = new List<string>();
        int index = 0;
        foreach (JsonElement name in root.GetProperty("components").EnumerateArray())
        {
            names.Add(new string(' ', 4 * root.GetProperty("indent_levels")[index++].GetInt32()) + name.GetString());
        }

        components.ItemsSource = names;
        components.SelectedIndex = root.GetProperty("selected_component").GetInt32();
        refreshing = false;

        JsonElement can = root.GetProperty("buttons");
        remove.IsEnabled = can.GetProperty("can_remove").GetBoolean();
        duplicate.IsEnabled = can.GetProperty("can_duplicate").GetBoolean();
        up.IsEnabled = can.GetProperty("can_move_up").GetBoolean();
        down.IsEnabled = can.GetProperty("can_move_down").GetBoolean();

        settings.Children.Clear();
        AddSection(root.GetProperty("component_settings"), "Component", false);
        AddSection(root.GetProperty("general_settings"), "Layout", true);
    }

    private void AddSection(JsonElement description, string heading, bool general)
    {
        JsonElement[] fields = description.GetProperty("fields").EnumerateArray().Select(x => x.Clone()).ToArray();
        if (fields.Length == 0)
        {
            return;
        }

        settings.Children.Add(new TextBlock
        {
            Text = F("{0} settings", T(heading)), FontWeight = FontWeight.Bold, FontSize = 15, Margin = new Thickness(0, 8, 0, 2),
        });

        for (int i = 0; i < fields.Length; i++)
        {
            int index = i;
            Action<IntPtr> set = value =>
            {
                if (value == IntPtr.Zero)
                {
                    return;
                }

                if (general)
                {
                    layout.SetGeneralSetting(index, value);
                }
                else
                {
                    layout.SetComponentSetting(index, value);
                }
            };

            string text = fields[i].GetProperty("text").GetString();
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*") };
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            ToolTip.SetTip(label, fields[i].GetProperty("tooltip").GetString());
            Control editor = Editor(fields[i].GetProperty("value"), set);
            Grid.SetColumn(editor, 1);
            row.Children.Add(label);
            row.Children.Add(editor);
            settings.Children.Add(row);
        }
    }

    private static float[] Colour(JsonElement array) => array.EnumerateArray().Select(x => x.GetSingle()).ToArray();

    private static Control Editor(JsonElement field, Action<IntPtr> set)
    {
        JsonProperty tagged = field.EnumerateObject().First();
        string kind = tagged.Name;
        JsonElement value = tagged.Value;

        switch (kind)
        {
            case "Bool":
                var box = new CheckBox { IsChecked = value.GetBoolean() };
                box.IsCheckedChanged += (s, e) => set(SettingValues.Bool(box.IsChecked == true));
                return box;
            case "UInt":
            case "OptionalUInt":
            case "Int":
                return Number(kind, value, set);
            case "String":
            case "OptionalString":
                var text = new TextBox { Text = value.ValueKind == JsonValueKind.String ? value.GetString() : "" };
                text.TextChanged += (s, e) => set(kind == "String"
                    ? SettingValues.String(text.Text ?? "")
                    : SettingValues.OptionalString(string.IsNullOrEmpty(text.Text) ? null : text.Text));
                return text;
            case "OptionalTimingMethod":
                return Choice(["(the current one)", "RealTime", "GameTime"], value.ValueKind == JsonValueKind.String ? value.GetString() : "(the current one)",
                    word => set(SettingValues.OptionalTimingMethod(word.StartsWith('(') ? null : word)));
            case "Color":
                return ColourBox(Colour(value), c => set(SettingValues.Color(c)));
            case "OptionalColor":
                return Optional(value.ValueKind == JsonValueKind.Null ? null : Colour(value), T("Custom color"), c => set(SettingValues.OptionalColor(c)));
            case "Gradient":
                return Gradient(value, false, (k, a, b) => set(SettingValues.Gradient(k, a, b)));
            case "ListGradient":
                return Gradient(value, true, (k, a, b) => set(SettingValues.Gradient(k, a, b)));
            case "LayoutBackground":
                if (value.ValueKind == JsonValueKind.Object && value.EnumerateObject().First().Name == "Image")
                {
                    return new TextBlock { Text = T("(a picture, which cannot be changed here)"), Opacity = 0.7 };
                }

                return Gradient(value, false, (k, a, b) => set(SettingValues.Gradient(k, a, b)));
            case "Font":
                return FontEditor(value, set);
        }

        if (SettingValues.IsChoice(kind))
        {
            return Choice(SettingValues.ChoicesOf(kind), value.GetString(), word => set(SettingValues.Choice(kind, word)));
        }

        return new TextBlock { Text = T("(cannot be changed here)"), Opacity = 0.7 };
    }

    private static Control Number(string kind, JsonElement value, Action<IntPtr> set)
    {
        var box = new TextBox { Text = value.ValueKind == JsonValueKind.Null ? "" : value.GetRawText(), Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        box.TextChanged += (s, e) =>
        {
            if (kind == "Int" && int.TryParse(box.Text, out int signed))
            {
                set(SettingValues.Int(signed));
            }
            else if (kind == "UInt" && uint.TryParse(box.Text, out uint number))
            {
                set(SettingValues.UInt(number));
            }
            else if (kind == "OptionalUInt" && string.IsNullOrWhiteSpace(box.Text))
            {
                set(SettingValues.OptionalUInt(null));
            }
            else if (kind == "OptionalUInt" && uint.TryParse(box.Text, out uint optional))
            {
                set(SettingValues.OptionalUInt(optional));
            }
        };
        return box;
    }

    private static ComboBox Choice(string[] choices, string current, Action<string> chosen)
    {
        var box = new ComboBox { ItemsSource = choices, SelectedItem = current, MinWidth = 200 };
        box.SelectionChanged += (s, e) =>
        {
            if (box.SelectedItem is string word && word != current)
            {
                chosen(word);
            }
        };
        return box;
    }

    // A color as text like #RRGGBBAA, with a swatch showing it.
    private static Control ColourBox(float[] color, Action<float[]> changed)
    {
        var swatch = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        var box = new TextBox { Text = SettingValues.FormatColor(color), Width = 120 };
        void Show(float[] c) => swatch.Background = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(c[3] * 255), (byte)Math.Round(c[0] * 255), (byte)Math.Round(c[1] * 255), (byte)Math.Round(c[2] * 255)));
        Show(color);
        box.TextChanged += (s, e) =>
        {
            float[] parsed = SettingValues.ParseColor(box.Text);
            if (parsed == null)
            {
                box.Foreground = Brushes.IndianRed;
            }
            else
            {
                box.ClearValue(TextBox.ForegroundProperty);
            }
            if (parsed != null)
            {
                Show(parsed);
                changed(parsed);
            }
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { swatch, box } };
    }

    private static Control Optional(float[] color, string label, Action<float[]> changed)
    {
        float[] current = color ?? [1, 1, 1, 1];
        var use = new CheckBox { Content = label, IsChecked = color != null };
        Control box = ColourBox(current, c =>
        {
            current = c;
            if (use.IsChecked == true)
            {
                changed(c);
            }
        });
        box.IsEnabled = color != null;
        use.IsCheckedChanged += (s, e) =>
        {
            box.IsEnabled = use.IsChecked == true;
            changed(use.IsChecked == true ? current : null);
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { use, box } };
    }

    // Gradients, as one kind and up to two colors. Lists may also alternate two colors.
    private static Control Gradient(JsonElement value, bool list, Action<string, float[], float[]> changed)
    {
        string kind = "Transparent";
        float[] first = [0, 0, 0, 1], second = [0, 0, 0, 1];
        JsonElement gradient = value;
        if (list && value.ValueKind == JsonValueKind.Object)
        {
            JsonProperty entry = value.EnumerateObject().First();
            if (entry.Name == "Alternating")
            {
                kind = "Alternating";
                first = Colour(entry.Value[0].ValueKind == JsonValueKind.Array ? entry.Value[0] : entry.Value);
                second = entry.Value[0].ValueKind == JsonValueKind.Array ? Colour(entry.Value[1]) : first;
                gradient = default;
            }
            else
            {
                gradient = entry.Value;
            }
        }

        if (gradient.ValueKind == JsonValueKind.Object)
        {
            JsonProperty entry = gradient.EnumerateObject().First();
            kind = entry.Name;
            if (entry.Value.ValueKind == JsonValueKind.Array && entry.Value.GetArrayLength() > 0)
            {
                bool two = entry.Value[0].ValueKind == JsonValueKind.Array;
                first = Colour(two ? entry.Value[0] : entry.Value);
                second = two ? Colour(entry.Value[1]) : first;
            }
        }

        string[] kinds = list ? [.. GradientKinds, "Alternating"] : GradientKinds;
        var colors = new StackPanel { Spacing = 4 };
        var panel = new StackPanel { Spacing = 4 };
        Action update = () => changed(kind, first, second);
        void Build()
        {
            colors.Children.Clear();
            if (kind != "Transparent")
            {
                colors.Children.Add(ColourBox(first, c => { first = c; update(); }));
            }

            if (kind is "Vertical" or "Horizontal" or "Alternating")
            {
                colors.Children.Add(ColourBox(second, c => { second = c; update(); }));
            }
        }

        panel.Children.Add(Choice(kinds, kind, word =>
        {
            kind = word;
            Build();
            update();
        }));
        panel.Children.Add(colors);
        Build();
        return panel;
    }

    private static Control FontEditor(JsonElement value, Action<IntPtr> set)
    {
        bool custom = value.ValueKind == JsonValueKind.Object;
        string Get(string name, string fallback) => custom && value.TryGetProperty(name, out JsonElement x) ? x.GetString() : fallback;
        string family = Get("family", ""), style = Get("style", "normal"), weight = Get("weight", "normal"), stretch = Get("stretch", "normal");

        var use = new CheckBox { Content = T("Custom font"), IsChecked = custom };
        var name = new TextBox { Text = family, Watermark = T("Family name"), Width = 220 };
        var details = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Apply() => set(use.IsChecked == true ? SettingValues.Font(family, style, weight, stretch) : SettingValues.Font(null, null, null, null));
        name.TextChanged += (s, e) =>
        {
            family = name.Text ?? "";
            if (use.IsChecked == true && family.Length > 0)
            {
                Apply();
            }
        };
        details.Children.Add(Choice(SettingValues.FontStyles, style, x => { style = x; Apply(); }));
        details.Children.Add(Choice(SettingValues.FontWeights, weight, x => { weight = x; Apply(); }));
        details.Children.Add(Choice(SettingValues.FontStretches, stretch, x => { stretch = x; Apply(); }));
        var fields = new StackPanel { Spacing = 4, IsEnabled = custom, Children = { name, details } };
        use.IsCheckedChanged += (s, e) =>
        {
            fields.IsEnabled = use.IsChecked == true;
            if (use.IsChecked != true || family.Length > 0)
            {
                Apply();
            }
        };
        return new StackPanel { Spacing = 4, Children = { use, fields } };
    }
}
