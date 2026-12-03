using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using KiNexus.Core.Settings;

namespace KiNexus.App.Controls;

/// <summary>
/// Tipps zum Wegklicken: <c>controls:Tip.Id="training-grenzen"</c> an einem Info-Kasten oder Hinweistext.
/// Oben rechts erscheint ein kleines X. Weggeklickte Tipps bleiben weg (Einstellungen → „Tipps wieder zeigen“).
/// </summary>
public static class Tip
{
    public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached("Id", typeof(string), typeof(Tip),
        new PropertyMetadata(null, OnIdChanged));

    /// <summary>Wird beim Start gesetzt. Ohne Einstellungen gibt es kein X.</summary>
    public static ISettingsService? Settings { get; set; }

    /// <summary>Ein Tipp wurde weg- oder alle wieder eingeblendet.</summary>
    public static event EventHandler? Changed;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> Attached = [];

    public static string? GetId(DependencyObject element) => (string?)element.GetValue(IdProperty);

    public static void SetId(DependencyObject element, string? value) => element.SetValue(IdProperty, value);

    public static bool IsClosed(string id) => Settings?.Current.Window.ClosedTips.Contains(id, StringComparer.Ordinal) == true;

    /// <summary>Alle Tipps wieder zeigen.</summary>
    public static async Task ResetAsync()
    {
        if (Settings is null)
        {
            return;
        }

        Settings.Current.Window.ClosedTips.Clear();
        await SaveAsync();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static void OnIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.OldValue is not null)
        {
            return;
        }

        element.Loaded += (_, _) => Attach(element);
        if (element.IsLoaded)
        {
            Attach(element);
        }
    }

    private static void Attach(FrameworkElement element)
    {
        if (GetId(element) is not { Length: > 0 } id || Settings is null)
        {
            return;
        }

        void Refresh() => element.Visibility = IsClosed(id) ? Visibility.Collapsed : Visibility.Visible;
        if (!Attached.TryGetValue(element, out _) && AdornerLayer.GetAdornerLayer(element) is { } layer)
        {
            Attached.Add(element, id);
            Changed += (_, _) => element.Dispatcher.Invoke(Refresh);
            layer.Add(new CloseAdorner(element, id));

            // Platz fürs X, damit es keinen Text verdeckt (Kästen haben schon Rand).
            switch (element)
            {
                case TextBlock text:
                    text.Padding = new Thickness(text.Padding.Left, text.Padding.Top, Math.Max(text.Padding.Right, 24), text.Padding.Bottom);
                    break;
            }
        }

        Refresh();
    }

    private static async Task CloseAsync(FrameworkElement element, string id)
    {
        if (Settings is null)
        {
            return;
        }

        if (!Settings.Current.Window.ClosedTips.Contains(id, StringComparer.Ordinal))
        {
            Settings.Current.Window.ClosedTips.Add(id);
        }

        element.Visibility = Visibility.Collapsed;
        await SaveAsync();
    }

    private static async Task SaveAsync()
    {
        try
        {
            await Settings!.SaveAsync(Settings.Current, CancellationToken.None);
        }
        catch (IOException)
        {
            // Nur fürs Merken; im Fenster ist der Tipp trotzdem weg.
        }
    }

    /// <summary>Das X: halb durchsichtig, beim Überfahren deutlich.</summary>
    private sealed class CloseAdorner : Adorner
    {
        private readonly Button _button;
        private readonly VisualCollection _children;

        public CloseAdorner(FrameworkElement element, string id) : base(element)
        {
            _button = new Button
            {
                Content = Glyphs.Close,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 9,
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Tipp ausblenden",
                Opacity = 0.7,
                Visibility = Visibility.Hidden,
                Focusable = false,
            };
            if (Application.Current.TryFindResource("Button.Icon") is Style style)
            {
                _button.Style = style;
            }

            _button.SetResourceReference(Control.ForegroundProperty, "Brush.TextMuted");
            System.Windows.Automation.AutomationProperties.SetName(_button, "Tipp ausblenden");
            // Das X erscheint nur, wenn die Maus über dem Tipp ist (sonst sieht es aus wie „Karte schliessen“).
            void Update() => _button.Visibility = element.IsMouseOver || _button.IsMouseOver ? Visibility.Visible : Visibility.Hidden;
            element.MouseEnter += (_, _) => Update();
            element.MouseLeave += (_, _) => Dispatcher.BeginInvoke(Update, System.Windows.Threading.DispatcherPriority.Input);
            _button.MouseEnter += (_, _) => _button.Opacity = 1;
            _button.MouseLeave += (_, _) =>
            {
                _button.Opacity = 0.7;
                Update();
            };
            _button.Click += async (_, _) => await CloseAsync(element, id);
            _children = new VisualCollection(this) { _button };
        }

        protected override int VisualChildrenCount => _children.Count;

        protected override Visual GetVisualChild(int index) => _children[index];

        protected override Size MeasureOverride(Size constraint)
        {
            _button.Measure(constraint);
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            // Bei Text direkt hinter dem Text, nicht am Rand der ganzen Karte.
            var width = AdornedElement is TextBlock ? Math.Min(AdornedElement.RenderSize.Width, AdornedElement.DesiredSize.Width) : AdornedElement.RenderSize.Width;
            _button.Arrange(new Rect(Math.Max(0, width - 22), AdornedElement is TextBlock ? -2 : 2, 20, 20));
            return finalSize;
        }
    }
}
