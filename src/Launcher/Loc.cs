using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia.Markup.Xaml;

namespace Anomaly.Launcher;

/// <summary>
/// Localized texts (Lang/en.json, Lang/ru.json). Views read their texts when built, so a language change rebuilds the
/// current view (<see cref="Changed"/>).
/// </summary>
public static class Loc
{
    public static readonly IReadOnlyList<Language> Languages = [new("en", "English"), new("ru", "Русский")];

    static readonly Dictionary<string, string> English = Load("en");
    static Dictionary<string, string> _strings = English;

    public static string Language { get; private set; } = "en";

    public static event Action? Changed;

    /// <summary>Switches to <paramref name="language"/>; null or unknown picks the system language.</summary>
    public static void Set(string? language)
    {
        if (!Languages.Any(l => l.Code == language))
            language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (!Languages.Any(l => l.Code == language))
            language = "en";
        Language = language!;
        _strings = Load(Language);
        Changed?.Invoke();
    }

    public static string Get(string key) => _strings.GetValueOrDefault(key) ?? English.GetValueOrDefault(key) ?? key;

    public static string Format(string key, params object?[] args) => string.Format(Get(key), args);

    /// <summary>The text for a failure code (<c>Error_code</c>).</summary>
    public static string Error(string code) => _strings.ContainsKey("Error_" + code) ? Get("Error_" + code) : Get("Error_server_error");

    public static Dictionary<string, string> Load(string language)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Anomaly.Launcher.Lang.{language}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}

public record Language(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>The <c>l:T</c> markup extension: the text for a key in the current language.</summary>
public sealed class T(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.Get(key);
}
