using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;

namespace Quaestura.Host.Authentication;

/// <summary>
/// The user-neutral antiforgery boundary of the hosted login. The framework's own
/// <see cref="IAntiforgery"/> binds every request token to the principal of the request that
/// minted it, so a pair fetched before the sign-in would stop validating once the same browser
/// holds a session, and a pair fetched while a session was live would stop validating after it
/// expires. The replaced client's boundary was deliberately user-neutral — the pair is bound to
/// the per-browser cookie binding alone, never against the principal any pipeline stage
/// presents. This wrapper evaluates the framework implementation against an anonymous principal
/// on both legs, keeping every cryptographic check (the cookie binding included) while removing
/// only the principal-binding dimension.
/// </summary>
public sealed class AdminUserNeutralAntiforgery(IAntiforgery framework) : IAntiforgery
{
    public AntiforgeryTokenSet GetAndStoreTokens(HttpContext context)
    {
        using var scope = new AnonymousPrincipalScope(context);
        return framework.GetAndStoreTokens(context);
    }

    public AntiforgeryTokenSet GetTokens(HttpContext context)
    {
        using var scope = new AnonymousPrincipalScope(context);
        return framework.GetTokens(context);
    }

    public async Task<bool> IsRequestValidAsync(HttpContext context)
    {
        using var scope = new AnonymousPrincipalScope(context);
        return await framework.IsRequestValidAsync(context);
    }

    public async Task ValidateRequestAsync(HttpContext context)
    {
        using var scope = new AnonymousPrincipalScope(context);
        await framework.ValidateRequestAsync(context);
    }

    public void SetCookieTokenAndHeader(HttpContext context)
    {
        using var scope = new AnonymousPrincipalScope(context);
        framework.SetCookieTokenAndHeader(context);
    }

    /// <summary>
    /// Evaluates one framework call against an anonymous principal and restores the
    /// request's own principal afterwards. Every method of this boundary wraps its call in
    /// the same scope, so the user-neutral evaluation is stated once.
    /// </summary>
    private sealed class AnonymousPrincipalScope : IDisposable
    {
        private readonly HttpContext _context;
        private readonly ClaimsPrincipal _original;

        internal AnonymousPrincipalScope(HttpContext context)
        {
            _context = context;
            _original = context.User;
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
        }

        public void Dispose() => _context.User = _original;
    }
}
