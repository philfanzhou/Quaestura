using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Quaestura.Common.Authentication;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Quaestura.Service.Middleware;
using Quaestura.Service.Models;
using Quaestura.Service.Validation;

namespace Quaestura.Service.Endpoints;

public static class QuestionEndpoints
{
    private const string LoggerCategory = "QuestionEndpoints";
    private const string QuestionResource = "Question";
    private const string QuestionIdMustBeUuidMessage = "Question ID must be a UUID string";
    private const string InvalidQuestionJsonMessage = "Invalid question JSON";
    private const string PicturesField = "pictures";
    private const string DefaultPictureExtension = ".jpg";
    private const int MinBatchSize = 1;
    private const int MaxBatchSize = 100;

    public static WebApplication MapQuestionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/admin/questions");

        group.MapGet("/", SearchQuestions);
        group.MapGet("/{id:guid}", GetQuestion);
        group.MapPost("/batch-get", BatchGetQuestions);
        group.MapPost("/", UploadQuestion).DisableAntiforgery();
        group.MapDelete("/{id:guid}", DeleteQuestion);

        return app;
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
        var logger = loggerFactory?.CreateLogger(LoggerCategory);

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
        IOssQuestionService ossService)
    {
        var result = await service.GetAsync(id);
        if (result == null)
            throw new EntityNotFoundException(QuestionResource, id.ToString());

        var dto = QuestionResponse.From(result.Value.question, result.Value.content);
        await ResolvePictureUrlsAsync(ossService, dto);

        return Results.Ok(new { success = true, data = dto });
    }

    internal static async Task<IResult> BatchGetQuestions(
        BatchGetQuestionsRequest request,
        IQuestionService service,
        IOssQuestionService ossService)
    {
        if (request.Ids is not { Count: >= MinBatchSize and <= MaxBatchSize })
            throw new ValidationException($"Provide between {MinBatchSize} and {MaxBatchSize} question IDs");

        var items = await service.GetByIdsAsync(request.Ids.Distinct().ToList());
        var questions = items.ToDictionary(item => item.Question.Id,
            item => QuestionResponse.From(item.Question, item.Content));
        foreach (var question in questions.Values)
            await ResolvePictureUrlsAsync(ossService, question);

        var data = request.Ids.Select(id => new { id, question = questions.GetValueOrDefault(id) });
        return Results.Ok(new { success = true, data });
    }

    private static async Task<IResult> UploadQuestion(
        HttpRequest request,
        ClaimsPrincipal user,
        IQuestionService service,
        IOssQuestionService ossService,
        IValidator<CreateQuestionRequest> validator,
        [FromServices] ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger(LoggerCategory);
        var userId = user.GetRequiredUserId();

        if (!request.HasFormContentType)
            throw new ValidationException("Request must be multipart/form-data");

        var form = await request.ReadFormAsync();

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
                ?? throw new ValidationException(InvalidQuestionJsonMessage);
        }
        catch (JsonException ex)
        {
            throw new ValidationException(string.Equals(ex.Path, "$.id", StringComparison.OrdinalIgnoreCase)
                ? QuestionIdMustBeUuidMessage
                : InvalidQuestionJsonMessage);
        }

        var validation = await validator.ValidateAsync(questionPayload);
        if (!validation.IsValid)
            throw new ValidationException(validation.Errors);

        Guid? questionId = null;
        if (!string.IsNullOrWhiteSpace(questionPayload.Id))
        {
            if (!Guid.TryParse(questionPayload.Id, out var parsedId))
                throw new ValidationException(QuestionIdMustBeUuidMessage);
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
            && !form.Files.GetFiles(PicturesField).Any())
            throw new ValidationException([new ValidationFailure("content", "Provide a stem or at least one picture")]);

        // Validate and read uploaded pictures
        var pictureFiles = form.Files.GetFiles(PicturesField);
        if (questionId == null)
            QuestionPresentation.Validate(contentPayload?.ContentFormat, contentPayload?.Content,
                contentPayload?.Options, contentPayload?.Sources, pictureFiles.Count);
        var pictureStreams = new List<(Stream stream, string fileName, string contentType)>();

        try
        {
            foreach (var file in pictureFiles)
            {
                var bytes = ImageValidationHelper.ReadAndValidate(file);

                var stream = new MemoryStream(bytes);
                var ext = Path.GetExtension(file.FileName);
                if (string.IsNullOrEmpty(ext)) ext = DefaultPictureExtension;
                var safeFileName = $"q_{Guid.NewGuid():N}{ext}";
                pictureStreams.Add((stream, safeFileName, file.ContentType));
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
                Width = questionPayload.Width,
                Height = questionPayload.Height,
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
                    if (pictureStreams.Count == 0) return null;
                    var paths = await ossService.UploadPicturesAsync(pictureStreams);
                    return paths.Count > 0 ? paths : null;
                }, pictureStreams.Count == 0 ? null : pictureStreams.Count);
                if (!updated)
                    throw new EntityNotFoundException("Question", questionPayload.Id!);
                resultId = entity.Id.ToString();
            }
            else
            {
                var uploadedPaths = pictureStreams.Count > 0
                    ? await ossService.UploadPicturesAsync(pictureStreams)
                    : new List<string>();
                var (created, _) = await service.AddAsync(
                    userId, entity, content, uploadedPaths, subject, grade);
                resultId = created.Id.ToString();
            }

            logger.LogInformation("Question uploaded: {QuestionId}", resultId);

            return Results.Ok(new { success = true, data = new { id = resultId } });
        }
        finally
        {
            foreach (var (stream, _, _) in pictureStreams)
            {
                stream.Dispose();
            }
        }
    }

    private static async Task<IResult> DeleteQuestion(
        Guid id,
        IQuestionService service,
        IOssQuestionService ossService,
        [FromServices] ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger(LoggerCategory);

        var existing = await service.GetAsync(id);
        if (existing == null)
            throw new EntityNotFoundException(QuestionResource, id.ToString());

        var picturePaths = string.IsNullOrEmpty(existing.Value.question.PicturePaths)
            ? new List<string>()
            : JsonSerializer.Deserialize<List<string>>(existing.Value.question.PicturePaths) ?? new List<string>();

        var deleted = await service.DeleteAsync(id);
        if (!deleted)
            throw new DomainException("Delete failed", "QUAESTURA_QUESTION_DELETE_FAILED", System.Net.HttpStatusCode.InternalServerError);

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
            dto.PicturePaths.Clear();
            dto.PicturePaths.AddRange(urls);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to generate presigned URLs for question {QuestionId}", dto.Id);
        }
    }
}
