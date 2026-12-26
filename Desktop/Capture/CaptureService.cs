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

    public sealed class ScanFrame
    {
        public int Width, Height;
        public List<OcrLine> Lines = new List<OcrLine>();
        public List<int> Bench = new List<int>();
        public Dictionary<int, Dictionary<int, float>> IconScores = new Dictionary<int, Dictionary<int, float>>();
        public List<OcrLine> CardText = new List<OcrLine>();
        public int CardLayout;
        public int SelfHero;
        public float SelfScore, SelfMargin;
        public string Error = "";
    }

    public static partial class CaptureService
    {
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

        internal static ScanFrame ReadWindow(IntPtr hwnd,Func<ScanFrame,bool> allowSelf)
        {
            uint pid;
            if (hwnd == IntPtr.Zero) return Failure("请先选择目标窗口。");
            uint tid = GetWindowThreadProcessId(hwnd, out pid);
            if (tid == 0 || pid == 0) return Failure("窗口已失效，请重新选择。");
            return Run(Window, hwnd, pid, tid, null, allowSelf).Frame;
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
        private static Result Run(int mode, IntPtr hwnd, uint pid, uint tid, string path, Func<ScanFrame,bool> allowSelf=null)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
                return Error("上次识别尚未结束，请稍后重试。");
            var deadline = GetTickCount64() + TimeoutMs;
            Task<Result> task;
            try
            {
                task = Task.Factory.StartNew(() =>
                {
                    try { return Execute(mode, hwnd, pid, tid, path, deadline, allowSelf); }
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

        private static Result Execute(int mode, IntPtr hwnd, uint pid, uint tid, string path, ulong deadline, Func<ScanFrame,bool> allowSelf)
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

            return Decode(mode, hwnd, pid, tid, data, deadline, allowSelf);
        }

        private static Result Decode(int mode, IntPtr hwnd, uint pid, uint tid, byte[] data, ulong deadline, Func<ScanFrame,bool> allowSelf)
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
                // Negative X is reserved for local description lines. No change
                // to the title OCR collection or to the native function signature.
                var target = x < 0 ? frame.CardText : frame.Lines;
                target.Add(new OcrLine { Text = JoinHan(text), X = x < 0 ? -1-x : x,
                    Y = y, Width = w, Height = h });
            };
            // This pointer is borrowed for this call only. Never cache or enqueue it.
            BenchSink bench = (pixels, width, height, stride) =>
            {
                frame.Width = width;
                frame.Height = height;
                try { DetectBench(frame, pixels, width, height, stride); }
                catch (Exception) { frame.Bench.Clear(); } // Optional detector fails closed.
                try
                {
                    DetectCardIcons(frame, pixels, width, height, stride);
                    if (!ValidScores(frame)) frame.IconScores = new Dictionary<int, Dictionary<int, float>>();
                }
                catch (Exception) { frame.IconScores = new Dictionary<int, Dictionary<int, float>>(); }
                if (mode==Window && hwnd!=IntPtr.Zero && allowSelf!=null && GetTickCount64()<deadline)
                    MatchSelf(frame,pixels,width,height,stride,allowSelf);
            };
            int ok = HexReadV2(mode, hwnd, pid, tid, data, data == null ? 0u : (uint)data.Length,
                deadline, line, bench, out frame.Width, out frame.Height, message, message.Capacity);
            if (ok == 0) return Error(message.Length == 0 ? "识别失败。" : message.ToString());
            result.Info = message.ToString();
            return result;
        }

        // Per-read permission only. The BGRA pointer never escapes this synchronous call.
        internal static void MatchSelf(ScanFrame frame,IntPtr pixels,int width,int height,int stride,Func<ScanFrame,bool> allowSelf)
        {
            frame.SelfHero=0;
            frame.SelfScore=frame.SelfMargin=0;
            if (allowSelf==null || pixels==IntPtr.Zero || width<800 || height<480 || width>10000 ||
                height>10000 || stride<4*width || (long)height*stride>int.MaxValue ||
                frame.Width!=width || frame.Height!=height || frame.Bench.Count!=0 ||
                !String.IsNullOrEmpty(frame.Error)) return;
            try
            {
                if (!allowSelf(frame)) return;
                float score,margin;
                int id=OwnPortrait.Match(pixels,width,height,stride,out score,out margin);
                if (id<=0 || !(score>0 && score<=1 && margin>0 && margin<=1)) return;
                frame.SelfHero=id;
                frame.SelfScore=score;
                frame.SelfMargin=margin;
            }
            catch (Exception) { frame.SelfHero=0; }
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
