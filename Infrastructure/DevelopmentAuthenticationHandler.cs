using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Banking_Multi_Agent_Assistant.Infrastructure;

public sealed class DevelopmentAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string DemoRoleHeader = "X-Assistant-Demo-Role";

    internal static bool IsLoopback(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        return address is not null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var reviewer = false;
        if (Request.Headers.TryGetValue(DemoRoleHeader, out var role))
        {
            if (!IsLoopback(Context) || role.Count != 1 || role[0] != "reviewer")
                return Task.FromResult(AuthenticateResult.Fail("The demo reviewer is available only on loopback."));
            reviewer = true;
        }

        var userId = reviewer ? "local-development-reviewer" : "local-development-user";
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim("oid", userId),
            new Claim("tid", "local-development-tenant"),
            new Claim(ClaimTypes.Name, reviewer ? "Demo reviewer" : "Demo requester"),
            new Claim("roles", "Assistant.Reviewer")
        };
        if (!reviewer) claims.Add(new Claim("roles", "Assistant.User"));
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
