using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using static HexDesk.Ink;
using System.Web.Script.Serialization;

namespace HexDesk
{
    internal enum LogState { Checking, Off, Starting, On, Stopping, WriteFailed, SettingFailed }
    internal enum LogEvent { Enabled, Resumed, Bind, Unbind, Automatic, Pause, Focus, Blur, Moved,
        Waiting, Handoff, Restore, Reset, Overlay, Context, Scan, Exit, Settlement }
    internal enum SettlementStep { GamePending, GameAccepted, GameRejected, GameBlocked,
        AwaitClient, ClientPending, ClientAccepted, ClientExpired, ClientClosed, Saved, Protected, WriteFailed,
        ClientTransition, ClientUnclear, ClientBlocked, ClientIdentityChanged, ClientLeft, ClientNewGame }
    internal enum LogReason { None, Manual, Changed, Expired, Hidden, Unconfirmed, Layout, Size, Moved, Blur,
        Waiting, Closed, Cancelled, Unreadable, NoOffer, Conflict, Unsupported, Timeout, Drop, Retry, Stop, Fault,
        Full, Partial, DealChanged, Draft, Shop, Owned }
    internal enum LogMode { None, Automatic, Manual, Shortcut, Practice, Import }
    internal enum LogLayer { Hidden, Cards, Names, Partial, Check, Draft, Shop }
    internal enum DraftUpdate { Hidden, First, Stable, Changed, Held }
    internal enum DraftCheckState { None, Shown, Stabilized, Held, Hidden, Imported, SizeMismatch, UnsupportedGrid,
        NoReliableSlot, NoSidebar, NoChoiceRow, Rechecking, NoData, Obstructed, Layout, Conflict, Unconfirmed }
    internal enum LogIdentity { Pending, Portrait, Manual, Skills, Both }

    internal enum CardReadReason { Conflict, SceneBlocked, MixedGrid, UnsupportedSize, Punctuation,
        NoTitle, WeakTitle, MissingColumns, Inconsistent, Partial, Approximate }
    // One optional summary on the existing scan. No gesture or input data.
    internal enum PickCheck { None, OfferReady, OfferUnclear, ContextBlocked, SceneBlocked,
        Conflict, NoProof, PlayConfirmed, InventoryConfirmed, LayoutBlocked, StaleOffer }
    internal enum CardRetry { None, Hidden, Guarded, Recheck, Sustained, Partial, Read, RenderRejected }

    // Constructed only by an accepted logging ticket. These geometric counters
    // are observations, never a fallback for VisionService or ownership.
    internal sealed class ReadProbe
    {
        private int[] titles,chars,body,grid;
        private double[] icons;
        private int mask,collisions,count,guard;
        private long elapsed;
        private bool safe;
        private CardReadReason reason;
        private CardRetry retry;
        internal void Append(Dictionary<string,object> fields)
        {
            fields["cardGrid"]=grid; fields["titleIds"]=titles; fields["titleChars"]=chars; fields["bodyChars"]=body;
            fields["titleConflictMask"]=collisions; fields["iconMask"]=mask; fields["iconTop"]=icons;
            fields["refreshSafe"]=safe; fields["guardMask"]=guard; fields["readReason"]=reason.ToString();
            fields["readAction"]=retry.ToString(); fields["gapCount"]=count; fields["gapMs"]=elapsed;
        }
        private static string Clean(string text)
        {
            return new string(text.Where(c=>!char.IsWhiteSpace(c)).ToArray()).Replace('！','!');
        }
        private static List<Aug> catalog;
        private static Dictionary<string,int> exact;
        // A bare spelling shared with a punctuated name is not an exact ID.
        private static int TitleId(string value)
        {
            if(catalog!=Book.Augments)
            {
                var lookup=new Dictionary<string,int>(StringComparer.Ordinal);
                foreach(var a in Book.Augments)
                {
                    string key=Clean(a.Name);
                    lookup[key]=lookup.ContainsKey(key)?-1:a.Id;
                }
                foreach(string key in lookup.Keys.ToArray())
                    if(lookup.ContainsKey(key+"!"))lookup[key]=-1;
                exact=lookup;catalog=Book.Augments;
            }
            int id;
            return exact.TryGetValue(value,out id)?id:0;
        }
        internal static ReadProbe For(LogEntry e,ScanFrame f,Scene scene,GapSequence sequence)
        {
            int n=f.CardLayout;
            if((n!=3 && n!=4) || f.Height<=0 || f.Width<=0 || f.Lines==null || f.CardText==null || f.Bench==null ||
               scene.Shop || scene.PracticeSurface ||
               scene.DraftContext || scene.Heroes.Count!=0 || f.Bench.Count!=0 ||
               (e.Mode!=LogMode.Automatic && e.Mode!=LogMode.Manual && e.Mode!=LogMode.Shortcut) ||
               !(e.Result==LogReason.Partial || e.Result==LogReason.Unreadable || e.Result==LogReason.Conflict ||
                 e.Result==LogReason.Full && e.Approximate))return null;
            var p=new ReadProbe { titles=new int[n],chars=new int[n],body=new int[n],icons=new double[n],
                safe=VisionService.SafeRefresh(f),count=sequence.Count,elapsed=sequence.Elapsed };
            if(!p.safe)
            {
                // Separate an ordinary OCR veto from one in a description band.
                if(!VisionService.SafeRefresh(new ScanFrame{Width=f.Width,Height=f.Height,Lines=f.Lines}))p.guard|=1;
                if(!VisionService.SafeRefresh(new ScanFrame{Width=f.Width,Height=f.Height,CardText=f.CardText}))p.guard|=2;
                if(p.guard==0)p.guard=4;
            }
            var names=new string[n];
            double h=f.Height;
            // Keep every physical column even when a partial row omits the middle.
            // A card can be published by multiple cues with no exact title ID.
            p.grid=new int[n];
            foreach(var hit in scene.Cards.Take(n))
            {
                double offset=(hit.X-.5)*f.Width/h;
                if(!(offset>=-1 && offset<=1))continue;
                int col=(int)Math.Round(offset/.34+(n-1)*.5);
                if(col>=0 && col<n && Math.Abs(offset-.34*(col-(n-1)*.5))<=.055 &&
                    Book.Augments.Any(a=>a.Id==hit.Id))p.grid[col]=hit.Id;
            }
            foreach(var l in f.Lines.Take(1024))
            {
                if(l==null || string.IsNullOrEmpty(l.Text) || l.Text.Length>256)continue;
                double x=(l.X+.5*l.Width-f.Width*.5)/h,y=(l.Y+.5*l.Height)/h;
                if(y<.36 || y>.47 || l.Height<.011*h || l.Height>.039*h || l.Width<.02*h || l.Width>.28*h)continue;
                int i=(int)Math.Round(x/.34+(n-1)*.5);
                if(i<0 || i>=n || Math.Abs(x-.34*(i-(n-1)*.5))>.035)continue;
                string text=Clean(l.Text);
                if(text.Length==0)continue;
                if(names[i]!=null && names[i]!=text)p.collisions|=1<<i;
                names[i]=text;p.chars[i]=Math.Max(p.chars[i],text.Length);
            }
            foreach(var l in f.CardText.Take(256))
            {
                if(l==null || string.IsNullOrEmpty(l.Text) || l.Text.Length>256)continue;
                double x=(l.X+.5*l.Width-f.Width*.5)/h;
                int i=(int)Math.Round(x/.34+(n-1)*.5);
                if(i>=0 && i<n && Math.Abs(x-.34*(i-(n-1)*.5))<=.16)
                    p.body[i]+=l.Text.Count(c=>!char.IsWhiteSpace(c));
            }
            bool ambiguous=false;
            for(int i=0;i<n;++i)
            {
                if(names[i]!=null && (p.collisions&(1<<i))==0)
                {
                    int id=TitleId(names[i]);
                    if(id<0){ ambiguous=true;id=0; }
                    p.titles[i]=id;
                }
                Dictionary<int,float> scores;
                if(f.IconScores==null || !f.IconScores.TryGetValue(n*10+i,out scores) || scores==null)continue;
                foreach(float v in scores.Values.Take(512))
                    if(v>=0 && v<=1){p.mask|=1<<i;p.icons[i]=Math.Max(p.icons[i],(double)v);}
                p.icons[i]=Math.Round(p.icons[i],4);
            }
            bool mixed=f.IconScores!=null && f.IconScores.Keys.Any(k=>k/10!=n || k%10>=n);
            p.reason=e.Result==LogReason.Conflict?CardReadReason.Conflict:
                !p.safe?CardReadReason.SceneBlocked:mixed?CardReadReason.MixedGrid:
                e.Result==LogReason.Partial?CardReadReason.Partial:e.Approximate?CardReadReason.Approximate:
                h<640 || f.Width<1.5*h || f.Width>2.5*h?CardReadReason.UnsupportedSize:
                p.collisions!=0?CardReadReason.Inconsistent:ambiguous?CardReadReason.Punctuation:
                p.chars.All(v=>v==0)?CardReadReason.NoTitle:p.titles.All(v=>v==0)?CardReadReason.WeakTitle:
                p.titles.Contains(0)?CardReadReason.MissingColumns:CardReadReason.Inconsistent;
            p.retry=!e.EnabledOverlay?CardRetry.Hidden:sequence.RenderRejected?CardRetry.RenderRejected:
                e.Result==LogReason.Partial?CardRetry.Partial:
                e.Result==LogReason.Full?CardRetry.Read:e.NextMs==0?CardRetry.None:
                !p.safe || e.Result==LogReason.Conflict?CardRetry.Guarded:
                sequence.Prolonged?CardRetry.Sustained:CardRetry.Recheck;
            return p;
        }
    }

    // Only numeric values and closed enums can cross the queue. No captured
    // object, window identity, file name, exception or caller-supplied string.
    internal sealed class LogEntry
    {
        internal readonly DateTime Utc=DateTime.UtcNow;
        internal LogEvent Event;
        internal SettlementStep Step;
        internal LogReason Result,Reason;
        internal LogMode Mode;
        internal LogLayer Layer;
        internal LogIdentity Identity;
        internal HudRead Portrait;
        internal InventoryState HudState;
        internal PickCheck PickStatus;
        internal int ReadyCount;
        internal bool HudScanned,HudChecked,HudFirstProof;
        internal int HudRaw,HudAmbiguous,HudOffered,HudText,HudEvidence,HudAdded;
        internal int[] HudIds,HudCounts,HudDiagnostics,HudBeforeFilter;
        internal HudFilter[] HudFilters;
        internal int[] ItemCandidates,ItemVotes;
        internal ItemCheck[] ItemReasons;
        internal SelfEvidence Source;
        internal int SkillSlots;
        internal double SkillScore,SkillMargin;
        internal int Hero,Candidate,Round,Level,Width,Height,Layout,Hits,Changed,NextMs;
        internal long ElapsedMs;
        internal DraftCheckState BenchState,ChoiceState,SidebarState;
        internal DraftUpdate Update;
        internal int BenchLabels,BenchHeld,BenchRecovered,BenchCandidates,ChoiceLabels,SidebarLabels,SidebarCandidates,SidebarHeld,RosterCount,RecentCount;
        internal bool Visible,Approximate,AutoRound,Independent,EnabledOverlay,LevelAssisted;
        internal int[] Cards,Slots,Heroes,Bench,Choices,Held,Items,ShopNext;
        internal double[] Scores,Margins;
        internal ReadProbe Probe;
        internal double Score,Margin;
        internal Dictionary<string,object> Fields(long lost)
        {
            var fields=new Dictionary<string,object> {
                {"utc",Utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture)},
                {"event", Event.ToString()}, {"schema",1}
            };
            if(lost!=0)fields["dropped"]=lost;
            if(Event==LogEvent.Settlement)
            {
                fields["step"]=Step.ToString();
                return fields;
            }
            if(Reason!=LogReason.None)fields["reason"]=Reason.ToString();
            if(Event==LogEvent.Enabled || Event==LogEvent.Resumed || Event==LogEvent.Exit) return fields;
            fields["hero"]=Hero;
            fields["identity"]=Identity.ToString();
            fields["round"]=Round;
            fields["autoRound"]=AutoRound;
            fields["visible"]=Visible;
            fields["overlayOn"]=EnabledOverlay;
            if(Event!=LogEvent.Scan) return fields;
            fields["mode"]=Mode.ToString();
            fields["result"]=Result.ToString();
            fields["layer"]=Layer.ToString();
            fields["ms"]=ElapsedMs;
            fields["nextMs"]=NextMs;
            fields["width"]=Width;
            fields["height"]=Height;
            fields["layout"]=Layout;
            if(Mode==LogMode.Automatic && PickStatus!=PickCheck.None && Enum.IsDefined(typeof(PickCheck),PickStatus))
            {
                fields["pickCheck"]=PickStatus.ToString();
                if((Layout==3 || Layout==4) && (PickStatus==PickCheck.OfferReady || PickStatus==PickCheck.OfferUnclear))
                    fields["pickReady"]=PickStatus==PickCheck.OfferReady && ReadyCount>=1 && ReadyCount<=Layout?ReadyCount:0;
            }
            if(AutoRound && (Mode==LogMode.Automatic || Mode==LogMode.Manual || Mode==LogMode.Shortcut))
            {
                if(Level>=1 && Level<=18)fields["level"]=Level;
                if(LevelAssisted)fields["levelAssisted"]=true;
            }
            if(HudState!=InventoryState.None)
            {
                fields["hudReason"]=HudState.ToString();
                fields["hudScanned"]=HudScanned;
                fields["hudChecked"]=HudChecked;
                fields["hudOffered"]=HudOffered;
                if(HudScanned)fields["hudFirstProof"]=HudFirstProof;
                fields["hudRawHits"]=HudRaw;
                fields["hudAmbiguous"]=HudAmbiguous;
                if(HudScanned && HudChecked && HudDiagnostics!=null && HudDiagnostics.Length==8 &&
                    HudDiagnostics.All(n=>n>=0 && n<=64) && HudDiagnostics.Take(6).Sum()==HudAmbiguous)
                    fields["hudDiagnostics"]=HudDiagnostics;
                if(HudScanned && HudChecked && HudBeforeFilter!=null && HudFilters!=null &&
                    HudBeforeFilter.Length<=6 && HudBeforeFilter.Length==HudFilters.Length &&
                    HudFilters.All(v=>Enum.IsDefined(typeof(HudFilter),v)))
                {
                    fields["hudBeforeFilter"]=HudBeforeFilter;
                    fields["hudFilters"]=HudFilters.Select(v=>v.ToString()).ToArray();
                }
                fields["hudTextCount"]=HudText;
                fields["hudCandidates"]=HudIds;
                fields["hudVotes"]=HudCounts;
                fields["hudEvidence"]=HudEvidence;
                fields["hudAdded"]=HudAdded;
                if(HudScanned && HudChecked && ItemCandidates!=null && ItemVotes!=null && ItemReasons!=null &&
                    ItemCandidates.Length<=6 && ItemCandidates.Length==ItemVotes.Length &&
                    ItemCandidates.Length==ItemReasons.Length && ItemCandidates.All(id=>id>0) &&
                    ItemVotes.All(n=>n>=1 && n<=3) && ItemReasons.All(x=>Enum.IsDefined(typeof(ItemCheck),x)))
                {
                    fields["itemCandidates"]=ItemCandidates;
                    fields["itemVotes"]=ItemVotes;
                    fields["itemReasons"]=ItemReasons.Select(x=>x.ToString()).ToArray();
                }
            }
            fields["portrait"]=Portrait.ToString();
            if(Portrait!=HudRead.Skipped)
            {
                fields["hits"]=Hits;
                fields["selfSource"]=Source.ToString();
                fields["skillSlots"]=SkillSlots;
                fields["selfConflict"]=Source==SelfEvidence.Conflict;
                if(SkillSlots>0)
                {
                    fields["skillScore"]=SkillScore;
                    fields["skillMargin"]=SkillMargin;
                }
                if(Candidate>0)fields["candidateHero"]=Candidate;
                if(Portrait==HudRead.Hit || Score>0)
                {
                    fields["heroScore"]=Score;
                    fields["heroMargin"]=Margin;
                }
            }
            if(Changed!=0)fields["changedMask"]=Changed;
            if(Independent)fields["independent"]=true;
            if(Approximate)fields["approximate"]=true;
            if(Cards!=null)fields["cards"]=Cards;
            if(Slots!=null)fields["slots"]=Slots;
            if(Heroes!=null)fields["heroes"]=Heroes;
            if(Bench!=null)fields["bench"]=Bench;
            if(Choices!=null)fields["choices"]=Choices;
            if(BenchState!=DraftCheckState.None)
            {
                fields["draftUpdate"]=Update.ToString();
                fields["benchLabels"]=BenchLabels;
                fields["benchCandidates"]=BenchCandidates;
                fields["benchHeld"]=BenchHeld;
                fields["benchRecovered"]=BenchRecovered;
                fields["choiceLabels"]=ChoiceLabels;
                fields["sidebarLabels"]=SidebarLabels;
                fields["sidebarCandidates"]=SidebarCandidates;
                fields["sidebarHeld"]=SidebarHeld;
                fields["sidebarReason"]=SidebarState.ToString();
                fields["rosterCount"]=RosterCount;
                fields["recentCount"]=RecentCount;
                fields["benchReason"]=BenchState.ToString();
                fields["choiceReason"]=ChoiceState.ToString();
            }
            if(Held!=null)fields["held"]=Held;
            if(Items!=null)fields["items"]=Items;
            if(Visible && Layer==LogLayer.Shop && Result==LogReason.Shop && ShopNext!=null &&
                ShopNext.Length<=3 && ShopNext.All(x=>x>0))fields["shopNext"]=ShopNext;
            if(Scores!=null)fields["scores"]=Scores;
            if(Margins!=null)fields["margins"]=Margins;
            Probe?.Append(fields);
            return fields;
        }
    }

    internal sealed class RealtimeLog : IDisposable
    {
        internal const int Limit=5*1024*1024, Capacity=256, Files=5;
        private const string Marker="HexDesk-Log-1";
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false);
        private readonly object gate=new object();
        private readonly Queue<LogEntry> queue=new Queue<LogEntry>();
        private readonly Thread worker;
        private readonly string root,preference;
        internal readonly string DirectoryPath;
        private bool closing;
        private long lost,totalLost;
        private int epoch;
        private volatile LogState state=LogState.Checking;
        internal LogState State => state;
        internal long Dropped => Interlocked.Read(ref totalLost);
        internal int Ticket { get { lock(gate) return !closing && state==LogState.On?epoch:0; } }
        internal RealtimeLog(string settingsRoot)
        {
            if(string.IsNullOrEmpty(settingsRoot) || !Path.IsPathRooted(settingsRoot))
                throw new ArgumentException("Local settings directory unavailable.");
            root=Path.GetFullPath(settingsRoot);
            if(root.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException();
            preference=Path.Combine(root,"RealtimeLog.enabled");
            DirectoryPath=Path.Combine(root,"Logs");
            worker=new Thread(Run){IsBackground=true,Name="HexDesk local log",Priority=ThreadPriority.BelowNormal};
            worker.Start();
        }
        internal void SetEnabled(bool value)
        {
            lock(gate)
            {
                if(closing || (value?state!=LogState.Off:
                    state!=LogState.On && state!=LogState.WriteFailed && state!=LogState.SettingFailed)) return;
                state=value?LogState.Starting:LogState.Stopping;
                epoch++;
                queue.Clear();lost=0;
                Monitor.Pulse(gate);
            }
        }
        internal void Post(int ticket,LogEntry item)
        {
            lock(gate)
            {
                if(ticket==0 || ticket!=epoch || state!=LogState.On || closing || item==null) return;
                if(queue.Count>=Capacity) {queue.Dequeue();lost++;Interlocked.Increment(ref totalLost);}
                queue.Enqueue(item);
                Monitor.Pulse(gate);
            }
        }
        private static bool Exists(string path,bool directory)
        {
            FileAttributes attr;
            try {attr=File.GetAttributes(path);}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
            if((attr&FileAttributes.ReparsePoint)!=0 || ((attr&FileAttributes.Directory)!=0)!=directory)
                throw new IOException();
            return true;
        }
        private bool ReadSetting()
        {
            if(!Exists(root,true) || !Exists(preference,false)) return false;
            using(var f=new FileStream(preference,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(f.Length!=Marker.Length) throw new InvalidDataException();
                foreach(char ch in Marker)if(f.ReadByte()!=ch)throw new InvalidDataException();
            }
            return true;
        }
        private void SaveSetting(bool on)
        {
            if(!on)
            {
                if(Exists(root,true) && Exists(preference,false)) File.Delete(preference);
                return;
            }
            if(!Exists(root,true)) Directory.CreateDirectory(root);
            if(ReadSetting())return;
            string temp=Path.Combine(root,Path.GetRandomFileName());
            bool created=false;
            try
            {
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    var bytes=Utf8.GetBytes(Marker);
                    f.Write(bytes,0,bytes.Length);
                    f.Flush(true);
                }
                File.Move(temp,preference);
                created=false;
            }
            finally {if(created)File.Delete(temp);}
        }
        private string Part(int i) => Path.Combine(DirectoryPath,i==0?"live.jsonl":"live."+i+".jsonl");
        private void Rotate()
        {
            for(int i=Files-1;i>=1;i--)
            {
                string dest=Part(i),src=Part(i-1);
                if(!Exists(src,false))continue;
                if(Exists(dest,false)) File.Delete(dest);
                File.Move(src,dest);
            }
        }
        private void Append(LogEntry item,long dropped)
        {
            byte[] line=Utf8.GetBytes(new JavaScriptSerializer().Serialize(item.Fields(dropped))+"\n");
            if(line.Length>Limit)throw new InvalidDataException();
            if(!Exists(DirectoryPath,true))Directory.CreateDirectory(DirectoryPath);
            string file=Part(0);
            if(Exists(file,false))
            {
                bool full;
                using(var current=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                {
                    full=current.Length+line.Length>Limit;
                    // Isolate an interrupted tail from the next parseable file.
                    if(!full && current.Length>0)
                    {
                        current.Seek(-1,SeekOrigin.End);
                        full=current.ReadByte()!=10;
                    }
                }
                if(full)Rotate();
            }
            using(var f=new FileStream(file,FileMode.Append,FileAccess.Write,FileShare.Read|FileShare.Delete))
                f.Write(line,0,line.Length);
        }
        private void Run()
        {
            while(true)
            {
                LogState step;
                LogEntry item=null;
                long skipped=0;
                lock(gate)
                {
                    while(!closing && queue.Count==0 && (state==LogState.On || state==LogState.Off ||
                          state==LogState.WriteFailed || state==LogState.SettingFailed)) Monitor.Wait(gate);
                    step=state;
                    if(closing && step!=LogState.Starting && step!=LogState.Stopping && queue.Count==0) return;
                    if(step==LogState.On && queue.Count>0) {item=queue.Dequeue();skipped=lost;lost=0;}
                }
                bool writing=false;
                try
                {
                    if(step==LogState.Stopping)
                    {
                        SaveSetting(false);
                        state=LogState.Off;
                    }
                    else if(step==LogState.Checking || step==LogState.Starting)
                    {
                        if(step==LogState.Starting) SaveSetting(true);
                        if(!ReadSetting()){state=LogState.Off;continue;}
                        writing=true;
                        Append(new LogEntry{Event=step==LogState.Starting?LogEvent.Enabled:LogEvent.Resumed},0);
                        lock(gate){epoch++;state=LogState.On;}
                    }
                    else if(item!=null)
                    {
                        writing=true;
                        if(!ReadSetting())
                        {
                            lock(gate) {if(state==LogState.On){queue.Clear();state=LogState.Off;}}
                            continue;
                        }
                        if(state==LogState.On)Append(item,skipped);
                    }
                }
                catch(Exception)
                {
                    lock(gate)
                    {
                        if(step!=state) continue;
                        state=writing?LogState.WriteFailed:LogState.SettingFailed;
                        queue.Clear();epoch++;
                    }
                }
            }
        }
        public void Dispose()
        {
            lock(gate)
            {
                if(closing)return;
                closing=true;
                Monitor.Pulse(gate);
            }
            // Never hang application shutdown on an unresponsive disk.
            worker.Join(900);
        }
    }

    internal sealed partial class Desk
    {
        private RealtimeLog log;
        private readonly Button logSwitch,logOpen;
        private readonly Label logStatus;
        private LogState? lastLogState;
        private long lastDropped;
        private int[] loggedOffer;
        private int loggedRound,loggedTicket;
        private long loggedTime;

        internal void AttachLog(string settingsRoot)
        {
            if(log!=null)return;
            try {log=new RealtimeLog(settingsRoot);}
            catch(Exception) {logSwitch.Enabled=logOpen.Enabled=false;logStatus.Text="日志目录不可用";return;}
            RefreshLog();
        }
        private void ToggleLog()
        {
            if(log==null)return;
            log.SetEnabled(log.State==LogState.Off);
            RefreshLog();
        }
        private void RefreshLog()
        {
            if(log==null)return;
            LogState mode=log.State;
            long dropped=log.Dropped;
            if(lastLogState==mode && dropped==lastDropped)return;
            bool first=!lastLogState.HasValue || lastLogState==LogState.Checking;
            lastLogState=mode;lastDropped=dropped;
            bool on=mode==LogState.On, fault=mode==LogState.SettingFailed || mode==LogState.WriteFailed;
            logSwitch.Enabled=on || mode==LogState.Off || fault;
            Mark(logSwitch,on);
            logSwitch.Text="实时日志 · "+(on?"开":mode==LogState.Off?"关":fault?"异常":mode==LogState.Stopping?"关闭中":
                mode==LogState.Starting?"开启中":"检查中");
            if(fault)logSwitch.ForeColor=Gold;
            logStatus.ForeColor=fault || (on && dropped>0)?Gold:on?Mint:Soft;
            logStatus.Text=fault?(mode==LogState.WriteFailed?"写入失败 · 点异常关":"设置异常 · 点异常关"):
                on?(dropped>0?"已丢弃 "+dropped+" 条":"实时日志已开"):"实时日志已关";
            if(fault) Say("日志已停写。无法确认关闭设置已保存，请检查目录权限或空间，点「实时日志」重试关闭。");
            else if(on) Say("实时日志已开，跨局和重启有效。仅本机保留结构化记录，不保存画面或文字原文。");
            else if(!first && mode==LogState.Off) Say("实时日志已关。已写入的记录仍保留在本机。");
        }
        private void OpenLogDirectory()
        {
            if(log==null)return;
            try
            {
                string path=log.DirectoryPath;
                if(!Directory.Exists(path)){Say("暂无日志目录。开启实时日志后会自动创建。");return;}
                if(((File.GetAttributes(path)|File.GetAttributes(Path.GetDirectoryName(path)))&
                    FileAttributes.ReparsePoint)!=0) throw new IOException();
                using(var p=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true})) {}
            }
            catch(Exception){Say("无法打开本机日志目录，请检查权限。");}
        }
        private LogEntry LogContext(LogEvent kind,LogReason reason)
        {
            // Keep the previous game available for explicit reconnect, but do
            // not label client activity with its round, hero or inventory.
            if(managedStage==1)
                return new LogEntry {Event=kind,Reason=reason,Identity=LogIdentity.Pending,
                    EnabledOverlay=show,Visible=overlay.Visible};
            return new LogEntry { Event=kind,Reason=reason,Hero=query.Confirmed?query.Hero.Id:0,
                Identity=!query.Confirmed?LogIdentity.Pending:query.Origin==HeroOrigin.Portrait?LogIdentity.Portrait:
                    query.Origin==HeroOrigin.Skills?LogIdentity.Skills:query.Origin==HeroOrigin.Both?LogIdentity.Both:LogIdentity.Manual,
                Round=query.Round,AutoRound=Tracking,EnabledOverlay=show,Visible=overlay.Visible };
        }
        private void TraceResult(SettlementStep step,int ticket=-1)
        {
            if(log==null)return;
            if(ticket<0)ticket=log.Ticket;
            if(ticket!=0)log.Post(ticket,new LogEntry{Event=LogEvent.Settlement,Step=step});
        }
        private void Note(LogEvent kind,LogReason reason=LogReason.None)
        {
            if(kind==LogEvent.Unbind || kind==LogEvent.Reset || kind==LogEvent.Blur || kind==LogEvent.Pause ||
                kind==LogEvent.Handoff || kind==LogEvent.Context || kind==LogEvent.Waiting) loggedOffer=null;
            int ticket=log==null?0:log.Ticket;
            if(ticket!=0)log.Post(ticket,LogContext(kind,reason));
        }
        private static double Unit(double value)
        {
            return value>=0 && value<=1?Math.Round(value,4):0;
        }
        private static LogReason FailedRead(string error)
        {
            if((error??"").Contains("超时"))return LogReason.Timeout;
            switch(ErrorPolicy.Classify(error))
            {
                case CaptureFault.Drop:return LogReason.Drop;
                case CaptureFault.Retry:return LogReason.Retry;
                default:return LogReason.Stop;
            }
        }
        private void LogDraft(LogEntry e,Scene scene,Rectangle requested)
        {
            var side=scene.Sidebar.Where(a=>a.Id>0).Select(a=>a.Id).Distinct().Take(5).ToArray();
            e.SidebarCandidates=side.Length;
            e.BenchCandidates=scene.BenchSlots.Count(id=>id>0);
            if(e.Visible && e.Layer==LogLayer.Draft)
            {
                var strips=overlay.DraftStrips;
                e.BenchLabels=strips.Count(x=>x.BenchSlot>=0);
                if(scene.DraftContext)
                {
                    e.BenchHeld=strips.Count(x=>x.BenchSlot>=0 && (draftSlots.HeldMask & (1<<x.BenchSlot))!=0);
                    e.BenchRecovered=strips.Count(x=>x.BenchSlot>=0 && (draftSlots.DirectMask & (1<<x.BenchSlot))!=0);
                }
                e.ChoiceLabels=strips.Count(x=>x.BenchSlot<0 && x.SidebarSlot<0 && x.DraftHero>0);
                e.SidebarLabels=strips.Count(x=>x.SidebarSlot>=0 && x.DraftHero>0);
                e.SidebarHeld=strips.Count(x=>x.SidebarSlot>=0 && x.DraftHero>0 && !side.Contains(x.DraftHero));
                var panel=strips.FirstOrDefault(x=>x.Roster!=null);
                if(panel!=null)
                {
                    e.RosterCount=panel.Roster.Length;
                    e.RecentCount=panel.Roster.Count(h=>panel.Recent.Contains(h.Id));
                }
            }
            e.BenchState=e.ChoiceState=e.SidebarState=e.Result==LogReason.Conflict?DraftCheckState.Conflict:
                e.Mode==LogMode.Import?DraftCheckState.Imported:!show?DraftCheckState.Hidden:
                e.Width!=requested.Width || e.Height!=requested.Height?DraftCheckState.SizeMismatch:
                e.Result==LogReason.Unconfirmed?DraftCheckState.Unconfirmed:!e.Visible?DraftCheckState.Layout:DraftCheckState.None;
            if(scene.RecheckingChoices)e.ChoiceState=DraftCheckState.Rechecking;
            if(e.BenchState!=DraftCheckState.None)return;
            e.SidebarState=e.SidebarLabels-e.SidebarHeld<side.Length?
                (side.Any(id=>!Book.Heroes.Any(h=>h.Id==id && h.Count>0 && h.Win>=0 && h.Win<=1))?
                    DraftCheckState.NoData:e.Width<850 || e.Height<480?DraftCheckState.UnsupportedGrid:DraftCheckState.Obstructed):
                e.SidebarHeld>0?DraftCheckState.Stabilized:side.Length==0?DraftCheckState.NoSidebar:DraftCheckState.Shown;
            int slots=e.BenchCandidates;
            e.BenchState=!OverlayLayout.SupportsBench(e.Width,e.Height)?
                DraftCheckState.UnsupportedGrid:slots==0 && e.BenchLabels==0?DraftCheckState.NoReliableSlot:
                e.BenchLabels-e.BenchHeld-e.BenchRecovered==slots?
                    (e.BenchHeld+e.BenchRecovered>0?DraftCheckState.Stabilized:DraftCheckState.Shown):
                scene.BenchSlots.Any(id=>id>0 && !Book.Heroes.Any(h=>h.Id==id && h.Count>0 && h.Win>=0 && h.Win<=1))?
                DraftCheckState.NoData:DraftCheckState.Obstructed;
            e.ChoiceState=scene.RecheckingChoices?DraftCheckState.Rechecking:
                scene.Stabilized && e.ChoiceLabels==3?DraftCheckState.Stabilized:
                scene.Choices.Length!=3?DraftCheckState.NoChoiceRow:
                e.ChoiceLabels==3?DraftCheckState.Shown:DraftCheckState.Layout;
        }
        private static int[] ShownShopChoices(IEnumerable<Strip> strips)
        {
            // Use the layout's validated snapshot, never the next three slots of the build.
            var shop=strips.FirstOrDefault(x=>x.Shop!=null);
            return shop?.Shop.Choices?.Take(3).Select(c=>c.Id).ToArray();
        }
        private void LogScan(int ticket,LogMode mode,ScanFrame f,Scene result,LogReason outcome,
            Rectangle requested,long start,int nextDelay,List<Strip> beforeDraft,PickCheck pickStatus=PickCheck.None,int readyCount=0)
        {
            if(ticket==0 || log==null || log.Ticket!=ticket)return;
            long now=clock.ElapsedMilliseconds;
            var e=LogContext(LogEvent.Scan,LogReason.None);
            e.Mode=mode;e.Result=outcome;e.ElapsedMs=Math.Max(0,now-start);e.NextMs=nextDelay;
            e.Width=requested.Width;e.Height=requested.Height;
            if(f!=null && result!=null)
            {
                e.Width=f.Width;e.Height=f.Height;e.Layout=f.CardLayout;
                e.PickStatus=pickStatus;e.ReadyCount=readyCount;
                e.Portrait=f.SelfRead;e.Source=f.SelfSource;
                if(mode==LogMode.Automatic || mode==LogMode.Shortcut || mode==LogMode.Manual)
                {
                    e.Level=f.Level;e.LevelAssisted=f.LevelAssisted;
                    e.HudState=f.HudState;e.HudScanned=f.HudScanned;e.HudChecked=f.HudChecked;
                    e.HudFirstProof=f.FirstOfferUntil>0;
                    e.HudRaw=f.HudRaw;e.HudAmbiguous=f.HudAmbiguous;e.HudOffered=f.HudOffered.Length;
                    e.HudDiagnostics=f.HudDiagnostics.ToArray();
                    if(f.HudChecked && f.HudScanned && f.HeldItems.Length<=6 &&
                        f.HeldItems.All(id=>id>0 && !string.IsNullOrEmpty(GearCatalog.Name(id))))
                    {
                        e.ItemCandidates=f.HeldItems.ToArray();
                        e.ItemVotes=f.ItemVotes.ToArray();
                        e.ItemReasons=f.ItemReasons.ToArray();
                    }
                    if(f.HudBeforeFilter.Length<=6 && f.HudBeforeFilter.All(id=>Book.Augments.Any(c=>c.Id==id)))
                    {
                        e.HudBeforeFilter=f.HudBeforeFilter.ToArray();
                        e.HudFilters=f.HudFilters.ToArray();
                    }
                    e.HudIds=f.HudIds.Take(Book.MaxOwned).ToArray();
                    e.HudCounts=f.HudCounts.Take(Book.MaxOwned).ToArray();
                    e.HudText=f.HudText;e.HudEvidence=f.HudEvidence;e.HudAdded=f.HudAdded;
                }
                e.SkillSlots=f.SkillSlots>=0 && f.SkillSlots<=4?f.SkillSlots:0;
                e.SkillScore=Unit(f.SkillScore);e.SkillMargin=Unit(f.SkillMargin);
                e.Candidate=f.SelfSource!=SelfEvidence.Conflict && f.SelfSource!=SelfEvidence.None &&
                    Book.Heroes.Any(h=>h.Id==f.SelfHero)?f.SelfHero:0;
                e.Hits=e.Candidate!=0 && e.Identity!=LogIdentity.Manual && e.Hero==e.Candidate?3:heroHits;
                e.Score=Unit(f.SelfScore);e.Margin=Unit(f.SelfMargin);
                e.Scores=CardFusion.Metrics(f,false)?.Take(4).Select(Unit).ToArray();
                e.Margins=CardFusion.Metrics(f,true)?.Take(4).Select(Unit).ToArray();
                e.Approximate=result.Status.Contains("近似");
                if(result.Cards.Count>0)
                {
                    bool partial=result.Partial!=null;
                    e.Independent=partial && result.Partial.Independent;
                    e.Result=partial?LogReason.Partial:LogReason.Full;
                    var row=result.Cards.Take(4).OrderBy(c=>c.X).ToArray();
                    e.Cards=row.Select(c=>c.Id).ToArray();
                    e.Slots=row.Select(c=>(int)(Unit(c.X)*1000)).ToArray();
                    if(e.Layout==0)e.Layout=partial?result.Partial.Columns:row.Length;
                    if(!partial && !e.Approximate && mode!=LogMode.Import && mode!=LogMode.Practice)
                    {
                        if(ticket==loggedTicket && loggedOffer!=null && loggedRound==e.Round &&
                            now-loggedTime<15000 && loggedOffer.Length==row.Length)
                        {
                            for(int i=0;i<row.Length;i++) if(e.Cards[i]!=loggedOffer[i])e.Changed|=1<<i;
                            if(e.Changed!=0)e.Result=LogReason.DealChanged;
                        }
                        loggedOffer=e.Cards;loggedRound=e.Round;loggedTime=now;loggedTicket=ticket;
                    }
                    if(e.Visible)e.Layer=!query.Confirmed && mode!=LogMode.Practice?LogLayer.Names:
                        partial?LogLayer.Partial:LogLayer.Cards;
                }
                else if(result.Heroes.Count>0)
                {
                    e.Result=LogReason.Draft;loggedOffer=null;
                    e.Heroes=result.Heroes.Take(24).ToArray();
                    e.Bench=result.BenchSlots.ToArray();
                    e.Choices=result.Choices.Select(a=>a.Id).Take(3).ToArray();
                    if(e.Visible)e.Layer=LogLayer.Draft;
                }
                else if(result.Shop)
                {
                    e.Result=LogReason.Shop;loggedOffer=null;
                    if(e.Visible)
                    {
                        e.Layer=LogLayer.Shop;
                        e.ShopNext=ShownShopChoices(overlay.DraftStrips);
                    }
                }
                else if(result.Owned.Count!=0)e.Result=LogReason.Owned;
                else if(e.Visible)e.Layer=LogLayer.Check;
                if(e.Result==LogReason.None)
                    e.Result=result.Status.Contains("冲突")?LogReason.Conflict:
                        result.Status.Contains("选人")?LogReason.Unconfirmed:
                        result.Status.Contains("异常")?LogReason.Fault:
                        e.Layout==3 || e.Layout==4 || e.Scores!=null || (f.CardText.Count>0 && f.IconScores.Count>0)?
                            LogReason.Unreadable:LogReason.NoOffer;
                if(!e.Visible)
                    e.Reason=mode==LogMode.Import?LogReason.Unsupported:!show?LogReason.Hidden:
                        e.Width!=requested.Width || e.Height!=requested.Height?LogReason.Size:
                        e.Result==LogReason.Shop && !query.Confirmed?LogReason.Unconfirmed:
                        e.Cards!=null || e.Result==LogReason.Draft || e.Result==LogReason.Shop?LogReason.Layout:e.Result;
                if(target!=null && target.MatchClient && !target.Synthetic && managedStage!=1)
                    e.Probe=ReadProbe.For(e,f,result,gaps);
                if(result.DraftContext || e.Result==LogReason.Draft || (f.Bench.Count>0 && e.Result==LogReason.Conflict))
                {
                    LogDraft(e,result,requested);
                    if(e.Visible && e.Layer==LogLayer.Draft)
                        e.Update=beforeDraft==null?DraftUpdate.First:
                            OverlayDelta.Changed(beforeDraft,overlay.DraftStrips.ToList(),new Rectangle(Point.Empty,requested.Size)).Any()?
                            DraftUpdate.Changed:DraftUpdate.Stable;
                }
                if(managedStage!=1)
                {
                    e.Held=query.Owned.Take(6).ToArray();
                    e.Items=bought.Take(6).ToArray();
                }
            }
            else
            {
                e.Reason=outcome;
                if(heldDraft && e.Visible && outcome==LogReason.Drop)
                {
                    e.Layer=LogLayer.Draft;
                    LogDraft(e,new Scene(),requested);
                    e.BenchState=e.ChoiceState=e.SidebarState=DraftCheckState.Held;e.Update=DraftUpdate.Held;
                }
            }
            log.Post(ticket,e);
        }
    }
}
