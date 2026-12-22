using System.Linq.Expressions;
using HhAutoApplier.Domain.Candidates;

namespace HhAutoApplier.Application.Dtos;

// Профиль кандидата для LLM (#35): общая часть и факты по навыкам. Зарплата и готовность к тестовому (#72) — только для ответов работодателю, в LLM не идут
public record CandidateProfileDto(string? General, IReadOnlyList<SkillFactDto> Skills, int? DesiredSalaryRub = null, bool? ReadyForTestTask = null)
{
    public static Expression<Func<CandidateProfile, CandidateProfileDto>> Projection { get; } = source => new CandidateProfileDto(
        source.General, source.Skills.Select(s => new SkillFactDto(s.Skill, s.Facts)).ToList(), source.DesiredSalaryRub, source.ReadyForTestTask);

    private static readonly Func<CandidateProfile, CandidateProfileDto> Map = Projection.Compile();

    public static CandidateProfileDto From(CandidateProfile source) => Map(source);
}

public record SkillFactDto(string Skill, string Facts);
