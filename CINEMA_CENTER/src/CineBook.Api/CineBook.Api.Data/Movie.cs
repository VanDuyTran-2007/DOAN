using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;

namespace CineBook.Api.Data;

public class Movie
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string OriginalTitle { get; set; } = string.Empty;

    public string PosterUrl { get; set; } = string.Empty;

    public string BackdropUrl { get; set; } = string.Empty;

    public string TrailerUrl { get; set; } = string.Empty;

    public int DurationMinutes { get; set; }

    /// <summary>Khớp enum AgeRating phía App: "P", "K", "T13", "T16", "T18".</summary>
    public string AgeRating { get; set; } = "P";

    public DateOnly ReleaseDate { get; set; }

    public double Rating { get; set; }

    /// <summary>Khớp enum MovieStatus phía App: "NowShowing", "ComingSoon".</summary>
    public string Status { get; set; } = "NowShowing";

    public bool IsHot { get; set; }

    public string Description { get; set; } = string.Empty;

    public string Director { get; set; } = string.Empty;

    [NotMapped]
    public List<string> Genres { get; set; } = [];

    [NotMapped]
    public List<string> Cast { get; set; } = [];
}