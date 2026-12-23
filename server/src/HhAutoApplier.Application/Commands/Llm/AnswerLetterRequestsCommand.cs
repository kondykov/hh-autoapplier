using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using OneOf;

namespace HhAutoApplier.Application.Commands.Llm;

// Ответы LLM на прочие просьбы работодателя в готовые письма: лучшие по баллу первыми, не больше Limit за запуск
public record AnswerLetterRequestsCommand
{
    [Range(1, 200)]
    public int Limit { get; init; } = 20;
}

// На .NET 11: public union AnswerLetterRequestsResult(LetterAnswersResultDto, LlmUnavailableError);
[GenerateOneOf]
public partial class AnswerLetterRequestsResult : OneOfBase<LetterAnswersResultDto, LlmUnavailableError>;
