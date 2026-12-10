using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;

namespace Quaestura.Domain.Services;

public interface IQuestionTagService
{
    /// <summary>
    /// Tag a single question with multiple tags. Existing relations are skipped silently.
    /// Returns the number of newly created relations.
    /// </summary>
    Task<int> TagAsync(Guid questionId, IList<Guid> tagIds);

    /// <summary>
    /// Remove specific tag relations for a question.
    /// </summary>
    Task<int> UntagAsync(Guid questionId, IList<Guid> tagIds);

    /// <summary>
    /// Remove all tag relations for a question.
    /// </summary>
    Task<int> RemoveAllAsync(Guid questionId);

    /// <summary>
    /// List all relations for a question (with Tag navigation data).
    /// </summary>
    Task<List<QuestionTag>> GetByQuestionAsync(Guid questionId);

    /// <summary>
    /// Paged list of question IDs that have a given tag.
    /// </summary>
    Task<(List<Guid> questionIds, int totalCount)> GetQuestionIdsByTagAsync(Guid tagId, int page, int size);
}

public class QuestionTagService : IQuestionTagService
{
    private readonly QuaesturaDbContext _dbContext;

    public QuestionTagService(QuaesturaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<int> TagAsync(Guid questionId, IList<Guid> tagIds)
    {
        if (tagIds == null || tagIds.Count == 0) return Task.FromResult(0);
        var ids = tagIds.Distinct().ToArray();
        return TagBindings.ChangeAsync(_dbContext, ids, () => AddBindingsAsync(questionId, ids), questionId);
    }

    private async Task<int> AddBindingsAsync(Guid questionId, Guid[] tagIds)
    {
        if (!await _dbContext.Questions.AnyAsync(q => q.Id == questionId)) return 0;
        var unboundTagIds = await _dbContext.Tags
            .Where(t => tagIds.Contains(t.Id) && !t.QuestionTags.Any(r => r.QuestionId == questionId))
            .Select(t => t.Id).ToListAsync();
        if (unboundTagIds.Count == 0) return 0;

        _dbContext.QuestionTags.AddRange(unboundTagIds.Select(id => new QuestionTag { QuestionId = questionId, TagId = id }));
        await _dbContext.SaveChangesAsync();
        return unboundTagIds.Count;
    }

    public async Task<int> UntagAsync(Guid questionId, IList<Guid> tagIds)
    {
        if (tagIds == null || tagIds.Count == 0) return 0;

        return await RemoveRelationsAsync(_dbContext.QuestionTags
            .Where(qt => qt.QuestionId == questionId && tagIds.Contains(qt.TagId)));
    }

    public async Task<int> RemoveAllAsync(Guid questionId) =>
        await RemoveRelationsAsync(_dbContext.QuestionTags.Where(qt => qt.QuestionId == questionId));

    private async Task<int> RemoveRelationsAsync(IQueryable<QuestionTag> query)
    {
        var relations = await query.ToListAsync();
        if (relations.Count == 0) return 0;

        _dbContext.QuestionTags.RemoveRange(relations);

        await _dbContext.SaveChangesAsync();
        return relations.Count;
    }

    public async Task<List<QuestionTag>> GetByQuestionAsync(Guid questionId)
    {
        return await _dbContext.QuestionTags
            .Include(qt => qt.Tag)
            .Where(qt => qt.QuestionId == questionId)
            .ToListAsync();
    }

    public async Task<(List<Guid> questionIds, int totalCount)> GetQuestionIdsByTagAsync(Guid tagId, int page, int size)
    {
        page = Paging.NormalizePage(page);
        size = Paging.NormalizeSize(size);

        var query = _dbContext.QuestionTags
            .Where(qt => qt.TagId == tagId)
            .Select(qt => qt.QuestionId);

        var totalCount = await query.CountAsync();
        var offset = (long)(page - 1) * size;
        if (offset >= totalCount) return ([], totalCount);
        var questionIds = await query
            .Distinct()
            .OrderBy(id => id)
            .Skip((int)offset)
            .Take(size)
            .ToListAsync();

        return (questionIds, totalCount);
    }
}
