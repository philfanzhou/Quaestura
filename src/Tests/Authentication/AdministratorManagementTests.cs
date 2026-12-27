using System.Net;
using System.Net.Http.Json;
using Quaestura.Database;
using Xunit;

namespace Quaestura.Tests.Authentication;

public sealed class AdministratorManagementTests
{
    [Fact]
    public async Task BrowserSessionAndCsrfRequired_AndCallbackTracksMembership()
    {
        using var host = new HostedLoginHarness();
        const string path = "/admin/administrators";
        const string subject = HostedLoginTestAuthority.Subject;
        using var denied = await host.Bearer(HttpMethod.Get, path, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var admin = await host.SignedIn();
        using var list = await host.Send(HttpMethod.Get, path, admin);
        var before = await list.Content.ReadFromJsonAsync<AdministratorRoster>();
        Assert.NotNull(before);
        var add = new { before.Revision, userId = subject, grant = true };
        using var missing = await host.Send(HttpMethod.Post, path, new BrowserSession(admin.Cookie, null), add);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        using var added = await host.Send(HttpMethod.Post, path, admin, add);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var current = await added.Content.ReadFromJsonAsync<AdministratorRoster>();
        Assert.NotNull(current);
        using var stale = await host.Send(HttpMethod.Post, path, admin, add);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var removeLast = await host.Send(HttpMethod.Post, path, admin,
            new { current.Revision, userId = subject, grant = false });
        Assert.Equal(HttpStatusCode.Conflict, removeLast.StatusCode);
        using var callback = await host.Client.PostAsJsonAsync("/admin/auth/callback", new { user_id = subject });
        Assert.Contains("\"admin\"", await callback.Content.ReadAsStringAsync());
    }
}
