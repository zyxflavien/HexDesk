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
            if (frame.BenchSlots == null) return;
            Array.Clear(frame.BenchSlots,0,frame.BenchSlots.Length);
            if (bgra == IntPtr.Zero || !String.IsNullOrEmpty(frame.Error) ||
                frame.BenchSlots.Length != 10 || frame.CardLayout != 0 ||
                width < 960 || height < 540 || width > 10000 || height > 10000 ||
                Math.Abs(width * 9 - height * 16) > height * .65 ||
                stride < width * 4 || (long)stride * height > Int32.MaxValue) return;

            int minimum = BenchMatcher.RequiredSlots(frame.Lines, width, height);
            if (minimum < 0) return;
            BenchMatcher.ReadLocked(frame.Bench, frame.BenchSlots, bgra, width, stride, Math.Max(1,minimum));
            if (frame.Bench.Count == 0 && minimum == 0 && Math.Abs(width * 9 - height * 16) <= height / 4)
                BenchMatcher.Read(frame.Bench, frame.BenchSlots, bgra, width, height, stride);
        }

        private static class BenchMatcher
        {
            private static bool InBounds(OcrLine line,int width,int height)
            {
                return line.X>=0 && line.Y>=0 && line.Width>0 && line.Height>0 &&
                       line.Width<=width-line.X && line.Height<=height-line.Y;
            }

            // Return 0 for the original selection gate, -1 for unrelated scenes.
            // After locking in, require independent cues at expected UI positions
            // plus physical slot frames and actual portrait matches in this frame.
            internal static int RequiredSlots(List<OcrLine> lines, int width, int height)
            {
                if (lines == null || lines.Count == 0 || lines.Count > 1024) return -1;
                var allies = new HashSet<int>();
                var rows = new HashSet<int>();
                var opponents = new HashSet<int>();
                bool mode = false, skills = false, skins = false;
                foreach (var line in lines)
                {
                    if (line == null || String.IsNullOrEmpty(line.Text)) continue;
                    string s = line.Text.Replace(" ", "").Replace("　", "");
                    if (s == "商店" || s.Contains("装备商店") || s.Contains("所有物品") ||
                        s.Contains("物品商店") || s.Contains("配装方案") || s.Contains("对局结算") || s.Contains("再来一局"))
                        return -1;
                    if (!InBounds(line,width,height)) continue;
                    double x = (line.X + line.Width * .5) / width;
                    double y = (line.Y + line.Height * .5) / height;
                    if (x>.29 && x<.71 && y>.09 && y<.32 &&
                        (s=="选择皮肤" || s=="请选择皮肤" || s=="选择你的皮肤" ||
                         s=="皮肤选择" || s=="更换皮肤")) skins=true;
                    if (x > .73 && x < .96 && y > .87 && y < 1 && s.EndsWith("大乱斗",StringComparison.Ordinal))
                        mode = true;
                    if (x > .41 && x < .59 && y > .78 && y < .96 &&
                        (s.EndsWith("览技能",StringComparison.Ordinal) || s=="查看技能" || s=="阅读技能"))
                        skills = true;
                    if (x > .79 && x < .97 && s.Length >= 3 && s.StartsWith("对手",StringComparison.Ordinal)
                        && s[2] >= '1' && s[2] <= '5' && (s.Length == 3 || s[3] == ':' || s[3] == '：'))
                    {
                        int index = s[2] - '1';
                        if (Math.Abs(y - (.185 + .112 * index)) < .044) opponents.Add(index);
                    }
                    if (x < .06 || x > .22 || y < .115 || y > .68 || s.Length < 2) continue;
                    int row = (int)Math.Round((y - .175) / .112);
                    if (row < 0 || row >= 5 || Math.Abs(y - (.175 + .112 * row)) > .04) continue;
                    foreach (var hero in Book.Heroes)
                        if (hero.Title == s || hero.Name == s)
                        {
                            rows.Add(row);
                            allies.Add(hero.Id);
                            break;
                        }
                }
                if (IsSelection(lines,width,height)) return 0;
                int left = Math.Min(allies.Count, rows.Count);
                bool roster = left >= 2 || opponents.Count >= 2;
                if ((roster && (mode || skills || skins)) || (left >= 2 && opponents.Count >= 2)) return 1;
                // Only count independent, correctly positioned labels. Sparse OCR
                // still has to agree with multiple distinct portraits this frame.
                if (left>=3 || opponents.Count>=3) return 2;
                int cues=left+opponents.Count+(mode?1:0)+(skills?1:0)+(skins?1:0);
                if (cues>=2) return 3;
                return -1;
            }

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
                    if (line == null || String.IsNullOrEmpty(line.Text) || !InBounds(line,width,height)) continue;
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
            private static double Center(int slot) { return 640.5 + (slot - 4.5) * 58.6; }

            // Measure opposing edges at a common offset across all ten cells.
            // A single bright seam or a row of isolated faces cannot anchor it.
            private static double Edge(double[] profile, int p)
            {
                double peak = 0;
                for (int j = p-1; j <= p+1; j++)
                    peak = Math.Max(peak, Math.Abs(profile[j] - profile[j-1])*(j==p?1:.86));
                return peak;
            }

            private static int Locate(double[][] profiles, bool horizontal, out double offset, out double drift)
            {
                offset = drift = 0;
                double best = 0;
                int mask=0;
                // Fit a single spacing adjustment across the row. Its outermost
                // centre moves by at most 5.625 normalized pixels before translation.
                int steps=horizontal?5:0;
                for(int k=-steps;k<=steps;k++)
                for (int d = -5; d <= 5; d++)
                {
                    int pairs = 0, visible=0;
                    double sum = 0;
                    for(int i=0;i<profiles.Length;i++)
                    {
                        int shift=d+(int)Math.Round((i-4.5)*k*.25);
                        if(Math.Abs(shift)>8) continue;
                        var p=profiles[i];
                        double contrast = Math.Min(Edge(p, 11+shift), Edge(p, 59+shift));
                        if (contrast >= 10) {pairs++;visible|=1<<i;}
                        sum += Math.Min(40, contrast);
                    }
                    if (pairs < 5 || sum < 80) continue;
                    double strength = sum + 4*pairs - Math.Abs(d) - Math.Abs(k);
                    if (strength > best) { best = strength; offset = d; drift=k*.25; mask=visible; }
                }
                return mask;
            }

            private static int FindFrames(IntPtr pixels, int stride, double scale, out double dx, out double dy,
                out double drift)
            {
                dx = dy = 0;
                var horizontal = new double[10][];
                var vertical = new double[10][];
                for (int i=0; i<10; i++)
                {
                    horizontal[i] = new double[70];
                    vertical[i] = new double[70];
                }
                // Normalize only the top band. Slot frames, including empty
                // frames, are about 50 pixels wide in a 1280-wide client.
                int left = (int)(320 * scale);
                var row = new byte[4 * ((int)Math.Ceiling(960 * scale) - left)];
                for (int y=0; y<70; y++)
                {
                    int py = (int)((y+.5)*scale);
                    Marshal.Copy(IntPtr.Add(pixels, py*stride + left*4), row, 0, row.Length);
                    for (int i=0; i<10; i++)
                    {
                        int origin = (int)Math.Round(Center(i)) - 35;
                        for (int x=0; x<70; x++)
                        {
                            int p = 4*((int)((origin+x+.5)*scale) - left);
                            double gray = (row[p]+6*row[p+1]+3*row[p+2])/320.0;
                            if (y >= 17 && y < 49) horizontal[i][x] += gray;
                            if (x >= 19 && x < 51) vertical[i][y] += gray;
                        }
                    }
                }
                double ignored;
                int mask=Locate(horizontal,true,out dx,out drift) & Locate(vertical,false,out dy,out ignored);
                int frames=0;
                while(mask!=0) {frames++;mask&=mask-1;}
                return frames;
            }

            internal static void ReadLocked(List<int> result, int[] slots, IntPtr pixels, int width,
                int stride, int minimum)
            {
                double scale = width / 1280.0, dx, dy, drift;
                int frames=FindFrames(pixels,stride,scale,out dx,out dy,out drift);
                if (frames<5) return;
                if (frames<6) minimum=Math.Max(2,minimum);
                ReadRow(result, slots, pixels, scale, scale, stride, dx, dy, true,drift);
                int count = 0;
                foreach (int id in slots) if (id > 0) count++;
                if (count < minimum)
                {
                    result.Clear();
                    Array.Clear(slots,0,slots.Length);
                }
            }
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
                ReadRow(result,slots,pixels,width / 1280.0,height / 720.0,stride,0,0,false);
            }

            private static void ReadRow(List<int> result, int[] slots, IntPtr pixels, double sx, double sy,
                int stride, double dx, double dy, bool registered, double drift=0)
            {
                Prepare(Book.Heroes);
                if (references.Count < 2) return;
                // Ten 50px squares at the top of a 1280x720 client. Exclude
                // the frame and the text below it, rescale to client pixels.
                for (int slot = 0; slot < 10; slot++)
                {
                    double x = (Center(slot) + dx + drift*(slot-4.5)) * sx;
                    double y = (35+dy) * sy;
                    var values = Feature(pixels, stride, x, y, 42 * sx, 42 * sy);
                    int id = Identify(values);
                    if (registered && id == 0 && values != null)
                    {
                        // Resampling and integer slot boundaries can leave a
                        // small residual errors. Only accept agreeing nearby reads.
                        int matches = 0;
                        for (int j=0; j<15; j++)
                        {
                            if (j == 7) continue;
                            double px = x + (j%5 - 2)*sx;
                            double py = y + (j/5 - 1)*sy;
                            int alt = Identify(Feature(pixels,stride,px,py,42*sx,42*sy));
                            if (alt == 0) continue;
                            if (id > 0 && id != alt) { id = 0; break; }
                            id = alt;
                            matches++;
                        }
                        if (matches < 2) id = 0;
                    }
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
                result.RemoveAll(id=>Array.IndexOf(slots,id)<0);
            }
        }
    }
}
