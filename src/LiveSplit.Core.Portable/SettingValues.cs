// Values for the settings of the layout editor, in the form livesplit-core takes them.
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LiveSplit.Model;

/// <summary>Each of these gives a value that the editor takes over when it is handed in.</summary>
public static class SettingValues
{
    /// <summary>The choices for the settings that are one of a few words, by the kind of setting.</summary>
    public static readonly (string Kind, string[] Choices)[] Choices =
    [
        ("Accuracy", ["Seconds", "Tenths", "Hundredths", "Milliseconds"]),
        ("DigitsFormat", ["SingleDigitSeconds", "DoubleDigitSeconds", "SingleDigitMinutes", "DoubleDigitMinutes", "SingleDigitHours", "DoubleDigitHours"]),
        ("Alignment", ["Auto", "Left", "Center"]),
        ("ColumnKind", ["Time", "Variable"]),
        ("ColumnStartWith", ["Empty", "ComparisonTime", "ComparisonSegmentTime", "PossibleTimeSave"]),
        ("ColumnUpdateWith", ["DontUpdate", "SplitTime", "Delta", "DeltaWithFallback", "SegmentTime", "SegmentDelta", "SegmentDeltaWithFallback"]),
        ("ColumnUpdateTrigger", ["OnStartingSegment", "Contextual", "OnEndingSegment"]),
        ("SubsplitDisplayMode", ["Flat", "CurrentGroupExpanded", "AllGroupsExpanded"]),
        ("LayoutDirection", ["Vertical", "Horizontal"]),
        ("DeltaGradient", ["DeltaPlain", "DeltaVertical", "DeltaHorizontal"]),
    ];

    public static readonly string[] FontStyles = ["normal", "italic"];

    public static readonly string[] FontWeights =
        ["thin", "extra-light", "light", "semi-light", "normal", "medium", "semi-bold", "bold", "extra-bold", "black", "extra-black"];

    public static readonly string[] FontStretches =
        ["ultra-condensed", "extra-condensed", "condensed", "semi-condensed", "normal", "semi-expanded", "expanded", "extra-expanded", "ultra-expanded"];

    public static bool IsChoice(string kind) => Array.Exists(Choices, x => x.Kind == kind);

    public static string[] ChoicesOf(string kind) => Array.Find(Choices, x => x.Kind == kind).Choices;

    public static IntPtr Bool(bool value) => SettingValue_from_bool(value);
    public static IntPtr UInt(uint value) => SettingValue_from_uint(value);
    public static IntPtr Int(int value) => SettingValue_from_int(value);
    public static IntPtr String(string value) => SettingValue_from_string(Utf8(value));

    public static IntPtr OptionalUInt(uint? value) => value is { } x ? SettingValue_from_optional_uint(x) : SettingValue_from_optional_empty_uint();
    public static IntPtr OptionalString(string value) => value == null ? SettingValue_from_optional_empty_string() : SettingValue_from_optional_string(Utf8(value));

    public static IntPtr OptionalTimingMethod(string value)
        => value == null ? SettingValue_from_optional_empty_timing_method() : SettingValue_from_optional_timing_method(Utf8(value));

    public static IntPtr Color(float[] c) => SettingValue_from_color(c[0], c[1], c[2], c[3]);
    public static IntPtr OptionalColor(float[] c) => c == null ? SettingValue_from_optional_empty_color() : SettingValue_from_optional_color(c[0], c[1], c[2], c[3]);

    public static IntPtr Gradient(string kind, float[] first, float[] second) => kind switch
    {
        "Transparent" => SettingValue_from_transparent_gradient(),
        // A color on its own is taken as a plain gradient.
        "Plain" => SettingValue_from_color(first[0], first[1], first[2], first[3]),
        "Horizontal" => SettingValue_from_horizontal_gradient(first[0], first[1], first[2], first[3], second[0], second[1], second[2], second[3]),
        "Alternating" => SettingValue_from_alternating_gradient(first[0], first[1], first[2], first[3], second[0], second[1], second[2], second[3]),
        _ => SettingValue_from_vertical_gradient(first[0], first[1], first[2], first[3], second[0], second[1], second[2], second[3]),
    };

    public static IntPtr Font(string family, string style, string weight, string stretch)
        => family == null ? SettingValue_from_empty_font() : SettingValue_from_font(Utf8(family), Utf8(style), Utf8(weight), Utf8(stretch));

    /// <returns>Null for a word that is not one of the <see cref="Choices"/>.</returns>
    public static IntPtr Choice(string kind, string value)
    {
        byte[] word = Utf8(value);
        return kind switch
        {
            "Accuracy" => SettingValue_from_accuracy(word),
            "DigitsFormat" => SettingValue_from_digits_format(word),
            "Alignment" => SettingValue_from_alignment(word),
            "ColumnKind" => SettingValue_from_column_kind(word),
            "ColumnStartWith" => SettingValue_from_column_start_with(word),
            "ColumnUpdateWith" => SettingValue_from_column_update_with(word),
            "ColumnUpdateTrigger" => SettingValue_from_column_update_trigger(word),
            "SubsplitDisplayMode" => SettingValue_from_subsplit_display_mode(word),
            "LayoutDirection" => SettingValue_from_layout_direction(word),
            "DeltaGradient" => SettingValue_from_delta_gradient(word),
            _ => IntPtr.Zero,
        };
    }

    /// <summary>"#RRGGBB" or "#RRGGBBAA".</summary>
    public static float[] ParseColor(string text)
    {
        text = text?.Trim().TrimStart('#') ?? "";
        if ((text.Length != 6 && text.Length != 8) || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
        {
            return null;
        }

        if (text.Length == 6)
        {
            value = (value << 8) | 0xFF;
        }

        return [(value >> 24) / 255f, ((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f];
    }

    public static string FormatColor(float[] c)
    {
        static int Byte(float x) => (int)Math.Round(Math.Clamp(x, 0, 1) * 255);
        return $"#{Byte(c[0]):X2}{Byte(c[1]):X2}{Byte(c[2]):X2}{Byte(c[3]):X2}";
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes((text ?? "") + "\0");

    private const string Library = "livesplit_core";

    [DllImport(Library)] private static extern IntPtr SettingValue_from_bool([MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_uint(uint value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_uint(uint value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_empty_uint();
    [DllImport(Library)] private static extern IntPtr SettingValue_from_int(int value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_string(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_string(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_empty_string();
    [DllImport(Library)] private static extern IntPtr SettingValue_from_accuracy(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_digits_format(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_timing_method(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_empty_timing_method();
    [DllImport(Library)] private static extern IntPtr SettingValue_from_color(float r, float g, float b, float a);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_color(float r, float g, float b, float a);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_optional_empty_color();
    [DllImport(Library)] private static extern IntPtr SettingValue_from_transparent_gradient();
    [DllImport(Library)] private static extern IntPtr SettingValue_from_vertical_gradient(float r1, float g1, float b1, float a1, float r2, float g2, float b2, float a2);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_horizontal_gradient(float r1, float g1, float b1, float a1, float r2, float g2, float b2, float a2);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_alternating_gradient(float r1, float g1, float b1, float a1, float r2, float g2, float b2, float a2);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_alignment(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_column_kind(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_column_start_with(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_column_update_with(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_column_update_trigger(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_subsplit_display_mode(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_layout_direction(byte[] value);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_font(byte[] family, byte[] style, byte[] weight, byte[] stretch);
    [DllImport(Library)] private static extern IntPtr SettingValue_from_empty_font();
    [DllImport(Library)] private static extern IntPtr SettingValue_from_delta_gradient(byte[] value);
}
