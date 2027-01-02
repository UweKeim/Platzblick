using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Platzblick;

internal record FeedbackReport(Guid Id, string Lang, string Kind, string Message, string? Email, string? Environment, byte[]? Image);
internal record FeedbackResult(string Status, string? Reference = null, int RetrySeconds = 0);
internal record PublicIssue(int Number, string Title, string State, string? FixedIn);

internal sealed class FeedbackClient
{
    const string Endpoint = "https://platzblick.uwe.co/api/feedback";
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 512 * 1024, Timeout = TimeSpan.FromSeconds(35)
    };
    static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    internal HttpClient Http { get; init; } = Client;
    readonly Dictionary<string, Guid> pending = [];
    sealed record Receipt(bool Ok, string? Reference);
    sealed record Catalog(PublicIssue[]? Issues);

    internal static bool ValidEmail(string email) => email.Length == 0 ||
        email.Length <= 254 && email.All(c => c is > ' ' and < '\x7f') &&
        MailAddress.TryCreate(email, out var address) && address.Address == email &&
        address.Host.Contains('.') && !address.Host.EndsWith('.');

    internal async Task<FeedbackResult> Send(FeedbackReport report, CancellationToken token)
    {
        // Keep only a fingerprint for retries, never the submitted text or original image.
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(report, Json)));
        if (!pending.TryGetValue(key, out var id)) pending[key] = id = Guid.NewGuid();
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(report with { Id = id }, Json));
        content.Headers.ContentType = new("application/json");
        using var response = await Http.PostAsync(Endpoint, content, token).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var receipt = JsonSerializer.Deserialize<Receipt>(await response.Content.ReadAsByteArrayAsync(token), Json);
                if (receipt is { Ok: true, Reference: { } reference } && Regex.IsMatch(reference, @"\APB-[A-F0-9]{12}\z"))
                {
                    pending.Clear();
                    return new("FeedbackSent", reference);
                }
                return new("FeedbackUncertain");
            case HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or
                HttpStatusCode.UnsupportedMediaType or HttpStatusCode.UnprocessableEntity:
                return new("FeedbackInvalid");
            case HttpStatusCode.TooManyRequests:
                var retry = response.Headers.RetryAfter;
                var wait = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow;
                return wait?.TotalSeconds is > 0 and <= int.MaxValue
                    ? new("FeedbackWait", RetrySeconds: (int)Math.Ceiling(wait.Value.TotalSeconds))
                    : new("FeedbackLimit");
            case HttpStatusCode.ServiceUnavailable:
                return new("FeedbackFailed");
            default:
                return new("FeedbackUncertain");
        }
    }

    internal async Task<PublicIssue[]> GetIssues(CancellationToken token)
    {
        using var response = await Http.GetAsync(Endpoint + "/issues", token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) return [];
        var data = JsonSerializer.Deserialize<Catalog>(await response.Content.ReadAsByteArrayAsync(token), Json);
        return (data?.Issues ?? []).Where(i => i is { Number: > 0, State: "open" or "closed", Title.Length: > 0 and <= 256 }
            && !i.Title.Any(char.IsControl)).Take(500).ToArray();
    }

    internal static IEnumerable<PublicIssue> Similar(PublicIssue[] issues, string text, string language)
    {
        IEnumerable<string> Words(string value)
        {
            value = language == "tr" ? value.ToLower(CultureInfo.GetCultureInfo("tr-TR")) : value.ToLowerInvariant();
            if (language == "uk") value = Regex.Replace(value, @"(?<=[а-яіїєґ])['’ʼ](?=[а-яіїєґ])", "");
            var unsegmented = language is "ja" or "zh-hans" or "zh-hant";
            if (unsegmented || language is "ko" or "cs" or "ro" or "el" or "vi")
            {
                try
                {
                    value = language == "el"
                        ? value.Normalize(NormalizationForm.FormD).Replace("\u0301", "").Replace('ς', 'σ').Normalize(NormalizationForm.FormC)
                        : value.Normalize(unsegmented ? NormalizationForm.FormKC : NormalizationForm.FormC);
                }
                catch (ArgumentException) { return []; } // Unvollständige UTF-16-Eingabe beim Tippen.
            }
            if (language == "ro") value = value.Replace('ş', 'ș').Replace('ţ', 'ț');
            if (language == "sv") value = value.Replace("a\u030A", "å").Replace("a\u0308", "ä").Replace("o\u0308", "ö");
            if (language == "ru") value = value.Replace('ё', 'е').Replace("е\u0308", "е");
            // Chinese and Japanese compounds can appear within a sentence without spaces.
            if (unsegmented)
                return Regex.Matches(value, @"(?=([一-鿿々]{2}|[ァ-ヺー]{3}))|[a-z0-9]{4,}")
                    .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value)
                    .Where(w => w is not ("platzblick" or "with" or "that" or "when" or "this" or "from"));
            // Match Hangul nouns even with attached particles (폴더, 폴더를).
            if (language == "ko")
                return Regex.Matches(value, @"(?=([가-힣]{2}))|[a-z0-9]{4,}")
                    .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value)
                    .Where(w => w is not ("platzblick" or "with" or "that" or "when" or "this" or "from" or
                        "니다" or "습니" or "합니" or "입니" or "하는" or "에서" or "하고" or "하면"));
            // Thai has no regular word separators. Keep tone marks with the preceding letter.
            if (language == "th")
                return Regex.Matches(value, @"(?=((?:[ก-ะาำเ-ๅ]\p{M}*){4}))|([a-z0-9]{4,})")
                    .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value)
                    .Where(w => w is not ("platzblick" or "with" or "that" or "when" or "this" or "from"));
            return Regex.Split(value, @"[^\p{L}\d]+").Where(w => w.Length >= 4 &&
                w is not ("platzblick" or "nicht" or "einen" or "eine" or "einer" or "wird" or "with" or "that" or "when" or "this" or "from") &&
                (language != "es" || w is not ("para" or "como" or "cuando" or "desde" or "esta" or "este" or
                    "esto" or "está" or "después" or "pero" or "sobre" or "tiene")) &&
                (language != "pt" || w is not ("para" or "como" or "quando" or "desde" or "esta" or "este" or
                    "isso" or "está" or "depois" or "sobre" or "mais" or "pelo" or "pela" or "também" or "você")) &&
                (language != "it" || w is not ("anche" or "come" or "dalla" or "delle" or "della" or "dello" or "degli" or
                    "dopo" or "mentre" or "nella" or "nelle" or "quando" or "questa" or "questo" or "sono" or "sulla")) &&
                (language != "nl" || w is not ("deze" or "door" or "geen" or "heeft" or "hier" or "maar" or "meer" or
                    "naar" or "niet" or "over" or "voor" or "wanneer" or "wordt" or "zijn")) &&
                (language != "pl" || w is not ("albo" or "bardzo" or "chociaż" or "gdzie" or "jednak" or "jeszcze" or "jeśli" or "kiedy" or
                    "która" or "które" or "których" or "który" or "mimo" or "mojej" or "mojego" or "można" or "oraz" or "podczas" or
                    "ponieważ" or "przed" or "przez" or "tego" or "teraz" or "tylko" or "wtedy")) &&
                (language != "uk" || w is not ("дуже" or "зараз" or "коли" or "лише" or "мені" or "можна" or "після" or
                    "перед" or "проте" or "тільки" or "тому" or "тоді" or "через" or "цього" or "якщо" or "який" or "яких")) &&
                (language != "tr" || w is not ("platzblıck" or "ancak" or "bazen" or "benim" or "biraz" or "böyle" or "burada" or "çünkü" or "daha" or
                    "değil" or "diğer" or "eğer" or "gibi" or "hangi" or "kadar" or "nasıl" or "neden" or "önce" or "sadece" or
                    "sonra" or "şimdi" or "şöyle" or "tekrar" or "veya" or "yine")) &&
                (language != "id" || w is not ("akan" or "anda" or "atau" or "bisa" or "dalam" or "dari" or "dengan" or "hanya" or "ingin" or "jika" or
                    "juga" or "karena" or "ketika" or "lagi" or "masih" or "pada" or "saat" or "saja" or "saya" or
                    "sekarang" or "setelah" or "sudah" or "tidak" or "untuk" or "yang")) &&
                (language != "vi" || w is not ("chưa" or "cũng" or "đang" or "được" or "hoặc" or "không" or "luôn" or "muốn" or "những" or "nhưng" or "thấy" or "trong" or "trước" or "vẫn" or "với")) &&
                (language != "ms" || w is not ("anda" or "atau" or "bagi" or "boleh" or "dalam" or "dari" or "daripada" or
                    "dengan" or "jika" or "juga" or "kerana" or "ketika" or "pada" or "saya" or "selepas" or "semasa" or
                    "sudah" or "tetapi" or "tidak" or "untuk" or "yang")) &&
                (language != "el" || w is not ("ακομα" or "αλλα" or "αυτο" or "αυτα" or "αυτη" or "αυτοσ" or "γιατι" or
                    "ειμαι" or "ειναι" or "εδω" or "εκει" or "επειτα" or "ετσι" or "θελω" or "καθε" or "κατα" or "μεσα" or "μεχρι" or
                    "μπορω" or "μονο" or "οταν" or "οπου" or "παντα" or "παλι" or "πριν" or "τοτε" or "τωρα" or "χωρισ")) &&
                (language != "cs" || w is not ("bylo" or "chci" or "jako" or "jsem" or "jsou" or "když" or "která" or "které" or "který" or
                    "může" or "nebo" or "není" or "potom" or "proč" or "před" or "tato" or "tedy" or "tento" or "toto" or "také" or "vždy")) &&
                (language != "ro" || w is not ("acum" or "atunci" or "aceea" or "acest" or "aceasta" or "aceste" or
                    "care" or "ceea" or "cine" or "când" or "dacă" or "deoarece" or "doar" or "după" or "este" or "fost" or
                    "înainte" or "încât" or "lângă" or "numai" or "pentru" or "peste" or "poate" or "prin" or "spre" or "sunt" or "toate" or "totuși" or "unde")) &&
                (language != "sv" || w is not ("alla" or "bara" or "blev" or "blir" or "från" or "efter" or "eller" or "finns" or "före" or "genom" or
                    "göra" or "inte" or "kunna" or "mina" or "mitt" or "måste" or "några" or "något" or "också" or "sedan" or
                    "till" or "utan" or "vara" or "varför" or "vilken")) &&
                (language != "ru" || w is not ("более" or "было" or "если" or "есть" or "когда" or "который" or "меня" or "можно" or
                    "нужно" or "очень" or "перед" or "после" or "потом" or "почему" or "сейчас" or "теперь" or
                    "тогда" or "только" or "через" or "чтобы" or "этого" or "этом")));
        }
        var words = Words(text).ToHashSet();
        return issues.Select(i => (Issue: i, Score: Words(i.Title).Intersect(words).Count()))
            .Where(item => item.Score > 0).OrderByDescending(item => item.Score).Take(3).Select(item => item.Issue);
    }
}
