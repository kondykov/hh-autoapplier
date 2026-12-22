using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using OneOf;

namespace HhAutoApplier.Application.Commands.Vacancies;

// Приём вакансий от клиента (например, расширения) — запасной путь, если сборщик не может достучаться до источника
public record ImportVacanciesCommand
{
    [Required]
    [MaxLength(200)]
    public required string Search { get; init; }

    // Одна страница выдачи hh.ru (#56): каждая карточка — запросы к LLM
    [Required]
    [MaxLength(100)]
    public required List<ImportedVacancy> Vacancies { get; init; }
}

// Пределы (#171) — с запасом к настоящим карточкам hh.ru; Id подставляется в адрес hh.ru/vacancy/{Id}, поэтому только цифры
public record ImportedVacancy : IValidatableObject
{
    [Required]
    [RegularExpression("^[0-9]{1,12}$", ErrorMessage = "Id вакансии — от 1 до 12 цифр")]
    public required string Id { get; init; }

    [Required]
    [MaxLength(500)]
    public required string Title { get; init; }

    [MaxLength(500)]
    public string? Company { get; init; }

    [MaxLength(2000)]
    public string? Url { get; init; }

    [MaxLength(200)]
    public string? Area { get; init; }

    [MaxLength(100000)]
    public string? Description { get; init; }

    public int? SalaryFrom { get; init; }

    public int? SalaryTo { get; init; }

    [MaxLength(10)]
    public string? SalaryCurrency { get; init; }

    [MaxLength(200)]
    public string? WorkFormat { get; init; }

    [MaxLength(100)]
    public string[]? Stack { get; init; }

    public bool HasTest { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }

    // То, чего атрибуты не проверят: элементы Stack и символ NUL — PostgreSQL не хранит его в тексте
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Stack?.Any(s => s is null or { Length: > 100 }) == true)
            yield return new ValidationResult("Технология в Stack — не длиннее 100 символов", [nameof(Stack)]);

        foreach (var (name, value) in new[]
                 {
                     (nameof(Title), Title), (nameof(Company), Company), (nameof(Url), Url), (nameof(Area), Area), (nameof(Description), Description),
                     (nameof(SalaryCurrency), SalaryCurrency), (nameof(WorkFormat), WorkFormat), (nameof(Stack), string.Concat(Stack ?? [])),
                 })
            if (value?.Contains('\0') == true)
                yield return new ValidationResult($"{name}: недопустимый символ", [name]);
    }
}

// На .NET 11: public union ImportVacanciesResult(ImportResultDto, ValidationError, ConflictError);
[GenerateOneOf]
public partial class ImportVacanciesResult : OneOfBase<ImportResultDto, ValidationError, ConflictError>;
