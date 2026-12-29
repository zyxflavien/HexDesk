using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    // Timing only. Never cache recognition evidence, geometry for drawing, or scores here.
    internal sealed class GapSequence
    {
        private Rectangle area;
        private int version,columns;
        private long since,last;
        private bool safePrevious;
        internal int Count { get; private set; }
        internal long Elapsed => Count==0?0:last-since;
        internal bool Prolonged => Elapsed>=10000;
        internal bool RenderRejected { get; set; }
        internal void Reset() { Count=0;safePrevious=RenderRejected=false; }

        internal void Observe(int generation, Rectangle bounds, ScanFrame f, Scene scene, long now)
        {
            RenderRejected=false;
            if(f==null || !CardContinuity.Ambiguous(scene) || scene.DraftContext || scene.PracticeSurface ||
                (f.CardLayout!=3 && f.CardLayout!=4) || f.Width!=bounds.Width || f.Height!=bounds.Height ||
                f.Bench.Count!=0 || !string.IsNullOrEmpty(f.Error)) { Reset(); return; }
            if(Count==0 || version!=generation || bounds!=area || columns!=f.CardLayout || now<last || now-last>5000)
            {
                version=generation;area=bounds;columns=f.CardLayout;since=now;Reset();
            }
            if(now-last>3200)safePrevious=false;
            last=now;
            Count=Math.Min(1000000,Count+1);
        }

        // On slower machines the old notice may already have expired when a
        // new safe grid arrives. Only a fresh scoreless notice can be created.
        internal long Notice(bool accepted,long expiry)
        {
            bool repeat=safePrevious;
            safePrevious=Count>0 && accepted;
            return safePrevious && repeat && expiry==0?last+CardContinuity.PartialMs:expiry;
        }

        // Delays start after the previous scan completes. Never start a second
        // worker or renew a displayed result just because this sequence continues.
        internal int Delay(int initial,bool safe)
        {
            if(Count==0)return initial;
            if(!safe)return Math.Min(Count>3?Math.Max(initial,CardContinuity.PollMs):initial,Prolonged?1200:900);
            if(Count<=3)return initial;
            if(Prolonged)return Count%4==0?360:650;
            return CardContinuity.PollMs;
        }
    }

    internal sealed partial class Desk
    {
        private const int OnceKey=210, AutoKey=211;
        private const int PickKey=220,FreshOfferMs=1800;
        private readonly Button pickSwitch;
        private bool pickEnabled;
        private int registeredColumns;
        private int[] offer=new int[0];
        private long offerUntil;
        private int offerHero,offerRound;
        private readonly Timer timer=new Timer { Interval=100 };
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly Canvas settings=new Canvas();
        private readonly OverlayWindow overlay=new OverlayWindow();
        private readonly ComboBox sources=new ComboBox();
        private readonly Label targetLabel,keyLabel,contextLabel;
        private readonly Button showOverlay,manualButton,connect,stopLink;
        private readonly Canvas manualRow;
        private WindowTarget target;
        private bool automatic, busy, show=true, inFront, onceBound, autoBound, closing;
        // For a missing or rejected frame, preserve the longer error retry.
        private const int interval=2500;
        // A single UI timer re-arms only after the previous worker has finished.
        // Never repay an overdue deadline with back-to-back work. Slow scanners
        // get idle time even when an offer or a HUD vote is awaiting review.
        internal static int PartialRest(int delay) =>
            Math.Min(delay,Math.Max(CardContinuity.RetryMs,CardContinuity.PartialMs-1220));
        internal static int RestAfterScan(int requested,long elapsed,bool draft,bool shop)
        {
            int cost=(int)Math.Min(10000L,Math.Max(0L,elapsed));
            int period= draft?580:shop?1100:requested>=interval?1850:requested>=850?1150:950;
            int minimum=requested<=CardContinuity.RetryMs?90:draft?120:requested>=interval?400:230;
            int cooldown=cost>=1200?Math.Min(2500,cost/2):cost>=850?cost/3:minimum;
            return Math.Max(cooldown,Math.Min(requested,Math.Max(minimum,period-cost)));
        }
        private volatile int generation;
        private long next, expires, pending;
        private int offerProbes;
        private Rectangle lastBounds;
        private readonly CardContinuity continuity=new CardContinuity();
        private readonly GapSequence gaps=new GapSequence();
        private Rectangle readingArea;
        private int readingVersion=-1;
        private string lastApplied="";
        private readonly Button selfSwitch,retrySelf;
        private readonly Label selfHint;
        private bool autoSelf=true;
        private int candidateHero,heroHits,skillPeak,confirmedSlots;
        private bool hadPortrait;
        private int portraitScans;
        private string portraitNote="";
        // The rejected-match notice may survive an Alt+Tab. Identification evidence never does.
        private int rejectRun;
        private long rejectAt;
        private Rectangle rejectArea;
        private string portraitIssue="";
        // Keep only the correction shortcut during a pause, never identity evidence.
        private bool pausedCorrection;
        private string PortraitHelp => !automatic && pausedCorrection && target!=null && !query.Confirmed
            ? "本局英雄待确认" : automatic && NeedsSelf && !matchEnded && !waiting && managedStage!=1 &&
            !target.Synthetic && liveStage!="选人" ? portraitIssue : "";
        private void ClearPortraitIssue()
        {
            rejectRun=0;rejectAt=0;rejectArea=Rectangle.Empty;portraitIssue="";
        }
        private void RecordRejection(HudRead read,Rectangle area,long now,bool conflict)
        {
            if(!automatic || (!conflict && read!=HudRead.LowScore && read!=HudRead.LowMargin))
            {
                ClearPortraitIssue();return;
            }
            if(rejectArea!=area || now-rejectAt>12000)rejectRun=0;
            rejectArea=area;rejectAt=now;
            rejectRun=Math.Min(3,rejectRun+1);
            if(rejectRun==3)portraitIssue=conflict?"头像与技能不一致":read==HudRead.LowScore?"头像相似度不足":"头像难区分";
        }
        private long heroAt;
        private Rectangle heroArea;
        // Only a catalogue ID, its physical team slot and timestamps cross frames.
        // Never mix this one-use hint with the verified hero or saved match data.
        private int skinCandidate,skinSlot=-1,skinRun,entryHero;
        private long skinAt,entryAt,relayUntil;
        private int PendingDraft => skinRun>=3?skinCandidate:0;
        private string DraftName(int id) => Book.Heroes.Find(h=>h.Id==id)?.Name??"";
        private string DraftStatus => entryHero!=0 ? DraftName(entryHero)+" · 选人待核" :
            PendingDraft!=0 ? DraftName(PendingDraft)+" · 选人已记" : "";
        private void ForgetSkin()
        {
            skinCandidate=skinRun=entryHero=0;skinSlot=-1;skinAt=entryAt=relayUntil=0;
        }
        private void ExpireSkin(long now)
        {
            if((relayUntil!=0 && now>relayUntil) || (skinCandidate!=0 && now-skinAt>60000) || (entryHero!=0 && now-entryAt>180000))
            {
                bool drawn=entryHero!=0;
                ForgetSkin();
                if(drawn)HideOverlay();
                UpdateContext();UpdateLive();
            }
        }
        private static string CleanDraft(string s) => (s??"").Replace(" ","").Trim();
        internal static int LockedIdentity(ScanFrame f,Scene s,out int slot)
        {
            slot=-1;
            if(f==null || s==null || s.PresentationOnly || !string.IsNullOrEmpty(f.Error) || !VerifiedDraft(f,s) ||
                s.Choosing || s.Choices.Length!=0 || f.Width<800 || f.Height<480 ||
                f.CardText.Count!=0 || s.Sidebar.Length==0)return 0;
            double w=f.Width,h=f.Height;
            bool header=false,carousel=false,skills=false;
            foreach(var l in f.Lines)
            {
                string t=CleanDraft(l.Text);
                if(t.Contains("点击锁定") || t.Contains("选择英雄") || t.Contains("选择你的英雄") ||
                    t.Contains("交换请求") || t.Contains("正在交换") || t.Contains("交换成功") ||
                    t.Contains("取消选择") || t.Contains("取消匹配"))return 0;
                double x=(l.X+.5*l.Width)/w,y=(l.Y+.5*l.Height)/h;
                if(x<.38 || x>.62)continue;
                if(y<.31 && (t=="选择皮肤" || t=="请选择皮肤" || t=="选择你的皮肤" || t=="皮肤选择" ||
                    t=="更换皮肤" || t=="已锁定"))header=true;
                if(y>.81 && y<.95 && t.EndsWith("技能") && t.Length<=6)skills=true;
                if(y>.685 && y<.73 && l.Height<.025*h && t.Count(c=>c=='0' || c=='〇' || c=='○')>=4)carousel=true;
            }
            if(!header && !(skills && carousel && s.Sidebar.Length>=2))return 0;
            var ids=new HashSet<int>();
            foreach(var l in f.Lines.Concat(f.SkinText))
            {
                double x=(l.X+.5*l.Width)/w,y=(l.Y+.5*l.Height)/h;
                if(x<.425 || x>.575 || y<.59 || y>.695 || l.Height<h*.018 || l.Height>h*.058 ||
                    l.X<.25*w || l.X+l.Width>.75*w)continue;
                string t=CleanDraft(l.Text);
                if(t.Length==0 || t.Length>28)continue;
                // The separate OCR retry reports the width of the whole visible run.
                // Discard a short substring split off by OCR, even if it is a hero name.
                bool retry=f.SkinText.Contains(l);
                if(retry && (t.Length<2 || Math.Abs(l.Width/h-.0278*t.Length)>.018))continue;
                foreach(var hero in Book.Heroes)
                {
                    var name=CleanDraft(hero.Name);
                    // Short names can be ordinary syllables of a skin name.
                    // A merged title must end in a complete, unambiguous champion name.
                    if(t==name || t==CleanDraft(hero.Title) ||
                        (!retry && name.Length>=3 && t.EndsWith(name,StringComparison.Ordinal) &&
                         t.All(c=>char.IsLetterOrDigit(c) || "·・-：:".Contains(c))))ids.Add(hero.Id);
                }
            }
            if(ids.Count!=1)return 0;
            int id=ids.Single();
            var own=s.Sidebar.Where(x=>x.Id==id && x.SidebarSlot>=0 && x.SidebarSlot<5).ToArray();
            if(own.Length!=1 || f.Bench.Contains(id) || f.BenchSlots.Contains(id))return 0;
            slot=own[0].SidebarSlot;
            return id;
        }
        private void ObserveSkin(ScanFrame f,Scene s,Rectangle bounds,long now)
        {
            if(!autoSelf || !automatic || !discover || managedStage!=1 || !inFront || target==null ||
                target.Synthetic || target.MatchClient || f.Width!=bounds.Width || f.Height!=bounds.Height ||
                (query.Confirmed && !matchEnded)) {ForgetSkin();return;}
            int slot;
            int hero=LockedIdentity(f,s,out slot);
            if(hero==0) {ForgetSkin();return;}
            if(hero!=skinCandidate || skinSlot!=slot || now-skinAt>3500)skinRun=0;
            skinCandidate=hero;skinSlot=slot;skinAt=now;skinRun=Math.Min(3,skinRun+1);
        }
        private void StartPreview(int id,long now)
        {
            if(id<=0 || !automatic || !autoSelf || query.Confirmed || managedStage!=2 ||
                target==null || !target.MatchClient || target.Synthetic || !follower.Armed)return;
            entryHero=id;entryAt=now;
            State(DraftStatus+"，正在用头像和技能复核。");
        }
        private void PendingCards(Rectangle area,Scene scene)
        {
            if(entryHero==0){overlay.AwaitHero(area,scene,autoSelf?heroHits:-1);return;}
            scene.DraftEstimate=true;
            overlay.SetPlan(planData,null,Array.Empty<ComboRow>());
            overlay.Present(area,scene,entryHero,query.Round,Array.Empty<int>());
        }
        private bool NeedsSelf => autoSelf && !query.Confirmed && target!=null && target.MatchClient;
        private void ForgetEvidence()
        {
            candidateHero=heroHits=skillPeak=0;hadPortrait=false;
            heroAt=0; heroArea=Rectangle.Empty;
        }
        private void ToggleSelf()
        {
            ForgetSkin();autoSelf=!autoSelf;
            CancelScan(); next=0;
            State(autoSelf?"已开启头像和技能识别。已确认的英雄不会被覆盖。":"已关闭自动认英雄，选人待核已清除。保留已确认英雄。");
        }
        private void CorrectSelf()
        {
            SwitchPage(0);
            query.FocusHero();
            Say("左侧点选本人英雄或搜索后回车。手选会锁定，保留轮次、候选和已选。");
        }
        private void RetrySelf()
        {
            if (target==null || !target.MatchClient || !autoSelf) return;
            ForgetSkin();if (query.Confirmed) query.ForgetHero(); else CancelScan();
            portraitScans=0;portraitNote="";next=0;
            State("已解除英雄锁定。"+(automatic?"切回游戏后重新识别。":"请开启自动监测或连续单次识别。"));
        }
        private void SelfStatus()
        {
            selfSwitch.Text="自动认英雄 · "+(autoSelf?"开":"关");
            Mark(selfSwitch,autoSelf);
            retrySelf.Visible=autoSelf && target!=null && target.MatchClient;
            selfHint.ForeColor=query.Confirmed?Mint:target==null?Soft:Gold;
            selfHint.Text=DraftStatus.Length>0?DraftStatus+(entryHero==0?" · 进局复核":" · 可手动纠正"):query.Confirmed?query.SourceName+"确认"+
                ((query.Origin==HeroOrigin.Skills || query.Origin==HeroOrigin.Both)?" · 最多 "+confirmedSlots+" 槽":"")+"  ·  纠正时保留本局":
                !autoSelf?"未确认本人，请手选英雄":
                target==null?"结合选人信息、头像和技能确认本人。":
                !target.MatchClient?"等锁定后核对英雄名与左栏":
                !inFront?"等待前台"+(portraitNote.Length==0?"":"  ·  上次"+portraitNote):
                (portraitNote.Length==0?"等待复核":portraitNote)+"  ·  可手选或纠正";
        }
        private static readonly string[] NonMatchMarkers={
            "选择英雄","英雄选择","选择你的英雄","备战席","锁定英雄","点击锁定","重新随机选择",
            "对手正在","正在选用","蓝方阵营","红方阵营","交换英雄","待选英雄","英雄禁用",
            "接受对局","寻找对局","进入队列","组队大厅","开始游戏","房间设置","准备就绪",
            "模拟卡面","海斗助手","逐卡重随","切换张数","对局结算","再来一局","游戏结束",
            "计分板","记分板","对战面板","装备商店","道具商店","物品商店"
        };
        private static bool MayReadHud(ScanFrame f)
        {
            if (f.Bench.Count!=0 || f.Lines.Count>1024 || !string.IsNullOrEmpty(f.Error)) return false;
            foreach (var line in f.Lines)
            {
                if (line==null || line.Text==null) return false;
                string text=line.Text.Replace(" ","");
                if (NonMatchMarkers.Any(text.Contains)) return false;
            }
            return true;
        }
        private static bool MayUseHud(Scene scene)
        {
            return scene!=null && !scene.Shop && scene.Heroes.Count==0 && !scene.PracticeSurface &&
                !scene.Status.Contains("冲突") && !scene.Status.Contains("选人") && !scene.Status.Contains("异常");
        }
        private void ObserveSelf(ScanFrame f,Scene scene,Rectangle area,long now)
        {
            if (!NeedsSelf || !inFront || !MayUseHud(scene) || scene.DraftContext || !MayReadHud(f) ||
                f.Width!=area.Width || f.Height!=area.Height || f.SelfRead==HudRead.Skipped)
            {
                portraitNote="未检查头像";ForgetEvidence();ClearPortraitIssue();return;
            }
            portraitScans++;
            bool conflict=f.SelfSource==SelfEvidence.Conflict;
            bool face=f.SelfRead==HudRead.Hit && f.SelfScore>=.87f && f.SelfScore<=1 &&
                f.SelfMargin>=.055f && f.SelfMargin<=1;
            bool skills=f.SkillSlots>=3 && f.SkillSlots<=4 && f.SkillScore>0 && f.SkillScore<=1 &&
                f.SkillMargin>0 && f.SkillMargin<=1;
            bool valid=f.SelfSource==SelfEvidence.Portrait?face:f.SelfSource==SelfEvidence.Skills?skills:
                f.SelfSource==SelfEvidence.Both && face && skills;
            string slots=" · 技能 "+f.SkillSlots+" 槽";
            if(entryHero!=0 && (conflict || valid && f.SelfHero>0 && f.SelfHero!=entryHero && Book.Heroes.Any(x=>x.Id==f.SelfHero)))
            { ForgetSkin();HideOverlay(); }
            if (!valid || f.SelfHero<=0 || !Book.Heroes.Any(x=>x.Id==f.SelfHero))
            {
                portraitNote=(conflict?"头像与技能冲突":f.SelfRead==HudRead.LowScore?"头像相似度不足":
                    f.SelfRead==HudRead.LowMargin?"头像难区分":
                    f.SelfRead==HudRead.Unavailable?"头像识别异常":"未匹配到头像")+slots;
                RecordRejection(f.SelfRead,area,now,conflict);
                ForgetEvidence();return;
            }
            rejectRun=0;
            if (candidateHero!=f.SelfHero || heroArea!=area || now-heroAt>12000) ForgetEvidence();
            candidateHero=f.SelfHero;heroArea=area;heroAt=now;
            if(f.SelfSource!=SelfEvidence.Skills)hadPortrait=true;
            if(f.SelfSource!=SelfEvidence.Portrait)skillPeak=Math.Max(skillPeak,f.SkillSlots);
            portraitNote=(f.SelfSource==SelfEvidence.Skills?"技能":f.SelfSource==SelfEvidence.Both?"头像+技能":"头像")+
                "复核 "+(++heroHits)+"/3"+slots;
            if (heroHits<3) return;
            ForgetSkin();
            ClearPortraitIssue();
            confirmedSlots=skillPeak;
            var source=skillPeak==0?HeroOrigin.Portrait:hadPortrait?HeroOrigin.Both:HeroOrigin.Skills;
            updatingFromScan=true;
            try { query.AcceptDetected(candidateHero,source); }
            finally { updatingFromScan=false; }
            ForgetEvidence();
            lastApplied="";
        }
        #region Foreground inventory
        private readonly Button hudSwitch;
        private readonly Label hudHint;
        private bool hudEnabled=true,hudTrusted,levelTrusted;
        private long nextHud,lastHud,restoreGrace;
        private Rectangle hudBounds;
        private int hudHero;
        private readonly HashSet<int> mutedGear=new HashSet<int>();
        private readonly Dictionary<int,int> hudGear=new Dictionary<int,int>(),hudCards=new Dictionary<int,int>();
        private bool firstUnknown;
        private string hudNote="",hudDetails="";
        private string HomeInventory
        {
            get
            {
                if(target==null || !target.MatchClient || target.Synthetic || !query.Confirmed || !automatic)return "";
                if(!hudEnabled)return "底部识别已关";
                if(!hudTrusted)return "等待核验对局窗口";
                string note=hudNote.Length==0?"等待清晰图标":hudNote;
                return (inFront?"":"上次识别  ·  ")+note+(hudDetails.Length>0?"\n"+hudDetails:"");
            }
        }
        private bool HudArmed => hudEnabled && automatic && hudTrusted && target!=null &&
            target.MatchClient && !target.Synthetic && query.Confirmed && inFront && !closing;

        private void VerifyHud()
        {
            hudTrusted=levelTrusted=false;
            if (!automatic || target==null || !target.MatchClient || target.Synthetic) return;
            if (follower.Armed) { levelTrusted=true; hudTrusted=hudEnabled; return; }
            if (continuous) return;
            // Reuse the same program identity checks without enabling follow.
            var verifier=new MatchFollower();
            try {levelTrusted=verifier.Arm(target); hudTrusted=hudEnabled && levelTrusted;}
            finally {verifier.Clear();}
        }
        private void ToggleHud()
        {
            hudEnabled=!hudEnabled;
            CancelScan();VerifyHud();next=0;
            State(hudEnabled?"自动监测时复核底部已选和已购，误记可撤销。":"底部识别已关，保留已有记录。");
        }
        private void HudStatus()
        {
            hudSwitch.Text="底部识别 · "+(hudEnabled?"开":"关");
            Mark(hudSwitch,hudEnabled);
            hudHint.Text=!hudEnabled?"保留已选与已购":
                !automatic?"对局中自动核对底部的海克斯和装备图标。":
                !hudTrusted?"仅限验证通过的对局":
                !query.Confirmed?"等待确认本人":
                hudNote.Length!=0?hudNote:!inFront?"等待对局前台":"等待清晰的底部图标";
        }
        private int plainImage,plainRun,restrictedVote;
        private int IndependentImage(ScanFrame f,int[] held)
        {
            var fresh=f.HeldAugments.Except(held).ToArray();
            if(!f.HudScanned || !f.HudChecked || f.HudText!=0 || f.HudAmbiguous!=0 ||
                f.HudDiagnostics.Length!=8 || f.HudDiagnostics.Any(n=>n!=0) ||
                f.HudRaw!=held.Length+1 || f.HeldAugments.Length!=f.HudRaw || fresh.Length!=1)
            {plainImage=plainRun=0;return 0;}
            plainRun=plainImage==fresh[0]?Math.Min(3,plainRun+1):1;
            plainImage=fresh[0];
            return plainRun==3?plainImage:0;
        }
        private void BreakHud()
        {
            restrictedVote=plainImage=plainRun=0;
            hudGear.Clear();hudCards.Clear();hudHistory.Clear();lastHud=0;hudHero=0;
        }
        private readonly HashSet<string> HudTitles=new HashSet<string>(
            Book.Augments.Select(a=>a.Name.Replace(" ","")));
        private InventoryState CheckPlay(ScanFrame f,Scene scene)
        {
            if(f.CardLayout!=0 || f.CardText.Count!=0 || f.IconScores.Count!=0 ||
                scene!=null && (scene.Cards.Count!=0 || scene.Partial!=null))return InventoryState.Offer;
            if(scene!=null && scene.Shop)return InventoryState.Shop;
            if(!MayUseHud(scene) || scene.DraftContext || !MayReadHud(f))return InventoryState.OtherScene;
            bool explicitOwned=scene.Owned.Count!=0;
            if((!explicitOwned && !CardContinuity.Ambiguous(scene)) ||
                !VisionService.SafeRefresh(f,explicitOwned))return InventoryState.OtherScene;
            if(!f.Lines.Any(l=>!string.IsNullOrWhiteSpace(l.Text)))return InventoryState.Blank;
            foreach(var l in f.Lines)
            {
                string s=l.Text.Replace(" ","");
                if(s.Contains("选择皮肤") || s.Contains("选择你的皮肤") || s.Contains("皮肤选择") ||
                    s.Contains("更换皮肤") || s.Contains("调整符文") || s.Contains("已锁定"))
                    return InventoryState.OtherScene;
                if(s.Contains("重随") || s.Contains("重新随机") || s.Contains("刷新强化") ||
                    s.Contains("选择强化") || s.Contains("选择海克斯") ||
                    (HudTitles.Contains(s) && (!explicitOwned || l.Y>=f.Height*.30 && l.Y<=f.Height*.54 &&
                        l.X>=f.Width*.14 && l.X<=f.Width*.86)))return InventoryState.Offer;
            }
            return InventoryState.None;
        }
        // Per-ID votes within four eligible samples. Missing a single icon is
        // harmless. A decision always needs a new, positive third observation.
        private readonly Queue<KeyValuePair<long,int[]>> hudHistory=new Queue<KeyValuePair<long,int[]>>();
        private void AddObservation(long now,int[] ids)
        {
            while(hudHistory.Count>=4 || hudHistory.Count>0 && now-hudHistory.Peek().Key>12000)
                hudHistory.Dequeue();
            hudHistory.Enqueue(new KeyValuePair<long,int[]>(now,ids));
            hudCards.Clear();
        }
        private int[] VoteCards(ScanFrame frame,Scene scene,long now)
        {
            // Expired provisional image votes cannot be completed by an OCR
            // marker or a different offer after its candidate scope closes.
            if(restrictedVote!=0 && !offers.RequiresImage(restrictedVote))
            {
                hudHistory.Clear();
                restrictedVote=plainImage=plainRun=0;
            }
            int restricted=frame.HeldAugments.FirstOrDefault(offers.RequiresImage);
            if(restricted!=0)restrictedVote=restricted;
            var text=scene.Owned.Where(id=>!offers.RequiresImage(id) && Book.Augments.Exists(a=>a.Id==id)).Distinct().ToArray();
            frame.HudText=text.Length;
            var ids=frame.HeldAugments.Union(text).ToArray();
            if(ids.Length>Book.MaxOwned)
            {
                frame.HudState=InventoryState.Limit;
                hudCards.Clear();hudHistory.Clear();
                return Array.Empty<int>();
            }
            AddObservation(now,ids);
            foreach(int id in ids)
                hudCards[id]=Math.Min(3,hudHistory.Count(r=>r.Value.Contains(id)));
            frame.HudIds=ids;
            frame.HudCounts=ids.Select(id=>hudCards[id]).ToArray();
            frame.HudEvidence=frame.HudCounts.DefaultIfEmpty().Max();
            return ids.Where(id=>hudCards[id]>=3).ToArray();
        }
        private static int[] AdvanceHud(Dictionary<int,int> counts,int[] ids)
        {
            foreach(int id in counts.Keys.Except(ids).ToArray()) counts.Remove(id);
            foreach(int id in ids)
            {
                int n;
                counts.TryGetValue(id,out n);
                counts[id]=Math.Min(n+1,3);
            }
            return ids.Where(id=>counts[id]==3).ToArray();
        }
        private bool CheckItemSoon(ScanFrame f)
        {
            if(f==null || !HudArmed || !f.HudChecked || f.ItemReasons.Length!=f.HeldItems.Length ||
                bought.Count>=6 || !f.ItemReasons.Contains(ItemCheck.Confirming)) return false;
            Func<int,bool> big=id=>GearCatalog.Legendary(id) && !GearCatalog.Boots(id);
            bool ambiguous=!bought.Any(big) && (firstUnknown || f.HeldItems.Count(big)>1);
            for(int i=0;i<f.HeldItems.Length;i++)
            {
                int id=f.HeldItems[i];
                if(f.ItemReasons[i]!=ItemCheck.Confirming || !(GearCatalog.Boots(id) || big(id)) ||
                    (ambiguous && big(id)) || bought.Any(x=>Incompatible(x,id,query.Owned))) continue;
                return true;
            }
            return false;
        }

        private bool AutoPurchases => HudArmed && !matchEnded && !waiting && managedStage!=1 &&
            (!CanRestore || clock.ElapsedMilliseconds>=restoreGrace);

        private int InventoryDelay(ScanFrame frame,int delay)
        {
            if(!AutoPurchases || frame==null) return delay;
            // Keep using the normal sequential scan loop. In the shop only look
            // for the transition back to play; never inspect the shop's products.
            if(frame.HudState==InventoryState.Shop)
            {
                delay=Math.Min(delay,850);
                nextHud=Math.Min(nextHud,clock.ElapsedMilliseconds+delay);
                return delay;
            }
            if(!CheckItemSoon(frame))return delay;
            delay=Math.Min(delay,CardContinuity.PollMs);
            nextHud=Math.Min(nextHud,clock.ElapsedMilliseconds+delay);
            return delay;
        }

        private bool FirstContext(long now)=>HudArmed && Tracking && seeded && tracker.Round==1 &&
            query.Round==1 && query.Owned.Length==0 && !deferRound && !tracker.Hint.Contains("冲突") &&
            !waiting && !matchEnded && matchWindow==target.Handle && (!CanRestore || now>=restoreGrace);
        private long FirstSlotPermission(int[] hints,long now)
        {
            if(!FirstContext(now) || tracker.Hint.Contains("待复核") || hints==null || hints.Length==0 ||
                !hints.SequenceEqual(offers.ScopeAt(query.Owned,query.IgnoredHud,now)))return 0;
            return offers.FirstImageUntil(hints,now);
        }
        private void ObserveHud(ScanFrame frame,Scene scene,Rectangle bounds,bool requested,long now)
        {
            if(frame.InventoryObserved)return;
            frame.InventoryObserved=true;
            if (!HudArmed)
            {
                frame.HudState=!hudEnabled?InventoryState.Off:!automatic?InventoryState.NotAutomatic:
                    !hudTrusted?InventoryState.Untrusted:!query.Confirmed?InventoryState.NoHero:InventoryState.Foreground;
                BreakHud();return;
            }
            var gate=CheckPlay(frame,scene);
            if(gate!=InventoryState.None)
            {
                frame.HudState=gate;
                Rectangle verified;
                // Never read a blank frame as evidence or extend the last positive timestamp.
                if(gate==InventoryState.Blank && hudHero==query.Hero.Id && bounds==hudBounds &&
                    frame.Width==bounds.Width && frame.Height==bounds.Height && now-lastHud<=5000 &&
                    hudHistory.Count>0 && hudHistory.Last().Value.Length>0 &&
                    target.Foreground(out verified) && verified==bounds && target.HudVisible())
                {
                    plainImage=plainRun=0;AddObservation(now,Array.Empty<int>());hudGear.Clear();
                    hudNote="文字短暂缺失 · 待复核";hudDetails="";
                    nextHud=Math.Min(nextHud,now+650);
                    return;
                }
                BreakHud();hudDetails="";
                hudNote=gate==InventoryState.Shop?"关店后自动核对已购":gate==InventoryState.Offer?
                    "选定后自动核对已选":gate==InventoryState.Blank?"画面未读清":"等待普通对局画面";
                return;
            }
            if (!requested)
            {
                frame.HudState=CanRestore && now<restoreGrace?InventoryState.Restore:InventoryState.Throttled;
                return;
            }
            Rectangle actual;
            // The input snapshot was created before the worker ran. Do not
            // turn an expired batch or a manual change into a new vote.
            if(frame.HudRecent.Length!=0 && (!frame.HudKnown.SequenceEqual(query.Owned) ||
                !frame.HudRecent.SequenceEqual(offers.RecentHud(query.Owned,query.IgnoredHud,now))))
            {
                frame.HudChecked=false;
                frame.HudState=InventoryState.Untrusted;
            }
            if(frame.FirstOfferUntil!=0 && (frame.HudKnown.Length!=0 || frame.HudOffered.Length!=1 ||
                frame.HudFirstProof!=frame.HudOffered[0] ||
                FirstSlotPermission(frame.HudOffered,now)!=frame.FirstOfferUntil))
            {
                frame.HudChecked=false;
                frame.HudState=InventoryState.Untrusted;
            }
            if (!frame.HudChecked || frame.Width!=bounds.Width || frame.Height!=bounds.Height ||
                !target.Foreground(out actual) || actual!=bounds || !target.HudVisible())
            {
                if(frame.HudChecked)frame.HudState=InventoryState.Foreground;
                else if(frame.HudState==InventoryState.None)frame.HudState=InventoryState.MissingPixels;
                BreakHud();hudNote="未能核对底部图标";hudDetails="";return;
            }
            if (hudBounds!=bounds || hudHero!=query.Hero.Id || now-lastHud>10000) BreakHud();
            hudHero=query.Hero.Id;hudBounds=bounds;lastHud=now;
            int outside=offers.FilterImages(frame,query.Owned,query.IgnoredHud,now);
            var picks=VoteCards(frame,scene,now);
            int image=IndependentImage(frame,query.Owned);
            var items=AdvanceHud(hudGear,frame.HeldItems);
            int added=0;
            updatingFromScan=true;
            try {added=query.AddHudCards(picks);}
            finally {updatingFromScan=false;}
            int[] held=query.Owned;
            if(added==1 && image!=0 && held.Contains(image))offers.ResolveImage(image,held,query.IgnoredHud);
            frame.HudAdded=added;
            if(frame.HudState!=InventoryState.Limit)
            {
                var fresh=frame.HudIds.Where(id=>!held.Contains(id) && !query.IgnoredHud(id)).ToArray();
                frame.HudState=added>0?InventoryState.Confirmed:
                    fresh.Any(id=>hudCards[id]>=3)?InventoryState.Limit:
                    fresh.Length>0?InventoryState.Confirming:
                    frame.HudAmbiguous>0?InventoryState.Ambiguous:
                    frame.HudIds.Any(query.IgnoredHud)?InventoryState.Ignored:
                    frame.HudIds.Length>0?InventoryState.AlreadyHeld:InventoryState.NoHit;
                if(fresh.Length>0)frame.HudEvidence=fresh.Max(id=>hudCards[id]);
            }
            var candidates=items.Where(id=>!mutedGear.Contains(id) && !bought.Contains(id) &&
                (GearCatalog.Legendary(id) || GearCatalog.Boots(id)) && !string.IsNullOrEmpty(GearCatalog.Name(id))).ToArray();
            // Slot order is not purchase order. Never infer the first legendary
            // from a set of several new possibilities, or resolve conflicts by position.
            Func<int,bool> big=id=>GearCatalog.Legendary(id) && !GearCatalog.Boots(id);
            // Once two finished items are stable together, a later missed slot
            // cannot establish which one came first. Wait for a manual first item.
            if (!bought.Any(big) && items.Count(big)>1) firstUnknown=true;
            bool ambiguous=!bought.Any(big) && (firstUnknown || frame.HeldItems.Count(big)>1);
            int before=bought.Count;
            frame.ItemVotes=frame.HeldItems.Select(id=>hudGear[id]).ToArray();
            frame.ItemReasons=new ItemCheck[frame.HeldItems.Length];
            for(int i=0;i<frame.HeldItems.Length;i++)
            {
                int id=frame.HeldItems[i];
                var reason=mutedGear.Contains(id)?ItemCheck.Undone:
                    bought.Contains(id)?ItemCheck.AlreadyHeld:
                    frame.ItemVotes[i]<3?ItemCheck.Confirming:
                    !candidates.Contains(id)?ItemCheck.Unsupported:
                    bought.Count>=6?ItemCheck.Limit:
                    ambiguous && big(id)?ItemCheck.FirstUnknown:
                    bought.Any(x=>Incompatible(x,id,held)) ||
                        candidates.Any(x=>x!=id && Incompatible(x,id,held))?ItemCheck.Conflict:ItemCheck.Added;
                frame.ItemReasons[i]=reason;
                if(reason==ItemCheck.Added) {bought.Add(id);if(processingFrame)EditableArchive?.Item(id,true);}
            }
            if (bought.Count!=before || added!=0)
            {
                RefreshPlan();SyncPanels();FollowStatus();
            }
            hudNote=ambiguous && candidates.Any(big)?"多件装备，请手记首件":
                added>0?"已补记 "+added+" 卡 · 共 "+held.Length+" 卡":
                frame.HudState==InventoryState.Limit?"超过六张，请手动核对":
                frame.HudState==InventoryState.Ignored?"已忽略撤销的卡":
                frame.HudState==InventoryState.Ambiguous && offers.HasTwins(held)?"同图 · 请按批补记":
                frame.HudState==InventoryState.Ambiguous?
                    (frame.HudDiagnostics.Length==8 && frame.HudDiagnostics[0]>0?"共图缺候选":
                     frame.HudDiagnostics.Length==8 && frame.HudDiagnostics[1]>0?"共图多候选":"图标难区分")+" · 可补记":
                frame.HudState==InventoryState.Confirming?"识别 "+frame.HudIds.Length+" 卡 · 复核 "+frame.HudEvidence+"/3":
                outside>0?"候选不符 · 可按批补记":
                frame.HudState==InventoryState.NoHit?"未匹配卡片 · 可按轮补记":
                "本局已记 "+held.Length+" 卡 · "+bought.Count+" 件";
            hudDetails=frame.HudAmbiguous>0 || outside>0?
                "请核对已选，漏记可点卡名补记。":added>0?"点击已选卡可撤销。":"";
            if(frame.HudState==InventoryState.Confirming) nextHud=Math.Min(nextHud,now+650);
        }
        #endregion

        private readonly AutoRound tracker=new AutoRound();
        private bool autoRounds=true,seeded,updatingFromScan;
        private int[] stableDeal=Array.Empty<int>();
        private bool deferRound;
        private int startRound=1;
        private bool Tracking => autoRounds && automatic && target!=null && !target.Synthetic && managedStage!=1;

        private void ResetRounds()
        {
            ResetClick();
            stableDeal=Array.Empty<int>();deferRound=false;
            tracker.Reset();
            seeded=false;
            startRound=1;
            if (Tracking) StartRounds();
        }
        private void StartRounds()
        {
            if (!Tracking || seeded) return;
            tracker.Seed(startRound);
            seeded=true;
            if (query.Round!=tracker.Round) query.SetRound(tracker.Round);
        }
        private void InterruptRounds()
        {
            ResetClick();
            ResetOutcome();clientResult.Reset();
            // The old frame is no longer usable. Retain the match, not its live candidates.
            liveStage="";provisional=Array.Empty<int>();visibleHeroes=Array.Empty<int>();
            benchNote="";lastApplied="";
            rejectRun=0;ForgetEvidence();BreakHud();offers.Unclear();
            if (seeded) tracker.LostFocus(clock.ElapsedMilliseconds);
        }
        private void ChooseRound(int round)
        {
            ResetClick();
            stableDeal=Array.Empty<int>();deferRound=false;
            ledger.Interrupt();journal?.Interrupt();
            autoRounds=round!=0;
            tracker.Reset();
            seeded=false;
            startRound=Math.Max(1,round);
            query.SetRound(round);
            StartRounds();
            next=0;
            State(autoRounds?"已设置起点。开启自动监测后按画面推测，可随时纠正。":
                "已固定"+(round==0?"全轮汇总":"第 "+round+" 轮")+"，自动监测开关不变。");
        }
        // A confirmed hero or an inventory cooldown must not turn off level checks.
        private bool LevelArmed => Tracking && levelTrusted && inFront && !waiting && !matchEnded &&
            !closing && target.MatchClient;

        private bool LevelScene(ScanFrame f,Scene scene)
        {
            if (!MayReadHud(f) || !MayUseHud(scene) || scene.DraftContext || scene.Partial!=null) return false;
            foreach (var line in f.Lines)
            {
                string t=line.Text.Replace(" ","");
                if (t=="胜利" || t=="失败" || t.Contains("退出游戏") || t.Contains("返回大厅") ||
                    t.Contains("选择皮肤") || t.Contains("选择你的皮肤") || t.Contains("皮肤选择") ||
                    t.Contains("更换皮肤") || t.Contains("调整符文") || t.Contains("已锁定")) return false;
            }
            int n=scene.Cards.Count;
            if (n==3 || n==4) return f.CardLayout==0 || f.CardLayout==n;
            return CheckPlay(f,scene)==InventoryState.None;
        }

        private bool LevelArea(WindowTarget window,int version,Rectangle bounds,ScanFrame f)
        {
            Rectangle actual;
            return version==generation && f.Width==bounds.Width && f.Height==bounds.Height &&
                window.Foreground(out actual) && actual==bounds && window.HudVisible() && version==generation;
        }

        private void ObserveRound(ScanFrame f,Scene scene,long now,Rectangle bounds)
        {
            f.LevelAssisted=false;
            if (f.Level!=0 && (f.Level<1 || f.Level>18 || !LevelArmed || !LevelScene(f,scene))) f.Level=0;
            if (f.Level!=0 && !LevelArea(target,generation,bounds,f))
            {
                f.Level=0;
                tracker.LostFocus(now);
                return;
            }
            if (!Tracking || !inFront) return;
            int before=tracker.Round;
            tracker.Observe(f,scene,now,f.Level);
            f.LevelAssisted=tracker.Round>before && tracker.Hint.Contains("依等级");
            deferRound=false;
            if (scene.Partial==null && (scene.Cards.Count==3 || scene.Cards.Count==4))
            {
                var ids=scene.Cards.Select(c=>c.Id).ToArray();
                if (tracker.Hint.Contains("待复核"))
                    deferRound=Math.Min(ids.Length,stableDeal.Length)-ids.Intersect(stableDeal).Count()>=2;
                else if (!tracker.Hint.Contains("冲突")) stableDeal=ids;
            }
            if (tracker.Round==query.Round) return;
            continuity.Clear();
            updatingFromScan=true;
            try { query.SetRound(tracker.Round); }
            finally { updatingFromScan=false; }
        }

        private string ShortContext()
        {
            string hero=DraftStatus.Length>0?DraftStatus:query.Confirmed?query.Hero.Name:target!=null?"本人未确认":"离线查询";
            return hero+"  ·  "+(query.Round==0?"全轮次":"第 "+query.Round+" 轮")+"  ·  已选 "+query.Owned.Length+" 张";
        }
        private void UpdateContext()
        {
            FollowStatus();
            SelfStatus();HudStatus();
            contextLabel.Text=ShortContext()+"  ·  "+(show?"浮窗开":"浮窗关");
        }
        private string NoOffer(ScanFrame f,Scene scene)
        {
            if (scene.Status.Contains("冲突")) return "场景冲突";
            if (scene.Status.Contains("选人")) return "选人未确认英雄";
            if (scene.Status.Contains("异常")) { return "识别结果异常"; }
            if (f.CardLayout==3 || f.CardLayout==4 || CardFusion.Summary(f).Length!=0 ||
                (f.CardText.Count>0 && f.IconScores.Values.Any(column=>column!=null && column.Count>0)))
            {
                return "卡面未读全";
            }
            return "未见卡面，等待候选";
        }
        private void TogglePickKeys()
        {
            pickEnabled=!pickEnabled;
            ReleaseOffer();
            pickSwitch.Text=pickEnabled?"快捷记卡 · 开":"快捷记卡 · 关";
            Mark(pickSwitch,pickEnabled);
            State(pickEnabled?"精确完整卡面出现后按 Ctrl + Shift + 1–4，按从左到右的位置记卡。请保持卡面直到复核。":
                "已关闭快捷记卡，仍可在对比页确认已选。");
        }
        private void ReleaseOffer()
        {
            for(int i=0;i<registeredColumns;i++) Native.UnregisterHotKey(Handle,PickKey+i);
            registeredColumns=0;offerUntil=0;offer=Array.Empty<int>();
        }
        private bool ExactOffer(ScanFrame f,Scene scene,Rectangle bounds,long start)
        {
            int n=scene.Cards.Count;
            if(!pickEnabled || !show || !query.Confirmed || f.CardLayout!=n ||
                (Tracking && tracker.Hint.Contains("冲突")) ||
                clock.ElapsedMilliseconds-start>=FreshOfferMs || !ReliableDeal(f,scene,bounds)) return false;
            int[] held=query.Owned;
            return held.Length<Book.MaxOwned && scene.Cards.All(c=>!held.Contains(c.Id));
        }
        // A displayed suggestion is not a selection. Only a verified full
        // offer may reach the round ledger or arm a confirmation shortcut.
        private bool ObserveDeal(ScanFrame f,Scene scene,Scene partial,Rectangle bounds,long now,long start)
        {
            if(f.DealObserved)return false;
            f.DealObserved=true;
            Rectangle live;
            if(target==null || !target.MatchClient || target.Synthetic || !inFront || waiting || matchEnded ||
                f.Width!=bounds.Width || f.Height!=bounds.Height || !target.Foreground(out live) || live!=bounds)
                return false;
            bool full=ReliableDeal(f,scene,bounds);
            if(automatic)
            {
                if(full)offers.ObserveFull(scene.Cards.Select(c=>c.Id).ToArray(),now,
                    hudTrusted,f,now-start<FreshOfferMs,FirstContext(now) && scene.Owned.Count==0 &&
                    !scene.PresentationOnly && !scene.DraftContext && scene.Cards.Select((card,i)=>
                        Math.Abs(card.X*f.Width-f.Width*.5-(i-(scene.Cards.Count-1)*.5)*.34*f.Height)).All(d=>d<=.035*f.Height));
                else
                {
                    // A lone title or unrelated scene can block HUD scanning
                    // without invalidating the last complete offer.
                    if(hudTrusted && partial==null && now-start<FreshOfferMs &&
                        ValidDeal(f,scene,bounds,true))
                    {
                        if(!offers.Corroborated(f,scene,now,FirstContext(now)))offers.Unclear(true);
                    }
                    else if(f.CardLayout!=0 && partial==null && scene.Partial==null &&
                        CardContinuity.Ambiguous(scene) && hudTrusted)
                        offers.LayoutOnly(f.CardLayout,now,f,FirstContext(now) && now-start<FreshOfferMs);
                    else if(f.CardLayout!=0 || scene.Partial!=null || scene.Cards.Count>0 ||
                        f.CardText.Count!=0 || f.IconScores.Count!=0)offers.Unclear(true);
                    else offers.Battle(scene.Shop,CheckPlay(f,scene)==InventoryState.None);
                }
            }
            return full;
        }
        private bool ReliableDeal(ScanFrame f,Scene scene,Rectangle bounds)
            => ValidDeal(f,scene,bounds,false);
        private bool ValidDeal(ScanFrame f,Scene scene,Rectangle bounds,bool approximate)
        {
            int n=scene.Cards.Count;
            if (target==null || !target.MatchClient || !inFront ||
                f.Width!=bounds.Width || f.Height!=bounds.Height || (f.CardLayout!=0 && f.CardLayout!=n) || (n!=3 && n!=4) ||
                scene.Shop || scene.PracticeSurface || scene.Partial!=null || scene.Heroes.Count>0 || f.Bench.Count>0 ||
                scene.Status.Contains("近似")!=approximate || scene.Status.Contains("冲突") || scene.Status.Contains("演示") ||
                scene.Status.Contains("未确认")) return false;
            return scene.Cards.Select(c=>c.Id).Distinct().Count()==n && scene.Cards.All(c=>
                c.X>0 && c.X<1 && !scene.Owned.Contains(c.Id) &&
                Book.Augments.Any(a=>a.Id==c.Id && a.Name==c.Label)) &&
                scene.Cards.Zip(scene.Cards.Skip(1),(a,b)=>a.X<b.X).All(ok=>ok);
        }
        private bool OfferCurrent()
        {
            Rectangle bounds;
            return registeredColumns!=0 && pickEnabled && inFront && target!=null && target.MatchClient &&
                show && overlay.Visible && offerHero==query.Hero.Id && query.Confirmed && offerRound==query.Round &&
                clock.ElapsedMilliseconds<offerUntil && target.Foreground(out bounds) && bounds==lastBounds && TrustedFront(target,bounds);
        }
        private void ArmOffer(ScanFrame f,Scene scene,Rectangle bounds,long start)
        {
            Rectangle actual;
            if (!pickEnabled || !overlay.Visible || !ExactOffer(f,scene,bounds,start) ||
                !target.Foreground(out actual) || actual!=bounds) {ReleaseOffer();return;}
            int[] ids=scene.Cards.Select(c=>c.Id).ToArray();
            if (!offer.SequenceEqual(ids)) ReleaseOffer();
            while(registeredColumns<ids.Length)
            {
                if (!Native.RegisterHotKey(Handle,PickKey+registeredColumns,0x4006,Keys.D1+registeredColumns))
                {
                    ReleaseOffer();pickEnabled=false;
                    pickSwitch.Text="快捷记卡 · 冲突";
                    Mark(pickSwitch,false);
                    return;
                }
                registeredColumns++;
            }
            offer=ids;offerHero=query.Hero.Id;offerRound=query.Round;
            offerUntil=Math.Min(expires,start+FreshOfferMs);
        }
        private void ConfirmColumn(int slot)
        {
            ResetClick();
            if (slot<0 || slot>=registeredColumns || !OfferCurrent()) {ReleaseOffer();return;}
            if (busy || pending!=0) {State("正在识别，请在卡面稳定后重试，或在对比页手选。");return;}
            // Explicit intent only. Re-read all columns and the same foreground client.
            Scan(null,lastBounds,true,slot);
        }
        private void Register()
        {
            onceBound=Native.RegisterHotKey(Handle,OnceKey,0x4006,Keys.F8);
            autoBound=Native.RegisterHotKey(Handle,AutoKey,0x4006,Keys.F9);
            keyLabel.Text="Ctrl + Shift + F8  单次短显"+(onceBound?"":"（被占用）")+"      Ctrl + Shift + F9  持续刷新 / 暂停"+(autoBound?"":"（被占用）");
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x02E0 && preferredScale>0 && !layingOut && m.LParam!=IntPtr.Zero)
            {
                // WM_DPICHANGED supplies physical outer bounds. Copy before forwarding.
                var r=new int[4];
                System.Runtime.InteropServices.Marshal.Copy(m.LParam,r,0,4);
                var suggested=Rectangle.FromLTRB(r[0],r[1],r[2],r[3]);
                int dpi=(int)(m.WParam.ToInt64()&65535);
                base.WndProc(ref m);
                ApplyMonitor(dpi,Screen.FromRectangle(suggested).WorkingArea,suggested);
                return;
            }
            if((m.Msg==0x007E || m.Msg==0x001A || m.Msg==0x0047) && Visible && TopLevel && !layingOut && preferredScale>0)
            {
                base.WndProc(ref m);
                RefreshMonitor(false);
                return;
            }
            if (m.Msg==0x312 && target!=null)
            {
                if (m.WParam.ToInt32()==OnceKey) { RequestOnce(); return; }
                if (m.WParam.ToInt32()==AutoKey) { ToggleAuto(); return; }
                int slot=m.WParam.ToInt32()-PickKey;
                if(slot>=0 && slot<4) {ConfirmColumn(slot);return;}
            }
            base.WndProc(ref m);
        }
        private bool ShopReady(Scene scene)
        {
            return scene.Shop && query.Confirmed && !matchEnded && !waiting && managedStage!=1 &&
                !scene.DraftContext && scene.Heroes.Count==0 && scene.Cards.Count==0 && scene.Partial==null &&
                !scene.PracticeSurface;
        }

        private void HideOverlay(LogReason cause=LogReason.Changed)
        {
            ReleaseOffer();
            continuity.Clear();
            ForgetDraft();
            bool wasVisible=overlay.Visible;
            if (expires!=0 || wasVisible) overlay.Clear();
            if(wasVisible)Note(LogEvent.Overlay,cause);
            expires=0;
        }
        private void CancelScan()
        {
            ResetClick();
            ResetOutcome();clientResult.Reset();
            ClearPortraitIssue();ForgetEvidence();BreakHud();hudNote=hudDetails="";offerProbes=0;
            gaps.Reset();generation++;
            pending=0; lastApplied="";
            HideOverlay();
        }
        // Discovery is started only by the normal GUI entry point. Standalone
        // controls and installation checks never inspect preferences.
        private readonly Button discoveryButton;
        private string discoveryOff;
        private bool discover,discoveryEnabled,verifiedFront;
        private int managedStage,candidateStage;
        private WindowTarget possible;
        private Rectangle possibleArea;
        private long probeAt,candidateAt;
        internal void AttachAutomatic(string settings)
        {
            archiveEnabled=AutoArchive.Enabled;ArchiveHint();
            if(string.IsNullOrEmpty(settings) || !Path.IsPathRooted(settings))return;
            ReadClickSetting(settings);
            ReadBorderPreference(settings);
            discoveryOff=Path.Combine(settings,"Automatic.off");
            try
            {
                try { File.GetAttributes(discoveryOff); }
                catch(FileNotFoundException) { discoveryEnabled=true; }
                catch(DirectoryNotFoundException) { discoveryEnabled=true; }
                discover=false;
                State(discoveryEnabled?"未开始识别。点击「开始识别」后自动连接前台游戏。":"全自动已关，可自行绑定窗口。");
            }
            catch(Exception) { discover=discoveryEnabled=false;State("无法读取自动设置，已保持关闭。"); }
        }
        private void ToggleDiscovery()
        {
            if(discoveryOff==null) {State("无法使用本地设置目录，请手动绑定。");return;}
            bool enable=!discoveryEnabled;
            if(!enable)
            {
                ClearSettlement();knownClient=null;knownClientBirth=0;
                if(managedStage!=0)Stop("已停止全自动。");
                ForgetSkin();discover=false;ForgetCandidate();
            }
            try
            {
                if(enable)
                {
                    if(target!=null || waiting)
                    {
                        State("当前由手动绑定接管，请先点「停止并解绑」，再开启全自动。");return;
                    }
                    File.Delete(discoveryOff);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(discoveryOff));
                    using(var file=new FileStream(discoveryOff,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read)){}
                }
                discoveryEnabled=enable;
                discover=false;
                probeAt=0;
                State(enable?"已开启全自动连接。点击识别按钮后生效。":"已记住关闭设置。手动绑定仍可使用。");
            }
            catch(Exception)
            {
                State("无法保存全自动设置，本次自动切换已停止。请检查权限后重试，重启将使用原设置。");
            }
        }
        private void ForgetCandidate()
        {
            possible=null;candidateAt=0;candidateStage=0;verifiedFront=false;
        }
        private void Discover(long now)
        {
            if(!discover || closing || now<probeAt || waiting || (target!=null && managedStage==0))return;
            probeAt=now+300;
            WindowTarget window;
            int stage;
            try {stage=AutoTarget.Probe(out window);}
            catch(Exception) {Stop("窗口核验不可用，已停止全自动。");return;}
            Rectangle bounds;
            if((stage!=1 && stage!=2) || window==null || window.Synthetic ||
                window.MatchClient!=(stage==2) || !window.Foreground(out bounds))
            {
                ForgetCandidate();
                return;
            }
            if(stage==1)ClientIdentity(window,AutoTarget.ClientBirth(window));
            else if(receipt!=null)ClearSettlement(SettlementStep.ClientNewGame);
            if(managedStage==stage && window.SameAs(target))
            {
                ForgetCandidate();verifiedFront=true;
                return;
            }
            // Never replace a live game on Alt+Tab. The pinned process handle,
            // not disappearance of its HWND, decides whether the match ended.
            verifiedFront=false;
            if(busy || (managedStage==2 && (stage!=2 || !automatic || target==null ||
                !window.ReplacesDestroyed(target)))) { ForgetCandidate();return; }
            if(possible==null || !window.SameAs(possible) || stage!=candidateStage ||
                bounds!=possibleArea || now-candidateAt>1300)
            {
                possible=window;possibleArea=bounds;candidateStage=stage;candidateAt=now;
                return;
            }
            if(now-candidateAt<280)return;
            ForgetCandidate();
            Rectangle check;
            if(!window.CanBind() || !window.Foreground(out check) || check!=bounds)return;
            // The OS may recreate only the HWND during a mode change. The old
            // process must still be pinned and live. Never follow a different PID here.
            if(managedStage==2)
            {
                if(!follower.Armed || !TrustedFront(window,bounds) || !window.ReplacesDestroyed(target) ||
                    follower.OriginalEnded() || !follower.Armed)return;
                CancelScan();InterruptRounds();ForgetSkin();tools.ResetSession();
                target=window;matchWindow=window.Handle;verifiedFront=true;inFront=false;
                sources.Items.Clear();sources.Items.Add(window);sources.SelectedIndex=0;
                next=nextHud=0;VerifyHud();Note(LogEvent.Bind);
                State("同局窗口已重建，重新核对画面。");
                return;
            }
            int handoff=stage==2 && autoSelf && now-skinAt<=60000 &&
                (managedStage==1 || relayUntil>0 && now<=relayUntil)?PendingDraft:0;
            ForgetSkin();
            if(target!=null)Stop("正在切换到可信前台窗口。",false,true);
            if(stage==2 && !follower.Arm(window)) {Stop("对局进程核验失败，已停止全自动。");return;}
            if(!window.Foreground(out check) || check!=bounds) {follower.Clear();return;}
            managedStage=stage;verifiedFront=true;
            if(stage==2 && (matchEnded || matchWindow!=IntPtr.Zero && matchWindow!=window.Handle))
            {
                ResumeMatch(window,bounds,now);
                StartPreview(handoff,now);
                return;
            }
            target=window;automatic=true;inFront=false;next=0;
            if(stage==2) {matchWindow=window.Handle;matchEnded=false;VerifyHud();StartRounds();}
            Register();Note(LogEvent.Bind);
            State(stage==1?"客户端已连接，等待选人。":"已接入对局，自动识别中。");
            StartPreview(handoff,now);
        }
        private bool TrustedFront(WindowTarget window,Rectangle bounds)
        {
            if(managedStage==0)return true;
            WindowTarget live;Rectangle actual;
            try
            {
                return AutoTarget.Probe(out live)==managedStage && live!=null && live.SameAs(window) &&
                    live.Foreground(out actual) && actual==bounds;
            }
            catch(Exception){return false;}
        }
        private readonly Button nextGame,restore;
        private readonly MatchFollower follower=new MatchFollower();
        private bool continuous=true, waiting;
        private long nextPoll;
        private Action previousMatch;
        private int previousHero;
        private bool CanRestore => previousMatch!=null && target!=null && target.MatchClient &&
            !(reconnectJournal?.Finished??false) && !(journal?.Finished??false) &&
            (!query.Confirmed || previousHero==0 || query.Hero.Id==previousHero) &&
            query.Owned.Length==0 && bought.Count==0;
        private void FollowStatus()
        {
            nextGame.Text="连续对局 · "+(continuous?"开":"关");
            Mark(nextGame,continuous);
            discoveryButton.Text=discoveryEnabled?"全自动 · 开":"全自动 · 关";
            Mark(discoveryButton,discoveryEnabled);
            restore.Visible=restore.Enabled=CanRestore;
            stopLink.Enabled=target!=null || waiting || discover;
        }
        private void ToggleNextGame()
        {
            continuous=!continuous;
            if (!continuous)
            {
                ClearSettlement();
                if (waiting) { Stop("已停止等待下一局。"); return; }
                if(managedStage!=2)follower.Clear();
            }
            else if (automatic && target!=null && target.MatchClient && managedStage!=2) follower.Arm(target);
            State(!continuous?"已关闭连续对局。":follower.Armed?"已开启连续对局，仅跟随同一程序的新前台对局。":
                "已开启连续对局。须先绑定可信对局窗口并开启自动，其他窗口不会接续。");
        }
        private void EndTarget()
        {
            if(discover && managedStage!=0)
            {
                ClientReceipt link=null;
                if(managedStage==2)
                {
                    if(!follower.OriginalEnded())
                    {
                        if(!follower.Armed) {Stop("进程核验异常，已停止自动接续。");return;}
                        if(inFront || overlay.Visible) {inFront=false;CancelScan();InterruptRounds();}
                        return;
                    }
                    link=ClosingGame(follower.OriginalBirth,follower.ConfirmedExit,
                        clock.ElapsedMilliseconds,DateTime.UtcNow.ToFileTimeUtc());
                    matchEnded=true;
                }
                bool resume=managedStage==1 || continuous;
                // The client may close while the game window is being verified.
                int relay=managedStage==1 && autoSelf?PendingDraft:0;
                long lastSeen=skinAt;
                Stop(resume?"全自动等待下一次选人或对局。":"连续对局已关，本次监测结束。",false,resume);
                if(link!=null && resume && link.Game==journal && journal.AwaitingResult)
                {
                    receipt=link;
                    TraceResult(SettlementStep.AwaitClient);
                }
                if(relay!=0)
                {
                    skinAt=lastSeen;skinCandidate=relay;skinRun=3;
                    relayUntil=clock.ElapsedMilliseconds+20000;
                }
                return;
            }
            if (target.MatchClient) matchEnded=true;
            bool wait=continuous && automatic && target.MatchClient && follower.Armed && !closing;
            Stop(wait?"本局窗口已关闭，等待同一程序的下一局。候选仍可补记。":
                "窗口已关闭或标题已变化，已解除绑定。候选保留，可按轮补记。",wait);
        }
        private void PollNext(long now)
        {
            if (!waiting || !continuous || busy || now<nextPoll) return;
            nextPoll=now+400;
            if (!follower.Armed) { Stop("连续对局已停止，请重新绑定。");return; }
            var nextTarget=follower.Poll();
            if (!follower.Armed) { Stop("接续验证已停止，请重新绑定。");return; }
            if (nextTarget==null) return;
            Rectangle bounds;
            if (!nextTarget.MatchClient || !nextTarget.CanBind() || !nextTarget.Foreground(out bounds))
                { Stop("接续窗口已变化，请重新绑定。"); return; }
            ResumeMatch(nextTarget,bounds,now);
        }
        private void ResumeMatch(WindowTarget nextTarget,Rectangle bounds,long now)
        {
            // Snapshot only when leaving the old match, including late backfills.
            int hero=query.Confirmed?query.Hero.Id:previousHero;
            var picks=query.SavePicks();var choices=ledger.SaveChoices();var waveHistory=offers.Save();
            int[] items=bought.ToArray(),suppressed=mutedGear.ToArray();
            bool unknownOrder=firstUnknown;
            int mode=focus,round=query.Round;
            bool hasData=query.Owned.Length>0 || items.Length>0 || round>1 ||
                Enumerable.Range(0,5).Any(r=>ledger.Candidates(r).Length>0);
            Rectangle actual;
            if (!nextTarget.Foreground(out actual) || actual!=bounds)
                { Stop("接续窗口已变化，请重新绑定。");return; }
            // Poll owns the new process now. Do not clear, re-arm or select a
            // target from the window list during this transition.
            CancelScan();
            var priorJournal=journal;
            query.ResetMatch();
            if (!nextTarget.Foreground(out actual) || actual!=bounds)
            {
                picks();choices();waveHistory();bought.AddRange(items);mutedGear.UnionWith(suppressed);firstUnknown=unknownOrder;focus=mode;planKey="";
                // ResetMatch also cleared the match boundary. The restored data
                // still belongs to the ended match, even on a later manual bind.
                journal=priorJournal;
                matchEnded=true;matchWindow=IntPtr.Zero;
                query.SetRound(round);
                Stop("接续时已失焦，已保留原记录，请重新绑定。");
                return;
            }
            target=nextTarget;
            waiting=false;matchEnded=false;matchWindow=target.Handle;
            sources.Items.Clear();sources.Items.Add(target);sources.SelectedIndex=0;
            Register();
            automatic=true;next=0;VerifyHud();Note(LogEvent.Handoff);
            StartRounds();
            if (hasData)
            {
                reconnectJournal=priorJournal;
                previousHero=hero;restoreGrace=now+30000;
                previousMatch=()=>{
                    if (!query.Confirmed && hero>0) query.RestoreHero(hero);
                    picks();choices();waveHistory();bought.AddRange(items);mutedGear.UnionWith(suppressed);firstUnknown=unknownOrder;focus=mode;planKey="";
                    tracker.Reset();seeded=false;startRound=Math.Max(1,round);
                    query.SetRound(round);
                    StartRounds();
                };
            }
            State("已接续新对局。"+(hasData?"若为重连，可在记卡和记装备前点「重连恢复上局」。":""));
        }
        private void RestorePrevious()
        {
            if (!CanRestore) return;
            CancelScan();var apply=previousMatch;previousMatch=null;
            RestoreArchive();
            apply();next=0;Note(LogEvent.Restore);
            State("已恢复上局记录，请核对英雄、轮次、已选与已购。");
        }
        private void Stop(string reason,bool wait=false,bool keepDiscovery=false)
        {
            ClearSettlement();
            if(!keepDiscovery || managedStage==2) {knownClient=null;knownClientBirth=0;}
            FlushArchive();reconnectJournal=null;reconnectPending=false;
            ForgetSkin();
            if(!keepDiscovery)discover=false;
            pausedCorrection=false;liveStage="";provisional=Array.Empty<int>();ForgetCandidate();managedStage=0;
            probeAt=0;
            if(target!=null || waiting) Note(wait?LogEvent.Waiting:LogEvent.Unbind,
                wait?LogReason.Waiting:closing?LogReason.Closed:LogReason.Changed);
            waiting=wait;hudTrusted=levelTrusted=false;offers.Unbind();nextHud=restoreGrace=0;
            previousMatch=null;
            previousHero=(wait || keepDiscovery) && query.Confirmed?query.Hero.Id:keepDiscovery?previousHero:0;
            if (!wait) follower.Clear();
            nextPoll=0;
            CancelScan();
            if (onceBound) Native.UnregisterHotKey(Handle,OnceKey);
            if (autoBound) Native.UnregisterHotKey(Handle,AutoKey);
            onceBound=autoBound=automatic=inFront=false;
            if (target!=null && !target.Synthetic) ResetRounds();
            target=null;
            if (query.Confirmed && query.Origin!=HeroOrigin.Manual) query.ForgetHero();
            ClearPortraitIssue();portraitNote="";portraitScans=0;
            sources.Items.Clear(); sources.Text="";
            tools.ResetSession();
            visibleHeroes=new int[0];
            benchNote="";
            if (page==2 && !closing) SyncPanels();
            lastResult="";
            keyLabel.Text="自动连接失败？点「手动连接」，选择游戏窗口后连接。";
            State(reason);
        }
        private void State(string message)
        {
            UpdateContext();
            state.Text=IsPaused?(freshStart?"○ 未开始":"○ 已暂停"):
                waiting?"◌ 等待下一局":target==null?"◌ 等待游戏":inFront?"● 识别中":"◌ 等待前台";
            state.ForeColor=automatic && !inFront?Gold:IsPaused?Soft:Mint;
            state.BackColor=IsPaused?Ink.Panel:Selected;
            targetLabel.Text=target==null?(waiting?"等待下一局":discover?"全自动已开，等待游戏进入前台。":
                discoveryEnabled?"点击识别按钮后自动连接前台游戏。":"未连接。打开全自动或手动选择游戏窗口。"):
                (managedStage==1?"选人客户端":managedStage==2?"对局窗口":"手动连接")+
                (automatic?inFront?" · 正在识别":" · 等待前台":" · 已暂停");
            targetLabel.ForeColor=automatic?Mint:Soft;
            UpdateLive();
            if(section!=1)Say(target!=null && automatic && inFront ? ShortContext() : message);
        }
        private void Pick()
        {
            RefreshChoices(HexDesk.WindowTarget.ListAvailable(Handle));
        }
        private static int TitleRank(string value)
        {
            if (HexDesk.WindowTarget.MatchTitle(value)) return 0;
            switch(value)
            {
                case "League of Legends":
                case "英雄联盟":
                case "英雄联盟客户端": return 1;
                default: return 2;
            }
        }
        private void RefreshChoices(IEnumerable<WindowTarget> available)
        {
            sources.BeginUpdate();
            try
            {
                sources.Items.Clear();
                foreach (var item in available.OrderBy(x=>TitleRank(x.Caption))) sources.Items.Add(item);
                // Ranking is not consent. Refreshing never selects or binds a new target.
                sources.SelectedIndex=-1;
            }
            finally { sources.EndUpdate(); }
            if (target!=null) State("列表已刷新，原绑定和监测模式已保留。仅更换目标时需要重新绑定。");
            else State(sources.Items.Count==0?"暂无可选窗口。请先还原目标窗口。":"请打开下拉框自行选择目标，再点「连接并识别」。");
        }
        private void BindSelected(bool start)
        {
            var selection=sources.SelectedItem as WindowTarget;
            if (selection==null || selection.Synthetic || !selection.CanBind())
            {
                State("请刷新列表，在下拉框里选择一个可见、未最小化的窗口。");
                return;
            }
            Bind(selection);
            if (!selection.SameAs(target)) return;
            if (start && !automatic) ToggleAuto();
            else if (start) State("自动已开，无需重复启动。切回目标窗口即可。");
        }
        private void Bind(WindowTarget selected)
        {
            if (selected==null || !selected.CanBind()) { State("请刷新并选择有效的窗口。"); return; }
            discover=false;managedStage=0;ForgetCandidate();
            if (selected.SameAs(target))
            {
                State(automatic?"同一窗口已开启自动。可在常用设置暂停。":"同一窗口已绑定，仍为手动模式。");
                return;
            }
            if (!selected.Synthetic) Stop("切换目标");
            if(selected.MatchClient)
            {
                if(matchEnded || (matchWindow!=IntPtr.Zero && matchWindow!=selected.Handle)) query.ResetMatch();
                matchWindow=selected.Handle;matchEnded=false;
            }
            target=selected;Note(LogEvent.Bind);
            if (!selected.Synthetic)
            {
                sources.Items.Add(selected);
                sources.SelectedIndex=0;
            }
            Register();
            State((onceBound && autoBound ? "" : "部分热键不可用，请检查按键冲突。")+"已连接，切回游戏即可。");
        }
        private void ToggleConnection()
        {
            bool open=!manualRow.Visible;
            manualRow.Visible=open;
            keyLabel.Visible=!open;
            manualButton.Text=open?"收起连接   ∧":"手动连接   ⌄";
            if(!open)
            {
                sources.Items.Clear();
                connect.Enabled=false;
            }
        }
        private void RequestOnce()
        {
            ResetClick();
            if (target==null) { State("请先连接游戏窗口。"); return; }
            StartRecognition();
            pending=clock.ElapsedMilliseconds+12000;
            State(busy?"已排入一次手动识别。请保持目标在前台。":"请在 12 秒内切换到目标窗口，前台确认后识别一次。");
            Tick();
        }
        private void ToggleAuto()
        {
            if(target==null && discoveryEnabled && !waiting)
            {
                if(discover)ClearSettlement();
                if(!discover) StartRecognition();
                ForgetSkin();discover=!discover;ForgetCandidate();probeAt=0;
                State(discover?"已恢复全自动。":"已暂停，点「恢复识别」继续。");return;
            }
            if (target==null) { State("请先选择并绑定窗口。"); return; }
            if(!automatic)
            {
                if(!target.Synthetic && !target.Exists())
                {
                    bool resume=managedStage!=0 && discoveryEnabled && (managedStage==1 || continuous);
                    if(target.MatchClient)matchEnded=true;
                    Stop(resume?"原窗口已关闭，正在重新连接游戏。":"原窗口已关闭，请重新选择游戏窗口。",false,resume);
                    if(resume){StartRecognition();discover=true;State("等待新的前台游戏窗口。");}
                    return;
                }
                StartRecognition();
            }
            pausedCorrection=automatic && (PortraitHelp.Length>0 || entryHero!=0);
            CancelScan();
            automatic=!automatic;hudTrusted=levelTrusted=false;
            if(managedStage!=0){discover=automatic;ForgetCandidate();probeAt=0;}
            next=0;
            if (!automatic) { ClearSettlement();inFront=false;ForgetSkin();follower.Clear(); InterruptRounds(); tools.ResetSession(); }
            else
            {
                if(managedStage==2)
                {
                    if(!follower.Arm(target)){Stop("重新核验失败，自动监测已停止。");return;}
                }
                else if (continuous && target.MatchClient) follower.Arm(target);
                VerifyHud();StartRounds();
            }
            Note(automatic?LogEvent.Automatic:LogEvent.Pause);
            State(automatic?"自动已开，保留候选。"+(pickEnabled?"快捷记卡已开，请核对后按 Ctrl + Shift + 数字。":"快捷记卡关，点「按轮补记」确认实际已选。"):"已暂停自动监测，候选保留，可按轮补记。");
        }
        private void Tick()
        {
            if (closing) return;
            if (!busy && requestedRank!=null) { ApplyRank(); ShowData(); }
            TickArchive();RefreshLog();PollBorder();
            if(page==4 && log!=null && lastHintState!=log.State)UpdateLive();
            long now=clock.ElapsedMilliseconds;
            if(receipt!=null)ClientTime(now);
            ExpireSkin(now);
            // An explicit single shot may still be awaiting foreground or expiry.
            // A paused binding alone must never trigger even a window probe.
            if(IsPaused && pending==0 && expires==0 && (!busy || generation!=readingVersion))return;
            Discover(now);
            if (target==null) { PollNext(now); return; }
            if (!target.Exists())
            {
                if (busy && readingVersion==generation)
                {
                    // Await the worker's error classification before enabling
                    // handoff. Protection failures always override normal exit.
                    pending=0;inFront=false;HideOverlay(LogReason.Closed);
                    return;
                }
                EndTarget();return;
            }
            Rectangle bounds;
            bool front=target.Foreground(out bounds);
            if(managedStage!=0 && front)
            {
                if(!automatic && pending!=0)verifiedFront=TrustedFront(target,bounds);
                front=verifiedFront;
            }
            if (registeredColumns!=0 && (!front || bounds!=lastBounds || now>=offerUntil)) ReleaseOffer();
            if (front && readingArea!=bounds && (generation==readingVersion ||
                (!busy && inFront && !readingArea.IsEmpty)))
            {
                readingArea=bounds;
                InterruptRounds();
                gaps.Reset();generation++; lastApplied=""; next=0;
                Note(LogEvent.Moved);HideOverlay(LogReason.Moved);
            }
            if (expires!=0 && (now>=expires || !front || bounds!=lastBounds))
                HideOverlay(!front?LogReason.Blur:bounds!=lastBounds?LogReason.Moved:LogReason.Expired);
            if(front && automatic && show && draftTarget!=null && overlay.Visible && lastBounds==bounds &&
                target.SameAs(draftTarget) && bounds==draftBounds && draftSlots.Temporary)
            {
                var fresh=draftSlots.Expire(now);
                if(fresh!=null)
                {
                    if(fresh.Heroes.Count==0)HideOverlay(LogReason.Expired);
                    else
                    {
                        overlay.Present(bounds,fresh,0,query.Round,query.Owned);
                        Note(LogEvent.Overlay,LogReason.Expired);
                    }
                }
            }
            if (pending!=0 && now>pending)
            {
                pending=0;
                string reason=front?"上一帧仍在处理，单次请求已超时":"12 秒内未切回目标，单次请求已取消";
                State(reason);
            }
            if (managedStage!=0 && !front)verifiedFront=false;
            if(managedStage==1 && !front && PendingDraft==0)ForgetSkin();
            if (inFront!=front)
            {
                inFront=front;Note(front?LogEvent.Focus:LogEvent.Blur);
                if (!front)
                {
                    HideOverlay();
                    InterruptRounds();
                    gaps.Reset();generation++; lastApplied="";
                    State("目标已失焦，浮窗已隐藏。"+(automatic?"切回目标后自动继续。":"切回后可用单次热键。"));
                }
                else { next=0; State(automatic?"前台目标已确认。":"已就绪，按 Ctrl + Shift + F8 识别。"); }
            }
            if (!inFront || busy || (pending==0 && (!automatic || now<next))) return;
            // The target may have moved or become protected since the last
            // discovery tick. A zero probe never starts a capture.
            if(managedStage!=0 && !TrustedFront(target,bounds))
            {
                verifiedFront=false;ResetClick();clientResult.Reset();HideOverlay(LogReason.Blur);return;
            }
            bool manual=pending!=0;
            pending=0;
            Scan(null,bounds,manual);
        }
        private string lastResult="";
        private const int DraftPollMs=180, DraftTtlMs=1450;
        private readonly DraftSlots draftSlots=new DraftSlots();
        private WindowTarget draftTarget;
        private Rectangle draftBounds;
        private int[] choiceSlots;
        private long choicesAt,lastDraftAt;
        private bool heldDraft,verifyReturn;
        private DraftLabel[] pendingRow,lastChoices;
        private long pendingAt;
        private static bool SameRow(DraftLabel[] pending,Scene scene)
        {
            if(pending==null || pending.Length!=3 || scene.Choices.Length!=3)return false;
            return scene.Choices.All(c=>pending.Any(p=>p.Id==c.Id &&
                Math.Abs((p.Left+p.Right)-(c.Left+c.Right))<=scene.DraftWidth*.06 &&
                Math.Abs((p.Top+p.Bottom)-(c.Top+c.Bottom))<=scene.DraftHeight*.05));
        }
        private Scene StableDraft(Scene scene,long now)
        {
            if(scene.LockedDraft)
            {
                pendingRow=lastChoices=null;verifyReturn=false;
                return scene;
            }
            if(scene.Choices.Length==3)
            {
                // Initial detection is immediate. After a real gap, the first
                // returning row is evidence only, never a source of roster churn.
                if(verifyReturn && (now-pendingAt>DraftTtlMs || !SameRow(pendingRow,scene)))
                {
                    pendingRow=scene.Choices;pendingAt=now;
                    scene.RecheckingChoices=true;
                    var view=scene.WithChoices(Array.Empty<DraftLabel>());
                    view.Heroes.RemoveAll(id=>pendingRow.Any(c=>c.Id==id) &&
                        !scene.BenchSlots.Contains(id) && !scene.Sidebar.Any(n=>n.Id==id));
                    return view;
                }
                pendingRow=null;verifyReturn=false;
                lastChoices=scene.Choices;
                choiceSlots=scene.BenchSlots.ToArray();
                choicesAt=now;
                return scene;
            }
            pendingRow=null;
            bool missingRow=scene.CenterNames.Length==0 && scene.PickButtonAndHeader &&
                scene.BenchSlots.Count(id=>id>0)>=2 && now-choicesAt<850;
            if(lastChoices!=null && now-choicesAt<1200 && scene.Choosing && !scene.LockedDraft &&
                scene.BenchSlots.SequenceEqual(choiceSlots) && (missingRow || scene.CenterNames.Length>=1) &&
                scene.CenterNames.Length<=2 && scene.CenterNames.All(b=>lastChoices.Any(a=>a.Id==b.Id &&
                    Math.Abs(a.Top-b.Top)<scene.DraftHeight*.035 && Math.Abs(a.Left-b.Left)<scene.DraftWidth*.045)) &&
                !scene.Sidebar.Any(b=>lastChoices.Any(a=>a.Id==b.Id)))
            {
                // Use the last verified positions only
                // for this presentation, never as new evidence or a review entry.
                scene.Stabilized=true;
                return scene.WithChoices(lastChoices);
            }
            if(lastChoices!=null)verifyReturn=true;
            lastChoices=null;
            return scene;
        }
        private void ForgetDraft()
        {
            draftSlots.Clear();
            draftTarget=null;lastChoices=pendingRow=null;choiceSlots=null;verifyReturn=false;pendingAt=0;
            lastDraftAt=0;heldDraft=false;
        }
        private void TrackDraft(WindowTarget window,Rectangle bounds,Scene scene,long now)
        {
            if(draftTarget==null || !window.SameAs(draftTarget) || bounds!=draftBounds ||
                now-lastDraftAt>DraftTtlMs) ForgetDraft();
            if(scene.Heroes.Count==0 || scene.DraftWidth!=bounds.Width ||
                scene.DraftHeight!=bounds.Height || !scene.DraftContext)
            {
                ForgetDraft();
                return;
            }
            if(heldDraft)draftSlots.Clear();
            draftTarget=window; draftBounds=bounds;lastDraftAt=now;heldDraft=false;
        }

        private static bool VerifiedDraft(ScanFrame frame,Scene scene)
        {
            if(!scene.DraftContext || scene.Shop || scene.Cards.Count!=0 || frame.CardLayout!=0 ||
                scene.Owned.Count!=0 || scene.PracticeSurface)return false;
            if(frame.Lines.Any(l=>l!=null && l.Text!=null && new[]{"接受对局","寻找对局","进入队列","组队大厅",
                "开始游戏","房间设置","对局结算","再来一局","游戏结束"}.Any(l.Text.Replace(" ","").Contains)))return false;
            return scene.BenchSlots.Any(id=>id>0) || scene.StrongDraft;
        }
        private void DescribeDraft(ScanFrame frame,Scene scene)
        {
            benchNote="";
            if(scene.Heroes.Count==0 || scene.Shop || scene.Cards.Count!=0 || frame.Bench.Count==0) return;
            var bench=frame.Bench.Intersect(scene.Heroes).ToArray();
            if(bench.Length>0) benchNote="备战席头像（请核对）  "+string.Join("、",
                bench.Select(id=>Book.Heroes.First(h=>h.Id==id).Name));
        }
        private async void Scan(string file,Rectangle requested,bool manual=false,int confirmSlot=-1)
        {
            int version=generation;
            var selected=target;
            bool imported=file!=null;
            int recordEpoch=archiveEpoch;
            // The serial worker consumes all outstanding wakeups. A new
            // request made while this worker is in flight survives until finally.
            int clickTicket=clickEpoch;
            clickQueued=false;
            PickCheck pickStatus=PickCheck.None;
            int readyCount=0;
            if(imported || manual || confirmSlot>=0)ResetClick();
            bool archivePartial=archiveEnabled && !imported && inFront && selected!=null &&
                !selected.Synthetic && selected.MatchClient && managedStage!=1;
            bool followingDraft=!imported && automatic && show && overlay.Visible && lastBounds==requested &&
                overlay.DraftStrips.Any(x=>x.Roster!=null);
            bool clientOnly=!imported && managedStage==1;
            bool requestSelf=!imported && inFront && NeedsSelf;
            bool requestLevel=!imported && LevelArmed;
            int delay=interval;
            long start=clock.ElapsedMilliseconds;
            int frameTicket=log==null?0:log.Ticket;
            // Do not log unverified client frames, even on an early return.
            int logTicket=clientOnly?0:frameTicket;
            List<Strip> beforeDraft=null;
            var mode=imported?LogMode.Import:selected.Synthetic?LogMode.Practice:confirmSlot>=0?LogMode.Shortcut:
                manual?LogMode.Manual:LogMode.Automatic;
            ScanFrame accepted=null;
            Scene observed=null;
            LogReason outcome=LogReason.Cancelled;
            bool requestHud=!imported && HudArmed && start>=nextHud && (!CanRestore || start>=restoreGrace);
            var offered=requestHud?offers.ScopeAt(query.Owned,query.IgnoredHud,clock.ElapsedMilliseconds):Array.Empty<int>();
            var known=requestHud?query.Owned:Array.Empty<int>();
            var recent=requestHud?offers.RecentHud(known,query.IgnoredHud,start):Array.Empty<int>();
            long firstUntil=requestHud?FirstSlotPermission(offered,start):0;
            if(requestHud) nextHud=start+1000;
            var claim=confirmSlot<0?null:offer;
            bool allowPartial=!imported && automatic && show && inFront && selected!=null && !selected.Synthetic;
            var anchor=allowPartial ?
                continuity.PairReference(selected,requested,start):null;
            if (!imported)
            {
                readingVersion=version; readingArea=requested;
            }
            busy=true;
            try
            {
                var response=await Task.Run(()=> {
                    Rectangle rect;
                    if (!imported && (version!=generation || !selected.Foreground(out rect) || rect!=requested)) return null;
                    Scene checkedScene=null;
                    Func<ScanFrame,bool> permission=null;
                    if (requestSelf)
                    {
                        permission=input=>{
                            Rectangle live;
                            if (generation!=version || input.Width!=requested.Width || input.Height!=requested.Height ||
                                !MayReadHud(input) || !selected.Foreground(out live) || live!=requested) return false;
                            if(checkedScene==null)checkedScene=VisionService.Analyze(input);
                            return MayUseHud(checkedScene) && !checkedScene.DraftContext && generation==version &&
                                selected.Foreground(out live) && live==requested;
                        };
                    }
                    Func<ScanFrame,bool> inventory=null;
                    if(requestHud)
                    {
                        inventory=input=>{
                            Rectangle live;
                            if(generation!=version || input.Width!=requested.Width || input.Height!=requested.Height ||
                                !selected.Foreground(out live) || live!=requested || !selected.HudVisible())
                            {input.HudState=InventoryState.Foreground;return false;}
                            if(checkedScene==null) checkedScene=VisionService.Analyze(input);
                            input.HudState=CheckPlay(input,checkedScene);
                            if(input.HudState!=InventoryState.None)return false;
                            if(generation!=version || !selected.Foreground(out live) || live!=requested)
                            {input.HudState=InventoryState.Foreground;return false;}
                            if(firstUntil>0 && clock.ElapsedMilliseconds>firstUntil)return false;
                            input.HudOffered=offered;input.HudKnown=known;
                            input.HudRecent=recent.Length>0 && checkedScene.Owned.All(known.Contains)?recent:Array.Empty<int>();
                            input.FirstOfferUntil=firstUntil;
                            input.HudFirstProof=firstUntil>0 ? offered[0] : 0;
                            return true;
                        };
                    }
                    Func<ScanFrame,bool> level=null;
                    if(requestLevel)
                    {
                        level=input=>{
                            if(!LevelArea(selected,version,requested,input)) return false;
                            if(checkedScene==null) checkedScene=VisionService.Analyze(input);
                            return LevelScene(input,checkedScene) && LevelArea(selected,version,requested,input);
                        };
                    }
                    var frame=imported?CaptureService.ReadImage(file):CaptureService.ReadWindow(selected.Handle,permission,inventory,level);
                    var analysis=string.IsNullOrEmpty(frame.Error)?checkedScene??VisionService.Analyze(frame):null;
                    bool tryPair=(allowPartial || archivePartial) && (frame.CardLayout==0 || frame.CardLayout==3 || frame.CardLayout==4) &&
                        CardContinuity.Ambiguous(analysis) && frame.Bench.Count==0 &&
                        frame.Width==requested.Width && frame.Height==requested.Height &&
                        VisionService.SafeRefresh(frame);
                    var pair=tryPair && selected.MatchClient?VisionService.CurrentPartial(frame):null;
                    if (tryPair && pair==null && anchor!=null && frame.Lines.Count>=2) pair=VisionService.PartialCards(frame,anchor);
                    if (analysis!=null && analysis.Cards.Count>0 && frame.CardLayout!=0 &&
                        frame.CardLayout!=analysis.Cards.Count)
                    {
                        analysis=new Scene { Status="布局与标题冲突，已隐藏提示" };
                        pair=null;
                    }
                    return new { frame, scene=analysis, pair=allowPartial?pair:null, archivePair=archivePartial?pair:null };
                });
                // Both capture adapters can lose the window between the foreground
                // check and the read. Only an independently invalid target qualifies.
                string readError=response?.frame.Error;
                bool gone=!imported && !closing && !IsPaused && selected==target &&
                    (readError=="窗口已失效，请重新选择。" || readError=="目标窗口已关闭或无效，请重新选择。") &&
                    !selected.Exists();
                // A protection error for this same automatic target must stop
                // discovery even when the OS invalidated foreground proof while
                // that read was in flight. Never accept its frame or revive it.
                if(!closing && !imported && discover && managedStage!=0 && selected==target &&
                    response!=null && !string.IsNullOrEmpty(response.frame.Error) &&
                    !gone &&
                    ErrorPolicy.Classify(response.frame.Error)==CaptureFault.Stop)
                {
                    outcome=LogReason.Stop;
                    Stop("捕获受限或不可用，已停止全自动，请确认窗口和权限后再恢复。");
                    return;
                }
                if (closing || version!=generation || selected!=target) return;
                Rectangle currentBounds=Rectangle.Empty;
                if (!imported && (gone || !selected.Exists()))
                {
                    string error=response==null?"":response.frame.Error;
                    outcome=gone || string.IsNullOrEmpty(error)?LogReason.Closed:FailedRead(error);
                    if (!gone && !string.IsNullOrEmpty(error) &&
                        ErrorPolicy.Classify(error)==CaptureFault.Stop) Stop("识别已停止并解绑。"+error);
                    else EndTarget();
                    return;
                }
                if (response==null || (!imported && (!selected.Foreground(out currentBounds) || requested!=currentBounds || !TrustedFront(selected,requested))))
                {
                    outcome=response!=null && currentBounds!=Rectangle.Empty?LogReason.Moved:LogReason.Blur;
                    InterruptRounds();
                    HideOverlay(outcome);
                    State("目标位置或前台状态已变化，本帧已丢弃。"); return;
                }
                var f=response.frame;
                var scene=response.scene;
                int resultDelay=0;
                if(clientOnly && receipt!=null)
                    resultDelay=ClientFrame(f,scene,selected,currentBounds,clock.ElapsedMilliseconds,version,recordEpoch,frameTicket);
                if(clientOnly && scene!=null)
                {
                    bool transition=f.Lines.All(l=>CleanDraft(l.Text)=="正在进入游戏") && !scene.DraftContext && scene.Cards.Count==0 &&
                        !scene.Shop && f.CardLayout==0 && f.Bench.Count==0;
                    if(!transition || PendingDraft==0) ObserveSkin(f,scene,currentBounds,clock.ElapsedMilliseconds);
                }
                if(clientOnly && scene!=null && !VerifiedDraft(f,scene))
                {
                    // A client HWND is shared by the lobby and draft. Never pass
                    // unrelated frames to tools, the log, identity or card logic.
                    HideOverlay();lastApplied="";
                    delay=followingDraft?DraftPollMs:1150;
                    if(resultDelay>0)delay=Math.Min(delay,resultDelay);
                    liveStage="";State("客户端已连接，等待选人。");
                    return;
                }
                if(clientOnly && scene!=null)logTicket=frameTicket;
                string prefix=imported?"图片":selected.Synthetic?"模拟窗口":"窗口";
                if (scene==null)
                {
                    if(clientOnly && PendingDraft==0)ForgetSkin();
                    ClearPortraitIssue();outcome=FailedRead(f.Error);
                    lastResult=prefix+" · "+f.Error;
                    if (!imported && ErrorPolicy.Classify(f.Error)==CaptureFault.Stop)
                    {
                        Stop("识别已停止并解绑。"+lastResult);
                        return;
                    }
                    if (!imported)
                    {
                        InterruptRounds();
                        long captured=clock.ElapsedMilliseconds;
                        if(followingDraft && draftTarget!=null && selected.SameAs(draftTarget) &&
                            draftBounds==currentBounds && !heldDraft && captured-lastDraftAt<900 && captured<expires &&
                            outcome==LogReason.Drop)
                        {
                            pendingRow=null;heldDraft=true;delay=90;
                            expires=Math.Min(expires,lastDraftAt+DraftTtlMs);
                        }
                        else delay=OnGap(selected,currentBounds,f,null);
                    }
                    State(lastResult); return;
                }
                if(entryHero!=0 && (scene.DraftContext || f.Lines.Any(l=>new[]{"胜利","失败","游戏结束","返回大厅","对局结算"}.Contains(CleanDraft(l.Text)))))
                { ForgetSkin();HideOverlay(); }
                if (!imported && !selected.Synthetic && !clientOnly) tools.Observe(f);
                if (version!=generation) return;
                accepted=f;observed=scene;outcome=LogReason.None;
                StartArchiveFrame(selected,f,scene,currentBounds,imported || recordEpoch!=archiveEpoch,logTicket);
                if(imported || !CardContinuity.Ambiguous(scene))gaps.Reset();
                liveStage=imported?"":scene.DraftContext?"选人":scene.Shop?"商店":scene.Cards.Count>0?"选卡":selected.MatchClient?"对局中":"";
                provisional=!query.Confirmed && liveStage=="选卡"?scene.Cards.Select(c=>c.Id).Take(4).ToArray():Array.Empty<int>();
                bool liveDraft=scene.DraftContext && !imported && automatic && show && !selected.Synthetic &&
                    f.Width==requested.Width && f.Height==requested.Height;
                Scene presentation=scene;
                if(liveDraft)
                {
                    long at=clock.ElapsedMilliseconds;
                    TrackDraft(selected,currentBounds,scene,at);
                    if(draftTarget!=null)
                        presentation=draftSlots.Compose(f,scene,StableDraft(scene,at),at,choicesAt);
                }
                else ForgetDraft();
                DescribeDraft(f,scene);
                // Repeat observations are evidence even if the same cards need no UI reload.
                if (!imported)
                {
                    ObserveHud(f,scene,currentBounds,requestHud,clock.ElapsedMilliseconds);
                    if (requestSelf) ObserveSelf(f,scene,currentBounds,clock.ElapsedMilliseconds);
                    // Resolve returning HUD against the clicked round, after the
                    // independent inventory pass. Arm a new deal only after its
                    // own round is settled. Each frame reaches the detector once.
                    bool clickFrame=!manual && confirmSlot<0 && !clientOnly && version==generation && clickTicket==clickEpoch;
                    if(clickFrame && scene.Cards.Count==0)
                        pickStatus=ObserveClick(f,scene,response.pair??response.archivePair,currentBounds,start);
                    ObserveRound(f,scene,clock.ElapsedMilliseconds,currentBounds);
                    if(clickWindow!=null && !SameClickSession())ResetClick();
                    if(clickFrame && scene.Cards.Count!=0 && version==generation && clickTicket==clickEpoch)
                        pickStatus=ObserveClick(f,scene,response.pair??response.archivePair,currentBounds,start);
                    if(pickStatus==PickCheck.OfferReady)readyCount=intent.ReadyCount;
                    if(!manual && confirmSlot<0 && !clientOnly && f.HudAdded>0)pickStatus=PickCheck.InventoryConfirmed;
                    bool full=ObserveDeal(f,scene,response.pair,currentBounds,clock.ElapsedMilliseconds,start);
                    if(full && !(Tracking && tracker.Hint.Contains("冲突")))RecordOffer(scene);
                    else if(!full && verifiedBirth!=0)
                    {
                        if(response.archivePair!=null)ArchivePartial(f,response.archivePair,clock.ElapsedMilliseconds);
                        else if(scene.Status.Contains("近似") && ValidDeal(f,scene,currentBounds,true))
                            ArchiveExactColumns(f,scene,clock.ElapsedMilliseconds);
                    }
                }
                bool unknown=!imported && !selected.Synthetic && !query.Confirmed;
                if (claim!=null)
                {
                    bool valid=claim==offer && confirmSlot<claim.Length && OfferCurrent() &&
                        ExactOffer(f,scene,currentBounds,start) && claim.SequenceEqual(scene.Cards.Select(c=>c.Id));
                    ReleaseOffer();
                    if (valid)
                    {
                        int id=claim[confirmSlot];
                        string name=scene.Cards[confirmSlot].Label;
                        if(query.Owned.Length>=Book.MaxOwned) {State("已选六张，请先撤销误记。");return;}
                        query.ToggleOwned(id,Tracking && deferRound?0:query.Round);
                        next=clock.ElapsedMilliseconds+CardContinuity.PollMs;
                        State("已记入「"+name+"」，可在已选栏撤销。助手不会操作游戏。");
                        return;
                    }
                }
                if (scene.Cards.Count==0 || scene.Partial!=null) ReleaseOffer();
                bool usable=scene.Cards.Count>0 || scene.Shop || scene.Heroes.Count>0 || scene.Owned.Count>0;
                if (!imported && !usable)
                {
                    long now=clock.ElapsedMilliseconds;
                    var pair=response.pair;
                    long pairExpiry=0;
                    if (allowPartial && automatic && inFront && show && pair!=null && pair.Partial!=null &&
                        !pair.Shop && !pair.PracticeSurface && pair.Heroes.Count==0 && pair.Owned.Count==0 &&
                        selected.Foreground(out currentBounds) && currentBounds==requested &&
                        (pair.Partial.Independent
                            ? continuity.AcceptCurrent(selected,currentBounds,f,pair,now,out pairExpiry)
                            : continuity.PairReference(selected,currentBounds,now)!=null &&
                                continuity.AcceptPartial(f,pair,now,out pairExpiry)))
                    {
                        // Only the current partial result reaches the overlay. No
                        // missing column, shortcut, ownership, round or history mutation.
                        if(selected.MatchClient)gaps.Observe(generation,currentBounds,f,scene,now);
                        else gaps.Reset();
                        gaps.Notice(false,0);
                        lastBounds=currentBounds;observed=pair;
                        if(unknown) PendingCards(currentBounds,pair);
                        else
                        {
                            overlay.SetPlan(planData,plan,combos);
                            overlay.Present(currentBounds,pair,query.Hero.Id,query.Round,query.Owned);
                        }
                        expires=Math.Min(pairExpiry,now+CardContinuity.PartialMs);
                        if (!overlay.Visible) HideOverlay();
                        gaps.RenderRejected=!overlay.Visible;
                        delay=gaps.Delay(CardContinuity.RetryMs,true);
                        lastResult=prefix+" · "+pair.Status+(entryHero!=0?"，"+DraftStatus:unknown?"，仅卡名，请手选英雄。":"，主面板保留上次完整结果。");
                    }
                    else
                    {
                        string why=NoOffer(f,scene);
                        lastResult=prefix+" · "+why;
                        delay=OnGap(selected,currentBounds,f,scene);
                        if(liveDraft || (followingDraft && f.CardLayout==0 && !scene.Status.Contains("冲突")))
                            delay=DraftPollMs;
                    }
                    State(lastResult); return;
                }
                string signature=scene.Shop+"|"+string.Join(",",scene.Cards.Select(a=>a.Id))+"|"+
                    string.Join(",",scene.Owned)+"|"+string.Join(",",scene.Heroes);
                if (usable && signature!=lastApplied)
                {
                    if (scene.Heroes.Count>0) visibleHeroes=scene.Heroes.ToArray();
                    if (!unknown && (scene.Cards.Count>0 || scene.Owned.Count>0 || scene.Shop))
                    {
                        updatingFromScan=true;
                        try { query.ApplyScene(scene,imported || selected.Synthetic); }
                        finally { updatingFromScan=false; }
                    }
                    else SyncPanels();
                    if (imported) SwitchPage(scene.Heroes.Count>0?2:0);
                }
                lastApplied=usable?signature:"";
                bool waitingIdentity=unknown && selected.MatchClient && scene.Cards.Count>=3 &&
                    !scene.Shop && scene.Heroes.Count==0 && !scene.PracticeSurface && MayReadHud(f) &&
                    (f.CardLayout==0 || f.CardLayout==scene.Cards.Count) &&
                    f.Width==requested.Width && f.Height==requested.Height;
                if (!imported && usable && (!unknown || scene.Heroes.Count>0 || waitingIdentity) && show &&
                    (!scene.Shop || ShopReady(scene)) &&
                    (scene.Heroes.Count==0 || (f.Width==requested.Width && f.Height==requested.Height)) &&
                    selected.Foreground(out currentBounds) && requested==currentBounds)
                {
                    bool cards=scene.Cards.Count==3 || scene.Cards.Count==4;
                    if (!cards || !automatic) continuity.Clear();
                    lastBounds=currentBounds;
                    if (waitingIdentity) PendingCards(currentBounds,scene);
                    else
                    {
                        // Identical shop frames can span a purchase, correction or rank change.
                        // Recheck the live plan independently of OCR signature deduplication.
                        if (scene.Shop) RefreshPlan();
                        overlay.SetPlan(planData,unknown?null:plan,unknown?Array.Empty<ComboRow>():combos,
                            scene.Shop && AutoPurchases && bought.Count<6 && !firstUnknown);
                        if(logTicket!=0 && overlay.Visible && scene.Heroes.Count>0 &&
                            overlay.DraftStrips.Any(x=>x.Roster!=null))beforeDraft=overlay.DraftStrips.ToList();
                        overlay.Present(currentBounds,presentation,unknown?0:query.Hero.Id,query.Round,query.Owned);
                    }
                    long now=clock.ElapsedMilliseconds;
                    offerProbes=0;
                    if (automatic && cards && overlay.Visible)
                    {
                        expires=continuity.Confirm(selected,currentBounds,f,scene,now);
                        delay=CardContinuity.PollMs;
                    }
                    else
                    {
                        continuity.Clear();
                        if(scene.Heroes.Count>0)
                        {
                            if(automatic)delay=liveDraft && scene.LockedDraft && !scene.BenchSlots.Any(id=>id>0)?110:DraftPollMs;
                            expires=overlay.Visible?now+DraftTtlMs:0;
                            if(draftSlots.Temporary && overlay.Visible)delay=90;
                        }
                        else expires=overlay.Visible?now+(automatic?interval+1100:6000):0;
                    }
                    ArmOffer(f,scene,currentBounds,start);
                }
                else HideOverlay();
                lastResult=prefix+" · "+scene.Status+"   /   "+f.Width+" × "+f.Height+"，"+f.Lines.Count+" 行";
                if (unknown && scene.Heroes.Count==0)
                    lastResult+=entryHero!=0?"    ·    "+DraftStatus:autoSelf?"    ·    本人未确认，等待复核或手选":"    ·    请手选英雄";
                if (claim!=null) lastResult+="    ·    复核不一致，未记卡";
                State(lastResult);
            }
            catch(Exception ex)
            {
                outcome=LogReason.Fault;accepted=null;observed=null;
                if (!closing && version==generation) Stop("识别已停止。"+ex.Message);
            }
            finally
            {
                if(accepted==null || version!=generation){ResetClick();ResetOutcome();}
                else delay=OutcomeDelay(delay);
                verifiedBirth=0;archiveFrame=processingFrame=false;
                busy=false;
                readingVersion=-1;
                if (version==generation)
                {
                    if (automatic && NeedsSelf)
                    {
                        if (heroHits>0 && gaps.Count<=3) delay=Math.Min(delay,CardContinuity.RetryMs);
                        else if (portraitScans>0 && portraitScans<=3 && portraitNote!="未检查头像")
                            delay=Math.Min(delay,CardContinuity.PollMs);
                    }
                    if(automatic && accepted!=null && accepted.HudState==InventoryState.Confirming)
                        delay=Math.Min(delay,850);
                    delay=InventoryDelay(accepted,delay);
                    if(clickWindow!=null && (intent.Pending || intent.Armed))
                        delay=Math.Min(delay,intent.Pending || intent.RefreshPending?CardContinuity.RetryMs:CardContinuity.PollMs);
                    long finished=clock.ElapsedMilliseconds;
                    if(automatic && accepted!=null && !imported && !selected.Synthetic)
                    {
                        delay=RestAfterScan(delay,finished-start,observed.DraftContext,observed.Shop);
                        // Respect the independent HUD throttle. Avoid scheduling a
                        // confirmation just before the next eligible inventory read.
                        if((accepted.HudState==InventoryState.Confirming || CheckItemSoon(accepted)) &&
                            delay>CardContinuity.RetryMs)
                            delay=Math.Max(delay,(int)Math.Max(0L,Math.Min(850L,nextHud-finished)));
                    }
                    // A fresh in-place partial or a neutral recheck strip has a
                    // shorter expiry. Re-scan sooner, never prolong the result.
                    if(automatic && inFront && show && !imported && selected!=null &&
                        selected==target && selected.MatchClient && !selected.Synthetic &&
                        overlay.Visible && lastBounds==requested && expires>finished &&
                        expires-finished<=CardContinuity.PartialMs &&
                        continuity.Current(selected,requested,finished))
                        delay=PartialRest(delay);
                    if(clickQueued && clickWindow!=null && (intent.Armed || intent.Pending))
                        delay=Math.Min(delay,90);
                    next=finished+delay;
                }
                if(!closing && logTicket!=0)
                {
                    try { LogScan(logTicket,mode,accepted,observed,outcome,requested,start,
                        automatic && version==generation?delay:0,beforeDraft,pickStatus,readyCount); }
                    catch(Exception) { Note(LogEvent.Scan,LogReason.Fault); }
                }
            }
        }
        private int OnGap(WindowTarget selected,Rectangle bounds,ScanFrame frame,Scene scene)
        {
            ReleaseOffer();
            long now=clock.ElapsedMilliseconds;
            Rectangle actual;
            bool front=automatic && inFront && show && target==selected &&
                selected.Foreground(out actual) && actual==bounds;
            if(front && selected.MatchClient && !selected.Synthetic)
                gaps.Observe(generation,bounds,frame,scene,now);
            else gaps.Reset();
            bool quick=front && now<expires && continuity.Current(selected,bounds,now) &&
                (scene==null || CardContinuity.Ambiguous(scene));
            int retry;
            lastApplied="";
            long until;
            if (front && overlay.Visible && continuity.Hold(selected,bounds,frame,scene,now,out until))
            {
                lastBounds=bounds;expires=until;
                lastResult+="  ·  短暂保留提示并快速复核";
                return CardContinuity.RetryMs;
            }
            if (front && continuity.WatchLayout(selected,bounds,frame,scene,now,out until,out retry))
            {
                retry=gaps.Delay(retry,true);
                until=gaps.Notice(true,until);
                lastBounds=bounds;expires=until;
                if (expires==0)
                {
                    overlay.Clear();
                    lastResult+="  ·  正在快速复核";
                    return retry;
                }
                // Replace, do not append to, the old score layer. Never arm shortcuts here.
                overlay.Recheck(bounds,gaps.Prolonged);
                if (overlay.Visible)
                {
                    lastResult+=gaps.Prolonged?"  ·  请移开遮挡，仍在自动重试":"  ·  正在复核卡面";
                    return retry;
                }
                gaps.RenderRejected=true;
            }
            gaps.Notice(false,0);
            if (front && (scene==null || CardContinuity.Ambiguous(scene)) &&
                continuity.KeepQuickRetry(selected,bounds,now,frame,scene))
            {
                ForgetDraft();
                bool wasVisible=overlay.Visible;
                if (expires!=0 || wasVisible) overlay.Clear();
                if (wasVisible) Note(LogEvent.Overlay,LogReason.Changed);
                expires=0;
                if (automatic) lastResult+="  ·  自动监测仍开启";
                return gaps.Delay(CardContinuity.RetryMs,false);
            }
            HideOverlay();
            if (automatic) lastResult+=gaps.Prolonged?"  ·  请移开遮挡，仍在自动重试":"  ·  自动监测仍开启";
            if (quick) { offerProbes=0; return gaps.Delay(CardContinuity.RetryMs,false); }
            if (front && frame!=null && selected.MatchClient && !selected.Synthetic && !gaps.Prolonged &&
                (scene==null || CardContinuity.Ambiguous(scene)) && VisionService.SafeRefresh(frame))
            {
                var scores=CardFusion.Metrics(frame,false);
                bool partialTitles=scores!=null && scores.Count(v=>v>=.5)>=2;
                bool offerCue=partialTitles || frame.HudState==InventoryState.Offer;
                if (offerCue)
                {
                    if (partialTitles && ++offerProbes<=3) return CardContinuity.RetryMs;
                    return CardContinuity.PollMs;
                }
            }
            offerProbes=0;
            return gaps.Delay(interval,false);
        }
        private void StartMonitoringUI()
        {
            clickTimer.Tick+=(s,e)=>SampleClick();
            timer.Tick+=(s,e)=>Tick();
            timer.Start();
        }
    }
}
