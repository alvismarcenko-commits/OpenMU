// <copyright file="ReverseProxyAuthenticationService.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Web.AdminPanel.Auth;

using System.Security.Claims;
using System.Threading;
using Microsoft.AspNetCore.Http;
using MUnique.OpenMU.Persistence.AdminAuth;

/// <summary>
/// Answers the authentication requests of a reverse proxy, so that other web applications
/// behind the same proxy can rely on the admin panel login, e.g. Grafana in the distributed deployment.
/// </summary>
/// <remarks>
/// The proxy (e.g. nginx with <c>auth_request</c>) asks for every request of the other application,
/// passing the cookies of the original request. A successful answer contains the login name and the
/// most privileged role of the user in the headers <see cref="UserHeaderName"/> and <see cref="RoleHeaderName"/>.
/// It follows the access rule of the admin panel itself: in the initial setup mode, when no user exists yet,
/// the panel is reachable without a login - and so is everything which relies on this answer.
/// </remarks>
public class ReverseProxyAuthenticationService
{
    private readonly AdminUserAvailabilityService _userAvailability;
    private readonly AdminPrincipalValidator _principalValidator;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReverseProxyAuthenticationService"/> class.
    /// </summary>
    /// <param name="userAvailability">The user availability service.</param>
    /// <param name="principalValidator">The validator of the authenticated principals.</param>
    public ReverseProxyAuthenticationService(AdminUserAvailabilityService userAvailability, AdminPrincipalValidator principalValidator)
    {
        this._userAvailability = userAvailability;
        this._principalValidator = principalValidator;
    }

    /// <summary>
    /// Gets the name of the response header which contains the name of the authenticated user.
    /// </summary>
    public static string UserHeaderName => "X-OpenMU-User";

    /// <summary>
    /// Gets the name of the response header which contains the most privileged role of the authenticated user.
    /// </summary>
    public static string RoleHeaderName => "X-OpenMU-Role";

    /// <summary>
    /// Gets the name of the response header which contains the Grafana role for the most privileged role of the authenticated user.
    /// </summary>
    /// <remarks>
    /// It's meant for reverse proxies which can't map the <see cref="RoleHeaderName"/> to the Grafana role themselves, e.g. Traefik.
    /// </remarks>
    public static string GrafanaRoleHeaderName => "X-OpenMU-Grafana-Role";

    /// <summary>
    /// Gets the user name which is used in the initial setup mode, when no user exists yet.
    /// </summary>
    public static string SetupUserName => "setup";

    /// <summary>
    /// Gets the Grafana role (<c>Admin</c>, <c>Editor</c> or <c>Viewer</c>) for a role of the admin panel.
    /// </summary>
    /// <param name="role">The role of the admin panel.</param>
    /// <returns>The Grafana role.</returns>
    public static string GetGrafanaRole(string role)
    {
        if (role == AdminRoles.Administrator)
        {
            return "Admin";
        }

        if (role == AdminRoles.Operator)
        {
            return "Editor";
        }

        return "Viewer";
    }

    /// <summary>
    /// Gets the url of the login page, which returns to the originally requested url after the login.
    /// </summary>
    /// <param name="pathBase">The path base of the admin panel, e.g. empty or <c>/admin</c>.</param>
    /// <param name="forwardedUri">The originally requested path and query, which the reverse proxy passes in the <c>X-Forwarded-Uri</c> header.</param>
    /// <returns>The url of the login page.</returns>
    /// <remarks>
    /// The login page only accepts a return url which is relative to the admin panel, so it can't send the user to another site.
    /// </remarks>
    public static string GetLoginUrl(string pathBase, string? forwardedUri)
    {
        var loginUrl = pathBase.TrimEnd('/') + AdminAuthenticationDefaults.LoginPath;
        var requestedPath = forwardedUri?.TrimStart('/');
        if (string.IsNullOrEmpty(requestedPath))
        {
            return loginUrl;
        }

        var levelsUp = pathBase.Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
        var returnUrl = string.Concat(Enumerable.Repeat("../", levelsUp)) + requestedPath;
        return $"{loginUrl}?returnUrl={Uri.EscapeDataString(returnUrl)}";
    }

    /// <summary>
    /// Authenticates the principal of a request of the reverse proxy.
    /// </summary>
    /// <param name="principal">The principal, authenticated by the cookie of the original request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The answer for the reverse proxy.</returns>
    public async ValueTask<ReverseProxyAuthenticationResult> AuthenticateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        if (principal.Identity?.IsAuthenticated is not true && await this._userAvailability.IsSetupConfirmedAsync(cancellationToken).ConfigureAwait(false))
        {
            return new ReverseProxyAuthenticationResult(StatusCodes.Status204NoContent, SetupUserName, AdminRoles.Administrator);
        }

        if (!await this._principalValidator.IsValidAsync(principal, cancellationToken).ConfigureAwait(false))
        {
            return new ReverseProxyAuthenticationResult(StatusCodes.Status401Unauthorized);
        }

        if (AdminRoles.All.LastOrDefault(principal.IsInRole) is not { } role)
        {
            return new ReverseProxyAuthenticationResult(StatusCodes.Status403Forbidden);
        }

        return new ReverseProxyAuthenticationResult(StatusCodes.Status204NoContent, GetUserName(principal), role);
    }

    /// <summary>
    /// Gets a user name which can be transmitted in a header. Header values are restricted to ASCII,
    /// so the identifier of the user is used for any other name.
    /// </summary>
    private static string GetUserName(ClaimsPrincipal principal)
    {
        var name = principal.Identity?.Name;
        if (!string.IsNullOrWhiteSpace(name) && name.All(c => c is >= ' ' and <= '~'))
        {
            return name;
        }

        return principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
    }
}
