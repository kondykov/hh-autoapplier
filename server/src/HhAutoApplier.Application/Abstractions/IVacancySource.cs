using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Abstractions;

// Агрегатор вакансий: hh.ru, позже другие. Поиск дешёвый (карточки с выдачи), детали — по запросу только для новых
public interface IVacancySource
{
    // Ключ сайта из VacancySites: по нему выбирают источник для вакансии и поиска
    string Key { get; }

    string Name { get; }

    // Сколько вакансий источник отдаёт по одному запросу: дальше листать нечего, сколько бы ни нашлось
    int ResultLimit { get; }

    // part — часть выдачи из Parts; null — запрос целиком
    Task<SearchPage> SearchAsync(SearchProfile search, int page, SearchPart? part, CancellationToken ct);

    // На какие непересекающиеся части делится выдача длиннее ResultLimit (#161); пусто — поиск уже сужен, делить нечем
    IReadOnlyList<SearchPart> Parts(SearchProfile search);

    // Дополняет вакансию описанием и навыками (и архивную: страница у неё та же).
    // Капча, отказы и страница без данных — SourceBlockedException: о вакансии это ничего не говорит
    Task<VacancyPageState> LoadDetailsAsync(Vacancy vacancy, CancellationToken ct);
}

// Total — сколько всего нашлось по запросу; null — источник не сказал
// External — номера карточек, у которых отклик ведёт на сайт работодателя (#94): их страницу загружать незачем
public record SearchPage(IReadOnlyList<Vacancy> Vacancies, int? Total = null, IReadOnlyCollection<string>? External = null);

// Params — параметры запроса источника, понятны только ему
public record SearchPart(string Name, string Params);

public enum VacancyPageState
{
    Available,

    // Работодатель убрал вакансию в архив: откликаться некуда, страница при этом открывается как обычно
    Archived,

    // Отклик ведёт на сайт работодателя, а не в форму источника (#94); страница и подробности обычные
    External,

    // Страницы нет: вакансия удалена
    Unavailable,

    // Ошибка сервера источника: о вакансии это ничего не говорит, проход идёт дальше, отклики ждут
    TemporaryError,
}

// Источник перестал отдавать данные: капча, 403/429 или неожиданная страница. Сбор останавливается до следующего запуска
public class SourceBlockedException(string source, string reason, Exception? inner = null)
    : Exception($"{source}: сбор остановлен — {reason}. Повтор при следующем запуске", inner)
{
    // Для сообщений вне сбора (переоценка, #147): там «сбор остановлен» неверно
    public string SourceName { get; } = source;

    public string Reason { get; } = reason;
}

// До сайта не достучались и с повторами: DNS, соединение, таймаут (#260). Сайт ни в чём не отказывал
public class SourceUnreachableException(string source, string reason, Exception? inner = null) : SourceBlockedException(source, reason, inner);
