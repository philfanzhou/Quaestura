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
        const string prefix = "/internal/v1/worksheet-catalog";
        app.MapPost(prefix + "/questions/print-layout", PrintLayoutEndpoint.ApplyAsync)
            .AllowAnonymous()
            .AddEndpointFilter(async (context, next) =>
            {
                var key = app.Configuration["WorksheetCatalog:LayoutKey"];
                if (key is not { Length: >= 32 } || string.IsNullOrWhiteSpace(key) ||
                    key == app.Configuration["WorksheetCatalog:ReaderKey"] ||
                    !Matches(context.HttpContext, "X-Worksheet-Layout", key))
                    return Results.Unauthorized();
                return await next(context);
            });
        var catalog = app.MapGroup(prefix).AllowAnonymous();
        catalog.AddEndpointFilter(async (context, next) =>
        {
            var expected = app.Configuration["WorksheetCatalog:ReaderKey"];
            if (string.IsNullOrWhiteSpace(expected) || !Matches(context.HttpContext, "X-Worksheet-Reader", expected))
                return Results.Unauthorized();
            return await next(context);
        });
        catalog.MapGet("/questions", QuestionEndpoints.SearchQuestions);
        catalog.MapPost("/questions/batch-get", QuestionEndpoints.BatchGetQuestions);
        catalog.MapPost("/questions/printable", QuestionEndpoints.PrintableAsync);
        catalog.MapGet("/tags", TagEndpoints.ListTags);
    }

    private static bool Matches(HttpContext context, string header, string expected)
    {
        var supplied = context.Request.Headers[header];
        return supplied.Count == 1 && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied.ToString())));
    }
}
