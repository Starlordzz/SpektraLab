using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;

namespace SpektraLab.Core.Session;

public readonly record struct HistoryEntry(int Seq, string Label);

/// <summary>
/// Bounded 256-step linear value undo/redo stack matching Mac 2.5.0 EditHistory.swift.
/// </summary>
public sealed class EditHistory
{
    public const int DefaultLimit = 256;

    private readonly int _limit;
    private readonly List<FrameEdit> _states = [];
    private readonly List<string> _labels = [];
    private int _cursor = -1;
    private int _baseSeq;

    public EditHistory(int limit = DefaultLimit) => _limit = Math.Max(1, limit);

    public bool CanUndo => _cursor > 0;
    public bool CanRedo => _cursor >= 0 && _cursor + 1 < _states.Count;
    public int Count => Math.Max(0, _states.Count - 1);
    public bool BaseIsEarlier { get; private set; }
    public FrameEdit? Current => _cursor >= 0 && _cursor < _states.Count ? _states[_cursor] : null;
    public int CursorIndex => _cursor;

    public void Seed(FrameEdit initial, string? label = null)
    {
        _states.Clear();
        _labels.Clear();
        _states.Add(initial);
        _labels.Add(label ?? Localizer.L("Original"));
        _cursor = 0;
        _baseSeq = 0;
        BaseIsEarlier = false;
    }

    public bool Record(FrameEdit before, FrameEdit after, string? explicitLabel = null)
    {
        if (before == after) return false;

        if (_states.Count == 0)
        {
            _states.Add(before);
            _labels.Add(BaseIsEarlier ? Localizer.L("Earlier edits") : Localizer.L("Original"));
            _cursor = 0;
        }
        else
        {
            _states[_cursor] = before;
            if (_cursor + 1 < _states.Count)
            {
                _states.RemoveRange(_cursor + 1, _states.Count - (_cursor + 1));
                _labels.RemoveRange(_cursor + 1, _labels.Count - (_cursor + 1));
            }
        }

        _states.Add(after);
        _labels.Add(explicitLabel ?? HistoryLabeler.Describe(before, after));
        _cursor++;

        int over = _states.Count - 1 - _limit;
        if (over > 0)
        {
            _states.RemoveRange(0, over);
            _labels.RemoveRange(0, over);
            _cursor -= over;
            _baseSeq += over;
            BaseIsEarlier = true;
            if (_labels.Count > 0) _labels[0] = Localizer.L("Earlier edits");
        }
        return true;
    }

    public FrameEdit? Undo()
    {
        if (!CanUndo) return null;
        _cursor--;
        return _states[_cursor];
    }

    public FrameEdit? Redo()
    {
        if (!CanRedo) return null;
        _cursor++;
        return _states[_cursor];
    }

    public FrameEdit? JumpTo(int index)
    {
        if (index < 0 || index >= _states.Count) return null;
        _cursor = index;
        return _states[_cursor];
    }

    public IReadOnlyList<HistoryEntry> Entries =>
        _labels.Select((lbl, i) => new HistoryEntry(_baseSeq + i, lbl)).ToList();
}

public static class HistoryLabeler
{
    public static string Describe(FrameEdit before, FrameEdit after)
    {
        if (before.FilmOff != after.FilmOff)
            return after.FilmOff ? Localizer.L("Film emulation off") : Localizer.L("Film emulation on");

        var a = before.Params;
        var b = after.Params;
        if (a.FilmStock != b.FilmStock) return Localizer.L("Film: %@", b.FilmStock);
        if (Math.Abs(a.ExposureCompensationEv - b.ExposureCompensationEv) > 1e-4)
            return Localizer.L("Film Exposure") + " " + Fmt.Signed(b.ExposureCompensationEv);
        if (a.PrintStock != b.PrintStock || a.ScanFilm != b.ScanFilm || a.DigitalIntermediate != b.DigitalIntermediate)
            return Localizer.L("Paper");
        if (Math.Abs(a.PrintBrightnessStops - b.PrintBrightnessStops) > 1e-4)
            return Localizer.L("Brightness") + " " + Fmt.Signed(b.PrintBrightnessStops);
        if (Math.Abs(a.YFilterShift - b.YFilterShift) > 1e-4)
            return Localizer.L("Yellow") + " " + Fmt.Signed(b.YFilterShift, 2);
        if (Math.Abs(a.MFilterShift - b.MFilterShift) > 1e-4)
            return Localizer.L("Magenta") + " " + Fmt.Signed(b.MFilterShift, 2);
        if (!before.Geometry.ValueEquals(after.Geometry) || !before.PrintCrop.ValueEquals(after.PrintCrop))
            return Localizer.L("Crop");
        if (before.FilmEdge != after.FilmEdge)
            return Localizer.L("Film Edge");
        if (before.DateBack != after.DateBack)
            return Localizer.L("Date Back");
        if (before.Leak != after.Leak)
            return Localizer.L("Light Leak");
        if (before.Lens != after.Lens)
            return Localizer.LAs("Lens", "the edit section");
        if (before.Layers != after.Layers)
            return Localizer.L("Layers");
        if (!before.Watermarks.SequenceEqual(after.Watermarks))
            return Localizer.L("Watermarks");
        if (!before.Repairs.SequenceEqual(after.Repairs))
            return Localizer.LAs("Repair", "the layer kind");
        if (!before.Adjustments.Curves.ValueEquals(after.Adjustments.Curves))
            return Localizer.L("Curve");
        if (before.Adjustments.ColorBalance != after.Adjustments.ColorBalance ||
            before.Adjustments.ChannelMixer != after.Adjustments.ChannelMixer ||
            !before.Adjustments.Hsl.ValueEquals(after.Adjustments.Hsl))
            return Localizer.L("Colour");
        if (before.Adjustments.Lut != after.Adjustments.Lut)
            return "LUT";
        if (!before.Adjustments.ValueEquals(after.Adjustments))
            return Localizer.L("Light");
        return Localizer.L("Adjustment");
    }
}
