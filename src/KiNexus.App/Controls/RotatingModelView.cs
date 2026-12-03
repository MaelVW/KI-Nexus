using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using KiNexus.Core.Video;

namespace KiNexus.App.Controls;

/// <summary>
/// Kleine 3D-Vorschau für .glb-Modelle (3D aus Bild): das Modell dreht sich langsam um sich selbst.
/// Mit der Maus ziehen dreht es von Hand (links/rechts und etwas hoch/runter); loslassen, dann dreht es weiter.
/// </summary>
public sealed class RotatingModelView : Border
{
    public static readonly DependencyProperty ModelPathProperty = DependencyProperty.Register(nameof(ModelPath), typeof(string), typeof(RotatingModelView),
        new PropertyMetadata(null, (d, e) => ((RotatingModelView)d).LoadAsync().ContinueWith(t => t.Exception, TaskScheduler.Default)));

    private const double SecondsPerTurn = 14;

    private readonly Viewport3D _viewport = new() { ClipToBounds = true };
    private readonly ModelVisual3D _model = new();
    private readonly AxisAngleRotation3D _turn = new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _tilt = new(new Vector3D(1, 0, 0), 0);
    private readonly TextBlock _status = new()
    {
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        MaxWidth = 300,
    };

    /// <summary>Senkrechter Blickwinkel: das Modell (Grösse 2) passt mit etwas Rand hinein, egal wie breit die Vorschau ist.</summary>
    private const double VerticalFieldOfView = 36;

    private readonly PerspectiveCamera _camera = new(new Point3D(0, 0, 4.2), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), VerticalFieldOfView);

    private Point? _dragStart;
    private double _dragAngle;
    private double _dragTilt;
    private int _loadNumber;

    public RotatingModelView()
    {
        Background = new LinearGradientBrush(Color.FromRgb(0x2A, 0x2A, 0x33), Color.FromRgb(0x0E, 0x0E, 0x12), 90);
        Cursor = Cursors.SizeAll;
        ToolTip = "Ziehen zum Drehen";
        _viewport.Camera = _camera;
        SizeChanged += (_, _) => FitCamera();
        _viewport.Children.Add(new ModelVisual3D
        {
            Content = new Model3DGroup
            {
                Children =
                {
                    new AmbientLight(Color.FromRgb(0x45, 0x45, 0x50)),
                    new DirectionalLight(Color.FromRgb(0xE8, 0xE8, 0xF0), new Vector3D(-0.6, -0.7, -1)),
                    new DirectionalLight(Color.FromRgb(0x50, 0x60, 0x90), new Vector3D(0.8, 0.3, 0.6)),
                },
            },
        });
        _model.Transform = new Transform3DGroup { Children = { new RotateTransform3D(_turn), new RotateTransform3D(_tilt) } };
        _viewport.Children.Add(_model);
        Child = new Grid { Children = { _viewport, _status } };
        IsVisibleChanged += (_, _) => UpdateSpin();
        System.Windows.Automation.AutomationProperties.SetName(this, "3D-Vorschau");
    }

    public string? ModelPath
    {
        get => (string?)GetValue(ModelPathProperty);
        set => SetValue(ModelPathProperty, value);
    }

    private async Task LoadAsync()
    {
        var number = ++_loadNumber;
        _model.Content = null;
        var path = ModelPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _status.Text = "";
            UpdateSpin();
            return;
        }

        _status.Text = "3D-Modell wird geladen …";
        try
        {
            var geometry = await Task.Run(() => Build(GlbReader.Read(path)));
            if (number != _loadNumber)
            {
                return;
            }

            var material = new MaterialGroup
            {
                Children =
                {
                    new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(0xC9, 0xCC, 0xD6))),
                    new SpecularMaterial(new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), 30),
                },
            };
            material.Freeze();
            _model.Content = new GeometryModel3D(geometry, material) { BackMaterial = material };
            _status.Text = "";
            _turn.Angle = 0;
            _tilt.Angle = 0;
            UpdateSpin();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException
            or InvalidOperationException or UnauthorizedAccessException)
        {
            if (number == _loadNumber)
            {
                _status.Text = $"Die 3D-Vorschau geht nicht: {ex.Message}";
            }
        }
    }

    /// <summary>In die Mitte setzen und auf Grösse 2 bringen (längste Seite), damit jedes Modell gleich gross erscheint.</summary>
    internal static MeshGeometry3D Build(GlbMesh mesh)
    {
        var p = mesh.Positions;
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        for (var i = 0; i < p.Length; i += 3)
        {
            minX = Math.Min(minX, p[i]);
            maxX = Math.Max(maxX, p[i]);
            minY = Math.Min(minY, p[i + 1]);
            maxY = Math.Max(maxY, p[i + 1]);
            minZ = Math.Min(minZ, p[i + 2]);
            maxZ = Math.Max(maxZ, p[i + 2]);
        }

        var scale = 2 / Math.Max(1e-6, Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ)));
        double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2, cz = (minZ + maxZ) / 2;
        var points = new Point3DCollection(p.Length / 3);
        for (var i = 0; i < p.Length; i += 3)
        {
            points.Add(new Point3D((p[i] - cx) * scale, (p[i + 1] - cy) * scale, (p[i + 2] - cz) * scale));
        }

        var geometry = new MeshGeometry3D { Positions = points, TriangleIndices = new Int32Collection(mesh.Indices) };
        geometry.Freeze();
        return geometry;
    }

    /// <summary>WPF misst den Blickwinkel waagrecht. Für breite Vorschauen wird er grösser, damit die Höhe gleich bleibt.</summary>
    private void FitCamera()
    {
        if (ActualHeight <= 0 || ActualWidth <= 0)
        {
            return;
        }

        var aspect = ActualWidth / ActualHeight;
        var vertical = VerticalFieldOfView * Math.PI / 180;
        var horizontal = 2 * Math.Atan(Math.Tan(vertical / 2) * aspect) * 180 / Math.PI;
        _camera.FieldOfView = Math.Clamp(horizontal, 10, 150);
    }

    private void UpdateSpin()
    {
        if (IsVisible && _model.Content is not null && _dragStart is null)
        {
            var from = _turn.Angle % 360;
            _turn.BeginAnimation(AxisAngleRotation3D.AngleProperty,
                new DoubleAnimation(from, from + 360, TimeSpan.FromSeconds(SecondsPerTurn)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            StopSpin();
        }
    }

    private void StopSpin()
    {
        var angle = _turn.Angle;
        _turn.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
        _turn.Angle = angle;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_model.Content is null)
        {
            return;
        }

        StopSpin();
        _dragStart = e.GetPosition(this);
        _dragAngle = _turn.Angle;
        _dragTilt = _tilt.Angle;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragStart is { } start)
        {
            var now = e.GetPosition(this);
            _turn.Angle = _dragAngle + ((now.X - start.X) * 0.6);
            _tilt.Angle = Math.Clamp(_dragTilt + ((now.Y - start.Y) * 0.4), -60, 60);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragStart is not null)
        {
            _dragStart = null;
            ReleaseMouseCapture();
            UpdateSpin();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragStart is not null)
        {
            _dragStart = null;
            UpdateSpin();
        }
    }
}
