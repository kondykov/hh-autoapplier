using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Abstractions;

// Агрегатор вакансий: hh.ru, позже другие. Поиск дешёвый (карточки с выдачи), детали — по запросу только для новых
public interface IVacancySource
{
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
public record SearchPage(IReadOnlyList<Vacancy> Vacancies, int? Total = null);

// Params — параметры запроса источника, понятны только ему
public record SearchPart(string Name, string Params);

public enum VacancyPageState
{
    Available,

    // Работодатель убрал вакансию в архив: откликаться некуда, страница при этом открывается как обычно
    Archived,

    // Страницы нет: вакансия удалена
    Unavailable,

    // Ошибка сервера источника: о вакансии это ничего не говорит, проход идёт дальше, отклики ждут
    TemporaryError,
}

// Источник перестал отдавать данные: капча, 403/429 или неожиданная страница. Сбор останавливается до следующего запуска
public class SourceBlockedException(string source, string reason) : Exception($"{source}: сбор остановлен — {reason}. Повтор при следующем запуске")
{
    // Для сообщений вне сбора (переоценка, #147): там «сбор остановлен» неверно
    public string SourceName { get; } = source;

    public string Reason { get; } = reason;
}
