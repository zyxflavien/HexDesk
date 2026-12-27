using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HexDesk
{
    // One synchronous observation of the bottom-centre ability bar. No capture,
    // UI state, previous answer or frame data is retained between calls.
    internal static class SkillEvidence
    {
        private const int Left=250, W=342, H=122;
        private const int Record=5+32*32*3;
        private static readonly Lazy<Icon[]> Library=new Lazy<Icon[]>(Load,true);
        private sealed class Icon
        {
            internal int Id, Slot;
            internal uint Mask;
            internal float[] Small, Gray, Color;
        }

        private struct Hit
        {
            internal int X,Y,D,Index;
            internal float Score, Gap;
        }

        // Integral RGB and luma sums. The same cell geometry is used on the
        // downsampled HUD and the 32-pixel reference artwork.
        private sealed class Patch
        {
            private readonly int pitch;
            private readonly int[] red, green, blue, gray;
            internal Patch(int width,int height)
            {
                pitch=width+1;
                int n=pitch*(height+1);
                red=new int[n]; green=new int[n]; blue=new int[n]; gray=new int[n];
            }
            internal void Put(int x,int y,int r,int g,int b)
            {
                int i=(y+1)*pitch+x+1;
                red[i]=red[i-1]+red[i-pitch]-red[i-pitch-1]+r;
                green[i]=green[i-1]+green[i-pitch]-green[i-pitch-1]+g;
                blue[i]=blue[i-1]+blue[i-pitch]-blue[i-pitch-1]+b;
                gray[i]=(3*red[i]+6*green[i]+blue[i])/10;
            }
            internal bool Read(IntPtr p,int width,int height,int stride)
            {
                double scale=height/720.0;
                int left=width/2-(int)Math.Round(Left*scale);
                int cols=(int)Math.Ceiling(W*scale);
                int n=(int)Math.Round(scale), div=n*n;
                if(left<0 || left+cols>width || n<1) return false;
                var row=new byte[cols*4*n];
                var offsets=new int[W];
                for(int x=0;x<W;x++)
                    offsets[x]=4*Math.Min(cols-n,(int)Math.Round((x+.5)*scale-n*.5));
                for(int y=0;y<H;y++)
                {
                    int py=Math.Min(height-n,height-(int)Math.Round((H-y-.5)*scale+n*.5));
                    for(int j=0;j<n;j++)
                        Marshal.Copy(IntPtr.Add(p,(py+j)*stride+left*4),row,j*cols*4,cols*4);
                    for(int x=0;x<W;x++)
                    {
                        int r=0,g=0,b=0;
                        for(int j=0;j<n;j++)
                        for(int k=offsets[x]+4*j*cols,end=k+4*n;k<end;k+=4)
                        {
                            r+=row[k+2];g+=row[k+1];b+=row[k];
                        }
                        Put(x,y,r/div,g/div,b/div);
                    }
                }
                return true;
            }

            // Ignore the centre where cooldown digits and unlearned markers
            // are common. Level ticks and hotkey labels lie outside the icon.
            internal bool Describe(int x,int y,int d,float[] lum,float[] rgb)
            {
                int n=rgb==null?6:8, k=0;
                int x0=x-d/2,y0=y-d/2;
                for(int j=0;j<n;j++)
                {
                    int top=(y0+(j*d+n/2)/n)*pitch;
                    int bottom=(y0+((j+1)*d+n/2)/n)*pitch;
                    for(int i=0;i<n;i++)
                    {
                        if(j>=2 && j<n-2 && i>=2 && i<n-2) continue;
                        int a=x0+(i*d+n/2)/n, b=x0+((i+1)*d+n/2)/n;
                        int tl=top+a,tr=top+b,bl=bottom+a,br=bottom+b;
                        float f=(float)pitch/((bottom-top)*(b-a));
                        lum[k]=(gray[br]-gray[bl]-gray[tr]+gray[tl])*f;
                        if(rgb!=null)
                        {
                            rgb[3*k]=(red[br]-red[bl]-red[tr]+red[tl])*f;
                            rgb[3*k+1]=(green[br]-green[bl]-green[tr]+green[tl])*f;
                            rgb[3*k+2]=(blue[br]-blue[bl]-blue[tr]+blue[tl])*f;
                        }
                        k++;
                    }
                }
                return Normalize(lum) && (rgb==null || Normalize(rgb));
            }
        }

        private static bool Normalize(float[] v)
        {
            float mean=0,power=0;
            for(int i=0;i<v.Length;i++) mean+=v[i];
            mean/=v.Length;
            for(int i=0;i<v.Length;i++){v[i]-=mean;power+=v[i]*v[i];}
            if(power<16*v.Length) return false;
            float m=(float)(1/Math.Sqrt(power));
            for(int i=0;i<v.Length;i++) v[i]*=m;
            return true;
        }

        private static uint Sign(float[] v)
        {
            uint result=0;
            for(int i=0;i<v.Length;i++) if(v[i]>0) result|=1u<<i;
            return result;
        }

        private static int Bits(uint x)
        {
            x-=((x>>1)&0x55555555u);
            x=(x&0x33333333u)+((x>>2)&0x33333333u);
            x=(x+(x>>4))&0x0f0f0f0fu;
            x+=x>>8; x+=x>>16;
            return (int)(x&63);
        }

        private static float Dot(float[] a,float[] b)
        {
            float sum=0;
            for(int i=0;i<a.Length;i+=4)
                sum+=a[i]*b[i]+a[i+1]*b[i+1]+a[i+2]*b[i+2]+a[i+3]*b[i+3];
            return sum;
        }

        private static Icon[] Load()
        {
            try
            {
                string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"assets");
                string path=Path.Combine(dir,"skills.bin");
                const FileAttributes bad=FileAttributes.ReparsePoint|FileAttributes.Offline;
                if((File.GetAttributes(dir)&bad)!=0 || (File.GetAttributes(path)&bad)!=0) return null;
                using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var reader=new BinaryReader(fs))
                {
                    if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="HDSKILL1") return null;
                    int count=reader.ReadInt32();
                    if(count<8 || count>2048 || count%4!=0 || fs.Length!=12L+count*Record) return null;
                    var icons=new Icon[count];
                    var p=new Patch(32,32);
                    int previous=0;
                    for(int i=0;i<count;i++)
                    {
                        int id=reader.ReadInt32(),slot=reader.ReadByte();
                        if(id<=0 || slot!=i%4 || (slot==0?id<=previous:id!=previous)) return null;
                        previous=id;
                        var raw=reader.ReadBytes(3072);
                        if(raw.Length!=3072) return null;
                        for(int j=0;j<1024;j++) p.Put(j%32,j/32,raw[j*3],raw[j*3+1],raw[j*3+2]);
                        var t=new Icon{Id=id,Slot=slot,Small=new float[32],Gray=new float[48],Color=new float[144]};
                        if(!p.Describe(16,16,32,t.Small,null) || !p.Describe(16,16,32,t.Gray,t.Color)) return null;
                        t.Mask=Sign(t.Small);
                        icons[i]=t;
                    }
                    return icons;
                }
            }
            catch(Exception){return null;}
        }

        private static int Compare(Hit a,Hit b){return b.Score.CompareTo(a.Score);}

        private static Hit[] Search(Patch p,Icon[] icons)
        {
            var seeds=new Hit[icons.Length];
            var masks=new uint[icons.Length];
            for(int i=0;i<icons.Length;i++) masks[i]=icons[i].Mask;
            var v=new float[32];
            for(int d=16;d<=52;d+=3)
            {
                int step=Math.Max(2,d/10);
                int x0=Math.Max(d/2+3,Left-6*d),x1=Math.Min(W-d/2-3,Left+2*d);
                int y0=Math.Max(d/2+3,H-3*d),y1=Math.Min(H-20,H-(int)(.74*d));
                for(int y=y0;y<=y1;y+=step)
                for(int x=x0;x<=x1;x+=step)
                {
                    if(!p.Describe(x,y,d,v,null)) continue;
                    uint mask=Sign(v);
                    for(int j=0;j<icons.Length;j++)
                    {
                        if(Bits(mask^masks[j])>8) continue;
                        float val=Dot(v,icons[j].Small);
                        if(val<.70f || val<=seeds[j].Score) continue;
                        seeds[j]=new Hit{Index=j,X=x,Y=y,D=d,Score=val};
                    }
                }
            }

            return seeds;
        }

        // Desaturated icons can still present good luminance contrast.
        private static float Similarity(Icon t,float[] g,float[] c)
        {
            float gray=Dot(g,t.Gray);
            if(gray<.60f) return gray;
            return Math.Min(1,Math.Max(gray*.965f,.55f*gray+.45f*Dot(c,t.Color)));
        }

        private static Hit Refine(Patch p,Icon[] icons,Hit seed,float[] g,float[] c)
        {
            Hit best=new Hit{Index=seed.Index};
            int r=seed.D>=38?3:2;
            for(int d=seed.D-3;d<=seed.D+3;d++)
            for(int y=seed.Y-r;y<=seed.Y+r;y++)
            for(int x=seed.X-r;x<=seed.X+r;x++)
            {
                if(x<d/2 || x+(d+1)/2>W || y<d/2 || y+(d+1)/2>H) continue;
                if(!p.Describe(x,y,d,g,c)) continue;
                float val=Similarity(icons[seed.Index],g,c);
                if(val>best.Score) best=new Hit{Index=seed.Index,X=x,Y=y,D=d,Score=val};
            }
            if(best.Score<.84f) return best;
            p.Describe(best.X,best.Y,best.D,g,c);
            float rival=0;
            for(int j=0;j<icons.Length;j++)
                if(j!=best.Index) rival=Math.Max(rival,Similarity(icons[j],g,c));
            best.Gap=best.Score-rival;
            return best;
        }

        // The global search retains one peak per artwork. Check the missing cell
        // explicitly so a duplicated Q or another hero's spell cannot pass as a gap.
        private static bool ForeignAt(Patch p,Icon[] icons,int index,int x,int y,int size,float[] g,float[] c)
        {
            for(int d=size-2;d<=size+2;d+=2)
            for(int dy=-2;dy<=2;dy++)
            for(int dx=-2;dx<=2;dx++)
            {
                int px=x+dx,py=y+dy;
                if(px<d/2 || py<d/2 || px+(d+1)/2>W || py+(d+1)/2>H) continue;
                if(!p.Describe(px,py,d,g,c)) continue;
                float own=Similarity(icons[index],g,c);
                for(int j=0;j<icons.Length;j++)
                    if(j!=index && Similarity(icons[j],g,c)>=Math.Max(.865f,own+.05f)) return true;
            }
            return false;
        }

        // A pair proposes a layout but can never identify a hero by itself.
        private static bool Pair(Hit a,Hit b)
        {
            if(a.D==0 || b.D==0) return false;
            double size=(a.D+b.D)*.5;
            double step=(b.X-a.X)/(double)(b.Index-a.Index);
            return Math.Abs(a.Y-b.Y)<=size*.18+1 && Math.Abs(a.D-b.D)<=size*.25+2 &&
                   step>=size*.88 && step<=size*1.65;
        }

        private static bool Strong(Hit h)
        {
            return h.Score>=.87f && h.Gap>=.075f;
        }

        private static int Decide(Patch p,Icon[] icons,Hit[] seeds,out int slots,out float score,out float margin)
        {
            slots=0;score=margin=0;
            var proposals=new Hit[icons.Length/4];
            for(int j=0;j<seeds.Length;j+=4)
            for(int i=j;i<j+3;i++)
            for(int k=i+1;k<j+4;k++)
            {
                if(!Pair(seeds[i],seeds[k])) continue;
                float rank=seeds[i].Score+seeds[k].Score;
                if(rank>proposals[j/4].Score)
                    proposals[j/4]=new Hit{Index=j,Score=rank};
            }
            Array.Sort(proposals,Compare);
            int id=0, matched=0, opposing=0;
            float best=0,lead=0;
            for(int i=0;i<Math.Min(8,proposals.Length) && proposals[i].Score>0;i++)
            {
                int n;
                float value,gap;
                bool clearPair;
                int hero=VerifyRow(p,icons,seeds,proposals[i].Index,out n,out value,out gap,out clearPair);
                // Two clear, correctly spaced spells cannot establish identity,
                // but they can contradict another hero even if a third is hidden.
                if(clearPair || hero!=0)
                {
                    if(opposing!=0) return 0;
                    opposing=icons[proposals[i].Index].Id;
                }
                if(hero==0) continue;
                id=hero;matched=n;best=value;lead=gap;
            }
            slots=matched;score=best;margin=lead;
            return id;
        }

        private static int VerifyRow(Patch p,Icon[] icons,Hit[] seeds,int baseIndex,
            out int slots,out float score,out float margin,out bool clearPair)
        {
            slots=0;score=margin=0;clearPair=false;
            var hits=new Hit[4];
            var gray=new float[48];var rgb=new float[144];
            int n=0,id=icons[baseIndex].Id;
            float quality=0,gap=0;
            int first=-1,last=-1;
            for(int i=0;i<4;i++)
            {
                var seed=seeds[baseIndex+i];
                if(seed.D==0) continue;
                var h=Refine(p,icons,seed,gray,rgb);
                if(!Strong(h)) continue;
                hits[i]=h;
                if(h.Score>=.93f && h.Gap>=.10f)
                    for(int j=0;j<i;j++)
                    {
                        var a=hits[j];
                        if(a.Score>=.93f && a.Gap>=.10f && Math.Abs(a.Y-h.Y)<=2 &&
                            Math.Abs(a.D-h.D)<=3 && Pair(a,h)) clearPair=true;
                    }
                if(first<0) first=i;
                last=i;
            }
            if(first<0 || first==last || !Pair(hits[first],hits[last])) return 0;
            double step=(hits[last].X-hits[first].X)/(double)(last-first);
            for(int i=0;i<4;i++)
            {
                if(hits[i].D==0)
                {
                    var estimate=new Hit{X=(int)Math.Round(hits[first].X+step*(i-first)),
                        Y=(hits[first].Y+hits[last].Y)/2,D=(hits[first].D+hits[last].D)/2,
                        Index=baseIndex+i};
                    var h=Refine(p,icons,estimate,gray,rgb);
                    if(!Strong(h)) continue;
                    hits[i]=h;
                }
                n++;quality+=hits[i].Score;gap+=hits[i].Gap;
            }
            if(n<3 || quality/n<.90f || gap/n<.10f) return 0;
            // Least-squares fit for the horizontal pitch. Never infer a
            // hero from an isolated button or a cluster in the inventory.
            double sx=0,sy=0,sd=0,si=0,sii=0,six=0;
            for(int i=0;i<4;i++) if(hits[i].D>0)
            {
                sx+=hits[i].X; sy+=hits[i].Y; sd+=hits[i].D;
                si+=i;sii+=i*i;six+=i*hits[i].X;
            }
            double pitch=(n*six-si*sx)/(n*sii-si*si);
            double origin=(sx-pitch*si)/n,y=sy/n,d=sd/n;
            double offset=Left-origin,elevation=H-y;
            if(d<15 || d>54 || pitch<.96*d || pitch>1.55*d ||
               offset<1.6*pitch || offset>5*pitch || elevation<.72*pitch || elevation>2.45*pitch ||
               origin<d*.45 || origin+3*pitch>W-d*.45) return 0;
            for(int i=0;i<4;i++)
            {
                var h=hits[i];
                double x=origin+pitch*i;
                if(h.D==0)
                {
                    if(ForeignAt(p,icons,baseIndex+i,(int)Math.Round(x),(int)Math.Round(y),
                        (int)Math.Round(d),gray,rgb)) return 0;
                    continue;
                }
                if(Math.Abs(h.X-x)>Math.Max(1.6,d*.07) || Math.Abs(h.Y-y)>Math.Max(1.6,d*.07) ||
                   Math.Abs(h.D-d)>Math.Max(2,d*.10)) return 0;
            }
            slots=n;score=Math.Min(1,quality/n);margin=Math.Min(1,gap/n);
            return id;
        }

        internal static int Match(IntPtr bgra,int width,int height,int stride,
            out int slots,out float score,out float margin)
        {
            slots=0;score=margin=0;
            if(bgra==IntPtr.Zero || height<720 || height>5000 || width<height*1.3 ||
               width>10000 || width>height*3.7 || stride<4*width || (long)stride*height>int.MaxValue)
                return 0;
            try
            {
                var icons=Library.Value;
                if(icons==null) return 0;
                var patch=new Patch(W,H);
                if(!patch.Read(bgra,width,height,stride)) return 0;
                var seeds=Search(patch,icons);
                return Decide(patch,icons,seeds,out slots,out score,out margin);
            }
            catch(Exception){slots=0;score=margin=0;return 0;}
        }
    }
}
