using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Organizations;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Llm;
using HhAutoApplier.Infrastructure.Sources.Hh;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Infrastructure.Organizations;

// Своя обвязка досье (#189): страницы читает сервер, модель — любая, что подключена. Источники: карточка работодателя на hh.ru,
// собранные вакансии, сайт компании и, если настроен, поиск отзывов и новостей. Только по кнопке, с паузой сбора между страницами hh.ru
public sealed class OwnOrganizationSearch(
    ILlmClient llm,
    HhWebSource? hh,
    CompanySiteReader sites,
    WebSearchClient web,
    OrganizationSearchOptions options,
    LlmBudget budget,
    IOptions<CollectorOptions> collector,
    ILogger<OwnOrganizationSearch> logger
) : IOrganizationSearch
{
    // Чтобы осталось место сайту компании
    private const int MaxVacancy = 2000;

    public string Engine => OrganizationSearchOptions.Own;

    public bool IsConfigured => options.Enabled && llm.IsConfigured;

    public string Model => "";

    public int UsedToday => budget.Used;

    public int DailyLimit => options.DailyRequestLimit;

    public async Task<OrganizationSearchAnswer> SearchAsync(OrganizationQuestion question, CancellationToken ct)
    {
        if (!IsConfigured)
            throw new LlmUnavailableException("досье выключены или не настроена модель", notSent: true);
        if (!budget.TryTake(options.DailyRequestLimit))
            throw new LlmUnavailableException($"исчерпан дневной лимит досье о компаниях ({options.DailyRequestLimit})", notSent: true);

        // Лимит не возвращается и при сбое: он держит и число запросов к hh.ru
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            var pages = OrganizationDossier.Fit(await CollectAsync(question, timeout.Token));
            if (pages.Count == 0)
                throw new LlmUnavailableException("источников нет: у компании нет вакансий с описанием, а карточка на hh.ru не открылась", notSent: true);

            var prompt = OrganizationDossier.Question(question.Name, pages);
            var result = await AskAsync(prompt);
            var problem = OrganizationDossier.Problem(result.Content, pages.Count);
            var (promptTokens, completionTokens) = (result.PromptTokens, result.CompletionTokens);
            if (OrganizationDossier.WorthRetry(problem))
            {
                result = await AskAsync($"{prompt}\n{OrganizationDossier.RetryNote}");
                problem = OrganizationDossier.Problem(result.Content, pages.Count);
                (promptTokens, completionTokens) = (promptTokens + result.PromptTokens, completionTokens + result.CompletionTokens);
            }

            return new OrganizationSearchAnswer(OrganizationDossier.CheckInn(result.Content, pages), pages.Select(p => new OrganizationSource(p.Title, p.Url)).ToList(), "",
                problem, result.Model, promptTokens, completionTokens, prompt, result.Content, result.Connection);

            Task<LlmResult> AskAsync(string text) => llm.CompleteAsync(new LlmRequest([LlmMessage.System(OrganizationDossier.Instruction), LlmMessage.User(text)],
                Temperature: 0.1, MaxTokens: OrganizationDossier.MaxTokens, Purpose: OrganizationResearch.Purpose, Provider: question.Provider), timeout.Token);
        }
        catch (SourceBlockedException e)
        {
            throw new LlmUnavailableException(e.Message, notSent: true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmUnavailableException($"досье не собрано за {options.TimeoutSeconds} с");
        }
    }

    // В порядке важности: что не поместится в промпт, отбросит OrganizationDossier.Fit
    private async Task<List<OrganizationPage>> CollectAsync(OrganizationQuestion question, CancellationToken ct)
    {
        var pages = new List<OrganizationPage>();
        var employer = question.Vacancies.FirstOrDefault(v => v.Site == VacancySites.Hh) is { } known ? await EmployerAsync(known.Id, ct) : null;
        if (employer is { IsPerson: true })
            throw new LlmUnavailableException("работодатель — частное лицо, досье о людях не собираются", notSent: true);
        if (employer is not null)
            pages.Add(new OrganizationPage($"hh.ru: {employer.Name}", employer.Url, employer.Text));

        // Поиск сам по себе — не досье: без карточки и вакансий не проверить, что нашлась та самая компания
        if (employer is not null || question.Vacancies.Count > 0)
            pages.AddRange(await web.SearchAsync(question.Name, question.Vacancies.Select(v => v.Area).FirstOrDefault(a => a != "") ?? "", PauseAsync, ct));

        pages.AddRange(question.Vacancies.Where(v => v.Description.Trim() != "").Take(2)
            .Select(v => new OrganizationPage($"Вакансия: {v.Title}", v.Url, $"{v.Title}{(v.Area == "" ? "" : $", {v.Area}")}\n{(v.Description.Length > MaxVacancy ? v.Description[..MaxVacancy] : v.Description)}")));

        if (employer is { SiteUrl.Length: > 0 })
            pages.AddRange(await sites.ReadAsync(employer.SiteUrl, ct));
        return pages;
    }

    private async Task<HhEmployer?> EmployerAsync(string vacancyId, CancellationToken ct)
    {
        if (hh is null)
            return null;
        try
        {
            return await hh.LoadEmployerAsync(vacancyId, PauseAsync, ct);
        }
        catch (Exception e) when (e is HttpRequestException or SourceUnreachableException)
        {
            // Сбой сети или 5xx: досье можно собрать и по вакансиям
            logger.LogWarning("Досье о компании: карточка работодателя на hh.ru не открылась — {Reason}", e.Message);
            return null;
        }
    }

    private Task PauseAsync(CancellationToken ct) =>
        Task.Delay(Random.Shared.Next(collector.Value.DelayMinMs, Math.Max(collector.Value.DelayMinMs, collector.Value.DelayMaxMs) + 1), ct);
}
