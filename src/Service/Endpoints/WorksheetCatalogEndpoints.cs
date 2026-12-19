using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Quaestura.Service.Endpoints;

public static class WorksheetCatalogEndpoints
{
    public static void MapWorksheetCatalog(this WebApplication app)
    {
        var catalog = app.MapGroup("/internal/v1/worksheet-catalog").AllowAnonymous();
        catalog.AddEndpointFilter(async (context, next) =>
        {
            var expected = app.Configuration["WorksheetCatalog:ReaderKey"];
            var supplied = context.HttpContext.Request.Headers["X-Worksheet-Reader"];
            if (string.IsNullOrWhiteSpace(expected) || supplied.Count != 1 ||
                !CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
                    SHA256.HashData(Encoding.UTF8.GetBytes(supplied.ToString()))))
                return Results.Unauthorized();
            return await next(context);
        });
        catalog.MapGet("/questions", QuestionEndpoints.SearchQuestions);
        catalog.MapPost("/questions/batch-get", QuestionEndpoints.BatchGetQuestions);
        catalog.MapPost("/questions/printable", QuestionEndpoints.PrintableAsync);
        catalog.MapGet("/tags", TagEndpoints.ListTags);
    }
}
