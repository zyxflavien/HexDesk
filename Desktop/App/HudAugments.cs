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
            internal float[] Edges;
            internal byte[] Levels;
            internal float[] Interior,Contour;
            internal double DX,DY,Span;
        }

        private struct Hit
        {
            internal int Id, X, Y, Size, Reject, Prototype;
            internal int Deferred;
            internal bool Assisted, Local, GridVerified;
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

        // Horizontal and vertical contrast within the glyph. No sample touches
        // the outer rim or the lower-right numeric overlay, even at low scale.
        private static readonly int[] Core=Array.FindAll(Masks[1],p=>
            p%24>=4 && p%24<20 && p/24>=4 && p/24<20 && (p%24<13 || p/24<13));

        private static bool Edges(float[] grid,float[] output)
        {
            double power=0;
            int j=0;
            foreach(int p in Core)
            {
                float x=grid[p+1]-grid[p-1], y=grid[p+24]-grid[p-24];
                output[j++]=x;output[j++]=y;
                power+=x*x+y*y;
            }
            if(power<Core.Length*144) return false;
            float scale=(float)(1/Math.Sqrt(power));
            for(int i=0;i<j;i++) output[i]*=scale;
            return true;
        }

        private static float Correlation(float[] x,float[] y)
        {
            float sum=0;
            for(int i=0;i<x.Length;i++) sum+=x[i]*y[i];
            return sum;
        }

        // A missing generator output is a supported text-only configuration.
        static partial void AddLocalModels(Action<int[], int, int, byte[]> add);

        // A generator may merge visually identical icons with different file names.
        // Keep the text, card and HUD paths in agreement about such ties.
        internal static Dictionary<int,int> LocalFamilies()
        {
            var families=new Dictionary<int,int>();
            foreach(var model in Models.Value)
            {
                int first=int.MaxValue;
                foreach(int id in model.Ids) first=Math.Min(first,id);
                foreach(int id in model.Ids) families.Add(id,first);
            }
            return families;
        }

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
                model.Levels=gray;
                model.Interior=Array.ConvertAll(Masks[1],p=>(float)model.Levels[p]);
                model.Contour=new float[Core.Length*2];
                if(!Normalize(model.Interior) ||
                    !Edges(Array.ConvertAll(model.Levels,v=>(float)v),model.Contour))
                    Array.Clear(model.Interior,0,model.Interior.Length);
                model.DX=(x1+x0)*.5-11.5;
                model.DY=(y1+y0)*.5-11.5;
                model.Template=new float[Masks.Length][];
                model.Edges=new float[Core.Length*2];
                Edges(Array.ConvertAll(gray,v=>(float)v),model.Edges);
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
            // Only from the caller's independent, still-live first reroll
            // proof. An ordinary hint or a previously owned ID is insufficient.
            internal int FirstProof;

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
            private readonly float[] edges=new float[Core.Length*2];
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

            // Locate by the central glyph first. Compare all complete prototypes
            // at that same registration, including near twins outside the offer history.
            private void Propose(int x0,int y0,int x1,int y1,int count,IntPtr pixels,int stride,
                int top,int skip,HashSet<int> offered,List<Hit> hits,bool joined=false)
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
                if(joined && (Math.Abs(cx-x)>step*2 || Math.Abs(cy-y)>step*2 ||
                    Math.Abs(step*24-unit*.05)>unit*.003))return;
                Confirm(cx,cy,step,pixels,stride,top,skip,offered,hits,false,false,-1,joined);
            }

            // A translucent HUD wash adds colour to shadows and highlights alike.
            // Project each colour channel onto the zero-mean matched shape. Constant
            // offsets cancel. Measure shadow bias separately to distinguish a wash
            // from a genuinely different foreground hue or a competing offered icon.
            private bool SupportsContrast(IntPtr pixels,int stride,int top,int skip,
                double cx,double cy,double step,int mask,int winner,float best,
                double blue,double green,HashSet<int> offered)
            {
                var target=models[winner];
                if(offered==null || !WasOffered(target,offered) || step<1 ||
                    !Edges(full,edges) || Correlation(edges,target.Edges)<.90f) return false;
                var cells=Masks[mask];
                var vector=target.Template[mask];
                double b=0,g=0,r=0,darkB=0,darkG=0;
                int dark=0;
                for(int i=0;i<cells.Length;i++)
                {
                    int p=cells[i];
                    int x=(int)Math.Round(cx+(p%24-11.5)*step);
                    int y=(int)Math.Round(cy+(p/24-11.5)*step);
                    int color=Marshal.ReadInt32(pixels,(top+y*skip)*stride+x*skip*4);
                    int cb=color&255,cg=(color>>8)&255,cr=(color>>16)&255;
                    double weight=vector[i];
                    b+=cb*weight;g+=cg*weight;r+=cr*weight;
                    if(weight<-.012 && observed[mask][i]<-.012)
                    {
                        darkB+=cb-cr;darkG+=cg-cr;dark++;
                    }
                }
                double sum=r+g+b;
                if(dark<40 || sum<=0 || Math.Min(r,Math.Min(g,b))<sum*.14) return false;
                double db=300*(b-r)/sum,dg=300*(g-r)/sum;
                double eb=db-target.Blue,eg=dg-target.Green;
                double err=Math.Sqrt(eb*eb+eg*eg);
                double biasB=blue-target.Blue,biasG=green-target.Green;
                if(err>15 || Math.Sqrt(biasB*biasB+biasG*biasG)<err+5) return false;
                darkB/=dark;darkG/=dark;
                if(darkB*biasB+darkG*biasG<9*Math.Sqrt(biasB*biasB+biasG*biasG)) return false;
                for(int i=0;i<models.Length;i++)
                {
                    if(i==winner || similarities[i]<best-.065f) continue;
                    var rival=models[i];
                    if(WasOffered(rival,offered)) return false;
                    double x=db-rival.Blue,y=dg-rival.Green;
                    if(similarities[i]>best-.04f && Math.Sqrt(x*x+y*y)<err+5 &&
                        !DistinctGlyph(mask,winner,i,best,offered)) return false;
                }
                return true;
            }

            // Same-tint artwork can have an almost identical outline. A wash
            // still has to pass the contrast and shadow tests above. Require
            // independent evidence on the pixels that distinguish the glyphs;
            // this cannot promote a runner-up or pick between shared IDs.
            private bool DistinctGlyph(int mask,int winner,int rival,float best,HashSet<int> offered)
            {
                var a=models[winner];var b=models[rival];
                if(a.Ids.Length<2 || offered.Count>9 || best<.975f ||
                    best-similarities[rival]<.025f || scores[winner]<.82f ||
                    Math.Abs(a.Blue-b.Blue)>3 || Math.Abs(a.Green-b.Green)>3) return false;
                float edge=Correlation(edges,a.Edges);
                if(edge<.95f || edge-Correlation(edges,b.Edges)<.015f) return false;
                int count=0;
                double own=0,other=0;
                for(int j=0;j<Masks[mask].Length;j++)
                {
                    int p=Masks[mask][j];
                    if(p%24<4 || p%24>=20 || p/24<4 || p/24>=20 || (p%24>=14 && p/24>=14)) continue;
                    float x=a.Template[mask][j],y=b.Template[mask][j];
                    if(Math.Abs(x-y)<.018f) continue;
                    float v=observed[mask][j];
                    own+=(v-x)*(v-x);
                    other+=(v-y)*(v-y);
                    count++;
                }
                return count>=8 && own<other*.5;
            }

            // Some HUD glyphs use a flat fill instead of the card's gradient.
            // Confirm the hue across many bright pixels. A single average colour
            // (including that of a mixed or clipped icon) is not sufficient.
            private static int FlatHue(double b,double g)
            {
                if(b< -24 && g< -6 && g-b>9) return 1;
                if(b>9 && g>7 && Math.Abs(b-g)<8) return 2;
                if(g< -13 && b-g>15 && b> -7 && b<18) return 3;
                return 0;
            }

            private static int TemplateHue(Model m)
            {
                if(m.Blue< -20 && m.Green<0) return 1;
                if(m.Blue>9 && m.Green>6) return 2;
                if(m.Blue>=-12 && m.Blue<=14 && m.Green< -3) return 3;
                return 0;
            }

            private int FlatVariant(int hue,float best,HashSet<int> offered)
            {
                int match=-1;
                float peak=0,next=0;
                for(int i=0;i<models.Length;i++)
                {
                    float v=similarities[i];
                    if(TemplateHue(models[i])!=hue)
                    {
                        if(v>best-.04f && WasOffered(models[i],offered)) return -1;
                        continue;
                    }
                    if(v>peak) {next=peak;peak=v;match=i;}
                    else if(v>next) next=v;
                }
                if(match<0 || peak<.95f || best-peak>.023f || peak-next<.025f ||
                    !WasOffered(models[match],offered) || !Edges(full,edges) ||
                    Correlation(edges,models[match].Edges)<.91f) return -1;
                return match;
            }

            // In a narrow brightness tie, require the foreground edges to rank the
            // offered glyph first as well. A faint tier frame can otherwise dominate
            // the margin. The caller supplies one final offer plus previously known
            // slots. A second plausible offered shape, even in a known slot, vetoes.
            private int ResolveTie(HashSet<int> offered,float best,double blue,double green,
                double cx,double cy,double step)
            {
                if(offered==null || offered.Count>9 || best<.93f || step<1 ||
                    !Edges(full,edges)) return -1;
                int match=-1;
                for(int i=0;i<models.Length;i++)
                {
                    if(similarities[i]<best-.04f || !WasOffered(models[i],offered)) continue;
                    if(match>=0) return -1;
                    match=i;
                }
                // Do not turn a runner-up into the winner merely because it was
                // offered. Two near-identical gradients also require abstention.
                if(match<0 || similarities[match]!=best) return -1;
                var candidate=models[match];
                double db=blue-candidate.Blue,dg=green-candidate.Green;
                if(db*db+dg*dg>15*15) return -1;
                float edge=Correlation(edges,candidate.Edges);
                if(edge<.95f) return -1;
                for(int i=0;i<models.Length;i++)
                {
                    if(i==match || similarities[i]<best-.035f) continue;
                    float other=Correlation(edges,models[i].Edges);
                    if(other+.004f>=edge) return -1;
                }
                if(!Sample(gray,w,h,cx+step*candidate.DX,cy+step*candidate.DY,step*candidate.Span,sample) ||
                    Dot(sample,candidate.V)<.82f) return -1;
                return match;
            }

            // A flat HUD glyph may fit the gradient of a different tier.
            // Compare all shapes of the observed hue before consulting IDs.
            // The score at the original registration is never promoted.
            private int FlatEvidence(IntPtr pixels,int stride,int top,int skip,double cx,double cy,
                double step,int mask,int winner,float best,double blue,double green,HashSet<int> offered)
            {
                bool solo=FirstProof>0 && offered!=null && offered.Count==1 && offered.Contains(FirstProof);
                if(offered==null || (!solo && offered.Count<3) || offered.Count>9 || step<1.6 || best<.93f ||
                    WasOffered(models[winner],offered))return 0;
                int hue=FlatHue(blue,green);
                if(hue==0 || hue==TemplateHue(models[winner]) || !Edges(full,edges) ||
                    Correlation(edges,models[winner].Edges)<.90f)return 0;
                int index=-1;
                float high=0,next=0;
                for(int i=0;i<models.Length;i++)
                {
                    if(TemplateHue(models[i])!=hue)continue;
                    float fit=similarities[i];
                    if(fit>high){next=high;high=fit;index=i;}
                    else if(fit>next)next=fit;
                }
                if(index<0 || high<.89f || high-next<.03f || best-high>.04f ||
                    scores[index]<.86f)return 0;
                var target=models[index];
                float edge=Correlation(edges,target.Edges);
                double db=blue-target.Blue,dg=green-target.Green;
                if(target.Ids.Length<2 || edge<.88f || db*db+dg*dg>25)return 0;
                for(int i=0;i<models.Length;i++)
                {
                    if(i==index)continue;
                    if(similarities[i]>=high-.12f && WasOffered(models[i],offered))return 0;
                    if(TemplateHue(models[i])==hue && similarities[i]>=high-.08f &&
                        Correlation(edges,models[i].Edges)+.006f>=edge)return 0;
                }
                int key=0;
                foreach(int id in target.Ids)
                {
                    if(!offered.Contains(id))continue;
                    if(key!=0)return 0;
                    key=id;
                }
                if(key==0)return 0;

                // Require a large, bright, nearly uniform fill *inside* the
                // matching contour. Dark cooldowns and coloured rims do not vote.
                int bright=0,both=0,stable=0,quadrants=0;
                double residual=0;
                var cells=Masks[mask];
                for(int k=0;k<cells.Length;k++)
                {
                    if(observed[mask][k]<.045f)continue;
                    int p=cells[k],x=(int)Math.Round(cx+(p%24-11.5)*step);
                    int y=(int)Math.Round(cy+(p/24-11.5)*step);
                    int color=Marshal.ReadInt32(pixels,(top+y*skip)*stride+x*skip*4);
                    int b=color&255,g=(color>>8)&255,r=(color>>16)&255,sum=r+g+b;
                    if(sum<330)continue;
                    bright++;
                    if(target.Template[mask][k]<.045f)continue;
                    both++;
                    if(sum<525)continue;
                    double u=300.0*(b-r)/sum-target.Blue,v=300.0*(g-r)/sum-target.Green;
                    double err=u*u+v*v;
                    if(err>25)continue;
                    residual+=err;
                    stable++;
                    quadrants|=1<<((p%24>=12?1:0)+(p/24>=12?2:0));
                }
                if(solo && (key!=FirstProof || stable<48 || both!=bright || stable<bright*.90 ||
                    residual>stable*6.25 || !FirstBoundary(cx,cy,step)))return 0;
                return stable>=32 && both>=bright*.94 && stable>=bright*.85 &&
                    residual<=stable*9 && quadrants==15 ? key : 0;
            }

            private void Confirm(double cx,double cy,double step,IntPtr pixels,int stride,
                int top,int skip,HashSet<int> offered,List<Hit> hits,bool rim,bool local=false,int isolated=-1,
                bool joined=false,int lower=-1)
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
                bool edgeMatch=(mask!=0 || local) && best>=.93f && best-second>=.012f &&
                    Edges(full,edges) && Correlation(edges,model.Edges)>=.82f;
                if(scores[winner]<.78f && !edgeMatch) return;
                // Estimate colour from the matched foreground, not border/counter pixels.
                // Luminance alone cannot separate many recoloured tier variants.
                double blue=0,green=0,total=0;
                int brightCount=0,warm=0,cool=0,violet=0,vivid=0;
                for(int i=0;i<cells.Length;i++)
                {
                    if(obs[i]<.045f || model.Template[mask][i]<.045f) continue;
                    int p=cells[i];
                    int ix=(int)Math.Round(cx+(p%24-11.5)*step);
                    int iy=(int)Math.Round(cy+(p/24-11.5)*step);
                    int color=Marshal.ReadInt32(pixels,(top+iy*skip)*stride+ix*skip*4);
                    int b=color&255,g=(color>>8)&255,r=(color>>16)&255;
                    int sum=b+g+r;
                    if(sum>=330)
                    {
                        brightCount++;
                        if(sum>=600)vivid++;
                        int band=FlatHue(300.0*(b-r)/sum,300.0*(g-r)/sum);
                        if(band==1) warm++;
                        if(band==2) cool++;
                        if(band==3) violet++;
                    }
                    double weight=obs[i]*obs[i];
                    blue+=(b-r)*weight;green+=(g-r)*weight;total+=(r+g+b)*weight;
                }
                if(total<=0) return;
                double db=300*blue/total-model.Blue, dg=300*green/total-model.Green;
                bool known=Math.Abs(db)<=32 && Math.Abs(dg)<=32;
                // Small, resampled graphics can resemble a neighbouring tier more
                // than their original. A competing tint can veto, never reassign.
                double error=Math.Sqrt(db*db+dg*dg);
                if(joined)
                {
                    if(best<.975f || best-second<.03f || scores[winner]<.91f || error>8 ||
                        model.Ids.Length!=1 || !WasOffered(model,offered) || brightCount<32 ||
                        vivid<brightCount*.66 || !Edges(full,edges) || Correlation(edges,model.Edges)<.96f)return;
                    for(int i=0;i<models.Length;i++)
                        if(i!=winner && similarities[i]>=best-.10f && WasOffered(models[i],offered))return;
                }
                if(isolated>=0)
                {
                    // A fixed position only authorizes a second measurement.
                    // The full-library sweep and normal mask selection must
                    // agree. Require high contrast, tier colour and inner edges.
                    int hue=FlatHue(300*blue/total,300*green/total);
                    int votes=hue==1 ? warm : hue==2 ? cool : hue==3 ? violet : 0;
                    if(winner!=isolated || model.Ids.Length!=1 ||
                        best<.97f || best-second<.004f || scores[winner]<.90f ||
                        error>12 || hue==0 || hue!=TemplateHue(model) || votes<brightCount*.93 ||
                        vivid<32 || vivid<brightCount*.80 || !Edges(full,edges) ||
                        Correlation(edges,model.Edges)<.94f)return;
                    if(!WasOffered(model,offered))
                    {
                        // The missing corner can prove the grid without
                        // supplying an ID. Only the three independently seen
                        // and permitted slots are linked; no synthetic hit.
                        if(lower<0 || hits.Count!=3)return;
                        for(int i=0;i<hits.Count;i++)
                        {
                            Hit h0=hits[i];h0.GridVerified=true;
                            if(i==lower)h0.Assisted=true;
                            hits[i]=h0;
                        }
                        return;
                    }
                }
                if(known && error>12)
                    for(int i=0;i<models.Length;i++)
                    {
                        if(i==winner || similarities[i]<best-.065f) continue;
                        double b=300*blue/total-models[i].Blue, g=300*green/total-models[i].Green;
                        if(Math.Sqrt(b*b+g*g)+10<error) {known=false;break;}
                    }
                // A glyph may have several frame and colour variants. For a strong
                // glyph whose top luminance template conflicts with the foreground
                // colour, compare *all* colour-compatible shapes before consulting
                // the offer set. Never rescue a weak shape or a contested variant.
                bool variant=false;
                bool hueResolved=false;
                // Subpixel alignment may reverse the two closest luminance scores.
                // Use the same colour proof on either side of such a tie.
                if((!known || best-second<.012f) && offered!=null &&
                    best>=.96f && step>=1 && brightCount>=16)
                {
                    int hue=FlatHue(300*blue/total,300*green/total);
                    int votes=hue==1 ? warm : hue==2 ? cool : hue==3 ? violet : 0;
                    if(votes>=brightCount*.85 && (known ? hue==TemplateHue(model) : hue!=TemplateHue(model)))
                    {
                        int match=FlatVariant(hue,best,offered);
                        if(match>=0)
                        {
                            winner=match;model=models[match];
                            hueResolved=variant=known=true;
                        }
                    }
                }
                if(!known && best>=.96f && best-second>=.016f &&
                    SupportsContrast(pixels,stride,top,skip,cx,cy,step,mask,winner,best,
                        300*blue/total,300*green/total,offered))
                    variant=known=true;
                if(!known && offered!=null && best>=.96f && best-second>=.02f && error>=23 &&
                    !WasOffered(model,offered) && Edges(full,edges) &&
                    Correlation(edges,model.Edges)>=.87f)
                {
                    int match=-1;
                    float peak=0,rival=0;
                    for(int i=0;i<models.Length;i++)
                    {
                        double b=300*blue/total-models[i].Blue,g=300*green/total-models[i].Green;
                        if(b*b+g*g>14*14) continue;
                        float value=similarities[i];
                        if(value>peak) {rival=peak;peak=value;match=i;}
                        else if(value>rival) rival=value;
                    }
                    if(match>=0 && peak>=.90f && peak-rival>=.03f && best-peak<=.08f &&
                        Correlation(edges,models[match].Edges)>=.80f && WasOffered(models[match],offered))
                    {
                        model=models[match];
                        winner=match;
                        variant=known=true;
                    }
                }
                bool separated=hueResolved || best-second>=.012f;
                // Small luminance margins can arise from otherwise identical
                // bronze/silver/gold silhouettes. Only disregard rivals when every
                // close one contradicts the measured colour and the offer history.
                if(known && !separated && offered!=null && WasOffered(model,offered) &&
                    best>=.96f && best>second && error<=12 && Edges(full,edges) &&
                    Correlation(edges,model.Edges)>=.88f)
                {
                    separated=true;
                    for(int i=0;i<models.Length;i++)
                    {
                        if(i==winner || similarities[i]<best-.018f) continue;
                        double b=300*blue/total-models[i].Blue,g=300*green/total-models[i].Green;
                        if(b*b+g*g<26*26 || WasOffered(models[i],offered)) {separated=false;break;}
                    }
                    if(separated) variant=true;
                }
                if(known && !separated)
                {
                    int match=ResolveTie(offered,best,300*blue/total,300*green/total,cx,cy,step);
                    if(match>=0)
                    {
                        winner=match;model=models[match];
                        separated=variant=true;
                    }
                }
                int id=0, reject=!known ? 3 : !separated ? 2 : 4;
                known=known && separated;
                if(known && model.Ids.Length==1) id=model.Ids[0];
                // Offers may break an exact image tie only. No fallback to a different
                // prototype, even with one offered ID or a plausible runner up.
                if(known && model.Ids.Length>1 && best>=.93f && (scores[winner]>=.82f || edgeMatch || variant))
                {
                    reject=0;
                    foreach(int key in model.Ids)
                    {
                        if(offered==null || !offered.Contains(key)) continue;
                        if(id!=0) {id=0;reject=1;break;}
                        id=key;
                    }
                }
                if(local && (id==0 || !offered.Contains(id) || best<.93f || !edgeMatch)) return;
                if(isolated>=0 && (winner!=isolated || id==0 || !known))return;
                var hit=new Hit{X=(int)Math.Round(cx),Y=(int)Math.Round(cy),Size=(int)Math.Round(24*step),
                    Score=best,Id=id,Reject=reject,Prototype=winner,Assisted=model.Ids.Length>1 || variant || local,Local=local};
                if(isolated>=0 || joined)hit.Local=hit.Assisted=true;
                if(id==0 && reject==3 && !rim && !local)
                    hit.Deferred=FlatEvidence(pixels,stride,top,skip,cx,cy,step,mask,winner,best,
                        300*blue/total,300*green/total,offered);
                for(int i=0;i<hits.Count;i++)
                {
                    Hit other=hits[i];
                    if(Math.Max(Math.Abs(hit.X-other.X),Math.Abs(hit.Y-other.Y))>.43*Math.Max(hit.Size,other.Size)) continue;
                    if(other.Score>hit.Score) {var swap=other;other=hit;hit=swap;}
                    if(hit.Id!=other.Id && hit.Score-other.Score<.012f &&
                        !(hit.Prototype==other.Prototype && other.Id==0 && other.Reject==4))
                    {hit.Id=0;hit.Reject=2;hit.Deferred=0;}
                    if(hit.Deferred!=0 && other.Deferred!=hit.Deferred && hit.Score-other.Score<.012f)
                        hit.Deferred=0;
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

            private static bool WasOffered(Model model,HashSet<int> offered)
            {
                foreach(int key in model.Ids) if(offered.Contains(key)) return true;
                return false;
            }

            // Fit only the scale and centre from a neighbour. The missing icon has
            // to win its own full-library comparison as well as a gradient test.
            // No recursion: recovered icons never become anchors in the same frame.
            private void Neighbourhood(IntPtr pixels,int stride,int top,int skip,
                HashSet<int> offered,List<Hit> hits)
            {
                if(offered==null || offered.Count>64 || hits.Count==0 || hits.Count>8) return;
                var candidates=new List<Model>();
                foreach(var m in models)
                {
                    if(!WasOffered(m,offered)) continue;
                    int count=0;
                    foreach(int key in m.Ids) if(offered.Contains(key)) count++;
                    if(count==1) candidates.Add(m);
                }
                if(candidates.Count==0) return;
                int budget=8, anchors=hits.Count;
                var cells=Masks[1];
                var v=observed[1];
                for(int index=0;index<anchors;index++)
                {
                    Hit anchor=hits[index];
                    if(anchor.Id==0 || anchor.Score<.92f || anchor.Local) continue;
                    double size=anchor.Size;
                    for(int dir=0;dir<4;dir++)
                    {
                        int ux=dir==0?-1:dir==1?1:0,uy=dir==2?-1:dir==3?1:0;
                        double px=anchor.X+1.14*size*ux,py=anchor.Y+1.18*size*uy;
                        if(px<size*.46 || py<size*.46 || px>=w-size*.46 || py>=h-size*.46 ||
                            (px>=w-unit*.23 && py>=h-unit*.10)) continue;
                        bool taken=false;
                        foreach(var h0 in hits)
                            if(Math.Abs(h0.X-px)<size*.42 && Math.Abs(h0.Y-py)<size*.42)
                            {taken=true;break;}
                        if(taken) continue;
                        // Skip flat or empty neighbours before estimating pose.
                        int light=0;
                        for(int j=-3;j<=3;j++)
                        for(int i=-3;i<=3;i++)
                            if(gray[(int)(py+j*size*.09)*w+(int)(px+i*size*.09)]>75) light++;
                        if(light<3 || light>46) continue;
                        if(--budget<0) return;
                        double x=0,y=0,step=0;
                        float peak=.76f;
                        Model seed=null;
                        for(int delta=-3;delta<=3;delta++)
                        for(int cross=-1;cross<=1;cross++)
                        for(int ds=-1;ds<=1;ds++)
                        {
                            double tx=px+size*(ux*delta*.05+uy*cross*.04);
                            double ty=py+size*(uy*delta*.05+ux*cross*.04);
                            double d=size*(1+.055*ds)/24;
                            if(!ReadGrid(tx,ty,d)) continue;
                            for(int j=0;j<cells.Length;j++) v[j]=full[cells[j]];
                            if(!Normalize(v)) continue;
                            foreach(var candidate in candidates)
                            {
                                float fit=Correlation(v,candidate.Template[1]);
                                if(fit<=peak) continue;
                                peak=fit; seed=candidate;x=tx;y=ty;step=d;
                            }
                        }
                        if(seed==null) continue;
                        double bx=x,by=y,bs=step;
                        for(int i=-2;i<=2;i++)
                        for(int j=-2;j<=2;j++)
                        for(int k=-1;k<=1;k++)
                        {
                            double tx=bx+i*bs*.32, ty=by+j*bs*.32, d=bs*(1+.025*k);
                            float fit=Fit(tx,ty,d,seed);
                            if(fit>peak) {peak=fit;x=tx;y=ty;step=d;}
                        }
                        if(peak>=.92f) Confirm(x,y,step,pixels,stride,top,skip,offered,hits,true,true);
                    }
                }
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
                Neighbourhood(pixels,stride,top,skip,offered,hits);
                if(FirstProof>0 && hits.Count==1 && hits[0].Reject==3 && hits[0].Id==0 &&
                    hits[0].Deferred==FirstProof)
                {
                    var verified=hits[0];
                    verified.Id=FirstProof;
                    verified.Local=verified.Assisted=true;
                    hits[0]=verified;
                }
                ResolveFlat(hits,offered);
                if(offered!=null && offered.Count>=2 && offered.Count<=9)
                    FixedSlot(pixels,stride,top,skip,offered,hits);
                if(FirstProof==0 && offered!=null && offered.Count>=3 && offered.Count<=7 &&
                    hits.Count>=2 && hits.Count<=6)
                    VerifyRow(pixels,stride,top,skip,offered,hits);
            }

            // Recheck at most two ambiguous slots in a single observed row/grid.
            // A held icon registers the layout, but must never win a new slot.
            // Glyph and fill checks compete against the entire library before
            // consulting the trusted offer, including older and unoffered shapes.
            internal void VerifyRecent(IntPtr pixels,int stride,int top,int skip,HashSet<int> offered,
                int[] held,int[] recent,List<Hit> hits)
            {
                if(FirstProof!=0 || offered==null || held==null || held.Length<1 || held.Length>=6 ||
                    recent==null || recent.Length<1 || recent.Length>4 || hits.Count!=held.Length+1)return;
                var previous=new HashSet<int>(held);
                var current=new HashSet<int>(recent);
                if(previous.Count!=held.Length || current.Count!=recent.Length || previous.Overlaps(current) ||
                    !previous.IsSubsetOf(offered) || !current.IsSubsetOf(offered))return;
                var seen=new HashSet<int>();
                int missing=0;
                foreach(var tile in hits)
                {
                    if(!seen.Add(tile.Prototype) || tile.Local || tile.GridVerified)return;
                    if(tile.Id!=0)
                    {
                        if(!previous.Contains(tile.Id))return;
                    }
                    else if(++missing>2 || (tile.Reject!=2 && tile.Reject!=3))return;
                }
                if(missing==0 || missing==hits.Count)return;
                int found=-1;
                Hit proposal=default(Hit);
                for(int i=0;i<hits.Count;i++)
                {
                    var a=hits[i];
                    if(a.Id!=0)continue;
                    if(a.Size<32 || a.Size>unit*.062 || a.Score<.93f)return;
                    bool anchored=false;
                    foreach(var b in hits)
                    {
                        if(b.Id==0 || b.Score<.95f || Math.Abs(b.Size-a.Size)>a.Size*.10)continue;
                        int dx=Math.Abs(b.X-a.X),dy=Math.Abs(b.Y-a.Y);
                        int gap=Math.Max(dx,dy);
                        if(Math.Min(dx,dy)<=a.Size*.09 && gap>=a.Size*1.01 && gap<=a.Size*1.32)
                            anchored=true;
                    }
                    if(!anchored)return;
                    // A rejected old slot is not a rival for a new grant. It
                    // still blocks a different interpretation of its own icon.
                    if(Array.Exists(models[a.Prototype].Ids,previous.Contains))continue;
                    int winner=VerifyGlyph(pixels,stride,top,skip,a);
                    if(winner<0)winner=VerifyFill(pixels,stride,top,skip,a);
                    if(winner<0)return;
                    if(winner!=a.Prototype && (seen.Contains(winner) ||
                        WasOffered(models[a.Prototype],offered)))return;
                    if(Array.Exists(models[winner].Ids,previous.Contains))continue;
                    int id=0;
                    foreach(int key in models[winner].Ids)
                    {
                        if(!offered.Contains(key))continue;
                        if(id!=0 || !current.Contains(key))return;
                        id=key;
                    }
                    if(id==0 || found>=0)return;
                    a.Id=id;a.Prototype=winner;a.Assisted=a.Local=true;
                    found=i;proposal=a;
                }
                if(found>=0)hits[found]=proposal;
            }

            // Only a previously observed, unresolved tile can be revisited.
            // An adjacent verified tile constrains registration, never identity.
            private void VerifyRow(IntPtr pixels,int stride,int top,int skip,HashSet<int> offered,List<Hit> hits)
            {
                int budget=2,found=-1;
                int valid=0;
                foreach(var model in models)
                    foreach(int key in model.Ids)if(offered.Contains(key))valid++;
                if(valid!=offered.Count)return;
                for(int i=1;i<hits.Count;i++)
                    for(int j=0;j<i;j++)
                        if(hits[i].Id!=0 && hits[i].Id==hits[j].Id)return;
                Hit proposal=default(Hit);
                for(int i=0;i<hits.Count;i++)
                {
                    var a=hits[i];
                    if(a.Id!=0 || (a.Reject!=3 && a.Reject!=0) || a.Score<.93f ||
                        a.Size<32 || a.Size>unit*.062 || a.Local || a.GridVerified)continue;
                    if(a.Reject==0 && a.Score>=.97f)continue;
                    int count=0;
                    foreach(var b in hits)
                    {
                        if(b.Id==0 || !offered.Contains(b.Id) || b.Local || b.GridVerified || b.Score<.95f ||
                            b.Prototype==a.Prototype || Math.Abs(b.Size-a.Size)>a.Size*.10)continue;
                        int dx=Math.Abs(b.X-a.X),dy=Math.Abs(b.Y-a.Y);
                        int gap=Math.Max(dx,dy);
                        if(Math.Min(dx,dy)<=a.Size*.09 && gap>=a.Size*1.01 && gap<=a.Size*1.32)
                            count++;
                    }
                    if(count==0)continue;
                    if(--budget<0)return;
                    int winner=VerifyGlyph(pixels,stride,top,skip,a);
                    if(winner<0)winner=VerifyFill(pixels,stride,top,skip,a);
                    if(winner<0)continue;
                    if(winner!=a.Prototype && WasOffered(models[a.Prototype],offered))continue;
                    int id=0;
                    foreach(int key in models[winner].Ids)
                    {
                        if(!offered.Contains(key))continue;
                        if(id!=0){id=0;break;}
                        id=key;
                    }
                    if(id<=0)continue;
                    for(int j=0;j<hits.Count;j++)
                    {
                        if(i==j)continue;
                        if(hits[j].Id==id || hits[j].Prototype==winner ||
                            hits[j].Prototype==a.Prototype)return;
                    }
                    if(found>=0)return;
                    a.Id=id;a.Prototype=winner;a.Assisted=a.Local=true;
                    proposal=a;found=i;
                }
                if(found<0)return;
                // Do not change the winner of a tie between separate clusters.
                // All readable tiles must already be in this component.
                int connected=1<<found;
                for(int pass=0;pass<hits.Count;pass++)
                {
                    int before=connected;
                    for(int i=0;i<hits.Count;i++)
                    {
                        if((connected&(1<<i))==0)continue;
                        for(int j=0;j<hits.Count;j++)
                            if(Neighbors(hits[i],hits[j]))connected|=1<<j;
                    }
                    if(before==connected)break;
                }
                for(int j=0;j<hits.Count;j++)
                    if(hits[j].Id!=0 && (connected&(1<<j))==0)return;
                hits[found]=proposal;
            }

            // Re-register the interior independently of the rim, badge and
            // initial connected component. Every plausible prototype, including
            // those outside the offer, competes at its own best registration.
            private int VerifyGlyph(IntPtr pixels,int stride,int top,int skip,Hit hit)
            {
                var cells=Masks[1];var v=observed[1];
                double step=hit.Size/24.0;
                int winner=-1;
                double bx=0,by=0,bs=0;
                float high=0,next=0;
                var pool=new List<int>();
                if(!ReadGrid(hit.X,hit.Y,step))return -1;
                for(int j=0;j<v.Length;j++)v[j]=full[cells[j]];
                if(!Normalize(v))return -1;
                for(int i=0;i<models.Length;i++)
                    if(Correlation(v,models[i].Interior)>=.78f)pool.Add(i);
                if(pool.Count==0 || pool.Count>24)return -1;
                Array.Clear(similarities,0,similarities.Length);
                for(int z=-1;z<=1;z++)
                for(int dx=-1;dx<=1;dx++)
                for(int dy=-1;dy<=1;dy++)
                {
                    double s=step*(1+.035*z),x=hit.X+dx*.24*step,y=hit.Y+dy*.24*step;
                    if(!ReadGrid(x,y,s) || !Edges(full,edges))continue;
                    for(int j=0;j<v.Length;j++)v[j]=full[cells[j]];
                    if(!Normalize(v))continue;
                    foreach(int i in pool)
                    {
                        float fit=.55f*Correlation(v,models[i].Interior)+
                            .45f*Correlation(edges,models[i].Contour);
                        if(fit>similarities[i])similarities[i]=fit;
                        if(fit>high){high=fit;winner=i;bx=x;by=y;bs=s;}
                    }
                }
                if(winner<0 || high<.925f || !ReadGrid(bx,by,bs) || !Edges(full,edges))return -1;
                var target=models[winner];
                for(int j=0;j<v.Length;j++)v[j]=full[cells[j]];
                if(!Normalize(v) || Correlation(v,target.Interior)<.94f ||
                    Correlation(edges,target.Contour)<.90f)return -1;
                foreach(int i in pool)
                    if(i!=winner)next=Math.Max(next,similarities[i]);
                if(high-next<.006f)return -1;
                if(winner!=hit.Prototype && (high-next<.016f || high<.95f))return -1;

                // Differences across the same contour cancel an additive tint.
                // Require multiple directions and quadrants, with enough colour
                // contrast to reject a monochrome or recoloured look-alike.
                double sum=0,b=0,g=0;
                int total=0,agree=0,quadrants=0,horizontal=0;
                for(int j=0;j<Core.Length*2;j++)
                {
                    if(Math.Abs(target.Contour[j])<.038f || edges[j]*target.Contour[j]<=0)continue;
                    int p=Core[j/2],d=(j%2==0?1:24)*(edges[j]>0?1:-1);
                    int light=ColorAt(pixels,stride,top,skip,bx,by,bs,p+d);
                    int dark=ColorAt(pixels,stride,top,skip,bx,by,bs,p-d);
                    int cb=(light&255)-(dark&255),cg=((light>>8)&255)-((dark>>8)&255);
                    int cr=((light>>16)&255)-((dark>>16)&255);
                    int power=cb+cg+cr;
                    if(power<132)continue;
                    total++;
                    double db=300.0*(cb-cr)/power-target.Blue,dg=300.0*(cg-cr)/power-target.Green;
                    if(db*db+dg*dg>16*16)continue;
                    agree++;
                    if(j%2==0)horizontal++;
                    quadrants|=1<<((p%24>=12?1:0)+(p/24>=12?2:0));
                    b+=cb-cr;g+=cg-cr;sum+=power;
                }
                if(agree<24 || agree<total*.82 || horizontal<6 || agree-horizontal<6 ||
                    (quadrants&(quadrants-1))==0)return -1;
                double blue=300*b/sum,green=300*g/sum;
                double eb=blue-target.Blue,eg=green-target.Green;
                if(blue*blue+green*green<36 || eb*eb+eg*eg>64)return -1;
                foreach(int i in pool)
                {
                    if(i==winner || high-similarities[i]>=.026f)continue;
                    double db=blue-models[i].Blue,dg=green-models[i].Green;
                    if(db*db+dg*dg<18*18)return -1;
                }
                return winner;
            }

            // Some HUD skins replace the tier gradient with a solid foreground.
            // Compare the entire silhouette against cuts of the original artwork.
            // Neither the foreground tint nor the offered IDs pick the silhouette.
            private int VerifyFill(IntPtr pixels,int stride,int top,int skip,Hit hit)
            {
                var cells=Masks[1];var v=observed[1];
                double step=hit.Size/24.0;
                if(!ReadGrid(hit.X,hit.Y,step))return -1;
                int bright=0;
                double sum=0,power=0;
                foreach(int p in cells)
                {
                    if(full[p]<160)continue;
                    bright++;sum+=full[p];power+=full[p]*full[p];
                }
                if(bright<36 || bright>cells.Length*.65 || power-sum*sum/bright>bright*125)return -1;
                float cut=(float)(sum/bright*.60);
                for(int j=0;j<v.Length;j++)v[j]=full[cells[j]];
                if(!Normalize(v))return -1;
                var pool=new List<int>();
                for(int i=0;i<models.Length;i++)
                    if(Correlation(v,models[i].Interior)>=.76f)pool.Add(i);
                if(pool.Count==0 || pool.Count>24)return -1;
                var errors=new int[models.Length];
                foreach(int i in pool)errors[i]=cells.Length;
                int winner=-1,low=cells.Length;
                var histogram=new int[64];
                double bx=0,by=0,bs=0;
                for(int z=-1;z<=1;z++)
                for(int dx=-1;dx<=1;dx++)
                for(int dy=-1;dy<=1;dy++)
                {
                    double s=step*(1+.035*z),x=hit.X+dx*.27*step,y=hit.Y+dy*.27*step;
                    if(!ReadGrid(x,y,s))continue;
                    foreach(int i in pool)
                    {
                        Array.Clear(histogram,0,histogram.Length);
                        int error=0;
                        var levels=models[i].Levels;
                        foreach(int p in cells)
                        {
                            bool lit=full[p]>=cut;
                            if(!lit)error++;
                            histogram[levels[p]/4]+=lit?1:-1;
                        }
                        for(int k=0;k<=44;k++)
                        {
                            error+=histogram[k];
                            if(k<18 || error>=errors[i])continue;
                            errors[i]=error;
                            if(error<low){low=error;winner=i;bx=x;by=y;bs=s;}
                        }
                    }
                }
                if(winner<0 || low>6)return -1;
                foreach(int i in pool)if(i!=winner && errors[i]<low+4)return -1;
                var target=models[winner];
                if(target.Blue*target.Blue+target.Green*target.Green<64 ||
                    !ReadGrid(bx,by,bs) || !Edges(full,edges) || Correlation(edges,target.Contour)<.80f)return -1;
                for(int j=0;j<v.Length;j++)v[j]=full[cells[j]];
                if(!Normalize(v) || Correlation(v,target.Interior)<.87f)return -1;
                int total=0,agree=0;
                foreach(int p in cells)
                {
                    if(full[p]<cut)continue;
                    total++;
                    int c=ColorAt(pixels,stride,top,skip,bx,by,bs,p);
                    int b=c&255,g=(c>>8)&255,r=(c>>16)&255;
                    if(b+g+r<480)continue;
                    double db=300.0*(b-r)/(b+g+r)-target.Blue,dg=300.0*(g-r)/(b+g+r)-target.Green;
                    if(db*db+dg*dg<=36)agree++;
                }
                return agree>=36 && agree>=total*.92 ? winner : -1;
            }

            private static int ColorAt(IntPtr pixels,int stride,int top,int skip,
                double x,double y,double step,int p)
            {
                int ix=(int)Math.Round(x+(p%24-11.5)*step);
                int iy=(int)Math.Round(y+(p/24-11.5)*step);
                return Marshal.ReadInt32(pixels,(top+iy*skip)*stride+ix*skip*4);
            }

            private bool FirstBoundary(double cx,double cy,double step)
            {
                if(unit<960 || Math.Abs((double)w/unit-(8.0/9+.10))>.002 ||
                    Math.Abs(step*24-unit*.05)>unit*.0015)return false;
                int x=w-(int)Math.Round(unit*.626),y=(int)Math.Round(unit*.1445);
                if(Math.Abs(cx-x)>unit*.0015 || Math.Abs(cy-y)>unit*.0015)return false;
                int radius=(int)Math.Round(unit*.025),core=(int)Math.Round(radius*.74);
                int pad=(int)Math.Round(radius*.11);
                return Square(x,y,radius,core,pad);
            }

            private bool Square(int x,int y,int radius,int core,int pad)
            {
                if(x<=radius+pad || x+radius+pad>=w || y<=radius+pad || y+radius+pad>=h)return false;
                for(int side=0;side<4;side++)
                {
                    int lines=0;
                    for(int j=-core;j<=core;j++)
                    {
                        int hi=0,lo=255;
                        for(int i=radius-pad;i<=radius+pad;i++)
                        {
                            int ix=x+(side==0?i:side==1?-i:j);
                            int iy=y+(side==2?i:side==3?-i:j);
                            int value=gray[iy*w+ix];
                            hi=Math.Max(hi,value);lo=Math.Min(lo,value);
                        }
                        if(hi-lo>=15)lines++;
                    }
                    if(lines<1.5*core)return false;
                }
                return true;
            }

            // Only the first standard 16:9 slot, or the slot directly below a
            // verified row. All measurements are in downsampled viewport units.
            private void FixedSlot(IntPtr pixels,int stride,int top,int skip,HashSet<int> offered,List<Hit> hits)
            {
                if(unit<960 || Math.Abs((double)w/unit-(8.0/9+.10))>.002)return;
                if(hits.Count==0 && offered.Count>4)return;
                int relevant=0;
                foreach(var model in models)if(WasOffered(model,offered))relevant++;
                if(relevant!=offered.Count)return; // unknown or duplicate-image candidates
                int x=w-(int)Math.Round(unit*.626),y=(int)Math.Round(unit*.1445);
                int radius=(int)Math.Round(unit*.025),core=(int)Math.Round(radius*.74);
                int lower=-1,before=hits.Count;
                bool topSlot=true;
                if(hits.Count>0)
                {
                    int row=0;
                    foreach(var hit in hits)
                    {
                        if(hit.Id==0 || hit.Local || !offered.Contains(hit.Id) || hit.Score<.93f ||
                            Math.Abs(hit.Size-2*radius)>radius*.12 || Math.Abs(hit.Y-y)>radius*.12)continue;
                        if(Math.Abs(hit.X-x)<radius*.12)row|=1;
                        if(Math.Abs(hit.X-x-unit*.0565)<radius*.12)row|=2;
                    }
                    if(row==3)
                    {
                        topSlot=false;
                        y+=(int)Math.Round(unit*.0593);
                        foreach(var hit in hits)
                            if(Math.Abs(hit.X-x)<radius && Math.Abs(hit.Y-y)<radius)return;
                    }
                    else
                    {
                        if(row!=2 || (hits.Count!=2 && hits.Count!=3))return;
                        int layout=0;
                        for(int i=0;i<hits.Count;i++)
                        {
                            Hit h0=hits[i];
                            if(!offered.Contains(h0.Id) || h0.Local || h0.Score<.96f ||
                                Math.Abs(h0.Size-2*radius)>radius*.10)return;
                            for(int k=0;k<i;k++)
                                if(hits[k].Id==h0.Id || hits[k].Prototype==h0.Prototype)return;
                            if(Math.Abs(h0.Y-y)<radius*.10)
                            {
                                if(Math.Abs(h0.X-x-unit*.0565)<radius*.10)layout|=1;
                                if(Math.Abs(h0.X-x-unit*.113)<radius*.10)layout|=2;
                            }
                            else if(Math.Abs(h0.X-x)<radius*.10 &&
                                Math.Abs(h0.Y-y-unit*.0593)<radius*.10)lower=i;
                        }
                        if(layout!=3 || (hits.Count==3 && lower<0))return;
                    }
                }
                int pad=(int)Math.Round(radius*.11);
                if(!Square(x,y,radius,core,pad))return;
                int light=0,dark=0;
                for(int j=-core;j<=core;j++)
                for(int i=-core;i<=core;i++)
                {
                    int value=gray[(y+j)*w+x+i];
                    if(value>=145)light++;
                    if(value<65)dark++;
                }
                if(light<core*core*.30 || dark<core*core)return;
                // Disconnected strokes may individually pass the component
                // bounds while none can seed the full symbol. Re-fit their
                // union only inside this independently verified square.
                int extent=core+1,l=w,r=0,t=h,b=0,count=0;
                for(int j=y-extent;j<=y+extent;j++)
                for(int i=x-extent;i<=x+extent;i++)
                {
                    if(gray[j*w+i]<Light)continue;
                    l=Math.Min(l,i);r=Math.Max(r,i);t=Math.Min(t,j);b=Math.Max(b,j);count++;
                }
                if(lower<0 && count>0 && Math.Abs(l+r-2*x)<radius*.35 && Math.Abs(t+b-2*y)<radius*.35)
                    Propose(l,t,r,b,count,pixels,stride,top,skip,offered,hits,true);
                if(!topSlot || hits.Count!=before || offered.Count<3)return;
                var cells=Masks[1];var v=observed[1];
                var peaks=new float[models.Length];
                int winner=-1;
                float high=0;
                double cx=0,cy=0,step=0;
                for(int dx=-1;dx<=1;dx++)
                for(int dy=-1;dy<=1;dy++)
                for(int ds=-1;ds<=1;ds++)
                {
                    double d=unit*.05/24*(1+ds*.044);
                    if(!ReadGrid(x+dx,y+dy,d))continue;
                    for(int k=0;k<cells.Length;k++)v[k]=full[cells[k]];
                    if(!Normalize(v))continue;
                    for(int i=0;i<models.Length;i++)
                    {
                        float fit=Correlation(v,models[i].Template[1]);
                        if(fit>peaks[i])peaks[i]=fit;
                        if(fit<=high)continue;
                        high=fit;winner=i;cx=x+dx;cy=y+dy;step=d;
                    }
                }
                if(winner<0 || high<.97f || models[winner].Ids.Length!=1 ||
                    (lower<0 && !WasOffered(models[winner],offered)))return;
                int hue=TemplateHue(models[winner]);
                for(int i=0;i<models.Length;i++)
                {
                    if(i==winner)continue;
                    if(peaks[i]>=high-.004f || (peaks[i]>=high-.10f && WasOffered(models[i],offered)) ||
                        (peaks[i]>=high-.025f && hue==TemplateHue(models[i])))return;
                }
                Confirm(cx,cy,step,pixels,stride,top,skip,offered,hits,true,false,winner,false,lower);
            }

            // A tentative variant cannot seed neighbour searches. Require two
            // other strong, independently registered slots in one regular row.
            private static void ResolveFlat(List<Hit> hits,HashSet<int> offered)
            {
                if(offered==null || hits.Count<3 || hits.Count>8)return;
                int pending=hits.FindIndex(h=>h.Deferred!=0);
                if(pending<0 || hits.FindLastIndex(h=>h.Deferred!=0)!=pending)return;
                var a=hits[pending];
                if(a.Id!=0 || a.Reject!=3 || hits.Exists(t=>t.Id==a.Deferred))return;
                var anchors=hits.FindAll(t=>t.Id!=0 && offered.Contains(t.Id) && !t.Local &&
                    t.Score>=.96f && Math.Abs(t.Y-a.Y)<=a.Size*.08 && Math.Abs(t.Size-a.Size)<=a.Size*.10);
                for(int i=0;i<anchors.Count;i++)
                for(int j=i+1;j<anchors.Count;j++)
                {
                    Hit b=anchors[i],c=anchors[j];
                    if(b.Id==c.Id || b.Prototype==c.Prototype)continue;
                    int first=Math.Min(a.X,Math.Min(b.X,c.X)),last=Math.Max(a.X,Math.Max(b.X,c.X));
                    int middle=a.X+b.X+c.X-first-last;
                    if(last-first<a.Size*2.02 || last-first>a.Size*2.56 ||
                        Math.Abs(first+last-2*middle)>a.Size*.10)continue;
                    a.Id=a.Deferred;
                    a.Assisted=true;
                    hits[pending]=a;
                    return;
                }
            }
        }

        private static bool Neighbors(Hit a,Hit b)
        {
            if(a.GridVerified && b.GridVerified)return true;
            int s=Math.Max(a.Size,b.Size);
            if(Math.Min(a.Size,b.Size)<.72*s) return false;
            int dx=Math.Abs(a.X-b.X),dy=Math.Abs(a.Y-b.Y);
            return Math.Min(dx,dy)<=.32*s && Math.Max(dx,dy)>=.70*s && Math.Max(dx,dy)<=2.55*s;
        }

        private static int[] Group(List<Hit> hits,int[] diagnostic,out int ambiguous)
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
                    if(h.Id==0 || !ids.Add(h.Id))
                    {
                        diagnostic[h.Id==0?h.Reject:5]++;
                        ambiguous++;
                        continue;
                    }
                    good.Add(h);
                }
                if(good.Count==0) continue;
                if(good.Count>6 || (good.Count==1 && good[0].Score<.92f))
                {
                    ambiguous+=good.Count;
                    diagnostic[good.Count==1 ? 4 : 5]+=good.Count;
                    continue;
                }
                if(best==null || good.Count>best.Count)
                {
                    if(best!=null) {ambiguous+=best.Count;diagnostic[5]+=best.Count;}
                    best=good;
                    tied=false;
                }
                else
                {
                    ambiguous+=good.Count;
                    diagnostic[5]+=good.Count;
                    if(good.Count==best.Count) tied=true;
                }
            }
            if(best==null) return Empty;
            if(tied) {ambiguous+=best.Count;diagnostic[5]+=best.Count;return Empty;}
            foreach(var slot in best)
            {
                if(slot.Assisted) diagnostic[6]++;
                if(slot.Local) diagnostic[7]++;
            }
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
            int[] ignored;
            return Detect(bgra,width,height,stride,offered,out rawHits,out ambiguous,out ignored);
        }

        // [0..5] shared without offer, shared with conflicting offers, close visual
        // match, hue conflict, weak shape, layout/duplicate. Sum equals ambiguous.
        // [6..7] accepted with offer assistance / local recovery (may overlap).
        internal static int[] Detect(IntPtr bgra,int width,int height,int stride,int[] offered,
            out int rawHits,out int ambiguous,out int[] diagnostics)
        {
            return Detect(bgra,width,height,stride,offered,out rawHits,out ambiguous,out diagnostics,0);
        }

        internal static int[] Detect(IntPtr bgra,int width,int height,int stride,int[] offered,
            out int rawHits,out int ambiguous,out int[] diagnostics,int firstProof)
        {
            return Detect(bgra,width,height,stride,offered,out rawHits,out ambiguous,out diagnostics,
                firstProof,null,null);
        }

        internal static int[] Detect(IntPtr bgra,int width,int height,int stride,int[] offered,
            out int rawHits,out int ambiguous,out int[] diagnostics,int firstProof,int[] held,int[] recent)
        {
            diagnostics=new int[8];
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
                if(firstProof>0 && offered!=null && offered.Length==1 && offered[0]==firstProof)
                    region.FirstProof=firstProof;
                var hits=new List<Hit>(8);
                region.Scan(bgra,stride,top,skip,history,hits);
                if(firstProof==0 && recent!=null && recent.Length!=0)
                    region.VerifyRecent(bgra,stride,top,skip,history,held,recent,hits);
                rawHits=hits.Count;
                return Group(hits,diagnostics,out ambiguous);
            }
            catch(Exception) {rawHits=ambiguous=0;Array.Clear(diagnostics,0,8);return Empty;}
        }
    }
}
