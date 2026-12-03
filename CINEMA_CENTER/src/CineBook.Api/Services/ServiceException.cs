namespace CineBook.Api.Services;

internal sealed class ServiceException(int status, string message) : Exception(message)
{
    internal int Status { get; } = status;
}
