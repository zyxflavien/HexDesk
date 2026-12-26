using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace HexDesk
{
    // Plans are built on the UI thread, not from OCR offers. Bind on first
    // presentation. Never allow a changed selection to revive the old plan.
    internal sealed class ShopFeed
    {
        internal readonly ArsenalData Data;
        internal readonly GearPlan Plan;
        internal readonly ComboRow[] Rows;
        private int hero;
        private HashSet<int> selected;
        private bool stale;

        internal ShopFeed(ArsenalData data, GearPlan plan, ComboRow[] rows)
        {
            Data=data;
            Plan=plan;
            Rows=rows ?? new ComboRow[0];
        }

        internal bool Bind(int id, int[] held)
        {
            if (stale) return false;
            if (selected==null)
            {
                hero=id;
                selected=new HashSet<int>(held);
                // A planner result can arrive just after the user edits the
                // selection. Validate the canonical card list, never an alias.
                if(Plan!=null && !string.IsNullOrWhiteSpace(Plan.Cards))
                {
                    var names=Plan.Cards.Split('、');
                    if(names.All(n=>Book.Augments.Any(a=>a.Name==n)) &&
                        !new HashSet<string>(names).SetEquals(held.Select(Name)))
                    {
                        stale=true;
                        return false;
                    }
                }
            }
            stale=id<=0 || id!=hero || held.Length>Book.MaxOwned || !selected.SetEquals(held) ||
                held.Any(c=>!Book.Augments.Any(a=>a.Id==c));
            return !stale;
        }

        internal static string Name(int id)
        {
            var card=Book.Augments.FirstOrDefault(a=>a.Id==id);
            return card==null ? "" : card.Name;
        }

        internal static bool OtherHero(ComboRow row)
        {
            return (row.Detail ?? "").Contains("其他英雄参考") || (row.Note ?? "").Contains("非当前英雄");
        }

        internal IEnumerable<ComboRow> Valid(int[] held)
        {
            foreach(var r in Rows)
            {
                if(r==null || r.A==r.B || r.Count<0 || (r.Count>0 && !(r.Win>=0 && r.Win<=1))) continue;
                if(OtherHero(r) && (r.Count!=0 || !(r.Detail??"").StartsWith("其他英雄参考",StringComparison.Ordinal))) continue;
                if(r.Count==0 && ((r.Detail??"").Contains("%") || (!OtherHero(r) && !(r.Detail??"").Contains("流派")))) continue;
                bool a=held.Contains(r.A), b=held.Contains(r.B);
                if(r.Complete!=(a && b) || (held.Length>0 && !a && !b) ||
                    (held.Length==Book.MaxOwned && !r.Complete) || (held.Length==0 && r.Count==0)) continue;
                if(Name(r.A).Length==0 || Name(r.B).Length==0) continue;
                yield return r;
            }
        }

        internal string Partner(int id,int[] held)
        {
            if(held.Length==0) return "";
            var row=Valid(held).FirstOrDefault(r=>!r.Complete && !OtherHero(r) && (r.A==id || r.B==id));
            if(row==null) return "";
            return "可配  "+Name(row.A==id ? row.B : row.A)+
                (row.Count==0 ? " · 流派" : row.Count<300 ? " · 极少" : row.Count<1000 ? " · 小样本" : "");
        }
    }

    internal sealed class ShopHud
    {
        internal const int Width=350;
        internal ArsenalData Data;
        internal string Title, Cards, MoreCards="", Next, Reason, Alternative, Warning;
        internal string[] Labels, Pairs, Details;
        internal GearStep[] Slots;
        internal int Bought, Height;
        internal bool WrapReason,WrapAlternative,WrapWarning;

        internal static Strip Create(Size size,uint dpi,Hero hero,int[] held,ShopFeed feed)
        {
            var p=feed.Plan;
            if(p==null) return null;
            var steps=(p.Steps ?? new GearStep[0]).Where(s=>s!=null && s.Id>0 &&
                !string.IsNullOrWhiteSpace(s.Name)).Take(6).Select(s=>new GearStep {
                    Id=s.Id,Name=s.Name,Locked=s.Locked,Bought=s.Bought }).ToArray();
            if(steps.Length==0 && string.IsNullOrWhiteSpace(p.Next) &&
                string.IsNullOrWhiteSpace(p.Warning) && string.IsNullOrWhiteSpace(p.Summary)) return null;
            var lockItem=steps.FirstOrDefault(s=>s.Bought && s.Locked);
            bool destiny=held.Contains(3081);
            // Use the canonical name and only the explicitly confirmed ID.
            var names=held.OrderByDescending(c=>c==3081).Select(ShopFeed.Name).ToArray();
            var view=new ShopHud {
                Data=feed.Data, Title=hero.Name, Slots=steps, Bought=steps.Count(s=>s.Bought),
                Cards=held.Length==0 ? "未记卡 · 仅基础路线，回助手补记" : string.Join("  /  ",names),
                Next=p.Next ?? "", Reason=p.Reason ?? "", Alternative=p.Alternative ?? "",
                Warning=destiny ? lockItem==null ? "命运之武器 · 首件传说装备无法出售" :
                    "首件已锁定 · "+lockItem.Name+" 无法出售" : p.Warning ?? ""
            };
            if(names.Length>=5)
            {
                view.Cards=string.Join("、",names.Take(3));
                view.MoreCards=string.Join("、",names.Skip(3));
            }
            else if(view.Cards.Length>23 && names.Length>2)
            {
                view.Cards=string.Join("  /  ",names.Take(2));
                view.MoreCards=string.Join("  /  ",names.Skip(2));
            }
            if(view.Next.Length==0)
            {
                var open=steps.FirstOrDefault(s=>!s.Bought);
                view.Next=open!=null ? open.Name : steps.Length==6 ? "六格已购齐" : "暂无下一件";
            }
            if(destiny && !string.IsNullOrWhiteSpace(p.Warning))
            {
                if(p.Warning.Contains("缺少可用有序首件")) view.Warning+=" · 缺少首件依据";
                else if(p.Warning.Contains("无命运之武器配装样本")) view.Warning+=" · 无专属样本，按英雄路线推导";
                else if(p.Warning.Contains("请核对后撤销误记")) view.Warning+=" · 请核对已购记录";
            }
            if(view.Reason.Length==0) view.Reason=p.Summary ?? "";
            if(view.Alternative.Length==0 && p.Options!=null && steps.Any(s=>!s.Bought))
                view.Alternative=string.Join("  /  ",p.Options.Where(o=>o!=null && !o.Bought &&
                    !string.IsNullOrWhiteSpace(o.Name) && o.Name!=view.Next).Select(o=>o.Name).Distinct().Take(2));
            var rows=feed.Valid(held).GroupBy(r=>Tuple.Create(Math.Min(r.A,r.B),Math.Max(r.A,r.B)))
                .Select(g=>g.First()).ToList();
            var chosen=new List<ComboRow>();
            foreach(bool complete in new[]{true,false})
            {
                var row=rows.FirstOrDefault(r=>r.Complete==complete);
                if(row!=null) chosen.Add(row);
            }
            chosen.AddRange(rows.Except(chosen).Take(2-chosen.Count));
            view.Labels=chosen.Select(r=>ShopFeed.OtherHero(r)?"跨英雄":r.Complete?"已成型":held.Length>0?"可补":"热门").ToArray();
            view.Pairs=chosen.Select(r=>{
                bool flip=!r.Complete && held.Contains(r.B);
                return ShopFeed.Name(flip?r.B:r.A)+"  +  "+ShopFeed.Name(flip?r.A:r.B);
            }).ToArray();
            view.Details=chosen.Select((r,i)=>{
                string text=r.Detail ?? "";
                string prefix=view.Labels[i]+" · ";
                if(text.StartsWith(prefix,StringComparison.Ordinal)) text=text.Substring(prefix.Length);
                if(text.Length>0) return text;
                return "双卡 "+r.Win.ToString("P2",CultureInfo.InvariantCulture).Replace(" ","")+
                    " · "+r.Count.ToString("N0",CultureInfo.InvariantCulture)+" 场"+
                    (r.Count<300 ? " · 样本极少" : r.Count<1000 ? " · 小样本" : "");
            }).ToArray();
            view.WrapReason=view.Reason.Length>22;
            view.WrapAlternative=view.Alternative.Length>20;
            view.WrapWarning=view.Warning.Length>22;
            view.Height=295+(view.Warning.Length>0?29:0)+(chosen.Count>0 ? chosen.Count*44 : 25)+
                (view.MoreCards.Length>0?20:0)+(view.WrapReason?19:0)+(view.WrapAlternative?19:0)+(view.WrapWarning?19:0);
            // Leave the central shop and the lower purchase strip free.
            float scale=Math.Min(3f,Math.Max(dpi/96f,size.Height/1050f));
            scale=Math.Min(scale,Math.Min(size.Width*.238f/Width,size.Height*.665f/view.Height));
            if(scale<.65f) return null;
            int width=(int)Math.Floor(Width*scale),height=(int)Math.Floor(view.Height*scale);
            int pad=Math.Max(5,(int)(14*scale));
            return new Strip { Shop=view, Scale=scale, Area=new Rectangle(size.Width-pad-width,pad,width,height),
                Lines=new[]{view.Title,view.Cards,view.MoreCards,view.Next,view.Reason,view.Alternative,view.Warning}
                    .Concat(steps.Select(s=>s.Name)).Concat(view.Pairs).Concat(view.Details).ToArray() };
        }
    }

    internal static partial class OverlayLayout
    {
        private static void Slot(Graphics g,ShopHud hud,int index)
        {
            int x=13+165*(index%2), y=134+37*(index/2);
            var item=index<hud.Slots.Length ? hud.Slots[index] : null;
            bool next=item!=null && !item.Bought && item.Name==hud.Next;
            bool locked=item!=null && item.Bought && item.Locked;
            bool bought=item!=null && item.Bought;
            Color color=locked ? Amber : next || bought ? Jade : Silver;
            using(var bg=new SolidBrush(next?Color.FromArgb(15,61,64):Color.FromArgb(21,37,53)))
                g.FillRectangle(bg,x,y,159,33);
            if(next || bought) Edge(g,color,2,new PointF(x,y),new PointF(x,y+33));
            if(item==null)
            {
                Caption(g,"—",x,y,159,33,13,Silver,false,StringAlignment.Center);
                return;
            }
            int label=x+6;
            if(hud.Data!=null)
            {
                var icon=new Rectangle(x+4,y+3,27,27);
                hud.Data.DrawIcon(g,item.Id,icon);
                using(var pen=new Pen(Hue(color,135),1))g.DrawRectangle(pen,icon);
                label+=29;
            }
            string marker=locked ? "锁" : bought ? "购" : (index+1).ToString(CultureInfo.InvariantCulture);
            Caption(g,marker,label,y,18,33,12.5f,color,true,StringAlignment.Center);
            float room=x+157-label-18;
            Caption(g,item.Name,label+18,y,room,33,Math.Min(13.5f,(room-9f)/item.Name.Length),
                bought && !locked ? Silver : Paper,next || locked);
        }

        private static void Description(Graphics g,string value,int x,int y,int width,Color ink,bool bold,bool wrap)
        {
            if(!wrap) { Caption(g,value,x,y,width,24,13,ink,bold); return; }
            using(var font=new Font("Microsoft YaHei UI",13,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(ink))
            using(var format=new StringFormat(StringFormatFlags.LineLimit) {
                Trimming=StringTrimming.EllipsisCharacter, LineAlignment=StringAlignment.Center })
                g.DrawString(value,font,brush,new RectangleF(x,y,width,43),format);
        }

        private static void DrawShop(Graphics g,Strip strip)
        {
            var v=strip.Shop;
            var state=g.Save();
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TranslateTransform(strip.Area.Left,strip.Area.Top);
            g.ScaleTransform((strip.Area.Width-1f)/ShopHud.Width,(strip.Area.Height-1f)/v.Height);
            using(var shape=Cut(ShopHud.Width,v.Height,10,14))
            using(var fill=new LinearGradientBrush(new Point(0,0),new Point(0,v.Height),
                Color.FromArgb(18,39,55),Color.FromArgb(9,18,31)))
            using(var rim=new Pen(Color.FromArgb(77,119,135),1.25f))
            {
                g.FillPath(fill,shape);
                g.DrawPath(rim,shape);
                g.SetClip(shape,CombineMode.Intersect);
            }
            Edge(g,Jade,2.4f,new PointF(0,24),new PointF(0,10),new PointF(10,0),new PointF(108,0));
            Caption(g,"出装路线",12,5,85,32,18,Paper,true);
            Caption(g,v.Title,101,6,137,32,15,Jade,true);
            Caption(g,"已购  "+v.Bought+" / 6",237,6,98,32,13.5f,Silver,false,StringAlignment.Far);
            Caption(g,"已选",12,36,43,24,13,Silver);
            Caption(g,v.Cards,54,36,284,24,v.Cards.Length>19?12.3f:14,Paper,true);
            if(v.MoreCards.Length>0)
            {
                Caption(g,v.MoreCards,54,56,284,24,v.MoreCards.Length>19?12.3f:14,Paper,true);
                g.TranslateTransform(0,20);
            }
            int band=v.WrapReason?80:61;
            using(var wash=new LinearGradientBrush(new Point(10,0),new Point(342,0),
                Color.FromArgb(20,70,72),Color.FromArgb(15,41,53)))
                g.FillRectangle(wash,11,66,328,band);
            Edge(g,Jade,2.5f,new PointF(12,66),new PointF(12,66+band));
            Caption(g,"下一件",19,68,58,32,14,Jade,true);
            Caption(g,v.Next,79,67,255,34,v.Next.Length>12?16:21,Paper,true);
            Description(g,v.Reason,19,100,312,Color.FromArgb(193,218,226),false,v.WrapReason);
            if(v.WrapReason)g.TranslateTransform(0,19);
            for(int i=0;i<6;i++) Slot(g,v,i);
            Caption(g,"备选",12,244,42,v.WrapAlternative?43:23,13,Silver);
            Description(g,v.Alternative.Length==0?"暂无备选":v.Alternative,54,244,283,Paper,false,v.WrapAlternative);
            int y=v.WrapAlternative?289:270;
            if(v.Warning.Length>0)
            {
                using(var bg=new SolidBrush(Color.FromArgb(58,45,33)))g.FillRectangle(bg,12,y,326,v.WrapWarning?44:25);
                Description(g,v.Warning,17,y,315,Amber,true,v.WrapWarning);
                y+=v.WrapWarning?48:29;
            }
            Caption(g,"海克斯组合",12,y,110,23,14.5f,Jade,true);
            Edge(g,Hue(Silver,85),1,new PointF(104,y+12),new PointF(335,y+12));
            y+=23;
            if(v.Pairs.Length==0)Caption(g,"暂无可展示组合",12,y,321,19,13,Silver);
            for(int i=0;i<v.Pairs.Length;i++,y+=44)
            {
                Color tag=v.Labels[i]=="已成型"?Jade:v.Labels[i]=="可补"?Amber:Silver;
                using(var chip=new SolidBrush(Hue(tag,29)))g.FillRectangle(chip,13,y+3,54,20);
                Caption(g,v.Labels[i],13,y+2,54,22,12.5f,tag,true,StringAlignment.Center);
                Caption(g,v.Pairs[i],72,y,264,24,v.Pairs[i].Length>19?12:14,Paper,true);
                Caption(g,v.Details[i],72,y+21,265,19,12.5f,v.Labels[i]=="跨英雄" ? Amber : Silver);
            }
            g.Restore(state);
        }
    }
}
