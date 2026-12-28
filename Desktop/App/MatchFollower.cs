using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HexDesk
{
    // Called on the monitor's UI thread. Arm only on explicit binding + auto.
    // Poll never reads pixels or updates match data. Clear on any explicit
    // stop, pause, opt-out, manual rebind, protected capture fault or shutdown.
    internal sealed class MatchFollower
    {
        private const uint QueryAndSynchronize=0x1000|0x100000;
        private const uint Running=258, Exited=0;
        private const ulong StableMs=1200, MaxGapMs=2000;
        private const string GameClass="RiotWindowClass";
        private const string GameFile=@"\League of Legends.exe";
        private const string Volume=@"\Device\HarddiskVolume";

        private SafeProcessHandle original;
        private string image;
        private long born, ended, pendingBorn;
        private WindowTarget pending;
        private Rectangle area;
        private ulong first, last;
        private int samples;

        internal bool Armed { get { return image!=null; } }

        private void ForgetCandidate()
        {
            pending=null;
            pendingBorn=0;
            area=Rectangle.Empty;
            first=last=0;
            samples=0;
        }

        internal void Clear()
        {
            ForgetCandidate();
            image=null;
            born=ended=0;
            if(original!=null) original.Dispose();
            original=null;
        }

        // A device path pins the actual local volume without touching files,
        // resolving shortcuts, or asking a mapped network drive for metadata.
        private static bool LocalGame(string path)
        {
            if(!path.StartsWith(Volume,StringComparison.OrdinalIgnoreCase) ||
               !path.EndsWith(GameFile,StringComparison.OrdinalIgnoreCase)) return false;
            int p=Volume.Length;
            while(p<path.Length && path[p]>='0' && path[p]<='9') p++;
            return p>Volume.Length && p<path.Length && path[p]=='\\';
        }

        private static bool GameWindow(IntPtr hwnd)
        {
            if(hwnd==IntPtr.Zero || Win.GetAncestor(hwnd,2)!=hwnd ||
                Win.GetWindow(hwnd,4)!=IntPtr.Zero) return false;
            var name=new StringBuilder(256);
            return Win.GetClassNameW(hwnd,name,name.Capacity)>0 && name.ToString()==GameClass;
        }

        // Inspect only the explicitly selected window, or the current foreground
        // after it has passed the game-class filter. The caller owns any handle
        // opened here, including when a later validation fails.
        private bool Inspect(WindowTarget target,bool front,out SafeProcessHandle handle,
                             out string path,out long creation,out Rectangle bounds)
        {
            handle=null;
            path=null;
            creation=0;
            bounds=Rectangle.Empty;
            if(target==null || target.Synthetic || !target.MatchClient || !GameWindow(target.Handle) ||
                !target.CanBind() || (front && !target.Foreground(out bounds))) return false;
            IntPtr hwnd=target.Handle;
            uint pid,checkPid;
            uint thread=Win.GetWindowThreadProcessId(hwnd,out pid);
            if(thread==0 || pid==0 || Win.IsHungAppWindow(hwnd)) return false;
            handle=Win.OpenProcess(QueryAndSynchronize,false,pid);
            long exit,kernel,user;
            var buffer=new StringBuilder(32768);
            int length=buffer.Capacity;
            if(handle==null || handle.IsInvalid ||
                !Win.GetProcessTimes(handle,out creation,out exit,out kernel,out user) || creation<=0 ||
                !Win.QueryFullProcessImageNameW(handle,1,buffer,ref length) || length<=0 || length>=buffer.Capacity)
            {
                Clear();
                return false;
            }
            path=buffer.ToString();
            if(!LocalGame(path) || (front && (creation<=ended || !String.Equals(path,image,StringComparison.Ordinal))))
                return false;
            uint cloaked,affinity;
            if(Win.DwmGetWindowAttribute(hwnd,14,out cloaked,4)!=0 ||
                !Win.GetWindowDisplayAffinity(hwnd,out affinity) || affinity!=0)
            {
                Clear();
                return false;
            }
            if(cloaked!=0 || Win.GetWindowThreadProcessId(hwnd,out checkPid)!=thread ||
                checkPid!=pid || !target.CanBind()) return false;
            uint state=Win.WaitForSingleObject(handle,0);
            if(state!=Running)
            {
                if(state!=Exited) Clear();
                return false;
            }
            Rectangle final;
            return !front || (target.Foreground(out final) && final==bounds &&
                              Win.GetForegroundWindow()==hwnd);
        }

        internal bool Arm(WindowTarget source)
        {
            Clear();
            SafeProcessHandle handle=null;
            try
            {
                string path;
                long creation;
                Rectangle unused;
                // The assistant can be in front while its bind button is clicked.
                if(!Inspect(source,false,out handle,out path,out creation,out unused)) return false;
                image=path;
                born=creation;
                original=handle;
                handle=null;
                return true;
            }
            catch(Exception) { Clear(); return false; }
            finally { if(handle!=null) handle.Dispose(); }
        }

        // Keep a handle to the exact original process. A disappearing HWND,
        // renamed caption or recycled PID cannot serve as proof of termination.
        internal long OriginalBirth => born;
        internal long ConfirmedExit => ended;
        internal bool OriginalEnded()
        {
            if(original==null) return ended>born;
            uint state=Win.WaitForSingleObject(original,0);
            if(state==Running) return false;
            long creation,exit,kernel,user;
            if(state!=Exited || !Win.GetProcessTimes(original,out creation,out exit,out kernel,out user) ||
                creation!=born || exit<=born)
            {
                Clear();
                return false;
            }
            ended=exit;
            original.Dispose();
            original=null;
            return true;
        }

        internal WindowTarget Poll()
        {
            if(!Armed) return null;
            SafeProcessHandle handle=null;
            try
            {
                if(!OriginalEnded()) return null;
                var hwnd=Win.GetForegroundWindow();
                if(!GameWindow(hwnd) || Win.GetForegroundWindow()!=hwnd)
                {
                    ForgetCandidate();
                    return null;
                }
                var next=new WindowTarget(hwnd,false);
                string path;
                long creation;
                Rectangle bounds;
                if(!Inspect(next,true,out handle,out path,out creation,out bounds))
                {
                    ForgetCandidate();
                    return null;
                }
                ulong now=Win.GetTickCount64();
                if(pending==null || !next.SameAs(pending) || pendingBorn!=creation ||
                    bounds!=area || now<last || now-last>MaxGapMs)
                {
                    pending=next;
                    pendingBorn=creation;
                    first=last=now;
                    area=bounds;
                    samples=1;
                    return null;
                }
                if(now!=last) samples++;
                last=now;
                if(samples<3 || now-first<StableMs) return null;
                // Hand off only once. Tracking continues from the new process.
                // Reconnect vs new match is deliberately a separate UI decision.
                original=handle;
                handle=null;
                born=creation;
                ended=0;
                ForgetCandidate();
                return next;
            }
            catch(Exception) { Clear(); return null; }
            finally { if(handle!=null) handle.Dispose(); }
        }

        private static class Win
        {
            [DllImport("kernel32.dll")] internal static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
            [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(SafeProcessHandle handle,uint ms);
            [DllImport("kernel32.dll")] internal static extern bool GetProcessTimes(SafeProcessHandle handle,out long creation,out long exit,out long kernel,out long user);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            internal static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle,uint flags,StringBuilder name,ref int length);
            [DllImport("kernel32.dll")] internal static extern ulong GetTickCount64();
            [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr h,uint flags);
            [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr h,uint cmd);
            [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            internal static extern int GetClassNameW(IntPtr h,StringBuilder name,int max);
            [DllImport("user32.dll")] internal static extern bool IsHungAppWindow(IntPtr h);
            [DllImport("user32.dll")] internal static extern bool GetWindowDisplayAffinity(IntPtr h,out uint affinity);
            [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr h,uint attr,out uint value,uint size);
        }
    }
}
