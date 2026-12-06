using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace ArkCleanup.App.Controls;

/// <summary>
/// An animated WebP's frames, decoded one at a time with SkiaSharp's SKCodec (only the current frame is in memory).
/// </summary>
public sealed class WebpFrames : IDisposable
{
    private readonly SKCodec _codec;
    private readonly SKCodecFrameInfo[] _info;
    private readonly SKBitmap _canvas;
    private int _decoded = -1;

    private WebpFrames(SKCodec codec)
    {
        _codec = codec;
        _info = codec.FrameInfo ?? [];
        _canvas = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    /// <summary>Null when the data is not an image SkiaSharp can decode.</summary>
    public static WebpFrames? Load(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var data = SKData.CreateCopy(ms.ToArray());
        var codec = SKCodec.Create(data);
        if (codec is null) { data.Dispose(); return null; }
        return new WebpFrames(codec);
    }

    public int Width => _canvas.Width;
    public int Height => _canvas.Height;
    public int Count => Math.Max(1, _info.Length);

    /// <summary>How long frame <paramref name="i"/> stays on screen (at least 20 ms; a still image: 1 s).</summary>
    public TimeSpan Duration(int i) => _info.Length == 0 ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(Math.Max(20, _info[i].Duration));

    /// <summary>
    /// Decodes frame <paramref name="i"/>. The guide's frames are partial (each one draws only what changed), so frames
    /// are decoded in order onto the same canvas: a frame that needs earlier ones (RequiredFrame) is drawn over frame
    /// i - 1 (priorFrame = i - 1); a frame that needs none starts from a clear canvas. Out of order, or when frame i - 1
    /// cannot serve (its disposal is "restore previous"), SKCodec decodes the frames it needs itself.
    /// </summary>
    public SKBitmap Decode(int i)
    {
        int required = i < _info.Length ? _info[i].RequiredFrame : -1;
        int prior = required >= 0 && _decoded == i - 1 && i - 1 >= required ? i - 1 : -1;
        if (required < 0) _canvas.Erase(SKColor.Empty);
        var result = _codec.GetPixels(_canvas.Info, _canvas.GetPixels(), new SKCodecOptions(i, prior));
        if (result == SKCodecResult.InvalidParameters && prior >= 0)
            result = _codec.GetPixels(_canvas.Info, _canvas.GetPixels(), new SKCodecOptions(i));
        LastResult = result;
        _decoded = i;
        return _canvas;
    }

    /// <summary>What SKCodec said about the last frame (Success, or IncompleteInput for a cut-short file).</summary>
    public SKCodecResult LastResult { get; private set; }

    public void Dispose()
    {
        _canvas.Dispose();
        _codec.Dispose();
    }
}

/// <summary>
/// Plays the set-up guide's animated WebP (src/ArkCleanup.App/Assets/Guide/drive-guide.webp) frame by frame. Draws
/// nothing when the file is missing; the guide's numbered steps are always there beside it.
/// </summary>
public sealed class AnimatedWebp : Control
{
    public static readonly StyledProperty<Uri?> SourceProperty = AvaloniaProperty.Register<AnimatedWebp, Uri?>(nameof(Source));

    private WebpFrames? _frames;
    private WriteableBitmap? _bitmap;
    private DispatcherTimer? _timer;
    private int _index;
    private byte[]? _row;

    public Uri? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Unload();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty && VisualRoot is not null) { Unload(); Load(); }
    }

    private void Load()
    {
        if (Source is null) return;
        try
        {
            if (!AssetLoader.Exists(Source)) return;
            using var s = AssetLoader.Open(Source);
            _frames = WebpFrames.Load(s);
        }
        catch (Exception) { _frames = null; }
        if (_frames is null) return;
        _bitmap = new WriteableBitmap(new PixelSize(_frames.Width, _frames.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        _index = 0;
        ShowFrame();
        InvalidateMeasure();
        if (_frames.Count > 1)
        {
            _timer = new DispatcherTimer { Interval = _frames.Duration(0) };
            _timer.Tick += (_, _) => Next();
            _timer.Start();
        }
    }

    private void Unload()
    {
        _timer?.Stop();
        _timer = null;
        _frames?.Dispose();
        _frames = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private void Next()
    {
        if (_frames is null || _timer is null) return;
        _index = (_index + 1) % _frames.Count;
        ShowFrame();
        _timer.Interval = _frames.Duration(_index);
    }

    private void ShowFrame()
    {
        if (_frames is null || _bitmap is null) return;
        var frame = _frames.Decode(_index);
        using (var fb = _bitmap.Lock())
        {
            int bytes = Math.Min(frame.RowBytes, fb.RowBytes);
            _row ??= new byte[bytes];
            nint src = frame.GetPixels();
            for (int y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(src + (y * frame.RowBytes), _row, 0, bytes);
                Marshal.Copy(_row, 0, fb.Address + (y * fb.RowBytes), bytes);
            }
        }
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_frames is null) return default;
        double w = double.IsInfinity(availableSize.Width) ? _frames.Width : Math.Min(availableSize.Width, _frames.Width * 2.0);
        return new Size(w, w * _frames.Height / Math.Max(1, _frames.Width));
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap is null) return;
        var size = _bitmap.Size;
        double scale = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        var dest = new Rect((Bounds.Width - size.Width * scale) / 2, (Bounds.Height - size.Height * scale) / 2, size.Width * scale, size.Height * scale);
        context.DrawImage(_bitmap, new Rect(size), dest);
    }
}
