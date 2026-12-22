using System.Linq.Expressions;
using HhAutoApplier.Domain.Searches;

namespace HhAutoApplier.Application.Dtos;

public record SearchDto
{
    public int Id { get; init; }

    public required string Name { get; init; }

    public required string Query { get; init; }

    public string? Area { get; init; }

    public string? ExtraParams { get; init; }

    // Сайты поиска (#32); новое поле — прежние клиенты его не читают
    public required string[] Sources { get; init; }

    public bool Enabled { get; init; }

    public required FilterRules Rules { get; init; }

    public static Expression<Func<SearchProfile, SearchDto>> Projection { get; } = source => new SearchDto
    {
        Id = source.Id,
        Name = source.Name,
        Query = source.Query,
        Area = source.Area,
        ExtraParams = source.ExtraParams,
        Sources = source.Sources,
        Enabled = source.Enabled,
        Rules = source.Rules,
    };

    private static readonly Func<SearchProfile, SearchDto> Map = Projection.Compile();

    public static SearchDto From(SearchProfile source) => Map(source);
}
