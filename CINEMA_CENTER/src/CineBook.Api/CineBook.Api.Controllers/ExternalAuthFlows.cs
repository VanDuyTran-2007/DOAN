using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace CineBook.Api.Controllers;

public sealed class ExternalAuthFlows : IDisposable
{
    private readonly MemoryCache _flows = new(new MemoryCacheOptions { SizeLimit = 512, CompactionPercentage = 0 });
    internal const string FlowKey = "cinebook-flow";

    internal Guid? Create(string provider, int port, string challenge, string? owner)
    {
        var id = Guid.NewGuid();
        _flows.Set(id, new Flow(provider, port, challenge, owner),
            new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
        return _flows.TryGetValue(id, out _) ? id : null;
    }

    internal string? Begin(Guid id)
    {
        if (!_flows.TryGetValue<Flow>(id, out var flow) || flow is null) return null;
        lock (flow)
        {
            if (flow.Started) return null;
            flow.Started = true;
            return flow.Provider;
        }
    }

    internal string? BrowserCallback(AuthenticationProperties? properties, ClaimsPrincipal? principal,
        ExternalAuthFailure? failure)
    {
        if (properties is null || !properties.Items.TryGetValue(FlowKey, out var key) ||
            !Guid.TryParseExact(key, "N", out var id) ||
            !_flows.TryGetValue<Flow>(id, out var flow) || flow is null) return null;

        lock (flow)
        {
            if (!flow.Started || flow.Profile is not null || flow.Failure is not null || flow.Consumed) return null;
            // A flow with port zero is read directly by WPF, so there is no browser redirect.
            var callback = flow.Port == 0 ? "" : $"http://127.0.0.1:{flow.Port}/cinebook-auth/?flow={id:N}";
            var subject = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (failure is not null || principal is null || subject is not { Length: > 0 and <= 255 })
            {
                flow.Failure = failure ?? ExternalAuthFailure.MissingIdentity;
                if (flow.Port == 0)
                    return callback;
                _flows.Remove(id);
                return callback + "&error=cancelled";
            }
            flow.Profile = new ExternalProfile(flow.Provider, subject, principal.FindFirstValue(ClaimTypes.Name),
                principal.FindFirstValue(ClaimTypes.Email));
            if (flow.Port == 0) return callback;
            flow.Code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            return callback + "&code=" + flow.Code;
        }
    }

    internal ExternalProfile? Redeem(Guid id, string? code, string verifier, string? owner,
        out bool pending, out ExternalAuthFailure? failure)
    {
        pending = false;
        failure = null;
        if (!_flows.TryGetValue<Flow>(id, out var flow) || flow is null) return null;
        lock (flow)
        {
            var proof = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            if ((flow.Owner is not null && flow.Owner != owner) || !FixedEquals(flow.Challenge, proof) || flow.Consumed)
                return null;
            if (flow.Port == 0)
            {
                if (code is not null) return null;
                if (flow.Failure is not null)
                {
                    failure = flow.Failure;
                    flow.Consumed = true;
                    _flows.Remove(id);
                    return null;
                }
                pending = flow.Profile is null;
            }
            else if (code is null || flow.Code is null || !FixedEquals(flow.Code, code))
                return null;
            if (flow.Profile is null) return null;

            var result = flow.Profile with { Owner = flow.Owner };
            flow.Consumed = true;
            _flows.Remove(id);
            return result;
        }
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    public void Dispose() => _flows.Dispose();

    private sealed class Flow(string provider, int port, string challenge, string? owner)
    {
        public string Provider { get; } = provider;
        public int Port { get; } = port;
        public string Challenge { get; } = challenge;
        public string? Owner { get; } = owner;
        public bool Started { get; set; }
        public ExternalAuthFailure? Failure { get; set; }
        public bool Consumed { get; set; }
        public string? Code { get; set; }
        public ExternalProfile? Profile { get; set; }
    }
}

internal enum ExternalAuthFailure
{
    AccessDenied,
    InvalidClient,
    InvalidScope,
    Correlation,
    MissingCode,
    TokenExchange,
    MissingIdentity,
    ProviderFailure
}

internal sealed record ExternalProfile(string Provider, string Subject, string? FullName, string? Email, string? Owner = null);
