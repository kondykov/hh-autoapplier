using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HhAutoApplier.Infrastructure.Persistence.Configurations;

internal sealed class WebPushSubscriptionConfiguration : IEntityTypeConfiguration<WebPushSubscription>
{
    public void Configure(EntityTypeBuilder<WebPushSubscription> builder)
    {
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Endpoint).HasMaxLength(1024);
        builder.Property(item => item.PublicKey).HasMaxLength(87);
        builder.Property(item => item.AuthSecret).HasMaxLength(22);
        builder.HasIndex(item => item.Endpoint).IsUnique();
        builder.HasOne<AppUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WebPushDeliveryConfiguration : IEntityTypeConfiguration<WebPushDelivery>
{
    public void Configure(EntityTypeBuilder<WebPushDelivery> builder)
    {
        builder.HasKey(item => new { item.NotificationId, item.SubscriptionId });
        builder.Property(item => item.Error).HasConversion(HiddenCredentialsConverter.Instance);
        builder.HasIndex(item => item.NextAttemptAt).HasFilter("\"NextAttemptAt\" IS NOT NULL");
        builder.HasOne<Notification>().WithMany(item => item.WebPushDeliveries)
            .HasForeignKey(item => item.NotificationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<WebPushSubscription>().WithMany()
            .HasForeignKey(item => item.SubscriptionId).OnDelete(DeleteBehavior.Cascade);
    }
}
