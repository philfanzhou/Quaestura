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

        if (InvalidQuestionClassification.Check(subject, grade) is { } error) throw error;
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
        // Compare the edit to persisted values under the question lock, even when the caller
        // has already modified the entities tracked by this context.
        var stored = await (
            from question in _dbContext.Questions.AsNoTracking()
            where question.Id == entity.Id
            join detail in _dbContext.QuestionContents.AsNoTracking() on question.Id equals detail.QuestionId into details
            from detail in details.DefaultIfEmpty()
            select new { Question = question, Stem = detail == null ? null : detail.Content }).SingleOrDefaultAsync();
        if (stored == null) return false;
        if (stored.Question.Subject != entity.Subject || stored.Question.Grade != entity.Grade)
        {
            if (InvalidQuestionClassification.Check(entity.Subject, entity.Grade, stored.Question) is { } error)
            {
                await DiscardEditAsync(entity, content);
                throw error;
            }
            var conflicts = await _dbContext.QuestionKnowledges
                .Where(r => r.QuestionId == entity.Id)
                .Select(r => r.Knowledge)
                .Where(k => k.Subject != entity.Subject || k.Grade != entity.Grade)
                .OrderBy(k => k.Id)
                .Select(k => new ConflictingKnowledgePoint(k.Id, k.Name, k.Subject, k.Grade))
                .ToListAsync();
            if (conflicts.Count > 0)
            {
                await DiscardEditAsync(entity, content);
                throw new QuestionClassificationConflict(conflicts);
            }
        }

        var picturePaths = await getPicturePaths();
        var existing = _dbContext.Questions.Local.FirstOrDefault(q => q.Id == entity.Id) ?? _dbContext.Attach(stored.Question).Entity;
        var existingContent = await _dbContext.QuestionContents.FindAsync(entity.Id);
        var stem = content?.Content ?? existingContent?.Content;
        var paths = existing.PicturePaths;
        if (picturePaths != null)
            paths = picturePaths.Count == 0 ? null : JsonSerializer.Serialize(picturePaths);
        if (!HasContent(stem, paths) && HasContent(stored.Stem, stored.Question.PicturePaths))
        {
            await DiscardEditAsync(existing, existingContent);
            throw new EmptyQuestionEdit();
        }

        existing.Level = entity.Level;
        existing.Type = entity.Type;
        existing.Width = entity.Width;
        existing.Height = entity.Height;
        existing.Grade = entity.Grade;
        existing.Subject = entity.Subject;
        existing.StudentId = entity.StudentId;
        existing.UpdatedAt = DateTimeOffset.UtcNow;
        existing.PicturePaths = paths;

        if (content != null)
        {
            if (existingContent == null)
            {
                content.QuestionId = entity.Id;
                _dbContext.QuestionContents.Add(content);
            }
            else
            {
                existingContent.Content = stem;
                existingContent.CorrectAnswer = content.CorrectAnswer ?? existingContent.CorrectAnswer;
                existingContent.Analysis = content.Analysis ?? existingContent.Analysis;
            }
        }

        await _dbContext.SaveChangesAsync();
        return true;
    }

    private static bool HasContent(string? stem, string? paths)
    {
        if (!string.IsNullOrWhiteSpace(stem)) return true;
        if (string.IsNullOrWhiteSpace(paths)) return false;
        try
        {
            return JsonSerializer.Deserialize<List<string>>(paths)?.Any(p => !string.IsNullOrWhiteSpace(p)) == true;
        }
        catch (JsonException)
        {
            // A malformed historical path list supplies no usable picture.
            return false;
        }
    }

    private async Task DiscardEditAsync(Question question, QuestionContent? content)
    {
        // Callers may reuse tracked entities. A later SaveChanges must not flush a rejected edit.
        if (_dbContext.Entry(question).State != EntityState.Detached)
            await _dbContext.Entry(question).ReloadAsync();
        if (content != null && _dbContext.Entry(content).State != EntityState.Detached)
            await _dbContext.Entry(content).ReloadAsync();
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
