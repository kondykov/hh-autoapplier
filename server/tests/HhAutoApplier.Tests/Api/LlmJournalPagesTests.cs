using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Llm;
using HhAutoApplier.Infrastructure.Llm;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Tests.Api;

// Журнал LLM (#127, #178): повторы одной ошибки подряд сворачивает и листает база
[Collection(ApiCollection.Name)]
public class LlmJournalPagesTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Evaluation = "vacancy-evaluation";

    private const string Letter = "cover-letter";

    private static readonly DateTimeOffset T0 = new(2026, 11, 19, 10, 0, 0, TimeSpan.Zero);

    private static readonly LlmJournalFilter Everything = new(true, null, null, null, false);

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static Func<DateTimeOffset, LlmCall> Fail(string error, string purpose = Evaluation, string model = "") =>
        at => LlmCall.Failed(purpose, null, model, "промпт", error, at);

    private static Func<DateTimeOffset, LlmCall> Answer(string? error = null) => at => error is null
        ? LlmCall.Succeeded(Evaluation, null, "m", "промпт", "ответ", 1, 1, at)
        : LlmCall.Rejected(Evaluation, null, "m", "промпт", "ответ", error, 1, 1, at);

    // calls — от новых к старым, как в журнале: каждый следующий на минуту раньше
    private Task Save(params Func<DateTimeOffset, LlmCall>[] calls) => factory.WithDbAsync(async db =>
    {
        db.LlmCalls.AddRange(calls.Select((c, i) => c(T0.AddMinutes(-i))));
        return await db.SaveChangesAsync();
    });

    private Task<LlmJournalPage> Page(int skip = 0, int take = 100, LlmJournalFilter? filter = null) =>
        factory.WithDbAsync(db => new LlmJournalPages(db).GetAsync(filter ?? Everything, skip, take));

    [Fact]
    public async Task RepeatsOfSameErrorInARow()
    {
        const string limit = "LLM недоступна: исчерпан дневной лимит (300)";
        await Save(Fail(limit), Fail(limit, Letter), Fail(limit), Answer(), Fail(limit), Fail("LLM недоступна: SSL"),
            Answer("цифры не из фактов: 15"), Answer("цифры не из фактов: 15"));

        var (entries, matched) = await Page();

        Assert.Equal(6, matched);
        Assert.Equal([3, 1, 1, 1, 1, 1], entries.Select(e => e.Count));
        Assert.Equal((T0, T0.AddMinutes(-2)), (entries[0].Last.At, entries[0].Since));
        Assert.Equal([Evaluation, Letter], entries[0].Purposes);
        Assert.Equal([LlmJournal.Error, LlmJournal.Ok, LlmJournal.Error, LlmJournal.Error, LlmJournal.Rejected, LlmJournal.Rejected],
            entries.Select(e => e.Outcome));
    }

    // Как на стенде: две задачи падают вперемешку с разными ошибками, время паузы в тексте меняется — две строки, а не 6
    [Fact]
    public async Task InterleavedErrors_IgnoringNumbers()
    {
        await Save(Fail("сеть (host:443); пауза до 14:49 МСК", Letter), Fail("токен: сеть"), Fail("сеть (host:443); пауза до 14:44 МСК", Letter),
            Fail("токен: сеть"), Fail("сеть (host:443); пауза до 14:40 МСК", Letter), Fail("токен: сеть"));

        var (entries, _) = await Page();

        Assert.Equal([(3, "сеть (host:443); пауза до 14:49 МСК"), (3, "токен: сеть")], entries.Select(e => (e.Count, e.Last.Error!)));
    }

    // Ошибки разных пользователей и моделей не сливаются: это разные строки в журнале администратора
    [Fact]
    public async Task NotAcrossUsersOrModels_FilterByUser()
    {
        var admin = await factory.WithDbAsync(async db => (await db.Users.SingleAsync(u => u.Email == ApiFactory.AdminEmail)).Id);
        await Save(at => Fail("e")(at).For(admin), Fail("e"), Fail("e", model: "x"));

        Assert.Equal(3, (await Page()).Entries.Count);
        Assert.Equal(admin, Assert.Single((await Page(filter: Everything with { ServerWide = false, UserId = admin })).Entries).Last.UserId);
        Assert.Equal("x", Assert.Single((await Page(filter: Everything with { Model = "x" })).Entries).Last.Model);
    }

    // Группа не рвётся на границе страницы, а число строк известно и за последней страницей.
    [Fact]
    public async Task Paging_ByCollapsedEntries()
    {
        await Save([Answer(), .. Enumerable.Repeat(Fail("сеть"), 50), Answer("отклонён"), Answer()]);

        var first = await Page(take: 2);
        var second = await Page(skip: 2, take: 2);
        var beyond = await Page(skip: 10, take: 2);

        Assert.Equal([1, 50], first.Entries.Select(e => e.Count));
        Assert.Equal([LlmJournal.Rejected, LlmJournal.Ok], second.Entries.Select(e => e.Outcome));
        Assert.Equal([4, 4, 4], new[] { first, second, beyond }.Select(p => p.Matched));
        Assert.Empty(beyond.Entries);
    }

    // Фильтр «с ошибкой» убирает удачные вызовы, и серия ошибок вокруг них становится одной — как и раньше
    [Fact]
    public async Task ErrorsOnly_JoinsRunAroundSuccess()
    {
        await Save(Fail("сеть"), Answer(), Fail("сеть", Letter));

        Assert.Equal([1, 1, 1], (await Page()).Entries.Select(e => e.Count));
        Assert.Equal(2, Assert.Single((await Page(filter: Everything with { ErrorsOnly = true })).Entries).Count);
        Assert.Equal(1, (await Page(filter: Everything with { Purpose = Letter })).Matched);
    }
}
