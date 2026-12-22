using HhAutoApplier.Application.Abstractions;

namespace HhAutoApplier.Application.Commands.Collecting;

// Состояние одного прохода сбора — то, что шаги передают друг другу. Сущностей EF здесь нет: у каждого шага свой короткий контекст (#176)
public sealed class CollectionPass(IReadOnlyList<IVacancySource> sources, IReadOnlyList<Guid> blocked, int confirmations)
{
    // Одни и те же источники на весь проход: у клиента hh.ru общие cookie
    public IReadOnlyList<IVacancySource> Sources { get; } = sources;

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
