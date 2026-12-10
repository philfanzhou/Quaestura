using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

namespace Quaestura.Service.Endpoints;

/// <summary>
/// The shared paged-list answer of the catalog endpoints: every list response carries the same
/// success flag, item list and paging counters.
/// </summary>
internal static class PagedResponse
{
    /// <summary>
    /// Answers a paged list with the envelope the endpoints have always returned.
    /// </summary>
    internal static IResult Ok<T>(IEnumerable<T> data, int total, int page, int size, int totalPages)
    {
        return Results.Ok(new { success = true, data, total, page, size, totalPages });
    }
}
