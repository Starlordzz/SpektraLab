using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SpektraLab.Core.Catalog;

namespace SpektraLab.Core.Model;

public enum ChangeImpact
{
    None,
    ViewOnly,
    Layer2Only,
    LivePrintOnly,
    Reprint,
    Redevelop,
    Redecode
}

public sealed record WireContext(
    int BodySeed = 19,
    double FNumber = 0.0,
    bool DiBlueCompensation = false,
    bool EdrByDefault = false,
    bool HdrByDefault = false,
    bool CropRemapsFrame = false,
    string DefaultEdgeText = "",
    string DefaultDateText = "",
    string PerforationDataText = "",
    string SceneLayersStamp = "");

/// <summary>
/// Builds deterministic sorted-key <c>params_delta_json</c> matching <c>engine/src/core/params.cpp</c>
/// <c>kFields[]</c> short names, <c>FilmParams.swift</c>, and <c>FilmParams.sometimesSent</c>.
/// </summary>
public static class EngineWire
{
    public static readonly IReadOnlySet<string> LiveMutableFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "print_exposure",
        "m_filter_shift",
        "y_filter_shift",
        "preflash_exposure",
        "filter_shift_scale"
    };

    public static readonly IReadOnlyDictionary<string, object> SometimesSentRests =
        new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["scan_hdr_stretch"] = false,
            ["scan_hdr_headroom"] = 0.0,
            ["scan_hdr_output_scale"] = 1.0,
            ["grain_seed"] = 0.0,
            ["leak_kind"] = "off",
            ["diffusion_filter_active"] = false,
            ["lens_aberrations_active"] = false,
            ["overscan_falloff"] = 0.0,
            ["overscan_perforation"] = "none",
            ["date_imprint_data_placement"] = "gap",
            ["leak_seed"] = 0.0,
            ["leak_edge"] = 0.0,
            ["scene_layers"] = ""
        };

    public static List<(string Name, object Value, WireLayer Layer)> BuildFields(
        FrameEdit edit,
        WireContext ctx,
        StockCatalog? catalog = null)
    {
        var cat = catalog ?? StockCatalog.Shared;
        var p = edit.Params;
        bool isSlide = cat.IsSlide(p.FilmStock);
        bool scanFilm = p.EffectiveScanFilm(isSlide);
        bool di = p.DigitalIntermediate && !scanFilm && !isSlide;
        bool edr = p.EffectiveExtendedDynamicRange(ctx.EdrByDefault, edit.HdrChoice ?? false, isSlide);

        var firstPlacement = p.PlacementIsRight ? p.SceneLatitudeOther : p.SceneLatitude;
        var secondPlacement = p.PlacementIsRight ? p.SceneLatitude : p.SceneLatitudeOther;

        var fields = new List<(string Name, object Value, WireLayer Layer)>(72)
        {
            ("film_stock", p.FilmStock, WireLayer.Shoot),
            ("print_stock", p.PrintStock, WireLayer.Print),
            ("exposure_compensation_ev", p.ExposureCompensationEv.Clamp(-8.0, 8.0), WireLayer.Shoot),
        };

        if (!string.IsNullOrEmpty(p.AutoExposureMethod))
            fields.Add(("auto_exposure_method", p.AutoExposureMethod, WireLayer.Shoot));

        fields.AddRange([
            ("auto_exposure", p.AutoExposure, WireLayer.Shoot),
            ("film_format_mm", EffectiveFilmFormatMm(edit, ctx.CropRemapsFrame), WireLayer.Shoot),
            ("grain_active", p.GrainActive, WireLayer.Shoot),
            ("grain_sublayers_active", p.GrainActive && p.Effects.GrainLayered, WireLayer.Shoot),
            ("halation_active", p.HalationActive, WireLayer.Shoot),
            ("antihalation_removed", p.AntihalationRemoved, WireLayer.Shoot),

            ("print_exposure", FilmParams.PrintExposureWire(p.PrintBrightnessStops), WireLayer.Print),
            ("y_filter_shift", p.YFilterShift.Clamp(-1.0, 1.0), WireLayer.Print),
            ("m_filter_shift", p.MFilterShift.Clamp(-1.0, 1.0), WireLayer.Print),
            ("filter_shift_scale", FilmParams.FilterShiftCC, WireLayer.Print),
            ("glare_active", p.GlareActive && p.PrintEffects, WireLayer.Print),
            ("scan_film", scanFilm, WireLayer.Print),
            ("extended_dynamic_range", edr, WireLayer.Print),
            ("preflash_exposure", p.PrintEffects ? p.PreflashExposure.Clamp(0.0, FilmParams.PreflashMax) : 0.0, WireLayer.Print),

            ("contrast_mask_active", false, WireLayer.Print),
            ("contrast_mask_highlights", p.ContrastMask.Highlights, WireLayer.Print),
            ("contrast_mask_shadows", p.ContrastMask.Shadows, WireLayer.Print),
            ("contrast_mask_core", p.ContrastMask.Core, WireLayer.Print),
            ("contrast_mask_scale", p.ContrastMask.Scale.Clamp(0.002, 0.12), WireLayer.Print),
            ("contrast_mask_scheme", p.ContrastMask.Scheme, WireLayer.Print),

            ("scene_latitude_active", firstPlacement.Active && !(di && !scanFilm), WireLayer.Shoot),
            ("scene_latitude_norm", firstPlacement.Norm, WireLayer.Shoot),
            ("scene_latitude_highlight_knee", firstPlacement.HighlightKnee, WireLayer.Shoot),
            ("scene_latitude_highlight_room", firstPlacement.HighlightRoom, WireLayer.Shoot),
            ("scene_latitude_shadow_knee", firstPlacement.ShadowKnee, WireLayer.Shoot),
            ("scene_latitude_shadow_room", firstPlacement.ShadowRoom, WireLayer.Shoot),
            ("scene_latitude_rolloff", firstPlacement.Rolloff, WireLayer.Shoot),
            ("scene_latitude_max_lift", firstPlacement.MaxLift, WireLayer.Shoot),
            ("scene_curve", p.SceneCurveWire, WireLayer.Shoot),

            ("halation_amount", p.Effects.Halation.Clamp(0.0, 4.0), WireLayer.Shoot),
            ("halation_scatter_amount", p.Effects.Scatter.Clamp(0.0, 1.0), WireLayer.Shoot),
            ("grain_softness_um", p.Effects.GrainSoftnessUm.Clamp(0.0, 16.0), WireLayer.Shoot),
            ("grain_amount", p.Effects.Grain.Clamp(0.0, 2.0), WireLayer.Shoot),
            ("dir_couplers_active", p.Effects.CouplersActive, WireLayer.Shoot),
            ("dir_couplers_amount", p.Effects.Couplers.Clamp(0.0, 1.5), WireLayer.Shoot),
            ("glare_amount", p.Effects.Glare.Clamp(0.0, 30.0), WireLayer.Print),

            ("digital_intermediate", p.DigitalIntermediate, WireLayer.Print),
            ("digital_intermediate_blue_compensation", p.DigitalIntermediate && ctx.DiBlueCompensation, WireLayer.Print),
        ]);

        if (p.PairSplit > 0.0)
        {
            fields.AddRange([
                ("scene_latitude_split", p.PairSplit.Clamp(0.0, 1.0), WireLayer.Shoot),
                ("scene_latitude_b_active", secondPlacement.Active && !(di && !scanFilm), WireLayer.Shoot),
                ("scene_latitude_b_highlight_knee", secondPlacement.HighlightKnee, WireLayer.Shoot),
                ("scene_latitude_b_highlight_room", secondPlacement.HighlightRoom, WireLayer.Shoot),
                ("scene_latitude_b_shadow_knee", secondPlacement.ShadowKnee, WireLayer.Shoot),
                ("scene_latitude_b_shadow_room", secondPlacement.ShadowRoom, WireLayer.Shoot),
            ]);
        }

        // Host cuts perspective or Film Edge turns on CPU before open; otherwise geometry rides GPU wire.
        bool hostHandlesGeometry = edit.FilmEdge.Effective || edit.Geometry.HasPerspective;
        var g = hostHandlesGeometry ? Geometry.Default : edit.Geometry;
        fields.AddRange([
            ("geometry_crop_x", g.Crop.X.Clamp(0.0, 1.0), WireLayer.Shoot),
            ("geometry_crop_y", g.Crop.Y.Clamp(0.0, 1.0), WireLayer.Shoot),
            ("geometry_crop_w", g.Crop.W.Clamp(0.05, 1.0), WireLayer.Shoot),
            ("geometry_crop_h", g.Crop.H.Clamp(0.05, 1.0), WireLayer.Shoot),
            ("geometry_rotation_deg", g.RotationDeg.Clamp(-45.0, 45.0), WireLayer.Shoot),
            ("geometry_quarter_turns", (double)g.NormalizedTurns, WireLayer.Shoot),
            ("geometry_flip_h", g.FlipH, WireLayer.Shoot),
            ("geometry_flip_v", g.FlipV, WireLayer.Shoot),
        ]);

        fields.AddRange(edit.FilmEdge.ToWire(ctx.DefaultEdgeText, edit.FrameSeed, ctx.FNumber));
        fields.AddRange(edit.DateBack.ToWire(ctx.DefaultDateText, edit.FilmEdge, ctx.PerforationDataText));
        fields.AddRange(edit.Leak.ToWire(edit.FilmEdge, ctx.BodySeed, edit.FrameSeed));
        fields.AddRange(edit.Lens.ToWire());

        if (!string.IsNullOrEmpty(ctx.SceneLayersStamp))
            fields.Add(("scene_layers", ctx.SceneLayersStamp, WireLayer.Shoot));

        if (edit.AppliesFilm && isSlide && edit.EffectiveHdr(ctx.HdrByDefault, ctx.EdrByDefault, isSlide))
        {
            int seed = Math.Max(1, Math.Abs(edit.FrameSeed) % 2_147_483_647);
            fields.Add(("grain_seed", (double)seed, WireLayer.Shoot));
            fields.Add(("scan_hdr_stretch", true, WireLayer.Shoot));
        }

        return fields;
    }

    public static SortedDictionary<string, object> BuildMap(FrameEdit edit, WireContext ctx, StockCatalog? catalog = null)
    {
        var map = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, val, _) in BuildFields(edit, ctx, catalog))
            map[name] = val;
        return map;
    }

    public static string SerializeMap(IDictionary<string, object> map)
    {
        var sorted = new SortedDictionary<string, object>(map, StringComparer.Ordinal);
        return JsonSerializer.Serialize(sorted);
    }

    public static SortedDictionary<string, object> ComputeStepDelta(
        IDictionary<string, object> applied,
        IDictionary<string, object> now)
    {
        var delta = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var (k, v) in now)
        {
            if (!applied.TryGetValue(k, out object? prev) || !WireValuesEqual(prev, v))
                delta[k] = v;
        }
        foreach (var (k, rest) in SometimesSentRests)
        {
            if (!now.ContainsKey(k) && applied.TryGetValue(k, out object? told) && !WireValuesEqual(told, rest))
                delta[k] = rest;
        }
        foreach (var (k, v) in delta)
            applied[k] = v;

        if (delta.ContainsKey("film_stock") || delta.ContainsKey("print_stock"))
        {
            foreach (string existingKey in applied.Keys.Where(k => !now.ContainsKey(k)).ToList())
                applied.Remove(existingKey);
        }
        return delta;
    }

    public static ChangeImpact ClassifyChange(FrameEdit from, FrameEdit to, WireContext fromCtx, WireContext toCtx, StockCatalog? catalog = null)
    {
        if (!from.Decode.ValueEquals(to.Decode) ||
            from.Repairs.Count != to.Repairs.Count ||
            !from.ActiveRepairSpots.SequenceEqual(to.ActiveRepairSpots))
            return ChangeImpact.Redecode;

        bool wasHostCut = from.FilmEdge.Effective || from.Geometry.HasPerspective;
        bool nowHostCut = to.FilmEdge.Effective || to.Geometry.HasPerspective;
        if (wasHostCut != nowHostCut ||
            ((wasHostCut || nowHostCut) && !from.Geometry.ValueEquals(to.Geometry)))
            return ChangeImpact.Redecode;

        if (!from.Layers.Active(LayerStage.Scene).SequenceEqual(to.Layers.Active(LayerStage.Scene)))
            return ChangeImpact.Redevelop;

        if (from.FilmOff != to.FilmOff)
            return ChangeImpact.Redevelop;

        var aFields = BuildFields(from, fromCtx, catalog).ToDictionary(f => f.Name, f => f, StringComparer.Ordinal);
        var bFields = BuildFields(to, toCtx, catalog).ToDictionary(f => f.Name, f => f, StringComparer.Ordinal);

        bool shootChanged = false;
        bool printChanged = false;
        bool allLiveMutable = true;

        var keys = new HashSet<string>(aFields.Keys, StringComparer.Ordinal);
        keys.UnionWith(bFields.Keys);
        foreach (string k in keys)
        {
            aFields.TryGetValue(k, out var fa);
            bFields.TryGetValue(k, out var fb);
            bool inA = aFields.ContainsKey(k);
            bool inB = bFields.ContainsKey(k);
            if (inA && inB && WireValuesEqual(fa.Value, fb.Value))
                continue;

            var layer = inB ? fb.Layer : fa.Layer;
            if (layer == WireLayer.Shoot) shootChanged = true;
            else printChanged = true;
            if (!LiveMutableFields.Contains(k)) allLiveMutable = false;
        }

        if (shootChanged) return ChangeImpact.Redevelop;
        if (printChanged) return allLiveMutable ? ChangeImpact.LivePrintOnly : ChangeImpact.Reprint;

        if (!from.Adjustments.ValueEquals(to.Adjustments) ||
            !from.Layers.Active(LayerStage.Edit).SequenceEqual(to.Layers.Active(LayerStage.Edit)) ||
            !from.PrintCrop.ValueEquals(to.PrintCrop))
            return ChangeImpact.Layer2Only;

        if (!from.Watermarks.SequenceEqual(to.Watermarks))
            return ChangeImpact.ViewOnly;

        return ChangeImpact.None;
    }

    public static string Stamp(FrameEdit edit, WireContext ctx, StockCatalog? catalog = null)
    {
        string json = SerializeMap(BuildMap(edit, ctx, catalog));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static double EffectiveFilmFormatMm(FrameEdit edit, bool cropRemapsFrame)
    {
        double mm = edit.Params.FilmFormatMm.Clamp(3.0, 300.0);
        if (!cropRemapsFrame) return mm;
        double cropScale = Math.Max(edit.Geometry.Crop.W, edit.Geometry.Crop.H).Clamp(0.05, 1.0);
        return (mm * cropScale).Clamp(3.0, 300.0);
    }

    private static bool WireValuesEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a is double da && b is double db) return Math.Abs(da - db) <= 1e-9;
        if (a is bool ba && b is bool bb) return ba == bb;
        return Equals(a, b);
    }
}
