using Dawn;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository.Extensions;
using Pixel.Persistence.Respository.Interfaces;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository;

public class ReferencesRepository : IReferencesRepository
{
    private readonly ILogger logger;
    private readonly IMongoCollection<ProjectReferences> referencesCollection;
    
    /// <summary>
    /// constructor
    /// </summary>
    /// <param name="logger"></param>
    /// <param name="dbSettings"></param>
    public ReferencesRepository(ILogger<ReferencesRepository> logger, IMongoDbSettings dbSettings, IMongoDatabase database)
    {
        this.logger = Guard.Argument(logger, nameof(logger)).NotNull().Value;
        referencesCollection = database.GetCollection<ProjectReferences>(dbSettings.ProjectReferencesCollectionName);        
    }

    /// <inheritdoc/>  
    public async Task<ProjectReferences> GetProjectReferences(string projectId, string projectVersion, CancellationToken cancellationToken = default)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion);
        return await this.referencesCollection.Find(filter).FirstOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc/>  
    public async Task AddProjectReferences(string projectId, string projectVersion, ProjectReferences projectReferences, CancellationToken cancellationToken = default)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion);
        if (await this.referencesCollection.Find(filter).AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException($"PrefabReferences for project : {projectId} and version : {projectVersion} alredy exists");
        }
        projectReferences.ProjectId = projectId;
        projectReferences.ProjectVersion = projectVersion;      
        await this.referencesCollection.InsertOneAsync(projectReferences, cancellationToken: cancellationToken);
        logger.LogInformation("ProjectReferences was added to version : '{0}' of project : '{1}'", projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task<bool> IsControlInUse(string controlId)
    {
        var filter = Builders<ProjectReferences>.Filter.ElemMatch(x => x.ControlReferences,
               Builders<ControlReference>.Filter.Eq(x => x.ControlId, controlId));
        long count = await this.referencesCollection.CountDocumentsAsync(filter);
        return count > 0;
    }

    /// <inheritdoc/>  
    public async Task<bool> HasControlReference(string projectId, string projectVersion, ControlReference controlReference, CancellationToken cancellationToken = default)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
                      & Builders<ProjectReferences>.Filter.ElemMatch(x => x.ControlReferences, Builders<ControlReference>.Filter.Eq(x => x.ControlId, controlReference.ControlId));
        var controlReferences = await this.referencesCollection.Find(filter)
            .Project(u => u.ControlReferences)
            .FirstOrDefaultAsync(cancellationToken);
        return controlReferences?.Contains(controlReference) ?? false;
    }

    /// <inheritdoc/>  
    public async Task AddControlReference(string projectId, string projectVersion, ControlReference controlReference)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion);
        var push = Builders<ProjectReferences>.Update.Push(t => t.ControlReferences, controlReference);
        await this.referencesCollection.UpdateOneAsync(filter, push);
        logger.LogInformation("Control reference {@0} was added to version : '{1}' of  project : {2}", controlReference, projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task UpdateControlReference(string projectId, string projectVersion, ControlReference controlReference)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
                      & Builders<ProjectReferences>.Filter.ElemMatch(x => x.ControlReferences, Builders<ControlReference>.Filter.Eq(x => x.ControlId, controlReference.ControlId));
        var update = Builders<ProjectReferences>.Update.Set(x => x.ControlReferences.FirstMatchingElement().Version, controlReference.Version);
        await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Control reference {@0} was updated for version : '{1}' of  project : {2}", controlReference, projectVersion, projectId);

    }

    /// <inheritdoc/>  
    public async Task<bool> IsPrefabInUse(string prefabId)
    {
        var filter = Builders<ProjectReferences>.Filter.ElemMatch(x => x.PrefabReferences,
               Builders<PrefabReference>.Filter.Eq(x => x.PrefabId, prefabId));
        long count = await this.referencesCollection.CountDocumentsAsync(filter);
        return count > 0;
    }

    /// <inheritdoc/>  
    public async Task<bool> HasPrefabReference(string projectId, string projectVersion, PrefabReference prefabReference, CancellationToken cancellationToken = default)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
                      & Builders<ProjectReferences>.Filter.ElemMatch(x => x.PrefabReferences, Builders<PrefabReference>.Filter.Eq(x => x.PrefabId, prefabReference.PrefabId));
        var prefabReferences = await this.referencesCollection.Find(filter)
            .Project(u => u.PrefabReferences)
            .FirstOrDefaultAsync(cancellationToken);
        return prefabReferences?.Contains(prefabReference) ?? false;
    }

    /// <inheritdoc/>  
    public async Task AddPrefabReference(string projectId, string projectVersion, PrefabReference prefabReference)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion);
        var push = Builders<ProjectReferences>.Update.Push(t => t.PrefabReferences, prefabReference);
        await this.referencesCollection.UpdateOneAsync(filter, push);
        logger.LogInformation("Prefab reference {@0} was added to version : '{1}' of  project : {2}", prefabReference, projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task UpdatePrefabReference(string projectId, string projectVersion, PrefabReference prefabReference)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
                       & Builders<ProjectReferences>.Filter.ElemMatch(x => x.PrefabReferences, Builders<PrefabReference>.Filter.Eq(x => x.PrefabId, prefabReference.PrefabId));
        var update = Builders<ProjectReferences>.Update.Set(x => x.PrefabReferences.FirstMatchingElement().Version, prefabReference.Version);
        await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Prefab reference {@0} was updated for version : '{1}' of  project : {2}", prefabReference, projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task SetEditorReferences(string projectId, string projectVersion, EditorReferences editorReferences, CancellationToken cancellationToken = default)
    {
        var projectReferences = await this.GetProjectReferences(projectId, projectVersion, cancellationToken);
        await this.referencesCollection.UpdateField<ProjectReferences, string, EditorReferences>(projectReferences, x => x.EditorReferences, editorReferences, cancellationToken);
    }

    /// <inheritdoc/>  
    public async Task AddFixtureAsync(string projectId, string projectVersion, string fixtureId)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion);
        var update = Builders<ProjectReferences>.Update.Push(x => x.Fixtures, fixtureId);
        var updateResult = await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Fixture : '{0}' was added to version : '{1}' of  project : {2}", fixtureId, projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task DeleteFixtureAsync(string projectId, string projectVersion, string fixtureId)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion);
        var update = Builders<ProjectReferences>.Update.Pull(x => x.Fixtures, fixtureId);
        var updateResult = await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Fixture : '{0}' was removed from version : '{1}' of  project : {2}", fixtureId, projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task AddDataSourceGroupAsync(string projectId, string projectVersion, string groupName)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion);
        var update = Builders<ProjectReferences>.Update.Push(x => x.TestDataSources, new KeyCollectionPair<string>() { GroupName = groupName, Collection = new() });
        var updateResult = await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Data source group : '{0}' was added to version : '{1}' of  project : {2}", groupName, projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task RenameDataSourceGroupAsync(string projectId, string projectVersion, string currentKey, string newKey)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
              & Builders<ProjectReferences>.Filter.ElemMatch(x => x.TestDataSources, Builders<KeyCollectionPair<string>>.Filter.Eq(x => x.GroupName, currentKey));
        var update = Builders<ProjectReferences>.Update.Set(x => x.TestDataSources.FirstMatchingElement().GroupName, newKey);
        var updateResult = await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Data source group : '{0}' was renamed to : '{1}' for version : '{2}' of  project : {3}", currentKey, newKey, projectVersion, projectId);
    }

    /// <inheritdoc/>  
    public async Task AddDataSourceToGroupAsync(string projectId, string projectVersion, string groupName, string testDataSourceId)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
            & Builders<ProjectReferences>.Filter.ElemMatch(x => x.TestDataSources, Builders<KeyCollectionPair<string>>.Filter.Eq(x => x.GroupName, groupName));
        var update = Builders<ProjectReferences>.Update.Push(x => x.TestDataSources.FirstMatchingElement().Collection, testDataSourceId);
        var updateResult = await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Data source : '{0}' was added to group : '{1}' of version : '{2}' of  project : {3}", testDataSourceId, groupName, projectVersion, projectId);
    }

    /// <inheritdoc/> 
    public async Task MoveDataSourceToGroupAsync(string projectId, string projectVersion, string testDataSourceId, string currentGroup, string newGroup)
    {
        var groups = Builders<KeyCollectionPair<string>>.Filter;
        var sourceOrDestinationHasDataSource = groups.In(group => group.GroupName, new[] { currentGroup, newGroup })
            & groups.AnyEq(group => group.Collection, testDataSourceId);
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
            & Builders<ProjectReferences>.Filter.ElemMatch(x => x.TestDataSources, groups.Eq(group => group.GroupName, newGroup))
            & Builders<ProjectReferences>.Filter.ElemMatch(x => x.TestDataSources, sourceOrDestinationHasDataSource);

        var update = Builders<ProjectReferences>.Update.AddToSet("TestDataSources.$[destination].Collection", testDataSourceId);
        var arrayFilters = new List<ArrayFilterDefinition>
        {
            new BsonDocumentArrayFilterDefinition<BsonDocument>(new BsonDocument("destination.GroupName", newGroup))
        };
        if (currentGroup != newGroup)
        {
            update = update.Pull("TestDataSources.$[source].Collection", testDataSourceId);
            arrayFilters.Add(new BsonDocumentArrayFilterDefinition<BsonDocument>(new BsonDocument
            {
                { "source.GroupName", currentGroup },
                { "source.Collection", testDataSourceId }
            }));
        }

        var result = await referencesCollection.UpdateOneAsync(filter, update, new UpdateOptions { ArrayFilters = arrayFilters });
        if (result.MatchedCount == 0)
        {
            throw new InvalidOperationException($"Cannot move data source '{testDataSourceId}' from '{currentGroup}' to '{newGroup}' in project '{projectId}' version '{projectVersion}'.");
        }
    }

    /// <inheritdoc/>  
    public async Task DeleteDataSourceAsync(string projectId, string projectVersion, string testDataSourceId)
    {
        var filter = ProjectVersionFilter.For<ProjectReferences>(projectId, projectVersion, x => x.ProjectId, x => x.ProjectVersion)
            & Builders<ProjectReferences>.Filter.ElemMatch(x => x.TestDataSources, Builders<KeyCollectionPair<string>>.Filter.AnyStringIn(x => x.Collection, testDataSourceId));
        var update = Builders<ProjectReferences>.Update.Pull(x => x.TestDataSources.FirstMatchingElement().Collection, testDataSourceId);
        var updateResult = await this.referencesCollection.UpdateOneAsync(filter, update);
        logger.LogInformation("Data source : '{0}' was removed fro version : '{2}' of  project : {3}", testDataSourceId, projectVersion, projectId);
    }
}
