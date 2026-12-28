using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Common.Oss;

namespace Quaestura.Domain.Services;

public sealed record QuestionEditResult(bool Updated, IReadOnlyList<string> RetiredPictures);

public interface IQuestionService
{
    Task<(Question question, QuestionContent? content)> AddAsync(string userId, Question entity, QuestionContent? content, List<string> picturePaths, int subject, int grade, decimal[]? widths = null);
    Task<(Question question, QuestionContent? content)?> GetAsync(Guid id, CancellationToken ct = default);
    Task<QuestionEditResult> UpdateWithPicturesAsync(Question entity, QuestionContent? content, Func<Task<List<string>?>> getPicturePaths, int? replacementCount = null, decimal[]? widths = null,
        Func<IReadOnlyList<string>, Task>? discardStagedAsync = null, CancellationToken ct = default);
    Task<List<QuestionWithContent>> GetByIdsAsync(List<Guid> ids);
    Task<bool> DeleteAsync(Guid id);
    Task<List<string>?> DeleteWithPicturesAsync(Guid id);
}

public class QuestionService : IQuestionService
{
    private readonly QuaesturaDbContext _dbContext;

    public QuestionService(QuaesturaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<(Question question, QuestionContent? content)> AddAsync(string userId, Question entity, QuestionContent? content, List<string> picturePaths, int subject, int grade, decimal[]? widths = null)
    {
        if (entity == null || (picturePaths.Count == 0 && string.IsNullOrEmpty(content?.Content)))
        {
            throw new ArgumentNullException(nameof(entity));
        }

        if (InvalidQuestionClassification.Check(subject, grade) is { } error) throw error;
        QuestionPresentation.Validate(content?.ContentFormat, content?.Content, content?.Options, content?.Sources, picturePaths.Count);
        entity.Id = Guid.NewGuid();
        entity.CreatedAt = DateTimeOffset.UtcNow;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        entity.UserId = userId;
        entity.AnswerSpaceMm ??= Question.DefaultAnswerSpace(entity.Type);
        entity.Subject = subject;
        entity.Grade = grade;
        entity.PicturePaths = QuestionPicture.Pack(picturePaths, widths);

        _dbContext.Questions.Add(entity);

        if (content != null)
        {
            content.QuestionId = entity.Id;
            _dbContext.QuestionContents.Add(content);
        }

        await _dbContext.SaveChangesAsync();
        return (entity, content);
    }

    public async Task<(Question question, QuestionContent? content)?> GetAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // FindAsync can also resolve pending, unsaved entities in a reused unit of work.
        if (_dbContext.Questions.Local.FindEntry(id) != null ||
            _dbContext.QuestionContents.Local.FindEntry(id) != null)
        {
            var tracked = await _dbContext.Questions.FindAsync([id], ct);
            return tracked == null ? null : (tracked, await _dbContext.QuestionContents.FindAsync([id], ct));
        }

        var row = await WithContent(id).SingleOrDefaultAsync(ct);
        return row == null ? null : (row.Question, row.Content);
    }

    private IQueryable<QuestionWithContent> WithContent(Guid id) =>
        from question in _dbContext.Questions
        where question.Id == id
        join detail in _dbContext.QuestionContents on question.Id equals detail.QuestionId into details
        from detail in details.DefaultIfEmpty()
        select new QuestionWithContent { Question = question, Content = detail };

    public async Task<QuestionEditResult> UpdateWithPicturesAsync(Question entity, QuestionContent? content,
        Func<Task<List<string>?>> getPicturePaths, int? replacementCount = null, decimal[]? widths = null,
        Func<IReadOnlyList<string>, Task>? discardStagedAsync = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var outerTransaction = _dbContext.Database.CurrentTransaction != null;
        // Only stage fresh request-owned files. Classification changes always follow
        // the original locked path, including the knowledge point conflict check.
        List<string>? staged = null;
        if (!outerTransaction && discardStagedAsync != null && replacementCount is > 0 &&
            _dbContext.Database.IsNpgsql() && _dbContext.Questions.Local.FindEntry(entity.Id) == null &&
            _dbContext.QuestionContents.Local.FindEntry(entity.Id) == null)
        {
            var snapshot = await WithContent(entity.Id).Select(row => new
            {
                row.Question.Subject,
                row.Question.Grade,
                row.Content!.ContentFormat,
                row.Content.Content,
                row.Content.Options,
                row.Content.Sources
            }).SingleOrDefaultAsync(ct);
            if (snapshot == null) return new(false, []);
            if (snapshot.Subject == entity.Subject && snapshot.Grade == entity.Grade)
            {
                QuestionPresentation.Validate(content?.ContentFormat ?? snapshot.ContentFormat,
                    content?.Content ?? snapshot.Content, content?.Options ?? snapshot.Options,
                    content?.Sources ?? snapshot.Sources, replacementCount.Value);
                ct.ThrowIfCancellationRequested();
                staged = await getPicturePaths();
                if (staged == null || staged.Count != replacementCount.Value)
                {
                    if (staged != null) await discardStagedAsync(staged);
                    throw new InvalidOperationException("Incomplete question picture upload.");
                }
            }
        }

        // ApplyEditAsync reloads the committed version under the lock. A concurrent
        // delete, reclassification or new image reference can invalidate the preflight.
        Task<List<string>?> TakeStagedAsync()
        {
            ct.ThrowIfCancellationRequested();
            var paths = staged;
            // Never delete a key after handing it to persistence. A failed commit
            // acknowledgement does not tell us whether the transaction committed.
            staged = null;
            return Task.FromResult<List<string>?>(paths);
        }

        try
        {
            // Complete or compensate an in-flight PUT. Once persistence owns the
            // paths, allow the transaction to finish even if the client disconnects.
            ct.ThrowIfCancellationRequested();
            var result = await KnowledgeReferences.ChangeAsync(_dbContext, entity.Id, [],
                () => ApplyEditAsync(entity, content, staged == null ? getPicturePaths : TakeStagedAsync,
                    replacementCount, widths), outerTransaction ? default : ct);
            // A caller-owned transaction can still roll back the edit.
            return outerTransaction ? result with { RetiredPictures = [] } : result;
        }
        finally
        {
            if (staged != null) await discardStagedAsync!(staged);
        }
    }

    private async Task<QuestionEditResult> ApplyEditAsync(Question entity, QuestionContent? content, Func<Task<List<string>?>> getPicturePaths, int? replacementCount, decimal[]? widths)
    {
        // Compare the edit to persisted values under the question lock, even when the caller
        // has already modified the entities tracked by this context.
        var stored = await WithContent(entity.Id).AsNoTracking().SingleOrDefaultAsync();
        if (stored == null) return new(false, []);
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

        var originalPaths = stored.Question.PicturePaths;
        var existing = _dbContext.Questions.Local.FirstOrDefault(q => q.Id == entity.Id) ?? _dbContext.Attach(stored.Question).Entity;
        var existingContent = _dbContext.QuestionContents.Local.FindEntry(entity.Id)?.Entity;
        if (existingContent == null && stored.Content != null)
            existingContent = _dbContext.Attach(stored.Content).Entity;
        var stem = content?.Content ?? existingContent?.Content;
        var paths = existing.PicturePaths;
        var format = content?.ContentFormat ?? existingContent?.ContentFormat;
        var options = content?.Options ?? existingContent?.Options;
        var sources = content?.Sources ?? existingContent?.Sources;
        try
        {
            if (replacementCount.HasValue)
                QuestionPresentation.Validate(format, stem, options, sources, replacementCount.Value);
            var picturePaths = await getPicturePaths();
            if (picturePaths != null)
                paths = QuestionPicture.Pack(picturePaths, widths);
            if (replacementCount == null || picturePaths?.Count != replacementCount)
                QuestionPresentation.Validate(format, stem, options, sources, ReadPictures(paths).Length);
        }
        catch (InvalidQuestionPresentation)
        {
            await DiscardEditAsync(existing, existingContent);
            throw;
        }
        if (!HasContent(stem, paths) && HasContent(stored.Content?.Content, stored.Question.PicturePaths))
        {
            await DiscardEditAsync(existing, existingContent);
            throw new EmptyQuestionEdit();
        }

        existing.Level = entity.Level;
        existing.Type = entity.Type;
        existing.AnswerSpaceMm = entity.AnswerSpaceMm ?? existing.AnswerSpaceMm;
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
                existingContent.ContentFormat = format;
                existingContent.Options = options;
                existingContent.Sources = sources;
                existingContent.CorrectAnswer = content.CorrectAnswer ?? existingContent.CorrectAnswer;
                existingContent.Analysis = content.Analysis ?? existingContent.Analysis;
            }
        }

        // Only the lock-protected snapshot can identify the files superseded by this edit.
        var retired = replacementCount.HasValue
            ? ReadPictures(originalPaths).Except(ReadPictures(paths), StringComparer.Ordinal)
                .Where(QuestionUploadKey.IsExclusiveUpload).ToArray()
            : Array.Empty<string>();
        await _dbContext.SaveChangesAsync();
        return new(true, retired);
    }

    private static bool HasContent(string? stem, string? paths)
    {
        return !string.IsNullOrWhiteSpace(stem) || ReadPictures(paths).Any(p => !string.IsNullOrWhiteSpace(p));
    }

    private static string[] ReadPictures(string? paths)
    {
        if (string.IsNullOrWhiteSpace(paths)) return [];
        try
        {
            return QuestionPicture.Read(paths).Select(p => p.Path).ToArray();
        }
        catch (JsonException)
        {
            // A malformed historical path list supplies no usable picture.
            return [];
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

    public async Task<List<QuestionWithContent>> GetByIdsAsync(List<Guid> ids)
    {
        if (ids.Count == 0) return [];
        var distinctIds = ids.Distinct().ToArray();
        return await (from question in _dbContext.Questions.AsNoTracking()
                      where distinctIds.Contains(question.Id)
                      join detail in _dbContext.QuestionContents.AsNoTracking()
                          on question.Id equals detail.QuestionId into details
                      from detail in details.DefaultIfEmpty()
                      select new QuestionWithContent { Question = question, Content = detail }).ToListAsync();
    }

    public async Task<bool> DeleteAsync(Guid id) => await DeleteWithPicturesAsync(id) != null;

    public Task<List<string>?> DeleteWithPicturesAsync(Guid id) =>
        KnowledgeReferences.InTransactionAsync<List<string>?>(_dbContext, async () =>
        {
            // Load paths and lock the current row in one round trip. Do not trust
            // tracked values after another writer has replaced the pictures.
            var tracked = _dbContext.Questions.Local.FindEntry(id)?.Entity;
            Question? question;
            if (_dbContext.Database.IsNpgsql() && tracked == null)
            {
                question = await _dbContext.Questions
                    .FromSqlInterpolated($"SELECT * FROM question WHERE id = {id} FOR UPDATE")
                    .AsNoTracking().SingleOrDefaultAsync();
            }
            else
            {
                if (tracked != null)
                {
                    if (_dbContext.Database.IsNpgsql())
                        await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT id FROM question WHERE id = {id} FOR UPDATE");
                    await _dbContext.Entry(tracked).ReloadAsync();
                }
                question = await _dbContext.Questions.FindAsync(id);
            }
            if (question == null) return null;
            var paths = QuestionPicture.Read(question.PicturePaths).Select(p => p.Path).ToList();
            await KnowledgeReferences.RemoveBindingsAsync(_dbContext, id);
            _dbContext.Questions.Remove(question);
            await _dbContext.SaveChangesAsync();
            return paths;
        });
}

public class QuestionWithContent
{
    public Question Question { get; set; } = null!;
    public QuestionContent? Content { get; set; }

}

/// <summary>
/// Question image upload service
/// </summary>
public interface IOssQuestionService
{
    Task<List<string>> UploadPicturesAsync(IEnumerable<(Stream stream, string fileName, string contentType)> pictures);
    Task<int> DeletePicturesAsync(IEnumerable<string> paths);
    Task<List<string>> GetPictureUrls(IEnumerable<string> paths);
}

public class OssQuestionService : IOssQuestionService
{
    private readonly IOssService _ossService;

    public OssQuestionService(IOssService ossService)
    {
        _ossService = ossService;
    }

    public async Task<List<string>> UploadPicturesAsync(IEnumerable<(Stream stream, string fileName, string contentType)> pictures)
    {
        return await _ossService.UploadManyAsync(pictures, OssBucket.Questions);
    }

    public async Task<int> DeletePicturesAsync(IEnumerable<string> paths)
    {
        return await _ossService.DeleteManyAsync(paths);
    }

    public async Task<List<string>> GetPictureUrls(IEnumerable<string> paths)
    {
        return await _ossService.GetPresignedUrlsAsync(paths);
    }
}
