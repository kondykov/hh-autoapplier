using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Application.Queries.Organizations;
using HhAutoApplier.Domain.Llm;
using HhAutoApplier.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Commands.Organizations;

public class ResearchOrganizationCommandHandler(
    IAppDbContext db,
    ICurrentUser current,
    IOrganizationSearch search,
    LlmUserQuota quota,
    OrganizationResearchGate gate,
    TimeProvider clock
) : ICommandHandler<ResearchOrganizationCommand, ResearchOrganizationResult>
{
    public async Task<ResearchOrganizationResult> Handle(ResearchOrganizationCommand command, CancellationToken ct = default)
    {
        if (current.Id is not { } userId)
            return new ConflictError("Досье хранится у пользователя: войдите под своей учётной записью");
        if (!search.IsConfigured)
            return new LlmUnavailableError(search.Engine == OrganizationSearchOptions.Google
                ? "Поиск Google не настроен: нужен ключ Gemini (OrganizationSearch:ApiKey или подключение Gemini)"
                : "Досье выключены или не настроена модель (LLM)");
        if ((await quota.LoadAsync(ct)).IsExhausted(userId))
            return new LlmUnavailableError("Исчерпана ваша доля запросов к LLM за сутки");

        var key = OrganizationProfile.KeyOf(command.Name);
        using var pass = gate.TryEnter(userId, key);
        if (pass is null)
            return new ConflictError("Досье об этой компании уже собирается");

        var names = await db.CompanyNamesAsync(userId, key, ct);
        var vacancies = await db.JobApplications.AsNoTracking().Where(a => a.UserId == userId && names.Contains(a.Vacancy.Company))
            .OrderByDescending(a => a.Vacancy.LastSeenAt).Take(3)
            .Select(a => new OrganizationVacancy(a.VacancyId, a.Vacancy.Source, a.Vacancy.Title, a.Vacancy.Area, a.Vacancy.Url, a.Vacancy.Description)).ToListAsync(ct);
        var provider = (await LlmChoices.LoadAsync(db, [userId], ct)).For(userId, OrganizationResearch.Purpose);
        var question = new OrganizationQuestion(command.Name.Trim(), vacancies, provider);

        // Дальше — без отмены: закрытая вкладка не должна терять уже потраченный запрос. Срок держит таймаут поиска
        OrganizationSearchAnswer answer;
        try
        {
            answer = await search.SearchAsync(question, CancellationToken.None);
        }
        catch (LlmUnavailableException e)
        {
            if (!e.NotSent)
            {
                db.LlmCalls.Add(LlmCall.Failed(OrganizationResearch.Purpose, null, "", $"Компания: {question.Name}", e.Message, clock.GetUtcNow())
                    .For(userId).Via(search.Engine == OrganizationSearchOptions.Google ? OrganizationResearch.Connection : provider));
                await db.SaveChangesAsync(CancellationToken.None);
            }
            return new LlmUnavailableError(e.Message);
        }

        var at = clock.GetUtcNow();
        var problem = answer.Problem;
        db.LlmCalls.Add((problem is null
            ? LlmCall.Succeeded(OrganizationResearch.Purpose, null, answer.Model, answer.Prompt, answer.Journal, answer.PromptTokens, answer.CompletionTokens, at)
            : LlmCall.Rejected(OrganizationResearch.Purpose, null, answer.Model, answer.Prompt, answer.Journal, problem, answer.PromptTokens, answer.CompletionTokens, at))
            .For(userId).Via(answer.Connection));
        if (problem is not null)
        {
            // Прежнее досье, если было, остаётся
            await db.SaveChangesAsync(CancellationToken.None);
            return new LlmUnavailableError($"Досье не собрано: {problem}. Попробуйте ещё раз");
        }

        var profile = await db.OrganizationProfiles.FirstOrDefaultAsync(p => p.UserId == userId && p.Key == key, CancellationToken.None);
        if (profile is null)
            db.OrganizationProfiles.Add(profile = OrganizationProfile.Create(userId, names.FirstOrDefault() ?? command.Name));
        profile.Fill(answer.Text, answer.Sources, answer.SuggestionsHtml, answer.Model, at);
        await db.SaveChangesAsync(CancellationToken.None);
        return OrganizationProfileDto.From(profile);
    }
}
