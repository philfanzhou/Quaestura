using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Quaestura.Database;
using Quaestura.Common.Constants;
using Quaestura.Service.Models;
using ServiceMantle.Web.Http;

namespace Quaestura.Service.Endpoints;

/// <summary>Retired password entry and the independent SignaCore role callback.</summary>
public static class AdminAuthEndpoints
{
    public static WebApplication MapAdminAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/admin/auth").AllowAnonymous();
        // Metadata also selects the existing Bearer handler before the anonymous endpoint,
        // preventing the hosted-cookie antiforgery handler from reading retired form bodies.
        group.MapPost("/login", RetiredPasswordLogin)
            .WithMetadata(new RetiredPasswordLoginMetadata())
            .RequireServiceMantleSecurityResponseHeaders();
        group.MapPost("/callback", Callback).RequireServiceMantleSecurityResponseHeaders();
        var management = app.MapGroup("/admin/administrators")
            .RequireAuthorization(KnowledgeChangeEndpoints.ReviewPolicy)
            .RequireServiceMantleSecurityResponseHeaders();
        management.MapGet("/", ListAsync);
        management.MapPost("/", ChangeAsync);
        return app;
    }

    private static IResult RetiredPasswordLogin(HttpContext context)
    {
        context.TryGetServiceMantleCorrelationId(out var correlationId);
        return Results.Problem(statusCode: StatusCodes.Status410Gone,
            title: "Password sign-in is no longer available.",
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = "quaestura.auth.password_login_retired",
                ["quaesturaErrorCode"] = "QUAESTURA_PASSWORD_LOGIN_RETIRED",
                ["correlationId"] = correlationId
            });
    }

    public sealed record Change(Guid Revision, string UserId, bool Grant);

    private static async Task<IResult> ListAsync(HttpContext http, AdministratorStore store, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = http.User.FindFirst("sub")?.Value;
        var current = await store.ReadAsync(ct);
        return !string.IsNullOrWhiteSpace(actor) && (current.UserIds.Length == 0 || current.Includes(actor))
            ? Results.Ok(new { current.Revision, current.UserIds, Actor = actor }) : Results.StatusCode(403);
    }

    private static async Task<IResult> ChangeAsync(Change change, HttpContext http, AdministratorStore store, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = http.User.FindFirst("sub")?.Value;
        var current = await store.ReadAsync(ct);
        if (string.IsNullOrWhiteSpace(actor) || (current.UserIds.Length > 0 && !current.Includes(actor)))
            return Results.StatusCode(403);
        if (change.Revision != current.Revision) return Results.Conflict();
        var next = await store.ChangeAsync(current, actor, change.UserId, change.Grant, ct);
        return next is null ? Results.Conflict() : Results.Ok(new { next.Revision, next.UserIds, Actor = actor });
    }

    private static async Task<IResult> Callback(
        AdminAuthCallbackRequest? request,
        IAdministratorReader store, CancellationToken ct,
        ILoggerFactory loggerFactory)
    {
        var userId = request?.UserId;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Results.Ok(new AdminAuthCallbackResponse());
        }

        if ((await store.ReadAsync(ct)).Includes(userId))
        {
            // The callback is invoked by the identity service on behalf of an anonymous
            // issuance flow: the user identifier is personal data and is never logged.
            loggerFactory.CreateLogger(typeof(AdminAuthEndpoints))
                .LogInformation("Identity callback: granted the admin role to a whitelisted user");
            return Results.Ok(new AdminAuthCallbackResponse { Roles = { RoleConstants.Admin } });
        }

        return Results.Ok(new AdminAuthCallbackResponse());
    }
}

/// <summary>Marks only the mapped retired password POST; it does not exempt other writes.</summary>
public sealed class RetiredPasswordLoginMetadata { }
