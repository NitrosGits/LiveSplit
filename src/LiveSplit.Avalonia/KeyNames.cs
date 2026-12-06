using Avalonia.Input;

namespace LiveSplit.Avalonia;

internal static class KeyNames
{
    /// <returns>
    /// The name the hotkey library has for the pressed key and its modifiers, or null for
    /// modifiers on their own and keys that can't be bound.
    /// </returns>
    public static string From(KeyEventArgs e)
    {
        // Physical keys, so that a binding means the same here as it does to the global hook.
        PhysicalKey pressed = e.PhysicalKey;
        string name = pressed.ToString();
        string key = pressed switch
        {
            >= PhysicalKey.A and <= PhysicalKey.Z when name.Length == 1 => "Key" + name,
            _ when name.StartsWith("NumPad") => "Numpad" + name["NumPad".Length..],
            _ when name.StartsWith("Digit") || name.StartsWith("Arrow") => name,
            _ when name.Length is 2 or 3 && name[0] == 'F' && char.IsDigit(name[1]) => name,
            PhysicalKey.Space or PhysicalKey.Enter or PhysicalKey.Tab or PhysicalKey.Backspace
                or PhysicalKey.Insert or PhysicalKey.Delete or PhysicalKey.Home or PhysicalKey.End
                or PhysicalKey.PageUp or PhysicalKey.PageDown or PhysicalKey.Minus or PhysicalKey.Equal
                or PhysicalKey.BracketLeft or PhysicalKey.BracketRight or PhysicalKey.Backslash
                or PhysicalKey.Semicolon or PhysicalKey.Quote or PhysicalKey.Comma or PhysicalKey.Period
                or PhysicalKey.Slash or PhysicalKey.Backquote => name,
            _ => null,
        };

        if (key == null)
        {
            return null;
        }

        string modifiers = "";
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            modifiers += "Ctrl + ";
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            modifiers += "Alt + ";
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            modifiers += "Shift + ";
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            modifiers += "Meta + ";
        }

        return modifiers + key;
    }
}
