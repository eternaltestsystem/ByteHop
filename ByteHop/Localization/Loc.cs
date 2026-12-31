using System;
using System.Collections.Generic;
using System.Globalization;

namespace ByteHop.Localization;

/// <summary>
/// The texts of the interface in the chosen language. The German text is the key: it is what the code and the
/// views say, and <see cref="English"/> holds its translation. A missing translation shows the German text, which
/// <c>tools/check-translations.py</c> reports before that can happen.
/// </summary>
public static class Loc
{
    private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>"de" or "en".</summary>
    public static string Language { get; private set; } = "de";

    public static bool IsEnglish => Language == "en";

    /// <summary>For numbers and dates in texts: decimal comma in German, point in English.</summary>
    public static CultureInfo Culture => IsEnglish ? EnglishCulture : GermanCulture;

    /// <summary>Raised on the thread that changed the language, after the change.</summary>
    public static event EventHandler? LanguageChanged;

    /// <summary>Switches the language; anything but "en" is German, the language the texts are written in.</summary>
    public static void SetLanguage(string? code)
    {
        var language = code == "en" ? "en" : "de";
        if (language == Language)
        {
            return;
        }

        Language = language;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The text in the current language.</summary>
    public static string T(string german) =>
        IsEnglish && English.Texts.TryGetValue(german, out var english) ? english : german;

    /// <summary>A text with placeholders <c>{0}</c>, <c>{1}</c> … in the current language.</summary>
    public static string F(string german, params object?[] args) => string.Format(Culture, T(german), args);

    /// <summary>A date as the language writes it: 25.12.2026 or 25/12/2026.</summary>
    public static string Date(DateTimeOffset date) => date.ToString(IsEnglish ? "dd/MM/yyyy" : "dd.MM.yyyy", Culture);

    /// <summary>All texts that have a translation, for the check that none is missing.</summary>
    internal static IReadOnlyDictionary<string, string> Translations => English.Texts;
}
