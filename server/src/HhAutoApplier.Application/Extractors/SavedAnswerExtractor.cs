using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Domain.Candidates;

namespace HhAutoApplier.Application.Extractors;

public class SavedAnswerExtractor(TimeProvider clock) : IExtractor<SavedAnswer, SavedAnswerDto>
{
    public SavedAnswerDto Extract(SavedAnswer source)
    {
        var question = source.AsQuestion();
        return new SavedAnswerDto(source.Id, source.Question, source.Type, question.Choices, source.Answer, question.OwnOption,
            source.ConfirmedAt, source.IsStale(clock.GetUtcNow()));
    }
}
