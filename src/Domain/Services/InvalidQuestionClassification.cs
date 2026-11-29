using System;
using Quaestura.Common.Constants;
using Quaestura.Database.Entity;

namespace Quaestura.Domain.Services;

public sealed class InvalidQuestionClassification : Exception
{
    private InvalidQuestionClassification(string message) : base(message) { }

    public static string SubjectMessage => $"subject must be between {SubjectConstants.MinValue} and {SubjectConstants.MaxValue}";
    public static string GradeMessage => $"grade must be between {GradeConstants.MinValue} and {GradeConstants.MaxValue}";

    public static InvalidQuestionClassification? Check(int subject, int grade, Question? original = null)
    {
        if (subject != original?.Subject && !SubjectConstants.IsValid(subject))
            return new InvalidQuestionClassification(SubjectMessage);
        if (grade != original?.Grade && !GradeConstants.IsValid(grade))
            return new InvalidQuestionClassification(GradeMessage);
        return null;
    }
}
