using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using OneOf;

namespace HhAutoApplier.Application.Commands.Candidates;

// Поправить или заново подтвердить свой сохранённый ответ (#205); уже подготовленные отклики не меняются
public record ChangeSavedAnswerCommand
{
    public int Id { get; init; }

    [Required]
    [MaxLength(100)]
    public required List<string> Answer { get; init; }
}

// На .NET 11: public union ChangeSavedAnswerResult(SavedAnswerDto, NotFoundError, ValidationError);
[GenerateOneOf]
public partial class ChangeSavedAnswerResult : OneOfBase<SavedAnswerDto, NotFoundError, ValidationError>;
