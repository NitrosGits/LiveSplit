using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LiveSplit.Hotkeys;

/// <summary>
/// Named sets of hotkeys. "Default" is the one in hotkeys.txt that existed before profiles, the others
/// are files in a folder next to it. The profile in use, and the one that goes with each splits file, are remembered.
/// </summary>
public sealed class HotkeyProfiles
{
    public const string DefaultName = "Default";

    private readonly string folder;

    /// <param name="folder">The settings folder.</param>
    public HotkeyProfiles(string folder)
    {
        this.folder = folder;
    }

    private string Others => Path.Combine(folder, "hotkey-profiles");
    private string CurrentFile => Path.Combine(folder, "hotkey-profile.txt");
    private string SplitsFile => Path.Combine(folder, "splits-hotkey-profiles.txt");

    /// <summary>The names of all profiles, the default one first.</summary>
    public IReadOnlyList<string> Names =>
    [
        DefaultName,
        .. (Directory.Exists(Others) ? Directory.GetFiles(Others, "*.txt").Select(Path.GetFileNameWithoutExtension) : [])
            .Where(x => x != DefaultName).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase),
    ];

    public bool Exists(string name) => name != null && Names.Contains(name);

    /// <summary>The profile in use. It is the default one if the saved one is gone.</summary>
    public string Current
    {
        get
        {
            string saved = File.Exists(CurrentFile) ? File.ReadAllText(CurrentFile).Trim() : null;
            return Exists(saved) ? saved : DefaultName;
        }
    }

    public string PathOf(string name) => name == DefaultName ? Path.Combine(folder, "hotkeys.txt") : Path.Combine(Others, name + ".txt");

    public HotkeyBindings Load(string name) => HotkeyBindings.Load(PathOf(name));

    public void Save(string name, HotkeyBindings bindings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name)));
        bindings.Save(PathOf(name));
    }

    /// <summary>Whether a name can be a new profile: something that is a file name, and not taken.</summary>
    public bool CanCreate(string name)
    {
        return !string.IsNullOrWhiteSpace(name) && name == name.Trim() && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && name.IndexOfAny(['/', '\\']) < 0 && !Names.Any(x => string.Equals(x, name, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Makes a profile with a copy of the keys of another one.</summary>
    public bool Create(string name, string from)
    {
        if (!CanCreate(name))
        {
            return false;
        }

        Save(name, Load(Exists(from) ? from : DefaultName));
        return true;
    }

    public bool Switch(string name)
    {
        if (!Exists(name))
        {
            return false;
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(CurrentFile, name);
        return true;
    }

    /// <summary>Removes a profile. The default one stays, and the profile in use falls back to it.</summary>
    public bool Delete(string name)
    {
        if (name == DefaultName || !Exists(name))
        {
            return false;
        }

        File.Delete(PathOf(name));
        return true;
    }

    /// <summary>The profile that was in use with the splits file, if it still exists.</summary>
    public string For(string splitsPath)
    {
        if (string.IsNullOrEmpty(splitsPath) || !File.Exists(SplitsFile))
        {
            return null;
        }

        foreach (string line in File.ReadAllLines(SplitsFile))
        {
            string[] parts = line.Split('\t', 2);
            if (parts.Length == 2 && parts[0] == splitsPath && Exists(parts[1]))
            {
                return parts[1];
            }
        }

        return null;
    }

    public void Remember(string splitsPath, string name)
    {
        if (string.IsNullOrEmpty(splitsPath))
        {
            return;
        }

        List<string> lines = File.Exists(SplitsFile) ? File.ReadAllLines(SplitsFile).Where(x => !x.StartsWith(splitsPath + "\t", StringComparison.Ordinal)).ToList() : [];
        lines.Add(splitsPath + "\t" + name);
        Directory.CreateDirectory(folder);
        File.WriteAllLines(SplitsFile, lines);
    }
}
