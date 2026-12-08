using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Services.Api.Jobs;
using Pixel.Persistence.Services.Api.Services;
using Quartz;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Integration;

public partial class MongoRepositoryIntegrationTests
{
    [Test(Description = "Rejects a move to a missing data-source group and preserves the source membership in MongoDB.")]
    public async Task MoveToMissingDataSourceGroupPreservesSourceMembership()
    {
        var repository = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        var project = Guid.NewGuid().ToString("N");
        await repository.AddProjectReferences(project, "1.0", new ProjectReferences());
        await repository.AddDataSourceGroupAsync(project, "1.0", "source");
        await repository.AddDataSourceToGroupAsync(project, "1.0", "source", "data");
        await repository.AddDataSourceGroupAsync(project, "1.0", "unrelated");
        await repository.AddDataSourceToGroupAsync(project, "1.0", "unrelated", "other");

        Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.MoveDataSourceToGroupAsync(project, "1.0", "data", "source", "missing"));

        var stored = await repository.GetProjectReferences(project, "1.0");
        Assert.That(stored.TestDataSources.Select(group => group.GroupName), Is.EquivalentTo(new[] { "source", "unrelated" }));
        Assert.That(stored.TestDataSources.Single(group => group.GroupName == "source").Collection, Is.EqualTo(new[] { "data" }));
        Assert.That(stored.TestDataSources.Single(group => group.GroupName == "unrelated").Collection, Is.EqualTo(new[] { "other" }));
    }

    [Test(Description = "Rejects a stale trigger-list replacement and preserves the winning list and revision in MongoDB.")]
    public async Task TriggerReplacementRejectsAStaleTemplateRevision()
    {
        var repository = new TemplateRepository(NullLogger<TemplateRepository>.Instance, settings, database);
        var template = new SessionTemplate { Name = $"revision-{Guid.NewGuid():N}" };
        await repository.CreateTemplateAsync(template);
        var firstEdit = await repository.GetTemplateByIdAsync(template.Id);
        var staleEdit = await repository.GetTemplateByIdAsync(template.Id);
        var winner = new CronSessionTrigger { Name = "winner", CronExpression = "0 0 1 * * ?" };
        var staleTrigger = new CronSessionTrigger { Name = "stale", CronExpression = "0 0 2 * * ?" };

        Assert.That(await repository.TryReplaceTriggersAsync(firstEdit, [winner]), Is.True);
        Assert.That(await repository.TryReplaceTriggersAsync(staleEdit, [staleTrigger]), Is.False);

        var stored = await repository.GetTemplateByIdAsync(template.Id);
        Assert.That(stored.Revision, Is.EqualTo(firstEdit.Revision + 1));
        Assert.That(stored.Triggers.Select(trigger => trigger.Name), Is.EqualTo(new[] { winner.Name }));
        Assert.That(((CronSessionTrigger)stored.Triggers.Single()).CronExpression, Is.EqualTo(winner.CronExpression));
    }

    [Test(Description = "After an initial scheduler failure, Quartz reconciles the latest saved trigger from MongoDB.")]
    public async Task QuartzReconcilesSavedTriggerAfterSchedulerFailure()
    {
        var repository = new TemplateRepository(NullLogger<TemplateRepository>.Instance, settings, database);
        var template = new SessionTemplate { Name = $"recovery-{Guid.NewGuid():N}" };
        await repository.CreateTemplateAsync(template);
        var definition = new CronSessionTrigger
        {
            Name = "nightly", CronExpression = "0 0 3 * * ?", Handler = "handler", Group = "agents"
        };
        var key = new TriggerKey(definition.Name, template.Name);
        await using var factory = QuartzSchedulerBuilder.Create(builder => builder
            .ConfigureScheduler(options => options.InstanceName = $"test-{Guid.NewGuid():N}")
            .UseDefaultThreadPool(maxConcurrency: 1)
            .UseInMemoryStore())
            .Build();
        var scheduler = await factory.GetScheduler();
        var recoveringFactory = Substitute.For<ISchedulerFactory>();
        recoveringFactory.GetScheduler(Arg.Any<CancellationToken>()).Returns(
            ValueTask.FromException<IScheduler>(new SchedulerException("Injected scheduler failure")),
            ValueTask.FromResult(scheduler));
        var jobs = new JobManager(NullLogger<JobManager>.Instance, recoveringFactory);
        using var scheduling = new QuartzJobBuilderService(NullLogger<QuartzJobBuilderService>.Instance, repository, jobs);
        var administration = new TriggerAdministrationService(repository, scheduling);

        var result = await administration.AddTriggerAsync(new AddTriggerRequest(template.Id, definition));
        Assert.That(result.Outcome, Is.EqualTo(TriggerAdministrationOutcome.Applied));
        var stored = await repository.GetTemplateByIdAsync(template.Id);
        Assert.That(stored.Triggers.Select(trigger => trigger.Name), Is.EqualTo(new[] { definition.Name }));
        Assert.That(await scheduler.GetTrigger(key), Is.Null);

        var latest = (CronSessionTrigger)stored.Triggers.Single();
        latest.Handler = "updated-handler";
        latest.CronExpression = "0 0 4 * * ?";
        Assert.That(await repository.TryReplaceTriggersAsync(stored, [latest]), Is.True);

        await scheduling.ReconcileAsync();

        var scheduled = await scheduler.GetTrigger(key);
        Assert.That(scheduled, Is.InstanceOf<ICronTrigger>());
        Assert.That(((ICronTrigger)scheduled).CronExpressionString, Is.EqualTo(latest.CronExpression));
        Assert.That(scheduled.JobDataMap.GetString("template-id"), Is.EqualTo(template.Id));
        Assert.That(scheduled.JobDataMap.GetString("handler-key"), Is.EqualTo(latest.Handler));
        Assert.That(scheduled.JobDataMap.GetString("agent-group"), Is.EqualTo(definition.Group));
        await recoveringFactory.Received(2).GetScheduler(Arg.Any<CancellationToken>());
    }
}
