using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Tests.Api;

// Некорректная карточка импорта — понятная ошибка 400, а не падение при сохранении (#171)
[Collection(ApiCollection.Name)]
public class ImportValidationTests(ApiFactory factory) : IAsyncLifetime
{
    private readonly HttpClient _api = factory.CreateApiClient();

    public async Task InitializeAsync()
    {
        await factory.ResetAsync();
        (await _api.PutAsJsonAsync("/api/searches", new { name = "s", query = "C#" })).EnsureSuccessStatusCode();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> Import(object vacancy) =>
        _api.PostAsJsonAsync("/api/import", new { search = "s", vacancies = new[] { vacancy } });

    public static TheoryData<string, object> Invalid => new()
    {
        { "Id", new { id = "../employer/1", title = "C#" } },
        { "Id", new { id = "1234567890123", title = "C#" } },
        { "Id", new { id = "١٢٣", title = "C#" } },
        { "Id", new { id = "", title = "C#" } },
        { "Title", new { id = "1", title = new string('x', 501) } },
        { "Title", new { id = "1", title = "C#\0" } },
        { "Company", new { id = "1", title = "C#", company = new string('x', 501) } },
        { "Url", new { id = "1", title = "C#", url = "https://hh.ru/" + new string('x', 2000) } },
        { "Description", new { id = "1", title = "C#", description = new string('x', 100_001) } },
        { "Description", new { id = "1", title = "C#", description = "a\0b" } },
        { "Stack", new { id = "1", title = "C#", stack = new[] { new string('x', 101) } } },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task InvalidField_400WithFieldName_NothingSaved(string field, object vacancy)
    {
        var response = await Import(vacancy);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($".{field}", await response.Content.ReadAsStringAsync());
        Assert.False(await factory.WithDbAsync(db => db.Vacancies.AnyAsync()));
    }

    [Fact]
    public async Task FieldsAtTheLimit_Accepted()
    {
        var response = await Import(new
        {
            id = "123456789012",
            title = new string('x', 500),
            company = new string('x', 500),
            description = new string('я', 100_000),
            stack = new[] { new string('x', 100) },
        });

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
}
