using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace QueryLab;

/// <summary>A typical generic repository: the query runs here, but the interesting caller is outside.</summary>
public class Repository<T> where T : class
{
    private readonly LabContext _db;

    public Repository(LabContext db) => _db = db;

    public async Task<List<T>> ListAsync(Expression<Func<T, bool>> predicate)
    {
        return await _db.Set<T>().Where(predicate).ToListAsync(); // @line:repository-inner
    }
}
