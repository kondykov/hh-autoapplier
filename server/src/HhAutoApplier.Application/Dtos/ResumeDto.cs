using System.Linq.Expressions;
using HhAutoApplier.Domain.Resumes;

namespace HhAutoApplier.Application.Dtos;

public record ResumeDto
{
    public int Id { get; init; }

    public required string Name { get; init; }

    public required string Match { get; init; }

    public required string[] Keywords { get; init; }

    public string? Summary { get; init; }

    public string? LetterTemplate { get; init; }

    public static Expression<Func<ResumeProfile, ResumeDto>> Projection { get; } = source => new ResumeDto
    {
        Id = source.Id,
        Name = source.Name,
        Match = source.Match,
        Keywords = source.Keywords,
        Summary = source.Summary,
        LetterTemplate = source.LetterTemplate,
    };

    private static readonly Func<ResumeProfile, ResumeDto> Map = Projection.Compile();

    public static ResumeDto From(ResumeProfile source) => Map(source);
}
