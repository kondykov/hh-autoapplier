using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Domain.Organizations;
using OneOf;

namespace HhAutoApplier.Application.Commands.Organizations;

// Собрать или обновить досье о компании поиском Gemini (#189). Один запрос дневного лимита
public record ResearchOrganizationCommand
{
    [Required, MaxLength(OrganizationProfile.MaxName)]
    public string Name { get; init; } = "";
}

// На .NET 11: public union ResearchOrganizationResult(OrganizationProfileDto, ConflictError, LlmUnavailableError);
[GenerateOneOf]
public partial class ResearchOrganizationResult : OneOfBase<OrganizationProfileDto, ConflictError, LlmUnavailableError>;
