using HhAutoApplier.Domain.Llm;
using HhAutoApplier.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Tests.Api;

// Логин и пароль прокси в текстах ошибок (#230): новые записи без них, записанные раньше чистятся на выходе
[Collection(ApiCollection.Name)]
public class HiddenCredentialsTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Leaked = "сеть: The proxy tunnel request to proxy 'http://proxy-user:s3cret@proxy.local:10810/' failed with status code '407'.";

    private const string Clean = "сеть: The proxy tunnel request to proxy 'http://proxy.local:10810/' failed with status code '407'.";

    private readonly HttpClient _api = factory.CreateApiClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ErrorSavedEarlier_IsCleanInApi()
    {
        await AddCall("другая ошибка");
        // Мимо EF: так строка выглядит, если её записала прежняя версия
        await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""UPDATE "LlmCalls" SET "Error" = {Leaked}"""));

        var id = await factory.WithDbAsync(db => db.LlmCalls.Select(c => c.Id).SingleAsync());
        foreach (var url in new[] { "/api/llm/calls", $"/api/llm/calls/{id}" })
        {
            var body = await _api.GetStringAsync(url);
            Assert.Contains("failed with status code", body);
            Assert.Contains("proxy.local", body);
            Assert.DoesNotContain("s3cret", body);
            Assert.DoesNotContain("proxy-user", body);
        }
    }

    [Fact]
    public async Task NewError_IsSavedClean()
    {
        await AddCall(Leaked);

        // Приведение к text обходит преобразование EF: видно, что лежит в самой базе
        var stored = await factory.WithDbAsync(db => db.Database.SqlQuery<string>($"""SELECT "Error"::text AS "Value" FROM "LlmCalls" """).SingleAsync());
        Assert.Equal(Clean, stored);
    }

    [Theory]
    [InlineData(Leaked, Clean)]
    [InlineData("socks5://user:p%40ss@10.0.0.1:1080 и http://a:b@c", "socks5://10.0.0.1:1080 и http://c")]
    [InlineData("пишите на hr@example.com, https://t.me/@user", "пишите на hr@example.com, https://t.me/@user")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void Hide_OnlyCredentialsInAddress(string? text, string? expected) => Assert.Equal(expected, HiddenCredentialsConverter.Hide(text));

    private Task<int> AddCall(string error) => factory.WithDbAsync(async db =>
    {
        db.LlmCalls.Add(LlmCall.Failed("vacancy-evaluation", null, "", "промпт", error, DateTimeOffset.UtcNow));
        return await db.SaveChangesAsync();
    });
}
