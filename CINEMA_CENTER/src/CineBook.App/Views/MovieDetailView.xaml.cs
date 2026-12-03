using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CineBook.Models;
using CineBook.ViewModels;

namespace CineBook.Views;

public partial class MovieDetailView : UserControl
{
    private MovieDetailViewModel? _viewModel;
    private Movie? _displayedMovie;

    public MovieDetailView()
    {
        InitializeComponent();
        Loaded += (_, _) => BindViewModel();
        Unloaded += (_, _) => BindViewModel(active: false);
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded) BindViewModel();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || TrailerOverlay.Visibility != Visibility.Visible) return;
            CloseTrailer();
            e.Handled = true;
        };
    }

    private void BindViewModel(bool active = true)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnMovieChanged;
        _viewModel = active ? DataContext as MovieDetailViewModel : null;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnMovieChanged;
        ApplyMovie();
    }

    private void OnMovieChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MovieDetailViewModel.Movie)) ApplyMovie();
    }

    private void ApplyMovie()
    {
        var movie = _viewModel?.Movie;
        if (ReferenceEquals(movie, _displayedMovie)) return;
        _displayedMovie = movie;
        Ambient.ShowMovie(movie);
        CloseTrailer();
        if (movie is not null && _viewModel?.PlayTrailerOnOpen == true)
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (IsLoaded && ReferenceEquals(movie, _displayedMovie)) OpenTrailer();
            }, DispatcherPriority.Loaded);
    }

    private void OnOpenTrailer(object sender, RoutedEventArgs e) => OpenTrailer();

    private void OnCloseTrailer(object sender, RoutedEventArgs e)
    {
        CloseTrailer();
        TrailerButton.Focus();
    }

    private void OpenTrailer()
    {
        if (_displayedMovie is not { } movie) return;
        Page.IsEnabled = false; // không cho Tab ra phần trang bị che
        TrailerOverlay.Visibility = Visibility.Visible;
        Trailer.Prepare(movie);
        Trailer.Play();
        CloseTrailerButton.Focus();
    }

    private void CloseTrailer()
    {
        Trailer.Release();
        TrailerOverlay.Visibility = Visibility.Collapsed;
        Page.IsEnabled = true;
    }

    private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Khung 16:9 lớn nhất còn chừa chỗ cho nút Đóng và lề.
        var width = Math.Max(320, Math.Min(Math.Min(1100, e.NewSize.Width - 80), (e.NewSize.Height - 130) * 16 / 9));
        Trailer.Width = width;
        Trailer.Height = width * 9 / 16;
    }
}
