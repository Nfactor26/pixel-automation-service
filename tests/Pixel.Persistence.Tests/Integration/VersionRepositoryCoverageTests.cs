using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;

namespace Pixel.Persistence.Tests.Integration;

public partial class MongoRepositoryIntegrationTests
{
    [TestCase(false, Description = "Clones project references, fixtures, tests, data sources, and eligible files while keeping the source version intact.")]
    [TestCase(true, Description = "Clones prefab references and eligible files while keeping the source version intact.")]
    public async Task CloningCopiesOnlySourceArtifactsAndAddsTheNewVersion(bool prefab)
    {
        var references = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        var fixtures = new TestFixtureRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var tests = new TestCaseRepository(NullLogger<TestFixtureRepository>.Instance, settings, database);
        var data = new TestDataRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var projectFiles = new ProjectFilesRepository(NullLogger<FilesRepository>.Instance, settings, database);
        var prefabFiles = new PrefabFilesRepository(NullLogger<FilesRepository>.Instance, settings, database);
        var projects = new ProjectsRepository(NullLogger<ProjectsRepository>.Instance, settings, database, fixtures, tests, references, data, projectFiles);
        var prefabs = new PrefabsRepository(NullLogger<PrefabsRepository>.Instance, settings, database, prefabFiles, references);
        var source = new VersionInfo { Version = new Version(1, 0) };
        var destination = new VersionInfo { Version = new Version(2, 0) };
        var id = Guid.NewGuid().ToString("N");
        var name = $"Clone {id}";
        IFilesRepository files = prefab ? prefabFiles : projectFiles;

        Func<VersionInfo, Task> clone;
        if (prefab)
        {
            var owner = new PrefabProject { ProjectId = id, Name = name, AvailableVersions = [source] };
            await prefabs.AddPrefabAsync(owner, default);
            Assert.That((await prefabs.FindAllAsync(default)).Select(item => item.ProjectId), Does.Contain(id));
            Assert.ThrowsAsync<InvalidOperationException>(() => prefabs.AddPrefabAsync(owner, default));
            clone = version => prefabs.AddPrefabVersionAsync(id, version, source, default);
        }
        else
        {
            await projects.AddProjectAsync(new AutomationProject { ProjectId = id, Name = name, AvailableVersions = [source] }, default);
            Assert.That((await projects.FindAllAsync(default)).Select(item => item.ProjectId), Does.Contain(id));
            await fixtures.AddFixturesAsync(id, "1.0", [new TestFixture { FixtureId = "fixture" }], default);
            await tests.AddTestCasesAsync(id, "1.0", [new TestCase { FixtureId = "fixture", TestCaseId = "test" }], default);
            await data.AddDataSourcesAsync(id, "1.0", [new TestDataSource { DataSourceId = "data" }], default);
            clone = version => projects.AddProjectVersionAsync(id, version, source, default);
        }
        var sourceReferences = new ProjectReferences();
        await references.AddProjectReferences(id, "1.0", sourceReferences);
        await files.AddOrUpdateFileAsync(id, "1.0", new ProjectDataFile { FileName = "flow.proc", FilePath = "flow/flow.proc", Tag = "flow", Bytes = [1, 2] });
        foreach (var nameToSkip in new[] { "model.dll", "model.pdb" })
            await files.AddOrUpdateFileAsync(id, "1.0", new ProjectDataFile { FileName = nameToSkip, FilePath = nameToSkip, Tag = "build", Bytes = [3] });

        await clone(destination);

        var versions = prefab
            ? (await prefabs.FindByNameAsync(name, default)).AvailableVersions
            : (await projects.FindByNameAsync(name, default)).AvailableVersions;
        Assert.That(versions.Select(item => item.Version), Is.EqualTo(new[] { source.Version, destination.Version }));
        Assert.That((await references.GetProjectReferences(id, "2.0")).Id, Is.Not.EqualTo(sourceReferences.Id));
        Assert.That((await references.GetProjectReferences(id, "1.0")).Id, Is.EqualTo(sourceReferences.Id));
        var copied = await ReadAllAsync(files.GetFilesAsync(id, "2.0", []));
        Assert.That(copied.Select(file => file.FileName), Is.EqualTo(new[] { "flow.proc" }));
        Assert.That(copied.Single().Bytes, Is.EqualTo(new byte[] { 1, 2 }));
        Assert.That((await ReadAllAsync(files.GetFilesAsync(id, "1.0", []))).Count, Is.EqualTo(3));
        if (!prefab)
        {
            var since = DateTime.UnixEpoch;
            var originalFixtures = await fixtures.GetFixturesAsync(id, "1.0", since, default);
            var copiedFixtures = await fixtures.GetFixturesAsync(id, "2.0", since, default);
            Assert.That(copiedFixtures.Single().FixtureId, Is.EqualTo(originalFixtures.Single().FixtureId));
            Assert.That(copiedFixtures.Single().Id, Is.Not.EqualTo(originalFixtures.Single().Id));
            var originalTests = await tests.GetTestCasesAsync(id, "1.0", since, default);
            var copiedTests = await tests.GetTestCasesAsync(id, "2.0", since, default);
            Assert.That(copiedTests.Single().TestCaseId, Is.EqualTo(originalTests.Single().TestCaseId));
            Assert.That(copiedTests.Single().Id, Is.Not.EqualTo(originalTests.Single().Id));
            var originalData = await data.GetDataSourcesAsync(id, "1.0", since, default);
            var copiedData = await data.GetDataSourcesAsync(id, "2.0", since, default);
            Assert.That(copiedData.Single().DataSourceId, Is.EqualTo(originalData.Single().DataSourceId));
            Assert.That(copiedData.Single().Id, Is.Not.EqualTo(originalData.Single().Id));
        }
        var duplicate = Assert.ThrowsAsync<InvalidOperationException>(() => clone(destination));
        Assert.That(duplicate.Message, Does.Contain("already exists"));
    }

    [TestCase(false, true, false, Description = "Keeps the active project version's publication timestamp unset.")]
    [TestCase(false, false, false, Description = "Sets a publication timestamp when a project version is made inactive for the first time.")]
    [TestCase(false, false, true, Description = "Preserves a project version's existing publication timestamp.")]
    [TestCase(true, true, false, Description = "Keeps the active prefab version's publication timestamp unset.")]
    [TestCase(true, false, false, Description = "Sets a publication timestamp when a prefab version is made inactive for the first time.")]
    [TestCase(true, false, true, Description = "Preserves a prefab version's existing publication timestamp.")]
    public async Task VersionUpdatePreservesOrSetsPublicationTimestamp(bool prefab, bool active, bool alreadyPublished)
    {
        var references = Substitute.For<IReferencesRepository>();
        var projects = new ProjectsRepository(NullLogger<ProjectsRepository>.Instance, settings, database,
            Substitute.For<ITestFixtureRepository>(), Substitute.For<ITestCaseRepository>(), references,
            Substitute.For<ITestDataRepository>(), Substitute.For<IProjectFilesRepository>());
        var prefabs = new PrefabsRepository(NullLogger<PrefabsRepository>.Instance, settings, database,
            Substitute.For<IPrefabFilesRepository>(), references);
        var id = Guid.NewGuid().ToString("N");
        var version = new Version(1, 0);
        var previousPublication = new DateTime(2024, 4, 1, 0, 0, 0, DateTimeKind.Utc);
        var original = new VersionInfo { Version = version };
        var update = new VersionInfo { Version = version, IsActive = active, PublishedOn = alreadyPublished ? previousPublication : null };
        var missing = new VersionInfo { Version = new Version(9, 0) };
        VersionInfo stored;
        var before = DateTime.UtcNow.AddMilliseconds(-1);
        if (prefab)
        {
            await prefabs.AddPrefabAsync(new PrefabProject { ProjectId = id, AvailableVersions = [original] }, default);
            await prefabs.UpdatePrefabVersionAsync(id, update, default);
            var owner = await prefabs.FindByIdAsync(id, default);
            stored = owner.AvailableVersions.Single();
            Assert.That(owner.Revision, Is.EqualTo(2));
            Assert.ThrowsAsync<InvalidOperationException>(() => prefabs.UpdatePrefabVersionAsync(id, missing, default));
        }
        else
        {
            await projects.AddProjectAsync(new AutomationProject { ProjectId = id, AvailableVersions = [original] }, default);
            await projects.UpdateProjectVersionAsync(id, update, default);
            stored = (await projects.FindByIdAsync(id, default)).AvailableVersions.Single();
            Assert.ThrowsAsync<InvalidOperationException>(() => projects.UpdateProjectVersionAsync(id, missing, default));
        }
        Assert.That(stored.IsActive, Is.EqualTo(active));
        if (alreadyPublished)
            Assert.That(stored.PublishedOn, Is.EqualTo(previousPublication));
        else if (active)
            Assert.That(stored.PublishedOn, Is.Null);
        else
            Assert.That(stored.PublishedOn, Is.InRange(before, DateTime.UtcNow));
    }

    [TestCase(false, "references", Description = "Keeps the new project version unpublished when copying references fails.")]
    [TestCase(false, "fixtures", Description = "Keeps the new project version unpublished when copying fixtures fails.")]
    [TestCase(false, "cases", Description = "Keeps the new project version unpublished when copying test cases fails.")]
    [TestCase(false, "data", Description = "Keeps the new project version unpublished when copying data sources fails.")]
    [TestCase(false, "files", Description = "Keeps the new project version unpublished when copying files fails.")]
    [TestCase(true, "references", Description = "Keeps the new prefab version unpublished when copying references fails.")]
    [TestCase(true, "files", Description = "Keeps the new prefab version unpublished when copying files fails.")]
    public async Task CopyFailureLeavesTheNewVersionAbsentFromTheParent(bool prefab, string failingStep)
    {
        var references = Substitute.For<IReferencesRepository>();
        var fixtures = Substitute.For<ITestFixtureRepository>();
        var tests = Substitute.For<ITestCaseRepository>();
        var data = Substitute.For<ITestDataRepository>();
        var projectFiles = Substitute.For<IProjectFilesRepository>();
        var prefabFiles = Substitute.For<IPrefabFilesRepository>();
        var projects = new ProjectsRepository(NullLogger<ProjectsRepository>.Instance, settings, database, fixtures, tests, references, data, projectFiles);
        var prefabs = new PrefabsRepository(NullLogger<PrefabsRepository>.Instance, settings, database, prefabFiles, references);
        var id = Guid.NewGuid().ToString("N");
        var source = new VersionInfo { Version = new Version(1, 0) };
        var destination = new VersionInfo { Version = new Version(2, 0) };
        var failure = new InvalidOperationException($"Copy failed at {failingStep}");
        references.GetProjectReferences(id, "1.0").Returns(new ProjectReferences());
        fixtures.GetFixturesAsync(id, "1.0", Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<TestFixture>());
        tests.GetTestCasesAsync(id, "1.0", Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<TestCase>());
        data.GetDataSourcesAsync(id, "1.0", Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<TestDataSource>());
        IFilesRepository files = prefab ? prefabFiles : projectFiles;
        files.GetFilesAsync(id, "1.0", Arg.Any<string[]>()).Returns(OneVersionFile());

        switch (failingStep)
        {
            case "references":
                references.AddProjectReferences(id, "2.0", Arg.Any<ProjectReferences>()).ThrowsAsync(failure);
                break;
            case "fixtures":
                fixtures.AddFixturesAsync(id, "2.0", Arg.Any<IEnumerable<TestFixture>>(), default).ThrowsAsync(failure);
                break;
            case "cases":
                tests.AddTestCasesAsync(id, "2.0", Arg.Any<IEnumerable<TestCase>>(), default).ThrowsAsync(failure);
                break;
            case "data":
                data.AddDataSourcesAsync(id, "2.0", Arg.Any<IEnumerable<TestDataSource>>(), default).ThrowsAsync(failure);
                break;
            case "files":
                files.AddOrUpdateFileAsync(id, "2.0", Arg.Any<ProjectDataFile>()).ThrowsAsync(failure);
                break;
        }

        if (prefab)
        {
            await prefabs.AddPrefabAsync(new PrefabProject { ProjectId = id, AvailableVersions = [source] }, default);
            Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => prefabs.AddPrefabVersionAsync(id, destination, source, default)), Is.SameAs(failure));
            Assert.That((await prefabs.FindByIdAsync(id, default)).AvailableVersions.Select(item => item.Version), Is.EqualTo(new[] { source.Version }));
        }
        else
        {
            await projects.AddProjectAsync(new AutomationProject { ProjectId = id, AvailableVersions = [source] }, default);
            Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => projects.AddProjectVersionAsync(id, destination, source, default)), Is.SameAs(failure));
            Assert.That((await projects.FindByIdAsync(id, default)).AvailableVersions.Select(item => item.Version), Is.EqualTo(new[] { source.Version }));
        }
    }

    [TestCase(true, Description = "Blocks individual deletion of a referenced prefab and checks that an application-wide delete stays within its application.")]
    [TestCase(false, Description = "Soft-deletes an unreferenced prefab and checks that an application-wide delete stays within its application.")]
    public async Task PrefabDeleteRespectsReferencesAndScopesApplicationDeletes(bool referenced)
    {
        var references = Substitute.For<IReferencesRepository>();
        var repository = new PrefabsRepository(NullLogger<PrefabsRepository>.Instance, settings, database, Substitute.For<IPrefabFilesRepository>(), references);
        var id = Guid.NewGuid().ToString("N");
        var application = $"app-{id}";
        await repository.AddPrefabAsync(new PrefabProject { ProjectId = id, ApplicationId = application }, default);
        await repository.AddPrefabAsync(new PrefabProject { ProjectId = $"sibling-{id}", ApplicationId = application }, default);
        await repository.AddPrefabAsync(new PrefabProject { ProjectId = $"unrelated-{id}", ApplicationId = "other" }, default);
        references.IsPrefabInUse(id).Returns(referenced);

        if (referenced)
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeletePrefabAsync(id));
        else
            await repository.DeletePrefabAsync(id);
        Assert.That(await repository.IsPrefabDeleted(id), Is.EqualTo(!referenced));
        Assert.That(await repository.IsPrefabDeleted($"sibling-{id}"), Is.False);

        await repository.DeleteAllPrefabsForApplicationAsync(application);
        Assert.That(await repository.IsPrefabDeleted(id), Is.True);
        Assert.That(await repository.IsPrefabDeleted($"sibling-{id}"), Is.True);
        Assert.That(await repository.IsPrefabDeleted($"unrelated-{id}"), Is.False);
    }

    private static async IAsyncEnumerable<ProjectDataFile> OneVersionFile()
    {
        await Task.CompletedTask;
        yield return new ProjectDataFile { FileName = "flow.proc" };
    }
}
