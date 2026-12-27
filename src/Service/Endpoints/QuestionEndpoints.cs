using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Common.Authentication;
using Quaestura.Common.Oss;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Quaestura.Service.Middleware;
using Quaestura.Service.Models;
using Quaestura.Service.Validation;

namespace Quaestura.Service.Endpoints;

public static class QuestionEndpoints
{
    public sealed record WidthEdit(string Key, decimal PrintWidthMm);
    public sealed record SpacingEdit(decimal? AnswerSpaceMm);

    public static WebApplication MapQuestionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/admin/questions");

        group.MapGet("/", SearchQuestions);
        group.MapGet("/{id:guid}", GetQuestion);
        group.MapPost("/batch-get", BatchGetQuestions);
        group.MapPost("/", UploadQuestion).DisableAntiforgery().WithFormOptions(memoryBufferThreshold: 32 * 1024);
        group.MapPut("/{id:guid}/picture-widths", SetPictureWidthsAsync);
        group.MapPut("/{id:guid}/answer-space", async (Guid id, SpacingEdit edit, QuaesturaDbContext db, CancellationToken ct) =>
        {
            if (edit.AnswerSpaceMm < 0) throw new ValidationException("Answer space cannot be negative");
            var question = await db.Questions.SingleOrDefaultAsync(q => q.Id == id, ct)
                ?? throw new EntityNotFoundException("Question", id.ToString());
            question.AnswerSpaceMm = edit.AnswerSpaceMm ?? Question.DefaultAnswerSpace(question.Type);
            question.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { success = true, data = question.AnswerSpaceMm });
        });
        group.MapDelete("/{id:guid}", DeleteQuestion);

        return app;
    }

    public static async Task<IResult> SetPictureWidthsAsync(
        Guid id, [FromBody] WidthEdit[] edits, QuaesturaDbContext db, CancellationToken ct)
    {
        // Serialize the key check and the width-only update with image replacement.
        await using var transaction = db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        var query = db.Database.IsNpgsql()
            ? db.Questions.FromSql($"SELECT * FROM question WHERE id = {id} FOR UPDATE")
            : db.Questions.Where(q => q.Id == id);
        var question = await query.SingleOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException("Question", id.ToString());
        var pictures = QuestionPicture.Read(question.PicturePaths);
        if (edits.Length == 0 || edits.Any(e => e == null))
            throw new ValidationException("Picture widths are required.");
        if (edits.Length != pictures.Length || edits.Where((e, i) => e.Key != pictures[i].Key(i)).Any())
            return Results.Conflict(new { message = "Pictures changed. Reload the question." });

        question.PicturePaths = QuestionPicture.Pack(pictures.Select(p => p.Path).ToList(),
            edits.Select(e => e.PrintWidthMm).ToArray());
        question.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return Results.Ok(new { success = true });
    }

    internal static async Task<IResult> SearchQuestions(
        QuestionSearch search,
        IOssQuestionService ossService,
        [FromQuery] string? keyword,
        [FromQuery] int? level,
        [FromQuery] int? type,
        [FromQuery] int? subject,
        [FromQuery] int? grade,
        [FromQuery] string? tagId,
        [FromQuery] int page = 1,
        [FromQuery] int size = 10,
        [FromServices] ILoggerFactory? loggerFactory = null)
    {
        var logger = loggerFactory?.CreateLogger("QuestionEndpoints");

        Guid? filterTagId = null;
        if (!string.IsNullOrWhiteSpace(tagId))
        {
            filterTagId = GuidParameter.Parse(tagId, "tagId");
        }

        var (items, totalPages, totalCount) = await search.SearchAsync(
            keyword, level, type, subject.GetValueOrDefault(), grade.GetValueOrDefault(), page, size, filterTagId);

        var dtos = items.Select(item => QuestionResponse.From(item.Question, item.Content)).ToList();
        foreach (var dto in dtos)
        {
            await ResolvePictureUrlsAsync(ossService, dto, logger);
        }

        return PagedResponse.Ok(dtos, totalCount, page, size, totalPages);
    }

    private static async Task<IResult> GetQuestion(
        Guid id,
        IQuestionService service,
        IOssQuestionService ossService,
        CancellationToken ct)
    {
        var result = await service.GetAsync(id, ct);
        ct.ThrowIfCancellationRequested();
        if (result == null)
            throw new EntityNotFoundException("Question", id.ToString());

        var dto = QuestionResponse.From(result.Value.question, result.Value.content);
        await ResolvePictureUrlsAsync(ossService, dto);

        return Results.Ok(new { success = true, data = dto });
    }

    internal static async Task<IResult> BatchGetQuestions(
        BatchGetQuestionsRequest request,
        IQuestionService service,
        IOssQuestionService ossService)
    {
        if (request.Ids is not { Count: >= 1 and <= 100 })
            throw new ValidationException("Provide between 1 and 100 question IDs");

        var items = await service.GetByIdsAsync(request.Ids.Distinct().ToList());
        var questions = items.ToDictionary(item => item.Question.Id,
            item => QuestionResponse.From(item.Question, item.Content));
        foreach (var question in questions.Values)
            await ResolvePictureUrlsAsync(ossService, question);

        var data = request.Ids.Select(id => new { id, question = questions.GetValueOrDefault(id) });
        return Results.Ok(new { success = true, data });
    }

    internal static async Task<IResult> PrintableAsync(
        BatchGetQuestionsRequest request, IQuestionService service, IOssQuestionService ossService)
    {
        if (request.Ids is not { Count: >= 1 and <= 100 })
            throw new ValidationException("Provide between 1 and 100 question IDs");
        var rows = await service.GetByIdsAsync(request.Ids.Distinct().ToList());
        var revisions = rows.ToDictionary(x => x.Question.Id, x => x.Question.UpdatedAt.UtcTicks);
        var data = rows.ToDictionary(x => x.Question.Id, x => QuestionResponse.From(x.Question, x.Content));
        foreach (var question in data.Values)
            await ResolvePictureUrlsAsync(ossService, question);
        return Results.Ok(new { success = true, data = request.Ids.Select(id =>
        {
            var q = data.GetValueOrDefault(id);
            return new { id, question = q == null ? null : new
            {
                q.Id, q.Subject, q.Grade, q.Type, q.Content, q.ContentFormat, q.Options,
                q.PicturePaths, q.Pictures, q.AnswerSpaceMm, q.UpdatedAt, layoutRevision = revisions[id]
            }};
        }) });
    }

    private static async Task<IResult> UploadQuestion(
        HttpRequest request,
        ClaimsPrincipal user,
        IQuestionService service,
        IOssQuestionService ossService,
        IValidator<CreateQuestionRequest> validator,
        [FromServices] PictureUploadLimiter uploads,
        [FromServices] ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("QuestionEndpoints");
        var userId = user.GetRequiredUserId();

        if (!request.HasFormContentType)
            throw new ValidationException("Request must be multipart/form-data");

        var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);

        if (!form.TryGetValue("question", out var questionJson) || string.IsNullOrWhiteSpace(questionJson))
            throw new ValidationException("question is required");

        if (!form.TryGetValue("subject", out var subjectValues) || !int.TryParse(subjectValues, out var subject))
            throw new ValidationException([new ValidationFailure("subject", "subject is required and must be an integer")]);

        if (!form.TryGetValue("grade", out var gradeValues) || !int.TryParse(gradeValues, out var grade))
            throw new ValidationException([new ValidationFailure("grade", "grade is required and must be an integer")]);

        CreateQuestionRequest questionPayload;
        try
        {
            questionPayload = JsonSerializer.Deserialize<CreateQuestionRequest>(
                questionJson.ToString(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new ValidationException("Invalid question JSON");
        }
        catch (JsonException ex)
        {
            throw new ValidationException(string.Equals(ex.Path, "$.id", StringComparison.OrdinalIgnoreCase)
                ? "Question ID must be a UUID string"
                : "Invalid question JSON");
        }

        var validation = await validator.ValidateAsync(questionPayload);
        if (!validation.IsValid)
            throw new ValidationException(validation.Errors);

        Guid? questionId = null;
        if (!string.IsNullOrWhiteSpace(questionPayload.Id))
        {
            if (!Guid.TryParse(questionPayload.Id, out var parsedId))
                throw new ValidationException("Question ID must be a UUID string");
            questionId = parsedId;
        }
        else if (InvalidQuestionClassification.Check(subject, grade) is { } error)
        {
            throw error;
        }

        QuestionContentPayload? contentPayload = null;
        if (form.TryGetValue("content", out var contentJson) && !string.IsNullOrWhiteSpace(contentJson))
        {
            try
            {
                contentPayload = JsonSerializer.Deserialize<QuestionContentPayload>(
                    contentJson.ToString(),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException)
            {
                throw new ValidationException("Invalid content JSON");
            }
        }

        // A new question needs a stem or at least one picture; check before anything is uploaded.
        if (questionId is null && string.IsNullOrWhiteSpace(contentPayload?.Content)
            && !form.Files.GetFiles("pictures").Any())
            throw new ValidationException([new ValidationFailure("content", "Provide a stem or at least one picture")]);

        // Validate and read uploaded pictures
        var pictureFiles = form.Files.GetFiles("pictures");
        QuestionPicture.ValidateWidths(questionPayload.PictureWidthsMm, pictureFiles.Count);
        if (questionId == null)
            QuestionPresentation.Validate(contentPayload?.ContentFormat, contentPayload?.Content,
                contentPayload?.Options, contentPayload?.Sources, pictureFiles.Count);
        // The form is already buffered by ASP.NET. Wait before allocating image arrays
        // or starting the edit transaction that also protects the storage write.
        using var admission = pictureFiles.Count == 0 ? null
            : await uploads.EnterAsync(questionId, request.HttpContext.RequestAborted);
        var pictures = new List<(Func<Stream> open, string fileName, string contentType)>();
        // Parts may share the same request stream. The storage provider consumes them sequentially.
        IEnumerable<(Stream stream, string fileName, string contentType)> OpenPictures()
        {
            foreach (var picture in pictures)
            {
                using var stream = picture.open();
                yield return (stream, picture.fileName, picture.contentType);
            }
        }

        foreach (var file in pictureFiles)
        {
            var image = await ImageValidationHelper.ReadAndValidateAsync(file, request.HttpContext.RequestAborted);
            var safeFileName = QuestionUploadKey.NewFileName(image.Extension);
            pictures.Add((image.Open, safeFileName, image.ContentType));
        }

        var content = contentPayload == null
            ? null
            : new QuestionContent
            {
                Content = contentPayload.Content,
                ContentFormat = contentPayload.ContentFormat,
                Options = contentPayload.Options,
                Sources = contentPayload.Sources,
                CorrectAnswer = contentPayload.CorrectAnswer,
                Analysis = contentPayload.Analysis,
            };

        var entity = new Question
        {
            Level = questionPayload.Level,
            Type = questionPayload.Type,
            AnswerSpaceMm = questionPayload.AnswerSpaceMm,
            Grade = grade,
            Subject = subject,
            StudentId = questionPayload.StudentId
        };
        string resultId;
        if (questionId is Guid existingId)
        {
            entity.Id = existingId;
            var updated = await service.UpdateWithPicturesAsync(entity, content, async () =>
            {
                if (pictures.Count == 0) return null;
                var paths = await PictureUploadLimiter.MeasureStorageAsync(() => ossService.UploadPicturesAsync(OpenPictures()));
                return paths.Count > 0 ? paths : null;
            }, pictures.Count == 0 ? null : pictures.Count, questionPayload.PictureWidthsMm,
                uploads.OverlapReplacements ? DiscardStagedAsync : null, request.HttpContext.RequestAborted);

            async Task DiscardStagedAsync(IReadOnlyList<string> paths)
            {
                // Only the unique objects from this attempt can be compensated.
                var owned = paths.Where(QuestionUploadKey.IsExclusiveUpload).ToArray();
                if (owned.Length == 0) return;
                try
                {
                    if (await ossService.DeletePicturesAsync(owned) == owned.Length) return;
                }
                catch (Exception)
                {
                    // Preserve the original conflict or validation failure.
                }
                logger.LogWarning("Staged picture cleanup failed for question {QuestionId}", existingId);
            }

            if (!updated.Updated)
                throw new EntityNotFoundException("Question", questionPayload.Id!);
            // UpdateWithPicturesAsync has committed. No connection is held during cleanup.
            if (updated.RetiredPictures.Count > 0)
            {
                // These unique keys will never be attached again. Do not delay the next edit.
                pictures.Clear();
                admission?.Dispose();
                try
                {
                    var removed = await ossService.DeletePicturesAsync(updated.RetiredPictures);
                    if (removed != updated.RetiredPictures.Count)
                        logger.LogWarning("Incomplete replaced picture cleanup for question {QuestionId}", existingId);
                }
                catch (Exception)
                {
                    logger.LogWarning("Replaced picture cleanup failed for question {QuestionId}", existingId);
                }
            }
            resultId = entity.Id.ToString();
        }
        else
        {
            var uploadedPaths = pictures.Count > 0
                ? await PictureUploadLimiter.MeasureStorageAsync(() => ossService.UploadPicturesAsync(OpenPictures()))
                : new List<string>();
            var (created, _) = await service.AddAsync(
                userId, entity, content, uploadedPaths, subject, grade, questionPayload.PictureWidthsMm);
            resultId = created.Id.ToString();
        }

        logger.LogInformation("Question uploaded: {QuestionId}", resultId);

        return Results.Ok(new { success = true, data = new { id = resultId } });
    }

    private static async Task<IResult> DeleteQuestion(
        Guid id,
        IQuestionService service,
        IOssQuestionService ossService,
        [FromServices] ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("QuestionEndpoints");

        var picturePaths = await service.DeleteWithPicturesAsync(id)
            ?? throw new EntityNotFoundException("Question", id.ToString());

        // Await OSS deletion so failures are surfaced
        if (picturePaths.Count > 0)
        {
            try
            {
                await ossService.DeletePicturesAsync(picturePaths);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete pictures from OSS for question {QuestionId}", id);
            }
        }

        logger.LogInformation("Question deleted: {QuestionId}", id);

        return Results.Ok(new { success = true, data = new { id = id.ToString(), deleted = true } });
    }

    // Shared with the relation pages so every list resolves pictures the same way.
    internal static async Task ResolvePictureUrlsAsync(
        IOssQuestionService ossService,
        QuestionResponse dto,
        ILogger? logger = null)
    {
        if (dto.PicturePaths.Count == 0) return;

        try
        {
            var urls = await ossService.GetPictureUrls(dto.PicturePaths.ToList());
            if (urls.Count != dto.Pictures.Count) throw new InvalidDataException("Incomplete picture URL list.");
            for (var i = 0; i < urls.Count; i++)
                dto.Pictures[i] = dto.Pictures[i] with { Path = urls[i] };
            dto.PicturePaths.Clear();
            dto.PicturePaths.AddRange(urls);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to generate presigned URLs for question {QuestionId}", dto.Id);
        }
    }
}
