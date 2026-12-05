using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using System;

namespace Pixel.Persistence.Services.Api.Extensions;

/// <summary>
/// Describes the JSON metadata form part used by the existing multipart upload endpoints.
/// </summary>
public sealed class MultipartJsonUploadOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var uploadContract = context.MethodInfo.Name switch
        {
            "AddImage" => (MetadataField: "ControlImageMetaData", FileField: "file"),
            "AddFile" => (MetadataField: "AddProjectFileRequest", FileField: "file"),
            "AddTraceImage" => (MetadataField: "TraceImageMetaData", FileField: "files"),
            _ => default
        };

        if (uploadContract == default || operation.RequestBody?.Content is null ||
            !operation.RequestBody.Content.TryGetValue("multipart/form-data", out var multipartContent) ||
            multipartContent.Schema?.Properties is not { } properties ||
            !properties.TryGetValue(uploadContract.FileField, out var fileSchema))
        {
            return;
        }

        // These actions accept metadata as JSON in a named form field. The normal form
        // schema flattens the metadata model, which does not match JsonModelBinder's input.
        properties.Clear();
        properties.Add(uploadContract.MetadataField, context.SchemaGenerator.GenerateSchema(typeof(string), context.SchemaRepository));
        properties.Add(uploadContract.FileField, fileSchema);

        multipartContent.Schema.Required.Clear();
        multipartContent.Schema.Required.Add(uploadContract.MetadataField);
        multipartContent.Schema.Required.Add(uploadContract.FileField);
    }
}
