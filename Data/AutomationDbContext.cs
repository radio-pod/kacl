using KACL.Models;
using Microsoft.EntityFrameworkCore;

namespace KACL.Data;

public sealed class AutomationDbContext(DbContextOptions<AutomationDbContext> options) : DbContext(options) {
    public DbSet<ScheduledShow> Shows {
        get => Set<ScheduledShow>();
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
    }
}
