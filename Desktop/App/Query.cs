using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    internal enum HeroOrigin { Browse, Manual, Portrait, Skills, Both }

    internal sealed partial class QueryPane : UserControl
    {
        internal Hero Hero { get; private set; }
        internal HeroOrigin Origin { get; private set; }
        internal bool Confirmed => Origin!=HeroOrigin.Browse;
        internal string SourceName => Origin==HeroOrigin.Manual?"手选":Origin==HeroOrigin.Skills?"技能":Origin==HeroOrigin.Both?"头像+技能":"头像";
        internal string Identity => preview?"资料 · "+Hero.Name:Confirmed ? Hero.Name+" · "+SourceName :
            "离线查询 · "+Hero.Name;
        internal int Round { get; private set; }
        internal int[] Owned { get { return owned.ToArray(); } }
        internal int[] Compared { get { return cards.ToArray(); } }
        internal event Action Changed;
        internal Func<int,int> WaveOf;
        internal event Action<int> RoundChosen;
        internal event Action MatchReset;
        internal event Action<int,int> PickNoted;
        internal event Action OpenPlan;
        internal event Action<string> Notice;

        private readonly Dictionary<int,Aug> names = Book.Augments.ToDictionary(x=>x.Id);
        private readonly List<int> cards = new List<int>(), owned = new List<int>();
        private readonly HashSet<int> dismissed=new HashSet<int>(),recognized=new HashSet<int>();
        private readonly Canvas linkBar;
        private readonly Label currentPair,nextPair;
        private readonly Button planButton;
        private bool correcting;
        private readonly Canvas confirmGuide;
        internal bool PickingHero => correcting && !Confirmed && !preview;
        private List<Hero> heroes;
        private List<Stat> stats,filtered;
        private List<Combo> pairs;
        private List<Route> routes;
        private int rarity, category, sort;
        private readonly Button[] rounds=new Button[5], grades=new Button[4], tabs=new Button[3];
        private readonly Button heroSort, clear, order;
        private readonly Canvas sidebar, profile, deck, history, toolbar;
        private readonly Rows heroRows, rows;
        private readonly TextBox find, query;
        private readonly Label heroTitle, caption;
        private readonly ToolTip help = new ToolTip { AutoPopDelay=15000 };
        private bool bestWin;

        private readonly bool preview;
        internal QueryPane():this(false) {}
        internal QueryPane(bool preview)
        {
            this.preview=preview;
            AutoScaleMode=AutoScaleMode.None;
            BackColor=Night;
            DoubleBuffered=true;
            sidebar=Add(this,new Canvas());
            heroTitle=Caption(sidebar,"英雄",Ink.Text,16,true);
            heroSort=Btn(sidebar,"热度 ↓",()=> { bestWin=!bestWin; FilterHeroes(); });
            find=Search(sidebar,"英雄、称号或别名");
            find.TextChanged+=(s,e)=>FilterHeroes();
            find.KeyDown+=(s,e)=> { if (e.KeyCode==Keys.Enter && heroes.Count>0) { e.SuppressKeyPress=true; if(!PickingHero || !string.IsNullOrWhiteSpace(find.Text))SelectHero(heroes[0].Id); } };
            heroRows=Add(sidebar,new Rows(58) { Draw=DrawHero, Tip=i=>heroes[i].Name+"  ·  "+heroes[i].Title+"\n胜率 "+HeroStanding.Label(heroes[i],Rate(heroes[i].Win))+"    "+Sample(heroes[i].Count), Choose=(i,x)=>SelectHero(heroes[i].Id), EmptyText="试试英雄称号或别名",AccessibleName="英雄列表" });
            profile=Add(this,new Canvas());
            profile.Paint+=(s,e)=>DrawProfile(e.Graphics);
            for (int i=0;i<5;i++)
            {
                int n=i;
                rounds[i]=Btn(profile,i==0?"全轮":"第"+i+"轮",()=> {
                    if (RoundChosen!=null) RoundChosen(n); else SetRound(n);
                });
            }
            deck=Add(this,new Canvas());
            deck.BackColor=Night;
            deck.Cursor=Cursors.Hand;
            deck.Paint+=(s,e)=>DrawDeck(e.Graphics);
            deck.MouseClick+=(s,e)=> { if (e.Button==MouseButtons.Left) DeckClick(e.X,e.Y); };
            deck.MouseMove+=(s,e)=> {
                int i=e.X*4/Math.Max(1,deck.Width);
                string msg=i<cards.Count ? NameOf(cards[i])+"  ·  右上角 × 移除，下方确认已选\n"+Info(stats.Find(x=>x.Id==cards[i])) : "从下方列表加入候选，最多四张";
                if(preview)msg=msg.Replace("确认已选","加入试配");
                if (help.GetToolTip(deck)!=msg) help.SetToolTip(deck,msg);
            };
            history=Add(this,new Canvas());
            history.Paint+=(s,e)=>DrawOwned(e.Graphics);
            history.Cursor=Cursors.Hand;
            history.MouseClick+=(s,e)=> {
                if (e.Button==MouseButtons.Left) UndoAt(e.X,e.Y);
            };
            history.MouseMove+=(s,e)=>{
                int i=HeldAt(e.X,e.Y);
                var tip=i<0?(preview?"试配不会影响本局，点击撤销。":"已选仅记录本局。点击名称撤销。"):(recognized.Contains(owned[i])?"画面已选标记":"手动确认")+"  ·  "+NameOf(owned[i])+"  ·  点击撤销";
                if (help.GetToolTip(history)!=tip) help.SetToolTip(history,tip);
            };
            clear=Btn(history,preview?"清空试配":"清空本局",ResetMatch);
            help.SetToolTip(clear,preview?"清空资料试配，不会影响本局。":"重置本人、轮次、候选、已选、已购与情境。不会关闭监测或删除复盘记录。");
            linkBar=Add(this,new Canvas {BackColor=Ink.Panel});
            currentPair=Caption(linkBar,"",Gold,14,true);
            nextPair=Caption(linkBar,"",Mint,14,true);
            planButton=Btn(linkBar,"出装与组合  ›",()=>OpenPlan?.Invoke());
            planButton.BackColor=Selected; planButton.ForeColor=Mint;
            foreach(var label in new[]{currentPair,nextPair})
            {
                label.Cursor=Cursors.Hand;
                label.Click+=(s,e)=>OpenPlan?.Invoke();
            }
            toolbar=Add(this,new Canvas());
            string[] sections={"海克斯","双卡组合","出装路线"};
            for (int i=0;i<3;i++) { int n=i; tabs[i]=Btn(toolbar,sections[i],()=>SetCategory(n)); }
            query=Search(toolbar,"查卡名  /");
            query.TextChanged+=(s,e)=>FilterRows();
            query.KeyDown+=(s,e)=> {
                if (e.KeyCode!=Keys.Enter || category!=0) return;
                e.SuppressKeyPress=true;
                if (filtered.Count==1) ToggleCompare(filtered[0].Id);
                else Notice?.Invoke("请缩小搜索范围，或点击列表中的候选。");
            };
            string[] labels={"全部","白银","黄金","棱彩"};
            for (int i=0;i<4;i++) { int n=i; grades[i]=Btn(toolbar,labels[i],()=> { rarity=n; FilterRows(); }); }
            order=Btn(toolbar,"推荐顺序",()=> { sort=(sort+1)%4; FilterRows(); });
            caption=Caption(toolbar,"",Soft,13);
            rows=Add(this,new Rows(60) { Draw=DrawRow, Choose=ClickRow, Tip=Detail,AccessibleName="统计结果" });
            confirmGuide=Add(this,new Canvas {Visible=false});
            confirmGuide.Paint+=(sender,e)=>{
                var g=e.Graphics;int y=confirmGuide.Height/2-D(78),w=confirmGuide.Width-D(80);
                Write(g,"手选本局英雄",new Rectangle(D(40),y,w,D(44)),Ink.Text,25,true);
                Write(g,"在左侧输入名字或称号，点选你正在用的英雄。",new Rectangle(D(40),y+D(56),w,D(32)),Mint,16,true);
                Write(g,"已记 "+owned.Count+" 张海克斯。选好后会保留本局轮次、已选和已购。",new Rectangle(D(40),y+D(96),w,D(32)),Soft,15);
            };
            FilterHeroes();
            Hero=heroes[0];
            ResetMatch();
            Resize+=(s,e)=>Arrange();
            Arrange();
        }
        protected override void Dispose(bool disposing) { if (disposing) help.Dispose(); base.Dispose(disposing); }
        private TextBox Search(Control parent,string label)
        {
            var host=Add(parent,new Canvas { BackColor=Stroke });
            var box=Add(host,new TextBox { BorderStyle=BorderStyle.None,ForeColor=Ink.Text,BackColor=Stroke,Font=Face(14),AccessibleName=label,MaxLength=64 });
            int inset=parent==sidebar?57:43;
            host.Resize+=(s,e)=>box.SetBounds(D(inset),(host.Height-box.PreferredHeight)/2,Math.Max(1,host.Width-D(inset+5)),box.PreferredHeight);
            var cue=Caption(host,parent==sidebar?"找英雄":"查找",Soft,13);
            cue.BackColor=Stroke;
            cue.Cursor=Cursors.IBeam;
            cue.BringToFront();
            cue.Click+=(s,e)=>box.Focus();
            host.Resize+=(s,e)=>cue.SetBounds(D(7),0,D(inset-8),host.Height);
            help.SetToolTip(box,parent==sidebar?"输入英雄名、称号或别名，回车确认":"按 / 搜索卡名。输入命令武器，可定位命运之武器。");
            return box;
        }
        internal void FocusSearch() { query.Focus(); query.SelectAll(); }
        private void UpdatePicker()
        {
            confirmGuide.Visible=PickingHero;
            foreach(var c in new Control[]{profile,deck,history,linkBar,toolbar,rows})c.Visible=!PickingHero;
            heroRows.Invalidate();
        }
        internal void FocusHero()
        {
            correcting=true;
            UpdatePicker();
            if(PickingHero)find.Clear();
            find.Focus();find.SelectAll();
        }
        internal void EndCorrection() { if(correcting){correcting=false;UpdatePicker();} }
        internal void ShowLinks(ComboRow[] combos,GearPlan plan)
        {
            var ready=combos.FirstOrDefault(c=>c.Complete && owned.Contains(c.A) && owned.Contains(c.B));
            var pair=combos.FirstOrDefault(c=>!c.Complete && owned.Count<Book.MaxOwned &&
                (owned.Contains(c.A)!=owned.Contains(c.B)));
            var popular=combos.FirstOrDefault();
            string Evidence(ComboRow c) => "    /    "+c.Detail;
            currentPair.Text=owned.Count==0?"热门双卡    "+(popular==null?"暂无双卡样本":popular.Title+Evidence(popular)):
                ready!=null?"当前双卡    "+ready.Title+Evidence(ready):owned.Count==1?"当前双卡    已选 "+NameOf(owned[0])+"，还可搭配一张":"当前双卡    已选组合暂无记录";
            if (ready!=null && ready.Detail.Contains("其他英雄参考")) currentPair.Text=ready.Detail+"    /    "+ready.Title;
            if (pair!=null && pair.Detail.Contains("其他英雄参考"))
                nextPair.Text=pair.Detail+"    /    "+pair.Title;
            else if (pair!=null)
            {
                int need=owned.Contains(pair.A)?pair.B:pair.A;
                int have=need==pair.B?pair.A:pair.B;
                nextPair.Text="可补下一张    "+NameOf(need)+"    ·    搭配 "+NameOf(have)+Evidence(pair);
            }
            else nextPair.Text=owned.Count==0?"确认已选后，查看可补的另一张和下一件装备":
                (owned.Count==Book.MaxOwned?"已选六张":"暂无可补组合")+"    ·    "+(string.IsNullOrWhiteSpace(plan.Next)?"查看出装方案":"下一件参考  "+plan.Next);
            help.SetToolTip(currentPair,(owned.Count==0?popular:ready)?.Detail??currentPair.Text);
            help.SetToolTip(nextPair,pair==null?nextPair.Text:pair.Title+"  "+pair.Detail+"\n"+pair.Note);
            help.SetToolTip(planButton,plan.Summary+"\n下一件参考  "+plan.Next+"\n"+plan.Reason);
        }
        internal void Arrange()
        {
            int w=Units(Width), h=Units(Height), side=Math.Min(252,Math.Max(204,w/5)), x=side+14, main=w-x;
            if (main<630 || h<405) return;
            SuspendLayout();
            Put(sidebar,0,0,side,h);
            Put(heroTitle,14,6,side-96,34); Put(heroSort,side-84,5,74,34);
            Put(find.Parent,12,46,side-24,34); Put(heroRows,0,90,side,h-90);
            Put(confirmGuide,x,0,main,h);
            Put(profile,x,0,main,72);
            for(int i=0;i<5;i++) Put(rounds[i],main-270+52*i,27,51,36);
            Put(deck,x,82,main,106);
            Put(history,x,197,main,40); Put(clear,main-90,2,86,36);
            Put(linkBar,x,239,main,58);
            Put(currentPair,14,2,main-169,26); Put(nextPair,14,29,main-169,26);
            Put(planButton,main-144,9,134,40);
            Put(toolbar,x,305,main,78);
            for(int i=0;i<3;i++) Put(tabs[i],6+i*80,6,79,36);
            Put(query.Parent,256,7,main-256-(category==0?322:124),34);
            for(int i=0;i<4;i++) Put(grades[i],main-314+i*51,6,50,36);
            Put(order,main-108,6,100,36); Put(caption,14,44,main-28,32);
            Put(rows,x,383,main,h-383);
            ResumeLayout();
        }

        private string NameOf(int id) { return names.ContainsKey(id) ? names[id].Name : "未知"; }
        private static bool Has(string hay,string needle)
        {
            return (hay??"").IndexOf(needle,StringComparison.OrdinalIgnoreCase)>=0;
        }
        internal void RefreshRank()
        {
            Hero=Book.Heroes.First(x=>x.Id==Hero.Id);
            FilterHeroes();
            stats=Book.Stats(Hero.Id,Round,Owned);
            FilterRows();
            Redraw(false);
        }

        private void FilterHeroes()
        {
            string key=find.Text.Trim();
            heroes=Book.Heroes.Where(h=>Has(h.Name+" "+h.Title+" "+h.Alias,key)).OrderByDescending(h=>bestWin?h.Win:h.Pick).ToList();
            heroTitle.Text="英雄  "+heroes.Count;
            heroSort.Text=bestWin?"胜率 ↓":"热度 ↓";
            heroRows.RefreshRows(heroes.Count);
        }
        internal void BrowseHero(int id)
        {
            if(!preview || !Book.Heroes.Any(h=>h.Id==id))return;
            find.Text="";query.Text="";
            SelectHero(id);
        }
        internal void SelectHero(int id)
        {
            bool reset=!correcting && id!=Hero.Id && Book.Heroes.Any(h=>h.Id==id);
            EndCorrection();
            SetHero(id,preview?HeroOrigin.Browse:HeroOrigin.Manual,reset);
        }
        internal void AcceptPortrait(int id) { AcceptDetected(id,HeroOrigin.Portrait); }
        internal void AcceptDetected(int id,HeroOrigin source)
        {
            if (!Confirmed && (source==HeroOrigin.Portrait || source==HeroOrigin.Skills || source==HeroOrigin.Both))
            {EndCorrection();SetHero(id,source);}
        }
        internal void RestoreHero(int id) { SetHero(id,HeroOrigin.Manual); }
        internal void ForgetHero()
        {
            if (!Confirmed) return;
            Origin=HeroOrigin.Browse;
            FilterRows();
            Redraw(true);
        }
        private void SetHero(int id,HeroOrigin source,bool reset=false)
        {
            var next=Book.Heroes.Find(h=>h.Id==id);
            if (next==null) return;
            Origin=source;
            Hero=next;
            heroRows.Invalidate();
            if (reset) ResetMatch(false); else Reload();
        }
        // The lifetime of this in-memory snapshot ends on explicit stop/reset or
        // a subsequent handoff. Never restore a previous comparison or a live offer.
        internal Action SavePicks()
        {
            int[] picks=Owned, ignored=dismissed.ToArray(), detected=recognized.ToArray();
            return ()=>{
                cards.Clear();owned.Clear();owned.AddRange(picks);
                dismissed.Clear();dismissed.UnionWith(ignored);
                recognized.Clear();recognized.UnionWith(detected);
            };
        }
        internal void ResetMatch() { ResetMatch(true); }
        internal void ResetMatch(bool clearHero)
        {
            if (clearHero) Origin=HeroOrigin.Browse;
            EndCorrection();dismissed.Clear();recognized.Clear();
            cards.Clear(); owned.Clear(); Round=0; rarity=0; sort=0;
            MatchReset?.Invoke();
            Reload();
            SetCategory(0);
        }
        internal void SetRound(int round)
        {
            Round=round; Reload();
        }
        internal void ToggleCompare(int id)
        {
            if (cards.Contains(id)) cards.Remove(id);
            else if (owned.Contains(id)) { Notice?.Invoke("这张海克斯已选。点击已选栏中的名称可撤销。"); return; }
            else if (cards.Count==4) { Notice?.Invoke("已有四张候选。点击卡名移除，或点击下方「选定」。"); return; }
            else if (names.ContainsKey(id)) cards.Add(id);
            Redraw(false);
        }
        private void InsertHeld(int id)
        {
            int wave=WaveOf==null?-1:WaveOf(id);
            int next=wave<0?-1:owned.FindIndex(other=>WaveOf(other)>wave);
            if(next<0)owned.Add(id);else owned.Insert(next,id);
        }
        internal void ToggleOwned(int id,int sourceRound=-1)
        {
            bool removed=owned.Remove(id);
            if (!removed)
            {
                if (owned.Count>=Book.MaxOwned) { Notice?.Invoke("已选达到六张，请先撤销误记。"); return; }
                if (!names.ContainsKey(id)) return;
                dismissed.Remove(id);InsertHeld(id); cards.Remove(id);
            }
            else { recognized.Remove(id); dismissed.Add(id); }
            PickNoted?.Invoke(id,removed?-2:sourceRound);
            Reload();
            Notice?.Invoke((removed?"已撤销  ":"已确认  ")+NameOf(id)+"    ·    已选 "+owned.Count+" / 6    ·    出装与组合已更新");
        }
        private void DeckClick(int x,int y)
        {
            if (x<0 || x>=deck.Width || y<0 || y>=deck.Height) return;
            int i=Math.Min(3,((x+1)*4-1)/deck.Width);
            int local=x-deck.Width*i/4, width=deck.Width/4-D(6);
            if (local>=width) return;
            if (i>=cards.Count) { SetCategory(0);FocusSearch();return; }
            if (y>=D(75)) ToggleOwned(cards[i]);
            else if (local>=width-D(29) && y<D(32)) {cards.RemoveAt(i);Redraw(false);}
            else Notice?.Invoke(preview?"已加入对比。点「加入试配」查看组合。":"已加入对比。游戏内确定后，请点下方「确认已选」。");
        }
        private int HeldAt(int x,int y)
        {
            int w=ChipWidth(), offset=x-D(78), i=offset/w;
            return offset>=0 && i<owned.Count && offset%w<w-D(5) && y>=D(5) && y<D(35)?i:-1;
        }
        private void UndoAt(int x,int y)
        {
            int i=HeldAt(x,y);
            if (i>=0) ToggleOwned(owned[i]);
        }
        internal int AddHudCards(int[] ids,int sourceRound=-1)
        {
            int before=owned.Count;
            var fresh=ids.Where(id=>names.ContainsKey(id) && !owned.Contains(id) && !dismissed.Contains(id)).Distinct().ToArray();
            if(fresh.Length==0 || before+fresh.Length>Book.MaxOwned) return 0;
            foreach(int id in fresh)
            {
                InsertHeld(id);recognized.Add(id);cards.Remove(id);PickNoted?.Invoke(id,sourceRound);
            }
            Reload();
            return owned.Count-before;
        }
        internal bool IgnoredHud(int id)=>dismissed.Contains(id);
        internal void ApplyScene(Scene scene,bool acceptOwned=true)
        {
            // Explicit owned labels only. Manual undo suppresses repeat OCR until re-confirmed.
            foreach (int id in scene.Owned.Where(names.ContainsKey))
                if (acceptOwned && owned.Count<Book.MaxOwned && !owned.Contains(id) && !dismissed.Contains(id) && !scene.Cards.Any(c=>c.Id==id))
                { owned.Add(id); recognized.Add(id); PickNoted?.Invoke(id,-1); }
            cards.RemoveAll(owned.Contains);
            if (scene.Cards.Count==3 || scene.Cards.Count==4)
            {
                cards.Clear();
                cards.AddRange(scene.Cards.Select(c=>c.Id).Where(id=>names.ContainsKey(id) && !owned.Contains(id)).Distinct());
            }
            Reload();
            if (category!=(scene.Shop && scene.Cards.Count==0 ? 2 : 0)) SetCategory(scene.Shop && scene.Cards.Count==0?2:0);
        }
        private void SetCategory(int value)
        {
            category=value;
            for(int i=0;i<3;i++) Mark(tabs[i],i==value);
            foreach(var b in grades) b.Visible=value==0;
            query.Clear();
            Arrange(); FilterRows();
        }
        private void Reload()
        {
            stats=Book.Stats(Hero.Id,Round,Owned);
            for(int i=0;i<5;i++) Mark(rounds[i],Round==i);
            FilterRows();
            Redraw(true);
        }
        private void Redraw(bool sync)
        {
            profile.Invalidate(); history.Invalidate(); deck.Invalidate(); rows.Invalidate();
            if (sync) Changed?.Invoke();
        }
        private void FilterRows()
        {
            string key=query.Text.Trim();
            bool alias=category==0 && (key=="命令武器" || key=="命运武器" || key=="命令之武器");
            if(category==0 && key=="罪恶快感") rarity=0;
            if(alias) {key="命运之武器";rarity=0;}
            for(int i=0;i<4;i++) Mark(grades[i],rarity==i);
            order.Text=new[]{"默认顺序","胜率 ↓","选取率 ↓","样本数 ↓"}[sort];
            rows.EmptyText="暂无统计，试试清空搜索或切换筛选。";
            help.SetToolTip(caption,category==0 && (preview || Confirmed)?RankHint:"");
            if (category==0)
            {
                var source=stats.Where(a=>names.ContainsKey(a.Id) && (rarity==0 || names[a.Id].Rarity==rarity) && Has(NameOf(a.Id),key));
                filtered=Sort(source,x=>x.Win,x=>x.Pick,x=>x.Count);
                if (key.Length>0)
                    filtered.AddRange(names.Values.Where(a=>(rarity==0 || a.Rarity==rarity) && Has(a.Name,key) &&
                        !filtered.Any(t=>t.Id==a.Id)).Select(a=>new Stat{Id=a.Id,Hint="本轮无统计，可手动确认"}).ToList());
                caption.Text=key=="罪恶快感"?"两张不同的卡    ·    参与击杀 / 飞弹，请核对后点右侧确认":
                    alias?"别名匹配「命运之武器」    ·    回车切换对比，点右侧确认已选":
                    filtered.Count+" 张  ·  点行对比，右侧确认已选   |   同色排名  /  胜率  /  选取率  /  样本    ·    不足千场慎读";
                if(preview)caption.Text=caption.Text.Replace("确认已选","加入试配");
                else if(!Confirmed)caption.Text=caption.Text.Replace("同色排名  /  ","");
                rows.RefreshRows(filtered.Count);
            }
            else if(category==1)
            {
                var source=Book.Pairs(Hero.Id).Where(p=>Has(NameOf(p.First)+" "+NameOf(p.Second),key));
                pairs=Sort(source,x=>x.Win,x=>x.Pick,x=>x.Count);
                if (owned.Count>0) pairs=pairs.OrderByDescending(x=>owned.Contains(x.First)||owned.Contains(x.Second)).ToList();
                caption.Text=pairs.Count+" 组   ·   全轮统计，含已选的组合优先    |    点击加入对比";
                rows.RefreshRows(pairs.Count);
            }
            else
            {
                var source=Book.Builds(Hero.Id,Owned).Where(p=>Has(p.Name+" "+p.Items,key));
                routes=Sort(source,x=>x.Win,x=>x.Pick,x=>x.Count);
                caption.Text=routes.Count+" 条   ·   成型路线按类别统计，已选只影响推荐顺序    |    点击查看装备";
                rows.RefreshRows(routes.Count);
            }
        }
        private List<T> Sort<T>(IEnumerable<T> src,Func<T,double> win,Func<T,double> pick,Func<T,double> count)
        {
            return sort==0 ? src.ToList() : src.OrderByDescending(sort==1?win:sort==2?pick:count).ToList();
        }
        internal const string RankHint="按 ARAMKit 原榜顺序，只比较当前英雄、分段和轮次的同色海克斯。";
        private string RankOf(Stat t) => !preview && !Confirmed ? null : t!=null && t.Count>0 ? t.SameColorText : "—";
        private string Info(Stat t)
        {
            if(t==null || t.Count<=0) return "本轮无统计";
            var comparison=HeroComparison.For(Hero,t);
            string rate=comparison==null?Rate(t.Win):comparison.CardRate.ToString("0.00")+"%";
            string rank=RankOf(t);
            return t.Tier+"  胜率 "+rate+"  选取 "+Rate(t.Pick)+"  "+Sample(t.Count)+
                (comparison==null?"":"\n"+comparison.Detail+"（"+Sample(Hero.Count)+"）")+
                (rank==null?"":"\n同色排名 "+rank+"  ·  "+RankHint)+"\n"+t.Hint;
        }
        private string Detail(int i)
        {
            if (category==0) return NameOf(filtered[i].Id)+"\n"+Info(filtered[i]);
            if (category==1) return NameOf(pairs[i].First)+" ＋ "+NameOf(pairs[i].Second);
            var r=routes[i];
            return r.Name+"\n"+r.Items+"\n胜率 "+Rate(r.Win)+(r.AugmentId==0?"  类别内选取 ":"  选取 ")+Rate(r.Pick)+"  "+Sample(r.Count)
                +(string.IsNullOrEmpty(r.MatchedStyle)?"":"\n流派匹配  "+r.MatchedStyle+"（胜率仍为三件套样本）");
        }
        private void ClickRow(int i,int right)
        {
            if (category==2) { MessageBox.Show(this,Detail(i),"出装路线",MessageBoxButtons.OK,MessageBoxIcon.Information); return; }
            if (category==1)
            {
                var p=pairs[i];
                var add=new[]{p.First,p.Second}.Where(id=>!owned.Contains(id) && !cards.Contains(id)).Distinct().ToList();
                if (cards.Count+add.Count>4) { Notice?.Invoke("候选位置不足，请先移除卡片。"); return; }
                cards.AddRange(add); Redraw(false); return;
            }
            if (right>0 && right<D(78)) ToggleOwned(filtered[i].Id);
            else ToggleCompare(filtered[i].Id);
        }

        private void DrawHero(Graphics g,int i,Rectangle r,bool hover)
        {
            var h=heroes[i];
            bool current=!PickingHero && h.Id==Hero.Id;
            if (current || hover) Fill(g,current?Selected:Hot,r);
            if (current) Fill(g,Mint,new Rectangle(0,r.Y,D(3),r.Height));
            Avatar(g,h.Id,new Rectangle(D(12),r.Y+D(10),D(38),D(38)));
            Write(g,h.Name,new Rectangle(D(60),r.Y+D(6),r.Width-D(66),D(24)),current?Mint:Ink.Text,15,true);
            if(HeroStanding.Has(h))
            {
                Write(g,"胜率",new Rectangle(D(60),r.Y+D(30),D(32),D(21)),Soft,12);
                HeroStanding.Draw(g,h,Rate(h.Win),new Rectangle(D(92),r.Y+D(30),r.Width-D(97),D(21)),D(14),Mint,Soft,false,false,true);
                return;
            }
            int right=r.Width-D(7), metric=Math.Min(D(83),right-D(60));
            Write(g,h.Title,new Rectangle(D(60),r.Y+D(30),right-metric-D(63),D(21)),Soft,12);
            Write(g,h.Count>0?"胜率 "+Rate(h.Win):"暂无样本",new Rectangle(right-metric,r.Y+D(30),metric,D(21)),Mint,12,true,true);
        }
        private void DrawProfile(Graphics g)
        {
            if (Hero==null) return;
            Avatar(g,Hero.Id,new Rectangle(D(12),D(10),D(52),D(52)));
            int w=profile.Width-D(350);
            Write(g,Identity+"  /  "+Hero.Title,new Rectangle(D(78),D(7),w,D(30)),Ink.Text,16,true);
            if(HeroStanding.Has(Hero))
            {
                HeroStanding.Draw(g,Hero,Rate(Hero.Win),new Rectangle(D(78),D(38),D(108),D(25)),D(16),Mint,Soft,false,false,true);
                Write(g,"选取 "+Rate(Hero.Pick)+"   "+Sample(Hero.Count),new Rectangle(D(192),D(38),w-D(114),D(25)),Soft,13);
                Write(g,HeroStanding.Guide,new Rectangle(profile.Width-D(270),D(2),D(258),D(23)),Soft,12,false,true);
            }
            else Write(g,"胜率 "+Rate(Hero.Win)+"    选取 "+Rate(Hero.Pick)+"    "+Sample(Hero.Count),new Rectangle(D(78),D(38),w,D(25)),Mint,13);
        }
        private static Color ContrastColor(HeroComparison comparison,int count)
        {
            if (count<1000) return Gold;
            return comparison.Points>0?Mint:comparison.Points<0?Alert:Soft;
        }
        private void DrawDeck(Graphics g)
        {
            for(int i=0;i<4;i++)
            {
                int x=deck.Width*i/4, width=deck.Width/4-D(6);
                Rectangle box=new Rectangle(x,0,width,deck.Height);
                Fill(g,Ink.Panel,box);
                if (i>=cards.Count)
                {
                    Gem(g,new Rectangle(x+width/2-D(9),D(21),D(18),D(23)),Stroke);
                    TextRenderer.DrawText(g,"＋  候选 0"+(i+1),Face(14),new Rectangle(x,D(49),width,D(32)),Soft,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                    continue;
                }
                int id=cards[i];
                var stat=stats.Find(a=>a.Id==id);
                Color tone=Rarity(names[id].Rarity);
                Fill(g,tone,new Rectangle(x,0,width,D(2)));
                string suffix=Book.Variant(id);
                Write(g,NameOf(id)+(suffix==""?"":" · "+suffix),new Rectangle(x+D(10),D(5),width-D(34),D(27)),tone,suffix==""?14:12,true);
                Write(g,"×",new Rectangle(x+width-D(23),D(4),D(20),D(26)),Soft,18);
                if (stat!=null && stat.Count>0)
                {
                    var comparison=HeroComparison.For(Hero,stat);
                    Write(g,stat.Tier+" "+Rate(stat.Win),new Rectangle(x+D(9),D(29),D(76),D(23)),Ink.Text,stat.Win>=.9995?13:14,true);
                    string count=stat.Count<1000?stat.Count+"场·少":stat.Count.ToString("N0")+"场";
                    Write(g,count,new Rectangle(x+D(85),D(29),width-D(92),D(23)),stat.Count<1000?Gold:Soft,12,false,true);
                    if(comparison!=null)
                        Write(g,comparison.Short,new Rectangle(x+D(9),D(51),width-D(15),D(21)),ContrastColor(comparison,stat.Count),13);
                }
                else Write(g,"本轮暂无记录",new Rectangle(x+D(10),D(31),width-D(12),D(39)),Soft,13);
                Fill(g,Selected,new Rectangle(x,D(75),width,D(31)));
                string rank=RankOf(stat);
                int start=rank==null?0:Math.Min(D(92),width-D(75));
                if(rank!=null)
                {
                    Write(g,"同色 "+rank,new Rectangle(x+D(7),D(75),start-D(9),D(31)),tone,start<D(82)?12:13,true);
                    Fill(g,Stroke,new Rectangle(x+start,D(82),D(1),D(17)));
                }
                TextRenderer.DrawText(g,preview?"加入试配 ＋":"确认已选 ＋",Face(13,true),
                    new Rectangle(x+start,D(75),width-start,D(31)),Mint,
                    TextFormatFlags.NoPadding|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
            }
        }
        private int ChipWidth()=>Math.Max(1,(history.Width-D(170))/Math.Max(4,owned.Count));
        private void DrawOwned(Graphics g)
        {
            Write(g,(preview?"试配 ":"已选 ")+owned.Count,new Rectangle(D(14),0,D(60),history.Height),Gold,14,true);
            if (owned.Count==0) Write(g,"记录已选后，查看组合与出装提示",new Rectangle(D(78),0,history.Width-D(170),history.Height),Soft,13);
            int w=ChipWidth();
            for(int i=0;i<owned.Count;i++)
            {
                Fill(g,Stroke,new Rectangle(D(78)+i*w,D(5),w-D(5),D(30)));
                Write(g,"×  "+NameOf(owned[i]),new Rectangle(D(85)+i*w,0,w-D(16),history.Height),recognized.Contains(owned[i])?Gold:Mint,13,true);
            }
        }
        private void DrawRow(Graphics g,int i,Rectangle r,bool hover)
        {
            string title,desc;
            Color tone=Soft;
            double win,pick;
            int count;
            string action;
            if (category==0)
            {
                var a=filtered[i];
                title=NameOf(a.Id)+"    "+a.Tier; desc=a.Hint; tone=Rarity(names[a.Id].Rarity);
                if(Book.Variant(a.Id)!="") desc=Book.Variant(a.Id)+"   ·   "+desc;
                win=a.Win; pick=a.Pick; count=a.Count;
                action=preview?(owned.Contains(a.Id)?"撤销试配":"加入试配"):owned.Contains(a.Id)?"撤销已选":"确认已选";
                if (cards.Contains(a.Id)) { Fill(g,Selected,r); title="✓  "+title; }
                else if (hover) Fill(g,Hot,r);
            }
            else if(category==1)
            {
                var p=pairs[i]; title=NameOf(p.First); desc="＋ "+NameOf(p.Second);
                win=p.Win; pick=p.Pick; count=p.Count; action="对比";
                tone=owned.Contains(p.First)||owned.Contains(p.Second)?Mint:Gold;
                if (hover) Fill(g,Hot,r);
            }
            else
            {
                var a=routes[i]; title=a.Name+(string.IsNullOrEmpty(a.MatchedStyle)?"":"  ·  "+a.MatchedStyle); desc=a.Items; win=a.Win; pick=a.Pick; count=a.Count;
                action="详情"; tone=Gold;
                if (hover) Fill(g,Hot,r);
            }
            Gem(g,new Rectangle(D(16),r.Y+D(20),D(15),D(19)),tone);
            int end=r.Width-D(345);
            string rank=category==0?RankOf(filtered[i]):null;
            int titleWidth=end-D(53)-(rank==null?0:D(70));
            int font=rank!=null && TextRenderer.MeasureText(g,title,Face(15,true),Size.Empty,TextFormatFlags.NoPadding).Width>titleWidth?13:15;
            Write(g,title,new Rectangle(D(44),r.Y+D(5),titleWidth,D(25)),tone,font,true);
            if(rank!=null)Write(g,rank,new Rectangle(end-D(82),r.Y+D(5),D(64),D(25)),tone,14,true,true);
            Write(g,desc,new Rectangle(D(44),r.Y+D(30),end-D(53),D(23)),Soft,13);
            if (count>0)
            {
                var comparison=category==0?HeroComparison.For(Hero,filtered[i]):null;
                int y=r.Y+(comparison==null?0:D(4)), height=comparison==null?r.Height:D(25);
                Write(g,Rate(win),new Rectangle(end,y,D(66),height),Mint,15,true);
                Write(g,Rate(pick),new Rectangle(end+D(68),y,D(68),height),Ink.Text);
                Write(g,Sample(count),new Rectangle(end+D(137),y,D(126),height),count<1000?Gold:Soft,13);
                if(comparison!=null)
                    Write(g,comparison.Detail,new Rectangle(end,r.Y+D(30),D(260),D(23)),ContrastColor(comparison,count),13);
            }
            else Write(g,"本轮暂无样本",new Rectangle(end,r.Y,D(245),r.Height),Soft,13);
            Write(g,action,new Rectangle(r.Width-D(76),r.Y,D(74),r.Height),Mint,13,true);
        }
    }
}
