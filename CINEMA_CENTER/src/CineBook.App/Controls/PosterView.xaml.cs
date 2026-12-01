using System.Windows;
using System.Windows.Controls;

namespace CineBook.Controls;

public partial class PosterView : UserControl
{
    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.Register(
        nameof(DecodeWidth), typeof(int), typeof(PosterView), new PropertyMetadata(256));

    public int DecodeWidth
    {
        get => (int)GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    public PosterView() => InitializeComponent();
}
