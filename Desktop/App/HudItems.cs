using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace HexDesk
{
    // Single-frame, bottom-centre inventory only. No acquisition, UI or match state.
    internal static class HudItems
    {
        private const int Left = 38, W = 272, H = 112;
        private const int Fine = 8, Cells = Fine * Fine - 4;
        private static readonly int[] Empty = new int[0];
        internal static void RefreshCatalog() { Library=new Lazy<Icon[]>(Load,true); }
        private static Lazy<Icon[]> Library = new Lazy<Icon[]>(Load, true);

        private sealed class Index { public Entry[] Equipment { get; set; } }
        private sealed class Entry
        {
            public int Id { get; set; }
            public int X { get; set; }
            public int Y { get; set; }
            public int Sprite { get; set; }
            public string Name { get; set; }
        }

        private sealed class Icon
        {
            internal int Id, Mask;
            internal bool Report;
            internal readonly float[] Small = new float[65], Detail = new float[Cells*3];
        }

        private struct Hit
        {
            internal int X, Y, Size, Index;
            internal float Value, Margin;
        }

        private static Entry[] ReadEntries(string dir)
        {
            string path = Path.Combine(dir, "arsenal.dat");
            if (!File.Exists(path) || new FileInfo(path).Length > 16*1024*1024) return null;
            string line;
            using (var file = new StreamReader(path, new UTF8Encoding(false,true))) line=file.ReadLine();
            if (line==null || line.Length>512*1024 || line.Contains("__type")) return null;
            var catalog=new JavaScriptSerializer().Deserialize<Index>(line);
            var entries=catalog.Equipment;
            if (entries==null || entries.Length<2 || entries.Length>512) return null;
            return entries;
        }

        // Use the installed catalog for manual edits even when icon matching is off.
        internal static int[] EquipmentIds()
        {
            try
            {
                var entries=ReadEntries(RankData.Arsenal);
                if(entries==null)return Empty;
                var ids=new SortedSet<int>();
                foreach(var e in entries)
                    if(e!=null && e.Id>0 && !string.IsNullOrEmpty(e.Name) && GearCatalog.Name(e.Id)==e.Name)
                        ids.Add(e.Id);
                var result=new int[ids.Count];
                ids.CopyTo(result);
                return result;
            }
            catch(Exception){return Empty;}
        }

        // Only packaged artwork descriptors are cached. Every other buffer is call-local.
        private static Icon[] Load()
        {
            try
            {
                string dir = RankData.Arsenal;
                var entries=ReadEntries(dir);
                if(entries==null)return null;
                var ids=new HashSet<int>();
                var sheets=new SortedDictionary<int,List<Entry>>();
                foreach (var e in entries)
                {
                    if (e==null || e.Id<=0 || !ids.Add(e.Id) || e.Sprite<0 || e.Sprite>99 ||
                        string.IsNullOrEmpty(e.Name) || GearCatalog.Name(e.Id)!=e.Name) return null;
                    if (!sheets.ContainsKey(e.Sprite)) sheets.Add(e.Sprite,new List<Entry>());
                    sheets[e.Sprite].Add(e);
                }
                var icons=new List<Icon>();
                foreach (var sheet in sheets)
                using (var bmp=new Bitmap(Path.Combine(dir,"item"+sheet.Key+".png")))
                {
                    if (bmp.Width>4096 || bmp.Height>4096) return null;
                    var bits=bmp.LockBits(new Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,
                        PixelFormat.Format32bppArgb);
                    try
                    {
                        var pixels=new Patch(48,48);
                        var row=new byte[48*4];
                        foreach (var e in sheet.Value)
                        {
                            if (e.X<0 || e.Y<0 || e.X>bits.Width-48 || e.Y>bits.Height-48) return null;
                            for (int y=0;y<48;y++)
                            {
                                Marshal.Copy(IntPtr.Add(bits.Scan0,(e.Y+y)*bits.Stride+4*e.X),row,0,row.Length);
                                for (int x=0;x<48;x++) pixels.Set(x,y,row[x*4+2],row[x*4+1],row[x*4]);
                            }
                            // Include parts, consumables, rewards and evolutions in the competition.
                            // They must not be recorded as purchases of finished items.
                            var t=new Icon { Id=e.Id, Report=GearCatalog.Legendary(e.Id) ||
                                (GearCatalog.Boots(e.Id) && e.Id!=1001) };
                            if (pixels.Coarse(24,24,48,t.Small) && pixels.Describe(24,24,48,t.Detail))
                            {
                                t.Mask=Signature(t.Small);
                                icons.Add(t);
                            }
                        }
                    }
                    finally { bmp.UnlockBits(bits); }
                }
                // Refuse ambiguous shared artwork in both directions, including unsupported rivals.
                for (int i=0;i<icons.Count;i++)
                for (int j=0;j<i;j++)
                    if (Dot(icons[i].Detail,icons[j].Detail)>.964f)
                        icons[i].Report=icons[j].Report=false;
                return icons.Count<2 ? null : icons.ToArray();
            }
            catch (Exception) { return null; }
        }

        private sealed class Patch
        {
            private readonly int width, height, pitch;
            // A 10x10 colour sum fits into a ushort even across a wrapping prefix sum.
            private readonly ushort[] r,g,b;
            internal Patch(int width,int height)
            {
                this.width=width; this.height=height; pitch=width+1;
                r=new ushort[pitch*(height+1)]; g=new ushort[r.Length]; b=new ushort[r.Length];
            }
            internal void Clear()
            {
                Array.Clear(r,0,r.Length); Array.Clear(g,0,g.Length); Array.Clear(b,0,b.Length);
            }
            internal void Set(int x,int y,int red,int green,int blue)
            {
                int p=(y+1)*pitch+x+1;
                r[p]=unchecked((ushort)(r[p-1]+r[p-pitch]-r[p-pitch-1]+red));
                g[p]=unchecked((ushort)(g[p-1]+g[p-pitch]-g[p-pitch-1]+green));
                b[p]=unchecked((ushort)(b[p-1]+b[p-pitch]-b[p-pitch-1]+blue));
            }
            internal void Read(IntPtr bgra,int w,int h,int stride)
            {
                double scale=h/720.0;
                int left=w/2+(int)Math.Round(Left*scale), top=h-(int)Math.Round(H*scale);
                int cols=(int)Math.Ceiling(W*scale);
                if (left+cols>w || top<0) throw new ArgumentOutOfRangeException();
                int n=(int)Math.Round(scale), div=n*n;
                var buf=new byte[cols*4*n];
                var offsets=new int[W];
                for (int x=0;x<W;x++) offsets[x]=Math.Min(cols-n,(int)Math.Round((x+.5)*scale-n*.5))*4;
                try
                {
                    for (int y=0;y<H;y++)
                    {
                        int sy=Math.Min(h-n,top+(int)Math.Round((y+.5)*scale-n*.5));
                        for (int j=0;j<n;j++)
                            Marshal.Copy(IntPtr.Add(bgra,(sy+j)*stride+left*4),buf,j*cols*4,cols*4);
                        for (int x=0;x<W;x++)
                        {
                            int red=0,green=0,blue=0;
                            for (int j=0;j<n;j++)
                            {
                                int k=offsets[x]+j*cols*4;
                                for (int i=0;i<n;i++,k+=4)
                                {
                                    red+=buf[k+2]; green+=buf[k+1]; blue+=buf[k];
                                }
                            }
                            Set(x,y,red/div,green/div,blue/div);
                        }
                    }
                }
                finally { Array.Clear(buf,0,buf.Length); }
            }

            private static int Rect(ushort[] plane, int p, int dy, int dx)
            {
                return unchecked((ushort)(plane[p]+plane[p+dy+dx]-plane[p+dx]-plane[p+dy]));
            }

            private int Light(int x,int y,int w,int h)
            {
                int p=y*pitch+x;
                return (Rect(r,p,h*pitch,w)+2*Rect(g,p,h*pitch,w)+Rect(b,p,h*pitch,w))/(4*w*h);
            }

            // A blank cell must be a dark, quiet interior bounded by long, lighter
            // rails. A flat patch of HUD background does not count as a slot.
            internal bool Blank(int x,int y,int spacing)
            {
                int extent=(spacing*55+50)/100;
                if (x<extent || y<extent || x+extent>=width || y+extent>=height) return false;
                int gap=spacing/5, low=255, high=0, sum=0;
                for(int j=-1;j<=1;j++)
                for(int i=-1;i<=1;i++)
                {
                    int v=Light(x+i*gap-1,y+j*gap-1,2,2);
                    if(v>60) return false;
                    low=Math.Min(low,v); high=Math.Max(high,v); sum+=v;
                }
                if(high-low>24) return false;
                int threshold=sum/9+10, sides=0;
                for(int direction=-1;direction<=1;direction+=2)
                {
                    int vertical=0,horizontal=0;
                    for(int t=spacing*36/100;t<=extent;t++)
                    {
                        vertical=Math.Max(vertical,Light(x+t*direction,y-gap,1,2*gap));
                        horizontal=Math.Max(horizontal,Light(x-gap,y+t*direction,2*gap,1));
                    }
                    if(vertical>=threshold) sides++;
                    if(horizontal>=threshold) sides++;
                }
                return sides>=3;
            }

            private static bool Normalize(float[] v,int n,int area)
            {
                float red=0,green=0,blue=0;
                for (int i=0;i<n;i+=3) {red+=v[i];green+=v[i+1];blue+=v[i+2];}
                // A flat saturated patch must never stand in for textured icon artwork.
                float mean=(red+green+blue)/n, power=0;
                float color=n==63 ? 1f : .82f;
                red=red*(3*(1-color)/n)+mean*color;
                green=green*(3*(1-color)/n)+mean*color;
                blue=blue*(3*(1-color)/n)+mean*color;
                for (int i=0;i<n;i+=3)
                {
                    float a=v[i]-=red, b=v[i+1]-=green, c=v[i+2]-=blue;
                    power+=a*a+b*b+c*c;
                }
                if (power<100*n*area*area) return false;
                float f=(float)(1/Math.Sqrt(power));
                for (int i=0;i<n;i++) v[i]*=f;
                return true;
            }

            internal bool Coarse(int cx,int cy,int d,float[] v)
            {
                int step=Math.Max(2,(d+3)/6);
                int x=cx-step*5/2, y=cy-step*5/2;
                if (x<0 || y<0 || x+5*step>width || y+5*step>height) return false;
                int delta=step*pitch, k=0;
                for (int j=0;j<5;j++)
                {
                    int p=y*pitch+x+j*delta;
                    for (int i=0;i<5;i++,p+=step)
                    {
                        if ((i==0 || i==4) && (j==0 || j==4)) continue;
                        v[k++]=Rect(r,p,delta,step);
                        v[k++]=Rect(g,p,delta,step);
                        v[k++]=Rect(b,p,delta,step);
                    }
                }
                return Normalize(v,k,step*step);
            }

            // Rounded offset of the k-th cell boundary measured from the icon centre.
            private static int Offset(int k,int d)
            {
                return (k*d+505)/10-50;
            }

            internal bool Describe(int cx,int cy,int d,float[] v)
            {
                if (cx-d/2<0 || cy-d/2<0 || cx+d/2>width || cy+d/2>height) return false;
                int k=0;
                for (int j=0;j<Fine;j++)
                {
                    int y=cy+Offset(j-4,d);
                    int dy=cy+Offset(j-3,d)-y;
                    for (int i=0;i<Fine;i++)
                    {
                        if ((i==0 || i==7) && (j==0 || j==7)) continue;
                        int x=cx+Offset(i-4,d);
                        int dx=cx+Offset(i-3,d)-x;
                        int p=y*pitch+x;
                        float f=1f/(dy*dx);
                        v[k++]=Rect(r,p,dy*pitch,dx)*f;
                        v[k++]=Rect(g,p,dy*pitch,dx)*f;
                        v[k++]=Rect(b,p,dy*pitch,dx)*f;
                    }
                }
                return Normalize(v,k,1);
            }
        }

        private static float Dot(float[] x,float[] y)
        {
            float s=0;
            for (int i=0;i<x.Length;i+=5)
                s+=x[i]*y[i]+x[i+1]*y[i+1]+x[i+2]*y[i+2]+x[i+3]*y[i+3]+x[i+4]*y[i+4];
            return s;
        }

        private static bool Structure(float[] a,float[] b)
        {
            // Require agreement of the *spatial* contrasts independent of hue.
            float xy=0,xx=0,yy=0;
            for (int i=0;i<Cells*3/2;i+=3)
            {
                int j=i+Cells*3/2;
                for(int c=0;c<3;c++)
                {
                    float x=a[i+c]-a[j+c], y=b[i+c]-b[j+c];
                    xy+=x*y;xx+=x*x;yy+=y*y;
                }
            }
            return xx>.04f && yy>.04f && xy>.67*Math.Sqrt(xx*yy);
        }

        // Fast shortlist only. Every final hit competes against the complete library.
        private static int Signature(float[] v)
        {
            int bits=0;
            for (int i=0;i<63;i+=2) bits=(bits<<1) | (v[i]>0?1:0);
            return bits;
        }

        private static int Distance(int a,int b)
        {
            unchecked
            {
                uint x=(uint)(a^b);
                x-=(x>>1)&0x55555555;
                x=(x&0x33333333)+((x>>2)&0x33333333);
                return (int)((((x+(x>>4))&0x0F0F0F0F)*0x01010101)>>24);
            }
        }

        private static List<Hit> Locate(Patch patch,Icon[] icons)
        {
            var seeds=new Hit[icons.Length];
            var small=new float[65];
            // Enumerate distinct coarse cell spacings instead of repeating equivalent scales.
            for (int cell=2;cell<=7;cell++)
            {
                int d=cell*6, step=cell<=3?2:cell<=5?3:4;
                int x0=Math.Max(d/2,(int)(d*2.7)-Left), x1=Math.Min(W-d/2,11*d-Left);
                int y0=Math.Max(d/2,H-(int)(3.8*d)), y1=H-d/2;
                for (int y=y0;y<=y1;y+=step)
                for (int x=x0;x<=x1;x+=step)
                {
                    if (!patch.Coarse(x,y,d,small)) continue;
                    int best=-1, mask=Signature(small);
                    float value=.74f;
                    for (int i=0;i<icons.Length;i++)
                    {
                        if (Distance(mask,icons[i].Mask)>11) continue;
                        float score=Dot(small,icons[i].Small);
                        if (score>value) { best=i; value=score; }
                    }
                    if (best>=0 && seeds[best].Value<value)
                        seeds[best]=new Hit { Index=best, X=x, Y=y, Size=d, Value=value };
                }
            }
            Array.Sort(seeds,(a,b)=>b.Value.CompareTo(a.Value));
            var hits=new List<Hit>();
            var fine=new float[Cells*3];
            for (int i=0;i<Math.Min(32,seeds.Length) && seeds[i].Value>0;i++)
            {
                var s=seeds[i];
                Hit peak=new Hit();
                for (int y=s.Y-2;y<=s.Y+2;y++)
                for (int x=s.X-2;x<=s.X+2;x++)
                for (int d=Math.Max(12,s.Size-4);d<=Math.Min(40,s.Size+4);d++)
                {
                    if (!patch.Describe(x,y,d,fine)) continue;
                    float score=Dot(icons[s.Index].Detail,fine);
                    if (score>peak.Value) peak=new Hit { Index=s.Index, X=x, Y=y, Size=d, Value=score };
                }
                if (peak.Value<.83f || !patch.Describe(peak.X,peak.Y,peak.Size,fine)) continue;
                float second=0;
                for (int j=0;j<icons.Length;j++)
                    if (j!=s.Index) second=Math.Max(second,Dot(icons[j].Detail,fine));
                peak.Margin=peak.Value-second;
                if (peak.Margin>=.055f && Structure(icons[s.Index].Detail,fine)) hits.Add(peak);
            }
            Array.Clear(fine,0,fine.Length);
            Array.Clear(small,0,small.Length);
            return hits;
        }

        private static bool ExtendsRow(Patch patch, Icon[] icons, int x,int y,int size)
        {
            var detail=new float[Cells*3];
            try
            {
                for(int dy=-1;dy<=1;dy++)
                for(int dx=-1;dx<=1;dx++)
                {
                    if (!patch.Describe(x+dx,y+dy,size,detail)) continue;
                    foreach(var icon in icons)
                        if (Dot(icon.Detail,detail)>=.80f && Structure(icon.Detail,detail)) return true;
                }
                return false;
            }
            finally { Array.Clear(detail,0,detail.Length); }
        }

        // A complete span in *both* directions permits a second look at a gap.
        // Re-evaluate the current pixels against every icon, never fill by prediction.
        private static void ReviewGaps(Patch patch, Icon[] icons, Hit[] cells, int x,int y,int step)
        {
            int n=0, rows=0, cols=0, sizes=0;
            for (int k=0;k<6;k++)
            {
                if (cells[k].Value<=0) continue;
                n++; rows|=1<<(k/3); cols|=1<<(k%3); sizes+=cells[k].Size;
            }
            if (n<3 || n==6 || rows!=3 || (cols&5)!=5) return;
            int d=(sizes+n/2)/n;
            var detail=new float[Cells*3];
            var scores=new float[icons.Length];
            try
            {
                for(int k=0;k<6;k++)
                {
                    if (cells[k].Value>0) continue;
                    Array.Clear(scores,0,scores.Length);
                    for (int dx=-1;dx<=1;dx++)
                    for (int dy=-1;dy<=1;dy++)
                    for (int size=Math.Max(12,d-2);size<=d+2;size+=2)
                    {
                        if (!patch.Describe(x+k%3*step+dx,y+k/3*step+dy,size,detail)) continue;
                        for(int j=0;j<icons.Length;j++)
                        {
                            float score=Dot(detail,icons[j].Detail);
                            if (score>scores[j] && score>.68f && Structure(icons[j].Detail,detail)) scores[j]=score;
                        }
                    }
                    int winner=0;
                    for (int j=1;j<icons.Length;j++) if (scores[j]>scores[winner]) winner=j;
                    if (scores[winner]<.81f) continue;
                    bool clear=true;
                    for (int j=0;j<icons.Length;j++)
                        if (j!=winner && scores[winner]-scores[j]<.11f) clear=false;
                    for (int j=0;j<6;j++)
                        if (cells[j].Value>0 && cells[j].Index==winner) clear=false;
                    if (clear) cells[k]=new Hit { Index=winner, Size=d, Value=scores[winner] };
                }
            }
            finally { Array.Clear(detail,0,detail.Length); }
        }

        // A small icon may lose detail when normalized to 720p. Recheck only its
        // original location, against all templates, without lowering the threshold.
        private static bool ConfirmNative(IntPtr pixels,int w,int h,int stride,Hit hit,Icon[] icons)
        {
            double scale=h/720.0;
            int size=(int)Math.Round(hit.Size*scale);
            if(scale<1.4 || size>80) return false;
            int radius=size/2+9, side=2*radius;
            int left=w/2+(int)Math.Round((Left+hit.X)*scale)-radius;
            int top=h-(int)Math.Round((H-hit.Y)*scale)-radius;
            if(left<0 || top<0 || top+side>h || left+side>w) return false;
            var local=new Patch(side,side);
            var row=new byte[side*4];
            var detail=new float[Cells*3];
            var best=new float[Cells*3];
            try
            {
                for(int y=0;y<side;y++)
                {
                    Marshal.Copy(IntPtr.Add(pixels,(top+y)*stride+4*left),row,0,row.Length);
                    for(int x=0;x<side;x++) local.Set(x,y,row[4*x+2],row[4*x+1],row[4*x]);
                }
                float high=0;
                var target=icons[hit.Index].Detail;
                for(int y=radius-3;y<=radius+3;y++)
                for(int x=radius-3;x<=radius+3;x++)
                for(int d=size-6;d<=Math.Min(80,size+6);d++)
                {
                    if(!local.Describe(x,y,d,detail)) continue;
                    float score=Dot(detail,target);
                    if(score<=high) continue;
                    high=score;
                    Array.Copy(detail,best,detail.Length);
                }
                if(high<.91f || !Structure(target,best)) return false;
                for(int i=0;i<icons.Length;i++)
                    if(i!=hit.Index && high-Dot(best,icons[i].Detail)<.10f) return false;
                return true;
            }
            finally
            {
                local.Clear(); Array.Clear(row,0,row.Length);
                Array.Clear(detail,0,detail.Length); Array.Clear(best,0,best.Length);
            }
        }

        // A single finished item can precede every other purchase. Require a stronger
        // unique match plus the other five inventory wells, then let Monitor require
        // consecutive observations. Do not retain coordinates or any pixel data.
        private static int[] Single(Patch patch,Hit hit,Icon[] icons,IntPtr pixels,int w,int h,int stride)
        {
            var icon=icons[hit.Index];
            if(!icon.Report || !GearCatalog.Legendary(icon.Id) || hit.Margin<.10f) return Empty;
            for(int step=Math.Max(14,hit.Size);step<=Math.Min(45,(int)(hit.Size*1.30+1));step++)
            for(int slot=0;slot<6;slot++)
            {
                int x=hit.X-slot%3*step, y=hit.Y-slot/3*step;
                int bottom=H-y-step;
                if(x+Left<3.65*step || x+Left>6.70*step || bottom<.74*step ||
                    bottom>1.68*step || x<step/2 || x+2.5*step>W || y<step/2) continue;
                int k=0;
                for(;k<6;k++)
                    if(k!=slot && !patch.Blank(x+k%3*step,y+k/3*step,step)) break;
                if(k==6) return hit.Value>=.91f || ConfirmNative(pixels,w,h,stride,hit,icons)
                    ? new[]{icon.Id} : Empty;
            }
            return Empty;
        }

        private static int[] Fit(Patch patch,List<Hit> hits,Icon[] icons)
        {
            // For a populated grid two different artworks must agree on size and pitch.
            if (hits.Count<2 || hits.Count>9) return Empty;
            var cells=new Hit[6];
            var best=new Hit[6];
            double strength=0;
            int gridX=0,gridY=0,spacing=0;
            foreach (var a in hits)
            for (int pitch=Math.Max(14,a.Size-1);pitch<=Math.Min(48,(int)(a.Size*1.35+1));pitch++)
            for (int slot=0;slot<6;slot++)
            {
                int x0=a.X-slot%3*pitch, y0=a.Y-slot/3*pitch;
                int bottom=H-y0-pitch;
                if (x0<pitch/2 || x0+2.5*pitch>W || y0<pitch/2 ||
                    x0+Left<2.8*pitch || x0+Left>7.5*pitch ||
                    bottom<.53*pitch || bottom>1.95*pitch) continue;
                Array.Clear(cells,0,cells.Length);
                int tolerance=Math.Max(2,(int)(pitch*.105));
                foreach (var h in hits)
                {
                    if (Math.Abs(h.Size-a.Size)>Math.Max(3,a.Size*.16) ||
                        h.Size>pitch+1 || h.Size*1.35+1<pitch) continue;
                    int col=(h.X-x0+pitch/2)/pitch, row=(h.Y-y0+pitch/2)/pitch;
                    if (col<0 || col>2 || row<0 || row>1 ||
                        Math.Abs(h.X-x0-col*pitch)>tolerance || Math.Abs(h.Y-y0-row*pitch)>tolerance) continue;
                    int cell=3*row+col;
                    if (h.Value>cells[cell].Value) cells[cell]=h;
                }
                int count=0, strong=0;
                double sum=0, error=0;
                foreach (var c in cells)
                    if (c.Value>0) { count++;sum+=c.Value; if (c.Value>=.906f) strong++; }
                if (count<2 || (count<3 && strong==0 && sum<1.76)) continue;
                for (int j=0;j<cells.Length;j++)
                    if (cells[j].Value>0) error+=Math.Abs(cells[j].X-x0-(j%3)*pitch)+
                        Math.Abs(cells[j].Y-y0-(j/3)*pitch)+.25*Math.Abs(cells[j].Size-.88*pitch);
                sum-=error*.003;
                if (sum>strength)
                {
                    strength=sum;
                    Array.Copy(cells,best,6);
                    gridX=x0; gridY=y0; spacing=pitch;
                }
            }
            if (spacing==0) return Empty;
            // Reject a competing layout instead of carving three items out of a shop strip.
            foreach(var h in hits)
                if (h.Value>=.91f && (h.X<gridX-spacing*.65 || h.X>gridX+spacing*2.65 ||
                    h.Y<gridY-spacing*.65 || h.Y>gridY+spacing*1.65)) return Empty;
            ReviewGaps(patch,icons,best,gridX,gridY,spacing);
            for(int row=0; row<2; row++)
            {
                int k=row*3;
                if (best[k].Value==0 || best[k+1].Value==0 || best[k+2].Value==0) continue;
                int size=(best[k].Size+best[k+1].Size+best[k+2].Size+1)/3;
                int y=gridY+spacing*row;
                if (ExtendsRow(patch,icons,gridX-spacing,y,size) ||
                    ExtendsRow(patch,icons,gridX+3*spacing,y,size)) return Empty;
            }
            var result=new List<int>();
            foreach (var c in best)
                if (c.Value>0 && icons[c.Index].Report) result.Add(icons[c.Index].Id);
            return result.Count==0 ? Empty : result.ToArray();
        }

        internal static int[] Detect(IntPtr bgra,int width,int height,int stride)
        {
            if (bgra.ToInt64()<65536 || height<720 || height>5000 || width>10000 ||
                width<height*1.32 || width>height*2.65 || stride<width*4 ||
                (long)height*stride>int.MaxValue) return Empty;
            Patch patch=null;
            try
            {
                var icons=Library.Value;
                if (icons==null) return Empty;
                patch=new Patch(W,H);
                patch.Read(bgra,width,height,stride);
                var hits=Locate(patch,icons);
                // A larger search window over the same artwork and dark surround
                // can produce a weak second peak. Never merge separate slots or ties.
                if(hits.Count==2)
                {
                    int best=hits[0].Value>hits[1].Value?0:1;
                    var a=hits[best]; var b=hits[1-best];
                    if(a.Value>=.94f && a.Margin>=.12f && a.Value-b.Value>=.10f &&
                        b.Size>a.Size && Math.Abs(a.X-b.X)<=a.Size*.4 && Math.Abs(a.Y-b.Y)<=a.Size*.4)
                        hits.RemoveAt(1-best);
                }
                return hits.Count==1 ? Single(patch,hits[0],icons,bgra,width,height,stride)
                    : Fit(patch,hits,icons);
            }
            catch (Exception) { return Empty; }
            finally { if (patch!=null) patch.Clear(); }
        }
    }
}
