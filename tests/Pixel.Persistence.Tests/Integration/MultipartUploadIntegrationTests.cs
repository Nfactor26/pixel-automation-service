using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using Pixel.Persistence.Services.Api.Controllers;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Integration;

[TestFixture]
[Category("Integration")]
public class MultipartUploadIntegrationTests
{
    [Test(Description = "Posts multipart JSON metadata and image bytes over loopback HTTP and verifies both reach the repository.")]
    public async Task ControlImageUploadBindsNamedJsonMetadataAndFile()
    {
        if (Environment.GetEnvironmentVariable("PIXEL_TEST_HTTP") != "1")
            Assert.Ignore("Set PIXEL_TEST_HTTP=1 to run the loopback HTTP binding test.");

        var controls = Substitute.For<IControlRepository>();
        await using var app = BuildControlApi(controls);
        await app.StartAsync();

        var metadata = new ControlImageMetaData
        {
            ApplicationId = "app",
            ControlId = "login",
            Version = "1.0",
            FileName = "image.png"
        };
        byte[] image = [1, 2, 3];
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(metadata), Encoding.UTF8), nameof(ControlImageMetaData));
        var file = new ByteArrayContent(image);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", metadata.FileName);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = await http.PostAsync("/api/control/image", form);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        await controls.Received(1).AddOrUpdateControlImage(Arg.Is<ControlImageMetaData>(value =>
            value.ApplicationId == "app" && value.ControlId == "login" && value.Version == "1.0"
            && value.FileName == "image.png"), Arg.Is<byte[]>(value => value.SequenceEqual(image)));
    }

    internal static WebApplication BuildControlApi(IControlRepository controls)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(ControlController).Assembly);
        builder.Services.AddSingleton(controls);
        builder.Services.AddSingleton(Substitute.For<IApplicationRepository>());
        var app = builder.Build();
        app.MapControllers();
        return app;
    }
}

public partial class MongoRepositoryIntegrationTests
{
    [Test(Description = "Uploads a preview and persists its reference through a Designer-shaped PUT for the second saved control version.")]
    public async Task DesignerPreviewUploadAndPutRoundTripTheSelectedControlVersion()
    {
        if (Environment.GetEnvironmentVariable("PIXEL_TEST_HTTP") != "1")
            Assert.Ignore("Set PIXEL_TEST_HTTP=1 to run the loopback HTTP integration test.");

        var controls = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var applicationId = Guid.NewGuid().ToString("N");
        const string controlId = "search";
        const string selectedVersion = "2.0.0.0";
        const string preview = "new-preview.png";
        const string locatorType = "Pixel.Automation.Web.Playwright.Components.WebControlIdentity, Pixel.Automation.Web.Playwright.Components";

        BsonDocument MakeDescription(string version, string name, string group, string image, string identifier) => new()
        {
            { "ApplicationId", applicationId }, { "ControlId", controlId },
            { "Version", version }, { "ControlName", name }, { "GroupName", group }, { "ControlImage", image },
            { "ControlDetails", new BsonDocument { { "$type", locatorType }, { "ApplicationId", applicationId }, { "Identifier", identifier } } },
            { "IsDeleted", false }
        };

        await controls.AddControl(MakeDescription("1.0", "Sibling", "Other", "sibling.png", "#sibling"));
        await controls.AddControl(MakeDescription(selectedVersion, "Selected", "Original", "old-preview.png", "#old"));
        var collection = database.GetCollection<BsonDocument>(settings.ControlsCollectionName);
        var siblingFilter = Builders<BsonDocument>.Filter.Eq("ApplicationId", applicationId) &
                            Builders<BsonDocument>.Filter.Eq("Version", "1.0");
        var siblingBefore = await collection.Find(siblingFilter).SingleAsync();

        await using var app = MultipartUploadIntegrationTests.BuildControlApi(controls);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var metadata = new ControlImageMetaData { ApplicationId = applicationId, ControlId = controlId, Version = selectedVersion, FileName = preview };
        byte[] image = [1, 4, 9];
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(metadata), Encoding.UTF8), nameof(ControlImageMetaData));
        using var file = new ByteArrayContent(image);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", preview);
        using var upload = await http.PostAsync("/api/control/image", form);
        Assert.That(upload.StatusCode, Is.EqualTo(HttpStatusCode.OK), await upload.Content.ReadAsStringAsync());

        var description = MakeDescription(selectedVersion, "Renamed", "Search", preview, "#updated");
        using var body = new StringContent(description.ToJson(), Encoding.UTF8, "application/json");
        using var updated = await http.PutAsync("/api/control", body);
        Assert.That(updated.StatusCode, Is.EqualTo(HttpStatusCode.OK), await updated.Content.ReadAsStringAsync());

        using var readback = await http.GetAsync($"/api/control/{applicationId}");
        Assert.That(readback.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var savedControls = JsonDocument.Parse(await readback.Content.ReadAsStringAsync());
        var saved = savedControls.RootElement.EnumerateArray().Single(item => item.GetProperty("Version").GetString() == selectedVersion);
        Assert.That(saved.GetProperty("ControlImage").GetString(), Is.EqualTo(preview));
        Assert.That(saved.GetProperty("ControlName").GetString(), Is.EqualTo("Renamed"));
        Assert.That(saved.GetProperty("GroupName").GetString(), Is.EqualTo("Search"));
        Assert.That(saved.GetProperty("ControlDetails").GetProperty("Identifier").GetString(), Is.EqualTo("#updated"));
        Assert.That(saved.GetProperty("Revision").GetInt32(), Is.EqualTo(2));
        Assert.That(await collection.Find(siblingFilter).SingleAsync(), Is.EqualTo(siblingBefore));
        var previews = await controls.GetAllControlImagesForApplication(applicationId, DateTime.UnixEpoch);
        var savedImage = previews.Single();
        Assert.That(savedImage.Version, Is.EqualTo(selectedVersion));
        Assert.That(savedImage.FileName, Is.EqualTo(preview));
        Assert.That(savedImage.Bytes, Is.EqualTo(image));

        description.Remove("Version");
        using var invalidBody = new StringContent(description.ToJson(), Encoding.UTF8, "application/json");
        using var invalid = await http.PutAsync("/api/control", invalidBody);
        Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await invalid.Content.ReadAsStringAsync(), Does.Contain("Version"));
    }
}
