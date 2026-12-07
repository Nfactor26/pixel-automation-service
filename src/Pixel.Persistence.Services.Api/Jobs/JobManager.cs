using Microsoft.Extensions.Logging;
using Pixel.Automation.Core;
using Pixel.Persistence.Core.Models;
using Quartz;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Api.Jobs;

/// <summary>Manages Quartz cron schedules and on-demand trigger runs.</summary>
public interface IJobManager
{
    /// <summary>Brings managed cron schedules into line with the saved template settings.</summary>
    /// <remarks>Pass the complete set of templates. Managed cron schedules absent from that set are removed. On-demand triggers are outside reconciliation.</remarks>
    /// <param name="templates">All persisted templates and their desired trigger settings.</param>
    /// <param name="cancellationToken">Cancels scheduler operations.</param>
    Task ReconcileCronTriggersAsync(IEnumerable<SessionTemplate> templates, CancellationToken cancellationToken);

    /// <summary>Schedules a one-time execution using the supplied trigger settings.</summary>
    /// <param name="template">The template to execute.</param>
    /// <param name="trigger">The handler, agent group, and parameters for this execution.</param>
    Task RunTriggerAsync(SessionTemplate template, SessionTrigger trigger);

    /// <summary>Reads the next fire time from Quartz for a trigger.</summary>
    /// <param name="jobName">The template name used as the Quartz trigger group.</param>
    /// <param name="triggerName">The trigger name within that group.</param>
    /// <returns>The next scheduled time, or <see langword="null"/> if Quartz has no next fire time.</returns>
    Task<DateTimeOffset?> GetNextFireTimeUtcAsync(string jobName, string triggerName);
}

/// <inheritdoc/>
public class JobManager(ILogger<JobManager> logger, ISchedulerFactory schedulerFactory) : IJobManager
{
    /// <inheritdoc/>
    public async Task ReconcileCronTriggersAsync(IEnumerable<SessionTemplate> templates, CancellationToken cancellationToken)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        var desiredKeys = new HashSet<TriggerKey>();
        foreach (var template in templates)
        {
            foreach (var definition in template.Triggers.OfType<CronSessionTrigger>())
            {
                var key = new TriggerKey(definition.Name, template.Name);
                if (!desiredKeys.Add(key))
                {
                    logger.LogWarning("Multiple cron triggers have the Quartz key {TriggerKey}", key);
                    continue;
                }

                try
                {
                    await SyncCronTriggerAsync(scheduler, template, definition, key, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Unable to reconcile cron trigger {TriggerKey}", key);
                }
            }
        }

        var scheduledKeys = await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.AnyGroup(), cancellationToken);
        foreach (var key in scheduledKeys.Where(key => !desiredKeys.Contains(key)))
        {
            var trigger = await scheduler.GetTrigger(key, cancellationToken);
            if (trigger is ICronTrigger && trigger.JobDataMap.ContainsKey("trigger-name"))
            {
                await scheduler.UnscheduleJob(key, cancellationToken);
            }
        }
    }

    private static async Task SyncCronTriggerAsync(IScheduler scheduler, SessionTemplate template, CronSessionTrigger definition,
        TriggerKey key, CancellationToken cancellationToken)
    {
        var existing = await scheduler.GetTrigger(key, cancellationToken);
        string arguments = definition.Parameters.ToCommaSeperateString();
        string expression = CronExpression.Parse(definition.CronExpression).CronExpressionString;
        if (existing is not ICronTrigger cron || cron.CronExpressionString != expression
            || cron.JobDataMap.GetString("template-id") != template.Id
            || cron.JobDataMap.GetString("handler-key") != definition.Handler
            || cron.JobDataMap.GetString("handler-arguments") != arguments
            || cron.JobDataMap.GetString("agent-group") != definition.Group)
        {
            var job = await GetOrCreateJobAsync(scheduler, template.Name, cancellationToken);
            var updated = TriggerBuilder.Create().WithIdentity(key)
                .UsingJobData("template-id", template.Id)
                .UsingJobData("trigger-name", definition.Name)
                .UsingJobData("handler-key", definition.Handler)
                .UsingJobData("handler-arguments", arguments)
                .UsingJobData("agent-group", definition.Group)
                .ForJob(job).WithCronSchedule(expression).StartNow().Build();

            if (existing is null)
            {
                await scheduler.ScheduleJob(updated, cancellationToken: cancellationToken);
            }
            else
            {
                await scheduler.RescheduleJob(key, updated, cancellationToken);
            }
        }

        var state = await scheduler.GetTriggerState(key, cancellationToken);
        if (definition.IsEnabled && state == TriggerState.Paused)
        {
            await scheduler.ResumeTrigger(key, cancellationToken);
        }
        else if (!definition.IsEnabled && state != TriggerState.Paused)
        {
            await scheduler.PauseTrigger(key, cancellationToken);
        }
    }

    private static async Task<IJobDetail> GetOrCreateJobAsync(IScheduler scheduler, string templateName,
        CancellationToken cancellationToken = default)
    {
        var key = new JobKey(templateName, templateName);
        var job = await scheduler.GetJobDetail(key, cancellationToken);
        if (job is null)
        {
            job = JobBuilder.Create<ProcessTriggerJob>().WithIdentity(key).StoreDurably(true)
                .UsingJobData("template-name", templateName).Build();
            await scheduler.AddJob(job, new AddJobOptions { Replace = true }, cancellationToken);
        }
        return job;
    }

    /// <inheritdoc/>
    public async Task RunTriggerAsync(SessionTemplate template, SessionTrigger trigger)
    {
        var scheduler = await schedulerFactory.GetScheduler();
        var job = await GetOrCreateJobAsync(scheduler, template.Name);
        var oneTimeTrigger = TriggerBuilder.Create()
            .WithIdentity($"{trigger.Name}-{Guid.NewGuid():N}", template.Name)
            .UsingJobData("trigger-name", trigger.Name)
            .UsingJobData("handler-key", trigger.Handler)
            .UsingJobData("handler-arguments", trigger.Parameters.ToCommaSeperateString())
            .UsingJobData("agent-group", trigger.Group)
            .ForJob(job).StartNow().Build();
        await scheduler.ScheduleJob(oneTimeTrigger);
        logger.LogInformation("Ad hoc trigger {TriggerKey} was scheduled", oneTimeTrigger.Key);
    }

    /// <inheritdoc/>
    public async Task<DateTimeOffset?> GetNextFireTimeUtcAsync(string jobName, string triggerName)
    {
        var scheduler = await schedulerFactory.GetScheduler();
        var trigger = await scheduler.GetTrigger(new TriggerKey(triggerName, jobName));
        return trigger?.NextFireTimeUtc;
    }
}
