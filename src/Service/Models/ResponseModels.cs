using System.Collections.Generic;
using System.Linq;
using Quaestura.Domain.Services;
using Quaestura.Database.Entity;

namespace Quaestura.Service.Models;

/// <summary>
/// HTTP response DTOs for Question Catalog endpoints.
/// All field names use camelCase to align with HTTP/JSON conventions.
/// Timestamps are ISO 8601 UTC strings.
/// </summary>
public class QuestionResponse
{
    public string Id { get; set; } = string.Empty;
    public int Level { get; set; }
    public int Type { get; set; }
    public sealed record Picture(string Key, string Path, decimal PrintWidthMm);
    public List<Picture> Pictures { get; } = new();
    public decimal AnswerSpaceMm { get; set; }
    public List<string> PicturePaths { get; set; } = new();
    public string Content { get; set; } = string.Empty;
    public string ContentFormat { get; set; } = "plain";
    public string[] Sources { get; set; } = [];
    public string[] Options { get; set; } = [];
    public string CorrectAnswer { get; set; } = string.Empty;
    public string Analysis { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string? StudentId { get; set; }
    public int Subject { get; set; }
    public int Grade { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;

    internal static QuestionResponse From(Question entity, QuestionContent? content)
    {
        var dto = new QuestionResponse
        {
            Id = entity.Id.ToString(),
            Level = entity.Level,
            Type = entity.Type,
            AnswerSpaceMm = entity.AnswerSpaceMm ?? Question.DefaultAnswerSpace(entity.Type),
            UserId = entity.UserId,
            StudentId = entity.StudentId,
            Subject = entity.Subject,
            Grade = entity.Grade,
            CreatedAt = ResponseTimestamp.Format(entity.CreatedAt),
            UpdatedAt = ResponseTimestamp.Format(entity.UpdatedAt),
            Content = content?.Content ?? string.Empty,
            ContentFormat = content?.ContentFormat ?? "plain",
            Options = content?.Options ?? [],
            Sources = content?.Sources ?? [],
            CorrectAnswer = content?.CorrectAnswer ?? string.Empty,
            Analysis = content?.Analysis ?? string.Empty,
        };

        var pictures = QuestionPicture.Read(entity.PicturePaths);
        dto.Pictures.AddRange(pictures.Select((picture, i) =>
            new Picture(picture.Key(i), picture.Path, picture.PrintWidthMm)));
        dto.PicturePaths.AddRange(pictures.Select(p => p.Path));

        return dto;
    }
}

public class KnowledgeResponse
{
    public string Id { get; set; } = string.Empty;
    public string? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? CreatedBy { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public bool IsReferenced { get; set; }
    public int Subject { get; set; }
    public int Grade { get; set; }
    public string? UpdatedBy { get; set; }
    public string? UpdatedAt { get; set; }
}

public class QuestionKnowledgeResponse
{
    public string Id { get; set; } = string.Empty;
    public string QuestionId { get; set; } = string.Empty;
    public string KnowledgeId { get; set; } = string.Empty;
    public double Weight { get; set; }
    public int Subject { get; set; }
    public int Grade { get; set; }
}

public class TagResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Color { get; set; }
    public string? Description { get; set; }
    public string? CreatedBy { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public int UsageCount { get; set; }
}

public class QuestionTagResponse
{
    public string Id { get; set; } = string.Empty;
    public string QuestionId { get; set; } = string.Empty;
    public string TagId { get; set; } = string.Empty;
    public string? TagName { get; set; }
    public string? TagColor { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

public class AdminAuthCallbackResponse
{
    public List<string> Roles { get; set; } = new();
}
