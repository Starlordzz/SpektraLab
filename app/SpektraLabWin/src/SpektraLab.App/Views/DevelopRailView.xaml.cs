using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SpektraLab.App.Controls;
using SpektraLab.App.ViewModels;
using SpektraLab.App.Viewport;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;

namespace SpektraLab.App.Views;

public partial class DevelopRailView : UserControl
{
    private sealed record AeMethodOption(string Key, string LabelKey);

    private MainViewModel? _vm;
    private bool _syncing;
    private DispatcherTimer? _sceneCurveTimer;
    private CurveSet? _pendingSceneCurve;

    public DevelopRailView()
    {
        InitializeComponent();
        InitStaticChoices();
    }

    private void InitStaticChoices()
    {
        CmbAeMethod.ItemsSource = new AeMethodOption[]
        {
            new("custom", "Source exposure"),
            new("balanced", "Balanced"),
            new("center", "Centre"),
            new("protect_highlights", "Protect highlights"),
            new("protect_shadows", "Protect shadows")
        };
        CmbFilmSideLen.ItemsSource = new[] { 24.0, 36.0, 45.0, 56.0, 70.0, 120.0 };
        CmbLeakKind.ItemsSource = Enum.GetValues<LeakKind>();
        CmbEdgeFormat.ItemsSource = FilmEdgeFormatExtensions.All;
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
        SceneCurveEditor.GestureStarted += () => _vm?.BeginEditGesture();
        SceneCurveEditor.GestureEnded += OnSceneCurveGestureEnded;
        BindLiveSlider(SldPrintBrightness, () => CommitEnlarger(recordHistory: false));
        BindLiveSlider(SldYFilter, () => CommitEnlarger(recordHistory: false));
        BindLiveSlider(SldMFilter, () => CommitEnlarger(recordHistory: false));
        BindLiveSlider(SldPreflash, () => CommitEnlarger(recordHistory: false));
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Edit) or nameof(MainViewModel.SelectedFrame) or
                nameof(MainViewModel.LatitudeResult) or nameof(MainViewModel.LatitudeStatusText) or
                nameof(MainViewModel.ActiveTool))
            {
                RefreshFromModel();
            }
            if (e.PropertyName == nameof(MainViewModel.SelectedFrame) && TabSceneCurve.IsChecked == true)
                _ = _vm.RefreshSceneLatitudePreviewAsync();
        };
        PopulateFilmList();
        CmbPrintStock.ItemsSource = vm.StockCatalog.Papers;
        Localizer.Shared.LanguageChanged += _ => OnLanguageChanged();
        RefreshFromModel();
    }

    private void OnLanguageChanged()
    {
        if (_vm == null) return;
        bool prev = _syncing;
        _syncing = true;
        try
        {
            PopulateFilmList();
            CmbFilmStock.Items.Refresh();
            CmbPrintStock.Items.Refresh();
        }
        finally
        {
            _syncing = prev;
        }
        RefreshFromModel();
    }

    private void BindLiveSlider(DarkroomSlider slider, Action commitLive)
    {
        slider.GestureStarted += () => _vm?.BeginEditGesture();
        slider.ValueChanged += _ => { if (!_syncing) commitLive(); };
        slider.GestureEnded += () =>
        {
            if (!_syncing) commitLive();
            _vm?.EndEditGesture();
        };
    }

    private void PopulateFilmList()
    {
        if (_vm == null) return;
        bool prev = _syncing;
        _syncing = true;
        try
        {
            StockCategory cat = CatNeg.IsChecked == true ? StockCategory.ColourNegative
                : CatSlide.IsChecked == true ? StockCategory.Slide
                : CatBw.IsChecked == true ? StockCategory.BlackAndWhite
                : CatCine.IsChecked == true ? StockCategory.Cine
                : StockCategory.All;
            var list = _vm.StockCatalog.SearchFilms(TxtFilmSearch.Text, cat);
            CmbFilmStock.ItemsSource = list;
            CmbFilmStock.SelectedItem = list.FirstOrDefault(s => s.Id == _vm.Edit.Params.FilmStock);
        }
        finally
        {
            _syncing = prev;
        }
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
            string filmDesc = _vm.StockCatalog.Description(p.FilmStock);
            TxtFilmDescription.Text = filmDesc;
            TxtFilmDescription.Visibility = string.IsNullOrEmpty(filmDesc) ? Visibility.Collapsed : Visibility.Visible;

            CmbPrintStock.SelectedItem = _vm.StockCatalog.Papers.FirstOrDefault(s => s.Id == p.PrintStock);

            string? why = _vm.StockCatalog.WhyNotPrinted(p.FilmStock, p.ScanFilm, p.DigitalIntermediate);
            CmbPrintStock.IsEnabled = why == null;
            string paperDesc = why == null ? _vm.StockCatalog.Description(p.PrintStock) : "";
            TxtPaperDescription.Text = paperDesc;
            TxtPaperDescription.Visibility = string.IsNullOrEmpty(paperDesc) ? Visibility.Collapsed : Visibility.Visible;
            TxtPaperReason.Text = why ?? "";
            TxtPaperReason.ToolTip = why;
            TxtPaperReason.Visibility = string.IsNullOrEmpty(why) ? Visibility.Collapsed : Visibility.Visible;

            SldFilmExposure.Value = p.ExposureCompensationEv;
            string aeKey = !p.AutoExposure ? "custom" : (p.AutoExposureMethod ?? "balanced");
            if (CmbAeMethod.ItemsSource is AeMethodOption[] aeList)
                CmbAeMethod.SelectedItem = aeList.FirstOrDefault(x => x.Key == aeKey);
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
            if (!SldPrintBrightness.IsDragging) SldPrintBrightness.Value = p.PrintBrightnessStops;
            if (!SldYFilter.IsDragging) SldYFilter.Value = p.YFilterShift;
            if (!SldMFilter.IsDragging) SldMFilter.Value = p.MFilterShift;
            if (!SldPreflash.IsDragging) SldPreflash.Value = p.PreflashExposure;
            ChkGlare.IsChecked = p.GlareActive;
            SldGlareAmount.Value = p.Effects.Glare;

            bool isSlide = _vm.StockCatalog.IsSlide(p.FilmStock);
            ChkEdr.IsChecked = p.ResolveEdr(_vm.Settings.Data.EdrByDefault, e.HdrChoice ?? false);
            ChkHdr.IsChecked = e.EffectiveHdr(_vm.Settings.Data.HdrByDefault, _vm.Settings.Data.EdrByDefault, isSlide);

            // Scene Placement & Leak
            LatCard.Result = _vm.LatitudeResult;
            TxtLatitudeStatus.Text = _vm.LatitudeStatusText ?? "";
            TxtLatitudeStatus.Visibility = string.IsNullOrEmpty(_vm.LatitudeStatusText) ? Visibility.Collapsed : Visibility.Visible;
            if (!SldHighlightPull.IsDragging) SldHighlightPull.Value = p.SceneLatitude.HighlightPullBack;
            if (!SldShadowPull.IsDragging) SldShadowPull.Value = p.SceneLatitude.ShadowPullBack;
            if (!SceneCurveEditor.IsDragging) SceneCurveEditor.CurveSet = p.SceneCurve;
            CmbLeakKind.SelectedItem = e.Leak.Kind;
            SldLeakAmount.Value = e.Leak.Amount;
            SldLeakEdge.Value = e.Leak.Edge;

            // Edge & Date
            ChkFilmEdge.IsChecked = e.FilmEdge.Active;
            CmbEdgeFormat.SelectedItem = e.FilmEdge.Format;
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
        if (TabSceneCurve.IsChecked == true)
            _ = _vm?.RefreshSceneLatitudePreviewAsync();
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
        if (_syncing || _vm == null || CmbAeMethod.SelectedItem is not AeMethodOption sel) return;
        _vm.CommitEdit(ed => ed with
        {
            Params = ed.Params with
            {
                AutoExposure = sel.Key != "custom",
                AutoExposureMethod = sel.Key == "custom" ? ed.Params.AutoExposureMethod : sel.Key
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

    private void OnEnlargerCommitted(double _) => CommitEnlarger(recordHistory: true);

    private void CommitEnlarger(bool recordHistory)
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
        }, recordHistory: recordHistory);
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

    private void OnResetLatitude(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.CommitEdit(ed => ed.ResetScope(PageResetScope.Placement, _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000)));
        _ = _vm.RefreshSceneLatitudePreviewAsync();
    }

    private void OnSceneCurveChannelChanged(object sender, RoutedEventArgs e)
    {
        SceneCurveEditor.Channel = SceneCurLuma.IsChecked == true ? CurveChannel.Luma
            : SceneCurR.IsChecked == true ? CurveChannel.R
            : SceneCurG.IsChecked == true ? CurveChannel.G
            : SceneCurB.IsChecked == true ? CurveChannel.B
            : CurveChannel.Rgb;
    }

    private void OnSceneCurveChanged(CurveSet cs)
    {
        if (_syncing || _vm == null) return;
        if (SceneCurveEditor.IsDragging)
        {
            _pendingSceneCurve = cs;
            if (_sceneCurveTimer == null)
            {
                _sceneCurveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
                _sceneCurveTimer.Tick += (_, _) => CommitPendingSceneCurve();
            }
            if (!_sceneCurveTimer.IsEnabled)
                _sceneCurveTimer.Start();
            return;
        }

        _sceneCurveTimer?.Stop();
        _pendingSceneCurve = null;
        _vm.CommitEdit(ed => ed with { Params = ed.Params with { SceneCurve = cs } }, recordHistory: true);
    }

    private void CommitPendingSceneCurve()
    {
        _sceneCurveTimer?.Stop();
        if (_pendingSceneCurve is not { } pending || _vm == null) return;
        _pendingSceneCurve = null;
        _vm.CommitEdit(ed => ed with { Params = ed.Params with { SceneCurve = pending } }, recordHistory: false);
    }

    private void OnSceneCurveGestureEnded()
    {
        CommitPendingSceneCurve();
        _vm?.EndEditGesture();
    }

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
        var fmt = CmbEdgeFormat.SelectedItem is FilmEdgeFormat f ? f : FilmEdgeFormat.F135;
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
