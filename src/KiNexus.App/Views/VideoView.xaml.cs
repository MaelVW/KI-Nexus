using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KiNexus.App.ViewModels;
using KiNexus.Core.Video;

namespace KiNexus.App.Views;

/// <summary>
/// Der Studio-Tab (Video und Bild). Den Player (MediaElement) steuert diese Datei: Er braucht Befehle wie Play und Pause,
/// die man nicht binden kann. Alles andere steht im <see cref="VideoViewModel"/>.
/// </summary>
public partial class VideoView : UserControl
{
    private VideoViewModel? _viewModel;
    private bool _isPlaying;

    /// <summary>Ein neues Video läuft sofort. Beim Öffnen des Tabs zeigt der Player nur das erste Bild.</summary>
    private bool _autoPlay;

    public VideoView()
    {
        InitializeComponent();
        EditMaskCanvas.Strokes.StrokesChanged += OnMaskStrokesChanged;
        EditMaskCanvas.StrokesReplaced += (_, e) =>
        {
            e.PreviousStrokes.StrokesChanged -= OnMaskStrokesChanged;
            e.NewStrokes.StrokesChanged += OnMaskStrokesChanged;
            UpdateMaskOverlay();
        };
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => Open(_viewModel?.SelectedVideo, autoPlay: false);
        Unloaded += (_, _) => ClosePlayer();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
        }

        _viewModel = DataContext as VideoViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelChanged;
            ApplyBrushSize();
        }
    }

    /// <summary>Pinselgrösse der Maske aus dem ViewModel (DrawingAttributes kann man nicht binden).</summary>
    private void ApplyBrushSize()
    {
        if (_viewModel is not null)
        {
            var size = Math.Clamp(_viewModel.BrushSize, 1, 512);
            var attributes = EditMaskCanvas.DefaultDrawingAttributes.Clone();
            attributes.Width = size;
            attributes.Height = size;
            EditMaskCanvas.DefaultDrawingAttributes = attributes;
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoViewModel.SelectedVideo) && IsLoaded)
        {
            Open(_viewModel?.SelectedVideo, autoPlay: true);
        }

        if (e.PropertyName == nameof(VideoViewModel.BrushSize))
        {
            ApplyBrushSize();
        }

        // Neues Ausgangsbild: Die alte Maske passt nicht mehr dazu.
        if (e.PropertyName == nameof(VideoViewModel.EditSourceImagePath))
        {
            EditMaskCanvas.Strokes.Clear();
        }
    }

    /// <summary>Kein Video (oder ein Bild, das zeigt die Ansicht selbst): Der Player gibt die Datei frei (wichtig vor dem Löschen).</summary>
    private void Open(VideoEntry? video, bool autoPlay)
    {
        ClosePlayer();
        if (video is null or { IsImage: true })
        {
            return;
        }

        _autoPlay = autoPlay;
        Player.Source = new Uri(video.VideoPath);
        Player.Play(); // Öffnet die Datei. Ohne Autoplay hält MediaOpened gleich wieder an.
        SetPlaying(true);
    }

    private void ClosePlayer()
    {
        Player.Stop();
        Player.Close();
        Player.Source = null;
        PlayerError.Visibility = Visibility.Collapsed;
        SetPlaying(false);
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (!_autoPlay)
        {
            Player.Pause();
            SetPlaying(false);
        }
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        // Zurück an den Anfang und anhalten. Ein Klick auf Abspielen startet es nochmals.
        Player.Stop();
        SetPlaying(false);
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        PlayerError.Text = "Das Video lässt sich hier nicht abspielen: " + e.ErrorException.Message
            + " Mit „Ordner öffnen“ kannst du es in einem anderen Player ansehen.";
        PlayerError.Visibility = Visibility.Visible;
        SetPlaying(false);
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (Player.Source is null)
        {
            Open(_viewModel?.SelectedVideo, autoPlay: true);
            return;
        }

        if (_isPlaying)
        {
            Player.Pause();
        }
        else
        {
            _autoPlay = true;
            Player.Play();
        }

        SetPlaying(!_isPlaying);
    }

    private async void GenerateEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        string? maskPath = null;
        try
        {
            if (_viewModel.IsInpaintMode)
            {
                if (EditMaskCanvas.Strokes.Count == 0)
                {
                    _viewModel.ReportEditProblem("Male zuerst die Stellen an, die ersetzt werden sollen.");
                    return;
                }

                // Die Maske bleibt liegen, bis ihr Auftrag gelaufen ist (er kann in der Warteschlange warten). Danach löscht das Studio sie.
                maskPath = VideoViewModel.NewMaskPath();
                SaveMask(maskPath);
            }

            await _viewModel.GenerateEditCommand.ExecuteAsync(maskPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            _viewModel.ReportEditProblem($"Die Bildbearbeitung konnte nicht gestartet werden: {ex.Message}");
        }
    }

    /// <summary>Weiss und deckend: So zählt ein Strich als Maske, egal wie er auf dem Bildschirm aussieht.</summary>
    private static readonly DrawingAttributes MaskInk = CreateMaskInk();

    private static DrawingAttributes CreateMaskInk() => new() { Color = Colors.White, FitToCurve = false };

    /// <summary>Ein fertiger Strich wird unsichtbar. Sichtbar ist nur der bunte, halb durchsichtige MaskOverlay.</summary>
    private void EditMaskCanvas_StrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e) =>
        e.Stroke.DrawingAttributes.Color = Colors.Transparent;

    private void OnMaskStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e) => UpdateMaskOverlay();

    /// <summary>Zeichnet alle Striche als Form und zeigt den bunten Verlauf nur dort.</summary>
    private void UpdateMaskOverlay()
    {
        var width = EditMaskCanvas.ActualWidth;
        var height = EditMaskCanvas.ActualHeight;
        if (EditMaskCanvas.Strokes.Count == 0 || width <= 0 || height <= 0)
        {
            MaskOverlay.OpacityMask = Brushes.Transparent;
            return;
        }

        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            // Unsichtbarer Rahmen: Die Form behält die Grösse des Bildes, auch wenn nur in einer Ecke gemalt wurde.
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
            DrawMaskStrokes(context);
        }

        var brush = new DrawingBrush(drawing)
        {
            Stretch = Stretch.Fill,
            Viewbox = new Rect(0, 0, width, height),
            ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        MaskOverlay.OpacityMask = brush;
    }

    private void DrawMaskStrokes(DrawingContext context)
    {
        foreach (var stroke in EditMaskCanvas.Strokes)
        {
            var ink = MaskInk.Clone();
            ink.Width = stroke.DrawingAttributes.Width;
            ink.Height = stroke.DrawingAttributes.Height;
            ink.StylusTip = stroke.DrawingAttributes.StylusTip;
            stroke.Draw(context, ink);
        }
    }

    private void SaveMask(string path)
    {
        var width = (int)EditMaskCanvas.ActualWidth;
        var height = (int)EditMaskCanvas.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("Das Maskenfeld ist noch nicht bereit.");
        }

        // Nicht das InkCanvas selbst rendern (die Striche sind dort unsichtbar), sondern die Striche weiss und deckend.
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            DrawMaskStrokes(context);
        }

        var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);

        var stride = width * 4;
        var pixels = new byte[height * stride];
        rendered.CopyPixels(pixels, stride, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var coverage = pixels[i + 3];
            pixels[i] = coverage;
            pixels[i + 1] = coverage;
            pixels[i + 2] = coverage;
            pixels[i + 3] = byte.MaxValue;
        }

        var mask = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(mask));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private void ClearEditMask_Click(object sender, RoutedEventArgs e) => EditMaskCanvas.Strokes.Clear();

    private void SetPlaying(bool playing)
    {
        _isPlaying = playing;
        PlayPauseIcon.Text = playing ? Glyphs.Pause : Glyphs.Play;
        AutomationProperties.SetName(PlayPause, playing ? "Pause" : "Abspielen");
    }
}
