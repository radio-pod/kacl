using FerglieSoap.Data;
using FerglieSoap.Models;
using FerglieSoap.Jobs;
using Microsoft.EntityFrameworkCore;
using Quartz;
using Quartz.Impl.Matchers;

namespace FerglieSoap.Services;

public sealed class ShowSchedulerService(
    IServiceScopeFactory scopeFactory,
    ISchedulerFactory schedulerFactory,
    IPlayoutCoordinator playoutCoordinator,
    ILogger<ShowSchedulerService> logger) : IShowSchedulerService
{
    private const string JobGroup = "fergliesoap-shows";
    private const string TriggerGroup = "fergliesoap-show-triggers";

    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);

        var existingJobs = await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals(JobGroup), cancellationToken);
        if (existingJobs.Count > 0)
        {
            await scheduler.DeleteJobs(existingJobs.ToList(), cancellationToken);
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AutomationDbContext>();
        var enabledShows = await db.Shows
            .AsNoTracking()
            .Where(x => x.Enabled)
            .OrderByDescending(x => x.Priority)
            .ToListAsync(cancellationToken);

        foreach (var show in enabledShows)
        {
            var jobKey = BuildJobKey(show.Id);
            var job = JobBuilder.Create<StartShowJob>()
                .WithIdentity(jobKey)
                .UsingJobData(StartShowJob.ShowIdDataKey, show.Id.ToString())
                .Build();

            var trigger = BuildTrigger(show, jobKey);
            if (trigger is null)
            {
                logger.LogWarning("Show {ShowId} was skipped from scheduler due to invalid schedule settings.", show.Id);
                continue;
            }

            await scheduler.ScheduleJob(job, trigger, cancellationToken);
        }

        await RecoverAnyRunningOneOffShowAsync(enabledShows, cancellationToken);
    }

    private async Task RecoverAnyRunningOneOffShowAsync(
        IEnumerable<ScheduledShow> enabledShows,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var runningOneOffShow = enabledShows
            .Where(show =>
                string.IsNullOrWhiteSpace(show.CronExpression) &&
                show.OneOffStartUtc.HasValue &&
                show.OneOffEndUtc.HasValue &&
                show.OneOffStartUtc <= now &&
                show.OneOffEndUtc > now)
            .OrderByDescending(show => show.Priority)
            .FirstOrDefault();

        if (runningOneOffShow is null)
        {
            return;
        }

        await playoutCoordinator.StartShowAsync(runningOneOffShow.Id, "Scheduler startup recovery", cancellationToken);
    }

    private ITrigger? BuildTrigger(ScheduledShow show, JobKey jobKey)
    {
        if (!string.IsNullOrWhiteSpace(show.CronExpression))
        {
            if (!Quartz.CronExpression.IsValidExpression(show.CronExpression))
            {
                return null;
            }

            return TriggerBuilder.Create()
                .WithIdentity(BuildTriggerKey(show.Id))
                .ForJob(jobKey)
                .WithCronSchedule(
                    show.CronExpression,
                    cron => cron
                        .InTimeZone(ResolveTimeZone(show.TimeZoneId))
                        .WithMisfireHandlingInstructionFireAndProceed())
                .Build();
        }

        if (!show.OneOffStartUtc.HasValue)
        {
            return null;
        }

        if (show.OneOffEndUtc.HasValue && show.OneOffEndUtc <= DateTimeOffset.UtcNow)
        {
            return null;
        }

        return show.OneOffStartUtc <= DateTimeOffset.UtcNow
            ? TriggerBuilder.Create()
                .WithIdentity(BuildTriggerKey(show.Id))
                .ForJob(jobKey)
                .StartNow()
                .Build()
            : TriggerBuilder.Create()
                .WithIdentity(BuildTriggerKey(show.Id))
                .ForJob(jobKey)
                .StartAt(show.OneOffStartUtc.Value)
                .Build();
    }

    private static TimeZoneInfo ResolveTimeZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    private static JobKey BuildJobKey(Guid showId) =>
        new($"show-start-{showId:N}", JobGroup);

    private static TriggerKey BuildTriggerKey(Guid showId) =>
        new($"show-trigger-{showId:N}", TriggerGroup);
}
