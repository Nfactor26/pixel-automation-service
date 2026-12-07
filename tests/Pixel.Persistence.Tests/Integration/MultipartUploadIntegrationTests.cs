using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(ControlController).Assembly);
        builder.Services.AddSingleton(controls);
        builder.Services.AddSingleton(Substitute.For<IApplicationRepository>());
        await using var app = builder.Build();
        app.MapControllers();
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
}
