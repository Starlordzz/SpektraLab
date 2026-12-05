using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SpektraLab.App.Controls;

public partial class DarkroomSlider : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(DarkroomSlider),
        new PropertyMetadata("", (d, e) => ((DarkroomSlider)d).LabelText.Text = (string?)e.NewValue ?? ""));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(DarkroomSlider),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((DarkroomSlider)d).RefreshVisual()));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(DarkroomSlider),
        new PropertyMetadata(-1.0, (d, _) => ((DarkroomSlider)d).RefreshVisual()));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(DarkroomSlider),
        new PropertyMetadata(1.0, (d, _) => ((DarkroomSlider)d).RefreshVisual()));

    public static readonly DependencyProperty DefaultValueProperty = DependencyProperty.Register(
        nameof(DefaultValue), typeof(double), typeof(DarkroomSlider),
        new PropertyMetadata(0.0, (d, _) => ((DarkroomSlider)d).RefreshVisual()));

    public static readonly DependencyProperty ValueFormatProperty = DependencyProperty.Register(
        nameof(ValueFormat), typeof(string), typeof(DarkroomSlider),
        new PropertyMetadata("+0.00;-0.00;0.00", (d, _) => ((DarkroomSlider)d).RefreshVisual()));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(DarkroomSlider),
        new PropertyMetadata("", (d, _) => ((DarkroomSlider)d).RefreshVisual()));

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double DefaultValue { get => (double)GetValue(DefaultValueProperty); set => SetValue(DefaultValueProperty, value); }
    public string ValueFormat { get => (string)GetValue(ValueFormatProperty); set => SetValue(ValueFormatProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    public event Action<double>? ValueChanged;
    public event Action<double>? ValueCommitted;
    public event Action? GestureStarted;
    public event Action? GestureEnded;

    private bool _dragging;
    private double _dragStartX;
    private double _dragStartVal;

    public bool IsDragging => _dragging;

    public DarkroomSlider()
    {
        InitializeComponent();
        RefreshVisual();
    }

    private void OnTrackSizeChanged(object sender, SizeChangedEventArgs e) => RefreshVisual();

    private void OnLabelDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ResetToDefault();
            e.Handled = true;
        }
    }

    private void OnTrackMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ResetToDefault();
            e.Handled = true;
            return;
        }
        _dragging = true;
        _dragStartX = e.GetPosition(TrackHost).X;
        _dragStartVal = Value;
        GestureStarted?.Invoke();
        TrackHost.CaptureMouse();
        UpdateFromPointer(e.GetPosition(TrackHost).X, shiftFine: false, commitDelta: false);
        e.Handled = true;
    }

    private void OnTrackMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        double x = e.GetPosition(TrackHost).X;
        bool fine = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (fine)
        {
            double w = Math.Max(1.0, TrackHost.ActualWidth - 8.0);
            double deltaRatio = (x - _dragStartX) / w * 0.15;
            double v = Math.Clamp(_dragStartVal + deltaRatio * (Maximum - Minimum), Minimum, Maximum);
            SetCurrentValue(ValueProperty, v);
            ValueChanged?.Invoke(Value);
        }
        else
        {
            UpdateFromPointer(x, false, commitDelta: false);
        }
    }

    private void OnTrackMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        TrackHost.ReleaseMouseCapture();
        if (GestureEnded != null)
            GestureEnded.Invoke();
        else
            ValueCommitted?.Invoke(Value);
        e.Handled = true;
    }

    private void OnTrackLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (GestureEnded != null)
            GestureEnded.Invoke();
        else
            ValueCommitted?.Invoke(Value);
    }

    private void UpdateFromPointer(double x, bool shiftFine, bool commitDelta)
    {
        double w = Math.Max(1.0, TrackHost.ActualWidth - 8.0);
        double ratio = Math.Clamp((x - 4.0) / w, 0.0, 1.0);
        double v = Minimum + ratio * (Maximum - Minimum);
        SetCurrentValue(ValueProperty, v);
        if (_dragging) ValueChanged?.Invoke(Value);
        if (commitDelta) ValueCommitted?.Invoke(Value);
    }

    private void ResetToDefault()
    {
        SetCurrentValue(ValueProperty, Math.Clamp(DefaultValue, Minimum, Maximum));
        ValueCommitted?.Invoke(Value);
    }

    private void OnReadoutClick(object sender, MouseButtonEventArgs e)
    {
        ValueEditor.Text = Value.ToString("G5", CultureInfo.InvariantCulture);
        ValueReadout.Visibility = Visibility.Collapsed;
        ValueEditor.Visibility = Visibility.Visible;
        ValueEditor.Focus();
        ValueEditor.SelectAll();
        e.Handled = true;
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitEditorText();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelEditor();
            e.Handled = true;
        }
    }

    private void OnEditorLostFocus(object sender, RoutedEventArgs e) => CommitEditorText();

    private void CommitEditorText()
    {
        if (ValueEditor.Visibility != Visibility.Visible) return;
        if (double.TryParse(ValueEditor.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            SetCurrentValue(ValueProperty, Math.Clamp(parsed, Minimum, Maximum));
            ValueCommitted?.Invoke(Value);
        }
        CancelEditor();
    }

    private void CancelEditor()
    {
        ValueEditor.Visibility = Visibility.Collapsed;
        ValueReadout.Visibility = Visibility.Visible;
        RefreshVisual();
    }

    private void RefreshVisual()
    {
        if (!IsLoaded && TrackHost.ActualWidth <= 0)
        {
            UpdateReadoutText();
            return;
        }
        UpdateReadoutText();

        double w = Math.Max(10.0, TrackHost.ActualWidth - 8.0);
        double span = Math.Max(1e-9, Maximum - Minimum);
        double valNorm = Math.Clamp((Value - Minimum) / span, 0.0, 1.0);
        double defNorm = Math.Clamp((DefaultValue - Minimum) / span, 0.0, 1.0);

        double valX = 4.0 + valNorm * w;
        double defX = 4.0 + defNorm * w;

        Canvas.SetLeft(DefaultTick, defX - 0.5);
        Canvas.SetLeft(Thumb, valX - 4.0);

        double left = Math.Min(defX, valX);
        double right = Math.Max(defX, valX);
        Canvas.SetLeft(ActiveFill, left);
        ActiveFill.Width = Math.Max(1.0, right - left);
    }

    private void UpdateReadoutText()
    {
        string num = Value.ToString(ValueFormat, CultureInfo.InvariantCulture).Replace('-', '−');
        ValueReadout.Text = string.IsNullOrEmpty(Unit) ? num : $"{num} {Unit}";
    }
}
