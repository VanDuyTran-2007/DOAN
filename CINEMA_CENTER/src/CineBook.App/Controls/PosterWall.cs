using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CineBook.Converters;
using CineBook.Models;

namespace CineBook.Controls;

/// <summary>Tường poster nghiêng: các cột trôi ngược chiều nhau thành chuyển động chéo, lặp liền mạch.</summary>
public class PosterWall : FrameworkElement
{
    private const double PosterWidth = 150, PosterHeight = 225, Gutter = 16;
    private const double CellWidth = PosterWidth + Gutter, CellHeight = PosterHeight + Gutter;
    private const double Tilt = -14;
    private const double PixelsPerSecond = 28;
    private static readonly double Angle = Math.Abs(Tilt) * Math.PI / 180;
    private Brush[] _posters = [];
    private readonly ContainerVisual _wall = new();
    private INotifyCollectionChanged? _observedMovies;

    public static readonly DependencyProperty MoviesProperty = DependencyProperty.Register(
        nameof(Movies), typeof(IEnumerable<Movie>), typeof(PosterWall),
        new PropertyMetadata(null, (wall, _) =>
        {
            var posterWall = (PosterWall)wall;
            if (posterWall.IsLoaded) posterWall.RefreshMovies();
        }));

    public IEnumerable<Movie>? Movies
    {
        get => (IEnumerable<Movie>?)GetValue(MoviesProperty);
        set => SetValue(MoviesProperty, value);
    }

    public PosterWall()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        AddVisualChild(_wall);
        Loaded += (_, _) => RefreshMovies();
        Unloaded += (_, _) =>
        {
            ObserveMovies(null);
            _posters = [];
            Rebuild();
        };
    }

    private void ObserveMovies(INotifyCollectionChanged? movies)
    {
        if (ReferenceEquals(_observedMovies, movies)) return;
        if (_observedMovies is not null)
            CollectionChangedEventManager.RemoveHandler(_observedMovies, OnCollectionChanged);
        _observedMovies = movies;
        if (_observedMovies is not null)
            CollectionChangedEventManager.AddHandler(_observedMovies, OnCollectionChanged);
    }

    private void RefreshMovies()
    {
        ObserveMovies(Movies as INotifyCollectionChanged);
        _posters = Movies?.Select(movie =>
            PosterBrushConverter.TryCreatePosterBrush(movie.PosterUrl, 160)
                ?? PosterBrushConverter.Gradient(movie.PlaceholderColorHex, new Point(0, 0), new Point(1, 1))).ToArray() ?? [];
        Rebuild();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshMovies();

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _wall;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Rebuild();
    }

    private void Rebuild()
    {
        foreach (var column in _wall.Children.OfType<DrawingVisual>())
            ((TranslateTransform)column.Transform).BeginAnimation(TranslateTransform.YProperty, null);
        _wall.Children.Clear();
        if (_posters.Length == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;

        // Khung lớn hơn cửa sổ để sau khi nghiêng không hở góc.
        double width = ActualWidth * Math.Cos(Angle) + ActualHeight * Math.Sin(Angle);
        double height = ActualHeight * Math.Cos(Angle) + ActualWidth * Math.Sin(Angle);
        int columns = (int)Math.Ceiling(width / CellWidth) + 1;
        int rows = (int)Math.Ceiling(height / CellHeight) + 1;
        double left = (ActualWidth - columns * CellWidth) / 2;
        double top = (ActualHeight - rows * CellHeight) / 2;
        // Một vòng là đủ danh sách phim, nên mỗi cột lần lượt hiện hết mọi poster.
        double cycle = _posters.Length * CellHeight;
        // Cột lẻ xếp phim theo thứ tự khác cột chẵn để hai cột cạnh nhau không chạy trùng poster.
        int otherStep = 5;
        while (System.Numerics.BigInteger.GreatestCommonDivisor(otherStep, _posters.Length) != 1) otherStep++;
        _wall.Transform = new RotateTransform(Tilt, ActualWidth / 2, ActualHeight / 2);

        for (int column = 0; column < columns; column++)
        {
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                for (int row = 0; row < rows + _posters.Length; row++)
                {
                    var rect = new Rect(left + column * CellWidth + Gutter / 2, top + row * CellHeight + Gutter / 2,
                        PosterWidth, PosterHeight);
                    drawing.DrawRoundedRectangle(_posters[(row * (column % 2 == 0 ? 1 : otherStep) + column * 5) % _posters.Length], null, rect, 8, 8);
                }
            }
            var move = new TranslateTransform();
            visual.Transform = move;
            _wall.Children.Add(visual);

            // Tắt hiệu ứng trong Windows thì giữ nguyên tường tĩnh.
            if (!SystemParameters.ClientAreaAnimation) continue;
            bool up = column % 2 == 0;
            var speed = PixelsPerSecond * (1 + (column % 3) * 0.18);
            var animation = new DoubleAnimation(up ? 0 : -cycle, up ? -cycle : 0, TimeSpan.FromSeconds(cycle / speed))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(animation, 30);
            move.BeginAnimation(TranslateTransform.YProperty, animation);
        }
    }
}
