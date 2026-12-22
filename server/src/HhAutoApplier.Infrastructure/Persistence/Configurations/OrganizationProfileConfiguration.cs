using HhAutoApplier.Domain.Organizations;
using HhAutoApplier.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HhAutoApplier.Infrastructure.Persistence.Configurations;

public class OrganizationProfileConfiguration : IEntityTypeConfiguration<OrganizationProfile>
{
    public void Configure(EntityTypeBuilder<OrganizationProfile> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Key).HasMaxLength(OrganizationProfile.MaxName);
        builder.Property(x => x.Name).HasMaxLength(OrganizationProfile.MaxName);
        builder.Property(x => x.Model).HasMaxLength(128);
        // Одно досье на компанию у пользователя
        builder.HasIndex(x => new { x.UserId, x.Key }).IsUnique();
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.OwnsMany(x => x.Sources, sources => sources.ToJson());
    }
}
