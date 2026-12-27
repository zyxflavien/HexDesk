using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    internal sealed partial class Desk : Form
    {
        private readonly QueryPane query=new QueryPane();
        private readonly ReviewPanel review=new ReviewPanel();
        private readonly ArsenalPanel arsenal=new ArsenalPanel();
        private readonly ToolsPanel tools=new ToolsPanel();
        private readonly Control[] pages;
        private readonly Button[] nav=new Button[4];
        private readonly Button[] zoom=new Button[3];
        private int zoomChoice=1;
        private readonly ArsenalData planData;
        private readonly GearPanel equipment;
        private readonly List<int> bought=new List<int>();
        private int focus;
        private GearPlan plan,presentedPlan;
        private ComboRow[] combos=new ComboRow[0];
        private string planKey="";
        private bool presenting;
        private readonly Button recall,state;
        private readonly RoundLedger ledger;
        private IntPtr matchWindow;
        private bool matchEnded;
        private readonly Label status,brand,snapshot;
        private int page=-1;
        private int[] visibleHeroes=new int[0];
        private string benchNote="";

        // Build once in design pixels, before any child field initializer runs.
        private static float BeginDesign()
        {
            float scale=Ink.Scale;
            Ink.Scale=1;
            return scale;
        }
        internal Desk():this(BeginDesign()) {}
        private Desk(float initialScale)
        {
            AutoScaleMode=AutoScaleMode.None;
            Font=Face();
            Text="海斗助手  2.0.5";
            ShowIcon=false;
            BackColor=Night;
            ForeColor=Ink.Text;
            DoubleBuffered=true;
            StartPosition=FormStartPosition.CenterScreen;
            var area=Screen.PrimaryScreen.WorkingArea;
            SuspendLayout();
            brand=Caption(this,"海斗助手",Ink.Text,20,true);
            planData=new ArsenalData(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"arsenal"));
            equipment=new GearPanel(planData);
            home=new LiveHome(planData);
            equipment.ToggleBought+=ToggleItem;
            equipment.ResetBought+=()=>{ if (!presenting) { mutedGear.UnionWith(bought);bought.Clear();PlanChanged("已撤销全部已购记录。"); } };
            equipment.FocusChanged+=value=>{
                if (!presenting && value>=0 && value<=4 && focus!=value) {focus=value;PlanChanged("已更新出装情境。");}
            };
            libraryData=new ArsenalData(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"arsenal"));
            libraryGear=new GearPanel(libraryData);
            ledger=new RoundLedger(query,()=>SwitchPage(1),()=>SwitchPage(0));
            pages=new Control[]{query,equipment,review,tools,basic,arsenal,ledger,home,explorer,timeline,library,libraryGear,settings};
            foreach(var panel in pages)Add(this,panel).Visible=false;
            SetUpShell();
            recall=Btn(this,"按轮补记",()=>SwitchPage(6));
            recall.AccessibleName="按轮补记与随机模式额外卡";
            state=Btn(this,"离线模式",()=>SwitchPage(4));
            status=Caption(this,"",Soft,13);
            snapshot=Caption(this,"公开快照   "+Book.Patch+"    /    "+Book.Date,Gold,13);
            snapshot.TextAlign=ContentAlignment.MiddleRight;
            string[] modes={"90%","自动","110%"};
            for(int i=0;i<zoom.Length;i++)
            {
                int mode=i;
                zoom[i]=Btn(this,modes[i],()=>{zoomChoice=mode;RefreshMonitor(true);});
                zoom[i].AccessibleName="界面缩放 "+modes[i];
            }
            query.Notice+=Say;
            query.RoundChosen+=ChooseRound;
            query.OpenPlan+=()=>SwitchPage(1);
            query.PickNoted+=ledger.Note;
            query.MatchReset+=()=>{
                ForgetSkin();Note(LogEvent.Reset);
                bought.Clear();mutedGear.Clear();hudOffers.Clear();BreakHud();hudNote=hudDetails="";restoreGrace=0;
                focus=0;planKey="";ledger.Reset();previousMatch=null;previousHero=0;
                ClearPortraitIssue();portraitScans=0;portraitNote="";
                matchWindow=target!=null && target.MatchClient?target.Handle:IntPtr.Zero;matchEnded=false;
                ResetRounds();
            };
            query.Changed+=()=> {
                if (!updatingFromScan) { if(query.Confirmed)ForgetSkin();CancelScan();Note(LogEvent.Context,LogReason.Manual); }
                UpdateContext();
                if (page>=0) { RefreshPlan(); SyncPanels(); }
                if(section!=1)Say(ShortContext());
            };


            var box=Add(settings,new Canvas {BackColor=Night});
            settings.SizeChanged+=(s,e)=>box.SetBounds((settings.Width-D(856))/2,Math.Max(0,(settings.Height-D(510))/2),D(856),D(510));
            discoveryButton=new ShellButton("全自动 · 关",ToggleDiscovery){Toggle=()=>discoveryEnabled};
            Put(Caption(box,"高级设置",Ink.Text,19,true),24,5,120,36);
            discoveryButton.AccessibleName="全自动切换选人和对局窗口";
            contextLabel=Caption(box,"",Gold,14,true);
            contextLabel.TextAlign=ContentAlignment.MiddleRight;
            Put(contextLabel,168,7,370,36);
            logSwitch=new ShellButton("实时日志 · 关",ToggleLog){Toggle=()=>log!=null && log.State==LogState.On};
            logSwitch.AccessibleName="实时日志";
            Put(logOpen=Btn(box,"打开日志目录",OpenLogDirectory),701,7,129,34);
            Put(selfSwitch=Btn(box,"自动认英雄",ToggleSelf),24,45,146,32);
            Put(Btn(box,"手选或纠正",CorrectSelf),178,45,118,32);
            Put(retrySelf=Btn(box,"重新识别",RetrySelf),304,45,103,32);
            Put(selfHint=Caption(box,"",Mint,13),418,45,412,32);
            targetLabel=Caption(box,"",Soft,14,true);
            Put(targetLabel,24,79,806,25);
            Put(Btn(box,"刷新列表",Pick),24,107,98,36);
            Add(box,sources);
            sources.DropDownStyle=ComboBoxStyle.DropDownList;
            sources.AccessibleName="选择可见目标窗口";
            sources.Font=Face(15); sources.BackColor=Stroke; sources.ForeColor=Ink.Text; sources.FlatStyle=FlatStyle.Flat;
            sources.DrawMode=DrawMode.OwnerDrawFixed;
            sources.ItemHeight=D(26);
            sources.DrawItem+=(s,e)=> {
                DrawTarget(e.Graphics,e.Bounds,e.Index,(e.State & DrawItemState.Selected)!=0);
                e.DrawFocusRectangle();
            };
            Put(sources,132,110,402,32);
            sources.DropDownWidth=D(530);
            Put(Btn(box,"手动绑定",()=>BindSelected(false)),544,107,106,36);
            var start=Btn(box,"绑定并开启自动",()=>BindSelected(true));
            start.ForeColor=Night; start.BackColor=Mint;
            start.FlatAppearance.MouseOverBackColor=Gold; start.FlatAppearance.MouseDownBackColor=Soft;
            Put(start,660,107,170,36);
            keyLabel=Caption(box,"",Soft,13);
            Put(keyLabel,24,144,587,25);
            Put(pickSwitch=Btn(box,"快捷记卡 · 关",TogglePickKeys),616,144,214,25);
            pickSwitch.Font=Face(13,true);
            Put(Btn(box,"识别一次",RequestOnce),24,171,148,34);
            Put(autoButton=Btn(box,"开启自动",ToggleAuto),185,171,148,34);
            Put(speed=Btn(box,"间隔 2.5 秒",Cycle),346,171,148,34);
            Put(showOverlay=Btn(box,"浮窗  ·  开",ToggleOverlay),507,171,148,34);
            Put(Btn(box,"停止并解绑",()=>Stop("已停止，热键已释放，本次诊断已清空。")),668,171,162,34);
            Put(follow=Btn(box,"自动轮次",()=>SetFollow(true)),24,212,103,34);
            Put(fixedRound=Btn(box,"手动固定",()=>SetFollow(false)),133,212,103,34);
            for(int i=0;i<5;i++)
            {
                int round=i;
                Put(roundButtons[i]=Btn(box,i==0?"全轮":"第 "+i+" 轮",()=>ChooseRound(round)),249+74*i,212,69,34);
            }
            Put(Caption(box,"点数字设起点或纠正轮次",Soft,13),630,212,200,34);
            Put(roundHint=Caption(box,"",Gold,13),24,248,806,23);
            resultLabel=Caption(box,"",Mint,14,true);
            Put(resultLabel,24,271,806,40);
            var diagnostics=Add(box,new Canvas { BackColor=Ink.Panel });
            Put(diagnostics,24,314,806,123);
            Put(Caption(diagnostics,"本次绑定",Ink.Text,15,true),14,4,125,28);
            Put(lastRecognized=Caption(diagnostics,"",Ink.Text,13),126,4,382,28);
            Put(logStatus=Caption(diagnostics,"计数解绑清空",Soft,13),510,4,140,28);
            Put(matchButton=Btn(diagnostics,"查看匹配度",ToggleMatches),650,4,142,28);
            Put(countLabel=Caption(diagnostics,"",Soft,13),14,32,776,26);
            Put(recentManual=Caption(diagnostics,"",Gold,14),14,59,776,28);
            Put(recentAuto=Caption(diagnostics,"",Mint,14),14,87,776,28);
            matchPanel=Add(diagnostics,new Canvas {BackColor=Ink.Panel,Visible=false});
            Put(matchPanel,0,33,806,88);
            Put(matchCaption=Caption(matchPanel,"",Soft,13),14,0,778,25);
            for(int i=0;i<4;i++)
                Put(matchScores[i]=Caption(matchPanel,"",Mint,13),14+i%2*394,26+i/2*28,387,27);
            matchPanel.BringToFront();
            Put(Btn(box,"演示三选一",Demo),24,439,130,28);
            Put(nextGame=Btn(box,"连续对局 · 开",ToggleNextGame),164,439,150,28);
            Put(restore=Btn(box,"重连恢复上局",RestorePrevious),323,439,140,28);
            Put(hudSwitch=Btn(box,"底部识别 · 开",ToggleHud),473,439,145,28);
            Put(hudHint=Caption(box,"",Gold,13),627,438,203,31);
            Put(Btn(box,"打开模拟卡面",Simulate),24,470,188,36);
            Put(Btn(box,"导入本地图片",Import),229,470,188,36);
            Put(Btn(box,"检查系统支持",CheckSystem),434,470,188,36);
            Put(Btn(box,"查看帮助",HelpText),639,470,191,36);
            RefreshPlan();
            SetUpPreferences();
            SwitchPage(7);
            Stop("切回英雄联盟即可查看本局。");
            foreach(Control child in Controls) Remember(child,child==review || child==tools,false);
            preferredScale=initialScale;
            Ink.Scale=initialScale;
            MinimumSize=SizeFromClientSize(new Size(D(948),D(668)));
            ClientSize=new Size(Math.Min(area.Width-34,D(1260)),Math.Min(area.Height-68,D(820)));
            Resize+=(s,e)=>Arrange();
            Arrange(true);
            ResumeLayout(true);
        }

        private void DrawTarget(Graphics g,Rectangle bounds,int index,bool selected)
        {
            bool valid=index>=0 && index<sources.Items.Count;
            string name=valid?sources.Items[index].ToString():"请选择目标窗口";
            Fill(g,selected?Selected:Stroke,bounds);
            bounds.Inflate(-D(6),0);
            Write(g,name,bounds,!valid?Soft:selected?Mint:Ink.Text,14);
        }
        private void Cycle()
        {
            interval=interval==2500?4000:interval==4000?1500:2500;
            speed.Text="间隔 "+(interval/1000.0).ToString("0.#")+" 秒";
        }
        private void ToggleOverlay()
        {
            show=!show;
            if (!show) HideOverlay(LogReason.Hidden);
            else Note(LogEvent.Overlay,LogReason.Manual);
            showOverlay.Text="浮窗  ·  "+(show?"开":"关");
            State(show?"浮窗已开启，下一次可靠识别后显示。":"浮窗已关闭，监测模式保持不变。");
        }
        private void HelpText()
        {
            try
            {
                var area=Screen.FromControl(this).WorkingArea;
                using (var dialog=new Form { Text="海斗助手  /  本地帮助",StartPosition=FormStartPosition.CenterParent,
                    Width=Math.Min(area.Width,D(800)),Height=Math.Min(area.Height,D(580)),MinimizeBox=false })
                {
                    Add(dialog,new RichTextBox {Dock=DockStyle.Fill,ReadOnly=true,DetectUrls=false,BackColor=Ink.Panel,ForeColor=Ink.Text,
                        BorderStyle=BorderStyle.None,Font=Face(15),Text=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"README.md"))});
                    dialog.ShowDialog(this);
                }
            }
            catch (IOException) { State("未找到同目录的 README.md，请确认完整解压。"); }
        }
        private void Demo()
        {
            if (!AllowOffline()) return;
            Stop("演示模式");
            query.ResetMatch(false);
            var scene=VisionService.Demo(query.Hero.Id);
            query.ApplyScene(scene);
            SwitchPage(0);
            Say(scene.Status+"    ·    未捕获窗口");
        }
        // Keep these exception sets in sync with GearPlanner.Incompatible.
        private static bool Incompatible(int a,int b,int[] held)
        {
            if (a==b || GearCatalog.Boots(a) && GearCatalog.Boots(b)) return true;
            if (held.Contains(1361) && (a==3068 || a==6664) && (b==3068 || b==6664)) return false;
            if (held.Contains(2141) && Hydra(a) && Hydra(b)) return false;
            return GearCatalog.Conflict(a,b) || GearCatalog.Conflict(b,a);
        }
        private static bool Hydra(int id) { return id==3748 || id==3074 || id==6698; }
        private void ToggleItem(int id)
        {
            if (presenting || id<=0 || string.IsNullOrEmpty(GearCatalog.Name(id))) return;
            if (bought.Remove(id)) { mutedGear.Add(id);PlanChanged("已撤销记录  "+GearCatalog.Name(id)+"    ·    不会操作游戏装备"); return; }
            if (bought.Count>=6) { Say("已购达到六件。先撤销误记，再添加新装备。");return; }
            int[] held=query.Owned;
            int conflict=bought.FirstOrDefault(x=>Incompatible(x,id,held));
            if (conflict>0) { Say("与已记的「"+GearCatalog.Name(conflict)+"」互斥，请先核对已购。");return; }
            mutedGear.Remove(id);bought.Add(id);
            PlanChanged("已记录第 "+bought.Count+" 件  "+GearCatalog.Name(id)+"    ·    仅作本局规划");
        }
        private void PlanChanged(string text)
        {
            CancelScan();
            FollowStatus();
            RefreshPlan();
            SyncPanels();
            Say(text);
        }
        private void RefreshPlan()
        {
            int hero=query.Hero.Id;
            int[] held=query.Owned;
            string key=hero+"|"+string.Join(",",held)+"|"+string.Join(",",bought)+"|"+focus;
            if (key==planKey) return;
            var fresh=GearPlanner.Build(planData,hero,held,bought.ToArray(),focus);
            // Removing a quest may invalidate earlier purchases. Never silently lose
            // a ledger entry or suggest a free slot that is actually occupied.
            if (!fresh.Steps.Where(s=>s.Bought).Select(s=>s.Id).SequenceEqual(bought))
            {
                int first=held.Contains(3081)?bought.FirstOrDefault(id=>GearCatalog.Legendary(id) && !GearCatalog.Boots(id)):0;
                const string reason="已购装备存在冲突。请核对任务卡，或点装备撤销误记。";
                fresh=new GearPlan { Cards=fresh.Cards, Summary="已购记录待核对", Next="请核对已购",
                    Reason=reason, Warning="已购记录保留，暂停推荐。请核对后撤销误记。",
                    Steps=bought.Select(id=>new GearStep { Id=id, Name=GearCatalog.Name(id), Bought=true,
                        Locked=id==first, Stage="已购", Reason=reason }).ToArray() };
            }
            var pairs=ComboGuide.Build(hero,held);
            // The compact overlay cannot always fit cross-hero attribution.
            plan=fresh;combos=pairs.Where(c=>!c.Detail.Contains("其他英雄参考")).ToArray();
            query.ShowLinks(pairs,fresh);
            overlay.SetPlan(planData,fresh,combos);
            planKey=key;
        }
        private void RecordOffer(Scene scene)
        {
            // Only confirmed full offers from the currently authorised match
            // may help disambiguate icon evidence. Never reuse imported history.
            if(hudTrusted && automatic)hudOffers.UnionWith(scene.Cards.Select(c=>c.Id));
            bool verifying=Tracking && deferRound;
            if(ledger.Record(verifying?0:query.Round,scene.Cards.Select(c=>c.Id).ToArray(),
                verifying,clock.ElapsedMilliseconds)) SyncLedger();
        }
        private void SyncLedger()
        {
            int pending=ledger.Pending;
            recall.Text=pending>0?"按轮补记 "+pending+"轮":"按轮补记";
            recall.AccessibleDescription=pending+" 轮待补记，点实际获得的卡名确认。";
            Mark(recall,page==6);
            if(pending>0) {recall.ForeColor=Night;recall.BackColor=Gold;}
            else if(page!=6) recall.ForeColor=Gold;
            if(page==6) ledger.Sync();
        }
        private void SyncPanels()
        {
            SyncLedger();
            if (page==1 && !presenting && plan!=presentedPlan)
            {
                presenting=true;
                try { equipment.Present(query.Hero.Id,query.Owned,plan,focus); presentedPlan=plan; }
                finally { presenting=false; }
            }
            if (page==5) arsenal.Sync(library.Hero.Id,library.Owned);
            UpdateLive();
            if (page==2) review.Sync(query.Hero.Id,query.Owned,visibleHeroes);
        }
        private void SwitchPage(int index) { Navigate(index); }
        private void Say(string s) { status.Text=s; }
        private readonly List<Action> metrics=new List<Action>();
        private float preferredScale;
        private bool layingOut;
        private static Padding Scaled(Padding p) => new Padding(D(p.Left),D(p.Top),D(p.Right),D(p.Bottom));

        // Only static design values are retained. The live controls, selection, text,
        // scroll history and capture handles stay in place during a monitor move.
        private void Remember(Control c,bool tablePage,bool fixedBounds)
        {
            if(c==arsenal) return; // owns its fonts
            var f=c.Font;
            int size=(int)Math.Round(f.Unit==GraphicsUnit.Pixel?f.Size:f.SizeInPoints*96/72);
            bool bold=f.Bold;
            var bounds=c.Bounds;
            var padding=c.Padding;
            var margin=c.Margin;
            var min=c.MinimumSize;
            metrics.Add(()=>{
                c.Font=Face(size,bold);
                if(fixedBounds) Put(c,bounds.Left,bounds.Top,bounds.Width,bounds.Height);
                if(tablePage)
                {
                    c.Padding=Scaled(padding); c.Margin=Scaled(margin);
                    if(!min.IsEmpty) c.MinimumSize=new Size(D(min.Width),D(min.Height));
                }
                if(c is Rail) c.Width=D(12);
            });
            if(c is Rows rows)
            {
                int height=rows.HeightPerRow;
                metrics.Add(()=>rows.HeightPerRow=D(height));
            }
            if(c is TableLayoutPanel table)
                foreach(RowStyle row in table.RowStyles)
                    if(row.SizeType==SizeType.Absolute)
                    {
                        int height=(int)row.Height;
                        metrics.Add(()=>row.Height=D(height));
                    }
            if(c is ComboBox combo && combo.DrawMode==DrawMode.OwnerDrawFixed)
                metrics.Add(()=>combo.ItemHeight=D(combo==sources?26:22));
            if(c is ListBox list && list.DrawMode==DrawMode.OwnerDrawFixed)
                metrics.Add(()=>list.ItemHeight=D(36));
            if(c is DataGridView grid)
            {
                var cell=grid.DefaultCellStyle.Padding;
                var header=grid.ColumnHeadersDefaultCellStyle.Padding;
                var first=grid.Columns[0].DefaultCellStyle.Padding;
                metrics.Add(()=>{
                    grid.DefaultCellStyle.Padding=Scaled(cell);
                    grid.ColumnHeadersDefaultCellStyle.Padding=Scaled(header);
                    grid.Columns[0].DefaultCellStyle.Padding=Scaled(first);
                    grid.ColumnHeadersHeight=D(32); grid.RowTemplate.Height=D(34);
                    foreach(DataGridViewRow row in grid.Rows) row.Height=D(34);
                });
                return;
            }
            if(c is TextBoxBase || c is ListControl || c is UpDownBase) return;
            foreach(Control child in c.Controls) Remember(child,tablePage,fixedBounds || c.Parent==settings || c==preferences);
        }
        private Rectangle lastWork;
        private int lastDpi;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);
        private void RefreshMonitor(bool force)
        {
            if(layingOut || !TopLevel || !IsHandleCreated || IsDisposed || WindowState==FormWindowState.Minimized) return;
            var work=Screen.FromHandle(Handle).WorkingArea;
            int dpi=DeviceDpi;
            try { int value=(int)GetDpiForWindow(Handle); if(value>=72) dpi=value; }
            catch(EntryPointNotFoundException) {}
            if(force || work!=lastWork || lastDpi!=dpi) ApplyMonitor(dpi,work,Bounds);
        }
        private float FitScale(int dpi,Size work)
        {
            float limit=Math.Min((work.Width-48)/950f,(work.Height-100)/670f);
            float automatic=Math.Min(dpi/96f,limit);
            float requested=automatic*(zoomChoice==0?.9f:zoomChoice==2?1.1f:1f);
            return Math.Max(.65f,Math.Min(requested,limit));
        }
        private static Rectangle Within(Rectangle r,Rectangle work)
        {
            r.Width=Math.Min(r.Width,work.Width);r.Height=Math.Min(r.Height,work.Height);
            r.X=Math.Max(work.Left,Math.Min(r.X,work.Right-r.Width));
            r.Y=Math.Max(work.Top,Math.Min(r.Y,work.Bottom-r.Height));
            return r;
        }
        private void ApplyMonitor(int dpi,Rectangle work,Rectangle suggested)
        {
            lastWork=work;lastDpi=dpi;
            preferredScale=FitScale(dpi,work.Size);
            layingOut=true;
            try
            {
                MinimumSize=Size.Empty;
                MinimumSize=SizeFromClientSize(new Size((int)Math.Ceiling(948*preferredScale),(int)Math.Ceiling(668*preferredScale)));
                if(suggested.Width>0 && suggested.Height>0 && WindowState==FormWindowState.Normal)
                {
                    suggested.Width=Math.Max(MinimumSize.Width,suggested.Width);
                    suggested.Height=Math.Max(MinimumSize.Height,suggested.Height);
                    Bounds=Within(suggested,work);
                }
            }
            finally { layingOut=false; }
            Arrange(true);
        }
        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            // Form.Scale would multiply already scaled controls and fonts.
            base.OnDpiChanged(e);
            e.Cancel=true;
        }
        private void Arrange(bool force=false)
        {
            if (layingOut || WindowState==FormWindowState.Minimized || ClientSize.Width<1 || ClientSize.Height<1) return;
            layingOut=true;
            float fit=Math.Min(preferredScale,Math.Min(ClientSize.Width/948f,ClientSize.Height/668f));
            float scale=Math.Max(.65f,fit);
            bool changed=force || Math.Abs(scale-Ink.Scale)>.0001f;
            Ink.Scale=scale;
            int w=Units(ClientSize.Width),h=Units(ClientSize.Height);
            SuspendLayout();
            try
            {
                if(changed)
                {
                    Font=Face();
                    foreach(var apply in metrics) apply();
                    sources.DropDownWidth=D(530);
                }
                PlaceShell(w,h);
                for(int i=0;i<3;i++){zoom[i].Font=Face(14,true);Mark(zoom[i],i==zoomChoice);}
                if(changed)
                {
                    query.Arrange();library.Arrange();libraryGear.Arrange();
                    home.Arrange();timeline.Arrange();explorer.Arrange();
                    ledger.Arrange();
                    equipment.Arrange();
                    arsenal.FitLayout();
                    settings.Controls[0].SetBounds((settings.Width-D(856))/2,Math.Max(0,(settings.Height-D(510))/2),D(856),D(510));
                    Invalidate(true);
                }
            }
            finally { layingOut=false; ResumeLayout(true); }
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((page==0 || page==10) && keyData==Keys.OemQuestion) { (page==0?query:library).FocusSearch(); return true; }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); if(TopLevel) { RefreshMonitor(true); StartMonitoringUI(); } }
        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); RefreshMonitor(false); }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            closing=true;
            timer.Stop();
            Stop("已停止");
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if(log!=null) { Note(LogEvent.Exit);log.Dispose();log=null; }
                if(borderRequested){borderRequested=false;borderMode(0);}
                timer.Dispose();overlay.Dispose();follower.Clear();
            }
            base.Dispose(disposing);
            if (disposing && planData!=null) planData.Dispose();
            if (disposing && libraryData!=null) libraryData.Dispose();
        }
    }
}
