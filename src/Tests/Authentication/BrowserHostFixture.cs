using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Xunit;
using Quaestura.Host.Authentication;

namespace Quaestura.Tests.Authentication;

// Opt-in Playwright process fixture: the product Host runs unchanged on Kestrel/5007.
// Fake-provider controls belong to this test server only, never to the product.
[Collection("Hosted login observability")]
public sealed class BrowserHostFixture
{
    [BrowserFixtureFact]
    public async Task ServeBrowserHost()
    {
        var webRoot = Environment.GetEnvironmentVariable("QUAESTURA_BROWSER_WEBROOT");
        Assert.False(string.IsNullOrEmpty(webRoot));
        Assert.True(File.Exists(Path.Combine(webRoot, "index.html")), "Build the frontend before browser tests.");
        using var authority = new HostedLoginTestAuthority { Origin = "http://127.0.0.1:5008" };
        using var rsa = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder(); names.AddIpAddress(IPAddress.Loopback); names.AddDnsName("localhost");
        certificateRequest.CertificateExtensions.Add(names.Build());
        using var generated = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows TLS needs a key container for the server credential. The imported test
        // key is removed on disposal and is never installed in a certificate store.
        using var certificate = OperatingSystem.IsWindows()
            ? X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet)
            : new X509Certificate2(generated);
        HostedLoginHarness StartHost()
        {
            var host = new HostedLoginHarness(authority: authority, realHttp: true, browserWebRoot: webRoot);
            host.Factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 5009, endpoint => endpoint.UseHttps(certificate)));
            host.Factory.StartServer();
            return host;
        }
        var harness = StartHost();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(authority.Origin);
        await using var provider = builder.Build();
        provider.MapGet("/fixture/mode", (HttpContext context) =>
        {
            harness.Clock.Reset();
            authority.Mode = context.Request.Query["signin"].ToString() is { Length: > 0 } mode ? mode : "admin";
            authority.LogoutMode = context.Request.Query["logout"].ToString() is { Length: > 0 } logout ? logout : "success";
            // The standard flow has no prepared-logout call; the historical logout-failure mode
            // is emulated by an authority whose Discovery publishes no end-session endpoint. The
            // handler caches Discovery, so the host restarts whenever this aspect flips.
            var failedLogout = authority.LogoutMode == "failed";
            if (failedLogout != authority.EndSessionUnavailable)
            {
                authority.EndSessionUnavailable = failedLogout;
                harness.Dispose();
                harness = StartHost();
            }
            else if (authority.Mode == "unreachable") { harness.Dispose(); harness = StartHost(); }
            return Results.Ok();
        });
        provider.MapGet("/fixture/status", () => Results.Json(new { sessionCookieName = AdminOidcConstants.SessionCookie, tickets = harness.Store.Count, exchanges = authority.Exchanges }));
        provider.MapGet("/fixture/expire", () => { harness.Clock.Advance(TimeSpan.FromMinutes(20)); return Results.Ok(); });
        provider.MapGet("/fixture/restart", () => { harness.Dispose(); harness = StartHost(); return Results.Ok(); });
        provider.MapGet("/fixture/stop", () => { stopped.TrySetResult(); return Results.Ok(); });
        provider.MapGet("/oauth2/authorize", (HttpContext context) =>
        {
            authority.Nonce = context.Request.Query["nonce"]!;
            authority.LastCodeChallenge = context.Request.Query["code_challenge"]!;
            // A fresh single-use authorization code, minted exactly like a real authority's.
            var fields = new Dictionary<string, string?> { [authority.Mode == "cancelled" ? "error" : "code"] = authority.Mode == "cancelled" ? "access_denied" : authority.IssueCode(), ["state"] = context.Request.Query["state"], ["iss"] = authority.Origin };
            return Results.Redirect(QueryHelpers.AddQueryString("https://127.0.0.1:5009/admin/auth/oidc/callback", fields));
        });
        // The standard RP-initiated end-session page: the consumer's end-session redirect lands
        // here (id_token_hint and post_logout_redirect_uri included), and the page hands the
        // browser straight back to the registered post-logout URI with the protected state
        // echoed unchanged.
        provider.MapGet("/oauth2/logout", (HttpContext context) =>
        {
            authority.LogoutState = context.Request.Query["state"].ToString();
            return Results.Redirect(QueryHelpers.AddQueryString("https://127.0.0.1:5009/admin/auth/oidc/logout/return", "state", authority.LogoutState));
        });
        provider.MapFallback(async context =>
        {
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), authority.Origin + context.Request.Path + context.Request.QueryString);
            if (context.Request.ContentLength is > 0) request.Content = new StreamContent(context.Request.Body);
            try
            {
                using var response = await authority.Forward(request, context.RequestAborted);
                context.Response.StatusCode = (int)response.StatusCode;
                context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
                await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            }
            catch (HttpRequestException) { context.Response.StatusCode = 503; }
        });
        await provider.StartAsync();
        try { await stopped.Task.WaitAsync(TimeSpan.FromMinutes(15)); }
        finally { harness.Dispose(); }
    }
}

internal sealed class BrowserFixtureFactAttribute : FactAttribute
{
    public BrowserFixtureFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("QUAESTURA_BROWSER_WEBROOT")))
        {
            Skip = "Process fixture is started by frontend npm test; browser assertions run there.";
        }
    }
}
