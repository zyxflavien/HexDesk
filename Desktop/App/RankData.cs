using System;
using System.IO;
using System.Threading.Tasks;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    // Pin both ranks to the validated version opened at launch. A completed
    // update must not change the root of a running match, even on a tier change.
    internal static class RankData
    {
        [DataContract]
        private sealed class MatchCounts
        {
            [DataMember] public long allMatches { get; set; }
            [DataMember] public long highMatches { get; set; }
        }

        private static MatchCounts matches;
        private static string all, high;
        private static ArsenalData allSource, highSource;
        internal static string Tier { get; private set; }
        internal static string Name => Tier=="high"?"高分段":"全分段";
        internal static string Arsenal => Path.Combine(Tier=="high"?high:all,"arsenal");
        internal static long Matches => Tier=="high"?matches.highMatches:matches.allMatches;
        internal static ArsenalData Source => Tier=="high"?highSource:allSource;

        internal static void Open(bool checkOnly)
        {
            string root=Directory.GetParent(Path.GetFullPath(AkStore.Root).TrimEnd('\\','/')).FullName;
            all=checkOnly?AkStore.SeedRoot("all"):Path.Combine(root,"all");
            high=checkOnly?AkStore.SeedRoot("high"):Path.Combine(root,"high");
            using(var f=File.OpenRead(Path.Combine(root,"meta.json")))
                matches=(MatchCounts)new DataContractJsonSerializer(typeof(MatchCounts)).ReadObject(f);
            if(matches.allMatches<=0 || matches.highMatches<=0) throw new InvalidDataException("比赛数量无效。");
            Book.OpenRanks(Path.Combine(all,"assets"),Path.Combine(high,"assets"),AkStore.Tier);
            if(Book.Date!=AkStore.Date || Book.Patch!=AkStore.Patch) throw new InvalidDataException("数据版本不一致。");
            Select("all");
            allSource=new ArsenalData(Arsenal);
            Select("high");
            highSource=new ArsenalData(Arsenal);
            Select(AkStore.Tier);
        }

        internal static void Select(string tier)
        {
            Book.SelectRank(tier);
            Tier=tier;
            HudItems.RefreshCatalog();
        }
    }

    internal sealed partial class Desk
    {
        private readonly Canvas dataBox=new Canvas{BackColor=Ink.Panel,Visible=false,AccessibleName="数据版本与更新"};
        private readonly Timer dataTimer=new Timer{Interval=500};
        private Button checkNow,rollBack;
        private ShellButton autoData,quickAll,quickHigh;
        private Label dbSummary,dbStatus,dbTitle,previousLabel,autoHint;
        private string requestedRank,dbFeedback,previousKey;
        private long nextDataCheck;
        private bool checking,needPrevious;
        private Task<string> probePrevious;
        private Task<bool> restoring;

        private void SetUpData()
        {
            quickAll=Add(this,new ShellButton("全分段",()=>ChooseRank("all")){AccessibleName="全分段"});
            quickHigh=Add(this,new ShellButton("高分段",()=>ChooseRank("high")){AccessibleName="高分段"});
            // Only our own controls receive these events. No global input hook.
            void Outside(Control c)
            {
                if(c==snapshot)return;
                c.MouseDown+=(s,e)=>CloseData(false);
                foreach(Control child in c.Controls)Outside(child);
            }
            Outside(this);
            Deactivate+=(s,e)=>CloseData(false);
            Add(this,dataBox);
            dataBox.Paint+=(s,e)=>{
                var g=e.Graphics;
                using(var pen=new System.Drawing.Pen(Stroke,Math.Max(1,D(2))))
                    g.DrawRectangle(pen,0,0,dataBox.Width-1,dataBox.Height-1);
                Fill(g,Mint,new System.Drawing.Rectangle(D(20),D(22),D(4),D(20)));
                Fill(g,Stroke,new System.Drawing.Rectangle(D(20),D(82),D(353),Math.Max(1,D(1))));
            };
            Put(dbTitle=Caption(dataBox,"",Ink.Text,19,true),33,11,220,40);
            var date=Caption(dataBox,Book.Date,Soft,14);
            date.TextAlign=System.Drawing.ContentAlignment.MiddleRight;
            Put(date,255,11,118,40);
            Put(dbSummary=Caption(dataBox,"",Soft,14),20,46,353,30);
            Put(dbStatus=Caption(dataBox,"",Mint,14),20,87,353,47);
            checkNow=Btn(dataBox,"更新数据",()=>StartCheck(true));
            checkNow.ForeColor=Night;checkNow.BackColor=Mint;
            checkNow.FlatAppearance.MouseOverBackColor=Gold;checkNow.FlatAppearance.MouseDownBackColor=Soft;
            Put(checkNow,237,146,136,42);
            previousLabel=Caption(dataBox,"",Soft,12);
            Put(previousLabel,20,131,205,20);
            rollBack=Btn(dataBox,"",RollBackData);
            rollBack.BackColor=Selected;rollBack.ForeColor=Mint;
            rollBack.Font=Face(13,true);
            Put(rollBack,20,154,205,34);
            dataTimer.Tick+=(s,e)=>DataPulse();
            ShowData();
        }

        private void CloseData(bool focus)
        {
            if(!dataBox.Visible)return;
            dataBox.Visible=false;
            previousKey=null;
            needPrevious=false;
            if(focus)snapshot.Focus();
            ShowData();
        }

        private void ToggleData()
        {
            if(dataBox.Visible){CloseData(true);return;}
            dataBox.Visible=true;
            dataBox.BringToFront();
            RequestPrevious();
            ShowData();
            if(checkNow.Enabled)checkNow.Focus();
            else snapshot.Focus();
        }

        // Re-read on opening or after a state transition. A delayed result can
        // never be used to select a different package during rollback.
        private void RequestPrevious()
        {
            needPrevious=true;
            previousKey=null;
            ProbeWhenReady();
        }
        private void ProbeWhenReady()
        {
            if(!needPrevious || !dataBox.Visible || restoring!=null || probePrevious!=null || AkStore.Busy)return;
            needPrevious=false;
            probePrevious=Task.Run(()=>AkStore.PreviousKey());
        }
        internal static string VersionButton(string key,string active)
        {
            var a=active.Split('-');
            var b=key.Split('-');
            if(a[0]!=b[0] || key==active)return b[0];
            string date=b[1].Insert(6,"-").Insert(4,"-");
            return b[0]+"  "+date+(a[1]==b[1]?"  "+b[2].Substring(0,6):"");
        }

        private void ShowData()
        {
            if(autoData==null)return;
            bool high=RankData.Tier=="high", updating=AkStore.Busy;
            string name=RankData.Name;
            snapshot.Text="ARAMKit   "+Book.Patch+"    ·    "+name+
                (AkStore.Pending?"   待生效":updating?"   更新中":"")+(dataBox.Visible?"   ⌄":"   ⌃");
            snapshot.AccessibleName="数据版本与更新 "+snapshot.Text;
            if(quickHigh.Active!=high || quickAll.Active==high)
            {
                quickAll.Active=!high; quickHigh.Active=high;
                quickAll.Invalidate();quickHigh.Invalidate();
            }
            autoData.Text="自动更新数据 · "+(AkStore.AutoEnabled?"开":"关");
            autoData.Enabled=restoring==null;
            autoHint.Text=AkStore.AutoEnabled?"每天检查一次，下次启动时使用新数据。需要 Python 3.10+。":
                "可点右下角数据版本手动更新。需要 Python 3.10+。";
            dbTitle.Text="ARAMKit   "+Book.Patch;
            dbSummary.Text=name+"     "+RankData.Matches.ToString("N0")+" 场比赛";
            checkNow.Enabled=!updating && restoring==null;
            checkNow.Text=updating?"正在检查…":"更新数据";
            dbStatus.Text=restoring!=null?"正在核对版本…":updating?AkStore.Status:
                !string.IsNullOrEmpty(dbFeedback)?dbFeedback:AkStore.Status;
            dbStatus.ForeColor=!checkNow.Enabled?Soft:AkStore.Pending?Gold:Mint;
            bool canRestore=dataBox.Visible && previousKey!=null && checkNow.Enabled;
            rollBack.Visible=previousLabel.Visible=canRestore;
            if(canRestore)
            {
                bool undo=AkStore.Pending && previousKey==AkStore.Key;
                previousLabel.Text=undo?"撤销待生效的更改":string.CompareOrdinal(previousKey.Split('-')[1],AkStore.Key.Split('-')[1])<0?
                    "上个版本":"恢复缓存版本";
                rollBack.Text=VersionButton(previousKey,AkStore.Key);
                rollBack.AccessibleName=previousLabel.Text+" "+rollBack.Text;
            }
        }

        private void StartDataChecks()
        {
            dataTimer.Start();
            StartCheck(false);
        }

        private void StartCheck(bool manual)
        {
            if(restoring!=null || AkStore.Busy)return;
            nextDataCheck=clock.ElapsedMilliseconds+3600000;
            dbFeedback=null;
            if(AkStore.Check(manual))
            {
                checking=true;
                previousKey=null;
            }
            else if(manual && !AkStore.Busy) dbFeedback="未能开始检查，稍后再试。";
            ShowData();
        }

        private void DataPulse()
        {
            if(closing)return;
            if(requestedRank!=null && !busy) ApplyRank();
            if(probePrevious!=null && probePrevious.IsCompleted)
            {
                if(!needPrevious && dataBox.Visible && !AkStore.Busy && !checking && restoring==null)
                    previousKey=probePrevious.Status==TaskStatus.RanToCompletion?probePrevious.Result:null;
                probePrevious=null;
            }
            if(checking && !AkStore.Busy)
            {
                checking=false;
                RequestPrevious();
            }
            if(restoring!=null && restoring.IsCompleted)
            {
                bool ok=restoring.Status==TaskStatus.RanToCompletion && restoring.Result;
                dbFeedback=ok?(AkStore.Pending?"已选择缓存版本，下次启动时生效。":"已取消待生效的更改。"):
                    "版本已变化或不可用，当前数据保持不变。";
                restoring=null;
                RequestPrevious();
            }
            ProbeWhenReady();
            if(restoring==null && clock.ElapsedMilliseconds>=nextDataCheck && !AkStore.Busy && !AkStore.Pending) StartCheck(false);
            else ShowData();
        }

        private void RollBackData()
        {
            if(previousKey==null || AkStore.Busy || restoring!=null)return;
            string expected=previousKey;
            previousKey=null;
            dbFeedback=null;
            restoring=Task.Run(()=>AkStore.Rollback(expected));
            ShowData();
            snapshot.Focus();
        }

        private void ToggleAutoData()
        {
            dbFeedback=AkStore.SetAuto(!AkStore.AutoEnabled)?null:"开关未保存，请检查本机写入权限。";
            autoData.Invalidate();
            if(dbFeedback!=null)Say(dbFeedback);
            if(dbFeedback==null && AkStore.AutoEnabled && !AkStore.Pending) StartCheck(false);
            else ShowData();
        }

        private void ChooseRank(string tier)
        {
            requestedRank=tier==RankData.Tier?null:tier;
            if(busy && requestedRank!=null) Say("正在识别，完成后切换统计分段。");
            else if(requestedRank!=null) ApplyRank();
            ShowData();
        }

        private void ApplyRank()
        {
            string tier=requestedRank;
            requestedRank=null;
            bool saved=AkStore.SetTier(tier);
            // No capture/import worker is reading statistics. Keep the target,
            // hotkeys, round, evidence and both purchase ledgers untouched.
            HideOverlay();
            lastApplied=lastHome=planKey="";
            next=0;
            RankData.Select(tier);
            planData.UseSource(RankData.Source);
            libraryData.UseSource(RankData.Source);
            query.RefreshRank();
            library.RefreshRank();
            home.RefreshRank();
            review.RefreshRank();
            arsenal.RefreshRank(RankData.Source,library.Hero.Id,library.Owned);
            explorer.RefreshRank();
            RefreshPlan();
            PlanPreview();
            SyncPanels();
            dbFeedback=saved?null:"分段选择未能保存，仅本次运行生效。";
            Say(saved?"已切换到"+RankData.Name+"，本局记录保留。":dbFeedback);
        }
    }
}
