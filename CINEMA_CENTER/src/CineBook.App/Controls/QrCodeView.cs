using System.Windows;
using System.Windows.Media;
using QRCoder;

namespace CineBook.Controls;

/// <summary>Mã QR quét được, nội dung là chuỗi <see cref="Code"/> (mã đặt vé). Vẽ trực tiếp các ô nên phóng to vẫn nét.</summary>
public class QrCodeView : FrameworkElement
{
    public static readonly DependencyProperty CodeProperty = DependencyProperty.Register(
        nameof(Code), typeof(string), typeof(QrCodeView), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public string? Code { get => (string?)GetValue(CodeProperty); set => SetValue(CodeProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Code)) return;
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(Code, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix; // đã gồm viền trắng quanh mã
        var size = Math.Min(ActualWidth, ActualHeight);
        var cell = size / matrix.Count;
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, size, size));
        var dark = new StreamGeometry();
        using (var path = dark.Open())
        {
            for (var y = 0; y < matrix.Count; y++)
                for (var x = 0; x < matrix.Count; x++)
                {
                    if (!matrix[y][x]) continue;
                    path.BeginFigure(new Point(x * cell, y * cell), true, true);
                    path.PolyLineTo([new Point((x + 1) * cell, y * cell), new Point((x + 1) * cell, (y + 1) * cell), new Point(x * cell, (y + 1) * cell)], false, false);
                }
        }
        dark.Freeze();
        dc.DrawGeometry(Brushes.Black, null, dark);
    }
}
