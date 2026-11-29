using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Olymp.WebApp.Services.Authentication;

public class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    public string? ApiKey { get; set; }
    public bool BearerToken { get; set; }
}

public class ApiKeyAuthenticationHandler(IOptionsMonitor<ApiKeyAuthenticationOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<ApiKeyAuthenticationOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var headerValues)
            || headerValues is not [string token])
            return Task.FromResult(AuthenticateResult.Fail("No API key"));

        if (Options.BearerToken)
        {
            if (!AuthenticationHeaderValue.TryParse(token, out var value)
                || !value.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
            token = value.Parameter ?? "";
        }
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(Options.ApiKey)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Options.ApiKey), Encoding.UTF8.GetBytes(token)))
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Options.BearerToken)
        {
            Response.Headers.WWWAuthenticate = "Bearer";
            Response.Headers.CacheControl = "no-store";
        }
        return base.HandleChallengeAsync(properties);
    }
}
