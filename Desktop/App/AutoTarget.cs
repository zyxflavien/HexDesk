using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace HexDesk
{
    // Called by the monitor on its UI thread. No timers, enumeration or capture.
    // A cached result certifies a particular running process, never an HWND.
    internal static class AutoTarget
    {
        private const string DraftClass="RCLIENT", GameClass="RiotWindowClass";
        private const string DraftTitle="League of Legends", GameTitle="League of Legends (TM) Client";
        private const string Volume=@"\Device\HarddiskVolume";
        private const string Publisher="Riot Games, Inc.";
        private const int Draft=1, Game=2;
        private const ulong StableMs=250, GapMs=1500, FailureMs=30000;

        private sealed class Observation
        {
            internal WindowTarget Target;
            internal uint Pid;
            internal int Role;
            internal Rectangle Bounds;
            internal bool Same(Observation other)
            {
                return other!=null && Pid==other.Pid && Role==other.Role &&
                       Target.SameAs(other.Target) && Bounds==other.Bounds;
            }
        }

        private sealed class Proof
        {
            internal uint Pid;
            internal long Born;
            internal SafeProcessHandle Process;
            internal bool Accepted;
            internal ulong Completed;
        }

        private static readonly Proof[] Cache=new Proof[3];
        private static readonly Task<Proof>[] Jobs=new Task<Proof>[3];
        private static Observation previous;
        private static ulong since,last;

        private static Observation Observe()
        {
            IntPtr h=Win.GetForegroundWindow();
            if(h==IntPtr.Zero || Win.GetAncestor(h,2)!=h || Win.GetWindow(h,4)!=IntPtr.Zero) return null;
            uint pid,check;
            uint thread=Win.GetWindowThreadProcessId(h,out pid);
            if(thread==0 || pid==0 || pid==Win.GetCurrentProcessId()) return null;
            var name=new StringBuilder(128);
            if(Win.GetClassNameW(h,name,name.Capacity)<=0) return null;
            string kind=name.ToString();
            int role=kind==DraftClass ? Draft : kind==GameClass ? Game : 0;
            if(role==0 || Win.IsHungAppWindow(h)) return null;
            string title=role==Draft?DraftTitle:GameTitle;
            if(Win.GetWindowTextW(h,name,name.Capacity)!=title.Length || name.ToString()!=title) return null;
            uint cloaked,affinity;
            if(Win.DwmGetWindowAttribute(h,14,out cloaked,4)!=0 || cloaked!=0 ||
               !Win.GetWindowDisplayAffinity(h,out affinity) || affinity!=0) return null;
            var target=new WindowTarget(h,false);
            Rectangle bounds;
            if(target.Synthetic || target.Caption!=title || !target.Foreground(out bounds) ||
               Win.GetWindowThreadProcessId(h,out check)!=thread || check!=pid ||
               Win.GetForegroundWindow()!=h) return null;
            return new Observation { Target=target,Pid=pid,Role=role,Bounds=bounds };
        }

        private static bool LocalImage(int role,string path)
        {
            if(String.IsNullOrEmpty(path) || !path.StartsWith(Volume,StringComparison.OrdinalIgnoreCase)) return false;
            int p=Volume.Length;
            while(p<path.Length && path[p]>='0' && path[p]<='9') ++p;
            if(p==Volume.Length || p>=path.Length || path[p]!='\\' ||
               path.IndexOfAny(new[]{':','/','\0'})>=0 || path.Contains(@"\..\") ||
               path.Contains(@"\.\") || path.Contains(@"\\")) return false;
            return role==Draft ? path.EndsWith(@"\LeagueClientUx.exe",StringComparison.OrdinalIgnoreCase) :
                   role==Game && path.EndsWith(@"\Game\League of Legends.exe",StringComparison.OrdinalIgnoreCase);
        }

        private static string ImagePath(SafeProcessHandle process)
        {
            var path=new StringBuilder(32768);
            int length=path.Capacity;
            return Win.QueryFullProcessImageNameW(process,1,path,ref length) &&
                   length>0 && length<path.Capacity && length==path.Length ? path.ToString() : null;
        }

        private static bool Alive(Proof proof)
        {
            long born,exit,kernel,user;
            return proof.Process!=null && !proof.Process.IsInvalid &&
                   Win.WaitForSingleObject(proof.Process,0)==258 &&
                   Win.GetProcessTimes(proof.Process,out born,out exit,out kernel,out user) &&
                   born>0 && born==proof.Born && exit==0;
        }

        // Runs off the UI thread. Use the actual local NT device path. A path
        // supplied by the window, the working directory or a drive mapping
        // cannot be substituted for the process image.
        private static Proof Authenticate(int role,uint pid)
        {
            var proof=new Proof {Pid=pid};
            try
            {
                proof.Process=Win.OpenProcess(0x101000,false,pid); // synchronize + query limited
                long exit,kernel,user;
                if(proof.Process==null || proof.Process.IsInvalid ||
                   !Win.GetProcessTimes(proof.Process,out proof.Born,out exit,out kernel,out user) ||
                   !Alive(proof)) return proof;
                string path=ImagePath(proof.Process);
                if(!LocalImage(role,path)) return proof;
                proof.Accepted=Signature.Verify(path) && Alive(proof) &&
                    String.Equals(path,ImagePath(proof.Process),StringComparison.Ordinal);
            }
            catch(Exception) { proof.Accepted=false; }
            finally
            {
                if(!proof.Accepted && proof.Process!=null)
                {
                    proof.Process.Dispose();
                    proof.Process=null;
                }
                proof.Completed=Win.GetTickCount64();
            }
            return proof;
        }

        // One in-flight verification and one pinned process at most per role.
        // Never wait on a worker, never cache a positive result by PID alone.
        private static bool Trusted(int role,uint pid,ulong now)
        {
            var job=Jobs[role];
            if(job!=null)
            {
                if(!job.IsCompleted) return false;
                Jobs[role]=null;
                if(job.Status!=TaskStatus.RanToCompletion) { var ignored=job.Exception; return false; }
                Cache[role]=job.Result;
            }
            var known=Cache[role];
            if(known!=null)
            {
                if(known.Pid==pid)
                {
                    if(known.Accepted && Alive(known)) return true;
                    if(!known.Accepted && (now<known.Completed || now-known.Completed<FailureMs)) return false;
                }
                if(known.Process!=null) known.Process.Dispose();
                Cache[role]=null;
                previous=null;
            }
            Jobs[role]=Task.Factory.StartNew(()=>Authenticate(role,pid),CancellationToken.None,
                TaskCreationOptions.DenyChildAttach,TaskScheduler.Default);
            return false;
        }

        // Called only on the UI thread after a successful foreground Probe.
        // Consume its signed proof without a second process lookup.
        internal static long ClientBirth(WindowTarget window)
        {
            var proof=Cache[Draft];
            return previous!=null && previous.Role==Draft && previous.Target.SameAs(window) &&
                proof!=null && proof.Pid==previous.Pid && proof.Accepted && Alive(proof)?proof.Born:0;
        }

        // Reuse the signed game proof and its creation time. No handle, title
        // or process ID needs to be persisted to recognize the same match.
        internal static long VerifiedGame(WindowTarget target)
        {
            if(target==null || target.Synthetic || !target.MatchClient)return 0;
            try
            {
                var current=Observe();
                if(current==null || current.Role!=Game || !target.SameAs(current.Target) ||
                    !Trusted(Game,current.Pid,Win.GetTickCount64()))return 0;
                var proof=Cache[Game];
                return proof!=null && proof.Accepted && Alive(proof) ? proof.Born : 0;
            }
            catch(Exception){ return 0; }
        }

        // 0 means no verified foreground candidate yet. 1 = client, 2 = game.
        // Even a positive probe grants no permission to read after a focus change.
        internal static int Probe(out WindowTarget candidate)
        {
            candidate=null;
            try
            {
                var current=Observe();
                if(current==null) {previous=null;return 0;}
                ulong now=Win.GetTickCount64();
                if(!current.Same(previous) || now<last || now-last>GapMs) since=now;
                previous=current;
                last=now;
                if(!Trusted(current.Role,current.Pid,now) || now-since<StableMs) return 0;
                var confirm=Observe();
                if(!current.Same(confirm) || !Alive(Cache[current.Role]) ||
                    Win.GetForegroundWindow()!=confirm.Target.Handle)
                {
                    previous=null;
                    return 0;
                }
                candidate=confirm.Target;
                return confirm.Role;
            }
            catch(Exception) { previous=null; return 0; }
        }

        private static class Signature
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct FileInfo
            {
                internal uint Size;
                internal IntPtr Name,Handle,Subject;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct TrustData
            {
                internal uint Size;
                internal IntPtr Policy,Sip;
                internal uint UI,Revocation,Choice;
                internal IntPtr File;
                internal uint Action;
                internal IntPtr State,Url;
                internal uint Flags,Context;
                internal IntPtr Settings;
            }

            private static string Organization(IntPtr state)
            {
                // Use the leaf of the signer chain actually accepted by the
                // provider, not an arbitrary certificate packaged in the file.
                IntPtr provider=WTHelperProvDataFromStateData(state);
                if(provider==IntPtr.Zero) return null;
                IntPtr signer=WTHelperGetProvSignerFromChain(provider,0,false,0);
                if(signer==IntPtr.Zero) return null;
                IntPtr cert=WTHelperGetProvCertFromChain(signer,0);
                if(cert==IntPtr.Zero || Marshal.ReadInt32(cert)<2*IntPtr.Size) return null;
                IntPtr context=Marshal.ReadIntPtr(cert,IntPtr.Size);
                if(context==IntPtr.Zero) return null;
                var text=new StringBuilder(256);
                uint n=CertGetNameStringW(context,3,0,"2.5.4.10",text,text.Capacity);
                return n>1 && n<text.Capacity && n==text.Length+1 ? text.ToString() : null;
            }

            private static string VerifiedPublisher(string ntPath)
            {
                string local=@"\\?\GLOBALROOT"+ntPath;
                // Read-only, no writes/deletes shared while checking the file.
                using(var file=CreateFileW(local,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
                {
                    if(file.IsInvalid || GetFileType(file)!=1) return null;
                    var actual=new StringBuilder(32768);
                    uint n=GetFinalPathNameByHandleW(file,actual,actual.Capacity,2);
                    if(n==0 || n>=actual.Capacity ||
                       !String.Equals(actual.ToString(),ntPath,StringComparison.OrdinalIgnoreCase)) return null;
                    var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                    var info=new FileInfo {Size=(uint)Marshal.SizeOf(typeof(FileInfo)),Handle=file.DangerousGetHandle()};
                    var data=new TrustData {
                        Size=(uint)Marshal.SizeOf(typeof(TrustData)),UI=2,Choice=1,Action=1,
                        Flags=0x1000|0x2000 // cache-only URL retrieval, disallow MD2/MD4
                    };
                    try
                    {
                        info.Name=Marshal.StringToHGlobalUni(local);
                        data.File=Marshal.AllocHGlobal((int)info.Size);
                        Marshal.StructureToPtr(info,data.File,false);
                        if(WinVerifyTrust(new IntPtr(-1),ref action,ref data)!=0 || data.State==IntPtr.Zero) return null;
                        return Organization(data.State);
                    }
                    finally
                    {
                        try
                        {
                            if(data.State!=IntPtr.Zero)
                            {
                                data.Action=2;
                                WinVerifyTrust(new IntPtr(-1),ref action,ref data);
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(data.File);
                            Marshal.FreeHGlobal(info.Name);
                            GC.KeepAlive(file);
                        }
                    }
                }
            }

            internal static bool Verify(string path)
            {
                return String.Equals(VerifiedPublisher(path),Publisher,StringComparison.Ordinal);
            }

            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint attrs,IntPtr template);
            [DllImport("kernel32.dll")] private static extern uint GetFileType(SafeFileHandle file);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,int count,uint flags);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("wintrust.dll",ExactSpelling=true)]
            private static extern int WinVerifyTrust(IntPtr owner,ref Guid action,ref TrustData data);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("wintrust.dll",ExactSpelling=true)]
            private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("wintrust.dll",ExactSpelling=true)]
            private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider,uint i,bool counter,uint j);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("wintrust.dll",ExactSpelling=true)]
            private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint i);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("crypt32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern uint CertGetNameStringW(IntPtr cert,uint type,uint flags,
                [MarshalAs(UnmanagedType.LPStr)] string oid,StringBuilder name,int n);
        }

        private static class Win
        {
            [DllImport("kernel32.dll")] internal static extern uint GetCurrentProcessId();
            [DllImport("kernel32.dll")] internal static extern ulong GetTickCount64();
            [DllImport("kernel32.dll")] internal static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
            [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(SafeProcessHandle h,uint ms);
            [DllImport("kernel32.dll")] internal static extern bool GetProcessTimes(SafeProcessHandle h,out long born,out long exit,out long kernel,out long user);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            internal static extern bool QueryFullProcessImageNameW(SafeProcessHandle h,uint flags,StringBuilder name,ref int length);
            [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr h,uint flags);
            [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr h,uint cmd);
            [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            internal static extern int GetClassNameW(IntPtr h,StringBuilder name,int n);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            internal static extern int GetWindowTextW(IntPtr h,StringBuilder name,int n);
            [DllImport("user32.dll")] internal static extern bool IsHungAppWindow(IntPtr h);
            [DllImport("user32.dll")] internal static extern bool GetWindowDisplayAffinity(IntPtr h,out uint affinity);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr h,uint attr,out uint value,uint n);
        }
    }
}
