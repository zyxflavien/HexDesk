using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace HexDesk
{
    internal sealed partial class Desk
    {
        private readonly CardIntent intent=new CardIntent();
        private readonly Timer clickTimer=new Timer {Interval=16};
        private ShellButton clickSwitch;
        private Label clickHint;
        private string clickOn;
        private bool clickEnabled,clickSaveFailed;
        // A one-bit latch for dispatch, scoped to the current clear offer.
        private bool refreshRelease,clickQueued;
        private WindowTarget clickWindow;
        private Rectangle clickArea;
        private int clickGeneration,clickHero,clickRound,clickEpoch;
        private long clickBirth;

        private void UpdateClickSetting()
        {
            clickSwitch.Text="点击辅助记卡 · "+(clickEnabled?"开":"关");
            clickHint.Text=clickSaveFailed?"本次已关闭。偏好读写失败，请检查目录权限并在重启后核对。":
                clickEnabled?"前台选卡时核对左键和卡位，首次看清已回到战斗就记卡。不保存点击。":
                "默认关闭。开启后仅在前台选卡时核对左键和卡位，不保存点击。";
            clickHint.ForeColor=clickSaveFailed?Ink.Gold:Ink.Soft;
            clickSwitch.AccessibleDescription=clickHint.Text;
            clickSwitch.Invalidate();
        }

        private void ReadClickSetting(string settings)
        {
            clickOn=Path.Combine(settings,"ClickPick.public.on");
            clickEnabled=false;
            try
            {
                using(var file=File.OpenRead(clickOn))
                    clickEnabled=file.ReadByte()==1 && file.ReadByte()==-1;
            }
            catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
            catch(Exception){clickEnabled=false;clickSaveFailed=true;}
            UpdateClickSetting();
        }

        private void ToggleClickAssist()
        {
            ResetClick();
            clickSaveFailed=true;
            bool enable=!clickEnabled;
            clickEnabled=false;
            try
            {
                if(clickOn!=null)
                {
                    if(enable)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(clickOn));
                        using(var file=File.Open(clickOn,FileMode.Create,FileAccess.Write,FileShare.None))
                            file.WriteByte(1);
                    }
                    else File.Delete(clickOn);
                    clickEnabled=enable;clickSaveFailed=false;
                }
            }
            catch(Exception){}
            UpdateClickSetting();
            CancelScan();
        }

        private void ResetClick(bool invalidate=true)
        {
            // A read already in flight cannot restore an expired or aborted
            // refresh. Leave the monitor generation untouched for other features.
            if(invalidate && clickWindow!=null)clickEpoch++;
            clickTimer.Stop();intent.Reset();refreshRelease=clickQueued=false;
            clickWindow=null;clickArea=Rectangle.Empty;
            clickGeneration=clickHero=clickRound=0;clickBirth=0;
        }

        private bool ClickContext()
        {
            return clickEnabled && IsHandleCreated && !InvokeRequired && !freshStart && automatic && inFront && !closing && !waiting && !matchEnded &&
                pending==0 && target!=null && target.MatchClient && !target.Synthetic && matchWindow==target.Handle &&
                (managedStage==0 || managedStage==2 && discover && verifiedFront) &&
                query.Confirmed && query.Round>=1 && query.Round<=4 &&
                (!CanRestore || clock.ElapsedMilliseconds>=restoreGrace) &&
                (!Tracking || seeded && !deferRound && tracker.Round==query.Round &&
                 !tracker.Hint.Contains("冲突") && !tracker.Hint.Contains("待复核"));
        }

        private bool SameClickSession() => ClickContext() && clickWindow==target &&
            clickGeneration==generation && clickHero==query.Hero.Id && clickRound==query.Round;

        private bool ClickFront()
        {
            Rectangle actual;
            return SameClickSession() && clickBirth>0 && target.Foreground(out actual) && actual==clickArea &&
                target.HudVisible() && (managedStage!=2 || follower.OriginalBirth==clickBirth);
        }

        // This timer has no acquisition path. Poll only while a fresh complete
        // offer is armed. Pending deliberately never enters the input branch.
        private void SampleClick()
        {
            long now=clock.ElapsedMilliseconds;
            // The previous panel may expire while a newer scan is in flight.
            // Stop input immediately. Only an untouched panel can yield to that
            // scan without cancelling its ticket. No old evidence is carried.
            bool idleOffer=busy && readingVersion==generation && intent.Armed &&
                !intent.NeedsPoint && !intent.RefreshPending;
            if(!intent.CanSample(now))
            {
                if(!intent.Pending)ResetClick(!idleOffer || !ClickFront());
                else if(!ClickFront())ResetClick();
                return;
            }
            if(!ClickFront()){ResetClick();return;}
            now=clock.ElapsedMilliseconds;
            bool up;
            if(!intent.CanSample(now) || !PhysicalLeft.Sample(intent,target,clickArea,now,out up))
            {ResetClick();return;}
            bool wake=intent.Wake;
            if(!intent.Armed && !intent.Pending){ResetClick();return;}
            if(intent.Pending)clickTimer.Interval=80;
            bool refresh=up && refreshRelease && intent.RefreshPending;
            refreshRelease=!up && intent.RefreshPending;
            if(!wake && !intent.Pending && !refresh)return;
            // Do not call Scan from here. Tick still owns foreground checks
            // and serialization. A press never counts as a selection.
            clickQueued=true;
            if(!busy)next=(intent.Pending || refresh)?now+1:Math.Min(next,now);
        }

        private static readonly Regex ClickKda=new Regex(@"^[0-9]{1,3}/[0-9]{1,3}/[0-9]{1,3}$");
        private static readonly Regex ClickResource=new Regex(@"^[0-9]{1,6}/[0-9]{2,6}$");
        private bool LiveClickHud(ScanFrame f,Scene scene)
        {
            if(f.Lines.Count==0 || CheckPlay(f,scene)!=InventoryState.None)return false;
            bool hud=f.HudChecked && f.HudScanned && (f.HeldItems.Length>0 || f.HeldAugments.Length>0) ||
                LevelArmed && f.Level>=1 && f.Level<=18 && LevelScene(f,scene);
            int kda=0;
            foreach(var l in f.Lines)
            {
                string t=CleanDraft(l.Text).ToUpperInvariant();
                if(t=="TAB" || t.Contains("SCOREBOARD") || t.Contains("对战信息") || t.Contains("双方战绩") ||
                    t.Contains("比分板") || t.Contains("战绩面板") || t.Contains("刷新全部") || t.Contains("重新随机") ||
                    t.Contains("正在重连") || t.Contains("强化符文") || t.Contains("正在选用"))return false;
                if(ClickKda.IsMatch(t))
                {
                    if(++kda>1)return false;
                    if(l.X>=f.Width*.58 && l.Y<f.Height*.16)hud=true;
                }
                if(l.Y>=f.Height*.68 && (t=="冷却时间" || t=="技能急速" || t=="攻击速度" ||
                    t=="COOLDOWN" || t=="ABILITYHASTE" || t=="ATTACKSPEED" ||
                    l.X>=f.Width*.22 && l.X<=f.Width*.74 && ClickResource.IsMatch(t)))hud=true;
            }
            return hud;
        }

        private PickCheck ObserveClick(ScanFrame f,Scene scene,Scene partial,Rectangle area,long started)
        {
            bool offer=f.CardLayout!=0 || scene.Cards.Count!=0;
            if(!clickEnabled || !offer && !intent.Pending && !intent.NeedsPoint)
            {ResetClick();return PickCheck.None;}
            if(!ClickContext() || area.Width!=f.Width || area.Height!=f.Height)
            {ResetClick();return PickCheck.ContextBlocked;}
            if(!MayUseHud(scene) || !MayReadHud(f) || partial!=null || scene.Partial!=null ||
                scene.PresentationOnly || scene.DraftContext || f.OutcomeText.Count!=0)
            {ResetClick();return PickCheck.SceneBlocked;}
            bool full=f.CardLayout!=0 && f.CardLayout==scene.Cards.Count && ReliableDeal(f,scene,area);
            if(!full && !intent.Pending && !intent.NeedsPoint){ResetClick();return PickCheck.LayoutBlocked;}
            int[] held=query.Owned;
            if(held.Length>=Book.MaxOwned || full && scene.Cards.Any(c=>held.Contains(c.Id) || query.IgnoredHud(c.Id)))
            {ResetClick();return PickCheck.Conflict;}
            // Consume only the receipt already verified by the scan. Reading
            // the stored creation stamp never opens or queries a process.
            long birth=managedStage==2?follower.OriginalBirth:verifiedBirth;
            if(birth<=0 || (verifiedBirth!=0 && verifiedBirth!=birth) ||
                clickWindow!=null && (!SameClickSession() || area!=clickArea || clickBirth!=birth))
            {ResetClick();return PickCheck.ContextBlocked;}
            if(clickWindow==null)
            {
                if(!full)return PickCheck.LayoutBlocked;
                clickWindow=target;clickArea=area;clickGeneration=generation;
                clickHero=query.Hero.Id;clickRound=query.Round;
                clickBirth=birth;
            }
            if(!ClickFront()){ResetClick();return PickCheck.ContextBlocked;}
            bool hud=!full && LiveClickHud(f,scene);
            int id=intent.Observe(f,scene,clickRound,started,clock.ElapsedMilliseconds,full,hud,held);
            if(id>0)
            {
                int round=clickRound;
                bool accept=hud && !held.Contains(id) && !query.IgnoredHud(id) && ClickFront();
                ResetClick();
                if(!accept)return PickCheck.Conflict;
                updatingFromScan=true;
                try
                {
                    if(query.AddHudCards(new[]{id},round)>0)
                    {
                        hudNote="已回到战斗，已记卡，可在本局撤销";
                        hudDetails="";
                        return PickCheck.PlayConfirmed;
                    }
                }
                finally{updatingFromScan=false;}
                return PickCheck.Conflict;
            }
            if(!intent.Armed && !intent.Pending)
            {
                ResetClick();
                return !offer?PickCheck.Conflict:!full?PickCheck.LayoutBlocked:
                    clock.ElapsedMilliseconds-started>=FreshOfferMs?PickCheck.StaleOffer:PickCheck.OfferUnclear;
            }
            clickTimer.Interval=intent.Armed?16:80;
            clickTimer.Start();
            return !full?PickCheck.NoProof:intent.Armed && !intent.RefreshPending && intent.ReadyCount>0?PickCheck.OfferReady:PickCheck.OfferUnclear;
        }
    }

    internal static class PhysicalLeft
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);

        internal static bool Sample(CardIntent intent,WindowTarget window,Rectangle area,long now,out bool up)
        {
            up=false;
            if(Native.GetForegroundWindow()!=window.Handle)return false;
            bool down=(GetAsyncKeyState(1)&0x8000)!=0;
            Point point=Point.Empty;
            if(down || intent.NeedsPoint)
            {
                if(Native.GetForegroundWindow()!=window.Handle || !GetCursorPos(out point) ||
                    !area.Contains(point) || WindowFromPoint(point)!=window.Handle)return false;
                point.Offset(-area.X,-area.Y);
            }
            Rectangle actual;
            if(!window.Foreground(out actual) || actual!=area)return false;
            up=!down;
            intent.Sample(down,point.X,point.Y,now);
            return true;
        }
    }
}
