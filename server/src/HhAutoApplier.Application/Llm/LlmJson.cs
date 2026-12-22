using System.Text.Json;

namespace HhAutoApplier.Application.Llm;

// Ответ модели — объект JSON, вокруг которого бывает текст или ограда ```json: разбирается то, что между первой «{» и последней «}»
internal static class LlmJson
{
    // read получает корень-объект; null — ответ не разобран: объекта нет, это не JSON или read не нашёл нужного
    public static T? Read<T>(string content, Func<JsonElement, T?> read) where T : class
    {
        var start = content.IndexOf('{');
        var end = content.LastIndexOf('}');
        if (start < 0 || end <= start)
            return null;

        try
        {
            using var json = JsonDocument.Parse(content[start..(end + 1)]);
            return read(json.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Строковое свойство; null — свойства нет или оно не строка
    public static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
