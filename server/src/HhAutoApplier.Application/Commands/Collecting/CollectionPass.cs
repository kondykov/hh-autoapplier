using HhAutoApplier.Application.Abstractions;

namespace HhAutoApplier.Application.Commands.Collecting;

// Состояние одного прохода сбора — то, что шаги передают друг другу. Сущностей EF здесь нет: у каждого шага свой короткий контекст (#176)
public sealed class CollectionPass(IReadOnlyList<IVacancySource> sources, IReadOnlyList<Guid> blocked, int confirmations)
{
    // Одни и те же источники на весь проход: у клиента hh.ru общие cookie
    public IReadOnlyList<IVacancySource> Sources { get; } = sources;

    // Источники, которые остановили сбор в этом проходе (капча, отказ), и что они сообщили: остальные работают дальше (#32)
    private readonly Dictionary<string, string> _stopped = [];

    public IReadOnlyCollection<string> Stopped => _stopped.Values;

    public void Stop(SourceBlockedException e)
    {
        foreach (var source in Sources.Where(s => s.Name == e.SourceName))
            _stopped[source.Key] = e.Message;
    }

    public IReadOnlyList<IVacancySource> Working => Sources.Where(s => !_stopped.ContainsKey(s.Key)).ToList();

    // Источник сайта вакансии; null — его нет или он остановлен: о вакансии это ничего не говорит, отклики ждут
    public IVacancySource? SourceOf(string key) => Working.FirstOrDefault(s => s.Key == key);

    // Заблокированные пользователи: ни запросов к источнику, ни LLM за их счёт
    public IReadOnlyList<Guid> Blocked { get; } = blocked;

    // Лимит подтверждений — общий на проход: и встреченные в выдаче карточки, и ждущие отклики (#59)
    public int Confirmations { get; set; } = confirmations;

    // Страница вакансии не открылась в этом проходе: второй запрос не поможет, отклики на неё закроет ConfirmWaitingStep
    public HashSet<string> Unavailable { get; } = [];

    // Страница показала архив: карточка принята, отклики закрываются без оценки и запросов к LLM
    public HashSet<string> Archived { get; } = [];

    // Отклик только на сайте работодателя (#94): карточка принята, отклики закрываются с этой причиной
    public HashSet<string> External { get; } = [];

    public int Seen { get; set; }

    public int Added { get; set; }

    public int Queued { get; set; }

    public int Skipped { get; set; }
}
