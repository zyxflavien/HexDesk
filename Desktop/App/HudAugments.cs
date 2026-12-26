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

        private sealed class Model
        {
            internal int Id, Blue, Green;
            internal float[] V, Full;
            internal double DX,DY,Span;
        }

        private struct Hit
        {
            internal int Id, X, Y, Size;
            internal float Score;
        }

        // The compiler removes the call if no local icons have been generated.
        static partial void AddLocalModels(Action<int[], int, int, byte[]> add);

        private static Model[] ReadModels()
        {
            var result = new List<Model>();
            AddLocalModels((ids, blue, green, levels) =>
            {
                if (ids.Length == 0 || levels.Length != 576) return;
                // Keep shared icons as competing templates, never as positive IDs.
                var model = new Model { Id = ids.Length == 1 ? ids[0] : 0,
                    Blue = blue, Green = green, V = new float[Area] };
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
                    return;
                model.Span=side;
                model.DX=(x1+x0)*.5-11.5;
                model.DY=(y1+y0)*.5-11.5;
                model.Full=new float[576];
                var avg=0f;
                for (int j=0;j<576;j++) avg+=gray[j];
                avg/=576;
                double energy=0;
                for (int j=0;j<576;j++) { float f=gray[j]-avg; energy+=f*f; model.Full[j]=f; }
                if (energy <= 0) return;
                float norm=(float)(1/Math.Sqrt(energy));
                for (int j=0;j<576;j++) model.Full[j]*=norm;
                result.Add(model);
            });
            return result.ToArray();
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
            }

            private readonly float[] full = new float[576];
            private float FullScore(double cx, double cy, double d, Model m)
            {
                double left=cx-11.5*d, top=cy-11.5*d;
                if (left<0 || top<0 || cx+11.5*d>=w-1 || cy+11.5*d>=h-1) return 0;
                float sum=0,power=0,dot=0;
                int k=0;
                for (int j=0;j<24;j++)
                {
                    double y=top+j*d;
                    int row=(int)y*w;
                    float fy=(float)(y-(int)y);
                    for (int i=0;i<24;i++)
                    {
                        double x=left+i*d;
                        int p=row+(int)x;
                        float fx=(float)(x-(int)x);
                        float a=gray[p]+fx*(gray[p+1]-gray[p]);
                        float b=gray[p+w]+fx*(gray[p+w+1]-gray[p+w]);
                        float v=a+fy*(b-a);
                        full[k]=v;
                        sum+=v; power+=v*v; dot+=v*m.Full[k++];
                    }
                }
                power-=sum*sum/576;
                return power<1 ? 0 : (float)(dot/Math.Sqrt(power));
            }

            private int Confirm(double x,double y,int size)
            {
                // Refine the layout on the best shape candidates, then compare every
                // template at that same location. Tier-specific frame marks matter.
                int seed=-1;
                float best=0;
                double cx=0,cy=0,scale=0;
                for (int i=0;i<scores.Length;i++) if (scores[i]>best) {seed=i;best=scores[i];}
                if(best<.79f) return -1;
                Model s=models[seed];
                best=0;
                for(int ds=-3;ds<=3;ds++)
                {
                    double d=(size/s.Span)*(1+.045*ds);
                    for(int dx=-1;dx<=1;dx++)
                    for(int dy=-1;dy<=1;dy++)
                    {
                        double xx=x-s.DX*d+dx*d*.63, yy=y-s.DY*d+dy*d*.63;
                        float v=FullScore(xx,yy,d,s);
                        if(v>best) {best=v;cx=xx;cy=yy;scale=d;}
                    }
                }
                if(best<.77f) return -1;
                FullScore(cx,cy,scale,s);
                float sum=0,power=0;
                for(int j=0;j<576;j++) {sum+=full[j];power+=full[j]*full[j];}
                float norm=(float)(1/Math.Sqrt(power-sum*sum/576));
                int winner=-1;
                float second=0;
                best=0;
                for(int i=0;i<models.Length;i++)
                {
                    float v=0;
                    var m=models[i].Full;
                    for(int j=0;j<576;j+=4)
                        v+=full[j]*m[j]+full[j+1]*m[j+1]+full[j+2]*m[j+2]+full[j+3]*m[j+3];
                    v*=norm;
                    if(v>best) {second=best;best=v;winner=i;}
                    else if(v>second) second=v;
                }
                if(best<.89f || best-second<.012f || winner<0 || scores[winner]<.78f) return -1;
                scores[winner]=best;
                return winner;
            }

            internal bool Scan(IntPtr pixels,int stride,int ox,int oy,int skip,List<Hit> hits)
            {
                // Use a local luminance plane only. Subsample high-resolution client areas.
                var row=new byte[w*skip*4];
                for (int y=0;y<h;y++)
                {
                    Marshal.Copy(IntPtr.Add(pixels,(oy+y*skip)*stride+ox*4),row,0,row.Length);
                    for (int x=0,p=0;x<w;x++,p+=skip*4)
                        gray[y*w+x]=(byte)((row[p]+6*row[p+1]+3*row[p+2])/10);
                }
                int attempts=0;
                for (int seed=0;seed<gray.Length;seed++)
                {
                    if (gray[seed]<Light || visited[seed]!=0) continue;
                    int x0=seed%w, x1=x0, y0=seed/w, y1=y0;
                    int count=1;
                    queue[0]=seed;
                    visited[seed]=1;
                    for (int k=0;k<count;k++)
                    {
                        int p=queue[k&8191], x=p%w, y=p/w;
                        if (x<x0) x0=x; if (x>x1) x1=x;
                        if (y<y0) y0=y; if (y>y1) y1=y;
                        for (int yy=Math.Max(0,y-1);yy<=Math.Min(h-1,y+1);yy++)
                        for (int xx=Math.Max(0,x-1);xx<=Math.Min(w-1,x+1);xx++)
                        {
                            int q=yy*w+xx;
                            if (visited[q]!=0 || gray[q]<Light) continue;
                            visited[q]=1;
                            if (count-k>=queue.Length) return false;
                            queue[(count++)&8191]=q;
                        }
                    }

                    int size=Math.Max(x1-x0,y1-y0)+1;
                    if (count>queue.Length || size<Math.Max(7,unit/130) ||
                        size>unit*.041 || count<size*size*.10) continue;
                    // Some glyphs have separate pieces, e.g. a hammer above an anvil.
                    // Extend the proposal, but never borrow pixels from the next slot.
                    int pad=(size+1)/2;
                    int l=Math.Max(0,x0-pad), endX=Math.Min(w-1,x1+pad);
                    int t=Math.Max(0,y0-pad), btm=Math.Min(h-1,y1+pad);
                    for (int j=t;j<=btm;j++)
                    for (int i=l;i<=endX;i++)
                    {
                        if (gray[j*w+i]<Light) continue;
                        if(i<x0) x0=i; if(i>x1) x1=i;
                        if(j<y0) y0=j; if(j>y1) y1=j;
                    }
                    size=Math.Max(x1-x0,y1-y0)+1;
                    if (size<Math.Max(9,unit/105) || size>unit*.041 ||
                        Math.Min(x1-x0,y1-y0)+1<size*.50 || count<size*size*.14 ||
                        count>size*size*.87) continue;
                    double cx=(x0+x1)*.5, cy=(y0+y1)*.5;
                    if (cx<size*.68 || cy<size*.68 || cx+size*.68>=w || cy+size*.68>=h) continue;
                    if (++attempts>96) return false;
                    if (!Sample(gray,w,h,cx,cy,size,sample)) continue;
                    float peak=0;
                    for(int i=0;i<models.Length;i++)
                    {
                        float value=Dot(sample,models[i].V);
                        scores[i]=value;
                        if (value>peak) peak=value;
                    }
                    if (peak<.66f) continue;
                    // Recheck local shifts and scale for every plausible rival, including
                    // the models deliberately assigned ID zero (ambiguous appearances).
                    for (int ds=-1;ds<=1;ds++)
                    for (int dx=-1;dx<=1;dx++)
                    for (int dy=-1;dy<=1;dy++)
                    {
                        if (dx==0 && dy==0 && ds==0) continue;
                        if (!Sample(gray,w,h,cx+dx*size*.044,cy+dy*size*.044,size*(1+ds*.085),sample)) continue;
                        for(int i=0;i<models.Length;i++)
                        {
                            if (scores[i]<peak-.21f) continue;
                            scores[i]=Math.Max(scores[i],Dot(sample,models[i].V));
                        }
                    }
                    int best=Confirm(cx,cy,size);
                    if (best<0) continue;
                    var model=models[best];
                    if (model.Id==0) continue;
                    float first=scores[best];
                    // Reject look-alikes with a different tint. This does not resolve
                    // ambiguous template groups, which have already been excluded.
                    double blue=0, green=0, total=0;
                    for (int i=0;i<count;i++)
                    {
                        int p=queue[i];
                        int bgr=Marshal.ReadInt32(pixels,(oy+(p/w)*skip)*stride+(ox+(p%w)*skip)*4);
                        int b=bgr&255,g=(bgr>>8)&255,r=(bgr>>16)&255;
                        int weight=gray[p]*gray[p];
                        blue+=(b-r)*weight; green+=(g-r)*weight; total+=(r+g+b)*weight;
                    }
                    if (total<=0 || Math.Abs(300*blue/total-model.Blue)>32 ||
                        Math.Abs(300*green/total-model.Green)>32) continue;
                    hits.Add(new Hit { X=ox+(int)cx*skip, Y=oy+(int)cy*skip, Size=size*skip,
                        Score=first, Id=model.Id });
                    if (hits.Count>4) return false;
                }
                return true;
            }
        }

        internal static int[] Detect(IntPtr bgra,int width,int height,int stride)
        {
            if (bgra==IntPtr.Zero || height<640 || height>4320 || width<height*1.33 ||
                width>height*2.7 || width>10000 || stride<width*4 || (long)height*stride>int.MaxValue)
                return Empty;
            try
            {
                var models=Models.Value;
                if (models.Length==0) return Empty;
                int skip=Math.Max(1,height/960);
                int unit=height/skip;
                var hits=new List<Hit>(4);
                int left=Math.Max(0,width/2-height*51/100);
                int right=width/2-height*13/100;
                int top=height*79/100;
                // Left anchored strip and bottom-center portrait/stat block. Keep out
                // of QWER, summoners and the item grid. Above QWER only the buff strip.
                int edge=Math.Min(left,width/5);
                if (!new Region(edge/skip,(height-top)/skip,unit,models).Scan(bgra,stride,0,top,skip,hits)
                    || !new Region((right-left)/skip,(height-top)/skip,unit,models).Scan(bgra,stride,left,top,skip,hits)
                    || !new Region((height*20/100)/skip,(height*11/100)/skip,unit,models).Scan(bgra,stride,right,top,skip,hits))
                    return Empty;
                if (hits.Count==0 || (hits.Count==1 && hits[0].Score<.92f)) return Empty;
                // All emitted slots must fit one compact row, column or 2x2 group.
                for (int i=0;i<hits.Count;i++)
                for (int j=0;j<i;j++)
                {
                    Hit a=hits[i],b=hits[j];
                    int s=Math.Max(a.Size,b.Size);
                    int dx=Math.Abs(a.X-b.X),dy=Math.Abs(a.Y-b.Y);
                    if (a.Id==b.Id || Math.Min(a.Size,b.Size)<s*.58 || Math.Max(dx,dy)>s*9 ||
                        Math.Max(dx,dy)<s*.9 || (Math.Min(dx,dy)>s*.46 &&
                        (Math.Max(dx,dy)>s*3.2 || Math.Abs(dx-dy)>s*.68))) return Empty;
                }
                hits.Sort((a,b)=>a.X.CompareTo(b.X));
                return hits.ConvertAll(hit=>hit.Id).ToArray();
            }
            catch (Exception) { return Empty; }
        }
    }
}
