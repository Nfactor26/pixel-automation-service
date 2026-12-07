using Dawn;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Core.Response;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository
{
    public class TemplateRepository : ITemplateRepository
    {
        private readonly ILogger<TemplateRepository> logger;
        private readonly IMongoCollection<SessionTemplate> templates;

        /// <summary>
        /// constructor
        /// </summary>
        /// <param name="dbSettings"></param>
        public TemplateRepository(ILogger<TemplateRepository> logger, IMongoDbSettings dbSettings, IMongoDatabase database)
        {
            this.logger = Guard.Argument(logger, nameof(logger)).NotNull().Value;
            templates = database.GetCollection<SessionTemplate>(dbSettings.TemplatesCollectionName);
        }

        /// <inheritdoc/>
        public async Task<SessionTemplate> GetTemplateByIdAsync(string id)
        {
            Guard.Argument(id).NotNull().NotEmpty();
            var result = await templates.FindAsync<SessionTemplate>(s => s.Id.Equals(id));
            return await result.FirstOrDefaultAsync();
        }

        /// <inheritdoc/>
        public async Task<SessionTemplate> GetTemplateByNameAsync(string name)
        {
            Guard.Argument(name).NotNull().NotEmpty();
            var result = await templates.FindAsync<SessionTemplate>(s => s.Name.Equals(name));
            return await result.FirstOrDefaultAsync();
        }

        /// <inheritdoc/>
        public async Task<PagedList<SessionTemplate>> GetTemplatesAsync(GetTemplatesRequest queryParameter)
        {
            Guard.Argument(queryParameter).NotNull();

            var filterBuilder = Builders<SessionTemplate>.Filter;
            var filter = filterBuilder.Empty;
            if (!string.IsNullOrEmpty(queryParameter.TemplateFilter))
            {
                filter = filterBuilder.And(filter, filterBuilder.Regex(t => t.Name, new MongoDB.Bson.BsonRegularExpression(queryParameter.TemplateFilter)));
                filter = filterBuilder.Or(filter, filterBuilder.Regex(t => t.ProjectName, new MongoDB.Bson.BsonRegularExpression(queryParameter.TemplateFilter)));
            }           
            var sort = Builders<SessionTemplate>.Sort.Descending(nameof(SessionTemplate.Name));
            return await MongoPagedList.GetPageAsync(
                templates, filter, sort, queryParameter.Skip, queryParameter.Take,
                queryParameter.CurrentPage, queryParameter.PageSize);
        }

        /// <inheritdoc/>
        public async Task<IEnumerable<SessionTemplate>> GetAllTemplatesAsync(CancellationToken cancellationToken = default)
        {
            return await templates.Find(t => true).ToListAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public async Task CreateTemplateAsync(SessionTemplate template)
        {
            Guard.Argument(template).NotNull();
            await templates.InsertOneAsync(template);
        }

        /// <inheritdoc/>
        public async Task UpdateTemplateAsync(SessionTemplate template)
        {
            Guard.Argument(template).NotNull();

            var filter = Builders<SessionTemplate>.Filter.Eq(t => t.Id, template.Id);

            var updateDefinition = Builders<SessionTemplate>.Update           
            .Set(t => t.Name, template.Name)
            .Set(t => t.Selector, template.Selector)
            .Set(t => t.TargetVersion, template.TargetVersion)
            .Set(t => t.InitFunction, template.InitFunction);            

            await templates.FindOneAndUpdateAsync<SessionTemplate>(filter, updateDefinition);
        }

        /// <inheritdoc/>
        public async Task<bool> TryDeleteTemplateAsync(string id)
        {
            Guard.Argument(id).NotNull().NotEmpty();
            var result = await templates.DeleteOneAsync(s => s.Id.Equals(id));
            return result.DeletedCount == 1;
        }

        /// <inheritdoc/>
        public async Task<bool> TryReplaceTriggersAsync(SessionTemplate template, IReadOnlyList<SessionTrigger> triggers)
        {
            var filters = Builders<SessionTemplate>.Filter;
            var revision = filters.Eq(x => x.Revision, template.Revision);
            // Legacy documents without a revision deserialize with Document's initial revision.
            if (template.Revision == 1)
            {
                revision |= filters.Exists(x => x.Revision, false);
            }
            var filter = filters.Eq(x => x.Id, template.Id) & revision;
            var update = Builders<SessionTemplate>.Update
                .Set(x => x.Triggers, triggers.ToList())
                .Set(x => x.Revision, template.Revision + 1);
            var result = await templates.UpdateOneAsync(filter, update);
            return result.MatchedCount == 1;
        }

    }
}
