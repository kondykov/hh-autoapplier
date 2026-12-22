using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HhAutoApplier.Infrastructure.Persistence;

// Логин и пароль в адресах (https://user:password@host) вырезаются из текстов ошибок при чтении и записи (#230). Новые ошибки их
// не содержат (HiddenCredentialsProxy), но в базе остались записанные раньше: они чистятся на выходе, сами строки не меняются
public sealed partial class HiddenCredentialsConverter() : ValueConverter<string?, string?>(v => Hide(v), v => Hide(v))
{
    public static readonly HiddenCredentialsConverter Instance = new();

    public static string? Hide(string? text) =>
        text is null || !text.Contains('@') ? text : Credentials().Replace(text, "://");

    [GeneratedRegex(@"://[^/@\s]+@")]
    private static partial Regex Credentials();
}
