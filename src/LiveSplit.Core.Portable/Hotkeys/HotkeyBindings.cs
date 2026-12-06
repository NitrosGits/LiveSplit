using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LiveSplit.Hotkeys;

/// <summary>
/// Which key does what. Keys are written like "Numpad1" or "Ctrl + Shift + KeyS".
/// </summary>
public sealed class HotkeyBindings
{
    private readonly Dictionary<HotkeyAction, string> keys;

    private HotkeyBindings(IEnumerable<KeyValuePair<HotkeyAction, string>> keys)
    {
        this.keys = new Dictionary<HotkeyAction, string>(keys);
    }

    /// <summary>
    /// The same keys that the Windows version starts out with.
    /// </summary>
    public static HotkeyBindings Default()
    {
        return new HotkeyBindings(new Dictionary<HotkeyAction, string>
        {
            [HotkeyAction.Split] = "Numpad1",
            [HotkeyAction.Reset] = "Numpad3",
            [HotkeyAction.UndoSplit] = "Numpad8",
            [HotkeyAction.SkipSplit] = "Numpad2",
            [HotkeyAction.PreviousComparison] = "Numpad4",
            [HotkeyAction.NextComparison] = "Numpad6",
        });
    }

    /// <summary>
    /// The actions that have a key.
    /// </summary>
    public IReadOnlyDictionary<HotkeyAction, string> Keys => keys;

    public HotkeyBindings Copy()
    {
        return new HotkeyBindings(keys);
    }

    public string this[HotkeyAction action] => keys.GetValueOrDefault(action);

    /// <summary>
    /// Gives an action a key, or none. A key does only one thing, so any other action loses it.
    /// </summary>
    public void Set(HotkeyAction action, string key)
    {
        foreach (HotkeyAction other in keys.Where(x => x.Value == key).Select(x => x.Key).ToList())
        {
            keys.Remove(other);
        }

        if (key == null)
        {
            keys.Remove(action);
        }
        else
        {
            keys[action] = key;
        }
    }

    public HotkeyAction? Find(string key)
    {
        foreach ((HotkeyAction action, string bound) in keys)
        {
            if (bound == key)
            {
                return action;
            }
        }

        return null;
    }

    /// <returns>The saved bindings, or the default ones if none have been saved.</returns>
    public static HotkeyBindings Load(string path)
    {
        if (!File.Exists(path))
        {
            return Default();
        }

        var bindings = new HotkeyBindings([]);
        foreach (string line in File.ReadAllLines(path))
        {
            string[] parts = line.Split('=', 2);
            if (parts.Length == 2 && Enum.TryParse(parts[0], out HotkeyAction action) && parts[1].Length > 0)
            {
                bindings.Set(action, parts[1]);
            }
        }

        return bindings;
    }

    public void Save(string path)
    {
        // Actions without a key are written too, so that the file says all there is.
        File.WriteAllLines(path, Enum.GetValues<HotkeyAction>().Select(x => $"{x}={this[x]}"));
    }
}
