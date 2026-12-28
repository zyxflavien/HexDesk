using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    internal sealed class LiveHome : UserControl
    {
        internal event Action<int> Navigate;
        internal event Action TogglePause;
        private const int Pause = -1;
        private const int None = -2;
        private const int Primary = -3;
        private readonly Dictionary<int, Aug> cards = Book.Augments.ToDictionary(a=>a.Id);
        private readonly Dictionary<int, Hero> heroes = Book.Heroes.ToDictionary(h=>h.Id);
        private readonly List<KeyValuePair<int, Rectangle>> zones = new List<KeyValuePair<int, Rectangle>>();
        private Hero[] popular;
        private Hero me;
        private Hero[] bench = Array.Empty<Hero>();
        private int[] held = Array.Empty<int>(), choices = Array.Empty<int>();
        private Dictionary<int, Stat> rates = new Dictionary<int, Stat>();
        private Combo[] pairs = Array.Empty<Combo>();
        private GearPlan gear;
        private GearStep[] route = Array.Empty<GearStep>();
        private ArsenalData icons;
        private bool ownIcons, triedIcons, paused, draft, canResume, freshStart;
        private string PauseLabel => paused ? (!canResume?"连接设置":freshStart?"开始识别":"恢复识别") : "暂停识别";
        private string stage = "", portraitHelp = "", inventory = "", draftHint = "";
        private bool NeedHero => portraitHelp.Length>0;
        private int round, hot = None, pressed = None, cursor = None, w, h, gap, pad;
        private Rectangle banner, primary, pauseButton, tray, left, right;
        private static readonly Color Line = C(0x26394D), Dim = C(0x92ACC0), Chip = C(0x1B3045);

        internal LiveHome() : this(null) { }

        // Passing the host's read-only icon provider avoids a second copy of the atlas.
        internal LiveHome(ArsenalData icons)
        {
            this.icons = icons;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Night;
            TabStop = true;
            AccessibleName = "本局";
            RefreshRank();
            Size = new Size(D(850), D(460));
            Present(null, false, "", 0, null, null, null, null, false);
        }

        internal void RefreshRank()
        {
            foreach(var hero in Book.Heroes) heroes[hero.Id]=hero;
            popular = heroes.Values.Where(x=>x.Count>0).OrderByDescending(x=>x.Pick)
                .ThenByDescending(x=>x.Count).ThenBy(x=>x.Id).Take(6).ToArray();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && ownIcons) { icons.Dispose(); ownIcons = false; }
            base.Dispose(disposing);
        }

        private void EnsureIcons()
        {
            if (triedIcons || icons != null || route.Length == 0) return;
            triedIcons = true;
            string root = RankData.Arsenal;
            if (!File.Exists(Path.Combine(root,"arsenal.dat"))) return;
            try { icons = new ArsenalData(root); ownIcons = true; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is InvalidDataException || ex is FormatException || ex is ArgumentException ||
                ex is InvalidOperationException) { icons = null; }
        }

        internal void Present(Hero hero, bool confirmed, string stage, int round, int[] owned,
            int[] compared, GearPlan plan, int[] visibleHeroes, bool paused, string issue = null, string inventoryStatus = null,string carried = null,bool canResume = true,bool freshStart=false)
        {
            bool lastMode = Overview;
            int lastAction = MainPage;
            var active = confirmed && hero != null && hero.Id > 0 ? hero : null;
            int current = round>=1 && round<=4 ? round : 0;
            this.stage = (stage ?? "").Trim().Replace('\r',' ').Replace('\n',' ');
            this.paused = paused;
            this.canResume = canResume;
            this.freshStart=freshStart;
            inventory=inventoryStatus??"";
            draftHint=carried??"";
            AccessibleDescription=PauseLabel+(paused && !canResume?"（打开设置）":"");
            string detail=draftHint.Length>0?draftHint:inventory;
            if(detail.Length>0)AccessibleDescription+="  ·  "+detail;
            bench = (visibleHeroes ?? Array.Empty<int>()).Where(heroes.ContainsKey).Distinct()
                .Select(id=>heroes[id]).ToArray();
            held = (owned ?? Array.Empty<int>()).Where(cards.ContainsKey).Distinct().Take(Book.MaxOwned).ToArray();
            choices = (compared ?? Array.Empty<int>()).Where(cards.ContainsKey).Distinct().Take(4).ToArray();
            draft = bench.Length>0 && choices.Length==0 && (active==null || this.stage.Contains("选人") ||
                this.stage.Contains("备战") || this.stage.Contains("英雄选择") || this.stage.Contains("选英雄"));
            if (!ReferenceEquals(me,active) || this.round!=current)
            {
                rates.Clear();
                pairs = Array.Empty<Combo>();
                if (active!=null)
                {
                    rates = Book.Stats(active.Id,current,null).ToDictionary(s=>s.Id);
                    pairs = Book.Pairs(active.Id).Where(p=>p.Count>0 && cards.ContainsKey(p.First) &&
                        cards.ContainsKey(p.Second)).OrderByDescending(p=>p.Count).ToArray();
                }
            }
            me = active;
            portraitHelp = !draft && me==null ? (draftHint.Length>0?draftHint:issue??"") : "";
            AccessibleName=NeedHero ? "本局 · "+portraitHelp+" · 手选英雄" : "本局";
            this.round = current;
            gear = me!=null && !draft ? plan : null;
            route = gear==null || gear.Steps==null ? Array.Empty<GearStep>() :
                gear.Steps.Where(s=>s!=null).Take(6).ToArray();
            EnsureIcons();
            if(lastMode!=Overview || lastAction!=MainPage)
            {
                ClearChangingZones();
            }
            if(CanReview) AccessibleDescription+="  ·  按批补记，最近完整候选，点击确认或撤销。";
            Arrange();
        }

        internal event Action<int,int,bool> MarkChoice;
        private const int PrevBatch=40, NextBatch=41, BatchMode=42, PickBatch=50;
        private int[][] batches=Array.Empty<int[]>();
        private bool[] verified=Array.Empty<bool>();
        private int[] marks=Array.Empty<int>();
        private int batch;
        private bool preferStats,manualBatch;
        private bool CanReview => !draft && batches.Length>0;
        private bool Reviewing => CanReview && !preferStats;
        internal void Offers(int[][] groups,bool[] reliable,int[] saved)
        {
            bool newer=batches.Length!=groups.Length ||
                groups.Length!=0 && !groups.Last().SequenceEqual(batches.Last());
            bool changed=newer || !saved.SequenceEqual(marks) || !reliable.SequenceEqual(verified);
            if(!changed)return;
            ClearChangingZones();
            batches=groups;verified=reliable;marks=saved;
            if(newer)manualBatch=false;
            if(newer || batch>=groups.Length || !manualBatch && batches[batch].Any(marks.Contains))
            {
                batch=Math.Max(0,groups.Length-1);
                for(int i=groups.Length-1;i>=0;i--)
                    if(!groups[i].Any(marks.Contains)){batch=i;break;}
                preferStats=false;
            }
        }
        private void OfferZones()
        {
            if(!CanReview)return;
            int x=left.Right-12,y=left.Top+7;
            AddZone(BatchMode,new Rectangle(x-76,y,76,30));
            if(!Reviewing)return;
            if(batches.Length>1)
            {
                AddZone(PrevBatch,new Rectangle(x-202,y,58,30));
                AddZone(NextBatch,new Rectangle(x-140,y,58,30));
            }
            int top=y+39,dy=(left.Bottom-top-6)/batches[batch].Length;
            for(int i=0;i<batches[batch].Length;i++)
                AddZone(PickBatch+i,new Rectangle(left.X+12,top+i*dy,left.Width-24,dy-3));
        }
        private void DrawOffers(Graphics g)
        {
            if(!CanReview)return;
            if(Reviewing)
            {
                Tile(g,left,Ink.Panel,12,Line);
                string title=(verified[batch]?"补记":"核对")+"  ·  第 "+(batch+1)+" / "+batches.Length+" 批";
                Label(g,title,left.X+pad,left.Top+7,left.Width-pad-217,30,verified[batch]?Mint:Gold,15,true);
            }
            foreach(var z in zones.Where(v=>v.Key>=PrevBatch))
            {
                int key=z.Key;
                var r=z.Value;
                if(key>=PickBatch)
                {
                    int id=batches[batch][key-PickBatch];
                    bool saved=marks.Contains(id);
                    var color=saved?Mint:Rarity(cards[id].Rarity);
                    Tile(g,r,hot==key?Hot:saved?Selected:Chip,7);
                    Icon(g,8,r.Left+10,r.Top+(r.Height-16)/2,color,16);
                    string rank=RankOf(id);
                    int reserve=rank==null?0:88;
                    Label(g,CardName(id),r.Left+34,r.Top,r.Width-154-reserve,r.Height,Ink.Text,14,true);
                    if(rank!=null)Label(g,"同色 "+rank,r.Right-208,r.Top,86,r.Height,color,13,true,true);
                    int twins=batches[batch].Count(other=>CardFusion.IconFamily(other)==CardFusion.IconFamily(id));
                    string action=saved?"已记  ·  撤销":twins==2?"同图 · 二选一":twins>2?"同图 · 手选":"＋  确认已选";
                    Label(g,action,r.Right-120,r.Top,108,r.Height,saved?Soft:twins>1?Gold:Mint,13,true,true);
                }
                else
                {
                    Tile(g,r,hot==key?Hot:Chip,6);
                    Label(g,key==PrevBatch?"‹ 上批":key==NextBatch?"下批 ›":Reviewing?"看对比 ›":"按批补记",
                        r.X+9,r.Y,r.Width-10,r.Height,key==BatchMode?Mint:Soft,13,true);
                }
            }
        }
        private bool Overview => me==null || draft;
        private bool UnknownCards => me==null && choices.Length>0;
        private string Scope => round==0 ? "全轮" : "第 "+round+" 轮";
        private int MainPage => draft ? 2 : UnknownCards || NeedHero ? 0 : 8;

        private void ClearChangingZones()
        {
            // The one fixed control keeps keyboard focus even when the page data changes.
            if(cursor!=Pause)cursor=None;
            if(pressed!=Pause)pressed=None;
            if(hot!=Pause){hot=None;Cursor=Cursors.Default;}
        }

        internal void Arrange()
        {
            if (zones==null || ScaleFactor<=0) return;
            w = (int)Math.Round(ClientSize.Width/ScaleFactor);
            h = (int)Math.Round(ClientSize.Height/ScaleFactor);
            zones.Clear();
            if (w<1 || h<1) return;
            gap = w>=1040 ? 18 : 12;
            pad = w>=1040 ? 26 : 18;
            int bh = Overview ? Math.Min(380,h*56/100) : Math.Min(222,h*30/100);
            if (draft && bench.Length>5) bh = Math.Min(bh, h*46/100);
            banner = new Rectangle(0,0,w,bh);
            pauseButton = new Rectangle(w-pad-114,16,114,34);
            int x = Overview ? pad+12 : pad;
            primary = new Rectangle(x,bh-42-Math.Max(20,bh/10),154,42);
            if (Overview)
            {
                left = new Rectangle(0,bh+gap,w,h-bh-gap);
                AddZone(Primary,primary);
                OfferZones();
                if(!Reviewing) AddZone(UnknownCards || NeedHero?0:2,left);
            }
            else
            {
                int rowH = w<1000 && held.Length>4 ? 76 : (h>=560 ? 60 : 48);
                tray = new Rectangle(0,bh,w,rowH);
                int y = tray.Bottom+gap, split = (w-gap)*53/100;
                left = new Rectangle(0,y,split,h-y);
                right = new Rectangle(split+gap,y,w-gap-split,h-y);
                OfferZones();
                if(!Reviewing)AddZone(0,left);
                AddZone(1,right);
                AddZone(6,tray);
            }
            AddZone(Pause,pauseButton);
            if (!zones.Any(z=>z.Key==cursor)) cursor=zones[0].Key;
            Invalidate();
        }

        private float ScaleFactor => Ink.Scale;
        private void AddZone(int key,Rectangle box)
        {
            zones.Add(new KeyValuePair<int, Rectangle>(key,box));
        }
        private int Hit(Point pt)
        {
            foreach(var z in zones) if(Px(z.Value).Contains(pt)) return z.Key;
            return None;
        }
        private void Activate(int id)
        {
            if(CanReview && id>=PrevBatch)
            {
                manualBatch=true;
                if(id==BatchMode)preferStats=!preferStats;
                else if(Reviewing && (id==PrevBatch || id==NextBatch))
                    batch=(batch+batches.Length+(id==PrevBatch?-1:1))%batches.Length;
                else if(Reviewing && id>=PickBatch && id-PickBatch<batches[batch].Length)
                {
                    int card=batches[batch][id-PickBatch];
                    MarkChoice?.Invoke(batch,card,marks.Contains(card));
                    return;
                }
                hot=pressed=None;Arrange();return;
            }
            if(id==Primary) id=MainPage;
            if(id==Pause) TogglePause?.Invoke();
            else if(id>=0) Navigate?.Invoke(id);
        }

        protected override void OnResize(EventArgs e) { hot=pressed=None; base.OnResize(e); Arrange(); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int id=Hit(e.Location);
            if(id==hot) return;
            hot=id;
            Cursor=id==None ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e); hot=None; Cursor=Cursors.Default; Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(e.Button!=MouseButtons.Left) return;
            pressed=Hit(e.Location);
            if(pressed!=None) { cursor=pressed; Focus(); Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int id=pressed; pressed=None;
            if(e.Button==MouseButtons.Left && id!=None && id==Hit(e.Location)) Activate(id);
        }
        protected override bool IsInputKey(Keys k)
        {
            return k==Keys.Left || k==Keys.Right || k==Keys.Up || k==Keys.Down || k==Keys.Enter || k==Keys.Space || base.IsInputKey(k);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(zones.Count>0 && (e.KeyCode==Keys.Left || e.KeyCode==Keys.Right ||
                e.KeyCode==Keys.Up || e.KeyCode==Keys.Down))
            {
                int step=e.KeyCode==Keys.Left || e.KeyCode==Keys.Up ? -1 : 1;
                cursor=zones[(zones.FindIndex(z=>z.Key==cursor)+step+zones.Count)%zones.Count].Key;
                Invalidate(); e.Handled=true;
            }
            if(e.KeyCode==Keys.Enter || e.KeyCode==Keys.Space) { Activate(cursor); e.SuppressKeyPress=true; }
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed=None; Invalidate(); }

        private static Rectangle Px(Rectangle r) => Rectangle.FromLTRB(D(r.Left),D(r.Top),D(r.Right),D(r.Bottom));
        private static Rectangle Box(int x,int y,int width,int height) => Px(new Rectangle(x,y,width,height));
        private static void Label(Graphics g,string value,int x,int y,int width,int height,Color color,
            int size=14,bool bold=false,bool rightAlign=false)
        {
            Ink.Write(g,value,Box(x,y,width,height),color,size,bold,rightAlign);
        }
        private static GraphicsPath Shape(Rectangle r,int radius)
        {
            int d=Math.Max(1,Math.Min(Math.Min(r.Width,r.Height),D(2*radius)));
            var p=new GraphicsPath();
            p.AddArc(r.Left,r.Top,d,d,180,90);
            p.AddArc(r.Right-d,r.Top,d,d,270,90);
            p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
            p.AddArc(r.Left,r.Bottom-d,d,d,90,90);
            p.CloseFigure();
            return p;
        }
        private static void Tile(Graphics g,Rectangle r,Color fill,int radius=12,Color? border=null)
        {
            if (r.Width<2 || r.Height<2) return;
            using(var path=Shape(Px(r),radius))
            {
                using(var brush=new SolidBrush(fill)) g.FillPath(brush,path);
                if(border.HasValue) using(var pen=new Pen(border.Value,Math.Max(1,D(1)))) g.DrawPath(pen,path);
            }
        }
        private static void Rule(Graphics g,int x1,int y1,int x2,int y2,Color color)
        {
            using(var p=new Pen(color,Math.Max(1,D(1)))) g.DrawLine(p,D(x1),D(y1),D(x2),D(y2));
        }
        private static void Icon(Graphics g,int type,int x,int y,Color color,int size=20)
        {
            var save=g.Save();
            g.TranslateTransform(D(x),D(y)); g.ScaleTransform(D(size)/24f,D(size)/24f);
            using(var p=new Pen(color,1.9f) {StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
            {
                if(type==0)
                {
                    g.DrawPolygon(p,new[]{new Point(2,7),new Point(12,2),new Point(22,7),new Point(12,12)});
                    foreach(int h in new[]{12,17}) g.DrawLines(p,new[]{new Point(2,h),new Point(12,h+5),new Point(22,h)});
                }
                else if(type==1)
                {
                    g.DrawLines(p,new[]{new Point(7,15),new Point(17,4),new Point(22,2),new Point(20,8),new Point(10,18)});
                    g.DrawLine(p,4,12,13,21);g.DrawLine(p,3,21,8,16);
                }
                else if(type==2)
                {
                    g.DrawEllipse(p,5,3,9,9); g.DrawArc(p,2,14,15,12,180,180);
                    g.DrawArc(p,11,4,9,8,290,140);g.DrawArc(p,13,14,9,12,278,82);
                }
                else if(type==3)
                {
                    g.DrawEllipse(p,3,3,14,14); g.DrawLine(p,15,15,21,21);
                }
                else if(type==4)
                {
                    g.DrawLine(p,8,5,8,19);g.DrawLine(p,16,5,16,19);
                }
                else if(type==5) g.DrawPolygon(p,new[]{new Point(6,4),new Point(20,12),new Point(6,20)});
                else if(type==6) g.DrawLines(p,new[]{new Point(9,5),new Point(16,12),new Point(9,19)});
                else if(type==7) g.DrawLines(p,new[]{new Point(4,12),new Point(10,18),new Point(20,6)});
                else
                {
                    g.DrawPolygon(p,new[]{new Point(3,8),new Point(7,3),new Point(17,3),new Point(21,8),new Point(12,21)});
                    g.DrawLine(p,3,8,21,8);g.DrawLine(p,9,8,12,20);g.DrawLine(p,15,8,12,20);
                }
            }
            g.Restore(save);
        }

        // Original vector skyline. A fixed aspect ratio keeps the moon round at all sizes.
        private static void Land(Graphics g,int rgb,params int[] v)
        {
            var points=new Point[v.Length/2];
            for(int i=0;i<points.Length;i++) points[i]=new Point(v[i*2],v[i*2+1]);
            using(var b=new SolidBrush(C(rgb))) g.FillPolygon(b,points);
        }
        private void Skyline(Graphics g)
        {
            var old=g.Save();
            using(var edge=Shape(Px(banner),14)) g.SetClip(edge,CombineMode.Intersect);
            var box=Px(banner);
            using(var sky=new LinearGradientBrush(box,C(0x132339),C(0x165468),12f))
                g.FillRectangle(sky,box);
            float k=Math.Max(box.Height/320f,box.Width/1580f);
            float dx=box.Width*.737f-503*k,dy=box.Height*.414f-125*k;
            var inner=g.Save();
            g.TranslateTransform(dx,dy);g.ScaleTransform(k,k);
            using(var glow=new GraphicsPath())
            {
                glow.AddEllipse(225,-100,565,545);
                using(var brush=new PathGradientBrush(glow))
                {
                    brush.CenterColor=Color.FromArgb(150,74,222,195);
                    brush.SurroundColors=new[]{Color.FromArgb(0,39,160,169)};
                    g.FillPath(brush,glow);
                }
            }
            using(var stars=new SolidBrush(Color.FromArgb(130,192,246,238)))
            for(int i=0;i<60;i++)
            {
                int x=(i*167+41)%920,y=(i*i*31+29)%155;
                if(i%8==0) Land(g,0xBDE4D9,x,y-4,x+1,y-1,x+4,y,x+1,y+1,x,y+4,x-1,y+1,x-4,y,x-1,y-1);
                else g.FillEllipse(stars,x,y,1.8f,1.8f);
            }
            using(var ring=new Pen(Color.FromArgb(105,193,245,219),1.2f))
            {
                g.DrawEllipse(ring,414,36,178,178);
                g.DrawEllipse(ring,397,19,212,212);
                g.DrawArc(ring,378,0,250,250,175,105);
                g.DrawLine(ring,503,0,503,58);
            }
            using(var moon=new LinearGradientBrush(new Rectangle(430,52,146,146),C(0xF5D99D),C(0x89DFCF),90f))
                g.FillEllipse(moon,430,52,146,146);
            Land(g,0x307581,-250,172,80,109,170,155,250,103,298,140,362,113,410,154,466,161,
                560,151,628,118,675,146,800,69,1060,145,1060,380,-250,380);
            Land(g,0x25596C,-250,180,120,143,248,184,343,137,436,184,522,157,599,180,
                702,123,748,167,860,112,1060,97,1060,380,-250,380);
            Land(g,0x65A6A4,225,171,343,137,365,148,340,143,312,158,324,147);
            Land(g,0x509396,615,172,702,123,748,167,701,135,687,148,690,137);
            Land(g,0x16394E,-250,220,85,157,247,205,272,195,366,215,470,180,568,176,659,206,
                774,158,844,193,1060,124,1060,380,-250,380);
            Land(g,0x1C4E5B,380,214,476,184,558,177,518,226,534,310,447,373);
            // The suspended bridge and keeps share a vanishing line.
            Land(g,0x112C40,255,194,327,197,419,184,525,165,597,181,703,187,749,180,
                755,205,699,198,598,193,530,184,426,200,331,212,259,209);
            for(int i=0;i<10;i++)
            {
                int x=300+i*45,y=174+Math.Abs(x-505)/8;
                Land(g,0x102B3C,x,y,x+12,y-2,x+10,y+65,x+6,y+82,x+2,y+55);
            }
            foreach(int x in new[]{320,403,447,478,503,532,560,606,674})
            {
                int y=176+Math.Abs(x-503)/8;
                int a=x==503?117:x==478||x==532?73:x==447||x==560?52:32;
                int s=a>80?16:a>50?12:8;
                Land(g,0x102C3D,x-s,y+9,x-s,y-a+26,x-4,y-a+14,x,y-a-8,x+4,y-a+14,x+s,y-a+26,x+s,y+10);
                Land(g,0x245364,x-s,y+8,x-s,y-a+26,x,y-a+17,x,y+5);
                Land(g,0x102738,x-s-3,y-a+25,x,y-a+17,x+s+3,y-a+25,x+s,y-a+31,x-s,y-a+31);
                if(a>35) Land(g,0xEED89E,x-3,y-a+33,x,y-a+27,x+3,y-a+33,x,y-a+45);
            }
            Land(g,0x102539,372,222,449,193,480,166,538,162,560,189,606,213,557,225,533,247,514,324,449,365);
            Land(g,0x204256,430,205,478,169,523,164,481,184,463,221,448,214,434,248);
            Land(g,0x15384A,530,174,560,193,574,204,540,201,530,227);
            Land(g,0x0C2033,-250,124,123,172,258,229,328,218,360,234,430,252,512,348,547,299,
                628,227,689,206,743,179,766,187,852,153,1060,102,1060,380,-250,380);
            for(int i=0;i<36;i++)
            {
                int x=i<18 ? 142+i*16 : 658+(i-18)*17;
                int y=x<460 ? 200+(x-142)/4 : 241-(x-658)/3;
                int a=19+i*53%65,s=a/5;
                Land(g,0x0D2436,x-s,y,x-s/2,y-a/3,x-s*3/4,y-a/3,x,y-a,x+s*3/4,y-a/3,x+s/2,y-a/3,x+s,y);
            }
            g.Restore(inner);
            var fadeBox=new Rectangle(0,0,(int)(box.Width*.68),box.Height);
            using(var fade=new LinearGradientBrush(fadeBox,C(0x122239),Color.FromArgb(0,18,34,57),0f))
            {
                fade.Blend=new Blend { Positions=new[]{0f,.45f,.85f,1f},Factors=new[]{0f,.07f,.80f,1f} };
                g.FillRectangle(fade,fadeBox);
            }
            g.Restore(old);
        }

        private void Status(Graphics g,int x,int y,int width)
        {
            var color=paused?Gold:Mint;
            using(var b=new SolidBrush(Color.FromArgb(34,color))) g.FillEllipse(b,Box(x,y+3,16,16));
            using(var b=new SolidBrush(color)) g.FillEllipse(b,Box(x+4,y+7,8,8));
            string text=stage.Length>0?stage:me!=null?"对局中":draft?"英雄选择":"等待对局";
            if(paused) text=canResume?(freshStart?"仅识别前台游戏":"已暂停"):"全自动已关闭";
            if(!Overview) text+="    /    "+Scope;
            Label(g,text,x+24,y,width-24,22,color,14,true);
        }

        private void Header(Graphics g)
        {
            Skyline(g);
            int bh=banner.Height;
            if(Overview)
            {
                int x=primary.X, top=Math.Max(15,(bh-211)/2), width=(int)(w*.56)-x;
                int textX=x;
                if(me!=null)
                {
                    Avatar(g,me.Id,Box(x,top+14,84,84));
                    textX+=104; width-=104;
                }
                Status(g,textX,top,width);
                string title=paused?(canResume?(freshStart?"准备开局":"随时可以继续"):"当前为离线模式"):draft?"备战席已就绪":NeedHero?portraitHelp:UnknownCards?"等待确认英雄":"准备好，随时开局";
                if(me!=null && !paused) title=me.Name;
                if(draftHint.Length>0 && !paused) title=draftHint;
                if(Reviewing && !paused && !NeedHero)title="核对本局已选";
                string sub=paused?(canResume?(freshStart?"点「开始识别」，回到游戏看胜率和出装。":"点「恢复识别」，继续跟随前台对局。"):"点右上角「连接设置」，选择连接方式。"):draft?"按画面顺序查看胜率，挑选适合这局的英雄。":
                    NeedHero?"切回游戏会继续识别，也可以现在手选，保留本局记录。":
                    UnknownCards?"确认本人英雄后，即可查看这组卡的胜率。":"回到游戏前台，识别到英雄后自动显示选卡与出装。";
                if(draftHint.Length>0 && !paused) sub=draft?"进局后用头像和技能复核，换人会重新核对。":"正在复核头像与技能。英雄不对时，可手选纠正。";
                if(Reviewing && !paused && !NeedHero)sub="按批查看最近完整候选，点击实际选择的卡名。";
                Label(g,title,textX,top+32,width,54,Ink.Text,draftHint.Length>0?24:bh>=300?36:31,true);
                Label(g,sub,textX,top+90,width+20,28,Soft,15);
                string action=draft?"对比英雄":NeedHero?"手选英雄":UnknownCards?"确认英雄":"查海克斯";
                Tile(g,primary,hot==Primary?C(0x81F3D9):Mint,9);
                Icon(g,draft?2:UnknownCards || NeedHero?0:3,x+15,primary.Y+11,Night,20);
                Label(g,action,x+45,primary.Y,85,42,Night,15,true);
                Icon(g,6,primary.Right-31,primary.Y+13,Night,16);
            }
            else
            {
                int d=Math.Min(124,bh-44), x=pad+8,y=(bh-d)/2;
                using(var ring=new Pen(Gold,Math.Max(1,D(2)))) g.DrawEllipse(ring,Box(x-5,y-5,d+10,d+10));
                Avatar(g,me.Id,Box(x,y,d,d));
                x+=d+28;
                int top=(bh-98)/2,width=(int)(w*.59)-x;
                Status(g,x,top,width);
                if(inventory.Length>0)
                {
                    var lines=inventory.Split('\n');
                    int right=w-pad, span=Math.Min(364,w*38/100);
                    int labelWidth=0;
                    for(int i=0;i<lines.Length;i++)
                        labelWidth=Math.Max(labelWidth,TextRenderer.MeasureText(lines[i],Face(i==0?14:13,i==0),
                            Size.Empty,TextFormatFlags.NoPadding).Width);
                    span=Math.Min(span,Math.Max(114,12+(labelWidth*100+D(100)-1)/D(100)));
                    int yy=Math.Max(60,(bh-46)/2);
                    Tile(g,new Rectangle(right-span-18,yy-5,span+18,lines.Length>1?55:33),Color.FromArgb(220,Night),8);
                    Label(g,lines[0],right-span-9,yy,span,23,Mint,14,true,true);
                    if(lines.Length>1)Label(g,lines[1],right-span-9,yy+23,span,22,Soft,13,false,true);
                }
                int font=me.Name.Length>7?23:bh>=175?32:28;
                int nameW=Math.Min(width,TextRenderer.MeasureText(me.Name,Face(font,true),Size.Empty,
                    TextFormatFlags.NoPadding).Width*100/Math.Max(1,D(100))+5);
                Label(g,me.Name,x,top+23,width,47,Ink.Text,font,true);
                if(width-nameW>me.Title.Length*15+16) Label(g,me.Title,x+nameW+11,top+30,width-nameW-11,39,Soft,15);
                if(HeroStanding.Has(me))
                {
                    Label(g,"英雄胜率",x,top+72,64,26,Soft,14);
                    HeroStanding.Draw(g,me,Rate(me.Win),Box(x+68,top+72,106,26),D(16),Mint,Soft,false,false,true);
                    Label(g,Sample(me.Count),x+181,top+72,width-181,26,Soft,14);
                }
                else Label(g,Valid(me.Win,me.Count)?"英雄胜率  "+Rate(me.Win)+"    ·    "+Sample(me.Count):"暂无英雄胜率样本",
                    x,top+72,width,26,Soft,14);
            }
            var b=pauseButton;
            bool hover=hot==Pause;
            var fill=paused?(hover?C(0x86F5DD):Mint):(hover?Hot:C(0x10283B));
            var ink=paused?Night:Ink.Text;
            Tile(g,b,fill,8,paused?Mint:hover?Mint:C(0x56798C));
            Icon(g,paused?5:4,b.X+12,b.Y+8,ink,18);
            Label(g,PauseLabel,b.X+38,b.Y,74,b.Height,ink,14,true);
        }

        private static bool Valid(double win,int n) => n>0 && win>=0 && win<=1;
        private string CardName(int id)
        {
            var variant=Book.Variant(id);
            return cards[id].Name+(variant.Length>0?" · "+variant:"");
        }
        private void Title(Graphics g,Rectangle panel,int id,int type,string caption,string link)
        {
            Tile(g,panel,Ink.Panel,12,hot==id?C(0x387369):Line);
            int x=panel.X+pad, y=panel.Y+(h>=580?19:13);
            Icon(g,type,x,y+1,type==1?Gold:Mint,22);
            Label(g,caption,x+31,y-2,panel.Width-2*pad-124,27,Ink.Text,17,true);
            if(panel==left && CanReview)return;
            Label(g,link,panel.Right-pad-106,y,87,23,hot==id?Mint:Soft,13,false,true);
            Icon(g,6,panel.Right-pad-15,y+4,hot==id?Mint:Soft,15);
        }

        private void IdleBody(Graphics g)
        {
            if(UnknownCards)
            {
                Title(g,left,0,0,"当前候选  ·  "+choices.Length+" 张",NeedHero?"手选英雄":"查看卡片");
                int cy=left.Y+51, area=left.Height-60;
                int cell=(left.Width-pad*2)/choices.Length;
                for(int i=0;i<choices.Length;i++)
                {
                    int id=choices[i],x=left.X+pad+i*cell;
                    var color=Rarity(cards[id].Rarity);
                    Tile(g,new Rectangle(x,cy+6,cell-10,area-15),Chip,10);
                    Icon(g,8,x+16,cy+area/2-30,color,23);
                    Label(g,CardName(id),x+16,cy+area/2+2,cell-33,29,Ink.Text,15,true);
                }
                return;
            }
            if(NeedHero)
            {
                Title(g,left,0,0,"本局英雄待确认","手选英雄");
                int y=left.Y+Math.Max(58,(left.Height-76)/2);
                Tile(g,new Rectangle(pad,y,w-2*pad,84),Chip,10);
                Icon(g,2,pad+20,y+28,Mint,28);
                Label(g,"点「手选英雄」，输入名字或称号，再点选英雄。",pad+68,y+10,w-2*pad-82,32,Ink.Text,16,true);
                Label(g,"已记 "+held.Length+" 张海克斯。确认后会按你的英雄更新胜率和出装。",pad+68,y+43,w-2*pad-82,28,Soft,14);
                return;
            }
            var list=draft?bench:popular;
            string cap=draft?"备战席  ·  "+list.Length+" 位":"热门英雄  ·  按选取率";
            Title(g,left,2,2,cap,draft?"查看全部":"选人对比");
            if(list.Length==0)
            {
                Label(g,"暂无英雄资料",pad,left.Y+63,left.Width-2*pad,30,Soft);
                return;
            }
            int columns=w>=1080?6:5;
            int rows=draft && list.Length>columns?2:1;
            int n=Math.Min(list.Length,columns*rows);
            columns=Math.Min(columns,(n+rows-1)/rows);
            int contentY=left.Y+(h>=580?67:54), rowH=(left.Bottom-contentY-12)/rows;
            int width=(w-2*pad)/columns;
            for(int i=0;i<n;i++)
            {
                var item=list[i];
                int x=pad+i%columns*width, y=contentY+i/columns*rowH;
                if(i%columns!=0) Rule(g,x-4,y+10,x-4,y+rowH-10,Line);
                int d=Math.Min(72,Math.Min(rowH-40,width/3));
                int yy=y+(rowH-d)/2-8;
                Avatar(g,item.Id,Box(x+10,yy,d,d));
                int tx=x+20+d;
                Label(g,item.Name,tx,yy-3,width-26-d,25,Ink.Text,15,true);
                if(HeroStanding.Has(item))
                    HeroStanding.Draw(g,item,Rate(item.Win),Box(tx,yy+23,width-26-d,29),D(17),Mint,Soft,false,false,true);
                else Label(g,Valid(item.Win,item.Count)?Rate(item.Win):"无样本",tx,yy+23,width-26-d,29,
                    item.Count<1000?Gold:Mint,18,true);
                Label(g,Valid(item.Win,item.Count)?"胜率  ·  "+Sample(item.Count):"暂无数据",x+10,yy+d+5,width-17,23,Soft,12);
            }
        }

        private void Owned(Graphics g)
        {
            Tile(g,tray,hot==6?Hot:Ink.Panel,10);
            Label(g,"已选 "+held.Length,pad,tray.Y,78,tray.Height,Soft,14,true);
            int start=pad+76,width=w-start-106-pad;
            int columns=w<1000 && held.Length>4 ? 3 : Math.Max(1,held.Length);
            int cell=Math.Min(204,width/columns);
            int row=columns<held.Length?tray.Height/2:tray.Height;
            if(held.Length==0) Label(g,"还没有记录海克斯",start,tray.Y,width,tray.Height,Dim,14);
            for(int i=0;i<held.Length;i++)
            {
                int id=held[i], x=start+cell*(i%columns), y=tray.Y+row*(i/columns)+(row-30)/2;
                var color=Rarity(cards[id].Rarity);
                Tile(g,new Rectangle(x,y,cell-7,30),Chip,7);
                Icon(g,8,x+8,y+7,color,16);
                Label(g,CardName(id),x+30,y,cell-42,30,color,cell<150?13:14,true);
            }
            Label(g,"按轮补记",w-pad-99,tray.Y,78,tray.Height,hot==6?Mint:Soft,14,false,true);
            Icon(g,6,w-pad-15,tray.Y+(tray.Height-15)/2,hot==6?Mint:Soft,15);
        }

        private string Related(int id)
        {
            var p=pairs.FirstOrDefault(c=>c.First==id && held.Contains(c.Second) || c.Second==id && held.Contains(c.First));
            if(p==null || !Valid(p.Win,p.Count)) return "";
            return "与 "+CardName(p.First==id?p.Second:p.First)+"  ·  全轮双卡 "+Rate(p.Win)+"  /  "+Sample(p.Count);
        }

        private string RankOf(int id)
        {
            if(me==null || draft)return null;
            Stat stat;
            return rates.TryGetValue(id,out stat) && stat.Count>0 ? stat.SameColorText : "—";
        }

        private void Comparison(Graphics g)
        {
            bool comparing=choices.Length>0, showPairs=!comparing && held.Length>0;
            string title=comparing?"候选对比  ·  "+Scope:showPairs?"双卡搭配  ·  全轮":"热门海克斯  ·  "+Scope;
            Title(g,left,0,0,title,"卡片详情");
            int x=left.X+pad,end=left.Right-pad, y=left.Top+(h>=580?58:45);
            int countWidth=left.Width>=530?100:83, col=end-countWidth, diff=showPairs?0:68;
            int rate=col-diff-75;
            int rankWidth=showPairs?0:60, nameWidth=rate-x-26-rankWidth;
            Label(g,showPairs?"组合":"海克斯",x,y,rate-x-rankWidth,24,Dim,13);
            if(!showPairs)Label(g,"同色排名",rate-rankWidth,y,rankWidth,24,Dim,13,false,true);
            Label(g,"胜率",rate,y,68,24,Dim,13,false,true);
            if(!showPairs) Label(g,"较英雄",col-diff,y,diff,24,Dim,13,false,true);
            Label(g,"样本",col,y,countWidth,24,Dim,13,false,true);
            y+=28;
            var linked=showPairs ? pairs.Where(c=>held.Contains(c.First)||held.Contains(c.Second))
                .OrderByDescending(c=>held.Contains(c.First)&&held.Contains(c.Second)).Take(4).ToArray():Array.Empty<Combo>();
            var ids=comparing ? choices : rates.Values.Where(s=>s.Count>0 && cards.ContainsKey(s.Id))
                .OrderByDescending(s=>s.Count).ThenBy(s=>s.Id).Take(4).Select(s=>s.Id).ToArray();
            int n=showPairs?linked.Length:ids.Length;
            if(n==0)
            {
                Label(g,showPairs?"本英雄暂无相关双卡样本":"本轮暂无卡片样本",x,y+18,end-x,30,Soft,15);
                Label(g,showPairs?"可在卡片详情中查看其他组合。":"切换轮次或查看全轮统计。",x,y+51,end-x,24,Dim,13);
                return;
            }
            int dy=Math.Min(91,(left.Bottom-y-10)/n);
            for(int i=0;i<n;i++, y+=dy)
            {
                Rule(g,x,y,end,y,Line);
                int id=showPairs?linked[i].First:ids[i];
                Stat s=null;
                if(!showPairs) rates.TryGetValue(id,out s);
                int count=showPairs?linked[i].Count:s==null?0:s.Count;
                double win=showPairs?linked[i].Win:s==null?0:s.Win;
                string extra=showPairs ? (held.Contains(id)&&held.Contains(linked[i].Second)?"两张已选":"可补「"+
                    CardName(held.Contains(id)?linked[i].Second:id)+"」") : Related(id);
                bool sub=dy>=58 && extra!="";
                int cy=y+(dy-(sub?21:0))/2;
                Color tone=showPairs?Mint:Rarity(cards[id].Rarity);
                Icon(g,showPairs?0:8,x,cy-9,tone,18);
                Label(g,showPairs?CardName(id)+" + "+CardName(linked[i].Second):CardName(id),
                    x+26,cy-13,nameWidth,26,Ink.Text,left.Width<510?14:15,true);
                if(!showPairs)Label(g,RankOf(id),rate-rankWidth,cy-13,rankWidth,26,
                    count>0?tone:Dim,13,true,true);
                if(Valid(win,count))
                {
                    Label(g,Rate(win),rate,cy-14,68,28,count<1000?Gold:Mint,16,true,true);
                    if(!showPairs)
                    {
                        var cmp=HeroComparison.For(me,s);
                        string delta=cmp==null?"—":cmp.Points.ToString("+0.0;-0.0;0.0")+"点";
                        Label(g,delta,col-diff,cy-12,diff,24,cmp==null || count<1000 ? Dim :
                            cmp.Points>=0?Mint:Alert,13,false,true);
                    }
                    Label(g,count.ToString("N0")+(count<1000?" · 少":""),col,cy-12,countWidth,24,
                        count<1000?Gold:Soft,13,false,true);
                }
                else Label(g,"暂无样本",rate,cy-13,end-rate,26,Dim,14,false,true);
                if(sub) Label(g,extra,x+26,cy+13,end-x-26,21,Soft,12);
            }
        }

        private void Item(Graphics g,GearStep step,Rectangle rect,bool next)
        {
            Tile(g,rect,Chip,8,next?Gold:Line);
            var box=rect; box.Inflate(-3,-3);
            var save=g.Save();
            using(var path=Shape(Px(box),6)) g.SetClip(path,CombineMode.Intersect);
            if(!string.IsNullOrEmpty(step.Name))
                TextRenderer.DrawText(g,step.Name.Substring(0,Math.Min(2,step.Name.Length)),Face(12,true),Px(box),Soft,
                    TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.HorizontalCenter|
                    TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter);
            else Icon(g,1,box.X+box.Width/4,box.Y+box.Height/4,Soft,box.Width/2);
            if(icons!=null) icons.DrawIcon(g,step.Id,Px(box));
            g.Restore(save);
            if(step.Bought)
            {
                Tile(g,new Rectangle(rect.Right-13,rect.Bottom-13,16,16),Mint,8);
                Icon(g,7,rect.Right-12,rect.Bottom-12,Night,14);
            }
        }
        // Draw only whole lines. GDI WordBreak can clip half of the last line
        // when the owned-card tray expands or the display scale is fractional.
        private static int Paragraph(Graphics g,string value,int x,int y,int width,int lines,Color color,int size)
        {
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine;
            var font=Face(size);
            string rest=(value??"").Replace('\r',' ').Replace('\n',' ').Trim();
            for(int i=1;i<=lines && rest.Length>0;i++)
            {
                int end=rest.Length;
                if(i<lines)
                {
                    int lo=1;
                    while(lo<end)
                    {
                        int mid=(lo+end+1)/2;
                        if(TextRenderer.MeasureText(g,rest.Substring(0,mid),font,Size.Empty,flags).Width<=D(width)-2)
                            lo=mid;
                        else end=mid-1;
                    }
                    while(end>1 && end<rest.Length && ("，。！？）】、；：·".IndexOf(rest[end])>=0 ||
                        char.IsHighSurrogate(rest[end-1]))) end--;
                }
                Label(g,rest.Substring(0,end),x,y,width,22,color,size);
                rest=rest.Substring(end).TrimStart();
                y+=22;
            }
            return y;
        }
        private void Equipment(Graphics g)
        {
            Title(g,right,1,1,"下一件装备","完整路线");
            int x=right.X+pad,y=right.Y+(h>=580?63:51), width=right.Width-2*pad;
            string name=gear==null?"":gear.Next??"";
            string why=gear==null?"":gear.Reason??"";
            var step=route.FirstOrDefault(s=>!s.Bought && s.Name==name);
            int d=right.Height>=310?62:49;
            if(step!=null) Item(g,step,new Rectangle(x,y,d,d),true);
            int tx=x+(step==null?0:d+15);
            Label(g,name.Length>0?name:route.Length==6 && route.All(s=>s.Bought)?"六格已购齐":"暂无下一件建议",
                tx,y,right.Right-pad-tx,d/2+5,Gold,d>50?23:20,true);
            string summary=gear==null?"":gear.Summary;
            Label(g,summary,tx,y+d/2+4,right.Right-pad-tx,d/2,Soft,13);
            int itemSize=Math.Min(right.Height>=310?46:37,(width-60)/6);
            int routeY=right.Bottom-(right.Height<270?14:pad)-itemSize;
            int end=route.Length==0 ? right.Bottom-pad : routeY-41;
            int bodyY=y+d+(right.Height<270?6:11);
            bool warningOnly=string.IsNullOrWhiteSpace(why);
            if(warningOnly)
                why=gear!=null && !string.IsNullOrWhiteSpace(gear.Warning)?gear.Warning:"当前英雄与已选卡暂无可用路线。可在完整路线中查看装备资料。";
            int lines=Math.Min(3,Math.Max(1,(end-bodyY)/22));
            int extraY=Paragraph(g,why,x,bodyY,width,lines,Ink.Text,14)+8;
            if(gear!=null && end-extraY>=22)
            {
                string detail=step!=null&&!string.IsNullOrEmpty(step.Parts) ? step.Parts : gear.Alternative;
                if(!string.IsNullOrWhiteSpace(detail))
                {
                    Label(g,detail,x,extraY,width,22,Soft,13);
                    extraY+=26;
                }
                if(!warningOnly && end-extraY>=22)
                    Paragraph(g,gear.Warning,x,extraY,width,Math.Min(2,(end-extraY)/22),Gold,13);
            }
            if(route.Length==0) return;
            Rule(g,x,routeY-39,x+width,routeY-39,Line);
            Label(g,"推荐路线",x,routeY-32,100,24,Soft,13);
            int purchased=route.Count(s=>s.Bought);
            Label(g,"已购 "+purchased+" / "+route.Length,x+width-128,routeY-32,128,24,Soft,13,false,true);
            int pitch=Math.Min(itemSize+30,(width-itemSize)/5);
            for(int i=0;i<route.Length;i++)
            {
                int at=x+i*pitch;
                if(i>0 && pitch-itemSize>=12)
                    Icon(g,6,at-(pitch-itemSize+12)/2,routeY+itemSize/2-6,Dim,12);
                Item(g,route[i],new Rectangle(at,routeY,itemSize,itemSize),step==route[i]);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if(w<500 || h<300 || zones.Count==0) return;
            var g=e.Graphics;
            var saved=g.Save();
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Header(g);
            if(Overview) { if(!Reviewing)IdleBody(g); }
            else { Owned(g); if(!Reviewing)Comparison(g); Equipment(g); }
            DrawOffers(g);
            if(Focused && (ShowFocusCues || cursor==Pause))
            {
                foreach(var z in zones.Where(z=>z.Key==cursor))
                {
                    var r=z.Value; r.Inflate(-3,-3);
                    Tile(g,r,Color.Transparent,6,cursor==Pause && paused?Night:Mint);
                }
            }
            g.Restore(saved);
        }
    }
}
