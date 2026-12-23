using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HhAutoApplier.Infrastructure.Persistence.Configurations;

public class NotificationSettingsConfiguration : IEntityTypeConfiguration<NotificationSettings>
{
    public void Configure(EntityTypeBuilder<NotificationSettings> builder)
    {
        builder.ToTable("NotificationSettings");
        builder.HasKey(x => x.UserId);
        builder.Property(x => x.UserId).ValueGeneratedNever();
        builder.HasOne<AppUser>().WithOne().HasForeignKey<NotificationSettings>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        // Правила по событиям — колонкой jsonb, виды и режимы — словами
        builder.OwnsMany(x => x.Rules, o =>
        {
            o.ToJson();
            o.Property(r => r.Kind).HasConversion<string>();
            o.Property(r => r.Telegram).HasConversion<string>();
            o.Property(r => r.Push).HasConversion<string>();
        });
    }
}
