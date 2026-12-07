using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Tests.Infrastructure;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Repositories;

[TestFixture]
public sealed class SchedulingRepositoryTests
{
    [Test(Description = "Counts only matching templates and applies the requested sort and page offsets.")]
    public async Task TemplateRepository_GetTemplates_UsesFilteredCountAndSortedRequestedPage()
    {
        var page = new[]
        {
            new SessionTemplate { Name = "workflow 9" },
            new SessionTemplate { Name = "workflow 8" }
        };
        var collection = Substitute.For<IMongoCollection<SessionTemplate>>();
        var capture = new PagedQueryHarness<SessionTemplate>();
        capture.ReturnPage(collection, 17, page);
        var database = new MongoDatabaseHarness().AddCollection(collection).Database;
        var repository = new TemplateRepository(Substitute.For<ILogger<TemplateRepository>>(), TestMongoSettings.Create(), database);

        var result = await repository.GetTemplatesAsync(new GetTemplatesRequest
        {
            TemplateFilter = "workflow",
            CurrentPage = 3,
            PageSize = 4
        });

        Assert.That(result.Items, Is.EqualTo(page));
        Assert.That(result.ItemsCount, Is.EqualTo(17));
        Assert.That(capture.Skip, Is.EqualTo(8));
        Assert.That(capture.Limit, Is.EqualTo(4));
        Assert.That(capture.RenderFilter(capture.CountFilter), Is.EqualTo(capture.RenderFilter(capture.QueryFilter)));
        Assert.That(capture.RenderFilter(capture.QueryFilter).ToJson(), Does.Contain("workflow"));
        Assert.That(capture.RenderSort()[nameof(SessionTemplate.Name)].AsInt32, Is.EqualTo(-1));
    }

    [Test(Description = "Persists the proposed trigger list for the requested template ID.")]
    public async Task TemplateRepository_ReplaceTriggers_PersistsTheTriggerForTheRequestedTemplate()
    {
        var collection = new MongoCollectionHarness<SessionTemplate>();
        collection.CaptureUpdate();
        var database = new MongoDatabaseHarness().AddCollection(collection.Collection).Database;
        var repository = new TemplateRepository(Substitute.For<ILogger<TemplateRepository>>(), TestMongoSettings.Create(), database);
        var template = new SessionTemplate { Id = "507f1f77bcf86cd799439011" };
        var trigger = new CronSessionTrigger { Name = "nightly", CronExpression = "0 0 0 * * ?" };

        Assert.That(await repository.TryReplaceTriggersAsync(template, [trigger]), Is.True);

        var filter = collection.RenderCapturedFilter();
        var update = collection.RenderCapturedUpdate();
        Assert.That(filter["_id"], Is.EqualTo(new BsonObjectId(ObjectId.Parse(template.Id))));
        Assert.That(update["$set"]["Triggers"].AsBsonArray.Single()["Name"].AsString, Is.EqualTo(trigger.Name));
    }

    [Test(Description = "Applies the handler name filter to the result page and its total count.")]
    public async Task TemplateHandlerRepository_GetHandlers_UsesNameFilterAndPageTotal()
    {
        var page = new[]
        {
            new DockerTemplateHandler { Name = "api handler", DockerComposeFileName = "api.yml" }
        };
        var collection = Substitute.For<IMongoCollection<TemplateHandler>>();
        var capture = new PagedQueryHarness<TemplateHandler>();
        capture.ReturnPage(collection, 6, page);
        var database = new MongoDatabaseHarness().AddCollection(collection).Database;
        var repository = new TemplateHandlerRepository(Substitute.For<ILogger<TemplateHandlerRepository>>(), TestMongoSettings.Create(), database);

        var result = await repository.GetHandlersAsync(new GetHandlersRequest { HandlerFilter = "api", CurrentPage = 2, PageSize = 3 });

        Assert.That(result.Items, Is.EqualTo(page));
        Assert.That(result.ItemsCount, Is.EqualTo(6));
        Assert.That(capture.Skip, Is.EqualTo(3));
        Assert.That(capture.Limit, Is.EqualTo(3));
        Assert.That(capture.RenderFilter(capture.QueryFilter).ToJson(), Does.Contain("api"));
        Assert.That(capture.RenderSort()[nameof(TemplateHandler.Name)].AsInt32, Is.EqualTo(-1));
    }

    [Test(Description = "Rejects a handler whose name already exists before inserting a document.")]
    public void TemplateHandlerRepository_AddHandler_RejectsDuplicateName()
    {
        var existing = new DockerTemplateHandler { Name = "api handler", DockerComposeFileName = "api.yml" };
        var handlers = new MongoCollectionHarness<TemplateHandler>();
        handlers.ReturnFind(existing);
        var database = new MongoDatabaseHarness().AddCollection(handlers.Collection).Database;
        var repository = new TemplateHandlerRepository(Substitute.For<ILogger<TemplateHandlerRepository>>(), TestMongoSettings.Create(), database);

        Assert.ThrowsAsync<System.InvalidOperationException>(() => repository.AddHandlerAsync(
            new DockerTemplateHandler { Name = "api handler", DockerComposeFileName = "new.yml" }, CancellationToken.None));
        _ = handlers.Collection.DidNotReceive().InsertOneAsync(
            Arg.Any<TemplateHandler>(), Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
    }
}
