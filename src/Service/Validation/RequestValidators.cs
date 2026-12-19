using System;
using FluentValidation;
using Quaestura.Common.Constants;
using Quaestura.Domain.Services;
using Quaestura.Service.Models;

namespace Quaestura.Service.Validation;

public class CreateQuestionRequestValidator : AbstractValidator<CreateQuestionRequest>
{
    public CreateQuestionRequestValidator()
    {
        RuleFor(x => x.Level)
            .GreaterThanOrEqualTo(0).WithMessage("Level must not be negative");

        RuleFor(x => x.AnswerSpaceMm).GreaterThanOrEqualTo(0m);

        RuleFor(x => x.Type)
            .GreaterThanOrEqualTo(0).WithMessage("Type must not be negative");
    }
}

public class CreateKnowledgeRequestValidator : AbstractValidator<CreateKnowledgeRequest>
{
    public CreateKnowledgeRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required");

        RuleFor(x => x.ParentId)
            .Must(id => string.IsNullOrWhiteSpace(id) || Guid.TryParse(id, out _))
            .WithMessage("parentId must be a valid UUID");

        When(x => x.Subject.HasValue, () =>
        {
            RuleFor(x => x.Subject!.Value)
                .GreaterThan(0).WithMessage("Subject must be greater than 0 when provided");
        });

        When(x => x.Grade.HasValue, () =>
        {
            RuleFor(x => x.Grade!.Value)
                .GreaterThan(0).WithMessage("Grade must be greater than 0 when provided");
        });
    }
}

public class BatchTagKnowledgeRequestValidator : AbstractValidator<BatchTagKnowledgeRequest>
{
    public BatchTagKnowledgeRequestValidator()
    {
        RuleFor(x => x.QuestionIds)
            .NotEmpty().WithMessage("At least one question id is required");

        RuleFor(x => x.KnowledgeId)
            .NotEmpty().WithMessage("KnowledgeId is required");

        RuleFor(x => x.Subject)
            .Must(SubjectConstants.IsValid).WithMessage(InvalidQuestionClassification.SubjectMessage);

        RuleFor(x => x.Grade)
            .Must(GradeConstants.IsValid).WithMessage(InvalidQuestionClassification.GradeMessage);
    }
}

public class CreateTagRequestValidator : AbstractValidator<CreateTagRequest>
{
    /// <summary>The tag name length the validator accepts.</summary>
    private const int MaxNameLength = 100;

    /// <summary>The number of hex digits a color value carries (the <c>#RRGGBB</c> form).</summary>
    private const int HexColorLength = 6;

    public CreateTagRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required")
            .MaximumLength(MaxNameLength).WithMessage($"Name must not exceed {MaxNameLength} characters");

        When(x => !string.IsNullOrEmpty(x.Color), () =>
        {
            RuleFor(x => x.Color!)
                .Matches($"^#[0-9A-Fa-f]{{{HexColorLength}}}$")
                .WithMessage("Color must be a valid HEX color (e.g., #FF6B6B)");
        });
    }
}

public class BatchTagQuestionRequestValidator : AbstractValidator<BatchTagQuestionRequest>
{
    public BatchTagQuestionRequestValidator()
    {
        RuleFor(x => x.QuestionIds)
            .NotEmpty().WithMessage("At least one question id is required");

        RuleFor(x => x.TagIds)
            .NotEmpty().WithMessage("At least one tag id is required");
    }
}
