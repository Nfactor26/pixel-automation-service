using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using Pixel.Persistence.Tests.Infrastructure;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Repositories;

[TestFixture]
public sealed class ProjectsRepositoryTests
{
    [Test(Description = "Queries MongoDB by project ID and returns the matching project.")]
    public async Task FindByIdAsync_ReturnsProjectMatchingRequestedIdentity()
    {
        var project = new AutomationProject { ProjectId = "project-1", Name = "One" };
        var harness = new MongoCollectionHarness<AutomationProject>();
        harness.ReturnFind(project);
        var repository = CreateRepository(harness.Collection);

        var result = await repository.FindByIdAsync("project-1", CancellationToken.None);

        Assert.That(result, Is.SameAs(project));
        Assert.That(harness.RenderCapturedFilter()["ProjectId"].AsString, Is.EqualTo("project-1"));
    }

    [Test(Description = "Rejects a duplicate project ID without inserting another document.")]
    public void AddProjectAsync_RejectsExistingProject()
    {
        var existing = new AutomationProject { ProjectId = "project-1" };
        var harness = new MongoCollectionHarness<AutomationProject>();
        harness.ReturnFind(existing);
        var collection = harness.Collection;
        var repository = CreateRepository(collection);

        Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddProjectAsync(
            new AutomationProject { ProjectId = "project-1" }, CancellationToken.None));
        _ = collection.DidNotReceive().InsertOneAsync(
            Arg.Any<AutomationProject>(), Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
    }

    private static ProjectsRepository CreateRepository(IMongoCollection<AutomationProject> collection)
    {
        var database = new MongoDatabaseHarness().AddCollection(collection).Database;
        return new ProjectsRepository(
            Substitute.For<ILogger<ProjectsRepository>>(),
            TestMongoSettings.Create(),
            database,
            Substitute.For<ITestFixtureRepository>(),
            Substitute.For<ITestCaseRepository>(),
            Substitute.For<IReferencesRepository>(),
            Substitute.For<ITestDataRepository>(),
            Substitute.For<IProjectFilesRepository>());
    }
}
