using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver.GridFS;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using Pixel.Persistence.Services.Api.Jobs;
using Pixel.Persistence.Services.Api.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Integration;

public partial class MongoRepositoryIntegrationTests
{
    [TestCase(false, Description = "Verifies project files can be filtered by tag or extension, replaced, and deleted within their project and version.")]
    [TestCase(true, Description = "Verifies prefab files can be filtered by tag or extension, replaced, and deleted within their prefab and version.")]
    public async Task VersionedFilesListFilterReplaceAndDeleteInTheirOwnBucket(bool isPrefab)
    {
        IFilesRepository repository = isPrefab
            ? new PrefabFilesRepository(NullLogger<FilesRepository>.Instance, settings, database)
            : new ProjectFilesRepository(NullLogger<FilesRepository>.Instance, settings, database);
        var owner = Guid.NewGuid().ToString("N");
        var script = new ProjectDataFile { FileName = "step.csx", FilePath = "scripts/step.csx", Tag = "script", Bytes = [1] };
        var asset = new ProjectDataFile { FileName = "step.json", FilePath = "assets/step.json", Tag = "asset", Bytes = [2] };
        await repository.AddOrUpdateFileAsync(owner, "1.0", script);
        await repository.AddOrUpdateFileAsync(owner, "1.0", asset);
        await repository.AddOrUpdateFileAsync(owner, "2.0", script);
        await repository.AddOrUpdateFileAsync("other-" + owner, "1.0", script);

        var all = await ReadAllAsync(repository.GetFilesAsync(owner, "1.0", []));
        var scripts = await ReadAllAsync(repository.GetFilesAsync(owner, "1.0", ["script", "missing"]));
        var assets = await ReadAllAsync(repository.GetFilesOfTypeAsync(owner, "1.0", "json"));
        var missing = await ReadAllAsync(repository.GetFilesOfTypeAsync(owner, "1.0", "xml"));

        Assert.Multiple(() =>
        {
            Assert.That(all.Select(file => file.FileName), Is.EquivalentTo(new[] { script.FileName, asset.FileName }));
            Assert.That(scripts.Select(file => file.Tag), Is.EqualTo(new[] { "script" }));
            Assert.That(scripts.Single().Bytes, Is.EqualTo(script.Bytes));
            Assert.That(assets.Single().FilePath, Is.EqualTo(asset.FilePath));
            Assert.That(assets.Single().Bytes, Is.EqualTo(asset.Bytes));
            Assert.That(missing, Is.Empty);
        });

        var replacement = new ProjectDataFile { FileName = script.FileName, FilePath = script.FilePath, Tag = script.Tag, Bytes = [3] };
        await repository.AddOrUpdateFileAsync(owner, "1.0", replacement);
        var replaced = await ReadAllAsync(repository.GetFilesAsync(owner, "1.0", ["script"]));
        Assert.That(replaced.Single().Bytes, Is.EqualTo(replacement.Bytes));

        await repository.DeleteFileAsync(owner, "1.0", script.FileName);
        await repository.DeleteFileAsync(owner, "1.0", script.FileName);
        Assert.That(await repository.GetFileAsync(owner, "1.0", script.FileName), Is.Null);
        Assert.That((await repository.GetFileAsync(owner, "2.0", script.FileName)).Bytes, Is.EqualTo(script.Bytes));
        Assert.That((await repository.GetFileAsync("other-" + owner, "1.0", script.FileName)).Bytes, Is.EqualTo(script.Bytes));
    }

    [Test(Description = "Enumerates compose filenames and bytes and checks that a missing name signals GridFS file not found.")]
    public async Task ComposeEnumerationReturnsStoredNamesAndBytes()
    {
        var repository = new ComposeFilesRepository(NullLogger<ComposeFilesRepository>.Instance, settings, database);
        var name = $"{Guid.NewGuid():N}.yml";
        Assert.ThrowsAsync<GridFSFileNotFoundException>(() => repository.GetFileAsync(name));
        await repository.AddOrUpdateFileAsync(name, [6, 7]);

        var names = await ReadAllAsync(repository.GetAllFileNamesAsync());
        var files = await ReadAllAsync(repository.GetAllFilesAsync());

        Assert.That(names, Does.Contain(name));
        Assert.That(files.Single(file => file.FileName == name).Bytes, Is.EqualTo(new byte[] { 6, 7 }));
        await repository.DeleteFileAsync(name);
    }

    [TestCase(false, Description = "Pauses and resumes one trigger while retaining the other trigger and unrelated template settings.")]
    [TestCase(true, Description = "Pauses and resumes all triggers while preserving unrelated template settings and individual trigger deletion.")]
    public async Task TemplateUpdateAndTriggerStateChangesPreserveUnrelatedSettings(bool entireTemplate)
    {
        var repository = new TemplateRepository(NullLogger<TemplateRepository>.Instance, settings, database);
        using var scheduling = new QuartzJobBuilderService(NullLogger<QuartzJobBuilderService>.Instance, repository, Substitute.For<IJobManager>());
        var administration = new TriggerAdministrationService(repository, scheduling);
        var template = new SessionTemplate { Name = $"workflow-{Guid.NewGuid():N}", ProjectName = "existing-project" };
        await repository.CreateTemplateAsync(template);
        var first = new CronSessionTrigger { Name = "first", Handler = "handler", Group = "agents", CronExpression = "0 0 0 * * ?" };
        var second = new CronSessionTrigger { Name = "second", Handler = "handler", Group = "agents", CronExpression = "0 0 1 * * ?" };
        Assert.That((await administration.AddTriggerAsync(new AddTriggerRequest(template.Id, first))).Outcome, Is.EqualTo(TriggerAdministrationOutcome.Applied));
        Assert.That((await administration.AddTriggerAsync(new AddTriggerRequest(template.Id, second))).Outcome, Is.EqualTo(TriggerAdministrationOutcome.Applied));

        var update = new SessionTemplate { Id = template.Id, Name = $"{template.Name}-updated", TargetVersion = "2.0",
            Selector = "changed", InitFunction = "Init()", ProjectName = "different-project" };
        await repository.UpdateTemplateAsync(update);
        var saved = await repository.GetTemplateByIdAsync(template.Id);
        Assert.Multiple(() =>
        {
            Assert.That(saved.Name, Is.EqualTo(update.Name));
            Assert.That(saved.TargetVersion, Is.EqualTo("2.0"));
            Assert.That(saved.Selector, Is.EqualTo("changed"));
            Assert.That(saved.InitFunction, Is.EqualTo("Init()"));
            Assert.That(saved.ProjectName, Is.EqualTo(template.ProjectName));
            Assert.That(saved.Triggers.Select(trigger => trigger.Name), Is.EquivalentTo(new[] { "first", "second" }));
        });
        Assert.That((await repository.GetAllTemplatesAsync()).Select(item => item.Id), Does.Contain(template.Id));
        Assert.That((await repository.GetTemplatesAsync(new GetTemplatesRequest { CurrentPage = 1, PageSize = 50 }))
            .Items.Select(item => item.Id), Does.Contain(template.Id));

        var pause = entireTemplate
            ? await administration.PauseTemplateAsync(saved.Name)
            : await administration.PauseTriggerAsync(saved.Name, first.Name);
        Assert.That(pause.Outcome, Is.EqualTo(TriggerAdministrationOutcome.Applied));

        var paused = await repository.GetTemplateByNameAsync(saved.Name);
        Assert.That(paused.Triggers.Single(trigger => trigger.Name == first.Name).IsEnabled, Is.False);
        Assert.That(paused.Triggers.Single(trigger => trigger.Name == second.Name).IsEnabled, Is.EqualTo(!entireTemplate));

        var resume = entireTemplate
            ? await administration.ResumeTemplateAsync(saved.Name)
            : await administration.ResumeTriggerAsync(saved.Name, first.Name);
        Assert.That(resume.Outcome, Is.EqualTo(TriggerAdministrationOutcome.Applied));

        var resumed = await repository.GetTemplateByNameAsync(saved.Name);
        Assert.That(resumed.Triggers.All(trigger => trigger.IsEnabled), Is.True);
        Assert.That((await administration.DeleteTriggerAsync(resumed.Id, first.Name)).Outcome, Is.EqualTo(TriggerAdministrationOutcome.Applied));
        var remaining = await repository.GetTemplateByIdAsync(template.Id);
        Assert.That(remaining.Triggers.Select(trigger => trigger.Name), Is.EqualTo(new[] { second.Name }));
        Assert.That(await repository.TryDeleteTemplateAsync(template.Id), Is.True);
        Assert.That(await repository.TryDeleteTemplateAsync(template.Id), Is.False);
    }

    [TestCase(false, Description = "Persists Linux handler updates and records the subtype and revision after soft deletion.")]
    [TestCase(true, Description = "Persists Docker handler updates, including its compose filename, and records the subtype and revision after soft deletion.")]
    public async Task HandlerUpdateAndSoftDeletePersistSubtypeAndRevision(bool isDocker)
    {
        var repository = new TemplateHandlerRepository(NullLogger<TemplateHandlerRepository>.Instance, settings, database);
        TemplateHandler handler = isDocker ? new DockerTemplateHandler { DockerComposeFileName = "original.yml" } : new LinuxTemplateHandler();
        handler.Name = $"handler-{Guid.NewGuid():N}";
        await repository.AddHandlerAsync(handler, default);
        handler.Description = "updated";
        handler.Parameters = new Dictionary<string, string> { ["env"] = "qa" };
        if (handler is DockerTemplateHandler docker)
            docker.DockerComposeFileName = "updated.yml";

        await repository.UpdateHandlerAsync(handler, default);

        var saved = await repository.FindByIdAsync(handler.Id, default);
        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.TypeOf(handler.GetType()));
            Assert.That(saved.Description, Is.EqualTo("updated"));
            Assert.That(saved.Parameters["env"], Is.EqualTo("qa"));
            Assert.That(saved.Revision, Is.EqualTo(handler.Revision + 1));
            if (saved is DockerTemplateHandler savedDocker)
                Assert.That(savedDocker.DockerComposeFileName, Is.EqualTo("updated.yml"));
        });
        Assert.That((await repository.GetAllAsync(default)).Select(item => item.Id), Does.Contain(handler.Id));
        Assert.That((await repository.GetHandlersAsync(new GetHandlersRequest { CurrentPage = 1, PageSize = 50 }))
            .Items.Select(item => item.Id), Does.Contain(handler.Id));

        await repository.DeleteHandlerAsync(handler.Id, default);

        var deleted = await repository.FindByIdAsync(handler.Id, default);
        Assert.That(deleted.IsDeleted, Is.True);
        Assert.That(deleted.Revision, Is.EqualTo(saved.Revision + 1));
        Assert.That(await repository.FindByIdAsync(ObjectId.GenerateNewId().ToString(), default), Is.Null);
    }

    private static async Task<List<T>> ReadAllAsync<T>(IAsyncEnumerable<T> items)
    {
        var result = new List<T>();
        await foreach (var item in items)
            result.Add(item);
        return result;
    }
}
