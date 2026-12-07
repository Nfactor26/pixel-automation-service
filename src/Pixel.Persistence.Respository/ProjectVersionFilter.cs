using MongoDB.Driver;
using Pixel.Persistence.Core.Models;
using System;
using System.Linq.Expressions;

namespace Pixel.Persistence.Respository;

internal static class ProjectVersionFilter
{
    public static FilterDefinition<TDocument> For<TDocument>(
        string projectId,
        string projectVersion,
        Expression<Func<TDocument, string>> projectIdField,
        Expression<Func<TDocument, string>> projectVersionField)
    {
        var filter = Builders<TDocument>.Filter;
        return filter.Eq(projectIdField, projectId) & filter.Eq(projectVersionField, projectVersion);
    }
}

internal static class ProjectDocumentUpdate
{
    public static UpdateDefinition<TDocument> SetLastUpdatedAndIncrementRevision<TDocument>(
        UpdateDefinition<TDocument> update)
        where TDocument : Document
    {
        return update.Set(document => document.LastUpdated, DateTime.UtcNow)
            .Inc(document => document.Revision, 1);
    }
}
