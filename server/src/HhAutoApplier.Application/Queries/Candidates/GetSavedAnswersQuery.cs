using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using OneOf;

namespace HhAutoApplier.Application.Queries.Candidates;

// Свои сохранённые ответы анкет (#205); администратор — ответы пользователя UserId
public record GetSavedAnswersQuery(Guid? UserId = null);

// На .NET 11: public union GetSavedAnswersResult(List<SavedAnswerDto>, ForbiddenError);
[GenerateOneOf]
public partial class GetSavedAnswersResult : OneOfBase<List<SavedAnswerDto>, ForbiddenError>;
