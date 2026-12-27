using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HexDesk
{
    // One synchronous observation. All mutable image data belongs to this call only.
    internal static partial class HudAugments
    {
        private const int N = 12, Area = N*N;
        private const int Light = 94;
        private static readonly int[] Empty = new int[0];
        private static readonly Lazy<Model[]> Models = new Lazy<Model[]>(ReadModels);

        // A prototype represents an image, not necessarily a single augment.
        private sealed class Model
        {
            internal int[] Ids;
            internal int Blue, Green;
            internal float[] V;
            internal float[][] Template;
            internal double DX,DY,Span;
        }

        private struct Hit
        {
            internal int Id, X, Y, Size;
            internal float Score;
        }

        // Ignore the outer HUD rim. Use the second mask only for a bright counter
        // in the lower right. The other three quadrants still have to agree.
        private static readonly int[][] Masks={Mask(false),Mask(true)};
        private static int[] Mask(bool counter)
        {
            var cells=new List<int>();
            for(int y=2;y<22;y++)
            for(int x=2;x<22;x++)
                if (!counter || x<15 || y<15) cells.Add(y*24+x);
            return cells.ToArray();
        }

        private static bool Normalize(float[] v)
        {
            float sum=0,power=0;
            foreach(float f in v) {sum+=f;power+=f*f;}
            float mean=sum/v.Length;
            power-=sum*mean;
            if(power<16*16*v.Length) return false;
            float norm=(float)(1/Math.Sqrt(power));
            for(int i=0;i<v.Length;i++) v[i]=(v[i]-mean)*norm;
            return true;
        }

        // A missing generator output is a supported text-only configuration.
        static partial void AddLocalModels(Action<int[], int, int, byte[]> add);

        private static Model[] ReadModels()
        {
            var result = new List<Model>();
            bool invalid=false;
            AddLocalModels((ids,blue,green,levels) =>
            {
                if(invalid || ids==null || ids.Length==0 || levels==null || levels.Length!=576)
                { invalid=true;return; }
                var model=new Model {Ids=ids,Blue=blue,Green=green,V=new float[Area]};
                var gray = new byte[576];
                int x0=24, y0=24, x1=-1, y1=-1;
                for (int j=0; j<576; j++)
                {
                    gray[j]=(byte)Math.Min(255,levels[j]*4);
                    if (gray[j]<Light) continue;
                    x0=Math.Min(x0,j%24); x1=Math.Max(x1,j%24);
                    y0=Math.Min(y0,j/24); y1=Math.Max(y1,j/24);
                }
                int side=Math.Max(x1-x0,y1-y0)+1;
                if (side<6 || !Sample(gray,24,24,(x1+x0)*.5,(y1+y0)*.5,side,model.V))
                    { invalid=true;return; }
                model.Span=side;
                model.DX=(x1+x0)*.5-11.5;
                model.DY=(y1+y0)*.5-11.5;
                model.Template=new float[Masks.Length][];
                for(int m=0;m<Masks.Length;m++)
                {
                    model.Template[m]=Array.ConvertAll(Masks[m],p=>(float)gray[p]);
                    if(!Normalize(model.Template[m])) { invalid=true;return; }
                }
                result.Add(model);
            });
            return invalid ? Array.Empty<Model>() : result.ToArray();
        }

        // Normalized correlation on the bright glyph with a small dark margin. Measure
        // glyph size instead of assuming that the HUD kept the card's original padding.
        private static bool Sample(byte[] gray,int width,int height,double x,double y,double size,float[] v)
        {
            double step=size*1.19/N;
            double left=x-(N-1)*.5*step, top=y-(N-1)*.5*step;
            float mean=0, sum=0;
            int k=0;
            for (int j=0; j<N; j++)
            {
                double py=top+j*step;
                int iy=(int)Math.Max(0,Math.Min(height-2,py));
                float fy=(float)Math.Max(0,Math.Min(1,py-iy));
                int row=iy*width;
                for (int i=0; i<N; i++)
                {
                    double px=left+i*step;
                    int ix=(int)Math.Max(0,Math.Min(width-2,px));
                    float fx=(float)Math.Max(0,Math.Min(1,px-ix));
                    int p=row+ix;
                    float a=gray[p]+fx*(gray[p+1]-gray[p]);
                    float b=gray[p+width]+fx*(gray[p+width+1]-gray[p+width]);
                    float value=a+fy*(b-a);
                    v[k++]=value;
                    mean+=value;
                    sum+=value*value;
                }
            }
            mean/=Area;
            sum-=mean*mean*Area;
            if (sum<Area*16*16) return false;
            float f=(float)(1/Math.Sqrt(sum));
            for (int i=0;i<Area;i++) v[i]=(v[i]-mean)*f;
            return true;
        }

        private static float Dot(float[] a,float[] b)
        {
            float sum=0;
            for (int i=0;i<Area;i+=4)
                sum+=a[i]*b[i]+a[i+1]*b[i+1]+a[i+2]*b[i+2]+a[i+3]*b[i+3];
            return sum;
        }

        private sealed class Region
        {
            private readonly int w,h,unit;
            private readonly byte[] gray, visited;
            private readonly int[] queue;
            private readonly float[] sample=new float[Area];
            private readonly float[] scores;
            private readonly Model[] models;

            internal Region(int width,int height,int scale,Model[] library)
            {
                w=width; h=height; unit=scale;
                gray=new byte[w*h]; visited=new byte[w*h];
                // The largest admissible blob fits this queue. Extra-large objects
                // use it as a ring, avoiding a region-sized int array per frame.
                queue=new int[8192];
                models=library;
                scores=new float[library.Length];
                similarities=new float[library.Length];
            }

            private readonly float[] full=new float[576];
            private readonly float[] similarities;
            private readonly float[][] observed={new float[Masks[0].Length],new float[Masks[1].Length]};
            // Independent budgets by slot centre. Keep the pixel plane continuous so
            // a glyph can straddle two bins without being cropped or counted twice.
            private readonly int[] attempts=new int[4];
            private bool Reserve(int x)
            {
                int bin=x<w-unit*61/100 ? (x<w/5 ? 0 : 1) : x<w-unit*23/100 ? 2 : 3;
                if(attempts[bin]>=128) return false;
                attempts[bin]++;
                return true;
            }

            private bool ReadGrid(double cx,double cy,double step)
            {
                double left=cx-11.5*step, top=cy-11.5*step;
                if(left<0 || top<0 || cx+11.5*step>=w-1 || cy+11.5*step>=h-1) return false;
                int k=0;
                for(int j=0;j<24;j++)
                {
                    double y=top+j*step;
                    int row=(int)y*w;
                    float fy=(float)(y-(int)y);
                    for(int i=0;i<24;i++)
                    {
                        double x=left+i*step;
                        int p=row+(int)x;
                        float fx=(float)(x-(int)x);
                        float a=gray[p]+fx*(gray[p+1]-gray[p]);
                        float b=gray[p+w]+fx*(gray[p+w+1]-gray[p+w]);
                        full[k++]=a+fy*(b-a);
                    }
                }
                return true;
            }

            private float Fit(double x,double y,double step,Model seed)
            {
                if(!ReadGrid(x,y,step)) return 0;
                int[] cells=Masks[1];
                var v=seed.Template[1];
                float sum=0,power=0,dot=0;
                for(int i=0;i<cells.Length;i++)
                {
                    float f=full[cells[i]];
                    sum+=f; power+=f*f; dot+=f*v[i];
                }
                power-=sum*sum/cells.Length;
                return power<16*16*cells.Length ? 0 : (float)(dot/Math.Sqrt(power));
            }

            // Locate by the central glyph first. Compare all 160 complete prototypes
            // at that same registration, including near twins outside the offer history.
            private void Propose(int x0,int y0,int x1,int y1,int count,IntPtr pixels,int stride,
                int top,int skip,HashSet<int> offered,List<Hit> hits)
            {
                int size=Math.Max(x1-x0,y1-y0)+1;
                if(size<Math.Max(7,unit/155) || size>unit*.047 ||
                    Math.Min(x1-x0,y1-y0)+1<size*.46 || count<size*size*.085 ||
                    count>size*size*.90) return;
                double x=(x0+x1)*.5, y=(y0+y1)*.5;
                if(x<size*.68 || y<size*.68 || x+size*.68>=w || y+size*.68>=h) return;
                foreach(var prior in hits)
                    if(Math.Abs(prior.X-x)<size*.42 && Math.Abs(prior.Y-y)<size*.42 &&
                        prior.Score>.96 && prior.Id!=0) return;
                if(!Reserve((int)x) || !Sample(gray,w,h,x,y,size,sample)) return;

                float peak=0;
                for(int i=0;i<models.Length;i++)
                {
                    scores[i]=Dot(sample,models[i].V);
                    if(scores[i]>peak) peak=scores[i];
                }
                if(peak<.65f) return;
                for(int ds=-1;ds<=1;ds++)
                for(int dx=-1;dx<=1;dx++)
                for(int dy=-1;dy<=1;dy++)
                {
                    if(dx==0 && dy==0 && ds==0) continue;
                    if(!Sample(gray,w,h,x+dx*size*.044,y+dy*size*.044,size*(1+ds*.085),sample)) continue;
                    for(int i=0;i<models.Length;i++)
                        if(scores[i]>=peak-.20f) scores[i]=Math.Max(scores[i],Dot(sample,models[i].V));
                }
                int seed=0;
                for(int i=1;i<scores.Length;i++) if(scores[i]>scores[seed]) seed=i;
                if(scores[seed]<.79f) return;
                Model s=models[seed];
                float best=0;
                double cx=0,cy=0,step=0;
                for(int ds=-3;ds<=3;ds++)
                {
                    double d=(size/s.Span)*(1+.045*ds);
                    for(int dx=-1;dx<=1;dx++)
                    for(int dy=-1;dy<=1;dy++)
                    {
                        double xx=x-s.DX*d+dx*d*.63, yy=y-s.DY*d+dy*d*.63;
                        float v=Fit(xx,yy,d,s);
                        if(v>best) {best=v;cx=xx;cy=yy;step=d;}
                    }
                }
                if(best<.77f) return;
                double bx=cx,by=cy,bs=step;
                for(int ds=-1;ds<=1;ds++)
                for(int dx=-1;dx<=1;dx++)
                for(int dy=-1;dy<=1;dy++)
                {
                    double xx=bx+dx*bs*.26, yy=by+dy*bs*.26, d=bs*(1+.022*ds);
                    float v=Fit(xx,yy,d,s);
                    if(v>best) {best=v;cx=xx;cy=yy;step=d;}
                }
                Confirm(cx,cy,step,pixels,stride,top,skip,offered,hits,false);
            }

            private void Confirm(double cx,double cy,double step,IntPtr pixels,int stride,
                int top,int skip,HashSet<int> offered,List<Hit> hits,bool rim)
            {
                if(!ReadGrid(cx,cy,step)) return;
                int bright=0;
                for(int j=16;j<22;j++)
                for(int i=16;i<22;i++) if(full[j*24+i]>135) bright++;
                int mask=bright>=2 ? 1 : 0;
                var cells=Masks[mask];
                var obs=observed[mask];
                for(int i=0;i<cells.Length;i++) obs[i]=full[cells[i]];
                if(!Normalize(obs)) return;
                int winner=-1;
                float best=0;
                float second=0;
                for(int i=0;i<models.Length;i++)
                {
                    float v=0;
                    var m=models[i].Template[mask];
                    for(int j=0;j<obs.Length;j++) v+=obs[j]*m[j];
                    similarities[i]=v;
                    if(v>best) {second=best;best=v;winner=i;}
                    else if(v>second) second=v;
                }
                if(best<.89f || winner<0) return;
                Model model=models[winner];
                // A closed square rim gives the physical slot even if an overlaid
                // number has merged with the glyph. Still require independent shape.
                if(rim)
                {
                    if(best<.93f || !Sample(gray,w,h,cx+step*model.DX,cy+step*model.DY,
                        step*model.Span,sample)) return;
                    scores[winner]=Dot(sample,model.V);
                }
                if(scores[winner]<.78f) return;
                // Estimate colour from the matched foreground, not border/counter pixels.
                // Luminance alone cannot separate many recoloured tier variants.
                double blue=0,green=0,total=0;
                for(int i=0;i<cells.Length;i++)
                {
                    if(obs[i]<.045f || model.Template[mask][i]<.045f) continue;
                    int p=cells[i];
                    int ix=(int)Math.Round(cx+(p%24-11.5)*step);
                    int iy=(int)Math.Round(cy+(p/24-11.5)*step);
                    int color=Marshal.ReadInt32(pixels,(top+iy*skip)*stride+ix*skip*4);
                    int b=color&255,g=(color>>8)&255,r=(color>>16)&255;
                    double weight=obs[i]*obs[i];
                    blue+=(b-r)*weight;green+=(g-r)*weight;total+=(r+g+b)*weight;
                }
                if(total<=0) return;
                double db=300*blue/total-model.Blue, dg=300*green/total-model.Green;
                bool known=best-second>=.012f && Math.Abs(db)<=32 && Math.Abs(dg)<=32;
                // Small, resampled graphics can resemble a neighbouring tier more
                // than their original. A competing tint can veto, never reassign.
                double error=Math.Sqrt(db*db+dg*dg);
                if(known && error>12)
                    for(int i=0;i<models.Length;i++)
                    {
                        if(i==winner || similarities[i]<best-.065f) continue;
                        double b=300*blue/total-models[i].Blue, g=300*green/total-models[i].Green;
                        if(Math.Sqrt(b*b+g*g)+10<error) {known=false;break;}
                    }
                int id=0;
                if(known && model.Ids.Length==1) id=model.Ids[0];
                // Offers may break an exact image tie only. No fallback to a different
                // prototype, even with one offered ID or a plausible runner up.
                if(known && model.Ids.Length>1 && offered!=null && best>=.93f && scores[winner]>=.82f)
                {
                    foreach(int key in model.Ids)
                    {
                        if(!offered.Contains(key)) continue;
                        if(id!=0) {id=0;break;}
                        id=key;
                    }
                }
                var hit=new Hit{X=(int)Math.Round(cx),Y=(int)Math.Round(cy),Size=(int)Math.Round(24*step),Score=best,Id=id};
                for(int i=0;i<hits.Count;i++)
                {
                    Hit other=hits[i];
                    if(Math.Max(Math.Abs(hit.X-other.X),Math.Abs(hit.Y-other.Y))>.43*Math.Max(hit.Size,other.Size)) continue;
                    if(other.Score>hit.Score) {var swap=other;other=hit;hit=swap;}
                    if(hit.Id!=other.Id && hit.Score-other.Score<.012f) hit.Id=0;
                    hits[i]=hit;
                    return;
                }
                if(hits.Count<32) hits.Add(hit);
            }

            private bool HasRim(int l,int t,int r,int b,int threshold)
            {
                if(Math.Abs((r-l)-(b-t))>2 || r-l<12 || b-t<12) return false;
                int sides=0;
                for(int i=1;i<=8;i++)
                {
                    int x=l+i*(r-l)/9, y=t+i*(b-t)/9;
                    if(gray[t*w+x]>=threshold || gray[(t+1)*w+x]>=threshold) sides++;
                    if(gray[b*w+x]>=threshold || gray[(b-1)*w+x]>=threshold) sides++;
                    if(gray[y*w+l]>=threshold || gray[y*w+l+1]>=threshold) sides++;
                    if(gray[y*w+r]>=threshold || gray[y*w+r-1]>=threshold) sides++;
                }
                return sides>=28;
            }

            internal void Scan(IntPtr pixels,int stride,int top,int skip,HashSet<int> offered,List<Hit> hits)
            {
                // One contiguous left-to-centre strip, including the old gap and seams.
                // Exclude the bottom skill, summoner and inventory rows at the source.
                int bytes=w*skip*4;
                var row=new byte[bytes*2];
                int off=(skip-1)*4;
                for(int y=0;y<h;y++)
                {
                    int length=(y<h-unit*.10 ? w : w-unit*23/100)*skip*4;
                    int origin=(top+y*skip)*stride;
                    Marshal.Copy(IntPtr.Add(pixels,origin),row,0,length);
                    if(skip>1) Marshal.Copy(IntPtr.Add(pixels,origin+(skip-1)*stride),row,bytes,length);
                    for(int p=0,k=y*w;p<length;p+=skip*4,k++)
                    {
                        int v=row[p]+6*row[p+1]+3*row[p+2];
                        if(skip==1) gray[k]=(byte)(v/10);
                        else
                        {
                            int q=p+off,r=p+bytes,t=r+off;
                            v+=row[q]+row[r]+row[t]+6*(row[q+1]+row[r+1]+row[t+1])
                                +3*(row[q+2]+row[r+2]+row[t+2]);
                            gray[k]=(byte)(v/40);
                        }
                    }
                }
                // A second level separates glyphs attached to bright rims or numbers.
                for(byte level=1;level<=2;level++)
                {
                    int threshold=level==1 ? Light : 141;
                    Array.Clear(attempts,0,attempts.Length);
                    for(int seed=gray.Length-1;seed>=0;seed--)
                    {
                        if(gray[seed]<threshold || visited[seed]==level) continue;
                        int x0=seed%w, x1=x0, y0=seed/w, y1=y0;
                        int count=1;
                        queue[0]=seed;
                        visited[seed]=level;
                        for(int k=0;k<count;k++)
                        {
                            int p=queue[k&8191],x=p%w,y=p/w;
                            if(x<x0) x0=x; if(x>x1) x1=x;
                            if(y<y0) y0=y; if(y>y1) y1=y;
                            for(int yy=Math.Max(0,y-1);yy<=Math.Min(h-1,y+1);yy++)
                            for(int xx=Math.Max(0,x-1);xx<=Math.Min(w-1,x+1);xx++)
                            {
                                int q=yy*w+xx;
                                if(visited[q]==level || gray[q]<threshold) continue;
                                visited[q]=level;
                                if(count-k>=queue.Length) return;
                                queue[(count++)&8191]=q;
                            }
                        }
                        int size=Math.Max(x1-x0,y1-y0)+1;
                        if(size>=unit*.012 && size<=unit*.070 && count<size*size*.78 &&
                            HasRim(x0,y0,x1,y1,threshold) && Reserve((x0+x1)/2))
                        {
                            Confirm((x0+x1)*.5,(y0+y1)*.5,size/24.0,pixels,stride,top,skip,offered,hits,true);
                        }
                        if(size<Math.Max(5,unit/185) || size>unit*.047 || count<size*size*.085) continue;
                        // Never let an adjacent decorative rim displace the initial seed.
                        Propose(x0,y0,x1,y1,count,pixels,stride,top,skip,offered,hits);
                        int pad=(size+1)/2;
                        int l=Math.Max(0,x0-pad), r=Math.Min(w-1,x1+pad);
                        int t=Math.Max(0,y0-pad), b=Math.Min(h-1,y1+pad);
                        int left=x0,right=x1,up=y0,down=y1;
                        for(int j=t;j<=b;j++)
                        for(int i=l;i<=r;i++)
                        {
                            if(gray[j*w+i]<threshold) continue;
                            if(i<left) left=i; if(i>right) right=i;
                            if(j<up) up=j; if(j>down) down=j;
                        }
                        if(left!=x0 || right!=x1 || up!=y0 || down!=y1)
                            Propose(left,up,right,down,count,pixels,stride,top,skip,offered,hits);
                    }
                }
            }
        }

        private static bool Neighbors(Hit a,Hit b)
        {
            int s=Math.Max(a.Size,b.Size);
            if(Math.Min(a.Size,b.Size)<.72*s) return false;
            int dx=Math.Abs(a.X-b.X),dy=Math.Abs(a.Y-b.Y);
            return Math.Min(dx,dy)<=.32*s && Math.Max(dx,dy)>=.70*s && Math.Max(dx,dy)<=2.55*s;
        }

        private static int[] Group(List<Hit> hits,out int ambiguous)
        {
            // Find the single best connected row, column or grid. One distant hit,
            // repeated ID or unreadable slot cannot invalidate an independent cluster.
            ambiguous=0;
            List<Hit> best=null;
            bool tied=false;
            while(hits.Count>0)
            {
                var group=new List<Hit>{hits[0]};
                hits.RemoveAt(0);
                for(int i=0;i<group.Count;i++)
                for(int j=hits.Count-1;j>=0;j--)
                {
                    if(!Neighbors(group[i],hits[j])) continue;
                    group.Add(hits[j]);
                    hits.RemoveAt(j);
                }
                var ids=new HashSet<int>();
                var good=new List<Hit>();
                group.Sort((a,b)=>b.Score.CompareTo(a.Score));
                foreach(var h in group)
                {
                    if(h.Id==0 || !ids.Add(h.Id)) {ambiguous++;continue;}
                    good.Add(h);
                }
                if(good.Count==0) continue;
                if(good.Count>6 || (good.Count==1 && good[0].Score<.92f))
                {
                    ambiguous+=good.Count;
                    continue;
                }
                if(best==null || good.Count>best.Count)
                {
                    if(best!=null) ambiguous+=best.Count;
                    best=good;
                    tied=false;
                }
                else
                {
                    ambiguous+=good.Count;
                    if(good.Count==best.Count) tied=true;
                }
            }
            if(best==null) return Empty;
            if(tied) {ambiguous+=best.Count;return Empty;}
            best.Sort((a,b)=>a.X==b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            return best.ConvertAll(h=>h.Id).ToArray();
        }

        internal static int[] Detect(IntPtr bgra,int width,int height,int stride)
        {
            int raw,ambiguous;
            return Detect(bgra,width,height,stride,null,out raw,out ambiguous);
        }

        internal static int[] Detect(IntPtr bgra,int width,int height,int stride,int[] offered,
            out int rawHits,out int ambiguous)
        {
            rawHits=ambiguous=0;
            if(bgra.ToInt64()<65536 || height<640 || height>4320 || width<height*1.33 ||
                width>height*2.7 || width>10000 || stride<width*4 || (long)height*stride>int.MaxValue)
                return Empty;
            try
            {
                var models=Models.Value;
                if(models.Length==0) return Empty;
                var history=offered!=null && offered.Length>0 && offered.Length<=256 ?
                    new HashSet<int>(offered) : null;
                int skip=Math.Max(1,height/960);
                int unit=height/skip;
                int top=height*76/100;
                int right=width/2+height/10;
                var region=new Region(right/skip,(height-top)/skip,unit,models);
                var hits=new List<Hit>(8);
                region.Scan(bgra,stride,top,skip,history,hits);
                rawHits=hits.Count;
                return Group(hits,out ambiguous);
            }
            catch(Exception) {rawHits=ambiguous=0;return Empty;}
        }
    }
}
