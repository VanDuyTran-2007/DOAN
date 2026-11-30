using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.WebUtilities;

namespace CineBook.Api.Controllers;

internal static class ExternalOAuthConfiguration
{
    internal static void AddCineBookProviders(this AuthenticationBuilder auth, IConfiguration configuration)
    {
        var google = configuration.GetSection("Authentication:Google");
        if (!string.IsNullOrWhiteSpace(google["ClientId"]) && !string.IsNullOrWhiteSpace(google["ClientSecret"]))
        {
            auth.AddGoogle(options =>
            {
                options.ClientId = google["ClientId"]!;
                options.ClientSecret = google["ClientSecret"]!;
                Configure(options);
                options.Events.OnCreatingTicket = context =>
                {
                    var emailVerified = (context.User.TryGetProperty("verified_email", out var verified) ||
                        context.User.TryGetProperty("email_verified", out verified)) &&
                        verified.ValueKind == JsonValueKind.True;
                    if (!emailVerified)
                    {
                        foreach (var email in context.Identity!.FindAll(ClaimTypes.Email).ToArray())
                            context.Identity.RemoveClaim(email);
                    }
                    return Task.CompletedTask;
                };
            });
        }

        var facebook = configuration.GetSection("Authentication:Facebook");
        if (!string.IsNullOrWhiteSpace(facebook["AppId"]) && !string.IsNullOrWhiteSpace(facebook["AppSecret"]))
        {
            auth.AddFacebook(options =>
            {
                options.AppId = facebook["AppId"]!;
                options.AppSecret = facebook["AppSecret"]!;
                options.Scope.Add("email");
                options.Fields.Add("email");
                // Facebook returns through a top-level GET to the callback URL.
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                Configure(options);
                options.CorrelationCookie.MaxAge = options.RemoteAuthenticationTimeout;
            });
        }
    }

    private static void Configure(OAuthOptions options)
    {
        options.SaveTokens = false;
        options.RemoteAuthenticationTimeout = TimeSpan.FromMinutes(5);
        options.Events.OnTicketReceived = context => CompleteAsync(context.HttpContext, context.Properties,
            context.Principal, context.Scheme.Name,
            context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 and <= 255 }
                ? null : ExternalAuthFailure.MissingIdentity, context.HandleResponse);
        options.Events.OnRemoteFailure = context =>
        {
            var failure = ClassifyFailure(context.Failure);
            var request = context.Request;
            // A background fetch can omit the correlation cookie and arrive before the real navigation.
            if (context.Scheme.Name == "Facebook" && failure == ExternalAuthFailure.Correlation &&
                (request.Headers["Sec-Fetch-Dest"] == "empty" ||
                 request.Headers["Sec-Fetch-Mode"].ToString() is "cors" or "no-cors" or "same-origin"))
            {
                context.HandleResponse();
                context.Response.Headers.CacheControl = "no-store";
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("CineBook.OAuth")
                    .LogInformation("Ignored Facebook background callback with missing or invalid correlation cookie.");
                return Task.CompletedTask;
            }

            if (context.Scheme.Name == "Facebook" && failure == ExternalAuthFailure.Correlation)
            {
                LogFacebookCorrelationFailure(context, options);
                if (context.Properties?.Items.ContainsKey(ExternalAuthFlows.FlowKey) == true &&
                    HttpMethods.IsGet(request.Method) && !request.Query.ContainsKey("cinebook_retry"))
                    return RetryFacebookCallbackAsync(context);
            }

            return CompleteAsync(context.HttpContext, context.Properties, null, context.Scheme.Name,
                failure, context.HandleResponse);
        };
        options.Events.OnAccessDenied = context => CompleteAsync(context.HttpContext, context.Properties,
            null, context.Scheme.Name, ExternalAuthFailure.AccessDenied, context.HandleResponse);
    }

    private static Task RetryFacebookCallbackAsync(RemoteFailureContext context)
    {
        context.HandleResponse();
        var request = context.Request;
        var retryUrl = QueryHelpers.AddQueryString(
            request.PathBase.Add(request.Path).ToUriComponent() + request.QueryString.ToUriComponent(),
            "cinebook_retry", "1");
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Content-Security-Policy"] =
            $"default-src 'none'; script-src 'nonce-{nonce}'; base-uri 'none'; frame-ancestors 'none'";
        response.ContentType = "text/html; charset=utf-8";
        // A document on the API origin can retry as a same-origin navigation. The handler still checks the cookie.
        return response.WriteAsync($"""
            <!doctype html>
            <html lang="en">
            <meta charset="utf-8">
            <title>Completing CineBook sign-in</title>
            <p>Completing CineBook sign-in…</p>
            <a id="retry" href="{WebUtility.HtmlEncode(retryUrl)}">Continue if this page does not advance</a>
            <script nonce="{nonce}">location.replace(document.getElementById('retry').href);</script>
            </html>
            """);
    }

    private static void LogFacebookCorrelationFailure(RemoteFailureContext context, OAuthOptions options)
    {
        var request = context.Request;
        var cookieHeader = request.Headers.Cookie;
        // ASP.NET removes .xsrf from the callback properties during validation.
        // Read the protected state again only to identify the expected cookie for diagnostics.
        var state = options.StateDataFormat.Unprotect(request.Query["state"].ToString());
        var hasExpectedName = state?.Items.TryGetValue(".xsrf", out var nonce) == true &&
            !string.IsNullOrEmpty(nonce);
        var expectedName = hasExpectedName ? options.CorrelationCookie.Name + state!.Items[".xsrf"] : null;
        var expectedInHeader = expectedName is not null && cookieHeader.Any(line => line is not null &&
            line.Split(';', StringSplitOptions.TrimEntries)
                .Any(part => part.StartsWith(expectedName + "=", StringComparison.Ordinal)));
        var expectedParsed = expectedName is not null && request.Cookies.TryGetValue(expectedName, out var value) &&
            !string.IsNullOrEmpty(value);

        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("CineBook.OAuth")
            .LogWarning("Facebook cookie diagnostics: Document={Document} CookieHeader={CookieHeader} " +
                "ExpectedName={ExpectedName} InHeader={InHeader} Parsed={Parsed}",
                request.Headers["Sec-Fetch-Dest"] == "document" && request.Headers["Sec-Fetch-Mode"] == "navigate",
                cookieHeader.Count > 0, hasExpectedName, expectedInHeader, expectedParsed);
    }

    private static ExternalAuthFailure ClassifyFailure(Exception? exception)
    {
        return (exception?.Data["error"] as string) switch
        {
            "access_denied" => ExternalAuthFailure.AccessDenied,
            "invalid_client" or "unauthorized_client" => ExternalAuthFailure.InvalidClient,
            "invalid_scope" => ExternalAuthFailure.InvalidScope,
            "invalid_grant" => ExternalAuthFailure.TokenExchange,
            _ => exception switch
            {
                AuthenticationFailureException { Message: "Correlation failed." } => ExternalAuthFailure.Correlation,
                AuthenticationFailureException { Message: "Code was not found." } => ExternalAuthFailure.MissingCode,
                AuthenticationFailureException failure when failure.Message == "Failed to retrieve access token." ||
                    failure.Message.StartsWith("OAuth token endpoint failure: Status: ", StringComparison.Ordinal)
                    => ExternalAuthFailure.TokenExchange,
                _ => ExternalAuthFailure.ProviderFailure
            }
        };
    }

    private static Task CompleteAsync(HttpContext context, AuthenticationProperties? properties,
        ClaimsPrincipal? principal, string provider, ExternalAuthFailure? failure, Action handle)
    {
        handle();
        var flows = context.RequestServices.GetRequiredService<ExternalAuthFlows>();
        var callback = flows.BrowserCallback(properties, principal, failure);
        if (failure is not null)
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("CineBook.OAuth");
            logger.LogWarning("OAuth callback failed for {Provider}: {Reason}. Flow recorded: {FlowRecorded}",
                provider, failure, callback is not null);
        }
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        if (callback is not null)
        {
            if (callback.Length == 0)
            {
                context.Response.ContentType = "text/plain; charset=utf-8";
                return context.Response.WriteAsync(failure is null
                    ? "Return to CineBook to see your sign-in result. You can close this tab."
                    : "Sign-in could not be completed. Return to CineBook for details. You can close this tab.");
            }
            context.Response.Redirect(callback);
            return Task.CompletedTask;
        }
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync("This sign-in request could not be completed. Return to CineBook and try signing in again.");
    }
}
