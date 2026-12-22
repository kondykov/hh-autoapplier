namespace HhAutoApplier.Application.Abstractions;

public class CollectorOptions
{
    public const string Section = "Collector";

    // Предел страниц выдачи на поиск за проход (по 50 вакансий): hh.ru отдаёт по запросу не больше 2000 вакансий — 40 страниц.
    // Листается блоками по PageBlock (#161): следующий блок — только если выдача не кончилась, перед ним — BlockPauseSeconds
    public int MaxPages { get; set; } = 40;

    // Столько страниц по 50 — вся выдача hh.ru по одному запросу
    public const int FullPages = 40;

    // Шаг листания: страниц в блоке; 0 или больше MaxPages — без блоков
    public int PageBlock { get; set; } = 20;

    // Пауза перед следующим блоком, в дополнение к обычной паузе между запросами
    public int BlockPauseSeconds { get; set; } = 60;

    // Выдачу длиннее 2000 вакансий раз в сутки листать по частям — по требуемому опыту (#161). Работает при MaxPages не меньше 40:
    // меньший предел значит, что запросов нужно меньше
    public bool SplitLongResults { get; set; } = true;

    // Импортных карточек за проход подтверждается по странице вакансии: каждая — запрос к источнику с паузой
    public int MaxConfirmations { get; set; } = 20;

    // Страниц незавершённых откликов за проход проверяется на архив (#70): вакансия общая, запрос один на вакансию
    public int MaxArchiveChecks { get; set; } = 10;

    // Пауза между запросами к источнику — случайная в этом диапазоне, чтобы не долбить сайт ровным ритмом
    public int DelayMinMs { get; set; } = 2000;

    public int DelayMaxMs { get; set; } = 5000;

    public int IntervalMinutes { get; set; } = 60;

    public bool CollectOnStartup { get; set; } = true;
}
