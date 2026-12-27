using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace HexDesk
{
    // One foreground BGRA callback. No capture, session state or round inference.
    internal static class LevelBadge
    {
        private const int Columns=12, Rows=16;
        private static readonly Lazy<Glyph[]> Alphabet=new Lazy<Glyph[]>(Build,true);
        private static readonly double[] Cos=new double[32], Sin=new double[32];

        static LevelBadge()
        {
            for(int i=0;i<32;i++)
            {
                double angle=i*Math.PI/16;
                Cos[i]=Math.Cos(angle);
                Sin[i]=Math.Sin(angle);
            }
        }

        private struct Box
        {
            internal int Left,Right,Top,Bottom;
            internal int W { get {return Right-Left+1;} }
            internal int H { get {return Bottom-Top+1;} }
            internal double X { get {return (Left+Right)*.5;} }
            internal double Y { get {return (Top+Bottom)*.5;} }
            internal void Add(int x,int y)
            {
                if(x<Left)Left=x;
                if(x>Right)Right=x;
                if(y<Top)Top=y;
                if(y>Bottom)Bottom=y;
            }
        }

        private sealed class Glyph
        {
            internal int Number;
            internal double Aspect;
            internal float[] Data;
        }

        // Use only locally rendered numerals. No external OCR model or game font.
        private static Glyph[] Build()
        {
            var entries=new List<Glyph>();
            const int bw=72,bh=80;
            using(var bmp=new Bitmap(bw,bh,PixelFormat.Format32bppArgb))
            using(var g=Graphics.FromImage(bmp))
            using(var format=new StringFormat(StringFormatFlags.NoClip |
                StringFormatFlags.FitBlackBox | StringFormatFlags.LineLimit))
            {
                var plane=new byte[bw*bh];
                var line=new byte[bw*4];
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                foreach(string face in new[]{"Arial","Segoe UI","Tahoma","Cambria","Microsoft YaHei","Verdana"})
                foreach(FontStyle style in new[]{FontStyle.Regular,FontStyle.Bold})
                foreach(int size in new[]{14,22,50})
                using(var font=new Font(face,size,style,GraphicsUnit.Pixel))
                for(int digit=0;digit<10;digit++)
                {
                    g.Clear(Color.Black);
                    g.DrawString(((char)('0'+digit)).ToString(),font,Brushes.White,2,1,format);
                    var box=new Box{Left=bw,Top=bh};
                    var bits=bmp.LockBits(new Rectangle(0,0,bw,bh),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                    try
                    {
                        for(int y=0;y<bh;y++)
                        {
                            Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),line,0,line.Length);
                            for(int x=0;x<bw;x++)
                            {
                                byte v=line[4*x+1];
                                plane[y*bw+x]=v;
                                if(v>=128) box.Add(x,y);
                            }
                        }
                    }
                    finally{bmp.UnlockBits(bits);}
                    if(box.H<9 || box.W<3) continue;
                    entries.Add(new Glyph{Number=digit,Aspect=(double)box.W/box.H,
                        Data=Describe(plane,bw,box)});
                }
            }
            return entries.ToArray();
        }

        // Integrate glyph coverage into cells. This also handles strokes
        // narrower than a cell on low resolution or non-integral HUD scales.
        private static float[] Describe(byte[] gray,int pitch,Box box)
        {
            var cells=new float[Columns*Rows];
            for(int j=0;j<box.H;j++)
            for(int i=0;i<box.W;i++)
            {
                int value=gray[(box.Top+j)*pitch+box.Left+i];
                float weight=Math.Min(1,Math.Max(0,(value-64)/136f));
                if(weight==0) continue;
                int a=i*Columns,b=j*Rows;
                for(int v=b/box.H;v*box.H<b+Rows;v++)
                for(int u=a/box.W;u*box.W<a+Columns;u++)
                {
                    int dx=Math.Min((u+1)*box.W,a+Columns)-Math.Max(u*box.W,a);
                    int dy=Math.Min((v+1)*box.H,b+Rows)-Math.Max(v*box.H,b);
                    cells[v*Columns+u]+=weight*(dx*dy);
                }
            }
            double mean=0,power=0;
            foreach(float f in cells)mean+=f;
            mean/=cells.Length;
            for(int k=0;k<cells.Length;k++)
            {
                cells[k]-=(float)mean;
                power+=cells[k]*cells[k];
            }
            if(power<1)return null;
            float norm=(float)(1/Math.Sqrt(power));
            for(int k=0;k<cells.Length;k++)cells[k]*=norm;
            return cells;
        }

        private static int Classify(byte[] gray,int pitch,Box box)
        {
            var input=Describe(gray,pitch,box);
            if(input==null)return -1;
            var scores=new double[10];
            double shape=(double)box.W/box.H;
            foreach(Glyph g in Alphabet.Value)
            {
                double delta=Math.Abs(g.Aspect-shape);
                if(delta>.26 || g.Data==null) continue;
                float sum=0;
                for(int k=0;k<input.Length;k++) sum+=input[k]*g.Data[k];
                scores[g.Number]=Math.Max(scores[g.Number],sum-.45*delta);
            }
            double first=0,second=0;
            int id=-1;
            for(int digit=0;digit<10;digit++)
            {
                double s=scores[digit];
                if(s>first){second=first;first=s;id=digit;}
                else second=Math.Max(second,s);
            }
            // Thin stems and partially lost strokes are ambiguous after HUD
            // downscaling. In particular a '4' can collapse into a '1'.
            bool tiny=box.H<12;
            if(first<(tiny ? .79 : .72) || first-second<(tiny ? .11 : .08))return -1;
            if(id==1)
            {
                if(shape>.72)return -1;
                for(int y=box.Top+box.H/2;y<=box.Bottom-box.H/5;y++)
                {
                    int ink=0;
                    for(int x=box.Left;x<=box.Right;x++)if(gray[y*pitch+x]>=126)ink++;
                    if(ink>=box.W*.90 && box.W>=4)return -1;
                }
            }
            return id;
        }

        private sealed class Band
        {
            private readonly int w,h,origin;
            private readonly double scale;
            private readonly byte[] gray,kind;
            private const byte Ink=1,Rim=2,Visited=4;
            internal Band(int height)
            {
                scale=height/720.0;
                origin=(int)Math.Round(352*scale);
                w=origin-(int)Math.Round(76*scale);
                h=(int)Math.Round(112*scale);
                gray=new byte[w*h];kind=new byte[w*h];
            }

            internal void Read(IntPtr pixels,int width,int height,int stride)
            {
                int first=(height-h)*stride+(width/2-origin)*4;
                var row=new byte[4*w];
                for(int y=0;y<h;y++)
                {
                    Marshal.Copy(IntPtr.Add(pixels,first+y*stride),row,0,row.Length);
                    for(int x=0;x<w;x++)
                    {
                        int k=4*x,i=y*w+x,b=row[k],g=row[k+1],r=row[k+2];
                        int l=(3*r+6*g+b)/10;
                        gray[i]=(byte)l;
                        if(l>=126 && b>=68 && Math.Abs(g-r)<57 && Math.Abs(r-b)<100)
                            kind[i]|=Ink;
                        if(r>=74 && g>=52 && r>=g-6 && r-b>=28 && g-b>=12)
                            kind[i]|=Rim;
                    }
                }
            }

            private List<Box> Components()
            {
                var boxes=new List<Box>();
                // Bound the flood frontier, including very bright scenes.
                const int mask=8191;
                var pending=new int[mask+1];
                for(int i=0;i<kind.Length;i++)
                {
                    if((kind[i]&(Ink|Visited))!=Ink)continue;
                    int start=0,end=1;
                    pending[0]=i;kind[i]|=Visited;
                    var box=new Box{Left=w,Top=h};
                    int peak=0;
                    while(start<end)
                    {
                        int p=pending[start++ & mask],x=p%w,y=p/w;
                        box.Add(x,y);
                        peak=Math.Max(peak,gray[p]);
                        for(int v=Math.Max(0,y-1);v<=Math.Min(h-1,y+1);v++)
                        for(int u=Math.Max(0,x-1);u<=Math.Min(w-1,x+1);u++)
                        {
                            int q=v*w+u;
                            if((kind[q]&(Ink|Visited))!=Ink)continue;
                            if(end-start>mask)return null;
                            pending[end++ & mask]=q;kind[q]|=Visited;
                        }
                    }
                    if(box.H<Math.Max(9,5*scale) || box.H>18*scale || box.W<.19*box.H ||
                       box.W>.99*box.H || peak<163 || end<box.W*box.H*.16 || end>box.W*box.H*.90 ||
                       h-box.Y<10*scale || h-box.Y>61*scale || origin-box.X<94*scale ||
                       origin-box.X>314*scale)continue;
                    boxes.Add(box);
                    if(boxes.Count>48)return null;
                }
                return boxes;
            }

            private int Sample(double x,double y,double radius,int i)
            {
                int u=(int)Math.Round(x+Cos[i]*radius),v=(int)Math.Round(y+Sin[i]*radius);
                return u<0 || u>=w || v<0 || v>=h ? -1 : v*w+u;
            }

            // A square HUD slot can have just as many bright pixels at its
            // inradius. Its diagonal edges are significantly farther away.
            private bool Round(double x,double y,double r)
            {
                double axes=0,diagonals=0;
                int na=0,nd=0;
                for(int i=0;i<32;i+=4)
                {
                    for(double t=.73;t<=1.56;t+=.035)
                    {
                        int p=Sample(x,y,t*r,i);
                        if(p<0)break;
                        if((kind[p]&Rim)==0)continue;
                        if(i%8==0){axes+=t;na++;}
                        else{diagonals+=t;nd++;}
                        break;
                    }
                }
                return na>=3 && nd>=3 && Math.Abs(diagonals/nd-axes/na)<.16;
            }

            // Require a continuous annulus, dark interior and centered text.
            private double Radius(double x,double y,double height,double width)
            {
                int best=0;
                double radius=0;
                double lo=Math.Max(Math.Max(.80*height,width*.57),6*scale);
                double hi=Math.Min(1.63*height,20*scale);
                for(double r=lo;r<=hi;r+=Math.Max(.5,scale*.33))
                {
                    if(x-r<1 || x+r>w-2 || y-r<1 || y+r>h-2)continue;
                    int rim=0,dark=0,quadrants=0;
                    for(int i=0;i<32;i++)
                    {
                        int a=Sample(x,y,r,i),b=Sample(x,y,r*.78,i);
                        if(gray[b]<87)dark++;
                        if((kind[a]&Rim)!=0 && gray[a]>gray[b]+22)
                        {rim++;quadrants|=1<<(i/8);}
                    }
                    if(rim<19 || dark<24 || quadrants!=15)continue;
                    if(rim+dark>best){best=rim+dark;radius=r;}
                }
                return radius>0 && Round(x,y,radius)?radius:0;
            }

            // A second larger arc must surround the neighbouring portrait.
            // Never compare its artwork: skins, brightness and hero are arbitrary.
            private bool HasPortrait(double x,double y,double r)
            {
                for(double size=2.1;size<=4.21;size+=.18)
                for(double offset=-1;offset<=1;offset+=.125)
                {
                    double R=r*size;
                    if(R<15*scale || R>50*scale)continue;
                    double cx=x+R*offset,cy=y-R*Math.Sqrt(1-offset*offset);
                    if(cx-R<0 || cx+R>=w || cy-R<0 || cy+R>=h) continue;
                    int good=0,gold=0,edges=0;
                    for(int i=0;i<32;i++)
                    {
                        bool edge=false,warm=false;
                        for(int j=-1;j<=1;j++)
                        {
                            int a=Sample(cx,cy,R*(1+j*.085),i);
                            int b=Sample(cx,cy,R*(.87+j*.085),i);
                            if(a<0 || b<0)continue;
                            if((kind[a]&Rim)!=0)warm=true;
                            if(Math.Abs(gray[a]-gray[b])>34)edge=true;
                        }
                        if(warm)gold++;
                        if(edge)edges++;
                        if(edge || warm)good++;
                    }
                    if(gold>=12 && edges>=14 && good>=21)return true;
                }
                return false;
            }

            private int candidates;
            private int ReadGroup(Box a,Box b,bool two)
            {
                double height=two?(a.H+b.H)*.5:a.H;
                double x=(a.Left+b.Right)*.5,y=(a.Y+b.Y)*.5;
                int width=b.Right-a.Left+1;
                double r=Radius(x,y,height,width);
                // Glyph bearings shift the ink box from the text advance
                // centre. Refit the ring within the rasterisation error.
                if(r==0)
                {
                    for(int i=0;i<=8 && r==0;i++)
                    {
                        if(i==4)continue;
                        double dx=x+((i%3)-1)*height*.10,dy=y+((i/3)-1)*height*.10;
                        r=Radius(dx,dy,height,width);
                        if(r!=0){x=dx;y=dy;}
                    }
                }
                if(r==0 || (origin-x)/r<10 || (origin-x)/r>33 || (h-y)/r>5) return 0;
                int outside=0;
                for(int j=(int)(y-.8*r);j<=y+.8*r;j++)
                for(int i=(int)(x-.8*r);i<=x+.8*r;i++)
                {
                    if((i-x)*(i-x)+(j-y)*(j-y)>.62*r*r) continue;
                    if(i>=a.Left && i<=b.Right && j>=Math.Min(a.Top,b.Top) && j<=Math.Max(a.Bottom,b.Bottom))continue;
                    if(gray[j*w+i]>108 && ++outside>height*.4)return 0;
                }
                if(!HasPortrait(x,y,r))return 0;
                candidates++;
                int left=Classify(gray,w,a);
                if((two && left!=1) || left<1)return 0;
                int right=two?Classify(gray,w,b):0;
                if(right<0 || right>8)return 0;
                return two?10+right:left;
            }

            internal int Detect()
            {
                var boxes=Components();
                if(boxes==null)return 0;
                int result=0;
                foreach(var a in boxes)
                {
                    int n=ReadGroup(a,a,false);
                    if(n!=0){if(result!=0)return 0;result=n;}
                    foreach(var b in boxes)
                    {
                        if(b.Left<=a.Right || b.Left-a.Right>a.H*.6+1 || Math.Abs(a.Y-b.Y)>a.H*.16+1 ||
                           Math.Abs(a.H-b.H)>a.H*.2+1 || a.W>.72*a.H)continue;
                        n=ReadGroup(a,b,true);
                        if(n!=0){if(result!=0)return 0;result=n;}
                    }
                }
                return candidates==1?result:0;
            }
        }

        internal static int Match(IntPtr pixels,int width,int height,int stride)
        {
            if(pixels.ToInt64()<65536 || width>10000 || height<720 || height>5000 ||
                width<height*1.3 || width>height*3.7 || stride<4*width || (long)height*stride>int.MaxValue)
                return 0;
            try
            {
                var band=new Band(height);
                band.Read(pixels,width,height,stride);
                return band.Detect();
            }
            catch(Exception){return 0;}
        }
    }
}
