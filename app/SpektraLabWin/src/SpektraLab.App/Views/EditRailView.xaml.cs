using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SpektraLab.App.Controls;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public partial class EditRailView : UserControl
{
    private MainViewModel? _vm;
    private bool _syncing;

    private enum CbZone { Master, Shadows, Midtones, Highlights }
    private CbZone _cbZone = CbZone.Master;

    private sealed record PresetChoice(string Name, EditPreset? EditPreset, LookPreset? LookPreset);

    public EditRailView()
    {
        InitializeComponent();
        CmbHslBand.ItemsSource = Enum.GetValues<HslBand>();
        CmbHslBand.SelectedIndex = 0;
        CmbMixerTarget.ItemsSource = new[] { "Red Output", "Green Output", "Blue Output" };
        CmbMixerTarget.SelectedIndex = 0;
        CmbSoftFilter.ItemsSource = new object[] { "(None)", SoftFilter.BlackMist, SoftFilter.WhiteMist, SoftFilter.Glimmer, SoftFilter.Bloom };
        CmbSoftStrength.ItemsSource = SoftFilterExtensions.Strengths;
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        CbWheel.GestureStarted += () => _vm?.BeginEditGesture();
        CbWheel.GestureEnded += () => _vm?.EndEditGesture();
        EditCurveEditor.GestureStarted += () => _vm?.BeginEditGesture();
        EditCurveEditor.GestureEnded += () => _vm?.EndEditGesture();

        foreach (var slider in new[]
        {
            SldTemp, SldTint, SldExp, SldContrast, SldBrightness,
            SldHighlights, SldShadows, SldWhites, SldBlacks, SldSat, SldVib
        })
        {
            BindLiveSlider(slider, () => CommitLight(recordHistory: false));
        }

        BindLiveSlider(SldCbLum, () => CommitCbLum(SldCbLum.Value, recordHistory: false));

        foreach (var slider in new[] { SldHslHue, SldHslSat, SldHslLum })
            BindLiveSlider(slider, () => CommitHsl(recordHistory: false));

        foreach (var slider in new[] { SldMixR, SldMixG, SldMixB })
            BindLiveSlider(slider, () => CommitMixer(recordHistory: false));

        BindLiveSlider(SldLutIntensity, () => CommitLutIntensity(recordHistory: false));

        foreach (var slider in new[] { SldVigAmount, SldVigMid, SldSharpenAmt })
            BindLiveSlider(slider, () => CommitLensL2(recordHistory: false));

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.HistogramBins))
                HistView.Bins = _vm?.HistogramBins;
            else if (e.PropertyName is nameof(MainViewModel.Edit) or nameof(MainViewModel.HasClipboard) or nameof(MainViewModel.SampledRgbText))
                RefreshFromModel();
        };
        Localizer.Shared.LanguageChanged += _ => { RefreshPresets(); RefreshFromModel(); };
        RefreshLuts();
        RefreshPresets();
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

    private static void SetSlider(DarkroomSlider slider, double value)
    {
        if (!slider.IsDragging) slider.Value = value;
    }

    private void RefreshLuts()
    {
        if (_vm == null) return;
        CmbLuts.ItemsSource = _vm.PresetStore.LoadLuts();
    }

    private void RefreshPresets()
    {
        if (_vm == null) return;
        var items = new List<PresetChoice>();
        foreach (var ep in _vm.PresetStore.LoadEditPresets())
            items.Add(new($"{Localizer.L("[Edit]")} {ep.Name}", ep, null));
        foreach (var lp in _vm.PresetStore.LoadLookPresets())
            items.Add(new($"{Localizer.L("[Combo]")} {lp.Name}", null, lp));
        CmbSavedPresets.ItemsSource = items;
    }

    public void RefreshFromModel()
    {
        if (_vm == null) return;
        _syncing = true;
        try
        {
            HistView.Bins = _vm.HistogramBins;
            TxtSampler.Text = _vm.SampledRgbText;
            BtnPasteSettings.IsEnabled = _vm.HasClipboard && _vm.CanMutateFrame;
            BtnPasteSettings.ToolTip = Localizer.L(_vm.HasClipboard ? "Apply clipboard groups" : "Copy settings from a frame first");

            var adj = _vm.Edit.Adjustments;
            ChkLayer2Enabled.IsChecked = adj.Enabled;
            SetSlider(SldTemp, adj.Temperature);
            SetSlider(SldTint, adj.Tint);
            SetSlider(SldExp, adj.Exposure);
            SetSlider(SldContrast, adj.Contrast);
            SetSlider(SldBrightness, adj.Brightness);
            SetSlider(SldHighlights, adj.Highlights);
            SetSlider(SldShadows, adj.Shadows);
            SetSlider(SldWhites, adj.Whites);
            SetSlider(SldBlacks, adj.Blacks);
            SetSlider(SldSat, adj.Saturation);
            SetSlider(SldVib, adj.Vibrance);

            var zone = GetZone(adj.ColorBalance);
            if (!CbWheel.IsDragging)
            {
                CbWheel.HueDeg = zone.HueDeg;
                CbWheel.Saturation = zone.Saturation;
            }
            SetSlider(SldCbLum, zone.Luminance);

            if (CmbHslBand.SelectedItem is HslBand hb)
            {
                var b = adj.Hsl[hb];
                SetSlider(SldHslHue, b.Hue);
                SetSlider(SldHslSat, b.Saturation);
                SetSlider(SldHslLum, b.Luminance);
            }

            var row = CmbMixerTarget.SelectedIndex switch
            {
                1 => adj.ChannelMixer.Green,
                2 => adj.ChannelMixer.Blue,
                _ => adj.ChannelMixer.Red
            };
            SetSlider(SldMixR, row.RedOffset);
            SetSlider(SldMixG, row.GreenOffset);
            SetSlider(SldMixB, row.BlueOffset);

            if (!EditCurveEditor.IsDragging) EditCurveEditor.CurveSet = adj.Curves;
            ChkLutOn.IsChecked = adj.Lut?.On == true;
            SetSlider(SldLutIntensity, adj.Lut?.Intensity ?? 1.0);

            CmbSoftFilter.SelectedItem = _vm.Edit.Lens.Filter.HasValue ? (object)_vm.Edit.Lens.Filter.Value : "(None)";
            CmbSoftStrength.SelectedItem = _vm.Edit.Lens.Strength;
            SetSlider(SldVigAmount, adj.VignetteAmount);
            SetSlider(SldVigMid, adj.VignetteMidpoint);
            SetSlider(SldSharpenAmt, adj.SharpenAmount);
        }
        finally
        {
            _syncing = false;
        }
    }

    private ColorBalanceZone GetZone(ColorBalanceSettings cb) => _cbZone switch
    {
        CbZone.Shadows => cb.Shadows,
        CbZone.Midtones => cb.Midtones,
        CbZone.Highlights => cb.Highlights,
        _ => cb.Master
    };

    private ColorBalanceSettings WithZone(ColorBalanceSettings cb, ColorBalanceZone z) => _cbZone switch
    {
        CbZone.Shadows => cb with { Shadows = z },
        CbZone.Midtones => cb with { Midtones = z },
        CbZone.Highlights => cb with { Highlights = z },
        _ => cb with { Master = z }
    };

    private void OnSubTabClick(object sender, RoutedEventArgs e)
    {
        PanelLight.Visibility = TabLight.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelColour.Visibility = TabColour.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCurveLut.Visibility = TabCurveLut.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelLensCrop.Visibility = TabLensCrop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnEnabledChanged(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Adjustments = ed.Adjustments with { Enabled = ChkLayer2Enabled.IsChecked == true } });

    private void OnLightCommitted(double _) => CommitLight(recordHistory: true);

    private void CommitLight(bool recordHistory)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with
        {
            Adjustments = ed.Adjustments with
            {
                Temperature = SldTemp.Value,
                Tint = SldTint.Value,
                Exposure = SldExp.Value,
                Contrast = SldContrast.Value,
                Brightness = SldBrightness.Value,
                Highlights = SldHighlights.Value,
                Shadows = SldShadows.Value,
                Whites = SldWhites.Value,
                Blacks = SldBlacks.Value,
                Saturation = SldSat.Value,
                Vibrance = SldVib.Value
            }
        }, recordHistory: recordHistory);
    }

    private void OnResetLight(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed.ResetScope(PageResetScope.Light, _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000)));

    private void OnCbZoneChanged(object sender, RoutedEventArgs e)
    {
        _cbZone = CbShadows.IsChecked == true ? CbZone.Shadows
            : CbMid.IsChecked == true ? CbZone.Midtones
            : CbHigh.IsChecked == true ? CbZone.Highlights
            : CbZone.Master;
        RefreshFromModel();
    }

    private void OnColorWheelChanged(double hueDeg, double sat)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed =>
        {
            var cur = GetZone(ed.Adjustments.ColorBalance);
            var next = cur with { HueDeg = hueDeg, Saturation = sat };
            return ed with { Adjustments = ed.Adjustments with { ColorBalance = WithZone(ed.Adjustments.ColorBalance, next) } };
        }, recordHistory: !CbWheel.IsDragging);
    }

    private void OnCbLumCommitted(double lum) => CommitCbLum(lum, recordHistory: true);

    private void CommitCbLum(double lum, bool recordHistory)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed =>
        {
            var cur = GetZone(ed.Adjustments.ColorBalance);
            var next = cur with { Luminance = lum };
            return ed with { Adjustments = ed.Adjustments with { ColorBalance = WithZone(ed.Adjustments.ColorBalance, next) } };
        }, recordHistory: recordHistory);
    }

    private void OnHslBandChanged(object sender, SelectionChangedEventArgs e) => RefreshFromModel();

    private void OnHslCommitted(double _) => CommitHsl(recordHistory: true);

    private void CommitHsl(bool recordHistory)
    {
        if (_syncing || _vm == null || CmbHslBand.SelectedItem is not HslBand hb) return;
        _vm.CommitEdit(ed => ed with
        {
            Adjustments = ed.Adjustments with
            {
                Hsl = ed.Adjustments.Hsl.WithBand(hb, new HslAdjustment(SldHslHue.Value, SldHslSat.Value, SldHslLum.Value))
            }
        }, recordHistory: recordHistory);
    }

    private void OnMixerTargetChanged(object sender, SelectionChangedEventArgs e) => RefreshFromModel();

    private void OnMixerCommitted(double _) => CommitMixer(recordHistory: true);

    private void CommitMixer(bool recordHistory)
    {
        if (_syncing || _vm == null) return;
        var row = new ChannelMixerRow(SldMixR.Value, SldMixG.Value, SldMixB.Value);
        _vm.CommitEdit(ed =>
        {
            var cm = CmbMixerTarget.SelectedIndex switch
            {
                1 => ed.Adjustments.ChannelMixer with { Green = row },
                2 => ed.Adjustments.ChannelMixer with { Blue = row },
                _ => ed.Adjustments.ChannelMixer with { Red = row }
            };
            return ed with { Adjustments = ed.Adjustments with { ChannelMixer = cm } };
        }, recordHistory: recordHistory);
    }

    private void OnResetColour(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed.ResetScope(PageResetScope.Colour, _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000)));

    private void OnCurveChannelChanged(object sender, RoutedEventArgs e)
    {
        EditCurveEditor.Channel = CurLuma.IsChecked == true ? CurveChannel.Luma
            : CurR.IsChecked == true ? CurveChannel.R
            : CurG.IsChecked == true ? CurveChannel.G
            : CurB.IsChecked == true ? CurveChannel.B
            : CurveChannel.Rgb;
    }

    private void OnEditCurveChanged(CurveSet cs)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with { Adjustments = ed.Adjustments with { Curves = cs } },
            recordHistory: !EditCurveEditor.IsDragging);
    }

    private void OnResetCurve(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed.ResetScope(PageResetScope.Curve, _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000)));

    private void OnImportLutClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var dlg = new OpenFileDialog { Filter = $"{Localizer.L("3D LUT")} (*.cube)|*.cube" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var asset = _vm.PresetStore.ImportLutFile(dlg.FileName);
            RefreshLuts();
            _vm.CommitEdit(ed => ed with
            {
                Adjustments = ed.Adjustments with
                {
                    Lut = new LutReference { AssetId = asset.Id, Name = asset.Name, FilePath = asset.StoredFilePath, On = true, Intensity = SldLutIntensity.Value }
                }
            });
        }
        catch (Exception ex)
        {
            _vm.ReportError(Localizer.L("LUT Import Failed: %@", ex.Message));
        }
    }

    private void OnClearLutClick(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed.ResetScope(PageResetScope.Lut, _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000)));

    private void OnLutSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null || CmbLuts.SelectedItem is not ImportedLutAsset asset) return;
        _vm.CommitEdit(ed => ed with
        {
            Adjustments = ed.Adjustments with
            {
                Lut = new LutReference { AssetId = asset.Id, Name = asset.Name, FilePath = asset.StoredFilePath, On = ChkLutOn.IsChecked != false, Intensity = SldLutIntensity.Value, Encoding = asset.Encoding }
            }
        });
    }

    private void OnLutParamsChanged(object sender, RoutedEventArgs e) => CommitLutIntensity(recordHistory: true);
    private void OnLutIntensityCommitted(double _) => CommitLutIntensity(recordHistory: true);

    private void CommitLutIntensity(bool recordHistory)
    {
        if (_syncing || _vm == null || _vm.Edit.Adjustments.Lut == null) return;
        _vm.CommitEdit(ed => ed with
        {
            Adjustments = ed.Adjustments with
            {
                Lut = ed.Adjustments.Lut! with { On = ChkLutOn.IsChecked == true, Intensity = SldLutIntensity.Value }
            }
        }, recordHistory: recordHistory);
    }

    private void OnSoftFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        SoftFilter? filter = CmbSoftFilter.SelectedItem is SoftFilter sf ? sf : null;
        double str = CmbSoftStrength.SelectedItem is double d ? d : 0.5;
        _vm.CommitEdit(ed => ed with { Lens = ed.Lens with { Filter = filter, Strength = str } });
    }

    private void OnLensL2Committed(double _) => CommitLensL2(recordHistory: true);

    private void CommitLensL2(bool recordHistory)
    {
        if (_syncing || _vm == null) return;
        _vm.CommitEdit(ed => ed with
        {
            Adjustments = ed.Adjustments with
            {
                VignetteAmount = SldVigAmount.Value,
                VignetteMidpoint = SldVigMid.Value,
                SharpenAmount = SldSharpenAmt.Value
            }
        }, recordHistory: recordHistory);
    }

    private void OnCopySettings(object sender, RoutedEventArgs e) => _vm?.CopySettings();
    private void OnPasteSettings(object sender, RoutedEventArgs e) => _vm?.PasteSettingsToCurrent();

    private void OnSaveEditPreset(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var list = _vm.PresetStore.LoadEditPresets();
        list.Add(new EditPreset { Name = Localizer.L("Preset %d", list.Count + 1), Groups = EditPresetGroups.All, Adjustments = _vm.Edit.Adjustments });
        _vm.PresetStore.SaveEditPresets(list);
        RefreshPresets();
    }

    private void OnSaveCombination(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var list = _vm.PresetStore.LoadLookPresets();
        list.Add(new LookPreset { Name = Localizer.L("Look %d", list.Count + 1), Clip = new SettingsClip(ClipboardGroups.All, _vm.Edit) });
        _vm.PresetStore.SaveLookPresets(list);
        RefreshPresets();
    }

    private void OnApplyPresetOrCombo(object sender, RoutedEventArgs e)
    {
        if (_vm == null || CmbSavedPresets.SelectedItem is not PresetChoice choice) return;
        if (choice.EditPreset != null)
            _vm.CommitEdit(ed => ed with { Adjustments = choice.EditPreset.ApplyTo(ed.Adjustments) });
        else if (choice.LookPreset != null)
            _vm.CommitEdit(ed => ed.ApplyClip(choice.LookPreset.Clip, _vm.OpenSession?.SourceSize ?? new PixelSize(3000, 2000)));
    }
}
