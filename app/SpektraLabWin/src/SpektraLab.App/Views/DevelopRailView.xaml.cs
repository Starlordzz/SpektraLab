using System.Windows;
using System.Windows.Controls;
using SpektraLab.App.ViewModels;
using SpektraLab.App.Viewport;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Model;

namespace SpektraLab.App.Views;

public partial class DevelopRailView : UserControl
{
    private MainViewModel? _vm;
    private bool _syncing;

    public DevelopRailView()
    {
        InitializeComponent();
        InitStaticChoices();
    }

    private void InitStaticChoices()
    {
        CmbAeMethod.ItemsSource = new[]
        {
            ("custom", "Source exposure"),
            ("balanced", "Balanced"),
            ("center", "Centre"),
            ("protect_highlights", "Protect highlights"),
            ("protect_shadows", "Protect shadows")
        };
        CmbAeMethod.DisplayMemberPath = "Item2";
        CmbFilmSideLen.ItemsSource = new[] { 24.0, 36.0, 45.0, 56.0, 70.0, 120.0 };
        CmbLeakKind.ItemsSource = Enum.GetValues<LeakKind>();
        CmbEdgeFormat.ItemsSource = FilmEdgeFormatExtensions.All.Select(f => (f, f.Label())).ToList();
        CmbEdgeFormat.DisplayMemberPath = "Item2";
        CmbEdgeView.ItemsSource = Enum.GetValues<FilmEdgeView>();
        CmbEdgeGate.ItemsSource = Enum.GetValues<FilmEdgeGate>();
        CmbEdgeHoles.ItemsSource = Enum.GetValues<FilmEdgeHoles>();
        CmbDateFace.ItemsSource = Enum.GetValues<DateBackFace>();
        CmbDatePlacement.ItemsSource = Enum.GetValues<DateBackPlacement>();
        CmbDateCorner.ItemsSource = Enum.GetValues<DateBackCorner>();
        CmbDateOrder.ItemsSource = Enum.GetValues<DateBackOrder>();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Edit) or nameof(MainViewModel.SelectedFrame) or nameof(MainViewModel.LatitudeResult) or nameof(MainViewModel.ActiveTool))
                RefreshFromModel();
        };
        PopulateFilmList();
        CmbPrintStock.ItemsSource = vm.StockCatalog.Papers;
        RefreshFromModel();
    }

    private void PopulateFilmList()
    {
        if (_vm == null) return;
        StockCategory cat = CatNeg.IsChecked == true ? StockCategory.ColourNegative
            : CatSlide.IsChecked == true ? StockCategory.Slide
            : CatBw.IsChecked == true ? StockCategory.BlackAndWhite
            : CatCine.IsChecked == true ? StockCategory.Cine
            : StockCategory.All;
        CmbFilmStock.ItemsSource = _vm.StockCatalog.SearchFilms(TxtFilmSearch.Text, cat);
    }

    public void RefreshFromModel()
    {
        if (_vm == null) return;
        _syncing = true;
        try
        {
            var e = _vm.Edit;
            var p = e.Params;

            ChkFilmEmulation.IsChecked = e.AppliesFilm;
            ChkProControl.IsChecked = _vm.Settings.Data.ProControl;
            ProFilmEffectsBox.Visibility = _vm.Settings.Data.ProControl ? Visibility.Visible : Visibility.Collapsed;

            if (CmbFilmStock.ItemsSource is IReadOnlyList<StockInfo> films)
                CmbFilmStock.SelectedItem = films.FirstOrDefault(s => s.Id == p.FilmStock);
            CmbPrintStock.SelectedItem = _vm.StockCatalog.Papers.FirstOrDefault(s => s.Id == p.PrintStock);

            string? why = _vm.StockCatalog.WhyNotPrinted(p.FilmStock, p.ScanFilm, p.DigitalIntermediate);
            CmbPrintStock.IsEnabled = why == null;
            TxtPaperReason.Text = why ?? "";
            TxtPaperReason.ToolTip = why;
            TxtPaperReason.Visibility = string.IsNullOrEmpty(why) ? Visibility.Collapsed : Visibility.Visible;

            SldFilmExposure.Value = p.ExposureCompensationEv;
            string aeKey = !p.AutoExposure ? "custom" : (p.AutoExposureMethod ?? "balanced");
            if (CmbAeMethod.ItemsSource is ValueTuple<string, string>[] aeList)
                CmbAeMethod.SelectedItem = aeList.FirstOrDefault(x => x.Item1 == aeKey);
            CmbFilmSideLen.SelectedItem = p.SideLengthMm;

            ChkGrain.IsChecked = p.GrainActive;
            ChkHalation.IsChecked = p.HalationActive;
            ChkNoRemjet.IsChecked = p.AntihalationRemoved;
            SldGrainAmount.Value = p.Effects.Grain;
            SldGrainSoftness.Value = p.Effects.GrainSoftnessUm;
            SldHalationAmount.Value = p.Effects.Halation;
            SldHalationScatter.Value = p.Effects.Scatter;
            ChkCouplers.IsChecked = p.Effects.CouplersActive;
            SldCouplersAmount.Value = p.Effects.Couplers;

            ChkScanFilm.IsChecked = p.ScanFilm;
            ChkDigitalIntermediate.IsChecked = p.DigitalIntermediate;
            SldPrintBrightness.Value = p.PrintBrightnessStops;
            SldYFilter.Value = p.YFilterShift;
            SldMFilter.Value = p.MFilterShift;
            SldPreflash.Value = p.PreflashExposure;
            ChkGlare.IsChecked = p.GlareActive;
            SldGlareAmount.Value = p.Effects.Glare;

            bool isSlide = _vm.StockCatalog.IsSlide(p.FilmStock);
            ChkEdr.IsChecked = p.ResolveEdr(_vm.Settings.Data.EdrByDefault, e.HdrChoice ?? false);
            ChkHdr.IsChecked = e.EffectiveHdr(_vm.Settings.Data.HdrByDefault, _vm.Settings.Data.EdrByDefault, isSlide);

            // Scene Placement & Leak
            LatCard.Result = _vm.LatitudeResult;
            SldHighlightPull.Value = p.SceneLatitude.HighlightPullBack;
            SldShadowPull.Value = p.SceneLatitude.ShadowPullBack;
            SceneCurveEditor.CurveSet = p.SceneCurve;
            CmbLeakKind.SelectedItem = e.Leak.Kind;
            SldLeakAmount.Value = e.Leak.Amount;
            SldLeakEdge.Value = e.Leak.Edge;

            // Edge & Date
            ChkFilmEdge.IsChecked = e.FilmEdge.Active;
            if (CmbEdgeFormat.ItemsSource is List<(FilmEdgeFormat, string)> fmtList)
                CmbEdgeFormat.SelectedItem = fmtList.FirstOrDefault(x => x.Item1 == e.FilmEdge.Format);
            CmbEdgeView.SelectedItem = e.FilmEdge.Mode;
            CmbEdgeView.IsEnabled = e.FilmEdge.Format.FixedView() == null;
            CmbEdgeGate.SelectedItem = e.FilmEdge.Gate;
            CmbEdgeHoles.SelectedItem = e.FilmEdge.Holes;
            SldEdgeFog.Value = e.FilmEdge.Fog;
            SldEdgeLeaks.Value = e.FilmEdge.Leaks;
            if (TxtEdgeText.Text != (e.FilmEdge.CustomEdgeText ?? ""))
                TxtEdgeText.Text = e.FilmEdge.CustomEdgeText ?? "";

            ChkDateBack.IsChecked = e.DateBack.Active;
            CmbDateFace.SelectedItem = e.DateBack.Style;
            CmbDatePlacement.SelectedItem = e.DateBack.Placement;
            CmbDateCorner.SelectedItem = e.DateBack.Corner;
            CmbDateOrder.SelectedItem = e.DateBack.Order;
            SldDateSize.Value = e.DateBack.Size;
            SldDateBrightness.Value = e.DateBack.Brightness;
            ChkAlsoData.IsChecked = e.DateBack.AlsoData;

            // Decode & Crop
            BtnInteractiveCrop.IsChecked = _vm.ActiveTool == CanvasInteractionTool.Crop;
            BtnFlipH.IsChecked = e.Geometry.FlipH;
            BtnFlipV.IsChecked = e.Geometry.FlipV;
            SldStraighten.Value = e.Geometry.RotationDeg;
            ChkRawHeadroom.IsChecked = e.Decode.Headroom == RawHeadroom.Headroom;
            ChkLensCorr.IsChecked = e.Decode.LensCorrection;
            SldDecodeTemp.Value = e.Decode.Temperature;
            SldDecodeTint.Value = e.Decode.Tint;
            SldLensDistort.Value = e.Decode.CustomLens.DistortionK1;
            SldLensVignette.Value = e.Decode.CustomLens.VignettingK1;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnSubTabClick(object sender, RoutedEventArgs e)
    {
        PanelFilmPrint.Visibility = TabFilmPrint.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSceneCurve.Visibility = TabSceneCurve.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelEdgeDate.Visibility = TabEdgeDate.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelDecodeCrop.Visibility = TabDecodeCrop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFilmSearchChanged(object sender, TextChangedEventArgs e) => PopulateFilmList();
    private void OnCategoryChanged(object sender, RoutedEventArgs e) => PopulateFilmList();

    private void OnProControlToggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        bool on = ChkProControl.IsChecked == true;
        _vm.Settings.Update(s => s with { ProControl = on });
        ProFilmEffectsBox.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFilmEmulationToggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        bool apply = ChkFilmEmulation.IsChecked == true;
        _vm.CommitEdit(ed => ed with { FilmOff = !apply });
    }

    private void OnFilmStockChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null || CmbFilmStock.SelectedItem is not StockInfo st) return;
        _vm.CommitEdit(ed => ed with { Params = ed.Params.LoadFilm(st.Id, recommendPaper: false, _vm.StockCatalog) });
    }

    private void OnPrintStockChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null || CmbPrintStock.SelectedItem is not StockInfo st) return;
        _vm.CommitEdit(ed => ed with { Params = ed.Params with { PrintStock = st.Id } });
    }

    private void OnFilmExposureCommitted(double v)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with { Params = ed.Params with { ExposureCompensationEv = v } });
    }

    private void OnAeMethodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null || CmbAeMethod.SelectedItem is not ValueTuple<string, string> sel) return;
        _vm.CommitEdit(ed => ed with
        {
            Params = ed.Params with
            {
                AutoExposure = sel.Item1 != "custom",
                AutoExposureMethod = sel.Item1 == "custom" ? ed.Params.AutoExposureMethod : sel.Item1
            }
        });
    }

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null || CmbFilmSideLen.SelectedItem is not double sideMm) return;
        var sz = _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000);
        _vm.CommitEdit(ed => ed with { Params = (ed.Params with { SideLengthMm = sideMm }).HeldToPhoto(sz) });
    }

    private void OnSwitchesChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with
        {
            Params = ed.Params with
            {
                GrainActive = ChkGrain.IsChecked == true,
                HalationActive = ChkHalation.IsChecked == true,
                AntihalationRemoved = ChkNoRemjet.IsChecked == true,
                GlareActive = ChkGlare.IsChecked == true,
                Effects = ed.Params.Effects with { CouplersActive = ChkCouplers.IsChecked == true }
            }
        });
    }

    private void OnEffectsCommitted(double _)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with
        {
            Params = ed.Params with
            {
                Effects = ed.Params.Effects with
                {
                    Grain = SldGrainAmount.Value,
                    GrainSoftnessUm = SldGrainSoftness.Value,
                    Halation = SldHalationAmount.Value,
                    Scatter = SldHalationScatter.Value,
                    Couplers = SldCouplersAmount.Value,
                    Glare = SldGlareAmount.Value
                }
            }
        });
    }

    private void OnPrintModeChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        bool scan = ChkScanFilm.IsChecked == true;
        bool di = ChkDigitalIntermediate.IsChecked == true;
        _vm.CommitEdit(ed => ed with { Params = ed.Params with { ScanFilm = scan, DigitalIntermediate = di } });
    }

    private void OnEnlargerCommitted(double _)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with
        {
            Params = ed.Params with
            {
                PrintBrightnessStops = SldPrintBrightness.Value,
                YFilterShift = SldYFilter.Value,
                MFilterShift = SldMFilter.Value,
                PreflashExposure = SldPreflash.Value
            }
        });
    }

    private void OnEdrChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        bool on = ChkEdr.IsChecked == true;
        _vm.CommitEdit(ed => ed with { Params = ed.Params with { EdrChoice = on }, HdrChoice = on ? false : ed.HdrChoice });
    }

    private void OnHdrChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        bool on = ChkHdr.IsChecked == true;
        _vm.CommitEdit(ed => ed with { HdrChoice = on, Params = ed.Params with { EdrChoice = on ? false : ed.Params.EdrChoice } });
    }

    private void OnPullBackChanged(double value)
    {
        if (_syncing || _vm == null) return;
        _ = _vm.SolveAndApplyScenePlacementAsync(SldHighlightPull.Value, SldShadowPull.Value);
    }

    private void OnAutoFitLatitude(object sender, RoutedEventArgs e) =>
        _ = _vm?.SolveAndApplyScenePlacementAsync(null, null);

    private void OnResetLatitude(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed.ResetScope(PageResetScope.Placement, _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000)));

    private void OnSceneCurveChanged(CurveSet cs) =>
        _vm?.CommitEdit(ed => ed with { Params = ed.Params with { SceneCurve = cs } });

    private void OnResetSceneCurve(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Params = ed.Params with { SceneCurve = new CurveSet() } });

    private void OnLeakChanged(object sender, SelectionChangedEventArgs e) => CommitLeak();
    private void OnLeakCommitted(double _) => CommitLeak();
    private void OnReseedLeak(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Leak = ed.Leak with { Seed = Random.Shared.Next(1, 99999) } });

    private void CommitLeak()
    {
        if (_syncing || _vm == null || CmbLeakKind.SelectedItem is not LeakKind k) return;
        _vm.CommitEdit(ed => ed with { Leak = ed.Leak with { Kind = k, Amount = SldLeakAmount.Value, Edge = SldLeakEdge.Value } });
    }

    private void OnFilmEdgeChanged(object sender, RoutedEventArgs e) => CommitEdge();
    private void OnFilmEdgeComboChanged(object sender, SelectionChangedEventArgs e) => CommitEdge();
    private void OnFilmEdgeSliderCommitted(double _) => CommitEdge();
    private void OnEdgeTextChanged(object sender, TextChangedEventArgs e) { if (!_syncing) CommitEdge(); }

    private void CommitEdge()
    {
        if (_syncing || _vm == null) return;
        var fmt = CmbEdgeFormat.SelectedItem is ValueTuple<FilmEdgeFormat, string> f ? f.Item1 : FilmEdgeFormat.F135;
        var view = CmbEdgeView.SelectedItem is FilmEdgeView v ? v : FilmEdgeView.Strip;
        var gate = CmbEdgeGate.SelectedItem is FilmEdgeGate g ? g : FilmEdgeGate.Auto;
        var holes = CmbEdgeHoles.SelectedItem is FilmEdgeHoles h ? h : FilmEdgeHoles.Black;
        _vm.CommitEdit(ed => ed with
        {
            FilmEdge = ed.FilmEdge with
            {
                Active = ChkFilmEdge.IsChecked == true,
                Format = fmt,
                Mode = view,
                Gate = gate,
                Holes = holes,
                Fog = SldEdgeFog.Value,
                Leaks = SldEdgeLeaks.Value,
                CustomEdgeText = string.IsNullOrWhiteSpace(TxtEdgeText.Text) ? null : TxtEdgeText.Text
            }
        });
    }

    private void OnDateBackChanged(object sender, RoutedEventArgs e) => CommitDateBack();
    private void OnDateBackComboChanged(object sender, SelectionChangedEventArgs e) => CommitDateBack();
    private void OnDateBackSliderCommitted(double _) => CommitDateBack();

    private void CommitDateBack()
    {
        if (_syncing || _vm == null) return;
        var face = CmbDateFace.SelectedItem is DateBackFace f ? f : DateBackFace.Lcd;
        var pl = CmbDatePlacement.SelectedItem is DateBackPlacement p ? p : DateBackPlacement.Frame;
        var cor = CmbDateCorner.SelectedItem is DateBackCorner c ? c : DateBackCorner.BottomRight;
        var ord = CmbDateOrder.SelectedItem is DateBackOrder o ? o : DateBackOrder.Japan;
        _vm.CommitEdit(ed => ed with
        {
            DateBack = ed.DateBack with
            {
                Active = ChkDateBack.IsChecked == true,
                Style = face,
                Placement = pl,
                Corner = cor,
                Order = ord,
                Size = SldDateSize.Value,
                Brightness = SldDateBrightness.Value,
                AlsoData = ChkAlsoData.IsChecked == true
            }
        });
    }

    private void OnInteractiveCropToggle(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.ActiveTool = BtnInteractiveCrop.IsChecked == true ? CanvasInteractionTool.Crop : CanvasInteractionTool.Navigate;
    }

    private void OnRotateQuarterTurn(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Geometry = ed.Geometry with { QuarterTurns = (ed.Geometry.QuarterTurns + 1) % 4 } });

    private void OnFlipChanged(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Geometry = ed.Geometry with { FlipH = BtnFlipH.IsChecked == true, FlipV = BtnFlipV.IsChecked == true } });

    private void OnResetDevelopCrop(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Geometry = Geometry.Default });

    private void OnGeometryCommitted(double v) =>
        _vm?.CommitEdit(ed => ed with { Geometry = ed.Geometry with { RotationDeg = v } });

    private void OnDecodeChanged(object sender, RoutedEventArgs e) => CommitDecode();
    private void OnDecodeSliderCommitted(double _) => CommitDecode();

    private void OnResetDecodeWb(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Decode = ed.Decode with { TemperatureAsShot = true, TintAsShot = true, Temperature = 5500, Tint = 0 } });

    private void CommitDecode()
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with
        {
            Decode = ed.Decode with
            {
                Headroom = ChkRawHeadroom.IsChecked == true ? RawHeadroom.Headroom : RawHeadroom.Compatible16,
                LensCorrection = ChkLensCorr.IsChecked == true,
                TemperatureAsShot = Math.Abs(SldDecodeTemp.Value - ed.Decode.Temperature) < 0.5 && ed.Decode.TemperatureAsShot,
                TintAsShot = Math.Abs(SldDecodeTint.Value - ed.Decode.Tint) < 0.1 && ed.Decode.TintAsShot,
                Temperature = SldDecodeTemp.Value,
                Tint = SldDecodeTint.Value,
                CustomLens = ed.Decode.CustomLens with
                {
                    Active = Math.Abs(SldLensDistort.Value) > 1e-4 || Math.Abs(SldLensVignette.Value) > 1e-4,
                    DistortionK1 = SldLensDistort.Value,
                    VignettingK1 = SldLensVignette.Value
                }
            }
        });
    }
}
