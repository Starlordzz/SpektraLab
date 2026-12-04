using System.Windows;
using SpektraLab.App.Interop;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public partial class HalfFramePairDialog : Window
{
    public HalfFramePair? ResultPair { get; private set; }
    public LibraryFrameRecord? ResultFrameA => CmbFrameA.SelectedItem as LibraryFrameRecord;
    public LibraryFrameRecord? ResultFrameB => CmbFrameB.SelectedItem as LibraryFrameRecord;

    public HalfFramePairDialog(IReadOnlyList<LibraryFrameRecord> candidates)
    {
        InitializeComponent();
        DwmHelper.Track(this);
        var singles = candidates.Where(c => c.Kind == FrameKind.Single).ToList();
        CmbFrameA.ItemsSource = singles;
        CmbFrameB.ItemsSource = singles;
        if (singles.Count > 0) CmbFrameA.SelectedIndex = 0;
        if (singles.Count > 1) CmbFrameB.SelectedIndex = 1;
        else if (singles.Count > 0) CmbFrameB.SelectedIndex = 0;

        CmbOrientation.ItemsSource = Enum.GetValues<PairOrientation>();
        CmbOrientation.SelectedIndex = 0;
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
        ResultPair = new HalfFramePair
        {
            LeftFrameId = ResultFrameA.Id,
            RightFrameId = ResultFrameB.Id,
            LeftPath = ResultFrameA.SourcePath,
            RightPath = ResultFrameB.SourcePath,
            Orientation = CmbOrientation.SelectedItem is PairOrientation o ? o : PairOrientation.SideBySide,
            GapRatio = SldGap.Value,
            ExposureAEv = SldExpA.Value,
            ExposureBEv = SldExpB.Value,
            WearsFilmEdge = ChkWearEdge.IsChecked == true
        };
        DialogResult = true;
        Close();
    }
}
