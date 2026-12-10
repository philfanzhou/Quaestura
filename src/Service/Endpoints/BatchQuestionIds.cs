using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;

namespace Quaestura.Service.Endpoints;

/// <summary>
/// The shared batch loop of the relation endpoints: every requested question id is parsed and
/// applied in the request order, and a malformed id stops the batch with the message both
/// endpoints answered before.
/// </summary>
internal static class BatchQuestionIds
{
    /// <summary>
    /// Applies the relation to every requested question and returns the number of relations
    /// that were created.
    /// </summary>
    internal static async Task<int> ApplyAsync(
        IEnumerable<string> questionIds,
        Func<Guid, Task<int>> apply)
    {
        var totalSuccess = 0;
        foreach (var questionId in questionIds)
        {
            if (!Guid.TryParse(questionId, out var parsedId))
            {
                throw new ValidationException($"Question id '{questionId}' is not a valid UUID");
            }

            totalSuccess += await apply(parsedId);
        }

        return totalSuccess;
    }
}
