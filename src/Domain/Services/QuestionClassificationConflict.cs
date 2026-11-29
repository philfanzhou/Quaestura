using System;
using System.Collections.Generic;

namespace Quaestura.Domain.Services;

public sealed record ConflictingKnowledgePoint(Guid Id, string Name, int? Subject, int? Grade);

public sealed class QuestionClassificationConflict(IReadOnlyList<ConflictingKnowledgePoint> points)
    : Exception("Bound knowledge points conflict with the requested subject or grade.")
{
    public IReadOnlyList<ConflictingKnowledgePoint> Points { get; } = points;
}
