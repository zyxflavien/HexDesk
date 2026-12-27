using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    internal sealed class TimelinePage : UserControl
    {
        private const int Miss=1, OutOfFocus=2, NoLabel=4, Slow=8;
        private const int MaxLines=12000, MaxBytes=5*1024*1024, MaxLine=8192;
        private const int SlowMs=1000;
        private static readonly string[] Filters={"全部","识别不全","失焦","缺标签","慢帧 ≥ 1 秒"};
        private static readonly int[] Bits={0,Miss,OutOfFocus,NoLabel,Slow};

        private sealed class Entry
        {
            internal DateTime Time;
            internal string Kind, Outcome, Mode, Layer, Reason, Bench, Choice, Sidebar, Source,Identity;
            internal int SkillSlots, Hits;
            internal string Hud,Filtered,Equipment;
            internal int HudRaw,HudAmbiguous,HudEvidence,HudAdded,HudText;
            internal int[] HudCandidates,HudDiagnostics;
            internal bool HudScanned,LevelAssisted;
            internal int Hero, Round, Level, Ms, Flags, Layout, BenchLabels, BenchHeld, BenchRecovered, BenchCandidates, ChoiceLabels, SidebarLabels, SidebarCandidates, SidebarHeld, Index, Section, Changed;
            internal int[] Cards, Held, Choices, Slots;
            internal bool Approximate, BreakAfter, Dropped;
        }

        private sealed class Snapshot
        {
            internal readonly List<Entry> Events=new List<Entry>();
            internal string Preference="日志设置已关闭";
            internal int Files, Broken, Unavailable, Gaps;
            internal bool Limited, Enabled;
            internal bool Incomplete => Broken+Unavailable+Gaps>0 || Limited;
        }

        // Log input is untrusted. Do not retain arbitrary strings, paths or unknown
        // fields. Only closed vocabulary and bounded numeric IDs reach the UI.
        private static readonly Dictionary<string,string> EventNames=new Dictionary<string,string> {
            {"Enabled","日志开启"},{"Resumed","日志恢复"},{"Bind","绑定窗口"},{"Unbind","已解绑"},
            {"Automatic","自动识别开启"},{"Pause","暂停识别"},{"Focus","窗口回到前台"},{"Blur","窗口失焦"},
            {"Moved","窗口移动"},{"Waiting","等待下一窗口"},{"Handoff","接续窗口"},{"Restore","恢复本局"},
            {"Reset","本局重置"},{"Overlay","浮窗变化"},{"Context","查询条件变化"},{"Scan","识别"},
            {"Exit","助手退出"}
        };
        private static readonly Dictionary<string,string> Reasons=new Dictionary<string,string> {
            {"None","识别记录"},{"Manual","手动调整"},{"Changed","状态变化"},{"Expired","显示超时"},
            {"Hidden","浮窗设置关闭"},{"Unconfirmed","尚未确认"},{"Layout","布局不符"},{"Size","窗口尺寸变化"},
            {"Moved","窗口位置变化"},{"Blur","窗口失焦"},{"Waiting","等待窗口"},{"Closed","窗口关闭"},
            {"Cancelled","识别取消"},{"Unreadable","未读出卡面"},{"NoOffer","未检测到候选"},
            {"Conflict","识别冲突"},{"Unsupported","未支持显示"},{"Timeout","识别超时"},
            {"Drop","未取得帧"},{"Retry","等待重试"},{"Stop","已停止"},{"Fault","识别异常"},
            {"Full","卡面读全"},{"Partial","卡面未读全"},{"DealChanged","候选变化"},
            {"Draft","选人阶段"},{"Shop","商店画面"},{"Owned","识别到已选"}
        };
        private static readonly Dictionary<string,string> Draft=new Dictionary<string,string> {
            {"None","未记录"},{"Shown","已显示"},{"Hidden","浮窗已关"},{"Imported","导入图片"},
            {"SizeMismatch","尺寸不符"},{"UnsupportedGrid","不支持此布局"},{"NoReliableSlot","无可靠槽位"},
            {"Stabilized","短时补稳"},{"Held","短暂保留"},{"Rechecking","三选一重新复核"},
            {"NoSidebar","无可靠左侧位置"},{"NoChoiceRow","未确认三选一"},{"NoData","无统计"},{"Obstructed","受遮挡"},
            {"Layout","布局不符"},{"Conflict","识别冲突"},{"Unconfirmed","待确认"}
        };
        private static readonly Dictionary<string,string> Inventory=new Dictionary<string,string> {
            {"Off","底部识别已关"},{"NotAutomatic","仅自动模式核对"},{"Untrusted","对局未核验"},
            {"NoHero","等待确认本人"},{"Restore","等待重连确认"},{"Throttled","未到复核间隔"},
            {"Foreground","前台或窗口状态变化"},{"Offer","选卡或提示遮挡"},{"Shop","商店暂停"},
            {"OtherScene","场景不明确"},{"Blank","画面未读清"},{"MissingPixels","无有效帧"},
            {"Failed","图标核对异常"},{"Ambiguous","图标难区分"},{"NoHit","未匹配卡片"},
            {"Confirming","复核中"},{"Confirmed","已记入"},{"AlreadyHeld","已有记录"},
            {"Ignored","手动撤销优先"},{"Limit","超过六张"}
        };
        private static readonly Dictionary<string,string> Sources=new Dictionary<string,string> {
            {"None","证据不足"},{"Conflict","头像与技能冲突"},{"Portrait","头像"},{"Skills","技能"},
            {"Both","头像+技能"},{"Manual","手选"},{"Pending","待确认"}
        };
        private static readonly Dictionary<string,string> Modes=new Dictionary<string,string> {
            {"None","识别"},{"Automatic","自动识别"},{"Manual","手动识别"},{"Shortcut","快捷键"},
            {"Practice","模拟画面"},{"Import","图片导入"}
        };
        private static readonly Dictionary<string,string> Layers=new Dictionary<string,string> {
            {"Hidden","已隐藏"},{"Cards","卡面评分"},{"Names","仅名称"},{"Partial","部分卡面"},
            {"Check","待确认"},{"Draft","选人标签"},{"Shop","商店建议"}
        };

        private static string Code(Dictionary<string,object> d,string key,Dictionary<string,string> map)
        {
            object obj;
            string value=d.TryGetValue(key,out obj) ? obj as string : null;
            return value!=null && map.ContainsKey(value) ? value : "";
        }

        private static int Number(Dictionary<string,object> d,string key,int max,int fallback=0)
        {
            object obj;
            if (!d.TryGetValue(key,out obj)) return fallback;
            return obj is int && (int)obj>=0 && (int)obj<=max ? (int)obj : fallback;
        }

        private static bool Flag(Dictionary<string,object> d,string key,bool value)
        {
            object obj;
            return d.TryGetValue(key,out obj) && obj is bool && (bool)obj==value;
        }

        private static int[] Ids(Dictionary<string,object> d,string key,int max)
        {
            object obj;
            if (!d.TryGetValue(key,out obj)) return Array.Empty<int>();
            var values=obj as object[];
            if (values==null || values.Length>max || values.Any(i=>!(i is int) || (int)i<0))
                return Array.Empty<int>();
            return values.Cast<int>().Where(i=>i>0).ToArray();
        }

        private static readonly string[] HudDecisionNames={
            "参与复核","已记","已撤销","无历史","末组未核实","跨批重复","非末组候选",
            "该批已记或撤销","已有图案","旧批无证据","共图冲突","同批多张","数量不符"
        };
        private static string FilteredIcons(Dictionary<string,object> d)
        {
            var ids=Ids(d,"hudBeforeFilter",6);
            object obj;
            if(ids.Length==0 || !d.TryGetValue("hudFilters",out obj))return "";
            var values=obj as object[];
            if(values==null || values.Length!=ids.Length)return "";
            var names=Enum.GetNames(typeof(HudFilter));
            var parts=new List<string>();
            for(int i=0;i<ids.Length;i++)
            {
                int index=Array.IndexOf(names,values[i] as string);
                if(index<0 || index>=HudDecisionNames.Length || !Book.Augments.Any(a=>a.Id==ids[i]))return "";
                parts.Add(ids[i]+" "+HudDecisionNames[index]);
            }
            return string.Join("，",parts);
        }
        private static readonly string[] ItemLabels={
            "待复核","已记入","之前已记","已撤销","首件待手选","互斥","已满","暂不支持"
        };
        private static string EquipmentDetail(Dictionary<string,object> d)
        {
            var ids=Ids(d,"itemCandidates",6);
            var votes=Ids(d,"itemVotes",6);
            object obj;
            if(ids.Length!=votes.Length || !d.TryGetValue("itemReasons",out obj))return "";
            var values=obj as object[];
            if(values==null || values.Length!=ids.Length)return "";
            if(ids.Length==0)return "无可靠候选";
            var names=Enum.GetNames(typeof(ItemCheck));
            var parts=new List<string>();
            for(int i=0;i<ids.Length;i++)
            {
                int index=Array.IndexOf(names,values[i] as string);
                if(index<0 || index>=ItemLabels.Length || votes[i]>3)return "";
                string name=GearCatalog.Name(ids[i]);
                if(string.IsNullOrEmpty(name))return "";
                parts.Add(name+" "+ItemLabels[index]+" ("+votes[i]+"/3)");
            }
            return string.Join("，",parts);
        }
        private static readonly string[] HudReasons={
            "共图缺候选","共图多候选","分差不足","颜色冲突","图案不足","重复或布局冲突","候选辅助","局部补位"
        };
        private static int[] HudReasonsOf(Dictionary<string,object> d)
        {
            object obj;
            if(!d.TryGetValue("hudDiagnostics",out obj))return Array.Empty<int>();
            var values=obj as object[];
            if(values==null || values.Length!=8 || values.Any(i=>!(i is int) || (int)i<0 || (int)i>64))
                return Array.Empty<int>();
            return values.Cast<int>().ToArray();
        }
        private static bool Missing(string state,int actual,int expected)
        {
            if (state=="Hidden" || state=="Imported" || state=="Rechecking") return false;
            return state=="Obstructed" || state=="NoData" || state=="Layout" ||
                state=="UnsupportedGrid" || state=="SizeMismatch" ||
                (expected>0 && actual>=0 && actual<expected);
        }

        private static Entry Parse(JavaScriptSerializer json,string line)
        {
            var d=json.DeserializeObject(line) as Dictionary<string,object>;
            object stamp;
            DateTime utc;
            if (d==null || Number(d,"schema",1)!=1 || !d.TryGetValue("utc",out stamp) ||
                !DateTime.TryParseExact(stamp as string,"yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                    CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out utc))
                return null;
            var e=new Entry {
                Kind=Code(d,"event",EventNames), Time=utc, Ms=Number(d,"ms",int.MaxValue,-1),
                Reason=Code(d,"reason",Reasons), Outcome=Code(d,"result",Reasons), Mode=Code(d,"mode",Modes),
                Hero=Number(d,"hero",int.MaxValue), Round=Number(d,"round",4), Level=Number(d,"level",18), LevelAssisted=Flag(d,"levelAssisted",true), Layout=Number(d,"layout",4),
                Changed=Number(d,"changedMask",15),
                Filtered=FilteredIcons(d),Equipment=EquipmentDetail(d),Hud=Code(d,"hudReason",Inventory),HudScanned=Flag(d,"hudScanned",true),
                HudRaw=Number(d,"hudRawHits",64),HudAmbiguous=Number(d,"hudAmbiguous",64),
                HudDiagnostics=HudReasonsOf(d),HudCandidates=Ids(d,"hudCandidates",6),HudText=Number(d,"hudTextCount",6),
                HudEvidence=Number(d,"hudEvidence",3),HudAdded=Number(d,"hudAdded",6),
                Source=Code(d,"selfSource",Sources),Identity=Code(d,"identity",Sources),
                SkillSlots=Number(d,"skillSlots",4),Hits=Number(d,"hits",3),
                Sidebar=Code(d,"sidebarReason",Draft), SidebarLabels=Number(d,"sidebarLabels",5,-1),
                SidebarHeld=Number(d,"sidebarHeld",5,0), SidebarCandidates=Number(d,"sidebarCandidates",5,0),
                Bench=Code(d,"benchReason",Draft), Choice=Code(d,"choiceReason",Draft),
                BenchHeld=Number(d,"benchHeld",10), BenchRecovered=Number(d,"benchRecovered",10),
                BenchCandidates=Number(d,"benchCandidates",10,-1),
                BenchLabels=Number(d,"benchLabels",32,-1), ChoiceLabels=Number(d,"choiceLabels",3,-1),
                Approximate=Flag(d,"approximate",true), Dropped=Number(d,"dropped",int.MaxValue)>0,
                Cards=Ids(d,"cards",4), Held=Ids(d,"held",6), Slots=Ids(d,"bench",32), Choices=Ids(d,"choices",3)
            };
            if (e.Kind=="") return null;
            string layer=Code(d,"layer",Layers);
            e.Layer=Flag(d,"overlayOn",false) ? "已关闭" :
                Flag(d,"visible",false) ? "已隐藏" : Flag(d,"visible",true) ?
                (layer=="" || layer=="Hidden" ? "显示中" : Layers[layer]) : "";
            if (e.Kind=="Blur" || e.Reason=="Blur" || e.Outcome=="Blur") e.Flags|=OutOfFocus;
            if (e.Kind=="Scan")
            {
                if (e.Outcome=="Partial" || e.Outcome=="Unreadable" || e.Outcome=="Conflict" ||
                    e.Reason=="Unreadable" || (e.Cards.Length>0 && e.Cards.Length<e.Layout)) e.Flags|=Miss;
                if (e.Ms>=SlowMs) e.Flags|=Slow;
                if (e.Mode!="Import" && !Flag(d,"overlayOn",false) &&
                    (Missing(e.Sidebar,e.SidebarLabels,e.SidebarCandidates) ||
                     Missing(e.Bench,e.BenchLabels,e.Slots.Length) ||
                     Missing(e.Choice,e.ChoiceLabels,e.Choices.Length==3 ? 3 : 0))) e.Flags|=NoLabel;
            }
            return e;
        }

        private static bool Exists(string path,bool directory)
        {
            FileAttributes attr;
            try {attr=File.GetAttributes(path);}
            catch (FileNotFoundException) {return false;}
            catch (DirectoryNotFoundException) {return false;}
            if ((attr&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device))!=0 ||
                ((attr&FileAttributes.Directory)!=0)!=directory) throw new IOException();
            return true;
        }

        private static FileStream Open(string path)
        {
            return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        }

        private static void ReadSetting(string root,Snapshot result)
        {
            string marker=Path.Combine(root,"RealtimeLog.enabled");
            const string token="HexDesk-Log-1";
            try
            {
                if (!Exists(marker,false)) return;
                using (var stream=Open(marker))
                {
                    if (stream.Length!=token.Length) throw new IOException();
                    foreach (char c in token) if (stream.ReadByte()!=c) throw new IOException();
                }
                result.Enabled=true;
                result.Preference="日志设置已开启";
            }
            catch (Exception) {result.Preference="日志偏好不可读";}
        }

        // Fixed allowlist. Snapshot lengths before parsing and close each file promptly.
        // Consume newest first, including across rotation. Never follow links.
        private static Snapshot Read(CancellationToken cancel)
        {
            var data=new Snapshot();
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local) || !Path.IsPathRooted(local) || local.StartsWith(@"\\") ||
                !Exists(local,true)) throw new IOException();
            string root=Path.Combine(local,"HexDesk"), dir=Path.Combine(root,"Logs");
            if (!Exists(root,true)) return data;
            ReadSetting(root,data);
            if (!Exists(dir,true)) return data;
            var json=new JavaScriptSerializer {MaxJsonLength=MaxLine,RecursionLimit=6};
            var utf8=new UTF8Encoding(false,true);
            int budget=MaxLines,section=0;
            Entry newer=null;
            bool interrupted=false,missing=false;
            for (int file=0;file<5;file++)
            {
                cancel.ThrowIfCancellationRequested();
                string path=Path.Combine(dir,file==0 ? "live.jsonl" : "live."+file+".jsonl");
                byte[] bytes;
                try
                {
                    if (!Exists(path,false)) {missing=true;continue;}
                    if (missing) {data.Gaps++;interrupted=true;missing=false;}
                    using (var stream=Open(path))
                    {
                        long length=stream.Length;
                        if (length>MaxBytes) throw new IOException();
                        bytes=new byte[(int)length];
                        int pos=0;
                        while (pos<bytes.Length)
                        {
                            cancel.ThrowIfCancellationRequested();
                            int n=stream.Read(bytes,pos,bytes.Length-pos);
                            if (n==0) throw new EndOfStreamException();
                            pos+=n;
                        }
                    }
                    data.Files++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                    ex is System.Security.SecurityException)
                {
                    data.Unavailable++;
                    interrupted=true;
                    continue;
                }

                int end=bytes.Length;
                if (end>0 && bytes[end-1]!=10)
                {
                    data.Broken++; interrupted=true;
                    while (end>0 && bytes[end-1]!=10) end--;
                }
                while (end>0)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (budget--<=0) {data.Limited=true;return data;}
                    int start=end-1;
                    while (start>0 && bytes[start-1]!=10) start--;
                    int length=end-start-1;
                    end=start;
                    Entry e=null;
                    if (length>0 && length<=MaxLine)
                    {
                        try {e=Parse(json,utf8.GetString(bytes,start,length));}
                        catch (Exception) {e=null;}
                    }
                    if (e==null) {data.Broken++;interrupted=true;continue;}
                    if (e.Dropped) data.Gaps++;
                    bool boundary=newer==null || newer.Kind=="Enabled" || newer.Kind=="Resumed" ||
                        newer.Kind=="Bind" || newer.Kind=="Handoff" || newer.Kind=="Reset" ||
                        e.Kind=="Exit" || e.Kind=="Unbind";
                    bool gap=!boundary && (newer.Time<e.Time || newer.Time-e.Time>TimeSpan.FromMinutes(5));
                    if (gap) data.Gaps++;
                    if (boundary || gap || interrupted || newer.Dropped) section++;
                    e.Section=section;
                    e.BreakAfter=gap || interrupted;
                    e.Index=data.Events.Count;
                    data.Events.Add(e);
                    newer=e;
                    interrupted=false;
                }
            }
            return data;
        }

        private readonly Rows list;
        private readonly Button refresh;
        private readonly Button[] choices=new Button[Filters.Length];
        private readonly PeriodBox period;
        private readonly ToolTip hint=new ToolTip {InitialDelay=350,AutoPopDelay=15000};
        private readonly Dictionary<int,string> heroes,augments;
        private readonly List<Entry> shown=new List<Entry>();
        private readonly List<Entry> context=new List<Entry>();
        private readonly List<int> segments=new List<int>();
        private readonly List<Rectangle> rowBounds=new List<Rectangle>();
        private Snapshot snapshot=new Snapshot();
        private CancellationTokenSource loading;
        private Entry current;
        private bool pending, rebuilding, loaded, failed;
        private int selectedFilter, split, bodyHeight, bottom;
        private const int Body=104;
        private string footer="",hover="";

        internal TimelinePage()
        {
            AutoScaleMode=AutoScaleMode.None;
            DoubleBuffered=ResizeRedraw=true;
            BackColor=Night;
            ForeColor=Ink.Text;
            heroes=Book.Heroes.ToDictionary(h=>h.Id,h=>h.Name);
            augments=Book.Augments.ToDictionary(a=>a.Id,a=>a.Name);
            list=Add(this,new Rows(54));
            list.Draw=DrawRow;
            list.Choose=(i,x)=> { if(i>=0 && i<shown.Count) SelectEntry(shown[i]); };
            list.Tip=i=>i>=0 && i<shown.Count ? Describe(shown[i]) : "";
            period=Add(this,new PeriodBox {AccessibleName="日志时段"});
            period.SelectedIndexChanged+=(s,e)=> {if (!rebuilding) Filter();};
            refresh=Btn(this,"重新读取",Reload);
            hint.SetToolTip(refresh,"只读本机已保存的日志，不改变记录开关。");
            hint.SetToolTip(period,"记录按绑定、接续、重置或中断分段。记录段不等于完整对局。");
            for (int i=0;i<choices.Length;i++)
            {
                int index=i;
                choices[i]=Btn(this,Filters[i],()=> {selectedFilter=index; Filter();});
            }
            hint.SetToolTip(choices[1],"卡面未读出、只读到部分候选或识别冲突。没有候选的帧不算漏识。");
            hint.SetToolTip(choices[2],"窗口失焦事件及因失焦未能完成的识别或浮窗变化。");
            hint.SetToolTip(choices[3],"左侧、备战席或三选一标签不足、受遮挡、缺统计或布局不符。不计主动关闭浮窗。");
            hint.SetToolTip(choices[4],"一次识别耗时至少 1,000 毫秒。该值不代表游戏帧率。");
            RebuildPeriods();
            Arrange();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) {loading?.Cancel();hint.Dispose();}
            base.Dispose(disposing);
        }

        // Reload is the only entry for reading. A host may request it just before
        // making this tab visible. Merely constructing or laying out a page does no IO.
        internal void Reload()
        {
            if (IsDisposed || Disposing) return;
            pending=true;
            StartIfReady();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            StartIfReady();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible && loading!=null) {loading.Cancel();pending=true;}
            else StartIfReady();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (loading!=null)
            {
                loading.Cancel();
                loading=null;
                pending=true;
            }
            base.OnHandleDestroyed(e);
        }

        private void StartIfReady()
        {
            if (!pending || !IsHandleCreated || !Visible || loading!=null || IsDisposed || Disposing) return;
            pending=false;
            var request=loading=new CancellationTokenSource();
            refresh.Text="读取中…";
            Invalidate();
            Task.Run(() =>
            {
                Snapshot next=null;
                try {next=Read(request.Token);}
                catch (Exception) {next=null;}
                try {BeginInvoke((Action)(()=>FinishRead(request,next)));}
                catch (InvalidOperationException) { /* Handle destroyed. UI owns cancellation. */ }
            });
        }

        private void FinishRead(CancellationTokenSource request,Snapshot next)
        {
            bool cancelled=request.IsCancellationRequested;
            request.Dispose();
            if (request!=loading) return;
            loading=null;
            if (IsDisposed || Disposing) return;
            refresh.Text="重新读取";
            if (!cancelled)
            {
                loaded=true;
                failed=next==null;
                snapshot=next ?? new Snapshot {Preference="日志不可读"};
                RebuildPeriods();
            }
            Invalidate();
            StartIfReady();
        }

        internal void Arrange()
        {
            if (list==null || choices[4]==null) return;
            int w=Math.Max(1,Units(Width)), h=Math.Max(1,Units(Height));
            split=w*43/100;
            bottom=h-31;
            bodyHeight=bottom-Body;
            int timeWidth=Math.Min(326,Math.Max(236,w/3));
            period.Font=Face(14);
            period.ItemHeight=D(24);
            period.DropDownWidth=D(Math.Max(timeWidth,310));
            Put(period,w-107-timeWidth,9,timeWidth,32);
            Put(refresh,w-99,5,99,36);
            refresh.Font=Face(14,true);
            for (int i=0;i<choices.Length;i++)
            {
                int x=(w+6)*i/5;
                Put(choices[i],x,52,Math.Max(1,(w+6)*(i+1)/5-x-6),38);
                choices[i].Font=Face(14,true);
            }
            int available=Math.Max(1,bodyHeight-38);
            int rows=Math.Max(1,available/55);
            list.HeightPerRow=Math.Max(1,D(available)/rows);
            Put(list,0,Body+38,split,available);
            list.Height=rows*list.HeightPerRow;
            list.RefreshRows(shown.Count,false);
            BuildContext();
            Invalidate(true);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange();
        }

        private static string Local(Entry e,string format)
        {
            return e.Time.ToLocalTime().ToString(format,CultureInfo.InvariantCulture);
        }

        private void RebuildPeriods()
        {
            string last=period.SelectedItem as string;
            rebuilding=true;
            period.BeginUpdate();
            period.Items.Clear(); segments.Clear();
            period.Items.AddRange(new object[]{"全部时段","末条记录前 15 分钟","末条记录前 1 小时","末条记录前 24 小时"});
            foreach(var group in snapshot.Events.GroupBy(e=>e.Section).Take(100))
            {
                Entry start=group.Last(),end=group.First();
                string from=Local(start,"MM/dd HH:mm:ss");
                string to=Local(end,start.Time.ToLocalTime().Date==end.Time.ToLocalTime().Date?"HH:mm:ss":"MM/dd HH:mm:ss");
                period.Items.Add("记录段  "+from+" – "+to+"  ·  "+group.Count()+" 条");
                segments.Add(group.Key);
            }
            period.SelectedIndex=last!=null && period.Items.Contains(last) ? period.Items.IndexOf(last) : 0;
            period.EndUpdate();
            rebuilding=false;
            Filter();
        }

        private void Filter()
        {
            shown.Clear();
            int[] counts=new int[Bits.Length];
            int pos=period.SelectedIndex;
            int section=pos>=4 && pos-4<segments.Count ? segments[pos-4] : 0;
            int minutes=pos==1 ? 15 : pos==2 ? 60 : pos==3 ? 1440 : 0;
            DateTime last=snapshot.Events.Count==0 ? DateTime.MinValue : snapshot.Events[0].Time;
            foreach (var e in snapshot.Events)
            {
                if (section!=0 && e.Section!=section) continue;
                if (minutes>0 && (e.Time>last || (last-e.Time).TotalMinutes>minutes)) continue;
                for (int i=0;i<Bits.Length;i++)
                    if (i==0 || (e.Flags&Bits[i])!=0) counts[i]++;
                if (selectedFilter==0 || (e.Flags&Bits[selectedFilter])!=0) shown.Add(e);
            }
            for (int i=0;i<choices.Length;i++)
            {
                choices[i].Text=Filters[i]+"   "+counts[i];
                Mark(choices[i],selectedFilter==i);
            }
            var notices=new List<string>();
            if (snapshot.Broken!=0) notices.Add("跳过 "+snapshot.Broken+" 条损坏或未写完的记录");
            if (snapshot.Unavailable!=0) notices.Add(snapshot.Unavailable+" 份文件过大或不可读");
            if (snapshot.Gaps!=0) notices.Add("记录有间断");
            if (snapshot.Limited) notices.Add("最多读取最新 "+MaxLines+" 行");
            if (snapshot.Events.Any(e=>e.Section>100)) notices.Add("单独列出最近 100 段");
            footer=notices.Count>0 ? string.Join("  ·  ",notices)+"。记录段不等于完整对局，无法确认实际选择或胜负。" :
                "本机时间  ·  按窗口接续、重置或中断分段。日志只反映识别与浮窗状态，无法确认实际选择和胜负。";
            list.EmptyText=EmptyTitle();
            list.RefreshRows(shown.Count);
            SelectEntry(shown.FirstOrDefault());
        }

        private string EmptyTitle()
        {
            if (!loaded) return "等待打开记录";
            if (failed || snapshot.Unavailable!=0 && snapshot.Events.Count==0) return "暂时无法读取日志";
            if (snapshot.Events.Count>0) return "这个筛选条件下没有事件";
            if (snapshot.Broken>0) return "没有可解析的记录";
            if (snapshot.Preference=="日志偏好不可读") return "无法确认日志开关";
            return snapshot.Enabled ? "暂无可复盘的记录" : "实时日志已关闭";
        }

        private string EmptyHelp()
        {
            if (!loaded) return "打开此页时会读取本机已有记录。";
            if (snapshot.Events.Count>0) return "选择「全部」或切换时段，查看其他事件。";
            if (failed || snapshot.Incomplete || snapshot.Preference=="日志偏好不可读")
                return "请检查本机日志是否完整，稍后可重新读取。";
            return snapshot.Enabled ? "有新记录后，点「重新读取」查看。" :
                "在设置里开启实时日志后，才能回看之后的识别事件。";
        }

        private void SelectEntry(Entry entry)
        {
            current=entry;
            BuildContext();
            list.Invalidate();
            Invalidate();
        }

        private void BuildContext()
        {
            context.Clear();
            rowBounds.Clear();
            if (current==null) return;
            int count=bodyHeight>=404 ? 5 : 3;
            int first=current.Index, last=current.Index;
            while (first>0 && current.Index-first<count-1 && snapshot.Events[first-1].Section==current.Section) first--;
            while (last+1<snapshot.Events.Count && last-current.Index<count-1 &&
                snapshot.Events[last+1].Section==current.Section) last++;
            int start=Math.Max(first,Math.Min(current.Index-count/2,last-count+1));
            for (int i=Math.Min(last,start+count-1);i>=start;i--) context.Add(snapshot.Events[i]);
        }

        private string HeroName(Entry e)
        {
            string name;
            return heroes.TryGetValue(e.Hero,out name) ? name : e.Hero>0 ? "英雄 #"+e.Hero : "英雄待确认";
        }

        private string Names(int[] ids,bool champion=false)
        {
            var dict=champion ? heroes : augments;
            return string.Join("  /  ",ids.Select(id=>dict.ContainsKey(id) ? dict[id] : "#"+id));
        }

        private static string Title(Entry e)
        {
            if (e.Kind!="Scan") return EventNames[e.Kind];
            if (e.Outcome!="" && e.Outcome!="None") return Reasons[e.Outcome];
            return e.Reason=="" ? "识别记录" : Reasons[e.Reason];
        }

        private static string Mode(Entry e)
        {
            return e.Mode=="" ? "助手事件" : Modes[e.Mode];
        }

        private static string LabelState(string state,int n)
        {
            if (n<0) return state=="" ? "未知" : Draft[state];
            return "已显示 "+n+(state=="" || state=="Shown" ? "" : "（"+Draft[state]+"）");
        }

        private static string Summary(Entry e)
        {
            if (e.SidebarLabels>=0)
                return "左侧 "+e.SidebarLabels+(e.SidebarHeld>0?"（暂留 "+e.SidebarHeld+"）":"")+
                    "  ·  备战席 "+Math.Max(0,e.BenchLabels)+"  ·  中央 "+Math.Max(0,e.ChoiceLabels);
            if (e.Bench!="" || e.Choice!="")
                return "备战席 "+LabelState(e.Bench,e.BenchLabels)+"   ·   三选一 "+LabelState(e.Choice,e.ChoiceLabels);
            if (e.Outcome=="DealChanged" && e.Changed!=0)
                return "第 "+string.Join("、",Enumerable.Range(1,4).Where(i=>(e.Changed & (1<<(i-1)))!=0))+
                    " 格与上次记录不同，原因未知。";
            if (e.Kind=="Scan" && e.Cards.Length>0)
                return "认出 "+e.Cards.Length+(e.Layout>0?" / "+e.Layout:"")+" 张"+(e.Approximate?" · 近似":"");
            if (e.Reason!="" && Reasons[e.Reason]!=Title(e)) return Reasons[e.Reason];
            return e.Layer!="" ? "浮窗 "+e.Layer : "未记录浮窗状态";
        }

        private static string InventoryDetail(Entry e)
        {
            if(e.Hud=="")return "";
            return "底部  "+Inventory[e.Hud]+(e.HudScanned?"  ·  图标 "+e.HudRaw+"  ·  复核 "+e.HudEvidence+
                "/3  ·  记入 "+e.HudAdded:"");
        }
        private static string Evidence(Entry e)
        {
            if(e.Source=="")return "";
            string label=e.Source=="Conflict"?"头像与技能冲突，未确认":
                e.Source=="None"?"英雄待确认":Sources[e.Source]+"复核 "+e.Hits+"/3";
            return label+" · 技能 "+e.SkillSlots+" 槽";
        }

        private string Content(Entry e)
        {
            if (e.Cards.Length>0) return Names(e.Cards);
            if (e.Choices.Length>0) return Names(e.Choices,true);
            if (e.Slots.Length>0) return Names(e.Slots,true);
            if (e.Held.Length>0) return "已选  "+Names(e.Held);
            return Summary(e);
        }

        private string Describe(Entry e)
        {
            var lines=new List<string> {Local(e,"yyyy/MM/dd HH:mm:ss.fff")+"  "+Mode(e)+"  "+Title(e),
                HeroName(e)+(e.Round==0 ? "" : "  第 "+e.Round+" 轮")};
            if (e.Level>0) lines.Add("本帧等级  "+e.Level);
            if (e.LevelAssisted) lines.Add("轮次依据  等级和新一批选卡");
            if (e.Hero>0 && e.Identity!="") lines.Add("本人来源  "+Sources[e.Identity]);
            if (e.Source!="") lines.Add(Evidence(e));
            if(e.Hud!="")
            {
                lines.Add(InventoryDetail(e));
                if(!string.IsNullOrEmpty(e.Equipment))lines.Add("装备  "+e.Equipment);
                if(e.HudScanned)lines.Add("候选 "+e.HudCandidates.Length+"，待区分 "+e.HudAmbiguous+"，文字 "+e.HudText);
                if(e.HudScanned && !string.IsNullOrEmpty(e.Filtered))lines.Add("筛选前 "+e.Filtered);
                if(e.HudScanned && e.HudDiagnostics!=null && e.HudDiagnostics.Any(n=>n>0))
                    lines.Add(string.Join("  ",Enumerable.Range(0,e.HudDiagnostics.Length).Where(i=>e.HudDiagnostics[i]>0)
                        .Select(i=>HudReasons[i]+" "+e.HudDiagnostics[i])));
            }
            if (e.Ms>=0) lines.Add("识别耗时 "+e.Ms+" 毫秒");
            if (e.Layer!="") lines.Add("浮窗 "+e.Layer);
            if (e.Reason!="") lines.Add("原因  "+Reasons[e.Reason]);
            if (e.Cards.Length>0) lines.Add("候选  "+Names(e.Cards));
            if (e.Slots.Length>0) lines.Add("备战席  "+Names(e.Slots,true));
            if (e.Choices.Length>0) lines.Add("三选一  "+Names(e.Choices,true));
            if (e.Held.Length>0) lines.Add("已选记录  "+Names(e.Held));
            if (e.SidebarLabels>=0)
            {
                lines.Add("左侧  "+LabelState(e.Sidebar,e.SidebarLabels)+"，当帧候选 "+e.SidebarCandidates+"，暂留 "+e.SidebarHeld);
                lines.Add("备战席  "+LabelState(e.Bench,e.BenchLabels)+(e.BenchCandidates<0?"":"，原始 "+
                    e.BenchCandidates+"，复核 "+e.BenchRecovered+"，暂留 "+e.BenchHeld));
                lines.Add("中央  "+LabelState(e.Choice,e.ChoiceLabels));
            }
            else if (e.Bench!="" || e.Choice!="") lines.Add(Summary(e));
            if (e.Dropped || e.BreakAfter) lines.Add("相邻记录有缺口");
            return string.Join("\r\n",lines);
        }

        private static Rectangle Box(int x,int y,int w,int h)
        {
            return new Rectangle(D(x),D(y),Math.Max(1,D(w)),Math.Max(1,D(h)));
        }

        private static Color Accent(Entry e)
        {
            return e.Flags!=0 || e.Dropped ? Gold :
                e.Kind=="Scan" && e.Outcome!="NoOffer" ? Mint : Soft;
        }

        private void DrawRow(Graphics g,int index,Rectangle bounds,bool over)
        {
            if (index<0 || index>=shown.Count) return;
            var e=shown[index];
            bool chosen=e==current;
            int width=Units(bounds.Width), h=Units(bounds.Height);
            Rectangle Row(int x,int y,int rw,int rh)
            {
                var box=Box(x,y,rw,rh);
                box.Offset(0,bounds.Y);
                return box;
            }
            if (chosen || over) Fill(g,chosen ? Selected : Hot,bounds);
            if (chosen) Fill(g,Mint,Row(0,0,3,h));
            int cy=h/2;
            Write(g,Local(e,"HH:mm:ss"),Row(13,cy-12,69,24),chosen ? Mint : Soft,13,true);
            if (index>0 && shown[index-1].Section==e.Section) Fill(g,Stroke,Row(86,0,2,cy-7));
            if (index+1<shown.Count && shown[index+1].Section==e.Section) Fill(g,Stroke,Row(86,cy+7,2,h-cy-7));
            using (var dot=new SolidBrush(Accent(e))) g.FillEllipse(dot,Row(83,cy-4,8,8));
            Write(g,Title(e),Row(104,cy-22,width-193,23),chosen ? Mint : Ink.Text,15,true);
            string metadata=e.Layer=="" ? Mode(e) : "浮窗 "+e.Layer;
            if (e.Hero>0) metadata=HeroName(e)+"  ·  "+metadata;
            if (e.Mode=="Practice" || e.Mode=="Import") metadata=Mode(e)+"  ·  "+metadata;
            Write(g,metadata,Row(104,cy+1,width-115,21),Soft,13);
            if (e.Ms>=0) Write(g,e.Ms+" ms",Row(width-96,cy-22,84,23),
                (e.Flags&Slow)!=0 ? Gold : Soft,13,false,true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (choices[4]==null || split<=0) return;
            Graphics g=e.Graphics;
            int w=Units(Width);
            int x=split+12, rw=w-x;
            Fill(g,Mint,Box(0,10,4,25));
            Write(g,"识别时间线",Box(15,0,125,44),Ink.Text,21,true);
            string state=loading!=null ? "正在读取本机记录…" : !loaded ? "本机日志" :
                snapshot.Preference+(snapshot.Files>0 ? "   ·   "+snapshot.Files+" 份文件" : "");
            Write(g,state,Box(146,0,Units(period.Left)-155,45),snapshot.Enabled && !failed ? Soft : Gold,14);
            Fill(g,Ink.Panel,Box(0,Body,split,bodyHeight));
            Fill(g,Ink.Panel,Box(x,Body,rw,bodyHeight));
            Write(g,"事件  ·  最新在前",Box(14,Body,155,37),Soft,14,true);
            Write(g,shown.Count+" 条",Box(split-118,Body,101,37),Mint,14,true,true);
            Fill(g,Stroke,Box(12,Body+37,split-24,1));
            Write(g,footer,Box(2,bottom+2,w-5,28),snapshot.Incomplete ? Gold : Soft,13);
            rowBounds.Clear();
            if (current==null)
            {
                int y=Body+bodyHeight/2-35;
                Gem(g,Box(x+24,y+4,25,25),Mint);
                Write(g,EmptyTitle(),Box(x+63,y,rw-76,32),Ink.Text,17,true);
                Write(g,EmptyHelp(),Box(x+24,y+41,rw-40,25),Soft,14);
                return;
            }
            Entry entry=current;
            int inset=x+18,inner=rw-36, top=Body+11;
            if (entry.Hero>0 && heroes.ContainsKey(entry.Hero))
                Avatar(g,entry.Hero,Box(inset,top+3,44,44));
            else Gem(g,Box(inset+6,top+9,32,32),Accent(entry));
            Write(g,Title(entry),Box(inset+57,top,inner-185,26),Ink.Text,18,true);
            Write(g,Local(entry,"HH:mm:ss.fff"),Box(inset+inner-124,top,124,26),Accent(entry),16,true,true);
            string sub=Mode(entry);
            if (entry.Hero>0) sub=HeroName(entry)+"  ·  "+(entry.Identity!=""?Sources[entry.Identity]+"确认":sub);
            if (entry.Round>0) sub+="   ·   第 "+entry.Round+" 轮";
            Write(g,sub,Box(inset+57,top+26,inner-156,23),Soft,13);
            Write(g,Local(entry,"yyyy/MM/dd"),Box(inset+inner-96,top+26,96,23),Soft,13,false,true);

            int row=top+57;
            string stateLine=entry.Layer=="" ? "未记录浮窗状态" : "浮窗 "+entry.Layer;
            if (entry.Level>0) stateLine+="   ·   "+entry.Level+" 级";
            if (entry.Ms>=0) stateLine+="   ·   "+entry.Ms+" ms";
            if (entry.Reason!="" && entry.Reason!="None" && entry.Reason!=entry.Outcome) stateLine+="   ·   "+Reasons[entry.Reason];
            Write(g,"状态",Box(inset,row,56,24),Soft,14);
            Write(g,stateLine,Box(inset+61,row,inner-61,24),(entry.Flags&Slow)!=0 ? Gold : Ink.Text,14);
            string key=entry.Cards.Length>0 ? "候选" : entry.Choices.Length>0 ? "三选一" :
                entry.Slots.Length>0 ? "备战席" : entry.Held.Length>0 ? "本局" : "记录";
            string value=Content(entry);
            if (key=="记录" && value==stateLine) value="仅记录此事件的状态变化";
            Write(g,key,Box(inset,row+27,60,24),Soft,14);
            Write(g,value,Box(inset+61,row+27,inner-61,24),Mint,14,true);

            string explanation;
            if (entry.Dropped || entry.BreakAfter) explanation="相邻记录有缺口，无法还原连续变化。";
            else if (entry.SidebarLabels>=0) explanation=Summary(entry);
            else if (entry.Source!="") explanation=Evidence(entry);
            else if ((entry.Flags&NoLabel)!=0 || entry.Cards.Length>0) explanation=Summary(entry);
            else if ((entry.Flags&OutOfFocus)!=0) explanation="目标窗口未在前台。无法判断玩家操作。";
            else if ((entry.Flags&Miss)!=0) explanation="识别证据不足，无法确认完整卡面。";
            else if (entry.Hud!="" && (entry.HudScanned || entry.Outcome=="NoOffer")) explanation=InventoryDetail(entry);
            else if (entry.Kind=="Scan" && entry.Outcome=="NoOffer") explanation="本次未检测到候选，不计为识别不全。";
            else if ((entry.Flags&Slow)!=0) explanation="识别耗时达到 1 秒，不代表游戏帧率。";
            else explanation="仅显示当时记录到的状态。";
            Write(g,"说明",Box(inset,row+54,56,24),Soft,14);
            Write(g,explanation,Box(inset+61,row+54,inner-61,24),entry.Flags!=0 || entry.Source=="Conflict" ? Gold : Soft,14);

            int header=Body+154;
            Fill(g,Stroke,Box(inset,header,inner,1));
            Write(g,"前后事件",Box(inset,header+4,112,30),Ink.Text,15,true);
            Write(g,"同一记录段  ·  从早到晚",Box(inset+110,header+4,inner-110,30),Soft,13,false,true);
            int max=bodyHeight>=404 ? 5 : 3;
            int step=Math.Min(66,(bodyHeight-196)/max);
            for (int i=0;i<context.Count;i++)
            {
                var item=context[i];
                int y=header+36+i*step;
                bool selected=item==entry;
                Rectangle hit=Box(inset-5,y,inner+10,step-2);
                rowBounds.Add(hit);
                if (selected) Fill(g,Selected,hit);
                Color color=selected ? Mint : Soft;
                int mid=y+(step-2)/2;
                Write(g,Local(item,"HH:mm:ss"),Box(inset+3,mid-11,73,22),color,13,true);
                Write(g,Title(item),Box(inset+81,mid-11,105,22),selected ? Mint : Ink.Text,14,true);
                string info=Content(item);
                if (item.Layer!="" && info!="浮窗 "+item.Layer) info=item.Layer+"  ·  "+info;
                Write(g,info,Box(inset+188,mid-11,inner-191,22),color,13);
            }
            if (context.Count==1)
                Write(g,"这一段只有一条可读事件。",Box(inset,header+39+step,inner,28),Soft,13);
        }

        private int Hit(Point pt)
        {
            for (int i=0;i<rowBounds.Count && i<context.Count;i++)
                if (rowBounds[i].Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i=Hit(e.Location);
            Cursor=i>=0 ? Cursors.Hand : Cursors.Default;
            string tip=i>=0 ? Describe(context[i]) : e.Y>=D(bottom) ? footer :
                e.X>=D(split+12) && e.Y>=D(Body) && current!=null ? Describe(current) : "";
            if (tip!=hover) {hover=tip;hint.SetToolTip(this,tip);}
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i=Hit(e.Location);
            if (e.Button==MouseButtons.Left && i>=0) SelectEntry(context[i]);
        }

        private sealed class PeriodBox : ComboBox
        {
            internal PeriodBox()
            {
                DropDownStyle=ComboBoxStyle.DropDownList;
                FlatStyle=FlatStyle.Flat;
                DrawMode=DrawMode.OwnerDrawFixed;
                BackColor=Ink.Panel;
                ForeColor=Ink.Text;
                IntegralHeight=true;
                MaxDropDownItems=12;
                SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);
            }

            protected override void OnSelectedIndexChanged(EventArgs e)
            {
                base.OnSelectedIndexChanged(e);
                Invalidate();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Focused ? Selected : Ink.Panel);
                Write(e.Graphics,Text,new Rectangle(D(11),0,Width-D(38),Height),Ink.Text);
                Write(e.Graphics,"▾",new Rectangle(Width-D(24),0,D(18),Height),Mint,15,true);
            }
            protected override void OnDrawItem(DrawItemEventArgs e)
            {
                if (e.Index<0 || e.Index>=Items.Count) return;
                bool on=(e.State&DrawItemState.Selected)!=0;
                Fill(e.Graphics,on ? Selected : Ink.Panel,e.Bounds);
                var rect=e.Bounds;
                rect.Inflate(-D(8),0);
                Write(e.Graphics,(string)Items[e.Index],rect,on ? Mint : Ink.Text);
            }
        }
    }
}
