using MongoDB.Driver;
using Pixel.Persistence.Core.Response;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository;

internal static class MongoPagedList
{
    public static async Task<PagedList<T>> GetPageAsync<T>(
        IMongoCollection<T> collection,
        FilterDefinition<T> filter,
        SortDefinition<T> sort,
        int skip,
        int take,
        int currentPage,
        int pageSize,
        ProjectionDefinition<T, T> projection = null)
    {
        var totalCount = await collection.CountDocumentsAsync(filter);
        IFindFluent<T, T> query = collection.Find(filter);
        if (projection != null)
        {
            query = query.Project(projection);
        }

        var items = await query.Sort(sort).Skip(skip).Limit(take).ToListAsync();
        return new PagedList<T>(items, (int)totalCount, currentPage, pageSize);
    }
}
