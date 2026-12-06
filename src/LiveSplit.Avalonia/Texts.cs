using System;
using System.Collections.Generic;
using System.IO;
using LiveSplit.Localization;
using LiveSplit.Model;

namespace LiveSplit.Avalonia;

/// <summary>
/// The language of the application. Texts are looked up by their English wording, first
/// among the ones only this port has, then in the catalog of the Windows version.
/// </summary>
internal static partial class Texts
{
    private static readonly string SettingFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "LiveSplit", "language.txt");

    private static AppLanguage language = AppLanguage.English;

    /// <summary>"" follows the system, otherwise the code of a language such as "zh-CN".</summary>
    public static string Setting { get; private set; } = "";

    public static IReadOnlyList<AppLanguage> Languages
    {
        get
        {
            UiTextCatalog.Initialize(AppContext.BaseDirectory);
            return UiTextCatalog.Languages;
        }
    }

    public static void Load()
    {
        string setting = "";
        try
        {
            setting = File.Exists(SettingFile) ? File.ReadAllText(SettingFile).Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Options.Log.Error(ex);
        }

        Use(setting);
    }

    public static void Choose(string setting)
    {
        Use(setting);
        try
        {
            File.WriteAllText(SettingFile, Setting);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Options.Log.Error(ex);
        }
    }

    private static void Use(string setting)
    {
        UiTextCatalog.Initialize(AppContext.BaseDirectory);
        Setting = LanguageResolver.NormalizeSettingValue(setting);
        language = LanguageResolver.Resolve(Setting);
        OriginalLayout.UseLanguage(language.CultureName);
    }

    public static string T(string english)
    {
        if (string.IsNullOrEmpty(english) || !language.RequiresLocalization)
        {
            return english;
        }

        if (Own.TryGetValue((language.Code, english), out string own) || UiTextCatalog.TryGetTranslation(english, language, out own))
        {
            return own;
        }

        return english;
    }

    /// <summary>Translates the text with its blanks, then fills them in.</summary>
    public static string F(string english, params object[] values) => string.Format(T(english), values);

    /// <summary>Whether a text has a translation, for tests.</summary>
    public static bool Has(string english, AppLanguage language)
        => Own.ContainsKey((language.Code, english)) || UiTextCatalog.TryGetTranslation(english, language, out _);
}
