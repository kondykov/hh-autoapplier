using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Commands.Vacancies;

// Хэш описания вакансиям, сохранённым до #177: считается тем же кодом, что и у новых, поэтому не SQL в миграции.
// Идемпотентно, выполняется при старте; возвращает число дозаполненных
public record FillDescriptionHashesCommand;

public class FillDescriptionHashesCommandHandler(IAppDbContext db) : ICommandHandler<FillDescriptionHashesCommand, int>
{
    private const int Batch = 200;

    public async Task<int> Handle(FillDescriptionHashesCommand command, CancellationToken ct = default)
    {
        var ids = await db.Vacancies.Where(v => v.DescriptionHash == null && v.Description != "").Select(v => v.Id).ToListAsync(ct);
        foreach (var part in ids.Chunk(Batch))
        {
            foreach (var vacancy in await db.Vacancies.Where(v => part.Contains(v.Id)).ToListAsync(ct))
                vacancy.RefreshDescriptionHash();

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        return ids.Count;
    }
}
