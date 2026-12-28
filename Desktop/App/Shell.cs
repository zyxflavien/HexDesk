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
    internal sealed class ShellButton:Button
    {
        internal bool Active;
        internal Func<bool> Toggle;
        internal bool Gear;
        internal bool Primary;
        private bool hot;
        internal ShellButton(string text,Action click)
        {
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
            Text=text;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;UseMnemonic=false;
            BackColor=Night;ForeColor=Soft;Font=Face(14,true);Cursor=Cursors.Hand;
            Click+=(s,e)=>click();
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;var rect=ClientRectangle;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int y=Height/2;
            if(Toggle!=null)
            {
                g.Clear(Ink.Panel);
                bool on=Toggle();
                int left=Width-D(48),r=D(10);
                using(var b=new SolidBrush(!Enabled?Stroke:on?Mint:hot?Soft:C(0x465970)))
                {
                    g.FillRectangle(b,left+r,y-r,D(22),2*r);
                    g.FillEllipse(b,left,y-r,2*r,2*r);
                    g.FillEllipse(b,left+D(22),y-r,2*r,2*r);
                }
                using(var knob=new SolidBrush(on?Night:Ink.Text))
                    g.FillEllipse(knob,left+(on?D(25):D(3)),y-r+D(3),2*(r-D(3)),2*(r-D(3)));
                var label=Text.Split('·').Last().Trim();
                Write(g,label,new Rectangle(0,0,left-D(10),Height),!Enabled?Soft:on?Mint:Soft,14,true,true);
            }
            else
            {
                g.Clear(!Enabled?Ink.Panel:hot?Hot:Active && !Primary?Selected:Night);
                var tone=!Enabled?C(0x788CA7):Active?Mint:hot?Ink.Text:Soft;
                if(Gear)
                {
                    int cx=D(20);
                    using(var pen=new Pen(tone,Math.Max(1,D(2))))
                    {
                        g.DrawEllipse(pen,cx-D(7),y-D(7),D(14),D(14));
                        g.DrawEllipse(pen,cx-D(2),y-D(2),D(4),D(4));
                        for(int i=0;i<8;i++)
                        {
                            double a=i*Math.PI/4;
                            g.DrawLine(pen,cx+(float)Math.Cos(a)*D(7),y+(float)Math.Sin(a)*D(7),
                                cx+(float)Math.Cos(a)*D(10),y+(float)Math.Sin(a)*D(10));
                        }
                    }
                    rect.X+=D(22);rect.Width-=D(22);
                }
                TextRenderer.DrawText(g,Text,Face(Primary?16:14,Active || Primary),rect,tone,
                    TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.SingleLine);
                if(Active && Primary)Fill(g,Mint,new Rectangle(D(18),Height-D(3),Width-2*D(18),D(3)));
            }
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-2,-2),Soft,Night);
        }
    }

    internal sealed partial class Desk
    {
        private readonly LiveHome home;
        private readonly AugmentExplorer explorer=new AugmentExplorer();
        private readonly TimelinePage timeline=new TimelinePage();
        private readonly QueryPane library=new QueryPane(true);
        private readonly GearPanel libraryGear;
        private readonly ArsenalData libraryData;
        private readonly List<int> previewItems=new List<int>();
        private int previewFocus;
        private bool preparingPreview;
        private readonly Canvas basic=new Canvas{BackColor=Night};
        private readonly Canvas preferences=new Canvas{BackColor=Night};
        private readonly Dictionary<int,ShellButton> sub=new Dictionary<int,ShellButton>();
        private readonly int[][] sections={new[]{7,0,1,6,3},new[]{10,8,11,5},new[]{13,9,2},new[]{4,12}};
        private int section;
        private Button pauseButton,advancedButton;
        private Label prefStatus,prefHint,logHint;
        private LogState? lastHintState;
        private string liveStage="",lastHome="";
        private int[] provisional=Array.Empty<int>();
        private bool freshStart=true;
        private bool IsPaused => target!=null?!automatic:!discover && !waiting;
        private string Stage()
        {
            if(IsPaused)return freshStart?"未开始":"已暂停";
            if(waiting)return "等待下一局";
            if(target==null)return discover?"等待游戏":"待机";
            if(liveStage.Length>0)return liveStage;
            if(!inFront)return "等待前台";
            return managedStage==1?"等待选人":target.MatchClient?"对局中":"识别中";
        }
        private void UpdateLive()
        {
            if(page<0 || closing)return;
            string stage=Stage();
            if(page==7)
            {
                int[] seen=liveStage=="选人" && target!=null?visibleHeroes:Array.Empty<int>();
                bool prior=matchEnded || waiting || managedStage==1;
                bool identified=!prior && query.Confirmed;
                var compared=prior?Array.Empty<int>():!identified && liveStage=="选卡"?provisional:query.Compared;
                bool offerPane=liveStage!="选人" && !(inFront && liveStage=="选卡");
                string key=offers.Revision+"|"+offerPane+"|"+stage+"|"+DraftStatus+"|"+HomeInventory+"|"+PortraitHelp+"|"+identified+"|"+prior+"|"+query.Hero.Id+"|"+query.Round+"|"+IsPaused+"|"+discoveryEnabled+"|"+
                    planKey+"|"+string.Join(",",compared)+"|"+string.Join(",",seen)+"|"+string.Join(",",query.Owned);
                if(lastHome!=key)
                {
                    home.Offers(offerPane?offers.Rows:Array.Empty<int[]>(),offerPane?offers.Verified:Array.Empty<bool>(),query.Owned);
                    home.Present(identified?query.Hero:null,identified,stage,prior?0:query.Round,prior?Array.Empty<int>():query.Owned,
                        compared,identified?plan:null,seen,IsPaused,PortraitHelp,HomeInventory,DraftStatus,
                        target!=null || discoveryEnabled,freshStart);
                    lastHome=key;
                }
            }
            if(prefStatus==null)return;
            prefStatus.Text=stage;
            prefStatus.ForeColor=IsPaused?Gold:Mint;
            prefHint.Text=waiting?"等待下一局，当前没有采集画面。":target==null?
                (discover?"切回英雄联盟即可，选人和进入对局会自动接上。":discoveryEnabled?(freshStart?"点击右侧按钮，自动连接前台游戏。":"暂停期间不查看游戏窗口，恢复后继续。"):"打开全自动，或在「识别与排障」中手动连接。"):
                !automatic?"已暂停识别，保留当前窗口和本局记录。":managedStage==1?"已接上选人客户端。进入游戏后会自动切换。":
                managedStage==2?"已接上对局。切到其他应用时暂停识别。":"当前使用手动指定的窗口，助手不会主动更换。";
            pauseButton.Text=IsPaused?(freshStart?"开始识别":"恢复识别"):"暂停识别";
            pauseButton.Enabled=target!=null || discoveryEnabled || waiting;
            lastHintState=log?.State;
            logHint.Text=log==null?"默认关闭。开启后可以在复盘查看时间线。":
                log.State==LogState.WriteFailed || log.State==LogState.SettingFailed?"记录暂停了。点右侧重试关闭，再检查磁盘权限。":
                log.State==LogState.On?"仅保存在本机，不含截图、聊天和账号。可在复盘查看。":"默认关闭。开启后记录识别结果，重启也会保留开关。";
        }
        private ShellButton borderSwitch;
        private Label borderHint;
        private int borderState;
        private bool borderRequested;
        private long borderCheck;
        private Func<int,int> borderMode=CaptureService.BorderMode;
        private string borderOff;
        private bool preferBorderless=true, borderAttempted, borderUnsaved;
        private void ReadBorderPreference(string settings)
        {
            borderOff=Path.Combine(settings,"Border.off");
            try { File.GetAttributes(borderOff); preferBorderless=false; }
            catch(FileNotFoundException) { preferBorderless=true; }
            catch(DirectoryNotFoundException) { preferBorderless=true; }
            catch(Exception) { preferBorderless=false; borderUnsaved=true; }
            ApplyBorder(0);
        }
        // Only a deliberate Start (or enabling the option during recognition)
        // may ask Windows. Never retry a refusal on a timer or game handoff.
        private void StartRecognition()
        {
            freshStart=false;
            if(!preferBorderless || borderAttempted || borderOff==null)return;
            borderAttempted=true;
            ApplyBorder(borderMode(1));
        }
        private void ToggleBorder()
        {
            preferBorderless=!preferBorderless;
            borderAttempted=false;
            borderUnsaved=false;
            try
            {
                if(preferBorderless) File.Delete(borderOff);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(borderOff));
                    using(File.Open(borderOff,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read)){}
                }
            }
            catch(Exception) { borderUnsaved=true; }
            if(!preferBorderless && borderRequested) borderMode(0);
            ApplyBorder(0);
            if(preferBorderless && !IsPaused) StartRecognition();
        }
        private void PollBorder()
        {
            if(!borderRequested || clock.ElapsedMilliseconds<borderCheck)return;
            int code=borderMode(2);
            if(code==borderState) borderCheck=clock.ElapsedMilliseconds+(code==2?250:1800);
            else ApplyBorder(code);
        }
        private void ApplyBorder(int code)
        {
            borderCheck=clock.ElapsedMilliseconds+(code==2?250:1800);
            borderState=code;
            borderRequested=code==1 || code==2;
            borderSwitch.Text="隐藏捕获黄框 · "+(!preferBorderless?"关":code==2?"申请中":code<0?"未生效":"开");
            string status;
            switch(code)
            {
                case 0:status=!preferBorderless?"使用 Windows 默认边框。":
                    borderAttempted?"系统未启用无框，保留黄框。":"待授权。开始识别时可能需要同意 Windows 提示。";break;
                case 1:status="已获授权，无框请求已生效。实际显示由 Windows 决定。";break;
                case 2:status="等待 Windows 授权。关闭开关可取消隐藏。";break;
                case -1:status="当前系统不支持隐藏黄框，仍可正常识别。";break;
                case -2:status="未获授权，保留黄框。关闭后重新开启可重试。";break;
                case -3:status="系统要求应用包权限，当前版本无法隐藏黄框。";break;
                default:status="未能确认边框权限，请关闭后重新开启。";break;
            }
            borderHint.Text=status+(borderUnsaved?"  设置未保存。":"");
            borderHint.ForeColor=code<0 || borderUnsaved?Gold:Soft;
            borderSwitch.AccessibleDescription=borderHint.Text;
            borderSwitch.Invalidate();
        }
        private void PauseFromHome()
        {
            if(waiting){Stop("已取消等待。");return;}
            if(target==null && !discoveryEnabled){SwitchPage(4);return;}
            ToggleAuto();
        }
        private void BrowseHero(int id)
        {
            if(!Book.Heroes.Any(x=>x.Id==id))return;
            library.BrowseHero(id);
            SwitchPage(10);
        }
        private void PlanPreview()
        {
            if(preparingPreview)return;
            preparingPreview=true;
            try
            {
                var ids=library.Owned;
                int id=library.Hero.Id;
                var preview=GearPlanner.Build(libraryData,id,ids,previewItems.ToArray(),previewFocus);
                if(!preview.Steps.Where(s=>s.Bought).Select(s=>s.Id).SequenceEqual(previewItems))
                {
                    previewItems.Clear();
                    preview=GearPlanner.Build(libraryData,id,ids,Array.Empty<int>(),previewFocus);
                }
                library.ShowLinks(ComboGuide.Build(id,ids),preview);
                libraryGear.Present(id,ids,preview,previewFocus);
            }
            finally{preparingPreview=false;}
        }
        private void PreviewItem(int id)
        {
            if(preparingPreview || id<=0 || string.IsNullOrEmpty(GearCatalog.Name(id)))return;
            if(!previewItems.Remove(id))
            {
                if(previewItems.Count>=6 || previewItems.Any(x=>Incompatible(x,id,library.Owned)))
                { Say("试配已满或装备互斥，请先撤销一件。");return; }
                previewItems.Add(id);
            }
            PlanPreview();Say("已更新试配，不影响本局。");
        }
        private void SetUpShell()
        {
            string[] names={"本局","查资料","复盘","设置"};
            for(int i=0;i<nav.Length;i++)
            {
                int n=i;
                nav[i]=Add(this,new ShellButton(names[i],()=>SwitchPage(sections[n][0])){Primary=i!=3,Gear=i==3});
            }
            string[] titles={"本局卡片","本局出装","选人与记录","对局工具","常用设置","装备图鉴","按轮补记","本局概览","查海克斯","时间线","英雄与海克斯","出装试配","识别与排障","自动复盘"};
            foreach(int n in sections.SelectMany(x=>x))
                sub[n]=Add(this,new ShellButton(titles[n],()=>SwitchPage(n)));
            home.Navigate+=n=>{
                if(n==0 && !query.Confirmed)CorrectSelf();
                else SwitchPage(n);
            };
            home.MarkChoice+=(batch,id,wasHeld)=>{
                if(page!=7 || !offers.Contains(batch,id) || query.Owned.Contains(id)!=wasHeld)return;
                query.ToggleOwned(id);
            };
            home.TogglePause+=PauseFromHome;
            explorer.HeroRequested+=id=>{
                int round=explorer.SelectedRound;
                BrowseHero(id);
                if(library.Hero.Id==id && library.Round!=round)library.SetRound(round);
            };
            review.HeroRequested+=BrowseHero;
            library.MatchReset+=()=>{previewItems.Clear();previewFocus=0;};
            library.Changed+=PlanPreview;
            library.OpenPlan+=()=>SwitchPage(11);
            library.Notice+=msg=>Say("试配  ·  "+msg);
            libraryGear.ToggleBought+=PreviewItem;
            libraryGear.ResetBought+=()=>{if(!preparingPreview){previewItems.Clear();PlanPreview();}};
            libraryGear.FocusChanged+=v=>{if(!preparingPreview && v>=0 && v<=4){previewFocus=v;PlanPreview();}};
            PlanPreview();
            Paint+=(s,e)=>{
                var g=e.Graphics;
                g.SmoothingMode=SmoothingMode.AntiAlias;
                Fill(g,Stroke,new Rectangle(0,D(58),Width,Math.Max(1,D(1))));
                using(var p=new Pen(Mint,D(3)){LineJoin=LineJoin.Round})
                {
                    g.DrawPolygon(p,new[]{new Point(D(37),D(12)),new Point(D(52),D(20)),new Point(D(52),D(37)),
                        new Point(D(37),D(46)),new Point(D(22),D(37)),new Point(D(22),D(20))});
                    g.DrawLines(p,new[]{new Point(D(23),D(32)),new Point(D(33),D(27)),new Point(D(41),D(32)),new Point(D(51),D(26))});
                }
                Fill(g,Gold,new Rectangle(D(35),D(19),D(5),D(5)));
                Write(g,"2.1.12",new Rectangle(D(162),D(10),D(78),D(38)),Gold,13,true);
            };
        }
        private void SetUpPreferences()
        {
            Add(basic,preferences);
            basic.SizeChanged+=(s,e)=>FitPreferences();
            void LabelAt(string text,int x,int y,int width,int h,Color color,int sz,bool bold)
            {
                Put(Caption(preferences,text,color,sz,bold),x,y,width,h);
            }
            LabelAt("设置",4,0,180,44,Ink.Text,25,true);
            LabelAt("只在游戏位于前台时识别",196,3,548,39,Soft,14,false);
            var active=Add(preferences,new Canvas{BackColor=C(0x102D32)});
            Put(active,0,58,760,88);
            prefStatus=Caption(active,"等待游戏",Mint,18,true);Put(prefStatus,24,10,530,34);
            prefHint=Caption(active,"",Soft,14);Put(prefHint,24,43,550,30);
            pauseButton=Btn(active,"暂停识别",PauseFromHome);Put(pauseButton,597,22,139,44);
            pauseButton.BackColor=Selected;pauseButton.ForeColor=Mint;
            var rows=Add(preferences,new Canvas());
            const int row=46;
            Put(rows,0,150,760,row*7);
            rows.Paint+=(s,e)=>{
                for(int i=1;i<7;i++)Fill(e.Graphics,Stroke,new Rectangle(D(24),D(row*i),rows.Width-D(48),Math.Max(1,D(1))));
            };
            string[] name={"全自动","点击辅助记卡","自动复盘","实时日志","隐藏捕获黄框","自动更新数据","界面大小"};
            string[] desc={"开始识别后，自动连接选人和对局。每次打开助手都先暂停。","","","","","","只调整助手窗口，不改变游戏和浮窗。"};
            for(int i=0;i<name.Length;i++)
            {
                int top=i*row;
                Put(Caption(rows,name[i],Ink.Text,16,true),24,top,320,24);
                var hint=Caption(rows,desc[i],Soft,13);
                Put(hint,24,top+23,i==6?425:575,22);
                if(i==1)clickHint=hint;
                if(i==2)archiveHint=hint;
                if(i==3)logHint=hint;
                if(i==4)borderHint=hint;
                if(i==5)autoHint=hint;
            }
            Add(rows,discoveryButton);Put(discoveryButton,618,2,121,42);
            clickSwitch=Add(rows,new ShellButton("",ToggleClickAssist){Toggle=()=>clickEnabled,AccessibleName="点击辅助记卡"});
            Put(clickSwitch,618,row+2,121,42);
            UpdateClickSetting();
            archiveSwitch=Add(rows,new ShellButton("",ToggleArchive){Toggle=()=>archiveEnabled,AccessibleName="自动复盘"});
            Put(archiveSwitch,618,row*2+2,121,42);
            ArchiveHint();
            Add(rows,logSwitch);Put(logSwitch,618,row*3+2,121,42);
            borderSwitch=new ShellButton("隐藏捕获黄框 · 关",ToggleBorder){Toggle=()=>preferBorderless};
            borderSwitch.AccessibleName="隐藏捕获黄框";
            Add(rows,borderSwitch);Put(borderSwitch,618,row*4+2,121,42);
            ApplyBorder(0);
            autoData=Add(rows,new ShellButton("自动更新数据",ToggleAutoData){Toggle=()=>AkStore.AutoEnabled,AccessibleName="自动更新数据"});
            Put(autoData,618,row*5+2,121,42);
            for(int i=0;i<zoom.Length;i++)
            {
                Add(rows,zoom[i]);
                Put(zoom[i],504+i*78,row*6+4,75,38);
            }
            advancedButton=Btn(preferences,"识别与排障   ›",()=>SwitchPage(12));
            Put(advancedButton,597,476,163,42);advancedButton.ForeColor=Mint;
            LabelAt("浮窗、快捷记卡、手动连接和日志目录",4,476,560,42,Soft,14,false);
            FitPreferences();
        }
        private void FitPreferences()
        {
            Put(preferences,(Units(basic.Width)-760)/2,Math.Max(0,(Units(basic.Height)-520)/2),760,520);
        }
        private void PlaceShell(int w,int h)
        {
            Put(brand,65,6,96,46);
            for(int i=0;i<3;i++)Put(nav[i],237+106*i,0,105,58);
            Put(quickAll,w-388,10,64,38);Put(quickHigh,w-322,10,64,38);
            Put(state,w-252,12,135,34);Put(nav[3],w-108,10,88,38);
            bool subpage=page!=7 && page!=4 && page!=12;
            int y=subpage?104:70;
            foreach(var pair in sub)
            {
                int n=Array.IndexOf(sections[section],pair.Key);
                pair.Value.Visible=subpage && n>=0;
                if(n>=0)Put(pair.Value,18+n*132,64,126,32);
            }
            foreach(var panel in pages)Put(panel,18,y,w-36,h-y-34);
            bool landing=page==7;
            recall.Visible=landing;
            Put(recall,w-430,h-32,125,28);
            if(landing)
            {
                sub[3].Visible=true;Put(sub[3],w-550,h-32,112,28);
            }
            Put(status,20,h-33,w-(landing?582:335),30);Put(snapshot,w-301,h-33,280,30);
            FitPreferences();
            Put(settings.Controls[0],(Units(settings.Width)-760)/2,Math.Max(0,(Units(settings.Height)-508)/2),760,508);
            Put(dataBox,w-414,h-247,393,208);
        }
        private void Navigate(int index)
        {
            if(index<0 || index>=pages.Length)return;
            CloseData(false);
            if(page==12 && index!=12 && manualRow.Visible)ToggleConnection();
            if(index!=0)query.EndCorrection();
            page=index;
            section=Array.FindIndex(sections,a=>a.Contains(index));
            SuspendLayout();
            try
            {
                for(int i=0;i<nav.Length;i++) { ((ShellButton)nav[i]).Active=i==section;nav[i].Invalidate(); }
                foreach(var pair in sub){pair.Value.Active=pair.Key==index;pair.Value.Invalidate();}
                for(int i=0;i<pages.Length;i++)if(i!=index)pages[i].Visible=false;
                PlaceShell(Units(ClientSize.Width),Units(ClientSize.Height));
                pages[index].Visible=true;
                if(index==7)lastHome="";
                SyncPanels();
                Say(section==1?"资料试配  ·  不影响本局英雄、已选和出装":index==2 && benchNote.Length>0?benchNote:
                    index==7?"只识别前台窗口，不保存画面。":section==3?"设置  ·  仅在本机生效":ShortContext());
                if(index==13) ShowArchive();
                if(index==9)
                {
                    try { timeline.Reload(); }
                    catch(IOException){Say("本机日志暂时无法读取，稍后可再打开。");}
                    catch(UnauthorizedAccessException){Say("没有读取日志的权限。");}
                }
            }
            finally{ResumeLayout(true);}
        }
    }
}
