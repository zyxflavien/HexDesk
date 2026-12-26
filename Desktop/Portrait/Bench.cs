using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace HexDesk
{
    public static partial class CaptureService
    {
        static partial void DetectBench(ScanFrame frame, IntPtr bgra, int width, int height, int stride)
        {
            if (frame == null || frame.Bench == null) return;
            frame.Bench.Clear();
            Array.Clear(frame.BenchSlots,0,frame.BenchSlots.Length);
            if (bgra == IntPtr.Zero || !String.IsNullOrEmpty(frame.Error) ||
                width < 960 || height < 540 || width > 10000 || height > 10000 ||
                Math.Abs(width * 9 - height * 16) > height / 4 ||
                stride < width * 4 || (long)stride * height > Int32.MaxValue ||
                !BenchMatcher.IsSelection(frame.Lines, width, height)) return;

            BenchMatcher.Read(frame.Bench, frame.BenchSlots, bgra, width, height, stride);
        }

        private static class BenchMatcher
        {
            // Windows OCR may split Han characters and misread the large title.
            // Require distinct cues in their own parts of the client.
            internal static bool IsSelection(List<OcrLine> lines, int width, int height)
            {
                if (lines == null) return false;
                bool title = false, confirm = false, choosing = false, team = false, mode = false;
                bool partialChoice = false;
                var opponents = new HashSet<int>();
                foreach (var line in lines)
                {
                    if (line == null || String.IsNullOrEmpty(line.Text)) continue;
                    double x = (line.X + line.Width * .5) / width;
                    double y = (line.Y + line.Height * .5) / height;
                    string s = line.Text.Replace(" ", "").Replace("　", "");
                    if (x > .7 && y > .87 && s.Contains("大乱斗")) mode = true;
                    if (x > .25 && x < .75)
                    {
                        if (y > .08 && y < .3 && (s.Contains("选择你的英雄") || s.Contains("选择英雄")))
                            title = true;
                        if (y > .5 && y < .85 && s.Contains("点击锁定")) confirm = true;
                        if (y > .6 && y < .77 && s.StartsWith("点击", StringComparison.Ordinal)
                            && s.EndsWith("定", StringComparison.Ordinal)) partialChoice = true;
                    }
                    if (x < .22 && y < .18 && s.Contains("阵营")) team = true;
                    if ((x < .23 || x > .77) && y > .1 && y < .76 && s.Contains("正在选用"))
                        choosing = true;
                    if (x > .78 && y > .1 && y < .76)
                    {
                        if (s.Length == 3 && s.StartsWith("对手", StringComparison.Ordinal) &&
                            s[2] >= '1' && s[2] <= '5') opponents.Add(s[2]);
                        if (s.StartsWith("正在", StringComparison.Ordinal) && s.Contains("用"))
                            partialChoice = true;
                    }
                }
                return (title && (confirm || choosing || opponents.Count >= 2)) ||
                    (opponents.Count >= 2 && (confirm || (team && choosing) ||
                        (mode && (choosing || partialChoice)))) ||
                    (mode && confirm && choosing);
            }

            private const int Grid = 12;
            private const int Samples = Grid * 3;
            private sealed class Reference
            {
                internal int Id;
                internal double[][] Features;
            }

            // CaptureService serializes callbacks. Only the local Book templates
            // survive a call, never a descriptor or pointer from a captured frame.
            private static List<Hero> catalog;
            private static List<Reference> references;

            private static void Prepare(List<Hero> heroes)
            {
                if (catalog == heroes) return;
                var ready = new List<Reference>();
                foreach (Hero hero in heroes)
                {
                    Image source = Book.Portrait(hero.Id);
                    if (source == null) continue;
                    using (var icon = new Bitmap(source))
                    {
                        var rect = new Rectangle(0, 0, icon.Width, icon.Height);
                        var pixels = icon.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            // Allow for the different amounts of trim around the Riot art.
                            var variants = new List<double[]>();
                            for (int side = 38; side <= 44; side += 2)
                            {
                                var v = Feature(pixels.Scan0, pixels.Stride, icon.Width * .5,
                                    icon.Height * .5, icon.Width * side / 48.0, icon.Height * side / 48.0);
                                if (v != null) variants.Add(v);
                            }
                            if (variants.Count != 0)
                                ready.Add(new Reference { Id = hero.Id, Features = variants.ToArray() });
                        }
                        finally { icon.UnlockBits(pixels); }
                    }
                }
                references = ready;
                catalog = heroes;
            }

            // The input rectangles are interior crops of known slots. Sample
            // 3x3 points per cell and normalize luminance for dimmed portraits.
            private static double[] Feature(IntPtr data, int stride, double cx, double cy, double w, double h)
            {
                int left = (int)(cx - w * .5);
                var row = new byte[4 * ((int)Math.Ceiling(cx + w * .5) - left)];
                var values = new double[Grid * Grid];
                for (int j = 0; j < Samples; j++)
                {
                    int y = (int)(cy + ((j + .5) / Samples - .5) * h);
                    Marshal.Copy(IntPtr.Add(data, y * stride + left * 4), row, 0, row.Length);
                    for (int i = 0; i < Samples; i++)
                    {
                        int p = 4 * ((int)(cx + ((i + .5) / Samples - .5) * w) - left);
                        values[(j / 3) * Grid + i / 3] += (row[p] + 6 * row[p+1] + 3 * row[p+2]) / 90.0;
                    }
                }
                double mean = 0, sum = 0;
                foreach (double value in values) mean += value;
                mean /= values.Length;
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] -= mean;
                    sum += values[i] * values[i];
                }
                if (sum < 25 * values.Length) return null;
                double norm = Math.Sqrt(sum);
                for (int i = 0; i < values.Length; i++) values[i] /= norm;
                return values;
            }

            private static int Identify(double[] values)
            {
                if (values == null) return 0;
                double best = 0, second = 0;
                int id = 0;
                foreach (var entry in references)
                {
                    double score = 0;
                    foreach (var v in entry.Features)
                    {
                        double dot = 0;
                        for (int i = 0; i < v.Length; i++) dot += values[i] * v[i];
                        score = Math.Max(score, dot);
                    }
                    if (score > best)
                    {
                        second = best;
                        best = score;
                        id = entry.Id;
                    }
                    else second = Math.Max(second, score);
                }
                return best >= .90 && best - second >= .12 ? id : 0;
            }

            internal static void Read(List<int> result, int[] slots, IntPtr pixels, int width, int height, int stride)
            {
                Prepare(Book.Heroes);
                if (references.Count < 2) return;
                // Ten 50px squares at the top of a 1280x720 client. Exclude
                // the frame and the text below it, rescale to client pixels.
                double sx = width / 1280.0, sy = height / 720.0;
                for (int slot = 0; slot < 10; slot++)
                {
                    double x = (640.5 + (slot - 4.5) * 58.6) * sx;
                    int id = Identify(Feature(pixels, stride, x, 35 * sy, 42 * sx, 42 * sy));
                    if(id<=0) continue;
                    if(result.Contains(id))
                    {
                        // A repeated identity cannot safely identify either slot.
                        int prior=Array.IndexOf(slots,id);
                        if(prior>=0) slots[prior]=0;
                        continue;
                    }
                    slots[slot]=id;
                    result.Add(id);
                }
            }
        }
    }
}
