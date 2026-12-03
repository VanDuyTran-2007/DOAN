using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CineBook.Api.Services;

public sealed class DemoCheckoutLinks(IDataProtectionProvider keys)
{
    private readonly ITimeLimitedDataProtector protector =
        keys.CreateProtector("CineBook.DemoCheckout.v1").ToTimeLimitedDataProtector();

    internal string Create(string userId, string bookingId, DateTimeOffset expiresAt) =>
        "/demo-checkout/" + protector.Protect(JsonSerializer.Serialize(new DemoCheckoutGrant(userId, bookingId)), expiresAt);

    internal DemoCheckoutGrant? Read(string token)
    {
        if (token.Length is < 1 or > 1024) return null;
        try { return JsonSerializer.Deserialize<DemoCheckoutGrant>(protector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { return null; }
    }
}

internal sealed record DemoCheckoutGrant(string UserId, string BookingId);
internal sealed record InvoiceLine(string Label, int Quantity, decimal UnitPrice);
internal sealed record DemoInvoice(string Code, string Status, decimal TotalAmount, DateTimeOffset ExpiresAt,
    string Movie, string Cinema, string Auditorium, DateTimeOffset StartTime, IReadOnlyList<InvoiceLine> Lines);
