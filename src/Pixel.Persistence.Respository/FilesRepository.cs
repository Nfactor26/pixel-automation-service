using Dawn;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository;

public class ProjectFilesRepository : FilesRepository , IProjectFilesRepository
{
    public ProjectFilesRepository(ILogger<FilesRepository> logger, IMongoDbSettings dbSettings, IMongoDatabase database)
        :base(logger, dbSettings, database)
    {             
    }

    /// <inheritdoc/>
    protected override string GetBucketName(IMongoDbSettings settings) => settings.ProjectFilesBucketName;

    protected override (string, string) GetIdAndVersionFieldNames()
    {
        return ("projectId", "projectVersion");
    }

}

public class PrefabFilesRepository : FilesRepository, IPrefabFilesRepository
{
    public PrefabFilesRepository(ILogger<FilesRepository> logger, IMongoDbSettings dbSettings, IMongoDatabase database)
        : base(logger, dbSettings, database)
    {

    }

    /// <inheritdoc/>
    protected override string GetBucketName(IMongoDbSettings settings) => settings.PrefabFilesBucketName;

    protected override (string, string) GetIdAndVersionFieldNames()
    {
        return ("prefabId", "prefabVersion");
    }

}

public abstract class FilesRepository : IFilesRepository
{
    protected readonly ILogger logger;
    protected readonly IGridFSBucket bucket;
    private readonly IMongoCollection<BsonDocument> fileRecords;
    private readonly IMongoCollection<BsonDocument> fileChunks;
    private readonly Lazy<Task<string>> cloneFileIndex;
    protected readonly string IdField;
    protected readonly string versionField;
    protected readonly string filePathField;
    protected readonly string tagField;

    /// <summary>
    /// constructor
    /// </summary>
    /// <param name="logger"></param>
    /// <param name="dbSettings"></param>
    public FilesRepository(ILogger<FilesRepository> logger, IMongoDbSettings dbSettings, IMongoDatabase database)
    {
        Guard.Argument(dbSettings).NotNull();
        this.logger = Guard.Argument(logger, nameof(logger)).NotNull().Value;
        (this.IdField, this.versionField) = GetIdAndVersionFieldNames();
        this.filePathField = "filePath";
        this.tagField = "tag";
        string bucketName = GetBucketName(dbSettings);
        this.bucket = new GridFSBucket(database, new GridFSBucketOptions { BucketName = bucketName });
        fileRecords = database.GetCollection<BsonDocument>(bucketName + ".files");
        fileChunks = database.GetCollection<BsonDocument>(bucketName + ".chunks");
        cloneFileIndex = new Lazy<Task<string>>(() =>
        {
            var keys = Builders<BsonDocument>.IndexKeys.Ascending("metadata._cloneOperationId").Ascending("filename");
            var options = new CreateIndexOptions<BsonDocument>
            {
                Name = "clone_file_identity",
                Unique = true,
                PartialFilterExpression = Builders<BsonDocument>.Filter.Exists("metadata._cloneOperationId")
            };
            return fileRecords.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(keys, options));
        });
    }

    protected abstract (string, string) GetIdAndVersionFieldNames();

    /// <summary>Resolves the configured GridFS bucket used for both staged and visible files.</summary>
    /// <param name="settings">The configured persistence database settings.</param>
    /// <returns>The bucket name for the project or prefab file store.</returns>
    protected abstract string GetBucketName(IMongoDbSettings settings);

    /// <inheritdoc/>   
    public async Task<ProjectDataFile> GetFileAsync(string projectId, string projectVersion, string fileName)
    {
        var projectIdFilter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId);
        var projectVersionFilter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion);
        var fileNameFilter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Filename, fileName);
        var filter = Builders<GridFSFileInfo>.Filter.And(projectIdFilter, projectVersionFilter, fileNameFilter);

        var sort = Builders<GridFSFileInfo>.Sort.Descending(x => x.UploadDateTime);
        var options = new GridFSFindOptions
        {
            Limit = 1,
            Sort = sort
        };

        using (var cursor = await bucket.FindAsync(filter, options))
        {
            var fileInfo = (await cursor.ToListAsync()).FirstOrDefault();
            if(fileInfo != null)
            {
                var fileData = await bucket.DownloadAsBytesAsync(fileInfo.Id);
                return new ProjectDataFile()
                {
                    ProjectId = projectId,
                    ProjectVersion = projectVersion,
                    FileName = fileInfo.Filename,
                    FilePath = fileInfo.Metadata[this.filePathField].AsString,
                    Bytes = fileData
                };
            }          
        }
        return null;
    }

    /// <inheritdoc/>   
    public async IAsyncEnumerable<ProjectDataFile> GetFilesAsync(string projectId, string projectVersion, string[] tags)
    {
        Guard.Argument(projectId, nameof(projectId)).NotNull().NotEmpty();
        Guard.Argument(projectVersion, nameof(projectVersion)).NotNull().NotEmpty();
        Guard.Argument(tags, nameof(tags)).NotNull();

        var filter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion);
                     
        if(tags.Any())
        {
            filter = filter &  Builders<GridFSFileInfo>.Filter.In(x => x.Metadata[this.tagField], tags.Select(s => BsonValue.Create(s)));
        }        

        var sort = Builders<GridFSFileInfo>.Sort.Descending(x => x.UploadDateTime);
        var options = new GridFSFindOptions
        {
            Sort = sort
        };

        using (var cursor = await bucket.FindAsync(filter, options))
        {
            foreach (var file in (await cursor.ToListAsync()))
            {
                var fileData = await bucket.DownloadAsBytesAsync(file.Id);
                yield return new ProjectDataFile()
                {
                    ProjectId = projectId,
                    ProjectVersion = projectVersion,
                    FileName = file.Filename,
                    FilePath = file.Metadata[this.filePathField].AsString,
                    Tag = file.Metadata[this.tagField].AsString,
                    Bytes = fileData
                };
            }
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<ProjectDataFile> GetCloneFilesAsync(string projectId, string projectVersion)
    {
        var filter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion);
        using var cursor = await bucket.FindAsync(filter, new GridFSFindOptions
        {
            Sort = Builders<GridFSFileInfo>.Sort.Descending(x => x.UploadDateTime)
        });
        var files = await cursor.ToListAsync();

        // The old clone loop processed newest first and replaced by filename, leaving the oldest revision.
        var selected = files.GroupBy(file => file.Filename, StringComparer.Ordinal).Select(group => group.Last());
        foreach (var file in selected)
        {
            yield return new ProjectDataFile
            {
                ProjectId = projectId,
                ProjectVersion = projectVersion,
                FileName = file.Filename,
                FilePath = file.Metadata[this.filePathField].AsString,
                Tag = file.Metadata[this.tagField].AsString,
                Bytes = await bucket.DownloadAsBytesAsync(file.Id)
            };
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<FileCloneMetadata>> GetFileMetadataAsync(string projectId, string projectVersion)
    {
        var filter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion);
        using var cursor = await bucket.FindAsync(filter, new GridFSFindOptions
        {
            Sort = Builders<GridFSFileInfo>.Sort.Descending(x => x.UploadDateTime)
        });
        var files = await cursor.ToListAsync();
        return files.Select(file => new FileCloneMetadata(file.Filename,
                file.Metadata.TryGetValue(this.filePathField, out var path) && path.IsString ? path.AsString : string.Empty,
                file.Metadata.TryGetValue(this.tagField, out var tag) && tag.IsString ? tag.AsString : string.Empty))
            .ToList();
    }

    /// <inheritdoc/>
    public async Task<bool> HasFilesAsync(string projectId, string projectVersion)
    {
        var filter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion);
        using var cursor = await bucket.FindAsync(filter, new GridFSFindOptions { Limit = 1 });
        return (await cursor.FirstOrDefaultAsync()) != null;
    }

    /// <inheritdoc/>   
    public async IAsyncEnumerable<ProjectDataFile> GetFilesOfTypeAsync(string projectId, string projectVersion, string fileExtension)
    {
        Guard.Argument(projectId, nameof(projectId)).NotNull().NotEmpty();
        Guard.Argument(projectVersion, nameof(projectVersion)).NotNull().NotEmpty();
        Guard.Argument(fileExtension, nameof(fileExtension)).NotNull().NotEmpty();

        var filter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion) &
                     Builders<GridFSFileInfo>.Filter.Regex(x => x.Filename, $"({fileExtension})$");     

        var sort = Builders<GridFSFileInfo>.Sort.Descending(x => x.UploadDateTime);
        var options = new GridFSFindOptions
        {
            Sort = sort
        };

        using (var cursor = await bucket.FindAsync(filter, options))
        {
            foreach (var file in (await cursor.ToListAsync()))
            {
                var fileData = await bucket.DownloadAsBytesAsync(file.Id);
                yield return new ProjectDataFile()
                {
                    ProjectId = projectId,
                    ProjectVersion = projectVersion,
                    FileName = file.Filename,
                    FilePath = file.Metadata[this.filePathField].AsString,
                    Tag = file.Metadata[this.tagField].AsString,
                    Bytes = fileData
                };
            }
        }
    }

    /// <inheritdoc/>   
    public async Task AddOrUpdateFileAsync(string projectId, string projectVersion, ProjectDataFile dataFile)
    {
        var filter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Filename, dataFile.FileName);

        var file = (await bucket.FindAsync(filter)).FirstOrDefault();
        if(file != null)
        {
            await bucket.DeleteAsync(file.Id);
            logger.LogInformation("Deleted existing version of file {0} from project {1}", dataFile.FileName, dataFile.ProjectId);
        }

        dataFile.ProjectId = projectId;
        dataFile.ProjectVersion = projectVersion;
        await bucket.UploadFromBytesAsync(dataFile.FileName, dataFile.Bytes, new GridFSUploadOptions()
        {
            Metadata = new BsonDocument()
                        {
                            {this.IdField , dataFile.ProjectId},
                            {this.versionField, dataFile.ProjectVersion},
                            {this.filePathField, dataFile.FilePath },
                            {this.tagField, dataFile.Tag }
                        }
        });
        logger.LogInformation("File {0} was added to project {1}", dataFile.FileName, dataFile.ProjectId);
    }

    /// <inheritdoc/>
    public Task StageCloneFileAsync(string projectId, string projectVersion, ProjectDataFile dataFile, string cloneOperationId, string ownerToken)
    {
        // Staged files lack the normal owner and version fields, so ordinary downloads cannot see them.
        return bucket.UploadFromBytesAsync(dataFile.FileName, dataFile.Bytes, new GridFSUploadOptions
        {
            Metadata = new BsonDocument
            {
                { "_pendingCloneOperationId", cloneOperationId },
                { "_pendingCloneOwnerToken", ownerToken },
                { "targetOwnerId", projectId },
                { "targetVersion", projectVersion },
                { filePathField, dataFile.FilePath },
                { tagField, dataFile.Tag }
            }
        });
    }

    /// <inheritdoc/>
    public async Task PromoteCloneFileAsync(string projectId, string projectVersion, string fileName, string cloneOperationId, string ownerToken)
    {
        await cloneFileIndex.Value;
        var filters = Builders<GridFSFileInfo>.Filter;
        var stagedFilter = filters.Eq(x => x.Metadata["_pendingCloneOperationId"], cloneOperationId)
            & filters.Eq(x => x.Metadata["_pendingCloneOwnerToken"], ownerToken)
            & filters.Eq(x => x.Metadata["targetOwnerId"], projectId)
            & filters.Eq(x => x.Metadata["targetVersion"], projectVersion)
            & filters.Eq(x => x.Filename, fileName);
        var staged = await FindOnlyCloneFileAsync(stagedFilter)
            ?? throw new InvalidOperationException($"Staged file '{fileName}' was not found for clone {cloneOperationId}.");

        var destinationFilter = filters.Eq(x => x.Metadata[IdField], projectId)
            & filters.Eq(x => x.Metadata[versionField], projectVersion)
            & filters.Eq(x => x.Filename, fileName);
        var destination = await FindOnlyCloneFileAsync(destinationFilter);
        var pendingRecord = Builders<BsonDocument>.Filter.Eq("_id", staged.Id)
            & Builders<BsonDocument>.Filter.Eq("metadata._pendingCloneOperationId", cloneOperationId);
        if (destination == null)
        {
            var metadata = new BsonDocument
            {
                { IdField, projectId },
                { versionField, projectVersion },
                { filePathField, staged.Metadata[filePathField] },
                { tagField, staged.Metadata[tagField] },
                { "_cloneOperationId", cloneOperationId }
            };
            try
            {
                // The unique index lets only one complete upload become visible for this clone and filename.
                var result = await fileRecords.UpdateOneAsync(pendingRecord, Builders<BsonDocument>.Update.Set("metadata", metadata));
                if (result.MatchedCount == 1)
                {
                    return;
                }
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                // Another attempt promoted the same filename. Verify the winner before accepting it.
            }
            destination = await FindOnlyCloneFileAsync(destinationFilter);
        }

        if (destination == null || destination.Metadata.GetValue("_cloneOperationId", BsonNull.Value) != cloneOperationId
            || destination.Metadata.GetValue(filePathField, BsonNull.Value) != staged.Metadata[filePathField]
            || destination.Metadata.GetValue(tagField, BsonNull.Value) != staged.Metadata[tagField])
        {
            throw new InvalidOperationException($"A different file already exists for {projectId}/{projectVersion}/{fileName}.");
        }

        var destinationBytes = await bucket.DownloadAsBytesAsync(destination.Id);
        var stagedBytes = await bucket.DownloadAsBytesAsync(staged.Id);
        if (!destinationBytes.SequenceEqual(stagedBytes))
        {
            throw new InvalidOperationException($"The existing clone file has different content for {projectId}/{projectVersion}/{fileName}.");
        }

        await DeleteStagedFileAsync(pendingRecord);
    }

    /// <inheritdoc/>
    public async Task DeleteStagedCloneFilesAsync(string cloneOperationId)
    {
        var filter = Builders<BsonDocument>.Filter.Eq("metadata._pendingCloneOperationId", cloneOperationId);
        while (await DeleteStagedFileAsync(filter))
        {
        }
    }

    private async Task<GridFSFileInfo> FindOnlyCloneFileAsync(FilterDefinition<GridFSFileInfo> filter)
    {
        using var cursor = await bucket.FindAsync(filter, new GridFSFindOptions { Limit = 2 });
        var files = await cursor.ToListAsync();
        if (files.Count > 1)
        {
            throw new InvalidOperationException("Multiple GridFS files match the same clone file identity.");
        }
        return files.FirstOrDefault();
    }

    private async Task<bool> DeleteStagedFileAsync(FilterDefinition<BsonDocument> filter)
    {
        // Only remove chunks after atomically removing a file record that was still staged.
        var deleted = await fileRecords.FindOneAndDeleteAsync(filter);
        if (deleted == null)
        {
            return false;
        }
        await fileChunks.DeleteManyAsync(Builders<BsonDocument>.Filter.Eq("files_id", deleted["_id"]));
        return true;
    }

    /// <inheritdoc/>   
    public async Task DeleteFileAsync(string projectId, string projectVersion, string fileName)
    {      
        var filter = Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.IdField], projectId) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Metadata[this.versionField], projectVersion) &
                     Builders<GridFSFileInfo>.Filter.Eq(x => x.Filename, fileName);

        using (var cursor = await bucket.FindAsync(filter, new GridFSFindOptions()))
        {
            var files = await cursor.ToListAsync();
            foreach (var file in files)
            {
                await bucket.DeleteAsync(file.Id);
            }
        }
    }
}
