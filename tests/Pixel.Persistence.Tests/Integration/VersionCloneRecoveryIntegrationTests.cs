using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Integration;

public partial class MongoRepositoryIntegrationTests
{
    [Test(Description = "Retries an interrupted project clone, reuses copied artifacts, and publishes its destination exactly once.")]
    public async Task ProjectCloneRetryReusesExistingArtifactsAndPublishesOnce()
    {
        var references = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        var fixtures = new TestFixtureRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var tests = new TestCaseRepository(NullLogger<TestFixtureRepository>.Instance, settings, database);
        var data = new TestDataRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var realFiles = new ProjectFilesRepository(NullLogger<FilesRepository>.Instance, settings, database);
        var projects = new ProjectsRepository(NullLogger<ProjectsRepository>.Instance, settings, database);
        var injectedFailure = new InvalidOperationException("Injected failure after the first file was promoted.");
        var cloneService = CreateCloneService(FailOnceDuringFileStage(realFiles, injectedFailure),
            new PrefabFilesRepository(NullLogger<FilesRepository>.Instance, settings, database), fixtures, tests, data);
        var projectId = Guid.NewGuid().ToString("N");
        var source = new VersionInfo { Version = new Version(1, 0) };
        var destination = new VersionInfo { Version = new Version(2, 0) };

        await projects.AddProjectAsync(new AutomationProject { ProjectId = projectId, AvailableVersions = [source] }, default);
        await references.AddProjectReferences(projectId, source.ToString(), new ProjectReferences());
        await fixtures.AddFixturesAsync(projectId, source.ToString(), [new TestFixture { Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(), FixtureId = "fixture" }], default);
        await tests.AddTestCasesAsync(projectId, source.ToString(), [new TestCase { Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(), FixtureId = "fixture", TestCaseId = "test" }], default);
        await data.AddDataSourcesAsync(projectId, source.ToString(), [new TestDataSource { Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(), DataSourceId = "data" }], default);
        await realFiles.AddOrUpdateFileAsync(projectId, source.ToString(), new ProjectDataFile { FileName = "a.proc", FilePath = "a.proc", Tag = "flow", Bytes = [1, 2] });
        await realFiles.AddOrUpdateFileAsync(projectId, source.ToString(), new ProjectDataFile { FileName = "b.proc", FilePath = "b.proc", Tag = "flow", Bytes = [3, 4] });

        var failure = Assert.ThrowsAsync<InvalidOperationException>(() =>
            cloneService.CloneProjectVersionAsync(projectId, destination, source, default));
        Assert.That(failure, Is.SameAs(injectedFailure));
        Assert.That((await projects.FindByIdAsync(projectId, default)).AvailableVersions.Select(item => item.Version),
            Is.EqualTo(new[] { source.Version }));
        var referenceCollection = database.GetCollection<ProjectReferences>(settings.ProjectReferencesCollectionName);
        var destinationReferenceFilter = Builders<ProjectReferences>.Filter.Eq(item => item.ProjectId, projectId) &
                                         Builders<ProjectReferences>.Filter.Eq(item => item.ProjectVersion, destination.ToString());
        Assert.That(await referenceCollection.CountDocumentsAsync(destinationReferenceFilter), Is.EqualTo(1));
        var destinationReferenceId = (await referenceCollection.Find(destinationReferenceFilter).SingleAsync()).Id;
        var partialFiles = await realFiles.GetFileMetadataAsync(projectId, destination.ToString());
        Assert.That(partialFiles, Has.Count.EqualTo(1));
        var promotedName = partialFiles.Single().FileName;
        var gridFsFiles = database.GetCollection<MongoDB.Bson.BsonDocument>(settings.ProjectFilesBucketName + ".files");
        var promotedFilter = MongoDB.Driver.Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("filename", promotedName) &
                             MongoDB.Driver.Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("metadata.projectId", projectId) &
                             MongoDB.Driver.Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("metadata.projectVersion", destination.ToString());
        var promotedFileId = (await gridFsFiles.Find(promotedFilter).SingleAsync())["_id"];

        await cloneService.CloneProjectVersionAsync(projectId, destination, source, default);

        var storedProject = await projects.FindByIdAsync(projectId, default);
        var copiedFiles = await realFiles.GetFileMetadataAsync(projectId, destination.ToString());
        var promotedFileAfterRetry = await gridFsFiles.Find(promotedFilter).SingleAsync();
        var referenceAfterRetry = await referenceCollection.Find(destinationReferenceFilter).SingleAsync();
        Assert.Multiple(() =>
        {
            Assert.That(storedProject.AvailableVersions.Select(item => item.Version), Is.EqualTo(new[] { source.Version, destination.Version }));
            Assert.That(copiedFiles.Select(file => file.FileName), Is.EquivalentTo(new[] { "a.proc", "b.proc" }));
            Assert.That(copiedFiles.Select(file => file.FileName).Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(2));
            Assert.That(promotedFileAfterRetry["_id"], Is.EqualTo(promotedFileId), "The already-promoted file should be reused by retry.");
            Assert.That(referenceAfterRetry.Id, Is.EqualTo(destinationReferenceId), "The already-cloned reference should be reused by retry.");
        });
        foreach (var expected in new[] { ("a.proc", new byte[] { 1, 2 }), ("b.proc", new byte[] { 3, 4 }) })
            Assert.That((await realFiles.GetFileAsync(projectId, destination.ToString(), expected.Item1)).Bytes, Is.EqualTo(expected.Item2));
        Assert.That(await database.GetCollection<ProjectReferences>(settings.ProjectReferencesCollectionName)
            .CountDocumentsAsync(item => item.ProjectId == projectId && item.ProjectVersion == destination.ToString()), Is.EqualTo(1));
        Assert.That(await database.GetCollection<TestFixture>(settings.FixturesCollectionName)
            .CountDocumentsAsync(item => item.ProjectId == projectId && item.ProjectVersion == destination.ToString()), Is.EqualTo(1));
        Assert.That(await database.GetCollection<TestCase>(settings.TestsCollectionName)
            .CountDocumentsAsync(item => item.ProjectId == projectId && item.ProjectVersion == destination.ToString()), Is.EqualTo(1));
        Assert.That(await database.GetCollection<TestDataSource>(settings.TestDataCollectionName)
            .CountDocumentsAsync(item => item.ProjectId == projectId && item.ProjectVersion == destination.ToString()), Is.EqualTo(1));
    }

    [Test(Description = "Rejects a concurrent clone of the same destination while the first clone owns its lease, then publishes once.")]
    public async Task ConcurrentProjectCloneRejectsSecondOwnerAndPublishesOnce()
    {
        var references = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        var fixtures = new TestFixtureRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var tests = new TestCaseRepository(NullLogger<TestFixtureRepository>.Instance, settings, database);
        var data = new TestDataRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var realFiles = new ProjectFilesRepository(NullLogger<FilesRepository>.Instance, settings, database);
        var projects = new ProjectsRepository(NullLogger<ProjectsRepository>.Instance, settings, database);
        var projectId = Guid.NewGuid().ToString("N");
        var source = new VersionInfo { Version = new Version(1, 0) };
        var destination = new VersionInfo { Version = new Version(2, 0) };
        var stageEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStage = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cloneFiles = PauseFirstFileStage(realFiles, stageEntered, releaseStage);
        var cloneService = CreateCloneService(cloneFiles,
            new PrefabFilesRepository(NullLogger<FilesRepository>.Instance, settings, database), fixtures, tests, data);
        var competingCloneService = CreateCloneService(realFiles,
            new PrefabFilesRepository(NullLogger<FilesRepository>.Instance, settings, database), fixtures, tests, data);

        await projects.AddProjectAsync(new AutomationProject { ProjectId = projectId, AvailableVersions = [source] }, default);
        await references.AddProjectReferences(projectId, source.ToString(), new ProjectReferences());
        await data.AddDataSourcesAsync(projectId, source.ToString(), [new TestDataSource
        {
            Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(), DataSourceId = "source-data"
        }], default);
        await realFiles.AddOrUpdateFileAsync(projectId, source.ToString(), new ProjectDataFile { FileName = "flow.proc", FilePath = "flow.proc", Tag = "flow", Bytes = [5, 6] });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task firstAttempt = null;
        try
        {
            firstAttempt = cloneService.CloneProjectVersionAsync(projectId, destination, source, timeout.Token);
            await stageEntered.Task.WaitAsync(timeout.Token);

            var competingAttempt = Assert.ThrowsAsync<InvalidOperationException>(() =>
                competingCloneService.CloneProjectVersionAsync(projectId, destination, source, timeout.Token));
            Assert.That(competingAttempt.Message, Does.Contain("already in progress"));

            releaseStage.TrySetResult(true);
            await firstAttempt.WaitAsync(timeout.Token);
        }
        finally
        {
            releaseStage.TrySetResult(true);
            if (firstAttempt != null)
                await firstAttempt.WaitAsync(TimeSpan.FromSeconds(10));
        }

        var storedProject = await projects.FindByIdAsync(projectId, default);
        var destinationFiles = await realFiles.GetFileMetadataAsync(projectId, destination.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(storedProject.AvailableVersions.Select(item => item.Version), Is.EqualTo(new[] { source.Version, destination.Version }));
            Assert.That(destinationFiles.Select(file => file.FileName), Is.EqualTo(new[] { "flow.proc" }));
        });
        Assert.That(await database.GetCollection<ProjectReferences>(settings.ProjectReferencesCollectionName)
            .CountDocumentsAsync(item => item.ProjectId == projectId && item.ProjectVersion == destination.ToString()), Is.EqualTo(1));
        Assert.That(await database.GetCollection<MongoDB.Bson.BsonDocument>("VersionCloneOperations")
            .CountDocumentsAsync(item => item["_id"] == $"Project:{projectId}:{destination}" && item["state"] == "Completed"), Is.EqualTo(1));
    }

    private static IProjectFilesRepository FailOnceDuringFileStage(IProjectFilesRepository real, Exception failure)
    {
        var stages = 0;
        return CreateFileProxy(real, async (projectId, version, file, operation, owner) =>
        {
            if (Interlocked.Increment(ref stages) == 2)
                throw failure;
            await real.StageCloneFileAsync(projectId, version, file, operation, owner);
        });
    }

    private static IProjectFilesRepository PauseFirstFileStage(
        IProjectFilesRepository real,
        TaskCompletionSource<bool> stageEntered,
        TaskCompletionSource<bool> releaseStage)
    {
        var firstStage = 0;
        return CreateFileProxy(real, async (projectId, version, file, operation, owner) =>
        {
            if (Interlocked.Increment(ref firstStage) == 1)
            {
                stageEntered.TrySetResult(true);
                await releaseStage.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
            await real.StageCloneFileAsync(projectId, version, file, operation, owner);
        });
    }

    private static IProjectFilesRepository CreateFileProxy(
        IProjectFilesRepository real,
        Func<string, string, ProjectDataFile, string, string, Task> stage)
    {
        var proxy = Substitute.For<IProjectFilesRepository>();
        proxy.GetFileMetadataAsync(Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => real.GetFileMetadataAsync(call.ArgAt<string>(0), call.ArgAt<string>(1)));
        proxy.GetCloneFilesAsync(Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => real.GetCloneFilesAsync(call.ArgAt<string>(0), call.ArgAt<string>(1)));
        proxy.StageCloneFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ProjectDataFile>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => stage(call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<ProjectDataFile>(2), call.ArgAt<string>(3), call.ArgAt<string>(4)));
        proxy.PromoteCloneFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => real.PromoteCloneFileAsync(call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<string>(2), call.ArgAt<string>(3), call.ArgAt<string>(4)));
        proxy.DeleteStagedCloneFilesAsync(Arg.Any<string>())
            .Returns(call => real.DeleteStagedCloneFilesAsync(call.ArgAt<string>(0)));
        return proxy;
    }
}
