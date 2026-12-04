using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SpektraLab.App.ViewModels;
using SpektraLab.App.Viewport;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;

namespace SpektraLab.App.Views;

public partial class LayersRailView : UserControl
{
    private MainViewModel? _vm;
    private bool _syncing;

    public double CurrentBrushRadius => SldBrushRadius.Value;
    public double CurrentRepairRadius => SldRepairRadius.Value;

    public LayersRailView()
    {
        InitializeComponent();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Edit) or nameof(MainViewModel.ActiveTool) or nameof(MainViewModel.MaskOverlay) or nameof(MainViewModel.SelectedLayerIndex) or nameof(MainViewModel.SelectedWatermarkIndex))
                RefreshFromModel();
        };
        Localizer.Shared.LanguageChanged += _ => RefreshFromModel();
        RefreshFromModel();
    }

    public void RefreshFromModel()
    {
        if (_vm == null) return;
        _syncing = true;
        try
        {
            var items = _vm.Edit.Layers.Items;
            int sel = Math.Clamp(_vm.SelectedLayerIndex, -1, items.Count - 1);
            LstLayers.ItemsSource = items;
            LstLayers.SelectedIndex = sel;

            if (sel >= 0 && sel < items.Count)
            {
                var l = items[sel];
                ChkLayerOn.IsChecked = l.On;
                ChkLayerInvert.IsChecked = l.Invert;
                SldLayerOpacity.Value = l.Opacity;
                SldLayerFeather.Value = l.Feather;

                SceneDeltasBox.Visibility = l.Stage == LayerStage.Scene ? Visibility.Visible : Visibility.Collapsed;
                EditDeltasBox.Visibility = l.Stage == LayerStage.Edit ? Visibility.Visible : Visibility.Collapsed;

                SldScExp.Value = l.Scene.Exposure;
                SldScTemp.Value = l.Scene.Temperature;
                SldScTint.Value = l.Scene.Tint;

                SldEdExp.Value = l.Print.Exposure;
                SldEdContrast.Value = l.Print.Contrast;
                SldEdBrightness.Value = l.Print.Brightness;
                SldEdHighlights.Value = l.Print.Highlights;
                SldEdShadows.Value = l.Print.Shadows;
                SldEdWhites.Value = l.Print.Whites;
                SldEdBlacks.Value = l.Print.Blacks;
                SldEdSat.Value = l.Print.Saturation;
                SldEdVib.Value = l.Print.Vibrance;
                SldEdTemp.Value = l.Print.Temperature;
                SldEdTint.Value = l.Print.Tint;
            }

            ToolBrush.IsChecked = _vm.ActiveTool == CanvasInteractionTool.Brush;
            ToolEraser.IsChecked = _vm.ActiveTool == CanvasInteractionTool.Eraser;
            ToolLinear.IsChecked = _vm.ActiveTool == CanvasInteractionTool.LinearGradient;
            ToolRadial.IsChecked = _vm.ActiveTool == CanvasInteractionTool.RadialGradient;
            BtnRubyOverlay.IsChecked = _vm.MaskOverlay;

            // Repair
            var repLayer = _vm.Edit.Repairs.FirstOrDefault();
            ChkRepairVisible.IsChecked = repLayer?.On ?? true;
            ToolSpotRepair.IsChecked = _vm.ActiveTool == CanvasInteractionTool.SpotRepair;
            int totalSpots = _vm.Edit.Repairs.Sum(r => r.Spots.Count);
            TxtRepairCount.Text = Localizer.L("%d spot(s) placed", totalSpots);

            // Watermark
            var wms = _vm.Edit.Watermarks;
            LstWatermarks.ItemsSource = wms;
            int wsel = Math.Clamp(_vm.SelectedWatermarkIndex, -1, wms.Count - 1);
            LstWatermarks.SelectedIndex = wsel;
            ToolWatermarkDrag.IsChecked = _vm.ActiveTool == CanvasInteractionTool.Watermark;
            if (wsel >= 0 && wsel < wms.Count)
            {
                var w = wms[wsel];
                ChkWmOn.IsChecked = w.On;
                if (TxtWmText.Text != w.Text) TxtWmText.Text = w.Text;
                SldWmSize.Value = w.Size;
                SldWmOpacity.Value = w.Opacity;
                SldWmRotation.Value = w.RotationRad * 180.0 / Math.PI;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnSubTabClick(object sender, RoutedEventArgs e)
    {
        PanelMasks.Visibility = TabMasks.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelRepair.Visibility = TabRepair.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelWatermark.Visibility = TabWatermark.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddLayer(LayerStage stage)
    {
        if (_vm == null) return;
        int sameStage = _vm.Edit.Layers.Items.Count(l => l.Stage == stage);
        if (sameStage >= LocalLayer.MaxPerStage)
        {
            _vm.ReportError(Localizer.L("Maximum %d layers per stage.", LocalLayer.MaxPerStage));
            return;
        }
        var layer = new LocalLayer
        {
            Stage = stage,
            Name = stage == LayerStage.Scene ? Localizer.L("Scene Mask %d", sameStage + 1) : Localizer.L("Edit Mask %d", sameStage + 1),
            Linear = new LinearGradientMask(0, 0, 0, 1) // starts with full gradient ready to refine
        };
        var nextList = _vm.Edit.Layers.Items.Append(layer).ToList();
        _vm.SelectedLayerIndex = nextList.Count - 1;
        _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = nextList } }, true, Localizer.L("Add Layer"));
    }

    private void OnAddSceneMask(object sender, RoutedEventArgs e) => AddLayer(LayerStage.Scene);
    private void OnAddEditMask(object sender, RoutedEventArgs e) => AddLayer(LayerStage.Edit);

    private void OnLayerSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        _vm.SelectedLayerIndex = LstLayers.SelectedIndex;
    }

    private void MutateSelectedLayer(Func<LocalLayer, LocalLayer> fn)
    {
        if (_syncing || _vm == null) return;
        int idx = LstLayers.SelectedIndex;
        var items = _vm.Edit.Layers.Items.ToList();
        if (idx < 0 || idx >= items.Count) return;
        items[idx] = fn(items[idx]);
        _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = items } });
    }

    private void OnLayerMetaChanged(object sender, RoutedEventArgs e) =>
        MutateSelectedLayer(l => l with { On = ChkLayerOn.IsChecked == true, Invert = ChkLayerInvert.IsChecked == true });

    private void OnLayerSliderCommitted(double value) =>
        MutateSelectedLayer(l => l with { Opacity = SldLayerOpacity.Value, Feather = SldLayerFeather.Value });

    private void OnDeleteLayer(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        int idx = LstLayers.SelectedIndex;
        var items = _vm.Edit.Layers.Items.ToList();
        if (idx < 0 || idx >= items.Count) return;
        items.RemoveAt(idx);
        _vm.SelectedLayerIndex = Math.Min(idx, items.Count - 1);
        _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = items } });
    }

    private void OnMaskToolClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        if (ReferenceEquals(sender, ToolBrush))
            _vm.ActiveTool = ToolBrush.IsChecked == true ? CanvasInteractionTool.Brush : CanvasInteractionTool.Navigate;
        else if (ReferenceEquals(sender, ToolEraser))
            _vm.ActiveTool = ToolEraser.IsChecked == true ? CanvasInteractionTool.Eraser : CanvasInteractionTool.Navigate;
        else if (ReferenceEquals(sender, ToolLinear))
            _vm.ActiveTool = ToolLinear.IsChecked == true ? CanvasInteractionTool.LinearGradient : CanvasInteractionTool.Navigate;
        else if (ReferenceEquals(sender, ToolRadial))
            _vm.ActiveTool = ToolRadial.IsChecked == true ? CanvasInteractionTool.RadialGradient : CanvasInteractionTool.Navigate;
    }

    private async void OnAutoSubjectMask(object sender, RoutedEventArgs e)
    {
        if (_vm?.OpenSession == null) return;
        int idx = LstLayers.SelectedIndex;
        if (idx < 0 || idx >= _vm.Edit.Layers.Items.Count)
        {
            AddLayer(LayerStage.Edit);
            idx = _vm.SelectedLayerIndex;
        }
        ushort[] subj = await _vm.OpenSession.ComputeSaliencySubjectMaskAsync(512, 512);
        var items = _vm.Edit.Layers.Items.ToList();
        if (idx >= 0 && idx < items.Count)
        {
            items[idx] = items[idx] with
            {
                Linear = null,
                Radial = null,
                Strokes = [],
                SubjectMask = subj,
                SubjectMaskWidth = 512,
                SubjectMaskHeight = 512
            };
            _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = items } }, true, Localizer.L("Subject Mask"));
        }
    }

    private void OnToggleOverlay(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.MaskOverlay = BtnRubyOverlay.IsChecked == true;
    }

    private void OnBrushRadiusChanged(double v) => _ = v;

    private void OnSceneDeltaCommitted(double value) =>
        MutateSelectedLayer(l => l with
        {
            Scene = new SceneDeltas
            {
                Exposure = SldScExp.Value,
                Temperature = SldScTemp.Value,
                Tint = SldScTint.Value
            }
        });

    private void OnEditDeltaCommitted(double value) =>
        MutateSelectedLayer(l => l with
        {
            Print = new PrintDeltas
            {
                Exposure = SldEdExp.Value,
                Contrast = SldEdContrast.Value,
                Brightness = SldEdBrightness.Value,
                Highlights = SldEdHighlights.Value,
                Shadows = SldEdShadows.Value,
                Whites = SldEdWhites.Value,
                Blacks = SldEdBlacks.Value,
                Saturation = SldEdSat.Value,
                Vibrance = SldEdVib.Value,
                Temperature = SldEdTemp.Value,
                Tint = SldEdTint.Value
            }
        });

    private void OnSpotRepairToggle(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.ActiveTool = ToolSpotRepair.IsChecked == true ? CanvasInteractionTool.SpotRepair : CanvasInteractionTool.Navigate;
    }

    private void OnRepairVisibleChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        bool on = ChkRepairVisible.IsChecked == true;
        var next = _vm.Edit.Repairs.Select(r => r with { On = on }).ToList();
        _vm.CommitEdit(ed => ed with { Repairs = next });
    }

    private void OnUndoSpot(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.Edit.Repairs.Count == 0) return;
        var layers = _vm.Edit.Repairs.ToList();
        var last = layers[0];
        if (last.Spots.Count == 0) return;
        var spots = last.Spots.ToList();
        spots.RemoveAt(spots.Count - 1);
        layers[0] = last with { Spots = spots };
        _vm.CommitEdit(ed => ed with { Repairs = layers });
    }

    private void OnClearSpots(object sender, RoutedEventArgs e) =>
        _vm?.CommitEdit(ed => ed with { Repairs = [] });

    private void OnAddTextWatermark(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.Edit.Watermarks.Count >= WatermarkPlacement.MaxPerFrame) return;
        var list = _vm.Edit.Watermarks.ToList();
        list.Add(new WatermarkPlacement { Kind = WatermarkKind.Text, Text = "{camera} · {film}" });
        _vm.SelectedWatermarkIndex = list.Count - 1;
        _vm.ActiveTool = CanvasInteractionTool.Watermark;
        _vm.CommitEdit(ed => ed with { Watermarks = list });
    }

    private void OnAddImageWatermark(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.Edit.Watermarks.Count >= WatermarkPlacement.MaxPerFrame) return;
        var dlg = new OpenFileDialog { Filter = $"{Localizer.L("PNG Logo")} (*.png)|*.png|{Localizer.L("All Images")}|*.png;*.jpg;*.jpeg" };
        if (dlg.ShowDialog() != true) return;
        var list = _vm.Edit.Watermarks.ToList();
        list.Add(new WatermarkPlacement { Kind = WatermarkKind.Image, Text = System.IO.Path.GetFileName(dlg.FileName), ImagePath = dlg.FileName });
        _vm.SelectedWatermarkIndex = list.Count - 1;
        _vm.ActiveTool = CanvasInteractionTool.Watermark;
        _vm.CommitEdit(ed => ed with { Watermarks = list });
    }

    private void OnWatermarkToolToggle(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.ActiveTool = ToolWatermarkDrag.IsChecked == true ? CanvasInteractionTool.Watermark : CanvasInteractionTool.Navigate;
    }

    private void OnWatermarkSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _vm == null) return;
        _vm.SelectedWatermarkIndex = LstWatermarks.SelectedIndex;
    }

    private void MutateSelectedWatermark(Func<WatermarkPlacement, WatermarkPlacement> fn)
    {
        if (_syncing || _vm == null) return;
        int idx = LstWatermarks.SelectedIndex;
        var list = _vm.Edit.Watermarks.ToList();
        if (idx < 0 || idx >= list.Count) return;
        list[idx] = fn(list[idx]);
        _vm.CommitEdit(ed => ed with { Watermarks = list });
    }

    private void OnWmPropsChanged(object sender, RoutedEventArgs e) =>
        MutateSelectedWatermark(w => w with { On = ChkWmOn.IsChecked == true });

    private void OnWmTextChanged(object sender, TextChangedEventArgs e) =>
        MutateSelectedWatermark(w => w with { Text = TxtWmText.Text });

    private void OnWmSliderCommitted(double value) =>
        MutateSelectedWatermark(w => w with
        {
            Size = SldWmSize.Value,
            Opacity = SldWmOpacity.Value,
            RotationRad = SldWmRotation.Value * Math.PI / 180.0
        });

    private void OnInsertToken(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tok })
            TxtWmText.Text = string.IsNullOrEmpty(TxtWmText.Text) ? tok : $"{TxtWmText.Text} {tok}";
    }

    private void OnDeleteWatermark(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        int idx = LstWatermarks.SelectedIndex;
        var list = _vm.Edit.Watermarks.ToList();
        if (idx < 0 || idx >= list.Count) return;
        list.RemoveAt(idx);
        _vm.SelectedWatermarkIndex = Math.Min(idx, list.Count - 1);
        _vm.CommitEdit(ed => ed with { Watermarks = list });
    }
}
