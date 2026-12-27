using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace HexDesk
{
    // Single-frame decision. Never keep a frame, sampled patch or previous hero.
    internal static class OwnPortrait
    {
        // Distances are in 720-height coordinates, measured from bottom center.
        // Leave enough padding around larger icons for the entire sample disk.
        private const int LeftOffset = 356, W = 288, H = 122, Shortlist = 18;
        private const float MinScore = .87f, MinMargin = .055f;
        private static readonly object BuildLock = new object();
        private static readonly Grid Coarse = new Grid(10);
        private static readonly Grid Fine = new Grid(18);
        private static readonly Grid Inner = new Grid(18,80);
        private static volatile Catalog library;

        private sealed class Template
        {
            internal int Id;
            internal float[] Small, Large, ColorDisk, Core, CoreColor, CenterColor;
        }

        private sealed class Catalog
        {
            internal List<Hero> Source;
            internal Template[] Items;
        }

        private struct Hit
        {
            internal int Index, X, Y, Size;
            internal float Value;
        }

        private sealed class Grid
        {
            internal readonly int N;
            internal readonly int[] X, Y;
            internal readonly int[][] Offsets = new int[114][];

            internal Grid(int n, int limit=0)
            {
                N = n;
                var x = new List<int>();
                var y = new List<int>();
                for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int u = 2*i+1-n, v = 2*j+1-n;
                    // Sample the inner disk only, avoiding the frame and level badge.
                    if (u*u + v*v >= (limit==0 ? .52*n*n : limit)) continue;
                    x.Add(u);
                    y.Add(v);
                }
                X = x.ToArray();
                Y = y.ToArray();
                for (int d = 27; d <= 113; d++)
                {
                    var indices = Offsets[d] = new int[X.Length];
                    for (int k = 0; k < X.Length; k++)
                        indices[k] = (int)Math.Round(X[k]*d/(2.0*n)) +
                                     (int)Math.Round(Y[k]*d/(2.0*n))*W;
                }
            }

            internal float[] Describe(Bitmap icon)
            {
                var values = new float[X.Length];
                for (int k = 0; k < X.Length; k++)
                {
                    int x = (int)(icon.Width * (.5 + X[k]/(2.0*N)));
                    int y = (int)(icon.Height * (.5 + Y[k]/(2.0*N)));
                    for (int a=-1; a<=1; a++)
                    for (int b=-1; b<=1; b++)
                    {
                        Color c = icon.GetPixel(x+a, y+b);
                        values[k] += (c.R*3 + c.G*6 + c.B)/90f;
                    }
                }
                return Normalize(values) ? values : null;
            }
        }

        private static Template[] Templates()
        {
            var source = Book.Heroes;
            if (source == null || source.Count < 2) return null;
            var cache = library;
            if (cache != null && cache.Source == source) return cache.Items;
            lock (BuildLock)
            {
                cache = library;
                if (cache != null && cache.Source == source) return cache.Items;
                var ready = new List<Template>();
                foreach (Hero hero in source)
                {
                    Image shared = Book.Portrait(hero.Id);
                    if (shared == null) continue;
                    // Never lock the pixels of the UI's shared GDI+ image.
                    using (var copy = (Bitmap)shared.Clone())
                    {
                        if (copy.Width < 16 || copy.Height < 16) continue;
                        float[] small = Coarse.Describe(copy), large = Fine.Describe(copy);
                        if (small != null && large != null)
                        {
                            var disk=ColorReference(copy);
                            ready.Add(new Template { Id = hero.Id, Small = small, Large = large,
                                ColorDisk = disk, Core=Inner.Describe(copy),
                                CoreColor=SubDisk(disk,80), CenterColor=SubDisk(disk,64) });
                        }
                    }
                }
                if (Book.Heroes != source || ready.Count < 2) return null;
                cache = new Catalog { Source = source, Items = ready.ToArray() };
                library = cache;
                return cache.Items;
            }
        }

        private static bool Normalize(float[] v)
        {
            float mean = 0, power = 0;
            for (int i=0; i<v.Length; i++) mean += v[i];
            mean /= v.Length;
            for (int i=0; i<v.Length; i++) { v[i] -= mean; power += v[i]*v[i]; }
            if (power < 25*v.Length) return false;
            float m = (float)(1/Math.Sqrt(power));
            for (int i=0; i<v.Length; i++) v[i] *= m;
            return true;
        }

        private static float[] ReadHud(IntPtr data, int width, int height, int stride)
        {
            // Fixed work area in 720-height coordinates, relative to bottom center.
            double scale = height/720.0;
            int left = width/2 - (int)(LeftOffset*scale), top = height - (int)(H*scale);
            int samples = (int)scale, count = (int)Math.Ceiling(W*scale);
            if (left < 0 || left + count > width || top < 0) return null;
            var patch = new float[W*H];
            var row = new byte[count*4];
            var starts = new int[W];
            for (int x=0; x<W; x++) starts[x] = 4*(int)(x*scale);
            float div = 10f*samples*samples;
            for (int y=0; y<H; y++)
            for (int z=0; z<samples; z++)
            {
                int py = top + (int)(y*scale) + z;
                if (py >= height) return null;
                Marshal.Copy(IntPtr.Add(data, py*stride + left*4), row, 0, row.Length);
                for (int x=0; x<W; x++)
                {
                    int sum = 0;
                    for (int k=0; k<samples; k++)
                    {
                        int p = starts[x]+4*k;
                        sum += row[p] + 6*row[p+1] + 3*row[p+2];
                    }
                    patch[y*W+x] += sum/div;
                }
            }
            float min=255, max=0;
            foreach (float f in patch) { if (f<min) min=f; if (f>max) max=f; }
            if (max - min < 10) return null;
            // Balance the 3x3 averaging used on reference images. This reduces
            // sensitivity to pixel phase when the game scales a small sprite.
            var smooth = (float[])patch.Clone();
            for (int y=1; y<H-1; y++)
            for (int x=1; x<W-1; x++)
            {
                int i = y*W+x;
                smooth[i] = (patch[i]*4 + 2*(patch[i-1]+patch[i+1]+patch[i-W]+patch[i+W])
                    + patch[i-W-1]+patch[i-W+1]+patch[i+W-1]+patch[i+W+1])/16;
            }
            return smooth;
        }

        private static float Dot(float[] p, float[] q)
        {
            float sum = 0;
            for (int i=0; i<p.Length; i+=4)
                sum += p[i]*q[i]+p[i+1]*q[i+1]+p[i+2]*q[i+2]+p[i+3]*q[i+3];
            return sum;
        }

        private static void Search(float[] patch, Template[] items, Hit[] scores, bool refine, bool inner=false)
        {

            Grid grid = inner ? Inner : refine ? Fine : Coarse;
            var v = new float[grid.X.Length];
            int moves = refine ? 1 : 3;
            int runs = refine ? Math.Min(Shortlist, scores.Length) : 1;
            for (int s=0; s<runs; s++)
            {
                var seed = scores[s];
                if (refine && seed.Value <= 0) break;
                int size = seed.Size;
                int cx = seed.X;
                int cy = seed.Y;
                if (refine) scores[s].Value = 0;
                int d0 = refine ? size-7 : inner ? 46 : 34;
                int d1 = refine ? size+7 : 106;
                for (int d=d0; d<=d1; d+= refine ? 1 : 6)
                {
                    int[] offsets = grid.Offsets[d];
                    int r = (int)Math.Ceiling(.37*d);
                    // Bound displacement by icon size as well as by absolute
                    // position: a small detail far along the HUD is not a face.
                    int x0 = Math.Max(Math.Max(r, LeftOffset - 5*d), refine ? cx-4 : 40);
                    int y0 = Math.Max(Math.Max(r, H - (int)(1.6*d)), refine ? cy-4 : 42);
                    int x1 = Math.Min(Math.Min(W-r-1, LeftOffset - (int)(1.45*d)), refine ? cx+4 : W-25);
                    int y1 = Math.Min(H-r-1, refine ? cy+4 : H-21);
                    if (inner)
                    {
                        x0=Math.Max(x0,LeftOffset-(int)(3.8*d));
                        x1=Math.Min(x1,LeftOffset-(int)(1.9*d));
                        y0=Math.Max(y0,H-(int)(.92*d));
                        y1=Math.Min(y1,H-(int)(.46*d));
                    }
                    for (int y=y0; y<=y1; y+=moves)
                    for (int x=x0; x<=x1; x+=moves)
                    {
                        for (int j=0; j<v.Length; j++) v[j]=patch[y*W+x+offsets[j]];
                        if (!Normalize(v)) continue;
                        int start = refine ? s : 0, end = refine ? s+1 : items.Length;
                        for (int i=start; i<end; i++)
                        {
                            var reference = inner ? items[refine ? seed.Index : i].Core :
                                refine ? items[seed.Index].Large : items[i].Small;
                            if(reference==null) continue;
                            float value = Dot(v, reference);
                            if (value <= scores[i].Value) continue;
                            scores[i].Value = value;
                            scores[i].X = x;
                            scores[i].Y = y;
                            scores[i].Size = d;
                        }
                    }
                }
            }
        }

        private static int Compare(Hit a, Hit b) { return b.Value.CompareTo(a.Value); }

        // Include all heroes at the winning geometry, even if a close rival
        // missed the coarse shortlist or was refined somewhere else.
        private static float RunnerUp(float[] patch, Template[] items, Hit best, float other)
        {
            if (best.Value <= 0) return 0;
            int[] offsets = Fine.Offsets[best.Size];
            var v = new float[offsets.Length];
            for (int j=0; j<v.Length; j++) v[j] = patch[best.Y*W + best.X + offsets[j]];
            if (!Normalize(v)) return best.Value;
            for (int i=0; i<items.Length; i++)
                if (i != best.Index) other = Math.Max(other, Dot(v, items[i].Large));
            return other;
        }

        // A spatially varying neutral highlight can dominate grayscale correlation.
        // Subtract a fitted brightness plane shared by RGB, preserving channel
        // differences. Use the same inner disk and filtering for both sources.
        private static bool CorrectLight(float[] v)
        {
            double xx=0, ax=0, ay=0;
            for (int j=0; j<Fine.X.Length; j++)
            {
                int x=Fine.X[j], y=Fine.Y[j];
                double intensity=(v[3*j]+v[3*j+1]+v[3*j+2])/3.0;
                xx+=x*x;
                ax+=x*intensity;
                ay+=y*intensity;
            }
            // The centered disk is symmetric in both axes.
            for (int j=0; j<Fine.X.Length; j++)
            {
                float tilt=(float)((ax*Fine.X[j]+ay*Fine.Y[j])/xx);
                for(int c=0;c<3;c++) v[3*j+c]-=tilt;
            }
            return Normalize(v);
        }

        private static float[] ColorReference(Bitmap icon)
        {
            var v=new float[3*Fine.X.Length];
            for(int j=0;j<Fine.X.Length;j++)
            {
                int x=(int)(icon.Width*(.5+Fine.X[j]/(2.0*Fine.N)));
                int y=(int)(icon.Height*(.5+Fine.Y[j]/(2.0*Fine.N)));
                for(int a=-1;a<=1;a++)
                for(int b=-1;b<=1;b++)
                {
                    var c=icon.GetPixel(x+a,y+b);
                    v[3*j]+=c.B/9f;
                    v[3*j+1]+=c.G/9f;
                    v[3*j+2]+=c.R/9f;
                }
            }
            return CorrectLight(v) ? v : null;
        }

        private static bool ColorProbe(IntPtr data, int width, int height, int stride, Hit h, float[] v, byte[] row)
        {
            double scale=height/720.0, diameter=h.Size*scale;
            double cx=width/2-(int)(LeftOffset*scale)+(h.X+.5)*scale;
            double cy=height-(int)(H*scale)+(h.Y+.5)*scale;
            int left=(int)Math.Floor(cx-.4*diameter), right=(int)Math.Ceiling(cx+.4*diameter);
            if(left<0 || right>width || 4*(right-left)>row.Length) return false;
            Array.Clear(v,0,v.Length);
            for(int b=-1;b<=1;b++)
            {
                int last=-1;
                for(int j=0;j<Fine.X.Length;j++)
                {
                    int y=(int)Math.Floor(cy+diameter*(Fine.Y[j]/(2.0*Fine.N)+b/48.0));
                    if(y<0 || y>=height) return false;
                    if(y!=last)
                    {
                        Marshal.Copy(IntPtr.Add(data,y*stride+left*4),row,0,4*(right-left));
                        last=y;
                    }
                    for(int a=-1;a<=1;a++)
                    {
                        int x=(int)Math.Floor(cx+diameter*(Fine.X[j]/(2.0*Fine.N)+a/48.0));
                        if(x<left || x>=right) return false;
                        int p=4*(x-left);
                        for(int c=0;c<3;c++) v[3*j+c]+=row[p+c]/9f;
                    }
                }
            }
            return CorrectLight(v);
        }

        private static bool ConfirmColor(IntPtr data,int width,int height,int stride,
            Template[] items,Hit[] scores,out float score,out float margin)
        {
            score=margin=0;
            var v=new float[Fine.X.Length*3];
            var row=new byte[4*(int)Math.Ceiling(114*height/720.0)];
            int winner=scores[0].Index;
            if(!ColorProbe(data,width,height,stride,scores[0],v,row)) return false;
            float rival=0;
            for(int i=0;i<items.Length;i++)
            {
                if(items[i].ColorDisk==null) return false;
                float value=Dot(v,items[i].ColorDisk);
                if(i==winner) score=Math.Min(1,value);
                else rival=Math.Max(rival,value);
            }
            if(score<.75f || score-rival<.02f) return false;
            for(int i=1;i<Math.Min(Shortlist,scores.Length);i++)
            {
                Hit h=scores[i];
                if(h.Value<=0) break;
                if(!ColorProbe(data,width,height,stride,h,v,row)) return false;
                rival=Math.Max(rival,Dot(v,items[h.Index].ColorDisk));
            }
            margin=Math.Max(0,score-rival);
            return margin>=.02f;
        }

        private static float[] SubDisk(float[] disk,int limit)
        {
            if(disk==null) return null;
            int n=0;
            for(int j=0;j<Fine.X.Length;j++)
                if(Fine.X[j]*Fine.X[j]+Fine.Y[j]*Fine.Y[j]<limit) n++;
            var v=new float[n*3];
            int k=0;
            for(int j=0;j<Fine.X.Length;j++)
                if(Fine.X[j]*Fine.X[j]+Fine.Y[j]*Fine.Y[j]<limit)
                    for(int c=0;c<3;c++) v[k++]=disk[3*j+c]*1000;
            return Normalize(v) ? v : null;
        }

        // A zoomed portrait can put the rim inside the usual sample disk.
        // Search all heroes again using a tighter disk, independently of
        // the first shortlist. Require agreement at both color radii.
        private static int InnerMatch(IntPtr data,int width,int height,int stride,float[] patch,
            Template[] items, ref float score,ref float margin)
        {
            var hits=new Hit[items.Length];
            for(int i=0;i<items.Length;i++) hits[i].Index=i;
            Search(patch,items,hits,false,true);
            Array.Sort(hits,Compare);
            Search(patch,items,hits,true,true);
            int count=Math.Min(Shortlist,hits.Length);
            Array.Sort(hits,0,count,Comparer<Hit>.Create(Compare));
            var v=new float[3*Fine.X.Length];
            var row=new byte[4*(int)Math.Ceiling(114*height/720.0)];
            float first=0,second=0;
            int winner=-1;
            for(int i=0;i<count;i++)
            {
                Hit h=hits[i];
                if(h.Value<=0) break;
                if(!ColorProbe(data,width,height,stride,h,v,row)) return 0;
                var a=SubDisk(v,80);
                var b=SubDisk(v,64);
                if(a==null || b==null) return 0;
                var item=items[h.Index];
                float val=Math.Min(Dot(a,item.CoreColor),Dot(b,item.CenterColor));
                if(val>first){second=first;first=val;winner=i;}
                else second=Math.Max(second,val);
            }
            if(first<.94f || first-second<.075f || winner<0 || hits[winner].Value<MinScore) return 0;
            var best=hits[winner];
            if(!ColorProbe(data,width,height,stride,best,v,row)) return 0;
            var outer=SubDisk(v,80);
            var center=SubDisk(v,64);
            for(int j=0;j<items.Length;j++)
                if(j!=best.Index)
                    second=Math.Max(second,Math.Max(Dot(outer,items[j].CoreColor),Dot(center,items[j].CenterColor)));
            first=Math.Min(1,first);
            if(first-second<.075f) return 0;
            score=first;
            margin=first-second;
            return items[best.Index].Id;
        }

        internal static int Match(IntPtr bgra, int width, int height, int stride, out float score, out float margin)
        {
            score = margin = 0;
            if (bgra == IntPtr.Zero || height < 720 || height > 5000 || width < height*1.4 ||
                width > 10000 || width > height*2.6 || stride < width*4 ||
                (long)stride*height > int.MaxValue) return 0;
            try
            {
                float[] patch = ReadHud(bgra, width, height, stride);
                if (patch == null) return 0;
                Template[] items = Templates();
                if (items == null) return 0;
                // Recompute the same search space every time. A previous frame
                // must never hide an alternative or inflate the confidence gap.
                var scores = new Hit[items.Length];
                for (int i=0; i<scores.Length; i++) scores[i].Index = i;
                Search(patch, items, scores, false);
                Array.Sort(scores, Compare);
                Search(patch, items, scores, true);
                Array.Sort(scores, 0, Math.Min(Shortlist, scores.Length), Comparer<Hit>.Create(Compare));
                var best = scores[0];
                score = Math.Min(1, best.Value);
                margin = Math.Max(0, score - RunnerUp(patch, items, best, scores[1].Value));
                // Require a second feature
                // to agree on the identity and location even for a strong
                // grayscale result: low-detail edges can look like faces.
                float verified=0, gap=0;
                bool agrees=score>=.82f && margin>=.01f &&
                    ConfirmColor(bgra,width,height,stride,items,scores,out verified,out gap);
                if (score >= MinScore && margin >= MinMargin)
                {
                    if (agrees) return items[best.Index].Id;
                    score=Math.Max(0,verified);
                    margin=gap;
                }
                if (agrees && verified>=.90f && gap>=.075f)
                {
                    score=verified;
                    margin=gap;
                    return items[best.Index].Id;
                }
                return InnerMatch(bgra,width,height,stride,patch,items,ref score,ref margin);
            }
            catch (Exception)
            {
                score = margin = 0;
            }
            return 0;
        }
    }
}
