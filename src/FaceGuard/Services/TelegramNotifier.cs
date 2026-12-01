using System.Net.Http.Headers;
using System.Text.Json;

namespace FaceGuard.Services;

/// <summary>
/// Sends intruder alerts through the Telegram Bot API.
/// Telegram bots cannot message a phone number directly: the recipient must first open the bot and
/// press Start, which gives a numeric chat ID that FaceGuard sends to.
/// </summary>
public static class TelegramNotifier
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task SendPhotoAsync(string botToken, string chatId, byte[] jpeg, string caption, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(chatId), "chat_id");
        content.Add(new StringContent(caption), "caption");
        var photo = new ByteArrayContent(jpeg);
        photo.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        content.Add(photo, "photo", "intruder.jpg");

        await PostAsync(botToken, "sendPhoto", content, ct).ConfigureAwait(false);
    }

    public static async Task SendMessageAsync(string botToken, string chatId, string text, CancellationToken ct = default)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["chat_id"] = chatId,
            ["text"] = text
        });
        await PostAsync(botToken, "sendMessage", content, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the most recent private chat that messaged the bot (after the user sends the bot any message),
    /// or null if none was found.
    /// </summary>
    public static async Task<(string ChatId, string Name)?> FindLatestChatAsync(string botToken, CancellationToken ct = default)
    {
        using HttpResponseMessage response = await Http.GetAsync(BuildUrl(botToken, "getUpdates"), ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = ParseAndEnsureOk(response, body);

        (string, string)? latest = null;
        foreach (JsonElement update in doc.RootElement.GetProperty("result").EnumerateArray())
        {
            if (!update.TryGetProperty("message", out JsonElement message) ||
                !message.TryGetProperty("chat", out JsonElement chat) ||
                !chat.TryGetProperty("id", out JsonElement id))
            {
                continue;
            }

            string name = chat.TryGetProperty("first_name", out JsonElement first) ? first.GetString() ?? "" : "";
            if (string.IsNullOrEmpty(name) && chat.TryGetProperty("title", out JsonElement title))
            {
                name = title.GetString() ?? "";
            }
            latest = (id.GetRawText(), name);
        }
        return latest;
    }

    public static bool LooksLikeBotToken(string? token) =>
        !string.IsNullOrWhiteSpace(token) && token.Contains(':') && !token.Any(char.IsWhiteSpace);

    private static async Task PostAsync(string botToken, string method, HttpContent content, CancellationToken ct)
    {
        using HttpResponseMessage response = await Http.PostAsync(BuildUrl(botToken, method), content, ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using JsonDocument _ = ParseAndEnsureOk(response, body);
    }

    private static string BuildUrl(string botToken, string method) =>
        $"https://api.telegram.org/bot{botToken.Trim()}/{method}";

    private static JsonDocument ParseAndEnsureOk(HttpResponseMessage response, string body)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"Telegram returned HTTP {(int)response.StatusCode} with an unreadable response.");
        }

        if (doc.RootElement.TryGetProperty("ok", out JsonElement ok) && ok.ValueKind == JsonValueKind.True)
        {
            return doc;
        }

        string description = doc.RootElement.TryGetProperty("description", out JsonElement d)
            ? d.GetString() ?? "Unknown error"
            : $"HTTP {(int)response.StatusCode}";
        doc.Dispose();
        throw new InvalidOperationException($"Telegram error: {description}");
    }
}
