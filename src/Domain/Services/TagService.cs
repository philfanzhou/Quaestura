using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;

namespace Quaestura.Domain.Services;

public interface ITagService
{
    Task<Tag?> GetAsync(Guid id);
    Task<(List<Tag> items, int totalPages, int totalCount)> ListAsync(int page, int size, string? name, string? sortBy);
    Task<(bool success, bool isDuplicate)> AddAsync(Tag tag, string userId);
    Task<(bool success, bool isDuplicate)> UpdateAsync(Tag tag, string userId);
    Task<(bool success, bool isReferenced)> DeleteAsync(Guid id);
}

public class TagService : ITagService
{
    private readonly QuaesturaDbContext _dbContext;

    public TagService(QuaesturaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    // Project read results so computed counts are never written to the legacy column.
    private IQueryable<Tag> TagsWithUsage() => _dbContext.Tags.AsNoTracking().Select(t => new Tag
    {
        Id = t.Id,
        Name = t.Name,
        Color = t.Color,
        Description = t.Description,
        CreatedBy = t.CreatedBy,
        CreatedAt = t.CreatedAt,
        UsageCount = t.QuestionTags.Count()
    });

    public Task<Tag?> GetAsync(Guid id) => TagsWithUsage().SingleOrDefaultAsync(t => t.Id == id);

    public async Task<(List<Tag> items, int totalPages, int totalCount)> ListAsync(int page, int size, string? name, string? sortBy)
    {
        if (page < 1) page = 1;
        if (size < 1) size = 10;
        if (size > 100) size = 100;

        var query = TagsWithUsage();

        if (!string.IsNullOrWhiteSpace(name))
        {
            var lowerName = name.ToLower();
            query = query.Where(t => t.Name.ToLower().Contains(lowerName));
        }

        var totalCount = await query.CountAsync();
        var totalPages = (int)Math.Ceiling(totalCount / (double)size);
        var offset = (long)(page - 1) * size;
        if (offset >= totalCount) return ([], totalPages, totalCount);

        IOrderedQueryable<Tag> ordered;
        if (string.Equals(sortBy, "usageCount", StringComparison.OrdinalIgnoreCase))
        {
            ordered = query.OrderByDescending(t => t.UsageCount).ThenBy(t => t.Name);
        }
        else
        {
            ordered = query.OrderBy(t => t.Name);
        }

        var items = await ordered
            .Skip((int)offset)
            .Take(size)
            .ToListAsync();

        return (items, totalPages, totalCount);
    }

    public async Task<(bool success, bool isDuplicate)> AddAsync(Tag tag, string userId)
    {
        var lowerName = tag.Name.Trim().ToLower();
        var exists = await _dbContext.Tags.AnyAsync(t => t.Name.ToLower() == lowerName);
        if (exists)
        {
            return (false, true);
        }

        tag.Id = Guid.NewGuid();
        tag.CreatedBy = userId;
        tag.CreatedAt = DateTimeOffset.UtcNow;
        tag.UsageCount = 0;

        await _dbContext.Tags.AddAsync(tag);
        await _dbContext.SaveChangesAsync();
        return (true, false);
    }

    public async Task<(bool success, bool isDuplicate)> UpdateAsync(Tag tag, string userId)
    {
        var existing = await _dbContext.Tags.FindAsync(tag.Id);
        if (existing == null) return (false, false);

        var lowerName = tag.Name.Trim().ToLower();
        var nameConflict = await _dbContext.Tags
            .AnyAsync(t => t.Id != tag.Id && t.Name.ToLower() == lowerName);
        if (nameConflict)
        {
            return (false, true);
        }

        existing.Name = tag.Name;
        existing.Color = tag.Color;
        existing.Description = tag.Description;

        await _dbContext.SaveChangesAsync();
        return (true, false);
    }

    public Task<(bool success, bool isReferenced)> DeleteAsync(Guid id) =>
        TagBindings.ChangeAsync(_dbContext, [id], async () =>
        {
            var tag = await _dbContext.Tags.SingleOrDefaultAsync(t => t.Id == id);
            if (tag == null) return (false, false);
            if (await _dbContext.QuestionTags.AnyAsync(r => r.TagId == id)) return (false, true);

            _dbContext.Tags.Remove(tag);
            await _dbContext.SaveChangesAsync();
            return (true, false);
        });
}
