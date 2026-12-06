// The splits files opened most recently, newest first.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LiveSplit.Model;

public class RecentFiles(string listPath)
{
    private const int Limit = 10;

    public IReadOnlyList<string> Load()
    {
        try
        {
            return File.Exists(listPath) ? File.ReadAllLines(listPath) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Options.Log.Error(ex);
            return [];
        }
    }

    public void Add(string path)
    {
        string full = Path.GetFullPath(path);
        Save([full, .. Load().Where(x => x != full).Take(Limit - 1)]);
    }

    /// <summary>
    /// Replaces the history, newest first.
    /// </summary>
    public void Save(IEnumerable<string> paths)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(listPath)));
            File.WriteAllLines(listPath, paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Losing the history must not make opening or saving splits fail.
            Options.Log.Error(ex);
        }
    }
}
