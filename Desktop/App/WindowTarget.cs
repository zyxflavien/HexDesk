using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace HexDesk
{
    internal static class Native
    {
        internal delegate bool Visit(IntPtr hwnd,IntPtr data);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(Visit visit,IntPtr param);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetWindowText(IntPtr hwnd,StringBuilder s,int n);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetClassName(IntPtr hwnd,StringBuilder s,int n);
        [DllImport("user32.dll")] internal static extern bool ClientToScreen(IntPtr hwnd,ref Point p);
        // Here the client area starts at (0,0), so right/bottom equal width/height.
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr hwnd,out Rectangle rect);
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,Keys vk);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    }

    internal sealed class WindowTarget
    {
        internal readonly IntPtr Handle;
        private readonly uint pid,tid;
        private readonly string title,kind;
        internal readonly bool Synthetic;
        internal string Caption { get { return title; } }
        internal bool MatchClient
        {
            get
            {
                if (Synthetic || kind.Length==0 || kind.StartsWith("Chrome_WidgetWin",StringComparison.Ordinal) ||
                    kind.StartsWith("Cef",StringComparison.OrdinalIgnoreCase)) return false;
                return MatchTitle(title);
            }
        }
        internal static bool MatchTitle(string name)
        {
            return name=="League of Legends (TM) Client" || name=="League of Legends™ Client" ||
                name=="League of Legends (TM) 客户端";
        }
        public override string ToString()
        {
            return Handle.ToString("X")+"  ·  "+(title.Length>36?title.Substring(0,35)+"…":title);
        }

        internal WindowTarget(IntPtr hwnd,bool synthetic)
        {
            Handle=hwnd;
            tid=Native.GetWindowThreadProcessId(hwnd,out pid);
            Synthetic=synthetic;
            kind=Class(hwnd);
            title=Title(hwnd);
        }
        private static string Title(IntPtr handle)
        {
            var text=new StringBuilder(240);
            Native.GetWindowText(handle,text,text.Capacity);
            return text.ToString().Trim();
        }
        private static string Class(IntPtr handle)
        {
            var c=new StringBuilder(256);
            Native.GetClassName(handle,c,c.Capacity);
            return c.ToString();
        }
        internal static List<WindowTarget> ListAvailable(IntPtr owner)
        {
            uint current;
            Native.GetWindowThreadProcessId(owner,out current);
            var results=new List<WindowTarget>();
            Native.EnumWindows((h,p)=> {
                uint id;
                if (Native.IsWindowVisible(h) && !Native.IsIconic(h) && h!=Native.GetShellWindow() &&
                    Native.GetWindowThreadProcessId(h,out id)!=0 && id!=current)
                {
                    var item=new WindowTarget(h,false);
                    if (item.title.Length>0 && item.kind!="Progman" && item.kind!="WorkerW" &&
                        !item.kind.StartsWith("Shell_") && item.kind!="Windows.UI.Core.CoreWindow") results.Add(item);
                }
                return true;
            },IntPtr.Zero);
            return results;
        }
        internal bool Exists()
        {
            uint current;
            return pid!=0 && tid!=0 && Native.GetWindowThreadProcessId(Handle,out current)==tid && current==pid &&
                Class(Handle)==kind && (Synthetic || Title(Handle)==title);
        }
        internal bool CanBind()
        {
            return Exists() && Native.IsWindowVisible(Handle) && !Native.IsIconic(Handle);
        }
        internal bool ReplacesDestroyed(WindowTarget other)
        {
            uint unused;
            return other!=null && !Synthetic && !other.Synthetic && MatchClient && other.MatchClient &&
                Handle!=other.Handle && pid!=0 && pid==other.pid && title==other.title && kind==other.kind &&
                Native.GetWindowThreadProcessId(other.Handle,out unused)==0 && Exists();
        }
        internal bool SameAs(WindowTarget other)
        {
            return other!=null && Handle==other.Handle && tid==other.tid && pid==other.pid &&
                kind==other.kind && title==other.title && Synthetic==other.Synthetic;
        }
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr h,out uint affinity);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h,uint attr,out uint value,uint size);
        internal bool HudVisible()
        {
            uint cloaked,affinity;
            return MatchClient && !Synthetic && DwmGetWindowAttribute(Handle,14,out cloaked,4)==0 && cloaked==0 &&
                GetWindowDisplayAffinity(Handle,out affinity) && affinity==0;
        }
        internal bool Foreground(out Rectangle bounds)
        {
            bounds=Rectangle.Empty;
            Point origin=Point.Empty;
            if (Native.GetForegroundWindow()!=Handle || !Exists() || !Native.IsWindowVisible(Handle) ||
                Native.IsIconic(Handle) || !Native.GetClientRect(Handle,out bounds) ||
                bounds.Width<320 || bounds.Height<180 || !Native.ClientToScreen(Handle,ref origin)) return false;
            bounds.Location=origin;
            return true;
        }
    }

}
