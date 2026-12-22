using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Infrastructure.Llm;

public class LlmJournalPages(AppDbContext db) : ILlmJournalPages
{
    private sealed record Group(long LastId, DateTimeOffset Since, int Count, string[] Purposes, int Matched);

    public async Task<LlmJournalPage> GetAsync(LlmJournalFilter filter, int skip, int take, CancellationToken ct = default)
    {
        var groups = await GroupsAsync(filter, skip, take, ct);
        if (groups.Count == 0)
            // За последней страницей строк нет, а с ними и общего числа: берём его с первой
            return new LlmJournalPage([], skip == 0 ? 0 : (await GroupsAsync(filter, 0, 1, ct)).FirstOrDefault()?.Matched ?? 0);

        var ids = groups.Select(g => g.LastId).ToList();
        var rows = await db.LlmCalls.AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new LlmJournal.Row(c.Id, c.Purpose, c.Model, c.Connection, c.Error, c.Response != null, c.PromptTokens, c.CompletionTokens,
                c.UserId, c.VacancyId, c.CreatedAt))
            .ToDictionaryAsync(r => r.Id, ct);

        // Очистка журнала могла удалить строку между запросами
        var entries = groups.Where(g => rows.ContainsKey(g.LastId))
            .Select(g => new LlmJournal.Entry(rows[g.LastId], g.Since, g.Count, g.Purposes)).ToList();
        return new LlmJournalPage(entries, groups[0].Matched);
    }

    // position — место вызова от новых к старым; run — номер серии: сколько ответов модели новее.
    // answer — у ответа модели свой номер, поэтому он всегда отдельной строкой; у ошибок без ответа — null.
    // Сначала группы по назначению, потом общие: так назначения идут в порядке появления и без повторов
    private Task<List<Group>> GroupsAsync(LlmJournalFilter filter, int skip, int take, CancellationToken ct) =>
        db.Database.SqlQuery<Group>($"""
            WITH calls AS (
                SELECT "Id", "Purpose", "Model", "UserId", "CreatedAt",
                    CASE WHEN "Error" IS NULL OR "Response" IS NOT NULL THEN "Id" END AS answer,
                    CASE WHEN "Response" IS NULL THEN regexp_replace("Error", '\d+', '#', 'g') END AS signature
                FROM "LlmCalls"
                WHERE ({filter.ServerWide} OR "UserId" IS NOT DISTINCT FROM {filter.UserId}::uuid)
                    AND ({filter.Purpose}::text IS NULL OR "Purpose" = {filter.Purpose}::text)
                    AND ({filter.Model}::text IS NULL OR "Model" = {filter.Model}::text)
                    AND (NOT {filter.ErrorsOnly} OR "Error" IS NOT NULL)
            ), placed AS (
                SELECT *,
                    row_number() OVER (ORDER BY "CreatedAt" DESC, "Id" DESC) AS position,
                    count(answer) OVER (ORDER BY "CreatedAt" DESC, "Id" DESC) AS run
                FROM calls
            ), by_purpose AS (
                SELECT run, answer, signature, "Model", "UserId", "Purpose", min(position) AS position,
                    (array_agg("Id" ORDER BY position))[1] AS last_id, min("CreatedAt") AS since, count(*) AS repeats
                FROM placed
                GROUP BY run, answer, signature, "Model", "UserId", "Purpose"
            )
            SELECT (array_agg(last_id ORDER BY position))[1] AS "LastId", min(since) AS "Since", sum(repeats)::int AS "Count",
                array_agg("Purpose"::text ORDER BY position) AS "Purposes", (count(*) OVER ())::int AS "Matched"
            FROM by_purpose
            GROUP BY run, answer, signature, "Model", "UserId"
            ORDER BY min(position)
            OFFSET {skip} LIMIT {take}
            """).ToListAsync(ct);
}
