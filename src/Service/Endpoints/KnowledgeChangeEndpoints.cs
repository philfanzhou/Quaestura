using System;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Quaestura.Common.Authentication;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Quaestura.Service.Middleware;

namespace Quaestura.Service.Endpoints;

public static class KnowledgeChangeEndpoints
{
    public const string ReviewPolicy = "KnowledgeReview";
    private const int PageSize = 20;

    /// <summary>The proposed name length the endpoint accepts.</summary>
    private const int MaxNameLength = 255;

    /// <summary>The rejection reason length the endpoint accepts.</summary>
    private const int MaxRejectionReasonLength = 1000;

    public static void MapKnowledgeChangeEndpoints(this WebApplication app)
    {
        app.MapPost("/admin/knowledges/{id:guid}/change-requests", Submit);
        var group = app.MapGroup("/admin/knowledge-change-requests");
        group.MapGet("/{id:guid}", GetOwn);
        group.MapGet("/", Pending).RequireAuthorization(ReviewPolicy);
        group.MapPost("/{id:guid}/approve", Approve).RequireAuthorization(ReviewPolicy);
        group.MapPost("/{id:guid}/reject", Reject).RequireAuthorization(ReviewPolicy);
    }

    private static async Task<IResult> Submit(Guid id, JsonElement body, ClaimsPrincipal user, KnowledgeChanges service)
    {
        if (body.ValueKind != JsonValueKind.Object)
            throw Invalid("request", "Expected an object with a name or description.");

        string? name = null, description = null;
        bool hasDescription = false;
        foreach (var field in body.EnumerateObject())
        {
            switch (field.Name)
            {
                case "name" when name == null && field.Value.ValueKind == JsonValueKind.String:
                    name = field.Value.GetString()!.Trim();
                    if (name.Length is 0 or > MaxNameLength)
                        throw Invalid("name", $"Name must contain 1 to {MaxNameLength} characters.");
                    break;
                case "description" when !hasDescription && field.Value.ValueKind is JsonValueKind.Null or JsonValueKind.String:
                    hasDescription = true;
                    description = field.Value.GetString();
                    break;
                default:
                    throw Invalid("request", "Only name (string) and description (string or null) are accepted, each once.");
            }
        }
        var (ownerKey, caller) = Owner(user);
        var (result, request) = await service.SubmitAsync(id, ownerKey, caller, name, hasDescription, description);
        if (result == ChangeResult.NotFound) throw new EntityNotFoundException("Knowledge", id.ToString());
        if (result == ChangeResult.NotReferenced)
            throw new BusinessPreconditionException("Edit this unreferenced point directly.", "QUAESTURA_KNOWLEDGE_NOT_REFERENCED");
        if (result == ChangeResult.NoChanges) throw Invalid("request", "Provide at least one changed field.");

        return Results.Created($"/admin/knowledge-change-requests/{request!.Id}", new { success = true, data = Receipt(request) });
    }

    private static (string Key, string Caller) Owner(ClaimsPrincipal user)
    {
        var client = user.FindFirst("client_id") ?? user.FindFirst("azp")
            ?? user.FindFirst("http://schemas.microsoft.com/identity/claims/azp");
        var identity = client ?? user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub");
        var caller = identity?.Value;
        // The hosted OIDC handler removes the standalone iss claim after admission. The
        // authenticated subject claim still carries the issuer from the validated ID token.
        var issuer = user.FindFirst("iss")?.Value ?? identity?.Issuer;
        if (string.IsNullOrWhiteSpace(caller) || string.IsNullOrWhiteSpace(issuer) || issuer == ClaimsIdentity.DefaultIssuer)
            throw new ForbiddenException("The calling identity is incomplete.", "QUAESTURA_CHANGE_OWNER_REQUIRED");
        return (JsonSerializer.Serialize(new[] { issuer, client == null ? "subject" : "client", caller }), caller);
    }

    private static async Task<IResult> GetOwn(Guid id, ClaimsPrincipal user, KnowledgeChanges service)
    {
        var request = await service.GetOwnAsync(id, Owner(user).Key)
            ?? throw new EntityNotFoundException("KnowledgeChange", id.ToString());
        return Results.Ok(new { success = true, data = Receipt(request) });
    }

    private static object Receipt(KnowledgeChange change) => new
    {
        change.Id, change.KnowledgeId, change.OriginalName, change.OriginalDescription,
        change.ProposedName, change.ProposedDescription, change.Status, change.SubmittedAt,
        change.SubmittedBy, change.ReviewedAt, change.ReviewNote
    };

    private static async Task<IResult> Pending(KnowledgeChanges service, int page = 1)
    {
        if (page < 1 || page > int.MaxValue / PageSize) throw Invalid("page", "Page is out of range.");
        var rows = await service.PendingAsync((page - 1) * PageSize, PageSize + 1);
        return Results.Ok(new
        {
            success = true, hasMore = rows.Count > PageSize,
            data = rows.Take(PageSize).Select(row => new
            {
                request = Receipt(row.Request), row.CurrentName, row.CurrentDescription, row.ReferenceCount, row.IsStale
            })
        });
    }

    private static Task<IResult> Approve(Guid id, ClaimsPrincipal user, KnowledgeChanges service) =>
        Decide(id, true, null, user, service);

    public sealed record Rejection(string? Reason);

    private static Task<IResult> Reject(Guid id, Rejection body, ClaimsPrincipal user, KnowledgeChanges service)
    {
        var reason = body.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxRejectionReasonLength)
            throw Invalid("reason", $"Provide a rejection reason of up to {MaxRejectionReasonLength} characters.");
        return Decide(id, false, reason, user, service);
    }

    private static async Task<IResult> Decide(Guid id, bool approve, string? reason, ClaimsPrincipal user, KnowledgeChanges service)
    {
        var result = await service.ReviewAsync(id, approve, user.GetRequiredUserId(), reason);
        return result switch
        {
            ChangeResult.Saved => Results.Ok(new { success = true, data = new { id, status = approve ? "approved" : "rejected" } }),
            ChangeResult.NotFound => throw new EntityNotFoundException("KnowledgeChange", id.ToString()),
            ChangeResult.Stale => throw Conflict("QUAESTURA_CHANGE_STALE"),
            ChangeResult.DuplicateName => throw Conflict("QUAESTURA_KNOWLEDGE_DUPLICATE"),
            ChangeResult.Conflict => throw Conflict("QUAESTURA_CHANGE_CONFLICT"),
            _ => throw new InvalidOperationException("Unexpected review result.")
        };
    }

    private static ValidationException Invalid(string field, string message) =>
        new(new[] { new ValidationFailure(field, message) });

    private static DomainException Conflict(string code) =>
        new("The request conflicts with the current state.", code, HttpStatusCode.Conflict);
}
