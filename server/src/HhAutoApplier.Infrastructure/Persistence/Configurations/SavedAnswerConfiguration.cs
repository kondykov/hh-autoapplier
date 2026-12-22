using HhAutoApplier.Domain.Candidates;
using HhAutoApplier.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HhAutoApplier.Infrastructure.Persistence.Configurations;

public class SavedAnswerConfiguration : IEntityTypeConfiguration<SavedAnswer>
{
    public void Configure(EntityTypeBuilder<SavedAnswer> builder)
    {
        builder.ToTable("SavedAnswers");
        // Один ответ на вопрос у пользователя
        builder.HasIndex(x => new { x.UserId, x.Key }).IsUnique();
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.Key).HasMaxLength(64);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
    }
}
