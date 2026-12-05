namespace CineBook.Api.Data;

public class MovieCast
{
    public string MovieId { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}