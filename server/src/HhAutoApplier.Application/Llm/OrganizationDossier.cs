using System.Text;
using System.Text.RegularExpressions;
using HhAutoApplier.Application.Abstractions;

namespace HhAutoApplier.Application.Llm;

// Страница, которую прочитал сервер: по ней модель пишет досье
public record OrganizationPage(string Title, string Url, string Text);

// Досье по страницам, которые собрал сервер (#189): модель не ищет, а пишет по пронумерованным источникам, поэтому подходит любая.
// Чистые функции — без LLM и сети
public static partial class OrganizationDossier
{
    public const string NoCitations = "нет ссылок на источники";

    public const string UnknownSource = "ссылка на источник, которого нет";

    // Пометка отрывков из поисковой выдачи: по ней модель отличает их от страниц самой компании
    public const string SearchMark = "Поиск";

    // Вместе с ответом помещается в минутный лимит токенов бесплатных тарифов
    public const int MaxTokens = 2500;

    private const int MaxPageText = 4000;

    private const int MaxTotalText = 14_000;

    // Обрывок короче этого ничего не скажет
    private const int MinPageText = 200;

    public static readonly string Instruction = $"""
        Ты составляешь для соискателя справку о компании-работодателе по источникам из сообщения. Источники пронумерованы: [1], [2]…
        Пиши по-русски и только то, что в них есть; по памяти ничего не добавляй. После каждого утверждения ставь номер источника: [1].
        Чего в источниках нет — так и напиши: «не нашёл». Не додумывай цифры, имена и даты.
        Описание на hh.ru и свой сайт компания пишет о себе сама: похвалы не пересказывай как факты.
        Источники с пометкой «{SearchMark}» — отрывки поисковой выдачи. Они могут быть о другой компании с похожим названием: сверяй отрасль,
        город и сайт, сомнительные пропускай. Юридическое лицо и ИНН бери только из одного и того же источника. Год основания — только если
        источник прямо говорит, когда основана компания, а не когда она появилась на площадке.
        Ответ — обычный текст без вступления, таблиц и жирного шрифта, ровно с такими заголовками по порядку:
        ## {OrganizationResearch.Headings[0]}
        2–4 предложения: чем занимается, для кого, на чём зарабатывает.
        ## {OrganizationResearch.Headings[1]}
        Каждое с новой строки, только найденное: Юридическое лицо, ИНН, Отрасль, Сайт, Год основания, Город, Число сотрудников, ИТ-аккредитация, Открытых вакансий.
        ## {OrganizationResearch.Headings[2]}
        Основные продукты и услуги; стек и команды — по вакансиям.
        ## {OrganizationResearch.Headings[3]}
        Оценка и число отзывов на hh.ru; что хвалят и на что жалуются, если это видно из отрывков. Это мнения, а не факты.
        ## {OrganizationResearch.Headings[4]}
        Что стоит уточнить на собеседовании: противоречия между источниками, необычные условия в вакансиях, сокращения, суды и смена владельца из новостей с датами, важное, о чём компания не пишет.
        {EmployerData.Instruction}
        """;

    // Источники в порядке важности: сколько поместится. Номер источника — место в списке, он же в сохранённом досье
    public static IReadOnlyList<OrganizationPage> Fit(IEnumerable<OrganizationPage> pages)
    {
        var result = new List<OrganizationPage>();
        var left = MaxTotalText;
        foreach (var page in pages.DistinctBy(p => p.Url))
        {
            var text = Mask(page.Text).Trim();
            var length = Math.Min(Math.Min(text.Length, MaxPageText), left);
            if (length == 0 || length < text.Length && length < MinPageText)
                continue;
            result.Add(page with { Text = text[..length] });
            left -= length;
        }

        return result;
    }

    public static string Question(string name, IReadOnlyList<OrganizationPage> pages)
    {
        var text = new StringBuilder("Составь справку об этой компании по источникам.").AppendLine()
            .AppendLine(EmployerData.Start)
            .AppendLine($"Компания: {EmployerData.Escape(name)}");
        for (var i = 0; i < pages.Count; i++)
            text.AppendLine().AppendLine($"[{i + 1}] {EmployerData.Escape(pages[i].Title)} — {EmployerData.Escape(pages[i].Url)}").AppendLine(EmployerData.Escape(pages[i].Text));
        return text.Append(EmployerData.End).ToString();
    }

    // null — ответ годится, иначе причина для журнала и пользователя
    public static string? Problem(string text, int sources)
    {
        if (!OrganizationResearch.IsWhole(text))
            return OrganizationResearch.Incomplete;
        var cited = Citations().Matches(text).SelectMany(m => m.Groups[1].Value.Split(',')).Select(n => int.TryParse(n, out var i) ? i : 0).ToList();
        return cited.Count == 0 ? NoCitations : cited.Any(n => n < 1 || n > sources) ? UnknownSource : null;
    }

    // Повтор после ответа без ссылок: модели попроще иногда их пропускают
    public static bool WorthRetry(string? problem) => problem is NoCitations or UnknownSource;

    public const string RetryNote = "Прошлый ответ не принят: в нём не было верных ссылок на источники. После каждого утверждения поставь номер источника в квадратных скобках, например [1].";

    public const string UnconfirmedInn = "не подтверждён: в источниках нет однозначного ответа";

    // ИНН однофамильца хуже, чем никакого: остаётся, только если во всех источниках он один и тот же
    public static string CheckInn(string text, IReadOnlyList<OrganizationPage> pages)
    {
        var known = pages.SelectMany(p => Inn().Matches($"{p.Title}\n{p.Text}")).Select(m => m.Groups[2].Value).Distinct().ToList();
        return Inn().Replace(text, m => known.Count == 1 && known[0] == m.Groups[2].Value ? m.Value : $"{m.Groups[1].Value}{UnconfirmedInn}");
    }

    // Почта, телефоны и ники в мессенджерах — чаще всего контакты рекрутеров: в досье не нужны, а чужие персональные данные
    // провайдеру модели передавать нельзя
    public static string Mask(string text) => Contacts().Replace(text, "[контакт]");

    [GeneratedRegex(@"\[(\d+(?:\s*,\s*\d+)*)\]")]
    private static partial Regex Citations();

    [GeneratedRegex(@"(ИНН[\s:*—-]*)(\d{12}|\d{10})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Inn();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+|(?:https?://)?(?:t\.me|wa\.me|telegram\.me)/[\w+/]+|(?<![\w/.])@[A-Za-z]\w{3,}|(?<![\d.])(?:\+\d{1,3}|8)[\s(\-]*\d{3}[\s)\-]*\d{3}[\s\-]*\d{2}[\s\-]*\d{2}(?!\d)",
        RegexOptions.IgnoreCase)]
    private static partial Regex Contacts();
}
