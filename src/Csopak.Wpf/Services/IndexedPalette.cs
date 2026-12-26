namespace Csopak.Wpf.Services;

internal static class IndexedPalette
{
    private const int HistogramBins = 1 << 15; // Use 5 bits per channel for bins and retain 8-bit precision for color averages.
    private readonly record struct ColorPoint(byte R, byte G, byte B, long Weight);

    internal sealed class Histogram
    {
        public readonly long[] Count = new long[HistogramBins];
        public readonly long[] Red = new long[HistogramBins];
        public readonly long[] Green = new long[HistogramBins];
        public readonly long[] Blue = new long[HistogramBins];
        public readonly List<int> ActiveBins = [];

        public void Add(byte r, byte g, byte b)
        {
            int bin = (r >> 3 << 10) | (g >> 3 << 5) | (b >> 3);
            if (Count[bin] == 0) ActiveBins.Add(bin);
            Count[bin]++;
            Red[bin] += r;
            Green[bin] += g;
            Blue[bin] += b;
        }

    }

    internal sealed class PaletteSearch
    {
        private sealed record Node(int Index, int Axis, Node? Left, Node? Right);
        private readonly (byte R, byte G, byte B)[] colors;
        private readonly Node? root;

        public PaletteSearch((byte R, byte G, byte B)[] colors)
        {
            this.colors = colors;
            root = Build(Enumerable.Range(0, colors.Length).ToArray());
        }

        public byte Nearest(byte r, byte g, byte b)
        {
            int bestIndex = 0;
            int bestDistance = int.MaxValue;
            Search(root, r, g, b, ref bestIndex, ref bestDistance);
            return (byte)bestIndex;
        }

        private Node? Build(int[] indices)
        {
            if (indices.Length == 0) return null;
            int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
            foreach (int i in indices)
            {
                var c = colors[i];
                minR = Math.Min(minR, c.R); maxR = Math.Max(maxR, c.R);
                minG = Math.Min(minG, c.G); maxG = Math.Max(maxG, c.G);
                minB = Math.Min(minB, c.B); maxB = Math.Max(maxB, c.B);
            }
            int axis = maxR - minR >= maxG - minG && maxR - minR >= maxB - minB
                ? 0 : maxG - minG >= maxB - minB ? 1 : 2;
            Array.Sort(indices, (a, b) => Channel(colors[a], axis).CompareTo(Channel(colors[b], axis)));
            int middle = indices.Length / 2;
            return new Node(indices[middle], axis,
                Build(indices[..middle]), Build(indices[(middle + 1)..]));
        }

        private void Search(Node? node, byte r, byte g, byte b, ref int bestIndex, ref int bestDistance)
        {
            if (node is null) return;
            var color = colors[node.Index];
            int dr = r - color.R, dg = g - color.G, db = b - color.B;
            int distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance) { bestDistance = distance; bestIndex = node.Index; }
            int delta = node.Axis switch { 0 => r - color.R, 1 => g - color.G, _ => b - color.B };
            Node? near = delta < 0 ? node.Left : node.Right;
            Node? far = delta < 0 ? node.Right : node.Left;
            Search(near, r, g, b, ref bestIndex, ref bestDistance);
            if ((long)delta * delta < bestDistance) Search(far, r, g, b, ref bestIndex, ref bestDistance);
        }

        private static int Channel((byte R, byte G, byte B) color, int axis) => axis switch
        {
            0 => color.R,
            1 => color.G,
            _ => color.B
        };
    }

    internal static (byte R, byte G, byte B)[] BuildPalette(Histogram histogram, int colorCount)
    {
        var samples = Enumerable.Range(0, HistogramBins).Where(i => histogram.Count[i] > 0)
            .Select(i => new ColorPoint((byte)(histogram.Red[i] / histogram.Count[i]),
                (byte)(histogram.Green[i] / histogram.Count[i]),
                (byte)(histogram.Blue[i] / histogram.Count[i]), histogram.Count[i])).ToList();
        if (samples.Count == 0) samples.Add(new ColorPoint(0, 0, 0, 1));
        var regions = new List<List<ColorPoint>> { samples };
        while (regions.Count < colorCount)
        {
            var candidate = regions.Select((points, index) =>
            {
                int[] ranges = [points.Max(p => p.R) - points.Min(p => p.R),
                    points.Max(p => p.G) - points.Min(p => p.G),
                    points.Max(p => p.B) - points.Min(p => p.B)];
                int axis = Array.IndexOf(ranges, ranges.Max());
                return (Index: index, Axis: axis, Score: points.Count < 2 ? -1L : ranges[axis] * points.Sum(p => p.Weight));
            }).OrderByDescending(c => c.Score).ThenBy(c => c.Index).First();
            if (candidate.Score < 0) break;
            var ordered = regions[candidate.Index].OrderBy(p => candidate.Axis == 0 ? p.R : candidate.Axis == 1 ? p.G : p.B)
                .ThenBy(p => p.R).ThenBy(p => p.G).ThenBy(p => p.B).ToList();
            long half = (ordered.Sum(p => p.Weight) + 1) / 2, sum = 0;
            int cut = 0;
            do { sum += ordered[cut++].Weight; } while (sum < half && cut < ordered.Count - 1);
            regions[candidate.Index] = ordered.GetRange(0, cut);
            regions.Add(ordered.GetRange(cut, ordered.Count - cut));
        }
        var palette = new (byte R, byte G, byte B)[256];
        int slot = 1; // Index zero always holds pure black for the background.
        foreach (var region in regions)
        {
            long weight = region.Sum(p => p.Weight);
            palette[slot++] = ((byte)(region.Sum(p => p.R * p.Weight) / weight),
                (byte)(region.Sum(p => p.G * p.Weight) / weight),
                (byte)(region.Sum(p => p.B * p.Weight) / weight));
        }
        if (colorCount == 254) palette[255] = (0, 0, 255);
        return palette;
    }
}
