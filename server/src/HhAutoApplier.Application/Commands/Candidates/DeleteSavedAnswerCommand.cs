using HhAutoApplier.Application.Errors;
using OneOf;
using OneOf.Types;

namespace HhAutoApplier.Application.Commands.Candidates;

public record DeleteSavedAnswerCommand(int Id);

// На .NET 11: public union DeleteSavedAnswerResult(Success, NotFoundError);
[GenerateOneOf]
public partial class DeleteSavedAnswerResult : OneOfBase<Success, NotFoundError>;
