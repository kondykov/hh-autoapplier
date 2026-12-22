using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HhAutoApplier.Infrastructure.Persistence.Configurations;

public class JobApplicationConfiguration : IEntityTypeConfiguration<JobApplication>
{
    public void Configure(EntityTypeBuilder<JobApplication> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.LlmVerdict).HasConversion<string>().HasMaxLength(16);
        // «анкета без ответа LLM: …» — с текстом ошибки провайдера
        builder.Property(x => x.StatusReason).HasConversion(HiddenCredentialsConverter.Instance);
        builder.HasIndex(x => new { x.Status, x.Score });
        builder.HasIndex(x => x.UserId);
        builder.Property(x => x.RegionalGroupKey).HasMaxLength(64);
        builder.Property(x => x.DuplicateOfVacancyId).HasMaxLength(64);
        builder.HasIndex(x => new { x.UserId, x.RegionalGroupKey }).IsUnique().AreNullsDistinct(false)
            .HasFilter("\"RegionalGroupKey\" IS NOT NULL");
        builder.HasIndex(x => new { x.UserId, x.DuplicateOfVacancyId })
            .HasFilter("\"DuplicateOfVacancyId\" IS NOT NULL");

        // Один отклик пользователя на вакансию; UserId = null (владелец по умолчанию до #9) — тоже один
        builder.HasIndex(x => new { x.VacancyId, x.UserId }).IsUnique().AreNullsDistinct(false);

        builder.HasOne(x => x.Vacancy).WithMany().HasForeignKey(x => x.VacancyId).OnDelete(DeleteBehavior.Cascade);
        // Пользователь — сущность Identity из Infrastructure: домен знает только его Id
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        // Удалённый поиск не стирает отклики: остаются с правилами по умолчанию
        builder.HasOne(x => x.Search).WithMany().HasForeignKey(x => x.SearchId).OnDelete(DeleteBehavior.SetNull);
        // Оптимистичная конкурентность (#54): системная колонка xmin Postgres. LLM-конвейер ждёт ответа секундами —
        // решение пользователя за это время не затирается, конфликт отбрасывает результат LLM
        builder.Property<uint>("Version").IsRowVersion();
        builder.Ignore(x => x.Rules);
        builder.Ignore(x => x.Sent);
        builder.Ignore(x => x.ConfirmedByUser);
        builder.Ignore(x => x.AwaitsClosingLetter);
        builder.Property(x => x.LetterRequestsState).HasConversion<string>().HasMaxLength(16);

        // Анкета с ответами, просьбы к письму и история переходов — колонками jsonb
        builder.OwnsMany(x => x.Questions, o =>
        {
            o.ToJson();
            o.Property(q => q.Type).HasConversion<string>();
            o.Ignore(q => q.OwnOption);
            o.Ignore(q => q.Choices);
            o.Ignore(q => q.HasOwnText);
        });
        builder.OwnsMany(x => x.LetterRequests, o =>
        {
            o.ToJson();
            o.Property(r => r.Type).HasConversion<string>();
            o.Ignore(r => r.CanClose);
            o.Ignore(r => r.Problem);
        });
        builder.OwnsMany(x => x.History, o =>
        {
            o.ToJson();
            o.Property(e => e.From).HasConversion<string>();
            o.Property(e => e.To).HasConversion<string>();
            o.Property(e => e.Reason).HasConversion(HiddenCredentialsConverter.Instance);
        });
    }
}
