using System.Text.Json.Serialization;

namespace MarcenariaAssistente.Infrastructure.Telegram;

// Subconjunto mínimo da Bot API (https://core.telegram.org/bots/api) - só o que usamos.

public sealed record TgUpdate(
    [property: JsonPropertyName("update_id")] long UpdateId,
    [property: JsonPropertyName("message")] TgMessage? Message,
    [property: JsonPropertyName("callback_query")] TgCallbackQuery? CallbackQuery);

public sealed record TgMessage(
    [property: JsonPropertyName("message_id")] long MessageId,
    [property: JsonPropertyName("chat")] TgChat Chat,
    [property: JsonPropertyName("from")] TgUser? From,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("caption")] string? Caption,
    [property: JsonPropertyName("photo")] List<TgPhotoSize>? Photo,
    [property: JsonPropertyName("document")] TgFile? Document,
    [property: JsonPropertyName("voice")] TgFile? Voice,
    [property: JsonPropertyName("audio")] TgFile? Audio);

public sealed record TgChat([property: JsonPropertyName("id")] long Id);
public sealed record TgUser([property: JsonPropertyName("id")] long Id);

public sealed record TgPhotoSize(
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("file_size")] long? FileSize,
    [property: JsonPropertyName("width")] int Width);

public sealed record TgFile(
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("file_size")] long? FileSize,
    [property: JsonPropertyName("mime_type")] string? MimeType);

public sealed record TgCallbackQuery(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("from")] TgUser From,
    [property: JsonPropertyName("message")] TgMessage? Message,
    [property: JsonPropertyName("data")] string? Data);

internal sealed record TgResposta<T>(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("result")] T? Result,
    [property: JsonPropertyName("description")] string? Description);

internal sealed record TgFilePath([property: JsonPropertyName("file_path")] string? FilePath);
