using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using OneOf;
using OneOf.Types;

namespace HhAutoApplier.Application.Commands.Organizations;

public record DeleteOrganizationProfileCommand
{
    [Required, MaxLength(OrganizationProfile.MaxName)]
    public string Name { get; init; } = "";
}

[GenerateOneOf]
public partial class DeleteOrganizationProfileResult : OneOfBase<Success, NotFoundError>;

public class DeleteOrganizationProfileCommandHandler(IAppDbContext db, ICurrentUser current)
    : ICommandHandler<DeleteOrganizationProfileCommand, DeleteOrganizationProfileResult>
{
    public async Task<DeleteOrganizationProfileResult> Handle(DeleteOrganizationProfileCommand command, CancellationToken ct = default)
    {
        var key = OrganizationProfile.KeyOf(command.Name);
        var deleted = await db.OrganizationProfiles.Where(p => p.UserId == current.Id && p.Key == key).ExecuteDeleteAsync(ct);
        return deleted > 0 ? new Success() : new NotFoundError($"Досье о компании «{command.Name}» нет");
    }
}
