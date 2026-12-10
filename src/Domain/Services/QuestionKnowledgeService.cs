using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;

namespace Quaestura.Domain.Services;

public interface IQuestionKnowledgeService
{
    Task<int> BindKnowledgePointsAsync(Guid questionId, IList<(Guid knowledgeId, double weight)> bindings, int subject, int grade);
    Task<bool> RemoveAllBindingsAsync(Guid questionId);
    Task<List<QuestionKnowledge>> GetByQuestionAsync(Guid questionId);
    Task<(List<Guid> questionIds, int totalCount)> GetQuestionIdsByKnowledgePointAsync(Guid knowledgeId, int page, int size);
}

public class QuestionKnowledgeService : IQuestionKnowledgeService
{
    private readonly QuaesturaDbContext _dbContext;

    public QuestionKnowledgeService(QuaesturaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<int> BindKnowledgePointsAsync(Guid questionId, IList<(Guid knowledgeId, double weight)> bindings, int subject, int grade)
    {
        if (bindings == null || bindings.Count == 0)
            return Task.FromResult(0);

        var ids = bindings.Select(b => b.knowledgeId).Distinct().ToArray();
        return KnowledgeReferences.ChangeAsync(_dbContext, questionId, ids,
            () => AddBindingsAsync(questionId, bindings, ids, subject, grade));
    }

    private async Task<int> AddBindingsAsync(Guid questionId, IList<(Guid knowledgeId, double weight)> bindings,
        Guid[] ids, int subject, int grade)
    {
        var questionMatches = await _dbContext.Questions.AnyAsync(q =>
            q.Id == questionId && q.Subject == subject && q.Grade == grade);
        if (!questionMatches) return 0;

        var points = await _dbContext.Knowledges
            .Where(k => ids.Contains(k.Id))
            .ToListAsync();
        var pointById = points.ToDictionary(k => k.Id);

        var validBindings = bindings.Where(b =>
                pointById.TryGetValue(b.knowledgeId, out var k) &&
                k.Grade == grade &&
                k.Subject == subject)
            .ToList();

        if (validBindings.Count == 0) return 0;

        var existing = await _dbContext.QuestionKnowledges
            .Where(qk => qk.QuestionId == questionId)
            .Select(qk => qk.KnowledgeId)
            .ToListAsync();

        var existingSet = new HashSet<Guid>(existing);

        var toInsert = validBindings
            .Where(b => !existingSet.Contains(b.knowledgeId))
            .Select(b => new QuestionKnowledge
            {
                Id = Guid.NewGuid(),
                QuestionId = questionId,
                KnowledgeId = b.knowledgeId,
                Weight = b.weight
            })
            .ToList();

        if (toInsert.Count == 0) return 0;

        foreach (var binding in toInsert)
        {
            if (pointById.TryGetValue(binding.KnowledgeId, out var knowledge))
            {
                KnowledgeReferences.SetReferenced(_dbContext, knowledge, true);
            }
        }

        _dbContext.QuestionKnowledges.AddRange(toInsert);
        await _dbContext.SaveChangesAsync();
        return toInsert.Count;
    }

    public Task<bool> RemoveAllBindingsAsync(Guid questionId) =>
        KnowledgeReferences.ChangeAsync(_dbContext, questionId, null, async () =>
        {
            await KnowledgeReferences.RemoveBindingsAsync(_dbContext, questionId);
            await _dbContext.SaveChangesAsync();
            return true;
        });

    public async Task<List<QuestionKnowledge>> GetByQuestionAsync(Guid questionId)
    {
        return await _dbContext.QuestionKnowledges
            .Where(qk => qk.QuestionId == questionId)
            .Include(qk => qk.Question)
            .ToListAsync();
    }

    public async Task<(List<Guid> questionIds, int totalCount)> GetQuestionIdsByKnowledgePointAsync(Guid knowledgeId, int page, int size)
    {
        page = Paging.NormalizePage(page);
        size = Paging.NormalizeSize(size);

        var query = _dbContext.QuestionKnowledges
            .Where(qk => qk.KnowledgeId == knowledgeId)
            .Select(qk => qk.QuestionId)
            .Distinct();

        var totalCount = await query.CountAsync();
        var offset = (long)(page - 1) * size;
        if (offset >= totalCount) return ([], totalCount);

        var questionIds = await query
            .OrderBy(q => q)
            .Skip((int)offset)
            .Take(size)
            .ToListAsync();

        return (questionIds, totalCount);
    }
}
