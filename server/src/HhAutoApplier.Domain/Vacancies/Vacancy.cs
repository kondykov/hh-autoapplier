using System.Security.Cryptography;
using System.Text;
using HhAutoApplier.Domain.Services;

namespace HhAutoApplier.Domain.Vacancies;

// Агрегат: вакансия с агрегатора — общая карточка для всех пользователей. Оценка, письмо, анкета и статусы — в отклике (JobApplication)
public class Vacancy
{
    // Для EF
    private Vacancy()
    {
    }

    // У hh.ru — номер вакансии, у других сайтов — с приставкой: habr-1000169343 (VacancySites.VacancyId)
    public string Id { get; private set; } = "";

    // Сайт вакансии (#32): ключ из VacancySites
    public string Source { get; private set; } = VacancySites.Hh;

    public VacancySite Site => VacancySites.Get(Source);

    // Номер вакансии на её сайте
    public string ExternalId => Source == VacancySites.Hh ? Id : Id[(Source.Length + 1)..];

    public string Title { get; private set; } = "";

    public string Company { get; private set; } = "";

    public string Url { get; private set; } = "";

    public string Area { get; private set; } = "";

    public string Description { get; private set; } = "";

    // SHA-256 описания без учёта регистра и пробелов (#177): по нему ищутся повторные публикации (RepostedVacancies).
    // null — описания нет или строка старше #177 и ещё не дозаполнена при старте (DatabaseInitializer)
    public string? DescriptionHash { get; private set; }

    public int? SalaryFrom { get; private set; }

    public int? SalaryTo { get; private set; }

    public string? SalaryCurrency { get; private set; }

    public string WorkFormat { get; private set; } = "";

    public string[] Stack { get; private set; } = [];

    // Требуемый опыт кодом источника (noExperience, between1And3, between3And6, moreThan6) или Internship;
    // null — неизвестен: старые и импортные карточки
    public string? WorkExperience { get; private set; }

    public bool HasTest { get; private set; }

    public DateTimeOffset PublishedAt { get; private set; }

    public DateTimeOffset CollectedAt { get; private set; }

    // Когда вакансия встретилась в последний раз (сбор, импорт). Сбор листает не всю выдачу всех поисков,
    // поэтому старая дата сама по себе не значит архив (#70)
    public DateTimeOffset LastSeenAt { get; private set; }

    // Когда сбор проверял страницу на архив: отклик в ожидании статуса не меняет, без этой отметки
    // одни и те же вакансии проверялись бы каждый проход (#70). null — ещё не проверяли
    public DateTimeOffset? ArchiveCheckedAt { get; private set; }

    // Сколько откликов было на вакансию, когда её собрали (#148): точное число из данных страницы hh.ru.
    // null — источник числа не дал или вакансия собрана раньше #148
    public int? ResponsesAtCollect { get; private set; }

    public DateTimeOffset? ResponsesAtCollectAt { get; private set; }

    // Последнее известное число откликов (#97): обновляется при каждой встрече в выдаче, по нему работает правило «не больше N».
    // null — вакансия не встречалась после #97 или источник числа не дал
    public int? ResponsesNow { get; private set; }

    public DateTimeOffset? ResponsesNowAt { get; private set; }

    public string SearchName { get; private set; } = "";

    // Карточка пришла от клиента (импорт), а не от источника: карточка общая, поэтому первый же сбор,
    // встретивший вакансию, перезаписывает её данными источника — чужие правки не доходят до других пользователей
    public bool Imported { get; private set; }

    // Хранится тремя колонками, наружу — одним значением
    public Salary? Salary => Salary.From(SalaryFrom, SalaryTo, SalaryCurrency);

    public const string NoExperience = "noExperience";

    // На странице hh.ru стажировка — отдельный флаг; важнее указанного опыта и хранится в том же поле
    public const string Internship = "internship";

    // Явный признак начального уровня: неизвестный опыт им не считается
    public bool EntryLevel => WorkExperience is NoExperience or Internship;

    // Для причины на карточке и промпта; неизвестный код показывается как есть
    public string? WorkExperienceText => WorkExperience switch
    {
        NoExperience => "без опыта",
        Internship => "стажировка",
        "between1And3" => "1–3 года",
        "between3And6" => "3–6 лет",
        "moreThan6" => "более 6 лет",
        var other => other,
    };

    public static Vacancy Create(string id, string title, string url, string searchName, DateTimeOffset collectedAt, bool imported = false,
        string source = VacancySites.Hh)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new DomainException("У вакансии нет идентификатора");

        var site = VacancySites.Get(source);
        // Номера разных сайтов могут совпасть: приставка не даёт чужой карточке занять вакансию hh.ru
        if (source != VacancySites.Hh && !(id.StartsWith(source + "-", StringComparison.Ordinal) && id.Length > source.Length + 1))
            throw new DomainException($"Id вакансии {id} не от сайта {site.Title}");

        return new Vacancy
        {
            Id = id,
            Source = source,
            Title = title.Trim(),
            Url = SafeUrl(site, source == VacancySites.Hh ? id : id[(source.Length + 1)..], url),
            SearchName = searchName,
            CollectedAt = collectedAt,
            LastSeenAt = collectedAt,
            PublishedAt = collectedAt,
            Imported = imported,
        };
    }

    // Источник подтвердил вакансию: карточка и подробности — целиком из источника (card уже с загруженными подробностями).
    // Флаг импорта снимается только вместе с заменой описания: иначе текст клиента остался бы в «подтверждённой» карточке
    public void AcceptSourceCard(Vacancy card)
    {
        if (card.Id != Id)
            throw new DomainException($"Карточка {card.Id} не от вакансии {Id}");

        (Title, Url, Company, Area, WorkFormat, HasTest, PublishedAt) =
            (card.Title, card.Url, card.Company, card.Area, card.WorkFormat, card.HasTest, card.PublishedAt);
        (SalaryFrom, SalaryTo, SalaryCurrency) = (card.SalaryFrom, card.SalaryTo, card.SalaryCurrency);
        (Description, Stack, WorkExperience) = (card.Description, card.Stack, card.WorkExperience);
        RefreshDescriptionHash();
        Imported = false;
        // Число при сборе — первое известное: у импортной его не было, у собранной оно уже есть и не переписывается
        if (ResponsesAtCollect is null && card.ResponsesAtCollect is not null)
            (ResponsesAtCollect, ResponsesAtCollectAt) = (card.ResponsesAtCollect, card.ResponsesAtCollectAt);
        RefreshResponses(card);
    }

    // Число откликов известной вакансии — со свежей карточки источника (#97); число при первом сборе не меняется
    public void RefreshResponses(Vacancy card)
    {
        if (card.ResponsesNow is not null && (ResponsesNowAt is null || card.ResponsesNowAt >= ResponsesNowAt))
            (ResponsesNow, ResponsesNowAt) = (card.ResponsesNow, card.ResponsesNowAt);
    }

    // Последнее известное число откликов; у собранных до #97 — число при сборе
    public int? Responses => ResponsesNow ?? ResponsesAtCollect;

    // Число откликов со страницы источника (#148): карточка выдачи, затем страница вакансии — запоминается последнее.
    // Известную вакансию сбор заново не разбирает: число при сборе остаётся первым, текущее обновляет RefreshResponses
    public void RecordResponses(int? count, DateTimeOffset at)
    {
        if (count is not { } n || n < 0)
            return;

        (ResponsesAtCollect, ResponsesAtCollectAt) = (n, at);
        (ResponsesNow, ResponsesNowAt) = (n, at);
    }

    // Дата не откатывается: сбор и импорт могут идти одновременно
    public void MarkSeen(DateTimeOffset at)
    {
        if (at > LastSeenAt)
            LastSeenAt = at;
    }

    public void MarkArchiveChecked(DateTimeOffset at) => ArchiveCheckedAt = at;

    // Ссылка открывается на страницах backend и в расширении: только https на сайт вакансии, иначе — стандартная страница вакансии
    // (javascript: и чужие сайты из импорта не проходят)
    private static string SafeUrl(VacancySite site, string externalId, string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && site.Owns(uri) ? uri.ToString() : site.Page(externalId);

    // Данные карточки: с выдачи источника или из импорта
    public void UpdateCard(string? company, string? area, Salary? salary, string? workFormat, bool? hasTest, DateTimeOffset? publishedAt)
    {
        if (!string.IsNullOrWhiteSpace(company))
            Company = company;

        if (!string.IsNullOrWhiteSpace(area))
            Area = area;

        if (salary is not null)
            (SalaryFrom, SalaryTo, SalaryCurrency) = (salary.Min, salary.Max, salary.Currency);

        if (!string.IsNullOrWhiteSpace(workFormat))
            WorkFormat = workFormat;

        if (hasTest is not null)
            HasTest = hasTest.Value;

        if (publishedAt is not null)
            PublishedAt = publishedAt.Value;
    }

    // Подробности со страницы вакансии; стек вычисляется по названию, описанию и навыкам
    public void UpdateDetails(string? title, string description, IEnumerable<string> skills, string? workExperience = null)
    {
        if (!string.IsNullOrWhiteSpace(title))
            Title = title.Trim();

        WorkExperience = string.IsNullOrWhiteSpace(workExperience) ? null : workExperience.Trim();
        Description = description.Length > MaxDescriptionLength ? description[..MaxDescriptionLength] : description;
        RefreshDescriptionHash();
        Stack = StackExtractor.Extract($"{Title} {Description}", skills);
    }

    public void RefreshDescriptionHash()
    {
        var text = TextNormalizer.Normalize(Description);
        DescriptionHash = text.Length == 0 ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // Просьба работодателя часто в самом конце описания (#72); промпты всё равно берут только начало
    public const int MaxDescriptionLength = 20_000;

    public const string RemoteWorkFormat = "Удалённо";

    public const string HybridWorkFormat = "Гибрид";

    // Одна вакансия, выложенная в нескольких городах: удалённая (#143), гибридная и смешанная — офис с удалёнкой (#158).
    // Только офис или разъезды — разные рабочие места, такие не склеиваются
    public bool CanGroupRegions() => !Imported
        && (WorkFormat.Contains(RemoteWorkFormat, StringComparison.Ordinal) || WorkFormat.Contains(HybridWorkFormat, StringComparison.Ordinal))
        && !string.IsNullOrWhiteSpace(Company) && !string.IsNullOrWhiteSpace(Title)
        && !string.IsNullOrWhiteSpace(Area) && !string.IsNullOrWhiteSpace(Description) && Description.Length < MaxDescriptionLength;
}
