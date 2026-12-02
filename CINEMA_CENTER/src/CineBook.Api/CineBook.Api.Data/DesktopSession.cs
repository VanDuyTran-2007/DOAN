namespace CineBook.Api.Data;

public sealed class DesktopSession
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public Guid UserVersion { get; set; }
    public string RefreshHash { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
}
