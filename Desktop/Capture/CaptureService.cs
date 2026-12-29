using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HexDesk
{
    public sealed class OcrLine
    {
        public string Text = "";
        public int X, Y, Width, Height;
    }

    internal enum HudRead { Skipped, NoMatch, LowScore, LowMargin, Hit, Unavailable }

    internal enum InventoryState
    {
        None, Off, NotAutomatic, Untrusted, NoHero, Restore, Throttled, Foreground,
        Offer, Shop, OtherScene, Blank, MissingPixels, Failed, Ambiguous, NoHit,
        Confirming, Confirmed, AlreadyHeld, Ignored, Limit
    }

    internal enum ItemCheck { Confirming, Added, AlreadyHeld, Undone, FirstUnknown, Conflict, Limit, Unsupported }

    internal enum HudFilter
    {
        Vote, Held, Undone, NoHistory, Unverified, Repeated, Outside,
        Closed, Previous, OldBatch, Shared, Competing, Count
    }

    internal enum SelfEvidence { None, Portrait, Skills, Both, Conflict }

    public sealed class ScanFrame
    {
        public int Width, Height;
        public List<OcrLine> Lines = new List<OcrLine>();
        public List<int> Bench = new List<int>();
        // Fixed left-to-right slots. Zero means no reliable portrait at this location.
        public readonly int[] BenchSlots = new int[10];
        // Supplemental, display-only evidence. Never used for draft identity or match history.
        internal readonly int[] BenchDirect = new int[10], BenchSupport = new int[10];
        public Dictionary<int, Dictionary<int, float>> IconScores = new Dictionary<int, Dictionary<int, float>>();
        internal readonly List<OcrLine> SkinText = new List<OcrLine>();
        // Same-frame title evidence for MatchOutcome only. Never merge with Lines.
        internal readonly List<OcrLine> OutcomeText = new List<OcrLine>();
        public List<OcrLine> CardText = new List<OcrLine>();
        public int CardLayout;
        // Final consumption occurs once per frame on the UI thread, not in
        // the repeated foreground authorization callbacks.
        internal bool InventoryObserved,DealObserved;
        internal long FirstOfferUntil;
        internal int HudFirstProof;
        // Level is local to this frame. Zero means no permitted, reliable reading.
        public int Level;
        internal bool LevelAssisted;
        public int SelfHero;
        // SelfRead, SelfScore and SelfMargin describe the portrait only.
        // SelfHero is the combined decision, never the ID of either conflicting candidate.
        internal HudRead SelfRead;
        internal SelfEvidence SelfSource;
        internal int SkillSlots;
        internal float SkillScore,SkillMargin;
        internal bool HudChecked,HudScanned;
        internal InventoryState HudState;
        internal int HudRaw,HudAmbiguous,HudEvidence,HudAdded,HudText;
        internal int[] HudBeforeFilter=Array.Empty<int>();
        internal HudFilter[] HudFilters=Array.Empty<HudFilter>();
        internal int[] HudDiagnostics=Array.Empty<int>();
        internal int[] HudRecent=Array.Empty<int>();
        internal int[] HudKnown=Array.Empty<int>();
        internal int[] HudOffered=Array.Empty<int>(),HudIds=Array.Empty<int>(),HudCounts=Array.Empty<int>();
        internal int[] ItemVotes=Array.Empty<int>();
        internal ItemCheck[] ItemReasons=Array.Empty<ItemCheck>();
        internal int[] HeldItems=Array.Empty<int>(),HeldAugments=Array.Empty<int>();
        public float SelfScore, SelfMargin;
        public string Error = "";
    }

    public static partial class CaptureService
    {
        [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
        [DllImport("HexCapture.dll", CallingConvention=CallingConvention.StdCall, ExactSpelling=true)]
        private static extern int HexBorderMode(int mode);
        internal static int BorderMode(int mode)
        {
            try { return HexBorderMode(mode); }
            catch(EntryPointNotFoundException) { return -1; }
            catch(DllNotFoundException) { return -4; }
            catch(BadImageFormatException) { return -4; }
        }

        static partial void DetectBench(ScanFrame frame, IntPtr bgra, int width, int height, int stride);
        static partial void DetectCardIcons(ScanFrame frame, IntPtr bgra, int width, int height, int stride);

        private const int Probe = 0, Window = 1, ImageFile = 2;
        private const int TimeoutMs = 8000;
        private static int busy;

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private delegate void LineSink([MarshalAs(UnmanagedType.LPWStr)] string text,
            int x, int y, int width, int height);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void BenchSink(IntPtr bgra, int width, int height, int stride);

        [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
        [DllImport("HexCapture.dll", CallingConvention = CallingConvention.Cdecl,
            ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int HexReadV2(int mode, IntPtr hwnd, uint pid, uint tid,
            [In] byte[] image, uint length, ulong deadline, LineSink line, BenchSink bench,
            out int width, out int height, [Out] StringBuilder message, int capacity);

        public static ScanFrame Read(IntPtr hwnd)
        {
            return ReadWindow(hwnd,null);
        }

        internal static ScanFrame ReadWindow(IntPtr hwnd,Func<ScanFrame,bool> allowSelf,Func<ScanFrame,bool> allowInventory=null,Func<ScanFrame,bool> allowLevel=null)
        {
            uint pid;
            if (hwnd == IntPtr.Zero) return Failure("请先选择目标窗口。");
            uint tid = GetWindowThreadProcessId(hwnd, out pid);
            if (tid == 0 || pid == 0) return Failure("窗口已失效，请重新选择。");
            return Run(Window, hwnd, pid, tid, null, allowSelf,allowInventory,allowLevel).Frame;
        }

        public static ScanFrame ReadImage(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return Failure("请选择本地图片。");
            return Run(ImageFile, IntPtr.Zero, 0, 0, path).Frame;
        }

        public static string Diagnostics()
        {
            var result = Run(Probe, IntPtr.Zero, 0, 0, null);
            return result.Frame.Error.Length == 0 ? result.Info : result.Frame.Error;
        }

        private sealed class Result
        {
            public ScanFrame Frame = new ScanFrame();
            public string Info = "";
        }

        private static ScanFrame Failure(string reason)
        {
            return new ScanFrame { Error = reason };
        }

        private static Result Error(string reason)
        {
            return new Result { Frame = Failure(reason) };
        }

        // Windows OCR inserts spaces between individual Han characters.
        // Leave separators in Latin names and numbers intact.
        private static string JoinHan(string text)
        {
            if (text.IndexOf(' ') < 0) return text;
            var result = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; ++i)
            {
                if (text[i] == ' ' && i > 0 && i + 1 < text.Length &&
                    text[i - 1] >= '\u3400' && text[i - 1] <= '\u9fff' &&
                    text[i + 1] >= '\u3400' && text[i + 1] <= '\u9fff') continue;
                result.Append(text[i]);
            }
            return result.ToString();
        }

        // WinRT runs on a separate MTA thread. If a driver stalls inside an OS call,
        // never queue further captures. The worker keeps all of its own buffers alive.
        private static Result Run(int mode, IntPtr hwnd, uint pid, uint tid, string path, Func<ScanFrame,bool> allowSelf=null,Func<ScanFrame,bool> allowInventory=null,Func<ScanFrame,bool> allowLevel=null)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
                return Error("上次识别尚未结束，请稍后重试。");
            var deadline = GetTickCount64() + TimeoutMs;
            Task<Result> task;
            try
            {
                task = Task.Factory.StartNew(() =>
                {
                    try { return Execute(mode, hwnd, pid, tid, path, deadline, allowSelf,allowInventory,allowLevel); }
                    catch (DllNotFoundException) { return Error("无法加载 HexCapture.dll，请检查程序目录。"); }
                    catch (BadImageFormatException) { return Error("请使用配套的 x64 版 HexCapture.dll。"); }
                    catch (EntryPointNotFoundException) { return Error("捕获组件版本不匹配。"); }
                    catch (UnauthorizedAccessException) { return Error("没有读取该图片的权限。"); }
                    catch (IOException) { return Error("无法读取本地图片，请检查文件。"); }
                    catch (Exception ex) { return Error("识别失败 (0x" + ex.HResult.ToString("X8") + ")。"); }
                    finally { Interlocked.Exchange(ref busy, 0); }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            catch (Exception)
            {
                Interlocked.Exchange(ref busy, 0);
                return Error("无法启动识别线程。");
            }
            return task.Wait(TimeoutMs + 250) ? task.Result : Error("系统捕获或识别超时，请稍后重试。");
        }

        private static Result Execute(int mode, IntPtr hwnd, uint pid, uint tid, string path, ulong deadline, Func<ScanFrame,bool> allowSelf,Func<ScanFrame,bool> allowInventory=null,Func<ScanFrame,bool> allowLevel=null)
        {
            byte[] data = null;
            if (mode == ImageFile)
            {
                string full = Path.GetFullPath(path);
                if (full.Length < 4 || full[1] != ':' || full.IndexOf(':', 2) >= 0)
                    return Error("仅支持本地磁盘文件。");
                string root = Path.GetPathRoot(full);
                var type = new DriveInfo(root).DriveType;
                if (type != DriveType.Fixed && type != DriveType.Removable)
                    return Error("请选择本地磁盘上的图片。");
                string entry = root;
                foreach (string part in full.Substring(root.Length).Split(Path.DirectorySeparatorChar))
                {
                    entry = Path.Combine(entry, part);
                    if ((File.GetAttributes(entry) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        return Error("请选择已保存在本机的普通图片文件。");
                }
                using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long size = stream.Length;
                    if (size < 1 || size > 32 * 1024 * 1024)
                        return Error("图片为空或超过 32 MB。");
                    data = new byte[(int)size];
                    for (int offset = 0; offset < data.Length; )
                    {
                        int n = stream.Read(data, offset, data.Length - offset);
                        if (n == 0) throw new EndOfStreamException();
                        offset += n;
                    }
                }
            }

            return Decode(mode, hwnd, pid, tid, data, deadline, allowSelf,allowInventory,allowLevel);
        }

        private static Result Decode(int mode, IntPtr hwnd, uint pid, uint tid, byte[] data, ulong deadline, Func<ScanFrame,bool> allowSelf,Func<ScanFrame,bool> allowInventory=null,Func<ScanFrame,bool> allowLevel=null)
        {
            var result = new Result();
            var frame = result.Frame;
            var message = new StringBuilder(512);
            LineSink line = (text, x, y, w, h) =>
            {
                if (x == Int32.MinValue)
                {
                    if (text == "" && y == 0 && h == 0 && (w == 3 || w == 4)) frame.CardLayout = w;
                    return;
                }
                // Both negative is a separate channel. A single negative axis
                // still denotes descriptions (X) or champion-select labels (Y).
                if (x < 0 && y < 0)
                {
                    if (x >= -10000 && y >= -10000 && w > 0 && h > 0 &&
                        w <= 10001+x && h <= 10001+y && frame.OutcomeText.Count < 2 &&
                        (text == "胜利" || text == "勝利" || text == "失败" || text == "失敗" ||
                         text == "VICTORY" || text == "DEFEAT"))
                        frame.OutcomeText.Add(new OcrLine { Text=text, X=-1-x, Y=-1-y, Width=w, Height=h });
                    return;
                }
                var target = y < 0 ? frame.SkinText : x < 0 ? frame.CardText : frame.Lines;
                target.Add(new OcrLine { Text = JoinHan(text), X = x < 0 ? -1-x : x,
                    Y = y < 0 ? -1-y : y, Width = w, Height = h });
            };
            // This pointer is borrowed for this call only. Never cache or enqueue it.
            BenchSink bench = (pixels, width, height, stride) =>
            {
                frame.Width = width;
                frame.Height = height;
                try { DetectBench(frame, pixels, width, height, stride); }
                catch (Exception)
                {
                    frame.Bench.Clear();
                    Array.Clear(frame.BenchSlots,0,10);
                    Array.Clear(frame.BenchDirect,0,10);
                    Array.Clear(frame.BenchSupport,0,10);
                }
                try
                {
                    DetectCardIcons(frame, pixels, width, height, stride);
                    if (!ValidScores(frame)) frame.IconScores = new Dictionary<int, Dictionary<int, float>>();
                }
                catch (Exception) { frame.IconScores = new Dictionary<int, Dictionary<int, float>>(); }
                if (mode==Window && hwnd!=IntPtr.Zero && allowSelf!=null && GetTickCount64()<deadline)
                    MatchSelf(frame,pixels,width,height,stride,input=>GetTickCount64()<deadline && allowSelf(input));
                if (mode==Window && hwnd!=IntPtr.Zero && allowInventory!=null && GetTickCount64()<deadline)
                    MatchInventory(frame,pixels,width,height,stride,input=>GetTickCount64()<deadline && allowInventory(input));
                if (mode==Window && hwnd!=IntPtr.Zero && allowLevel!=null && GetTickCount64()<deadline)
                    MatchLevel(frame,pixels,width,height,stride,input=>GetTickCount64()<deadline &&
                        allowLevel(input) && GetTickCount64()<deadline);
            };
            int ok = HexReadV2(mode, hwnd, pid, tid, data, data == null ? 0u : (uint)data.Length,
                deadline, line, bench, out frame.Width, out frame.Height, message, message.Capacity);
            if (ok == 0) return Error(message.Length == 0 ? "识别失败。" : message.ToString());
            result.Info = message.ToString();
            return result;
        }

        internal static void MatchLevel(ScanFrame f,IntPtr pixels,int width,int height,int stride,Func<ScanFrame,bool> allowed)
        {
            f.Level=0;
            if (allowed==null || pixels==IntPtr.Zero || width<1 || height<1 || width>16384 || height>16384 ||
                f.Width!=width || f.Height!=height || stride<width*4 || (long)height*stride>int.MaxValue ||
                f.Bench.Count!=0 || !string.IsNullOrEmpty(f.Error)) return;
            try
            {
                if (!allowed(f)) return;
                int value=LevelBadge.Match(pixels,width,height,stride);
                if (value>=1 && value<=18 && allowed(f)) f.Level=value;
            }
            catch (Exception) { f.Level=0; }
        }

        // Per-read permission only. The BGRA pointer never escapes this synchronous call.
        internal static void MatchSelf(ScanFrame frame,IntPtr pixels,int width,int height,int stride,Func<ScanFrame,bool> allowSelf)
        {
            frame.SelfRead=HudRead.Skipped;
            frame.SelfHero=frame.SkillSlots=0;
            frame.SelfSource=SelfEvidence.None;
            frame.SelfScore=frame.SelfMargin=frame.SkillScore=frame.SkillMargin=0;
            if (allowSelf==null || pixels==IntPtr.Zero || width<800 || height<480 || width>10000 ||
                height>10000 || stride<4*width || (long)height*stride>int.MaxValue ||
                frame.Width!=width || frame.Height!=height || frame.Bench.Count!=0 ||
                !String.IsNullOrEmpty(frame.Error)) return;
            try
            {
                if(!allowSelf(frame))return;
                int portrait=0,skill=0,slots=0;
                float score=0,margin=0,skillScore=0,skillMargin=0;
                HudRead read;
                try
                {
                    int id=OwnPortrait.Match(pixels,width,height,stride,out score,out margin);
                    if(id>0 && score>=.87f && score<=1 && margin>=.055f && margin<=1 && Book.Heroes.Exists(h=>h.Id==id))
                        portrait=id;
                    read=portrait!=0?HudRead.Hit:score>0 && score<.87f?HudRead.LowScore:
                        score>=.87f && score<=1 && margin>=0 && margin<.055f?HudRead.LowMargin:HudRead.NoMatch;
                }
                catch(Exception){read=HudRead.Unavailable;score=margin=0;}
                if(!allowSelf(frame))return;
                try
                {
                    int id=SkillEvidence.Match(pixels,width,height,stride,out slots,out skillScore,out skillMargin);
                    if(slots<0 || slots>4 || !(skillScore>=0 && skillScore<=1 && skillMargin>=0 && skillMargin<=1))
                    {slots=0;skillScore=skillMargin=0;}
                    if(id>0 && slots>=3 && skillScore>0 && skillMargin>0 && Book.Heroes.Exists(h=>h.Id==id))
                        skill=id;
                }
                catch(Exception){slots=0;skillScore=skillMargin=0;}
                if(!allowSelf(frame))return;
                frame.SelfRead=read;
                if(score>=0 && score<=1)frame.SelfScore=score;
                if(margin>=0 && margin<=1)frame.SelfMargin=margin;
                frame.SkillSlots=slots;frame.SkillScore=skillScore;frame.SkillMargin=skillMargin;
                if(portrait>0 && skill>0 && portrait!=skill)
                {
                    frame.SelfSource=SelfEvidence.Conflict;
                    return;
                }
                frame.SelfHero=portrait>0?portrait:skill;
                frame.SelfSource=portrait>0?(skill>0?SelfEvidence.Both:SelfEvidence.Portrait):
                    skill>0?SelfEvidence.Skills:SelfEvidence.None;
            }
            catch(Exception){frame.SelfRead=HudRead.Unavailable;}
        }

        // The native callback has already delivered the text and owns the frame.
        // Recheck the target before each detector and discard interrupted reads.
        internal static void MatchInventory(ScanFrame f,IntPtr pixels,int w,int h,int stride,Func<ScanFrame,bool> allowed)
        {
            f.FirstOfferUntil=0;f.HudFirstProof=0;
            f.HudChecked=f.HudScanned=false;
            f.HudState=InventoryState.MissingPixels;
            f.HudRaw=f.HudAmbiguous=f.HudEvidence=f.HudAdded=f.HudText=0;
            f.HudFilters=Array.Empty<HudFilter>();f.HudBeforeFilter=Array.Empty<int>();
            f.HudRecent=f.HudKnown=f.HudDiagnostics=f.HudOffered=f.HudIds=f.HudCounts=Array.Empty<int>();
            f.ItemVotes=Array.Empty<int>(); f.ItemReasons=Array.Empty<ItemCheck>();
            f.HeldItems=f.HeldAugments=Array.Empty<int>();
            if (allowed==null || pixels==IntPtr.Zero || w<800 || h<480 || w>10000 || h>10000 ||
                stride<4*w || (long)h*stride>int.MaxValue || f.Width!=w || f.Height!=h ||
                f.Bench.Count!=0 || !string.IsNullOrEmpty(f.Error)) return;
            try
            {
                if (!allowed(f)) return;
                var gear=HudItems.Detect(pixels,w,h,stride);
                if (!allowed(f)) return;
                f.HudScanned=true;
                int raw,ambiguous;
                int[] diagnostics;
                // Known IDs help read old slots but cannot create new grants.
                var keys=f.HudKnown.Length==0?f.HudOffered:f.HudOffered.Union(f.HudKnown).ToArray();
                var cards=HudAugments.Detect(pixels,w,h,stride,keys,out raw,out ambiguous,out diagnostics,
                    f.FirstOfferUntil>0 && f.HudKnown.Length==0?f.HudFirstProof:0,f.HudKnown,f.HudRecent);
                if (!allowed(f)) return;
                f.HeldItems=CheckIds(gear,6);
                if(diagnostics!=null && diagnostics.Length==8 && diagnostics.All(n=>n>=0 && n<=64) &&
                    diagnostics.Take(6).Sum()==ambiguous)
                    f.HudDiagnostics=diagnostics.ToArray();
                // Exclude repeated, unknown or invalid identities individually.
                var accepted=new List<int>();
                if(cards!=null && cards.Length<=64)
                {
                    var duplicate=new HashSet<int>();
                    foreach(int id in cards)
                        if(id>0 && Book.Augments.Exists(a=>a.Id==id))
                        {
                            if(accepted.Contains(id))duplicate.Add(id);
                            else accepted.Add(id);
                        }
                    accepted.RemoveAll(duplicate.Contains);
                    ambiguous+=duplicate.Count;
                    if(f.HudDiagnostics.Length==8)f.HudDiagnostics[5]+=duplicate.Count;
                }
                f.HudRaw=Math.Min(64,Math.Max(0,raw));
                f.HudAmbiguous=Math.Min(64,Math.Max(0,ambiguous));
                if(accepted.Count<=Book.MaxOwned) f.HeldAugments=accepted.ToArray();
                else
                {
                    if(f.HudDiagnostics.Length==8)f.HudDiagnostics[5]+=accepted.Count;
                    f.HudAmbiguous=Math.Min(64,ambiguous+accepted.Count);
                }
                f.HudState=InventoryState.None;
                f.HudChecked=true;
            }
            catch(Exception) { f.HudState=InventoryState.Failed;f.HeldItems=f.HeldAugments=Array.Empty<int>(); }
        }
        private static int[] CheckIds(int[] values,int limit)
        {
            if(values==null || values.Length>limit) return Array.Empty<int>();
            var seen=new HashSet<int>();
            foreach(int id in values) if(id<=0 || !seen.Add(id)) return Array.Empty<int>();
            return (int[])values.Clone();
        }

        private static bool ValidScores(ScanFrame frame)
        {
            if (frame.IconScores == null) return false;
            int layout = frame.CardLayout;
            foreach (var column in frame.IconScores)
            {
                int n = column.Key / 10;
                if ((n != 3 && n != 4) || column.Key % 10 >= n || column.Value == null ||
                    (layout != 0 && n != layout)) return false;
                layout = n;
                foreach (var score in column.Value)
                    if (score.Key <= 0 || !(score.Value >= 0 && score.Value <= 1)) return false;
            }
            return true;
        }
    }
}
