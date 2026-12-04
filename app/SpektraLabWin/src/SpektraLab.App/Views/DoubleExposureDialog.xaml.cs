using System.Windows;
using SpektraLab.App.Interop;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public partial class DoubleExposureDialog : Window
{
    public DoubleExposure? ResultDouble { get; private set; }
    public LibraryFrameRecord? ResultFrameA => CmbFrameA.SelectedItem as LibraryFrameRecord;
    public LibraryFrameRecord? ResultFrameB => CmbFrameB.SelectedItem as LibraryFrameRecord;

    public DoubleExposureDialog(IReadOnlyList<LibraryFrameRecord> candidates)
    {
        InitializeComponent();
        DwmHelper.Track(this);
        var singles = candidates.Where(c => c.Kind == FrameKind.Single).ToList();
        CmbFrameA.ItemsSource = singles;
        CmbFrameB.ItemsSource = singles;
        if (singles.Count > 0) CmbFrameA.SelectedIndex = 0;
        if (singles.Count > 1) CmbFrameB.SelectedIndex = 1;
        else if (singles.Count > 0) CmbFrameB.SelectedIndex = 0;

        CmbBlend.ItemsSource = Enum.GetValues<SpkDoubleBlendMode>();
        CmbBlend.SelectedItem = SpkDoubleBlendMode.Additive;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnCreate(object sender, RoutedEventArgs e)
    {
        if (ResultFrameA == null || ResultFrameB == null)
        {
            TxtError.Text = Localizer.L("Import at least one image into the library first.");
            TxtError.Visibility = Visibility.Visible;
            return;
        }
        TxtError.Visibility = Visibility.Collapsed;
        ResultDouble = new DoubleExposure
        {
            FrameAId = ResultFrameA.Id,
            FrameBId = ResultFrameB.Id,
            FrameAPath = ResultFrameA.SourcePath,
            FrameBPath = ResultFrameB.SourcePath,
            BlendMode = CmbBlend.SelectedItem is SpkDoubleBlendMode bm ? bm : SpkDoubleBlendMode.Weighted,
            Balance = SldBalance.Value,
            OffsetX = SldOffsetX.Value,
            OffsetY = SldOffsetY.Value,
            ScaleB = SldScaleB.Value
        };
        DialogResult = true;
        Close();
    }
}
