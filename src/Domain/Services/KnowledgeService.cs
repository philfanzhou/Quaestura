using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;

namespace Quaestura.Domain.Services;

public interface IKnowledgeService
{
    Task<(List<Knowledge> items, int totalPages, int totalCount)> GetAllAsync(int page, int size);
    Task<List<Knowledge>> GetChildrenAsync(string? parentId);
    Task<(bool success, bool isDuplicate)> AddAsync(Knowledge knowledge, string userId);
    Task<(bool success, bool isReferenced, bool wouldCreateCycle, bool isDuplicate)> UpdateAsync(Knowledge knowledge, string userId);
    Task<(bool success, bool isReferenced)> DeleteAsync(string id);
    Task<List<Knowledge>> GetLikeAsync(string name);
    Task<Knowledge?> GetAsync(string id);
    Task<(List<Knowledge> items, int totalPages, int totalCount)> GetByGradeAndSubjectAsync(int grade, int subject, int page, int size);
}

public class KnowledgeService : IKnowledgeService
{
    private readonly QuaesturaDbContext _dbContext;

    public KnowledgeService(QuaesturaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<(List<Knowledge> items, int totalPages, int totalCount)> GetAllAsync(int page, int size) =>
        await ReadPageAsync(_dbContext.Knowledges, page, size);

    public async Task<List<Knowledge>> GetChildrenAsync(string? parentId)
    {
        Guid? pid = string.IsNullOrEmpty(parentId) ? (Guid?)null : Guid.Parse(parentId);

        var query = _dbContext.Knowledges.AsQueryable();
        if (pid.HasValue)
        {
            query = query.Where(k => k.ParentId == pid.Value);
        }
        else
        {
            query = query.Where(k => k.ParentId == null);
        }

        return await query.OrderBy(k => k.Name).ToListAsync();
    }

    public async Task<(bool success, bool isDuplicate)> AddAsync(Knowledge knowledge, string userId)
    {
        if (await _dbContext.Knowledges.AnyAsync(k => k.Name == knowledge.Name))
        {
            return (false, true);
        }

        knowledge.CreatedBy = userId;
        knowledge.CreatedAt = DateTimeOffset.UtcNow;
        await _dbContext.Knowledges.AddAsync(knowledge);
        await _dbContext.SaveChangesAsync();
        return (true, false);
    }

    public async Task<(bool success, bool isReferenced, bool wouldCreateCycle, bool isDuplicate)> UpdateAsync(Knowledge knowledge, string userId)
    {
        await using var transaction = _dbContext.Database.IsNpgsql() && _dbContext.Database.CurrentTransaction == null
            ? await _dbContext.Database.BeginTransactionAsync() : null;
        if (_dbContext.Database.IsNpgsql())
        {
            // Lock before reading the hierarchy. Moves in separate branches can form a cycle
            // together even when the edited rows and their proposed parents are all distinct.
            await _dbContext.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(hashtext('quaestura'), hashtext('knowledge.parent_id'))");
        }

        // Keep the proposed values when the caller edited a tracked point in place.
        var entry = _dbContext.Entry(knowledge);
        if (entry.State != EntityState.Detached) knowledge = (Knowledge)entry.CurrentValues.ToObject();
        var existing = await KnowledgeReferences.FindForUpdateAsync(_dbContext, knowledge.Id);
        if (existing == null) return (false, false, false, false);

        if (existing.IsReferenced) return (false, true, false, false);
        if (knowledge.ParentId is Guid parentId && existing.ParentId != parentId
            && await WouldCreateCycleAsync(existing.Id, parentId))
            return (false, false, true, false);
        // The same (subject, grade, name) as another point; the unique index is the backstop.
        if (await _dbContext.Knowledges.AnyAsync(k => k.Id != existing.Id
            && k.Subject == knowledge.Subject && k.Grade == knowledge.Grade && k.Name == knowledge.Name))
            return (false, false, false, true);

        existing.Name = knowledge.Name;
        existing.ParentId = knowledge.ParentId;
        existing.Description = knowledge.Description;
        existing.Subject = knowledge.Subject;
        existing.Grade = knowledge.Grade;
        existing.UpdatedBy = userId;
        existing.UpdatedAt = DateTimeOffset.UtcNow;

        await _dbContext.SaveChangesAsync();
        if (transaction != null) await transaction.CommitAsync();
        return (true, false, false, false);
    }

    public async Task<(bool success, bool isReferenced)> DeleteAsync(string id)
    {
        var knowledge = await _dbContext.Knowledges.FindAsync(Guid.Parse(id));
        if (knowledge == null) return (false, false);
        if (knowledge.IsReferenced) return (false, true);

        _dbContext.Knowledges.Remove(knowledge);
        await _dbContext.SaveChangesAsync();
        return (true, false);
    }

    public async Task<List<Knowledge>> GetLikeAsync(string name)
    {
        return await _dbContext.Knowledges
            .Where(k => k.Name != null && k.Name.Contains(name))
            .OrderBy(k => k.Name)
            .ToListAsync();
    }

    public async Task<Knowledge?> GetAsync(string id)
    {
        return await _dbContext.Knowledges.FindAsync(Guid.Parse(id));
    }

    public async Task<(List<Knowledge> items, int totalPages, int totalCount)> GetByGradeAndSubjectAsync(int grade, int subject, int page, int size) =>
        await ReadPageAsync(_dbContext.Knowledges.Where(k => k.Grade == grade && k.Subject == subject), page, size);

    private static async Task<(List<Knowledge> items, int totalPages, int totalCount)> ReadPageAsync(
        IQueryable<Knowledge> query, int page, int size)
    {
        page = Paging.NormalizePage(page);
        size = Paging.NormalizeSize(size);

        var totalCount = await query.CountAsync();
        var totalPages = (int)Math.Ceiling(totalCount / (double)size);
        var offset = (long)(page - 1) * size;
        if (offset >= totalCount) return ([], totalPages, totalCount);

        var items = await query
            .OrderBy(k => k.Name)
            .Skip((int)offset)
            .Take(size)
            .ToListAsync();

        return (items, totalPages, totalCount);
    }

    private async Task<bool> WouldCreateCycleAsync(Guid targetId, Guid parentId)
    {
        var visited = new HashSet<Guid> { targetId };
        Guid? current = parentId;
        while (current is Guid id)
        {
            if (!visited.Add(id)) return true;
            current = await _dbContext.Knowledges.Where(k => k.Id == id)
                .Select(k => k.ParentId).SingleOrDefaultAsync();
        }

        return false;
    }
}
