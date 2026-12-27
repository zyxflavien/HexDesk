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
        internal bool CheckBought;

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
        internal ShopCandidate[] Choices;
        internal bool Compact,CheckBought;
        internal int RowHeight { get { return Compact ? 35 : 49; } }
        internal int ListY { get { return MoreCards.Length>0 ? 82 : 62; } }
        internal int SlotsY { get { return ListY+(Choices.Length==0 ? 51 : 24+Choices.Length*RowHeight)+24; } }

        // Snapshot the planner's order. No options or later purchases are
        // promoted into the comparison when evidence is missing.
        private static ShopCandidate[] Snapshot(GearPlan p,GearStep[] steps)
        {
            var result=new List<ShopCandidate>();
            var first=steps.FirstOrDefault(x=>!x.Bought);
            if(p.NextChoices==null || steps.Count(x=>x.Bought)==6) return result.ToArray();
            var seen=new HashSet<int>(steps.Where(x=>x.Bought).Select(x=>x.Id));
            foreach(var c in p.NextChoices.Take(3))
            {
                if(c==null || c.Id<=0 || string.IsNullOrWhiteSpace(c.Name) || !seen.Add(c.Id))
                {
                    if(result.Count==0) break;
                    continue;
                }
                if(result.Count==0 && ((first!=null && first.Id!=c.Id) ||
                    (!string.IsNullOrWhiteSpace(p.Next) && p.Next!=c.Name))) break;
                bool observed=c.Count>0 && c.Win>=0 && c.Win<=1;
                result.Add(new ShopCandidate{Id=c.Id,Name=c.Name,Reason=(c.Reason??"").Trim(),
                    Count=observed?c.Count:0,Win=observed?c.Win:0,
                    Pick=observed && c.Pick>=0 && c.Pick<=1 ? c.Pick : -1});
            }
            return result.ToArray();
        }

        internal static string Rate(double value)
        {
            if(!(value>=0 && value<=1)) return "—";
            if(value>0 && value<.001) return "<0.1%";
            return (100*value).ToString("0.0",CultureInfo.InvariantCulture)+"%";
        }

        internal static string WinText(ShopCandidate c) { return c.Count>0 ? Rate(c.Win) : "—"; }
        internal static string SampleText(ShopCandidate c)
        {
            return c.Count==0 ? "暂无样本" : (c.Count<1000 ? "小样本  " : "")+
                c.Count.ToString("N0",CultureInfo.InvariantCulture)+" 场  ·  选取 "+Rate(c.Pick);
        }

        internal static Strip Create(Size size,uint dpi,Hero hero,int[] held,ShopFeed feed)
        {
            var p=feed.Plan;
            if(p==null) return null;
            var steps=(p.Steps ?? new GearStep[0]).Where(s=>s!=null && s.Id>0 &&
                !string.IsNullOrWhiteSpace(s.Name)).Take(6).Select(s=>new GearStep {
                    Id=s.Id,Name=s.Name,Locked=s.Locked,Bought=s.Bought }).ToArray();
            var choices=Snapshot(p,steps);
            if(choices.Length==0 && steps.Length==0 && string.IsNullOrWhiteSpace(p.Next) &&
                string.IsNullOrWhiteSpace(p.Warning) && string.IsNullOrWhiteSpace(p.Summary)) return null;
            var lockItem=steps.FirstOrDefault(s=>s.Bought && s.Locked);
            bool destiny=held.Contains(3081);
            // Use the canonical name and only the explicitly confirmed ID.
            var names=held.OrderByDescending(c=>c==3081).Select(ShopFeed.Name).ToArray();
            var view=new ShopHud {
                Data=feed.Data, Title=hero.Name, CheckBought=feed.CheckBought, Slots=steps, Bought=steps.Count(s=>s.Bought),Choices=choices,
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
            if(view.Bought==6) view.Next="六格已购齐";
            else if(choices.Length>0) view.Next=choices[0].Name;
            else if(view.Next.Length==0) view.Next="暂无下一件";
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
            // Leave the central shop and the lower purchase strip free.
            float scale=Math.Min(3f,Math.Max(dpi/96f,size.Height/1050f));
            scale=Math.Min(scale,size.Width*.238f/Width);
            view.Compact=scale<.8f || size.Height<650;
            view.Height=view.SlotsY+105+(view.Warning.Length>0?(view.WrapWarning?48:29):0)+
                24+(chosen.Count>0?chosen.Count*42:21)+9;
            scale=Math.Min(scale,size.Height*.665f/view.Height);
            if(scale<.65f) return null;
            int width=(int)Math.Floor(Width*scale),height=(int)Math.Floor(view.Height*scale);
            int pad=Math.Max(5,(int)(14*scale));
            return new Strip { Shop=view, Scale=scale, Area=new Rectangle(size.Width-pad-width,pad,width,height),
                // Include every visible value and icon ID in the existing repaint comparison.
                Lines=new[]{view.Title,view.Cards,view.MoreCards,view.Next,view.Warning,view.CheckBought?"check":""}
                    .Concat(choices.Length==0 ? new[]{view.Reason} : Array.Empty<string>())
                    .Concat(choices.SelectMany(c=>new[]{c.Id.ToString(CultureInfo.InvariantCulture),
                        c.Name,WinText(c),SampleText(c),c.Reason}))
                    .Concat(steps.Select(s=>s.Name)).Concat(view.Pairs).Concat(view.Details).ToArray() };
        }
    }

    internal static partial class OverlayLayout
    {
        private static void Slot(Graphics g,ShopHud hud,int index)
        {
            int x=13+165*(index%2), y=hud.SlotsY+35*(index/2);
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
            FitShop(g,item.Name,label+18,y,room,33,13.5f,bought && !locked ? Silver : Paper,next || locked);
        }

        private static float ShopWidth(Graphics g,string value,float px,bool bold)
        {
            using(var font=new Font("Microsoft YaHei UI",px,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
                return g.MeasureString(value,font).Width;
        }

        private static void FitShop(Graphics g,string value,float x,float y,float width,float height,
            float px,Color ink,bool bold=false,StringAlignment align=StringAlignment.Near)
        {
            if(string.IsNullOrEmpty(value) || width<2) return;
            float want=ShopWidth(g,value,px,bold);
            if(want>width-2) px*=Math.Max(.1f,(width-2)/want);
            Caption(g,value,x,y,width,height,px,ink,bold,align);
        }

        private static void CompareRow(Graphics g,ShopHud v,int index)
        {
            var c=v.Choices[index];
            bool lead=index==0;
            int h=v.RowHeight,y=v.ListY+24+index*h;
            Color accent=lead ? Jade : Silver;
            using(var bg=new LinearGradientBrush(new Point(11,0),new Point(339,0),
                lead?Color.FromArgb(17,77,76):Color.FromArgb(23,44,61),
                lead?Color.FromArgb(14,54,62):Color.FromArgb(16,33,49)))
                g.FillRectangle(bg,11,y,328,h-2);
            if(lead) Edge(g,Jade,3,new PointF(12,y),new PointF(12,y+h-2));
            Caption(g,(index+1).ToString(CultureInfo.InvariantCulture),14,y,22,h-2,
                lead?17:14,accent,true,StringAlignment.Center);
            int side=v.Compact?26:35;
            var icon=new Rectangle(37,y+(h-2-side)/2,side,side);
            if(v.Data!=null) v.Data.DrawIcon(g,c.Id,icon);
            else Caption(g,c.Name.Substring(0,1),icon.X,icon.Y,side,side,15,Silver,true,StringAlignment.Center);
            using(var rim=new Pen(Hue(accent,lead?210:90))) g.DrawRectangle(rim,icon);
            int left=icon.Right+7;
            int mainHeight=v.Compact?h-2:26;
            int tag=v.Compact && c.Count>0 && c.Count<1000 ? 44 : 0;
            FitShop(g,c.Name,left,y,255-left-tag,mainHeight,lead?17.5f:16,Paper,true);
            if(tag>0) FitShop(g,"小样本",255-tag,y,tag,mainHeight,12,Amber,true);
            FitShop(g,ShopHud.WinText(c),255,y,77,mainHeight,lead?20:18,
                c.Count==0 ? Silver : lead ? Jade : Paper,true,StringAlignment.Far);
            if(v.Compact) return;
            string metrics=ShopHud.SampleText(c);
            string reason=c.Reason;
            float needed=ShopWidth(g,reason,10.5f,false)+3;
            if(c.Count>=10000 && needed+ShopWidth(g,metrics,12,false)>332-left-9)
                metrics=(c.Count/10000d).ToString("0.#",CultureInfo.InvariantCulture)+" 万场  ·  选取 "+ShopHud.Rate(c.Pick);
            float right=Math.Min(198,ShopWidth(g,metrics,12,false)+3);
            if(needed+right>332-left-5) right=Math.Min(right,Math.Max(right*.92f,332-left-5-needed));
            FitShop(g,metrics,332-right,y+25,right,20,12,c.Count>0 && c.Count<1000?Amber:Silver,
                false,StringAlignment.Far);
            float room=332-right-left-5;
            // Optional explanations must not displace a name, rate or sample.
            if(needed>room && reason.Contains("·")) reason=reason.Substring(reason.LastIndexOf('·')+1).Trim();
            if(reason.Length>0 && ShopWidth(g,reason,10,false)<=room)
                FitShop(g,reason,left,y+25,room,20,12.5f,lead?Jade:Silver);
        }

        private static void Description(Graphics g,string value,int x,int y,int width,Color ink,bool bold,bool wrap)
        {
            if(!wrap) { FitShop(g,value,x,y,width,24,13,ink,bold); return; }
            int cut=value.LastIndexOf(" · ",StringComparison.Ordinal);
            if(cut<6 || cut>24) cut=Math.Min(23,(value.Length+1)/2);
            string tail=value.Substring(cut).TrimStart(' ','·');
            if(tail.Length>26) tail=tail.Substring(0,14)+"…  详见助手";
            FitShop(g,value.Substring(0,cut),x,y+1,width,21,13,ink,bold);
            FitShop(g,tail,x,y+21,width,21,13,ink,bold);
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
            Caption(g,v.Choices.Length>0?"下一件推荐":"出装路线",12,4,112,32,18,Paper,true);
            FitShop(g,v.Title,126,5,111,32,15,Jade,true);
            Caption(g,"已购  "+v.Bought+" / 6",237,5,98,32,13.5f,Silver,false,StringAlignment.Far);
            Caption(g,"已选",12,35,43,23,13,Silver);
            FitShop(g,v.Cards,54,35,284,23,14,Paper,true);
            if(v.MoreCards.Length>0) FitShop(g,v.MoreCards,54,55,284,23,14,Paper,true);
            int y=v.ListY;
            if(v.Choices.Length!=0)
            {
                Caption(g,"推荐顺序",13,y,107,22,12.5f,Silver);
                Edge(g,Hue(Silver,85),1,new PointF(80,y+11),new PointF(222,y+11));
                Caption(g,"英雄单件胜率",224,y,110,22,13,Jade,true,StringAlignment.Far);
                for(int i=0;i<v.Choices.Length;i++) CompareRow(g,v,i);
            }
            else
            {
                using(var bg=new SolidBrush(Color.FromArgb(15,54,62)))g.FillRectangle(bg,11,y,328,50);
                FitShop(g,v.Next,18,y+1,314,26,17,Jade,true);
                string hint=v.Bought==6?"可在助手中核对已购记录":v.Reason;
                if(hint.Length>25) hint="更多出装依据见助手";
                FitShop(g,hint,18,y+26,314,22,12.5f,Paper);
            }
            Caption(g,"六格路线",12,v.SlotsY-24,110,23,14,Jade,true);
            Edge(g,Hue(Silver,85),1,new PointF(88,v.SlotsY-12),new PointF(v.CheckBought?166:335,v.SlotsY-12));
            if(v.CheckBought) Caption(g,"关店后自动核对已购",170,v.SlotsY-24,165,23,13.5f,Silver,false,StringAlignment.Far);
            for(int i=0;i<6;i++) Slot(g,v,i);
            y=v.SlotsY+105;
            if(v.Warning.Length>0)
            {
                using(var bg=new SolidBrush(Color.FromArgb(58,45,33)))g.FillRectangle(bg,12,y,326,v.WrapWarning?44:25);
                Description(g,v.Warning,17,y,315,Amber,true,v.WrapWarning);
                y+=v.WrapWarning?48:29;
            }
            Caption(g,"海克斯组合",12,y,110,23,14.5f,Jade,true);
            Edge(g,Hue(Silver,85),1,new PointF(104,y+12),new PointF(335,y+12));
            y+=24;
            if(v.Pairs.Length==0)Caption(g,"暂无可展示组合",12,y,321,21,13,Silver);
            for(int i=0;i<v.Pairs.Length;i++,y+=42)
            {
                Color tag=v.Labels[i]=="已成型"?Jade:v.Labels[i]=="可补"?Amber:Silver;
                using(var chip=new SolidBrush(Hue(tag,29)))g.FillRectangle(chip,13,y+2,54,20);
                Caption(g,v.Labels[i],13,y+1,54,22,12.5f,tag,true,StringAlignment.Center);
                FitShop(g,v.Pairs[i],72,y,264,22,14,Paper,true);
                FitShop(g,v.Details[i],72,y+21,265,20,12.5f,v.Labels[i]=="跨英雄" ? Amber : Silver);
            }
            g.Restore(state);
        }
    }
}
