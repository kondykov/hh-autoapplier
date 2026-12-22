using HhAutoApplier.Domain.Resumes;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Domain.Services;

public record Evaluation(VacancyStatus Status, int Score, string? Reason, string? ResumeProfile);

// Оценка вакансии правилами поиска: отсев по стоп-словам, зарплате, формату и балл для очереди
public class VacancyEvaluator
{
    public static VacancyEvaluator Default { get; } = new();

    public Evaluation Evaluate(Vacancy v, FilterRules rules, IEnumerable<ResumeProfile> resumes)
    {
        var haystack = $"{v.Title} {v.Description} {string.Join(' ', v.Stack)}";
        var text = TextNormalizer.Normalize(haystack);
        var profile = ResumePicker.Pick(resumes, haystack);

        var exclude = KeywordMatcher.FirstMatch(text, rules.ExcludeKeywords);
        if (exclude is not null) return Rejected($"стоп-слово «{exclude}»");

        // «Junior» в названии часто значит 1–3 года опыта: без явного признака решает LLM (#72)
        var title = TextNormalizer.Normalize(v.Title);
        var level = KeywordMatcher.FirstMatch(title, rules.LevelKeywords);
        if (level is not null && v.EntryLevel) return Rejected($"слово уровня «{level}»: {v.WorkExperienceText}");

        var included = rules.IncludeKeywords.Where(k => KeywordMatcher.Matches(text, k)).ToList();
        if (rules.IncludeKeywords.Any(k => !string.IsNullOrWhiteSpace(k)) && included.Count == 0) return Rejected("нет ни одного нужного слова");

        if (rules.SkipWithTest && v.HasTest) return Rejected("есть тестовое задание");

        if (TooManyResponses(v, rules) is { } crowded) return Rejected(crowded);

        var salary = v.Salary?.ToRub();
        if (rules.RequireSalary && salary is null) return Rejected("зарплата не указана");
        if (rules.MinSalaryRub is { } min && salary is { } s && s < min) return Rejected($"зарплата {s} ниже {min}");

        if (rules.AllowedFormats.Count > 0 && !string.IsNullOrWhiteSpace(v.WorkFormat))
        {
            var fmt = TextNormalizer.Normalize(v.WorkFormat);
            if (!rules.AllowedFormats.Any(f => fmt.Contains(TextNormalizer.Normalize(f))))
                return Rejected($"формат «{v.WorkFormat}» не подходит");
        }

        var score = 50 + Math.Min(included.Count, 3) * 10 + (salary is not null ? 10 : 0)
                    + Math.Min(v.Stack.Length, 4) * 3 + (profile is not null ? 10 : 0);
        return score < rules.MinScore ? Rejected($"оценка {score} ниже {rules.MinScore}") : new Evaluation(VacancyStatus.Queued, score, null, profile?.Name);

        Evaluation Rejected(string? reason) => new(VacancyStatus.Skipped, 0, reason, profile?.Name);
    }

    // Причина отсева по числу откликов (#97); null — правило выключено, число неизвестно или не больше N
    public static string? TooManyResponses(Vacancy v, FilterRules rules) =>
        rules.MaxResponses is > 0 and var max && v.Responses is { } count && count > max ? $"откликов {count}, больше {max}" : null;
}
