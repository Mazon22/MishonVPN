using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using VpnClient.App.Models;

namespace VpnClient.App.Controls;

public sealed class TrafficGraphControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<TrafficHistoryPoint>?> SamplesProperty =
        AvaloniaProperty.Register<TrafficGraphControl, IReadOnlyList<TrafficHistoryPoint>?>(nameof(Samples));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<TrafficGraphControl, IBrush?>(nameof(GridBrush));

    public static readonly StyledProperty<IBrush?> DownloadBrushProperty =
        AvaloniaProperty.Register<TrafficGraphControl, IBrush?>(nameof(DownloadBrush));

    public static readonly StyledProperty<IBrush?> UploadBrushProperty =
        AvaloniaProperty.Register<TrafficGraphControl, IBrush?>(nameof(UploadBrush));

    static TrafficGraphControl()
    {
        AffectsRender<TrafficGraphControl>(SamplesProperty, GridBrushProperty, DownloadBrushProperty, UploadBrushProperty);
    }

    public IReadOnlyList<TrafficHistoryPoint>? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public IBrush? DownloadBrush
    {
        get => GetValue(DownloadBrushProperty);
        set => SetValue(DownloadBrushProperty, value);
    }

    public IBrush? UploadBrush
    {
        get => GetValue(UploadBrushProperty);
        set => SetValue(UploadBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var bounds = Bounds.Deflate(1);
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        var gridPen = new Pen(GridBrush ?? Brushes.LightGray, 1);
        var downloadPen = new Pen(DownloadBrush ?? Brushes.DodgerBlue, 2);
        var uploadPen = new Pen(UploadBrush ?? Brushes.ForestGreen, 2);

        var topY = bounds.Top;
        var midY = bounds.Top + bounds.Height / 2.0;
        var bottomY = bounds.Bottom;

        context.DrawLine(gridPen, new Point(bounds.Left, topY), new Point(bounds.Right, topY));
        context.DrawLine(gridPen, new Point(bounds.Left, midY), new Point(bounds.Right, midY));
        context.DrawLine(gridPen, new Point(bounds.Left, bottomY), new Point(bounds.Right, bottomY));

        if (Samples is not { Count: > 1 } samples)
        {
            return;
        }

        var topScale = RoundTrafficScale(samples
            .SelectMany(sample => new[] { sample.DownloadBytesPerSecond, sample.UploadBytesPerSecond })
            .DefaultIfEmpty(1024)
            .Max());

        DrawSeries(context, bounds, samples, topScale, selectUpload: false, downloadPen);
        DrawSeries(context, bounds, samples, topScale, selectUpload: true, uploadPen);
    }

    private static void DrawSeries(
        DrawingContext context,
        Rect bounds,
        IReadOnlyList<TrafficHistoryPoint> samples,
        double topScale,
        bool selectUpload,
        Pen pen)
    {
        if (samples.Count < 2)
        {
            return;
        }

        Point? previousPoint = null;
        for (var index = 0; index < samples.Count; index++)
        {
            var sample = samples[index];
            var value = selectUpload ? sample.UploadBytesPerSecond : sample.DownloadBytesPerSecond;
            var x = bounds.Left + (bounds.Width * index / Math.Max(1, samples.Count - 1));
            var ratio = topScale <= 0 ? 0 : Math.Clamp(value / topScale, 0, 1);
            var y = bounds.Bottom - (ratio * bounds.Height);
            var currentPoint = new Point(x, y);

            if (previousPoint is { } startPoint)
            {
                context.DrawLine(pen, startPoint, currentPoint);
            }

            previousPoint = currentPoint;
        }
    }

    private static double RoundTrafficScale(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return 1024;
        }

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(bytesPerSecond)));
        var normalized = bytesPerSecond / magnitude;
        var rounded = normalized switch
        {
            <= 1 => 1,
            <= 2 => 2,
            <= 5 => 5,
            _ => 10
        };

        return Math.Max(1024, rounded * magnitude);
    }
}
