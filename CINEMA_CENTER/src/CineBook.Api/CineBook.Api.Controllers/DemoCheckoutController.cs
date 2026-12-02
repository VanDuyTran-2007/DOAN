using System.Globalization;
using System.Text.Encodings.Web;
using CineBook.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CineBook.Api.Controllers;

[AllowAnonymous]
[Route("demo-checkout")]
public sealed class DemoCheckoutController(ReservationService reservations, DemoCheckoutLinks links,
    IConfiguration configuration) : ControllerBase
{
    [HttpGet("{token}")]
    public async Task<IActionResult> Invoice(string token, CancellationToken ct)
    {
        if (!Enabled) return NotFound();
        if (links.Read(token) is not { } grant) return InvalidLink();
        var invoice = await reservations.GetDemoInvoiceAsync(grant.UserId, grant.BookingId, ct);
        return Page("Hóa đơn CineBook", RenderInvoice(invoice));
    }

    [HttpPost("{token}")]
    public async Task<IActionResult> Pay(string token, CancellationToken ct)
    {
        if (!Enabled) return NotFound();
        if (links.Read(token) is not { } grant) return InvalidLink();
        try { await reservations.PayDemoAsync(grant.UserId, grant.BookingId, ct); }
        catch (ServiceException ex) when (ex.Status == 409)
        {
            return Page("Đơn đã hết hạn", $"<p>{Encode(ex.Message)}</p><p>Hãy quay về CineBook để đặt lại.</p>", 409);
        }
        // A browser refresh after payment performs a GET and shows the stored result.
        Response.Headers.Location = Request.Path.Value;
        SetPrivateHeaders();
        return StatusCode(StatusCodes.Status303SeeOther);
    }

    [HttpGet("return")]
    public IActionResult Leave() => Page("Quay về CineBook",
        "<p>Bạn có thể đóng trang này và tiếp tục trên máy tính. Nếu đơn còn chờ thanh toán, hãy quét lại QR trước khi hết giờ giữ ghế.</p>");

    private bool Enabled => configuration.GetValue<bool>("CineBook:EnableDemoPayments");

    private IActionResult InvalidLink() => Page("Liên kết đã hết hạn",
        "<p>Liên kết thanh toán không còn hiệu lực. Hãy kiểm tra trạng thái đơn trên CineBook.</p>", 410);

    private static string RenderInvoice(DemoInvoice invoice)
    {
        var rows = string.Concat(invoice.Lines.Select(line =>
            $"<tr><td>{Encode(line.Label)} × {line.Quantity}</td><td>{Money(line.UnitPrice * line.Quantity)}</td></tr>"));
        var discount = invoice.Lines.Sum(line => line.UnitPrice * line.Quantity) - invoice.TotalAmount;
        if (discount > 0) rows += $"<tr><td>Ưu đãi</td><td>−{Money(discount)}</td></tr>";
        var status = invoice.Status switch
        {
            "Paid" => "<p class=\"paid\">Đã thanh toán mô phỏng. Vé đã được lưu trong CineBook.</p>",
            "Pending" => $"<p>Chờ thanh toán · Giữ đến {invoice.ExpiresAt.ToOffset(TimeSpan.FromHours(7)):HH:mm:ss} (giờ Việt Nam)</p>",
            _ => "<p>Đơn đã hết hạn hoặc ghế đã được nhả.</p>"
        };
        var action = invoice.Status == "Pending" ? "<button type=\"submit\">Thanh toán</button>" : "";
        return $"""
            <p class="code">Mã đơn {Encode(invoice.Code)}</p>
            <h2>{Encode(invoice.Movie)}</h2>
            <p>{Encode(invoice.Cinema)} · {Encode(invoice.Auditorium)}<br>{invoice.StartTime:HH:mm dd/MM/yyyy}</p>
            <table aria-label="Chi tiết hóa đơn"><tbody>{rows}</tbody></table>
            <div class="total"><span>Tổng thanh toán</span><strong>{Money(invoice.TotalAmount)}</strong></div>
            {status}
            <form method="post">{action}<a href="/demo-checkout/return">Quay lại</a></form>
            """;
    }

    private IActionResult Page(string title, string body, int statusCode = 200)
    {
        SetPrivateHeaders();
        return new ContentResult
        {
            StatusCode = statusCode,
            ContentType = "text/html; charset=utf-8",
            Content = $$"""
                <!doctype html>
                <html lang="vi"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                <title>{{Encode(title)}}</title>
                <style>
                *{box-sizing:border-box}body{background:#0b1426;color:#f4f6fb;font:16px/1.55 system-ui,sans-serif;margin:0;padding:16px}
                main{max-width:520px;margin:clamp(10px,7vh,56px) auto;background:#14223d;border:1px solid #35445f;border-radius:16px;padding:clamp(16px,5vw,30px)}
                h1{font-size:1.65rem;margin:.55rem 0}h2{font-size:1.2rem;margin:.6rem 0}p{color:#c8d4e6}.code,.paid{color:#9ff2c9}
                table{width:100%;border-collapse:collapse}td{padding:8px 0;border-bottom:1px solid #35445f}td:last-child{text-align:right;white-space:nowrap}
                .total{display:flex;justify-content:space-between;align-items:center;gap:12px;margin-top:14px}.total strong{color:#ffe2a1;font-size:1.25rem}
                form{display:grid;gap:10px}button,a{border-radius:8px;padding:11px 14px;text-align:center;font:inherit;font-weight:650}
                button{border:0;background:#a73159;color:white;cursor:pointer}a{color:#f4f6fb;border:1px solid #65738b;text-decoration:none}
                </style></head><body><main>
                <small>CINEBOOK · THANH TOÁN MÔ PHỎNG</small>
                <h1>{{Encode(title)}}</h1><p>Giao dịch demo không chuyển tiền.</p>
                {{body}}
                </main></body></html>
                """
        };
    }

    private void SetPrivateHeaders()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    }

    private static string Encode(string value) => HtmlEncoder.Default.Encode(value);
    private static string Money(decimal amount) => amount.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " ₫";
}
