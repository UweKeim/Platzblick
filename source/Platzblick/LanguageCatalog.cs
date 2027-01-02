using System.Globalization;
using System.Text.Json;
using System.Windows;

namespace Platzblick;

internal sealed record AppLanguage(UiLanguage Profile, string Code, string Name, CultureInfo Culture,
    FlowDirection Direction, string? Fallback, string Home, string History);

internal sealed class LanguageCatalog
{
    internal static readonly LanguageCatalog Current = Load();
    internal AppLanguage[] Options { get; }
    readonly AppLanguage fallback;

    static LanguageCatalog Load()
    {
        using var stream = typeof(LanguageCatalog).Assembly.GetManifestResourceStream("Platzblick.languages.json")!;
        return new(stream);
    }

    internal LanguageCatalog(Stream stream)
    {
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        Options = root.GetProperty("languages").EnumerateArray()
            .Where(item => item.GetProperty("enabled").GetBoolean())
            .Select(item =>
            {
                string Value(string key) => item.GetProperty(key).GetString()!;
                var routes = item.GetProperty("routes");
                return new AppLanguage(Enum.Parse<UiLanguage>(Value("profile")), Value("code"), Value("name"),
                    CultureInfo.GetCultureInfo(Value("culture")),
                    Value("direction") == "rtl" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    item.GetProperty("fallback").GetString(), routes.GetProperty("home").GetString()!,
                    routes.GetProperty("history").GetString()!);
            })
            .Where(option => TextExtension.HasLanguage(option.Code)).ToArray();
        fallback = Options.SingleOrDefault(option => option.Code == root.GetProperty("default").GetString())
            ?? Options.Single(option => option.Code == "de");
    }

    internal UiLanguage ReadProfile(string? value) =>
        Options.FirstOrDefault(option => option.Profile.ToString() == value)?.Profile ?? UiLanguage.Auto;

    internal AppLanguage Resolve(UiLanguage choice, CultureInfo system)
    {
        if (choice != UiLanguage.Auto && Options.FirstOrDefault(o => o.Profile == choice) is { } selected)
            return selected;
        if (system.TwoLetterISOLanguageName == "zh")
        {
            var parts = system.Name.ToLowerInvariant().Split('-');
            var code = parts.ElementAtOrDefault(1) switch
            {
                "hant" or "cht" or "tw" or "hk" or "mo" => "zh-hant",
                _ => "zh-hans"
            };
            return Options.FirstOrDefault(o => o.Code == code) ?? fallback;
        }
        for (var culture = system; culture.Name.Length > 0; culture = culture.Parent)
            foreach (var option in Options)
                if (option.Code.Equals(culture.Name, StringComparison.OrdinalIgnoreCase)) return option;
        return fallback;
    }

    internal string ReleaseText(JsonElement text, AppLanguage language)
    {
        for (int i = 0; i < Options.Length; i++)
        {
            // A change already uses "id" for its identifier.
            var key = language.Code == "id" && text.TryGetProperty("category", out _) ? "id-ID" : language.Code;
            if (text.TryGetProperty(key, out var value)) return value.GetString()!;
            if (language.Fallback == null) break;
            language = Options.SingleOrDefault(o => o.Code == language.Fallback) ?? fallback;
        }
        throw new InvalidDataException("Release text missing");
    }
}
