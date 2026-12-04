using System.Globalization;

namespace SpektraLab.Core.Model;

public sealed record CubeLutData(
    string Title,
    int Size,
    float[] DomainMin,
    float[] DomainMax,
    float[] TableRgb);

/// <summary>
/// Parses Adobe/Resolve .cube 3D LUT files matching Mac CubeLUT.swift.
/// </summary>
public static class CubeLutParser
{
    public static CubeLutData ParseFile(string path)
    {
        using var sr = new StreamReader(path);
        return Parse(sr, Path.GetFileNameWithoutExtension(path));
    }

    public static CubeLutData ParseText(string text, string fallbackTitle = "LUT")
    {
        using var sr = new StringReader(text);
        return Parse(sr, fallbackTitle);
    }

    private static CubeLutData Parse(TextReader reader, string fallbackTitle)
    {
        string title = fallbackTitle;
        int size = 0;
        var dmin = new float[] { 0f, 0f, 0f };
        var dmax = new float[] { 1f, 1f, 1f };
        var entries = new List<float>(33 * 33 * 33 * 3);

        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash];
            line = line.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase))
            {
                int q1 = line.IndexOf('"');
                int q2 = line.LastIndexOf('"');
                if (q1 >= 0 && q2 > q1)
                    title = line[(q1 + 1)..q2];
                else if (line.Length > 5)
                    title = line[5..].Trim();
                continue;
            }
            if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                    size = n;
                continue;
            }
            if (line.StartsWith("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("1D .cube LUTs are not supported; expected LUT_3D_SIZE.");
            }
            if (line.StartsWith("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase))
            {
                ParseTriple(line[10..], dmin);
                continue;
            }
            if (line.StartsWith("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase))
            {
                ParseTriple(line[10..], dmax);
                continue;
            }

            var tok = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tok.Length == 3 &&
                float.TryParse(tok[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) &&
                float.TryParse(tok[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g) &&
                float.TryParse(tok[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
            {
                entries.Add(r);
                entries.Add(g);
                entries.Add(b);
            }
        }

        if (size < 2 || size > 65)
            throw new InvalidDataException($"Invalid LUT_3D_SIZE {size}.");
        int expected = checked(size * size * size * 3);
        if (entries.Count != expected)
            throw new InvalidDataException($"Expected {expected / 3} RGB triplets for {size}^3 LUT, found {entries.Count / 3}.");

        return new CubeLutData(title, size, dmin, dmax, entries.ToArray());
    }

    private static void ParseTriple(string rest, float[] dst)
    {
        var tok = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tok.Length >= 3)
        {
            for (int i = 0; i < 3; i++)
            {
                if (float.TryParse(tok[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                    dst[i] = v;
            }
        }
    }
}
