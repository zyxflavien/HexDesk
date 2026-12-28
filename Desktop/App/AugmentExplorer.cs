using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    // A read-only reverse lookup. Never receive or mutate the current match.
    internal sealed class AugmentExplorer : UserControl
    {
        internal event Action<int> HeroRequested;
        internal int SelectedRound => round;
        // The default WinForms button renderer wraps short numeric labels
        // at fractional scales. Keep round and sample choices on a single line.
        private sealed class Segment : Button
        {
            private bool hover;
            internal Segment(string caption,Action run)
            {
                Text=caption; Cursor=Cursors.Hand; FlatStyle=FlatStyle.Flat;
                UseVisualStyleBackColor=false; FlatAppearance.BorderSize=0;
                MouseEnter+=(s,e)=> { hover=true; Invalidate(); };
                MouseLeave+=(s,e)=> { hover=false; Invalidate(); };
                Click+=(s,e)=>run();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                Fill(e.Graphics,hover && BackColor!=Selected?Hot:BackColor,ClientRectangle);
                TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,ForeColor,TextFormatFlags.NoPadding|
                    TextFormatFlags.NoPrefix|TextFormatFlags.HorizontalCenter|TextFormatFlags.SingleLine|
                    TextFormatFlags.VerticalCenter);
                if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,ClientRectangle);
            }
        }
        private sealed class Observation
        {
            internal Hero Hero;
            internal Stat Card;
            internal decimal Points;
        }
        private sealed class Link
        {
            internal string Name;
            internal int Count;
            internal double Win, Pick;
        }
        private readonly Canvas sidebar, searchBox, table, detail;
        private readonly TextBox search;
        private readonly Label cue;
        private readonly Button clear, open;
        private readonly Button[] rounds=new Button[5], minimums=new Button[3], headers=new Button[5];
        private readonly Rows choices, results, partners;
        private readonly ToolTip help=new ToolTip { AutoPopDelay=10000 };
        private static readonly int[] Limits={0,1000,10000};
        private static readonly string[] Columns={"英雄","胜率","基准","差值","样本"};
        private static readonly string[] Rarities={"","白银","黄金","棱彩"};
        private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        private readonly Dictionary<int,List<Observation>>[] index=new Dictionary<int,List<Observation>>[5];
        private readonly Dictionary<int,Aug> names=new Dictionary<int,Aug>();
        private readonly List<Aug> cards=new List<Aug>();
        private readonly List<Aug> visibleCards=new List<Aug>();
        private readonly List<Observation> rows=new List<Observation>();
        private readonly List<Link> pairs=new List<Link>();
        private readonly Stat[] split=new Stat[5];
        private List<Aug> source;
        private Aug active;
        private Observation selected;
        private int round, threshold=1, order=4;
        private bool descending=true, arranging;
        private int leftWidth, middleWidth, detailWidth, listTop, band, line, pairTop;
        private readonly int[] edges=new int[6];

        internal AugmentExplorer()
        {
            AutoScaleMode=AutoScaleMode.None;
            BackColor=Night;
            DoubleBuffered=true;
            sidebar=Add(this,new Canvas());
            sidebar.Paint+=(s,e)=> {
                Write(e.Graphics,"海克斯",Box(14,3,leftWidth-70,42),Ink.Text,17,true);
                Write(e.Graphics,visibleCards.Count.ToString(Inv),Box(leftWidth-64,5,50,40),Soft,14,false,true);
            };
            help.SetToolTip(sidebar,"优先展示有更多英雄收录双卡的海克斯，同数按全轮样本量排列。");
            searchBox=Add(sidebar,new Canvas { BackColor=Stroke, Cursor=Cursors.IBeam });
            searchBox.Paint+=(s,e)=> {
                var g=e.Graphics;
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using(var p=new Pen(Soft,Math.Max(1,D(2)))) {
                    g.DrawEllipse(p,Box(10,10,11,11));
                    g.DrawLine(p,D(20),D(20),D(25),D(25));
                }
            };
            search=Add(searchBox,new TextBox { BorderStyle=BorderStyle.None,ForeColor=Ink.Text,
                BackColor=Stroke,Font=Face(),MaxLength=64,AccessibleName="搜索海克斯名称" });
            cue=Caption(searchBox,"搜索卡名",Soft,14);
            cue.BackColor=Stroke; cue.Cursor=Cursors.IBeam; cue.BringToFront();
            searchBox.Click+=(s,e)=>search.Focus();
            cue.Click+=(s,e)=>search.Focus();
            search.GotFocus+=(s,e)=>PositionSearch();
            search.LostFocus+=(s,e)=>PositionSearch();
            clear=Btn(searchBox,"×",()=> { search.Clear(); search.Focus(); });
            clear.AccessibleName="清空搜索"; clear.BackColor=Stroke; clear.Visible=false;
            choices=Add(sidebar,new Rows(40) { Draw=DrawCard, Choose=(i,x)=>PickCard(visibleCards[i]),
                Tip=i=>CardName(visibleCards[i])+"  ·  "+Rarities[visibleCards[i].Rarity],
                AccessibleName="海克斯列表", EmptyText="没有匹配的卡名" });
            search.TextChanged+=(s,e)=> {
                clear.Visible=search.TextLength>0;
                PositionSearch();
                FilterCards();
            };
            search.KeyDown+=(s,e)=> {
                if(e.KeyCode==Keys.Escape) { search.Clear(); e.SuppressKeyPress=true; }
                if(e.KeyCode==Keys.Enter && visibleCards.Count>0) {
                    PickCard(visibleCards[0]); results.Focus(); e.SuppressKeyPress=true;
                }
            };
            table=Add(this,new Canvas());
            table.Paint+=(s,e)=>DrawTable(e.Graphics);
            for(int i=0;i<5;i++)
            {
                int k=i;
                rounds[i]=Add(table,new Segment(i==0?"全轮":i+"轮",()=> { round=k; RefreshTable(true); }));
                var button=headers[i]=Btn(table,Columns[i],()=> {
                    if(k==0 || k==2) return;
                    descending=order!=k || !descending;
                    order=k; RefreshTable(false);
                });
                button.TextAlign=k==0?ContentAlignment.MiddleLeft:ContentAlignment.MiddleRight;
                if(i==0 || i==2) {
                    button.TabStop=false; button.Cursor=Cursors.Default;
                    button.FlatAppearance.MouseOverBackColor=button.FlatAppearance.MouseDownBackColor=Ink.Panel;
                }
            }
            help.SetToolTip(headers[0],"英雄名下方为同色排名。"+QueryPane.RankHint);
            help.SetToolTip(headers[1],"英雄选择该卡后的观察胜率。点击切换排序。");
            help.SetToolTip(headers[2],"该英雄在同一快照中的整体胜率，含所有轮次。");
            help.SetToolTip(headers[3],"选卡胜率减去英雄整体胜率，单位为百分点。点击切换排序。");
            help.SetToolTip(headers[4],"该英雄在所选轮次的单卡样本量。点击切换排序。");
            for(int i=0;i<3;i++)
            {
                int k=i;
                minimums[i]=Add(table,new Segment(new[]{"不限","≥1千","≥1万"}[i],()=> { threshold=k; RefreshTable(true); }));
                help.SetToolTip(minimums[i],i==0?"展示所有有记录的英雄":"至少 "+Number(Limits[i])+" 场单卡样本");
            }
            results=Add(table,new Rows(44) { Draw=DrawHero, Choose=(i,x)=>SelectRow(rows[i]),
                Tip=i=>Describe(rows[i]),AccessibleName="英雄与选卡表现" });
            detail=Add(this,new Canvas());
            detail.Paint+=(s,e)=>DrawDetail(e.Graphics);
            partners=LinkRows(pairs,"双卡组合","暂无该英雄的双卡记录");
            open=Btn(detail,"查看英雄  ›",()=> {
                if(selected!=null) HeroRequested?.Invoke(selected.Hero.Id);
            });
            open.BackColor=Selected; open.ForeColor=Mint;
            help.SetToolTip(open,"前往该英雄的详情页");
            Resize+=(s,e)=>Arrange();
            Arrange();
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing) help.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if(Visible) EnsureData();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if(Visible && IsHandleCreated) EnsureData();
        }

        private static string Number(int n) => n.ToString("N0",Inv);
        private static string SampleLabel(int n) => n<1000 ? "少 · "+Number(n) : Number(n);
        private static string Percent(double value) => (value*100).ToString("0.00",Inv)+"%";
        private static string Diff(decimal value) => value.ToString("+0.00;-0.00;0.00",Inv);
        private static string CardName(Aug a)
        {
            string note=Book.Variant(a.Id);
            return a.Name+(note.Length==0?"":" · "+note);
        }

        private static string Key(string input)
        {
            var b=new StringBuilder();
            string text;
            try { text=input.Normalize(NormalizationForm.FormKC); }
            catch(ArgumentException) { return ""; }
            foreach(char c in text)
                if(char.IsLetterOrDigit(c) || c=='!') b.Append(char.ToUpperInvariant(c));
            return b.ToString();
        }

        // Build only the requested round. Each Book.Stats call returns independent
        // copies. No lookup is repeated during text entry, filtering or painting.
        private Dictionary<int,List<Observation>> Index(int stage)
        {
            if(index[stage]!=null) return index[stage];
            var data=new Dictionary<int,List<Observation>>();
            foreach(var hero in Book.Heroes)
            foreach(var stat in Book.Stats(hero.Id,stage,null))
            {
                var comparison=HeroComparison.For(hero,stat);
                if(comparison==null) continue;
                List<Observation> found;
                if(!data.TryGetValue(stat.Id,out found)) data.Add(stat.Id,found=new List<Observation>());
                found.Add(new Observation { Hero=hero,Card=stat,Points=comparison.Points });
            }
            return index[stage]=data;
        }

        internal void RefreshRank()
        {
            if(source==null)return;
            int id=active?.Id??0, hero=selected?.Hero.Id??0;
            EnsureData();
            var card=visibleCards.Find(a=>a.Id==id);
            if(card==null)return;
            PickCard(card);
            var prior=rows.Find(r=>r.Hero.Id==hero);
            if(prior!=null) { SelectRow(prior);Reveal(results,rows.IndexOf(prior)); }
            Reveal(choices,visibleCards.IndexOf(card));
        }

        private void EnsureData()
        {
            if(open==null || ReferenceEquals(source,Book.Augments)) return;
            Array.Clear(index,0,index.Length);
            names.Clear(); cards.Clear(); active=null;
            foreach(var a in Book.Augments) names.Add(a.Id,a);
            var all=Index(0);
            var coverage=names.Keys.ToDictionary(k=>k,k=>0);
            foreach(var hero in Book.Heroes)
                foreach(int id in Book.Pairs(hero.Id).SelectMany(p=>new[]{p.First,p.Second}).Distinct())
                    if(coverage.ContainsKey(id)) coverage[id]++;
            cards.AddRange(names.Values.OrderByDescending(a=>coverage[a.Id])
                .ThenByDescending(a=>all.ContainsKey(a.Id)?all[a.Id].Sum(r=>(long)r.Card.Count):0)
                .ThenBy(a=>a.Id));
            source=Book.Augments;
            FilterCards();
        }

        private void FilterCards()
        {
            if(source==null) return;
            string key=Key(search.Text);
            if(key=="命令武器" || key=="命运武器" || key=="命令之武器") key="命运之武器";
            visibleCards.Clear();
            if(key.Length==0) visibleCards.AddRange(cards);
            else visibleCards.AddRange(cards.Where(a=>Key(CardName(a)).Contains(key))
                .OrderByDescending(a=>Key(a.Name)==key).ThenByDescending(a=>Key(a.Name).StartsWith(key,StringComparison.Ordinal)));
            choices.RefreshRows(visibleCards.Count);
            sidebar.Invalidate();
            if(key.Length>0 || active==null) PickCard(visibleCards.FirstOrDefault());
            else Reveal(choices,visibleCards.IndexOf(active));
        }

        private static void Reveal(Rows list,int position)
        {
            var rail=(Rail)list.Controls[0];
            int page=Math.Max(1,list.Height/list.HeightPerRow);
            if(position<rail.Value || position>=rail.Value+page)
                rail.Value=Math.Max(0,position-page/2);
        }

        private void PickCard(Aug card)
        {
            active=card;
            choices.Invalidate();
            RefreshTable(false);
        }

        private void RefreshTable(bool preserve)
        {
            int before=preserve && selected!=null?selected.Hero.Id:-1;
            for(int i=0;i<rounds.Length;i++) Mark(rounds[i],round==i);
            for(int i=0;i<minimums.Length;i++) Mark(minimums[i],threshold==i);
            for(int i=0;i<headers.Length;i++)
            {
                headers[i].Text=Columns[i]+(i==order?(descending?" ↓":" ↑"):"");
                headers[i].ForeColor=i==order?Mint:Soft;
            }
            rows.Clear();
            List<Observation> observed;
            if(active!=null && Index(round).TryGetValue(active.Id,out observed))
            {
                var eligible=observed.Where(r=>r.Card.Count>=Limits[threshold]);
                Func<Observation,decimal> measure=r=>order==1?(decimal)r.Card.Win:
                    order==3?r.Points:r.Card.Count;
                var sorted=descending?eligible.OrderByDescending(measure):eligible.OrderBy(measure);
                rows.AddRange(sorted.ThenByDescending(r=>r.Card.Count).ThenBy(r=>r.Hero.Id));
            }
            results.EmptyText=active==null?"请换一个卡名试试":threshold==0?"该轮暂无单卡记录":"没有符合条件的英雄，试试降低样本门槛";
            results.RefreshRows(rows.Count);
            table.Invalidate();
            int pos=Math.Max(0,rows.FindIndex(r=>r.Hero.Id==before));
            SelectRow(rows.Count>0?rows[pos]:null);
            Reveal(results,pos);
        }

        private void SelectRow(Observation row)
        {
            selected=row;
            pairs.Clear();
            Array.Clear(split,0,split.Length);
            if(selected!=null)
            {
                int hero=selected.Hero.Id, id=active.Id;
                for(int r=1;r<=4;r++)
                    split[r]=r==round?selected.Card:Book.Stats(hero,r,null).Find(s=>s.Id==id);
                foreach(var pair in Book.Pairs(hero).Where(p=>p.First==id || p.Second==id).OrderByDescending(p=>p.Count))
                {
                    int other=pair.First==id?pair.Second:pair.First;
                    pairs.Add(new Link { Name=CardName(names[other]),Win=pair.Win,Count=pair.Count,Pick=pair.Pick });
                }
            }
            partners.RefreshRows(pairs.Count);
            open.Enabled=selected!=null;
            partners.Visible=open.Visible=selected!=null;
            detail.Invalidate(); results.Invalidate();
        }

        private static string Describe(Observation row)
        {
            return row.Hero.Title+" · "+row.Hero.Name+"\n胜率 "+Percent(row.Card.Win)+"    选取率 "+
                Percent(row.Card.Pick)+"    "+Sample(row.Card.Count)+"\n"+HeroComparison.For(row.Hero,row.Card).Detail+
                    "\n同色排名 "+row.Card.SameColorText+"  ·  "+QueryPane.RankHint;
        }

        private static Rectangle Box(int x,int y,int w,int h) => new Rectangle(D(x),D(y),D(w),D(h));

        private Rows LinkRows(List<Link> data,string name,string empty)
        {
            var list=Add(detail,new Rows(44) { AccessibleName=name,EmptyText=empty,Cursor=Cursors.Default });
            list.Choose=(i,x)=>{};
            list.Tip=i=>data[i].Name+"\n全轮联合胜率 "+Percent(data[i].Win)+"    选取率 "+
                Percent(data[i].Pick)+"    "+Sample(data[i].Count);
            list.Draw=(g,i,b,hot)=> {
                var link=data[i];
                if(hot) Fill(g,Hot,b);
                Write(g,link.Name,new Rectangle(D(14),b.Y+D(1),b.Width-D(100),b.Height/2),Ink.Text,14,true);
                Write(g,Percent(link.Win),new Rectangle(b.Right-D(84),b.Y+D(1),D(70),b.Height/2),
                    link.Count<1000?Gold:Mint,14,true,true);
                Write(g,"选取 "+Percent(link.Pick),new Rectangle(D(14),b.Y+b.Height/2,D(104),b.Height/2),Soft,12);
                Write(g,Number(link.Count)+" 场"+(link.Count<1000?" · 少":""),
                    new Rectangle(D(113),b.Y+b.Height/2,b.Width-D(127),b.Height/2),link.Count<1000?Gold:Soft,12,false,true);
            };
            return list;
        }

        private void PositionSearch()
        {
            bool empty=!search.Focused && search.TextLength==0;
            cue.Visible=empty;
            int x=empty?searchBox.Width-D(12):D(32);
            search.SetBounds(x,(searchBox.Height-search.PreferredHeight)/2,
                Math.Max(1,searchBox.Width-x-D(28)),search.PreferredHeight);
        }

        internal void Arrange()
        {
            if(arranging || open==null || ClientSize.Width<=0 || ClientSize.Height<=0) return;
            arranging=true;
            SuspendLayout();
            try
            {
                int w=Math.Max(848,Units(ClientSize.Width)),h=Math.Max(458,Units(ClientSize.Height));
                int gap=w>=1000?14:10;
                leftWidth=Math.Min(242,168+(w-848)/7);
                detailWidth=Math.Min(356,240+(w-848)/5);
                middleWidth=w-leftWidth-detailWidth-2*gap;
                Put(sidebar,0,0,leftWidth,h);
                Put(table,leftWidth+gap,0,middleWidth,h);
                Put(detail,w-detailWidth,0,detailWidth,h);
                Put(searchBox,10,46,leftWidth-20,35);
                search.Font=Face(14);
                PositionSearch();
                cue.Font=Face(14); clear.Font=Face(17);
                Put(cue,32,1,leftWidth-80,33);
                Put(clear,leftWidth-48,1,27,33);
                FitList(choices,0,91,leftWidth,h-91,h>=600?45:39);
                int mid=middleWidth;
                int filter=Math.Min(60,(mid-42)/8), start=mid-12-3*filter;
                int step=Math.Min(60,(start-50)/5);
                for(int i=0;i<5;i++)
                {
                    rounds[i].Font=Face(13,true);
                    Put(rounds[i],10+step*i,55,step-1,31);
                }
                for(int i=0;i<3;i++)
                {
                    minimums[i].Font=Face(13,true);
                    Put(minimums[i],start+i*filter,55,filter-1,31);
                }
                int usable=mid-12;
                edges[0]=10; edges[1]=(int)(usable*(mid>=578 ? .285 : .33));
                edges[2]=(int)(usable*(mid>=578 ? .425 : .49));
                edges[3]=(int)(usable*(mid>=578 ? .565 : .65));
                edges[4]=(int)(usable*(mid>=578 ? .705 : .815)); edges[5]=usable;
                listTop=131;
                for(int i=0;i<headers.Length;i++)
                {
                    headers[i].Font=Face(13,true);
                    int x=i==4 && mid>=578?(int)(usable*.84):edges[i];
                    Put(headers[i],x,listTop-36,edges[i+1]-x,34);
                }
                FitList(results,0,listTop,mid,h-listTop-35,h>=600?50:43);
                int dh=detailWidth;
                open.Font=Face(14,true);
                Put(open,14,h-45,dh-28,34);
                band=Math.Min(84,62+(h-458)/7);
                line=Math.Min(36,23+(h-458)/12);
                pairTop=band+30+4*line+6;
                int space=h-54-pairTop-30;
                FitList(partners,0,pairTop+30,dh,space,Math.Max(32,Math.Min(52,space/3)));
                sidebar.Invalidate(); table.Invalidate(); detail.Invalidate();
                if(selected!=null) Reveal(results,rows.IndexOf(selected));
                if(active!=null) Reveal(choices,visibleCards.IndexOf(active));
            }
            finally { ResumeLayout(false); arranging=false; }
        }

        private static void FitList(Rows list,int x,int y,int w,int h,int rowHeight)
        {
            int count=Math.Max(1,(int)Math.Round((double)h/rowHeight));
            int pixels=D(h)/count;
            list.HeightPerRow=pixels;
            list.Controls[0].Width=D(12);
            list.SetBounds(D(x),D(y),D(w),pixels*count);
        }

        private void DrawCard(Graphics g,int i,Rectangle r,bool hot)
        {
            var a=visibleCards[i];
            bool current=a==active;
            if(current || hot) Fill(g,current?Selected:Hot,r);
            if(current) Fill(g,Mint,new Rectangle(0,r.Y,D(3),r.Height));
            Gem(g,new Rectangle(D(14),r.Y+(r.Height-D(11))/2,D(11),D(11)),Rarity(a.Rarity));
            Write(g,CardName(a),new Rectangle(D(35),r.Y,r.Width-D(39),r.Height),current?Mint:Ink.Text,
                leftWidth<200 && CardName(a).Length>8?12:14,current);
        }

        private void DrawTable(Graphics g)
        {
            int w=middleWidth,h=Units(table.Height);
            if(active!=null)
            {
                Color color=Rarity(active.Rarity);
                Gem(g,Box(16,19,15,15),color);
                Write(g,CardName(active),Box(42,4,w-173,43),Ink.Text,w<500?18:20,true);
                Write(g,Rarities[active.Rarity],Box(w-126,5,39,42),color,13,true);
                Write(g,rows.Count+" 位英雄",Box(w-91,5,77,42),Soft,13,false,true);
            }
            else Write(g,"按卡名查英雄",Box(14,3,w-28,43),Ink.Text,17,true);
            Write(g,"样本",new Rectangle(minimums[0].Left-D(39),D(55),D(35),D(31)),Soft,13);
            if(w>=578) Write(g,"选取率",new Rectangle(D(edges[4]),D(listTop-36),
                headers[4].Left-D(edges[4]+5),D(34)),Soft,13,true,true);
            Fill(g,Stroke,Box(10,listTop-1,w-20,1));
            Fill(g,Stroke,Box(10,h-35,w-20,1));
            Write(g,"差值 = 选卡胜率 − 英雄整体胜率（百分点）",Box(12,h-35,w-136,33),Soft,12);
            if(threshold==0) Write(g,"不足千场请慎读",Box(w-130,h-35,117,33),Gold,12,false,true);
            else Write(g,"点击表头排序",Box(w-130,h-35,117,33),Soft,12,false,true);
        }

        private void DrawHero(Graphics g,int i,Rectangle r,bool hot)
        {
            var row=rows[i];
            var stat=row.Card;
            bool current=row==selected, limited=stat.Count<1000;
            if(current || hot) Fill(g,current?Selected:Hot,r);
            if(current) Fill(g,Mint,new Rectangle(0,r.Y,D(3),r.Height));
            int size=middleWidth<490?28:32;
            Avatar(g,row.Hero.Id,new Rectangle(D(12),r.Y+(r.Height-D(size))/2,D(size),D(size)));
            string name=row.Hero.Name.Replace(" ","");
            int nameWidth=D(edges[1]-20-size), left=D(20+size), rankHeight=D(17);
            Write(g,name,new Rectangle(left,r.Y,nameWidth,r.Height-rankHeight),
                current?Mint:Ink.Text,middleWidth<490 && name.Length>=6?12:14,current);
            Write(g,"同色 "+stat.SameColorText,new Rectangle(left,r.Bottom-rankHeight-D(1),nameWidth,rankHeight),
                Rarity(active.Rarity),12);
            int font=middleWidth<500?13:14;
            Write(g,Percent(stat.Win),Cell(r,1),limited?Soft:Ink.Text,font,true,true);
            if(HeroStanding.Has(row.Hero))
                HeroStanding.Draw(g,row.Hero,Percent(row.Hero.Win),Cell(r,2),D(font),Mint,Soft,Cell(r,2).Width<D(85));
            else Write(g,Percent(row.Hero.Win),Cell(r,2),Soft,font,false,true);
            Write(g,Diff(row.Points),Cell(r,3),limited?Soft:row.Points>0?Mint:row.Points<0?Alert:Soft,font,true,true);
            if(middleWidth>=578)
                Write(g,Percent(stat.Pick),new Rectangle(D(edges[4]),r.Y,headers[4].Left-D(edges[4]+5),r.Height),
                    Soft,font,false,true);
            Write(g,SampleLabel(stat.Count),new Rectangle(headers[4].Left,r.Y,headers[4].Width-D(5),r.Height),
                limited?Gold:Ink.Text,font,false,true);
        }

        private Rectangle Cell(Rectangle r,int i)
        {
            return new Rectangle(D(edges[i]+1),r.Y,D(edges[i+1]-edges[i]-6),r.Height);
        }

        private void Heading(Graphics g,int y,string text,string note)
        {
            Fill(g,Hot,Box(0,y,detailWidth,30));
            Write(g,text,Box(14,y,92,30),Ink.Text,13,true);
            Write(g,note,Box(100,y,detailWidth-114,30),Soft,12,false,true);
        }

        private void DrawDetail(Graphics g)
        {
            int w=detailWidth;
            if(selected==null) {
                Write(g,"英雄详情",Box(14,5,w-28,42),Ink.Text,17,true);
                Write(g,"选中英雄后查看分轮与搭配",Box(14,47,w-28,33),Soft,13);
                return;
            }
            int center=band/2;
            Avatar(g,selected.Hero.Id,Box(14,center-21,42,42));
            string who=selected.Hero.Name;
            int width=w-146;
            int size=TextRenderer.MeasureText(g,who,Face(17,true),Size.Empty,TextFormatFlags.NoPadding).Width<=D(width)?17:13;
            Write(g,who,Box(67,center-24,width,25),Ink.Text,size,true);
            Write(g,"同色 "+selected.Card.SameColorText,Box(w-82,center-24,72,25),
                Rarity(active.Rarity),12,true,true);
            Write(g,"选取率 "+Percent(selected.Card.Pick)+"  ·  "+(round==0?"全轮":"第 "+round+" 轮"),
                Box(67,center+2,w-74,22),Soft,13);
            Fill(g,Hot,Box(0,band,w,30));
            Write(g,"轮次",Box(14,band,40,30),Ink.Text,13,true);
            Write(g,"同色排名",Box(57,band,56,30),Soft,12);
            Write(g,"胜率",Box(w-131,band,54,30),Soft,12,false,true);
            Write(g,"样本",Box(w-78,band,64,30),Soft,12,false,true);
            for(int i=1;i<=4;i++)
            {
                int y=band+30+(i-1)*line;
                var stat=split[i];
                if(i==round) Fill(g,Selected,Box(0,y,w,line));
                Write(g,"第"+i+"轮",Box(14,y,43,line),round==i?Mint:Soft,12,round==i);
                if(stat==null) {
                    Write(g,"暂无记录",Box(w-114,y,100,line),Soft,12,false,true);
                    continue;
                }
                Write(g,stat.SameColorText,Box(57,y,55,line),Rarity(active.Rarity),12,true);
                int span=Math.Max(0,w-252);
                var tint=stat.Count<1000?Gold:Mint;
                Fill(g,Stroke,Box(116,y+line/2-2,span,4));
                Fill(g,tint,Box(116,y+line/2-2,(int)Math.Round(span*stat.Win),4));
                Write(g,Percent(stat.Win),Box(w-131,y,54,line),Ink.Text,13,false,true);
                Write(g,SampleLabel(stat.Count),Box(w-78,y,64,line),stat.Count<1000?Gold:Soft,12,false,true);
            }
            Heading(g,pairTop,"双卡组合","全轮 · 联合胜率");
        }
    }
}
