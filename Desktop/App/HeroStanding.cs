using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace HexDesk
{
    // One hero and one active book. Never infer a tier or a position from win rate.
    internal static class HeroStanding
    {
        internal const string Guide="ARAMKit 英雄榜  ·  评级   胜率   #排名";
        internal static bool Has(Hero h) => h!=null && h.Count>0 && h.Win>=0 && h.Win<=1 &&
            h.Rank>0 && h.Tier!=null && h.Tier.Length==1 && "SABCD".IndexOf(h.Tier[0])>=0;
        private static string Rank(Hero h) => "#"+h.Rank.ToString(CultureInfo.InvariantCulture);
        internal static string Label(Hero h,string rate) =>
            Has(h)?h.Tier+"  "+rate+"  "+Rank(h):rate;
        private static Color Hue(string tier)
        {
            switch(tier)
            {
                case "S":return Color.FromArgb(255,208,126);
                case "A":return Color.FromArgb(121,222,247);
                case "B":return Color.FromArgb(188,183,255);
                default:return Color.FromArgb(185,199,211);
            }
        }

        // Fit all three runs as a unit. The narrow portrait lane can stack
        // the secondary line without spilling into the adjacent slot.
        internal static void Draw(Graphics g,Hero hero,string rate,RectangleF box,float px,Color main,Color muted,
            bool stacked=false,bool dim=false,bool left=false)
        {
            if(box.Width<1 || box.Height<1 || px<=0)return;
            bool ranked=Has(hero);
            stacked=ranked && stacked;
            string grade=ranked?hero.Tier:"",rank=ranked?Rank(hero):"";
            var state=g.Save();
            try
            {
                g.SetClip(box,CombineMode.Intersect);
                using(var fmt=(StringFormat)StringFormat.GenericTypographic.Clone())
                using(var bold=new Font("Microsoft YaHei UI",px,FontStyle.Bold,GraphicsUnit.Pixel))
                using(var badge=new Font("Microsoft YaHei UI",px*.87f,FontStyle.Bold,GraphicsUnit.Pixel))
                using(var fine=new Font("Microsoft YaHei UI",px*.80f,FontStyle.Regular,GraphicsUnit.Pixel))
                using(var fg=new SolidBrush(main))
                using(var hint=new SolidBrush(muted))
                using(var color=new SolidBrush(dim?muted:Hue(grade)))
                {
                    fmt.FormatFlags|=StringFormatFlags.NoWrap|StringFormatFlags.NoClip;
                    fmt.LineAlignment=StringAlignment.Center;
                    float a=ranked?g.MeasureString(grade,badge,999,fmt).Width:0;
                    float b=g.MeasureString(rate,bold,999,fmt).Width;
                    float c=ranked?g.MeasureString(rank,fine,999,fmt).Width:0;
                    float gap=ranked?px*.27f:0;
                    float width=stacked?Math.Max(b,a+gap+c):a+b+c+2*gap;
                    float height=stacked?px*2.15f:px*1.14f;
                    float scale=Math.Min(1,Math.Min(box.Width/(width+1),box.Height/height));
                    float x=box.X+(left?0:(box.Width-width*scale)/2);
                    g.TranslateTransform(x,box.Y+box.Height/2);
                    g.ScaleTransform(scale,scale);
                    float baseX=stacked?(width-a-gap-c)/2:0;
                    float y=stacked?px*.54f:0;
                    if(ranked)
                    {
                        g.DrawString(grade,badge,color,baseX,y,fmt);
                        g.DrawString(rank,fine,hint,stacked?baseX+a+gap:a+2*gap+b,y,fmt);
                    }
                    g.DrawString(rate,bold,fg,stacked?(width-b)/2:a+gap,stacked?-px*.46f:0,fmt);
                }
            }
            finally {g.Restore(state);}
        }
    }
}
