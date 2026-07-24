using KACL.Models;
using Microsoft.EntityFrameworkCore;

namespace KACL.Data;

public sealed class AutomationDbContext(DbContextOptions<AutomationDbContext> options) : DbContext(options) {
    public DbSet<ScheduledShow> Shows {
        get => Set<ScheduledShow>();
    }

    public DbSet<WebhookSubscription> WebhookSubscriptions {
        get => Set<WebhookSubscription>();
    }

    public DbSet<WebhookDelivery> WebhookDeliveries {
        get => Set<WebhookDelivery>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) {
        var shows = modelBuilder.Entity<ScheduledShow>();

        shows.HasKey(x => x.Id);
        shows.Property(x => x.Name).HasMaxLength(200).IsRequired();
        shows.Property(x => x.PlaylistPath).HasMaxLength(1024).IsRequired();
        shows.Property(x => x.CronExpression).HasMaxLength(120);
        shows.Property(x => x.TimeZoneId).HasMaxLength(120).IsRequired();
        shows.HasIndex(x => x.Enabled);
        shows.HasIndex(x => x.Priority);
        shows.HasIndex(x => x.OneOffStartUtc);

        var subscriptions = modelBuilder.Entity<WebhookSubscription>();
        subscriptions.HasKey(x => x.Id);
        subscriptions.Property(x => x.TargetUrl).HasMaxLength(2000).IsRequired();
        subscriptions.Property(x => x.EventTypesCsv).HasMaxLength(2000).IsRequired();
        subscriptions.Property(x => x.SigningSecret).HasMaxLength(512).IsRequired();
        subscriptions.HasIndex(x => x.Enabled);

        var deliveries = modelBuilder.Entity<WebhookDelivery>();
        deliveries.HasKey(x => x.Id);
        deliveries.Property(x => x.EventId).HasMaxLength(120).IsRequired();
        deliveries.Property(x => x.EventType).HasMaxLength(200).IsRequired();
        deliveries.Property(x => x.BodyJson).IsRequired();
        deliveries.Property(x => x.TargetUrl).HasMaxLength(2000).IsRequired();
        deliveries.Property(x => x.SigningSecret).HasMaxLength(512).IsRequired();
        deliveries.Property(x => x.Status).HasMaxLength(40).IsRequired();
        deliveries.Property(x => x.LastError).HasMaxLength(4000);
        deliveries.HasIndex(x => x.EventId);
        deliveries.HasIndex(x => x.Status);
        deliveries.HasIndex(x => x.NextAttemptUtc);
        deliveries.HasOne<WebhookSubscription>()
          .WithMany()
          .HasForeignKey(x => x.SubscriptionId)
          .OnDelete(DeleteBehavior.Cascade);
    }
}
