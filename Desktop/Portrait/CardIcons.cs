using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HexDesk
{
    public static partial class CaptureService
    {
        static partial void DetectCardIcons(ScanFrame frame, IntPtr bgra, int width, int height, int stride)
        {
            if (frame == null || frame.IconScores == null) return;
            frame.IconScores.Clear();
            if (bgra == IntPtr.Zero || !String.IsNullOrEmpty(frame.Error) ||
                width < 800 || height < 480 || width > 10000 || height > 10000 ||
                stride < 4 * width || (long)height * stride > int.MaxValue) return;
            CardPatterns.Match(frame, bgra, width, height, stride);
        }

        private static partial class CardPatterns
        {
            private const int Side = 24, Area = Side * Side;
            private const int Density = 4, Samples = Side * Density;
            private const float Anchor = .70f;

            // Only the optional local templates persist across callbacks.
            private sealed class Pattern
            {
                internal int[] Ids;
                internal float[] Vector;
                internal double Blue, Green;
            }

            private static readonly Pattern[] Library = LoadPatterns();

            // With no generated LocalIcons.cs the compiler omits this call.
            static partial void AddLocalIcons(List<Pattern> patterns);

            private static Pattern[] LoadPatterns()
            {
                var patterns = new List<Pattern>();
                AddLocalIcons(patterns);
                return patterns.ToArray();
            }

            private static void AddPattern(List<Pattern> patterns, int[] ids, int blue, int green, byte[] levels)
            {
                if (levels.Length != Area) return;
                var gray = new float[Area];
                for (int i = 0; i < Area; i++) gray[i] = levels[i] * 4;
                var vector = Describe(gray);
                if (vector != null)
                    patterns.Add(new Pattern { Ids = ids, Vector = vector, Blue = blue, Green = green });
            }

            // Two independently normalized channels: luminance and local edge contrast.
            private static float[] Describe(float[] gray)
            {
                var v = new float[Area * 2];
                double mean = 0, power = 0, edges = 0;
                foreach (float f in gray) mean += f;
                mean /= Area;
                for (int i = 0; i < Area; i++)
                {
                    int x = i % Side, y = i / Side;
                    double lum = gray[i] - mean;
                    double edge = gray[i] - .25 * (
                        gray[i + (x < 2 ? 2 : -2)] + gray[i + (x >= Side - 2 ? -2 : 2)] +
                        gray[i + (y < 2 ? 2 : -2) * Side] + gray[i + (y >= Side - 2 ? -2 : 2) * Side]);
                    v[i] = (float)lum;
                    v[i + Area] = (float)edge;
                    power += lum * lum;
                    edges += edge * edge;
                }
                if (power < Area * 36 || edges < Area * 9) return null;
                float normal = (float)Math.Sqrt(.55 / power), high = (float)Math.Sqrt(.45 / edges);
                for (int i = 0; i < Area; i++)
                {
                    v[i] *= normal;
                    v[Area+i] *= high;
                }
                return v;
            }

            // Average a fixed grid within the proposed icon only. Bounds and stride
            // are checked before the first Marshal.Copy. No pixel or address escapes.
            private static Pattern Sample(IntPtr data, int stride, int width, int height, double x, double y, double size)
            {
                double left = x - size / 2, top = y - size / 2;
                if (size < 48 || left < 0 || top < 0 || left + size > width || top + size > height)
                    return null;
                int first = (int)left;
                var row = new byte[4 * ((int)Math.Ceiling(left + size) - first)];
                var offsets = new int[Samples];
                var b = new float[Area];
                var g = new float[Area];
                var r = new float[Area];
                var lum = new float[Area];
                for (int i = 0; i < Samples; i++)
                    offsets[i] = ((int)(left + (i + .5) * size / Samples) - first) * 4;
                for (int j = 0; j < Samples; j++)
                {
                    int py = (int)(top + (j + .5) * size / Samples);
                    Marshal.Copy(IntPtr.Add(data, py * stride + first * 4), row, 0, row.Length);
                    for (int i = 0; i < Samples; i++)
                    {
                        int k = j / Density * Side + i / Density;
                        int p = offsets[i];
                        b[k] += row[p];
                        g[k] += row[p+1];
                        r[k] += row[p+2];
                    }
                }
                double mean = 0;
                for (int k = 0; k < Area; k++)
                {
                    lum[k] = (.1f*b[k] + .6f*g[k] + .3f*r[k]) / (Density * Density);
                    mean += lum[k];
                }
                float[] vector = Describe(lum);
                if (vector == null) return null;
                mean /= Area;
                double blue = 0, green = 0, sum = 0;
                for (int k = 0; k < Area; k++)
                {
                    double bright = Math.Max(0, lum[k] - mean);
                    double weight = bright * bright;
                    blue += weight * (b[k] - r[k]);
                    green += weight * (g[k] - r[k]);
                    sum += weight * (r[k] + g[k] + b[k]);
                }
                return new Pattern { Vector = vector, Blue = 300 * blue / sum, Green = 300 * green / sum };
            }

            private static float Similarity(Pattern a, Pattern b)
            {
                if (a == null || b.Vector == null) return 0;
                double dot = 0;
                for (int k = 0; k < Area * 2; k++) dot += a.Vector[k] * b.Vector[k];
                // Limit the influence of different backgrounds and compression.
                // Hue separates the same contour rendered in a different tier.
                double tint = Math.Max(Math.Abs(a.Blue - b.Blue), Math.Abs(a.Green - b.Green));
                double penalty = Math.Min(.15, .005 * Math.Max(0, tint - 5));
                return (float)Math.Min(1, Math.Max(0, (dot - penalty - .75) * 4));
            }

            private sealed class Layout
            {
                internal int Count;
                internal double Center, Step, Y;
                internal float[][] Scores;
                internal float Strength;
            }

            private static bool Evaluate(Layout row, IntPtr pixels, int w, int h, int stride)
            {
                row.Scores = new float[row.Count][];
                int anchors = 0;
                for (int i = 0; i < row.Count; i++)
                {
                    double x = row.Center + (i - (row.Count - 1) * .5) * row.Step;
                    Pattern observation = Sample(pixels, stride, w, h, x, row.Y, row.Step * .44);
                    float best = 0;
                    var slot = row.Scores[i] = new float[Library.Length];
                    if (observation != null)
                        for (int k = 0; k < Library.Length; k++)
                            best = Math.Max(best, slot[k] = Similarity(observation, Library[k]));
                    if (best >= Anchor) anchors++;
                    if (i + 1 - anchors > 1) return false;
                    row.Strength += best;
                }
                return anchors >= row.Count - 1;
            }

            // Cropped screenshots may have lost the game viewport. Propose a
            // row from aligned title boxes, never from their text or known IDs.
            private static IEnumerable<Layout> Cropped(List<OcrLine> lines, int w, int h)
            {
                if (lines == null || lines.Count > 500) yield break;
                var boxes = lines.FindAll(l => l != null && l.Height >= h * .016 && l.Height <= h * .07 &&
                    l.Y >= h * .21 && l.Y <= h * .68 && l.Width >= l.Height * 1.3 && l.Width < w * .23 &&
                    l.X >= 0 && (long)l.X + l.Width <= w);
                boxes.Sort((a,b) => b.Height.CompareTo(a.Height));
                int attempts = 0;
                foreach (var a in boxes)
                {
                    double x = a.X + a.Width * .5, y = a.Y + a.Height * .5;
                    if (x > w * .26) continue;
                    foreach (var b in boxes)
                    {
                        double right = b.X + b.Width * .5;
                        if (right < w * .74 || Math.Abs(x + right - w) > .14 * w ||
                            Math.Abs(y - b.Y - b.Height * .5) > .4 * a.Height) continue;
                        for (int n = 3; n <= 4; n++)
                        {
                            double step = (right - x) / (n - 1);
                            if (a.Height < step * .033 || a.Height > step * .085) continue;
                            bool aligned = true;
                            for (int j = 1; j < n - 1; j++)
                            {
                                double cx = x + j * step;
                                if (!boxes.Exists(l => Math.Abs(l.X + l.Width * .5 - cx) < .045 * step &&
                                    Math.Abs(y - l.Y - l.Height * .5) < .4 * a.Height)) aligned = false;
                            }
                            if (!aligned) continue;
                            yield return new Layout {Count = n, Center = (x + right) * .5,
                                Step = step, Y = (y + b.Y + b.Height * .5) * .5 - .36 * step};
                            if (++attempts >= 5) yield break;
                        }
                    }
                }
            }

            internal static void Match(ScanFrame frame, IntPtr pixels, int w, int h, int stride)
            {
                if (Library.Length == 0) return;
                Layout found = null;
                // The in-game card row scales with viewport height, not width.
                for (int n = 3; n <= 4; n++)
                {
                    var row = new Layout { Count = n, Center = w * .5, Step = .3412 * h, Y = .2885 * h };
                    if (!Evaluate(row, pixels, w, h, stride)) continue;
                    if (found != null) return;
                    found = row;
                }
                if (found == null)
                {
                    foreach (var row in Cropped(frame.Lines, w, h))
                    {
                        if (!Evaluate(row, pixels, w, h, stride)) continue;
                        if (found != null && found.Count != row.Count) return;
                        if (found == null || row.Strength > found.Strength) found = row;
                    }
                }
                if (found == null) return;
                for (int i = 0; i < found.Count; i++)
                {
                    var result = new Dictionary<int, float>();
                    for (int k = 0; k < Library.Length; k++)
                        foreach (int id in Library[k].Ids) result.Add(id, found.Scores[i][k]);
                    frame.IconScores.Add(found.Count * 10 + i, result);
                }
            }
        }
    }
}
