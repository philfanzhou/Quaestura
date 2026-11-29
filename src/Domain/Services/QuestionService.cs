using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Common.Oss;

namespace Quaestura.Domain.Services;

public interface IQuestionService
{
    Task<(Question question, QuestionContent? content)> AddAsync(string userId, Question entity, QuestionContent? content, List<string> picturePaths, int subject, int grade);
    Task<(Question question, QuestionContent? content)?> GetAsync(Guid id);
    Task<bool> UpdateAsync(Question entity, QuestionContent? content, List<string>? picturePaths = null);
    Task<bool> UpdateWithPicturesAsync(Question entity, QuestionContent? content, Func<Task<List<string>?>> getPicturePaths);
    Task<(List<QuestionWithContent> items, int totalPages, int totalCount)> SearchAsync(string? keyword, int? level, int? type, int subject, int grade, int page, int size);
    Task<List<QuestionWithContent>> GetByIdsAsync(List<Guid> ids);
    Task<bool> DeleteAsync(Guid id);
}

public class QuestionService : IQuestionService
{
    private readonly QuaesturaDbContext _dbContext;

    public QuestionService(QuaesturaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<(Question question, QuestionContent? content)> AddAsync(string userId, Question entity, QuestionContent? content, List<string> picturePaths, int subject, int grade)
    {
        if (entity == null || (picturePaths.Count == 0 && string.IsNullOrEmpty(content?.Content)))
        {
            throw new ArgumentNullException(nameof(entity));
        }

        entity.Id = Guid.NewGuid();
        entity.CreatedAt = DateTimeOffset.UtcNow;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        entity.UserId = userId;
        entity.Subject = subject;
        entity.Grade = grade;
        if (picturePaths.Count > 0)
        {
            entity.PicturePaths = JsonSerializer.Serialize(picturePaths);
        }

        _dbContext.Questions.Add(entity);

        if (content != null)
        {
            content.QuestionId = entity.Id;
            _dbContext.QuestionContents.Add(content);
        }

        await _dbContext.SaveChangesAsync();
        return (entity, content);
    }

    public async Task<(Question question, QuestionContent? content)?> GetAsync(Guid id)
    {
        var question = await _dbContext.Questions.FindAsync(id);
        if (question == null) return null;

        var content = await _dbContext.QuestionContents.FindAsync(id);
        return (question, content);
    }

    public Task<bool> UpdateAsync(Question entity, QuestionContent? content, List<string>? picturePaths = null) =>
        UpdateWithPicturesAsync(entity, content, () => Task.FromResult(picturePaths));

    public Task<bool> UpdateWithPicturesAsync(Question entity, QuestionContent? content, Func<Task<List<string>?>> getPicturePaths) =>
        KnowledgeReferences.ChangeAsync(_dbContext, entity.Id, [], () => ApplyEditAsync(entity, content, getPicturePaths));

    private async Task<bool> ApplyEditAsync(Question entity, QuestionContent? content, Func<Task<List<string>?>> getPicturePaths)
    {
        // The caller may have edited a tracked entity. Read the persisted classification
        // after taking the question lock shared with all binding changes.
        var stored = await _dbContext.Questions.AsNoTracking().SingleOrDefaultAsync(q => q.Id == entity.Id);
        if (stored == null) return false;
        if (stored.Subject != entity.Subject || stored.Grade != entity.Grade)
        {
            var conflicts = await _dbContext.QuestionKnowledges
                .Where(r => r.QuestionId == entity.Id)
                .Select(r => r.Knowledge)
                .Where(k => k.Subject != entity.Subject || k.Grade != entity.Grade)
                .OrderBy(k => k.Id)
                .Select(k => new ConflictingKnowledgePoint(k.Id, k.Name, k.Subject, k.Grade))
                .ToListAsync();
            if (conflicts.Count > 0)
            {
                // A caller can reuse entities returned by GetAsync. Discard their pending
                // edits so a later SaveChanges in this scope cannot flush a rejected edit.
                if (_dbContext.Entry(entity).State != EntityState.Detached)
                    await _dbContext.Entry(entity).ReloadAsync();
                if (content != null && _dbContext.Entry(content).State != EntityState.Detached)
                    await _dbContext.Entry(content).ReloadAsync();
                throw new QuestionClassificationConflict(conflicts);
            }
        }

        var picturePaths = await getPicturePaths();
        var existing = _dbContext.Questions.Local.FirstOrDefault(q => q.Id == entity.Id) ?? _dbContext.Attach(stored).Entity;
        existing.Level = entity.Level;
        existing.Type = entity.Type;
        existing.Width = entity.Width;
        existing.Height = entity.Height;
        existing.Grade = entity.Grade;
        existing.Subject = entity.Subject;
        existing.StudentId = entity.StudentId;
        existing.UpdatedAt = DateTimeOffset.UtcNow;
        if (picturePaths != null)
        {
            existing.PicturePaths = picturePaths.Count == 0 ? null : JsonSerializer.Serialize(picturePaths);
        }

        var existingContent = await _dbContext.QuestionContents.FindAsync(entity.Id);
        if (content != null)
        {
            if (existingContent == null)
            {
                content.QuestionId = entity.Id;
                _dbContext.QuestionContents.Add(content);
            }
            else
            {
                existingContent.Content = content.Content ?? existingContent.Content;
                existingContent.CorrectAnswer = content.CorrectAnswer ?? existingContent.CorrectAnswer;
                existingContent.Analysis = content.Analysis ?? existingContent.Analysis;
            }
        }

        await _dbContext.SaveChangesAsync();
        return true;
    }

    public Task<(List<QuestionWithContent> items, int totalPages, int totalCount)> SearchAsync(
        string? keyword, int? level, int? type, int subject, int grade, int page, int size) =>
        new QuestionSearch(_dbContext).SearchAsync(keyword, level, type, subject, grade, page, size);

    public async Task<List<QuestionWithContent>> GetByIdsAsync(List<Guid> ids)
    {
        var questions = await _dbContext.Questions
            .Where(q => ids.Contains(q.Id))
            .ToListAsync();

        var contents = await _dbContext.QuestionContents
            .Where(c => ids.Contains(c.QuestionId))
            .ToListAsync();

        return questions.Select(q => new QuestionWithContent
        {
            Question = q,
            Content = contents.FirstOrDefault(c => c.QuestionId == q.Id)
        }).ToList();
    }

    public Task<bool> DeleteAsync(Guid id) =>
        KnowledgeReferences.ChangeAsync(_dbContext, id, null, async () =>
        {
            var question = await _dbContext.Questions.SingleOrDefaultAsync(q => q.Id == id);
            if (question == null) return false;

            await KnowledgeReferences.RemoveBindingsAsync(_dbContext, id);
            _dbContext.Questions.Remove(question);
            await _dbContext.SaveChangesAsync();
            return true;
        });
}

public class QuestionWithContent
{
    public Question Question { get; set; } = null!;
    public QuestionContent? Content { get; set; }

    public List<string> GetPicturePaths()
    {
        if (string.IsNullOrEmpty(Question.PicturePaths))
            return new List<string>();
        return JsonSerializer.Deserialize<List<string>>(Question.PicturePaths) ?? new List<string>();
    }
}

/// <summary>
/// Question image upload service
/// </summary>
public interface IOssQuestionService
{
    Task<string> UploadPictureAsync(Stream stream, string fileName, string contentType);
    Task<List<string>> UploadPicturesAsync(IEnumerable<(Stream stream, string fileName, string contentType)> pictures);
    Task<Stream> DownloadPictureAsync(string path);
    Task<List<Stream>> DownloadPicturesAsync(IEnumerable<string> paths);
    Task<bool> DeletePictureAsync(string path);
    Task<int> DeletePicturesAsync(IEnumerable<string> paths);
    Task<string> GetPictureUrl(string path);
    Task<List<string>> GetPictureUrls(IEnumerable<string> paths);
}

public class OssQuestionService : IOssQuestionService
{
    private readonly IOssService _ossService;

    public OssQuestionService(IOssService ossService)
    {
        _ossService = ossService;
    }

    public async Task<string> UploadPictureAsync(Stream stream, string fileName, string contentType)
    {
        return await _ossService.UploadAsync(stream, fileName, contentType, OssBucket.Questions);
    }

    public async Task<List<string>> UploadPicturesAsync(IEnumerable<(Stream stream, string fileName, string contentType)> pictures)
    {
        return await _ossService.UploadManyAsync(pictures, OssBucket.Questions);
    }

    public async Task<Stream> DownloadPictureAsync(string path)
    {
        return await _ossService.DownloadAsync(path);
    }

    public async Task<List<Stream>> DownloadPicturesAsync(IEnumerable<string> paths)
    {
        return await _ossService.DownloadManyAsync(paths);
    }

    public async Task<bool> DeletePictureAsync(string path)
    {
        return await _ossService.DeleteAsync(path);
    }

    public async Task<int> DeletePicturesAsync(IEnumerable<string> paths)
    {
        return await _ossService.DeleteManyAsync(paths);
    }

    public async Task<string> GetPictureUrl(string path)
    {
        return await _ossService.GetPresignedUrlAsync(path);
    }

    public async Task<List<string>> GetPictureUrls(IEnumerable<string> paths)
    {
        return await _ossService.GetPresignedUrlsAsync(paths);
    }
}
